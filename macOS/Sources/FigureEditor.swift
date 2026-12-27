import SwiftUI
import AppKit

struct FigureEditor:View {
    private let original:PlotSpec
    @State private var data:PlotSpec
    @State private var tab=0
    @State private var curve=0
    @State private var note=0
    @State private var width=1600
    @State private var height=1000
    @State private var format="png"
    @State private var range=["","","",""]
    @State private var xticks=""
    @State private var yticks=""
    @State private var failure:String?
    @State private var status="拖动图例，双指缩放，拖动空白区域平移。"
    @FocusState private var field:Int?
    @State private var lastField=0
    init(spec:PlotSpec){original=spec;_data=State(initialValue:spec)}
    private func color(_ binding:Binding<String>)->Binding<Color> {
        Binding(get:{Color(nsColor:NSColor(studio:binding.wrappedValue))},
                set:{binding.wrappedValue=NSColor($0).studioHex})
    }
    private func readBounds(){
        let view=data.extent
        range=[view.left,view.right,view.bottom,view.top].map{studioFormat($0,12)}
        xticks=data.xTicks.map{studioFormat($0,12)}.joined(separator:" ")
        yticks=data.yTicks.map{studioFormat($0,12)}.joined(separator:" ")
    }
    private func applyRange() {
        do{
            let n=range.compactMap{Double($0)}
            guard n.count==4 else{throw StudioFailure("需要四个有限的坐标范围值")}
            let bounds=PlotBounds(left:n[0],right:n[1],bottom:n[2],top:n[3])
            guard bounds.valid else {throw StudioFailure("每个坐标轴的最大值须大于最小值")}
            func ticks(_ text:String)throws->[Double]{
                let values=text.split{$0=="," || $0=="，" || $0.isWhitespace}
                let nums=values.compactMap{Double($0)}
                guard nums.count==values.count,nums.count<=80,nums.allSatisfy(\.isFinite),
                      zip(nums,nums.dropFirst()).allSatisfy({$0<$1}) else {throw StudioFailure("请按升序填写有限刻度，最多 80 个")}
                return nums
            }
            let x=try ticks(xticks),y=try ticks(yticks)
            data.view=bounds;data.xTicks=x;data.yTicks=y
        }catch{failure=error.localizedDescription}
    }
    private func formula(_ fragment:String){
        switch lastField {
        case 1:data.xTitle+=fragment
        case 2:data.yTitle+=fragment
        case 3 where data.lines.indices.contains(curve):data.lines[curve].name+=fragment
        case 4 where data.notes.indices.contains(note):data.notes[note].label+=fragment
        default:data.title+=fragment
        }
    }
    private func export(){
        guard let url=StudioFiles.target("EONStudio."+format) else{return}
        do{
            let result=try PlotDrawing.export(data,width:width,height:height,format:format)
            try result.write(to:url,options:.atomic);status="已导出 "+url.lastPathComponent
        }catch{failure=error.localizedDescription}
    }
    var body:some View {
        VStack(spacing:0) {
            HStack {
                Menu("插入公式"){
                    ForEach(["$P_{LV}$","$cm^3/s$","$\\frac{\\Delta P}{Q}$","$\\sqrt{\\frac{Eh}{2\\rho R}}$",
                             "$\\frac{dP}{dt}$","$Q(t)$"],id:\.self){entry in Button(entry){formula(entry)}}
                }.fixedSize()
                Button("恢复原图"){data=original;curve=0;note=0;readBounds()}
                Button("适应数据"){data.view=nil;readBounds()}
                Spacer()
                Picker("文件格式",selection:$format){
                    ForEach(["png","svg","pdf","jpg","webp","tif","gif","bmp"],id:\.self){Text($0.uppercased()).tag($0)}
                }.labelsHidden().frame(width:90)
                Button("导出图形…",action:export).buttonStyle(.borderedProminent)
            }.padding(13)
            Divider()
            HSplitView {
                VStack(spacing:12){
                    StudioPlot(spec:data,change:{value in data=value;readBounds()},editable:false)
                        .clipShape(RoundedRectangle(cornerRadius:9))
                    HStack {Text(status).font(.caption).foregroundStyle(.secondary);Spacer()}
                }.padding(16).frame(minWidth:420,maxWidth:.infinity)
                VStack(spacing:12){
                    Picker("属性",selection:$tab){
                        Text("图形").tag(0);Text("曲线").tag(1);Text("坐标").tag(2);Text("标注").tag(3)
                    }.pickerStyle(.segmented).labelsHidden()
                    ScrollView {
                        VStack(alignment:.leading,spacing:13) {
                            switch tab {
                            case 0:general
                            case 1:curves
                            case 2:axes
                            default:notes
                            }
                        }.padding(3).frame(maxWidth:.infinity,alignment:.leading)
                    }
                }.frame(minWidth:275,idealWidth:298,maxWidth:390).padding(14)
            }
        }.onAppear{readBounds()}.onChange(of:field){_,f in if let f{lastField=f}}
            .alert("绘图设置",isPresented:Binding(get:{failure != nil},set:{if !$0{failure=nil}})){
                Button("好"){failure=nil}
            }message:{Text(failure ?? "")}
            .frame(minWidth:800,minHeight:536)
    }
    @ViewBuilder private var general:some View {
        StudioSectionTitle("标题")
        TextField("图题",text:$data.title).focused($field,equals:0)
        TextField("横轴标题",text:$data.xTitle).focused($field,equals:1)
        TextField("纵轴标题",text:$data.yTitle).focused($field,equals:2)
        Text("使用 $…$ 标记公式，如 $P_{LV}$").font(.caption).foregroundStyle(.secondary)
        Toggle("网格线",isOn:$data.grid)
        Toggle("显示图例",isOn:$data.legend)
        if data.legend {
            HStack{
                Button("左上"){data.legendX=0;data.legendY=0}
                Button("右上"){data.legendX=1;data.legendY=0}
                Button("左下"){data.legendX=0;data.legendY=1}
                Button("右下"){data.legendX=1;data.legendY=1}
            }.controlSize(.small)
        }
        Picker("字体",selection:$data.font) {
            ForEach(["Helvetica Neue","Arial","Times New Roman","Menlo","Georgia","PingFang SC"],id:\.self){Text($0).tag($0)}
        }
        Stepper("字号 \(Int(data.fontSize))",value:$data.fontSize,in:8...30)
        HStack {
            ColorPicker("画布",selection:color($data.paper),supportsOpacity:false)
            ColorPicker("坐标与文字",selection:color($data.ink),supportsOpacity:false)
        }
        Divider()
        StudioSectionTitle("导出尺寸","像素")
        HStack {
            TextField("宽",value:$width,format:.number.grouping(.never))
            Text("×")
            TextField("高",value:$height,format:.number.grouping(.never))
        }
    }
    @ViewBuilder private var curves:some View {
        if data.lines.indices.contains(curve) {
            Picker("曲线",selection:$curve){
                ForEach(data.lines.indices,id:\.self){i in Text(data.lines[i].name).tag(i)}
            }
            TextField("图例",text:$data.lines[curve].name).focused($field,equals:3)
            Toggle("显示曲线",isOn:$data.lines[curve].visible)
            ColorPicker("颜色",selection:color($data.lines[curve].color),supportsOpacity:false)
            Picker("线型",selection:$data.lines[curve].style){
                Text("实线").tag("solid");Text("虚线").tag("dash");Text("点线").tag("dot");Text("点划线").tag("dashdot")
            }
            Text("线宽  \(studioFormat(data.lines[curve].width,3))")
            Slider(value:$data.lines[curve].width,in:0...9,step:0.25)
            Text("标记半径  \(studioFormat(data.lines[curve].marker,3))")
            Slider(value:$data.lines[curve].marker,in:0...9,step:0.25)
        }
    }
    @ViewBuilder private var axes:some View {
        ForEach([0,2],id:\.self){i in
            Text(i==0 ? "横轴范围":"纵轴范围")
            HStack{TextField("最小",text:$range[i]);Text("—");TextField("最大",text:$range[i+1])}
        }
        Text("自定义刻度")
        TextField("横轴刻度",text:$xticks)
        TextField("纵轴刻度",text:$yticks)
        Text("用空格或逗号分隔。留空自动生成。").font(.caption).foregroundStyle(.secondary)
        HStack{Button("读取视野",action:readBounds);Button("应用坐标",action:applyRange)}
    }
    @ViewBuilder private var notes:some View {
        HStack {
            ForEach([true,false],id:\.self){vertical in
                Button(vertical ? "＋ 竖线":"＋ 文字"){
                    let b=data.extent
                    data.notes.append(PlotNote(vertical:vertical,x:b.left+0.5*b.dx,y:b.bottom+0.5*b.dy,label:vertical ? "":"标注"))
                    note=data.notes.count-1
                }
            }
        }
        if data.notes.indices.contains(note) {
            Picker("标注",selection:$note) {
                ForEach(data.notes.indices,id:\.self){i in Text("\(i+1) · "+(data.notes[i].vertical ? "竖线":"文字")).tag(i)}
            }
            TextField("标注文字",text:$data.notes[note].label).focused($field,equals:4)
            HStack {Text("X");TextField("横坐标",value:$data.notes[note].x,format:.number.precision(.significantDigits(1...12)))}
            if !data.notes[note].vertical {
                HStack {Text("Y");TextField("纵坐标",value:$data.notes[note].y,format:.number.precision(.significantDigits(1...12)))}
            }
            ColorPicker("颜色",selection:color($data.notes[note].color),supportsOpacity:false)
            Button("删除标注",role:.destructive){data.notes.remove(at:note);note=0}
        }
    }
}
