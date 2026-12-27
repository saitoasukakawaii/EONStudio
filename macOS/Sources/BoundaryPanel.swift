import SwiftUI

struct BoundaryPanel:View {
    @ObservedObject var model:CardioStore
    @State var signal:SJ
    private let kind:String
    init(model:CardioStore) {
        self.model=model
        let data=model.selected
        if data["type"].text=="Pressure" {
            kind="BC_pressure"
            _signal=State(initialValue:BoundaryForm.constant(kind,value:data["params"]["P"].value))
        }else{
            kind=data["type"].text;_signal=State(initialValue:data["params"])
        }
    }
    private func apply(){
        guard let i=model.nodes.firstIndex(where:{$0["id"].text==model.selectedID}) else{return}
        var next=model.state
        next["canvas"]["nodes"][i]["type"] = .string(kind)
        next["canvas"]["nodes"][i]["params"]=signal
        model.commit(next,close:true)
    }
    var body:some View {
        CardioDialog(model:model,title:model.block["title"].text+" · "+model.selected["id"].text,subtitle:"预览采用求解器实际读取的采样值。时间用秒表示。",submit:apply,width:870,height:609){
            BoundaryForm(model:model,signal:$signal,kind:kind)
        }
    }
}

struct BoundaryForm:View {
    @ObservedObject var model:CardioStore
    @Binding var signal:SJ
    var kind:String
    var tree=false
    @State private var graph=PlotSpec()
    @State private var issue:String?
    @State private var names=[String]()
    @State private var name=""
    @State private var library=false
    @State private var askDelete=false
    @State private var working=false
    @State private var message=""
    static func constant(_ kind:String,value:Double?=nil)->SJ {
        let unit=kind=="BC_pressure" ? "mmHg":kind=="BC_flow" ? "mL/s":"m/s"
        return ["unit":.string(unit),"constant":.number(value ?? (kind=="BC_pressure" ? 75:0)),"text":"","repeat":false,"method":"linear","harmonics":1]
    }
    private var period:Double {
        let rate=model.state["canvas"]["settings"]["hr"].double ?? 75
        return rate>0 ? 60/rate:0.8
    }
    private var units:[String] {model.library["boundaries"][kind].items.map(\.text)}
    private var curveMode:Binding<Bool> {
        Binding(get:{signal["constant"].isNull},set:{ mode in
            if mode {
                let value=signal["constant"].text
                if signal["text"].text.isEmpty {signal["text"] = .string("time_s,value\n0,\(value)\n\(period),\(value)")}
                signal["constant"] = .null;signal["repeat"] = true
            } else {
                let number=signal["text"].text.split(separator:"\n").compactMap {Double($0.split(separator:",").last ?? "")}.first ?? 0
                signal["constant"] = .number(number);signal["repeat"] = false
            }
        })
    }
    private func clean()->SJ {signal.with("auto",.null).with("load",.null)}
    private func args(_ unit:String?=nil,adapt:Bool=false)->SJ {
        var data:SJ=["kind":.string(kind),"params":clean()]
        if let unit {data["unit"] = .string(unit)}
        if adapt {data["period"] = .number(period)}
        return data
    }
    private func convert(_ unit:String?=nil,adapt:Bool=false){
        let request=args(unit,adapt:adapt)
        working=true
        Task {
            defer{working=false}
            do{
                let result=try await model.service.request("signal",request)
                signal=result["parameters"];issue=nil
            }catch{issue=error.localizedDescription}
        }
    }
    private func preview()async {
        let data=args()
        do {
            try await Task.sleep(for:.milliseconds(215))
            let sample=try await model.service.request("signal",data)
            try Task.checkCancellation()
            let points=sample["samples"].items
            var lines=[PlotLine("求解输入",points.map{$0[0].value},points.map{$0[1].value})]
            if curveMode.wrappedValue {
                let raw=signal["text"].text.split(whereSeparator:\.isNewline).compactMap{row -> (Double,Double)? in
                    let cols=row.split(separator:",")
                    guard cols.count==2,let x=Double(cols[0].trimmingCharacters(in:.whitespaces)),
                          let y=Double(cols[1].trimmingCharacters(in:.whitespaces)) else{return nil}
                    return (x,y)
                }
                var marks=PlotLine("原始采样",raw.map{$0.0},raw.map{$0.1},index:1)
                marks.width=0;marks.marker=raw.count>200 ? 1:2.7;lines.append(marks)
            }
            graph=PlotSpec(yTitle:signal["unit"].text,lines:lines);issue=nil
        }catch{if !Task.isCancelled{issue=error.localizedDescription;graph=PlotSpec()}}
    }
    private func wave(_ action:String) {
        var item=clean()
        for key in ["repeat","constant"]{item[key] = .null}
        let body:SJ=["action":.string(action),"name":.string(name),"wave":item]
        working=true;message=""
        Task {
            defer{working=false}
            do{
                let result=try await model.service.request("waves",["body":body])
                if action=="get" {
                    guard units.contains(result["wave"]["unit"].text) else {throw StudioFailure("波形的物理量与此边界不匹配")}
                    signal=result["wave"].with("repeat",true);library=false
                }else{
                    names=result["names"].items.map(\.text)
                    if action=="delete" {name="";message="已删除"}
                    if action=="save" {message="波形已保存"}
                }
            }catch{message=error.localizedDescription}
        }
    }
    var body:some View {
        HSplitView{
            VStack(alignment:.leading,spacing:12) {
                Picker("输入方式",selection:curveMode){
                    Text("常数").tag(false);Text("采样序列").tag(true)
                }.labelsHidden().pickerStyle(.segmented)
                Picker("单位",selection:Binding(get:{signal["unit"].text},set:{convert($0)})){
                    ForEach(units,id:\.self){Text($0).tag($0)}
                }
                if curveMode.wrappedValue {
                    Picker("拟合",selection:$signal.field("method").text){
                        ForEach(["linear","quadratic","spline","fourier"],id:\.self){method in
                            Text(model.library["methods"][method].text).tag(method)
                        }
                    }
                    if signal["method"].text=="fourier" {
                        Stepper("谐波数 \(signal["harmonics"].int)",
                            value:Binding(get:{signal["harmonics"].int},set:{signal["harmonics"] = .integer($0)}),in:1...32)
                    }
                    if tree {Toggle("周期重复",isOn:$signal.field("repeat").flag)}
                    HStack{
                        Button("导入 CSV…"){
                            if let url=StudioFiles.pick(["csv","txt"]){
                                do{signal["text"] = .string(try StudioFiles.read(url))}
                                catch{issue=error.localizedDescription}
                            }
                        }
                        Button("匹配心率"){convert(adapt:true)}
                        Button("波形库…"){library=true;wave("list")}
                    }.controlSize(.small)
                    TextEditor(text:$signal.field("text").text).font(.system(.body,design:.monospaced))
                        .frame(minHeight:120).border(.separator)
                    Text("time_s,value · 每行一个点，从 0 秒开始。").font(.caption).foregroundStyle(.secondary)
                }else{
                    ScalarField("恒定值",$signal.field("constant"),units:signal["unit"].text)
                    Spacer()
                }
            }.padding(16).frame(minWidth:290,idealWidth:315,maxWidth:385)
            VStack(alignment:.leading,spacing:14){
                StudioSectionTitle("求解输入预览","心动周期 \(studioFormat(period)) s")
                if graph.lines.isEmpty {
                    StudioEmpty("尚无可用波形","waveform","输入常数或有效的采样序列后自动预览。")
                } else {
                    StudioPlot(spec:graph).clipShape(RoundedRectangle(cornerRadius:8))
                    HStack{
                        Text("\(graph.lines[0].count) 个采样点").foregroundStyle(.secondary)
                        Spacer()
                        Button("导出采样…") {
                            do{try StudioFiles.write(Data(PlotSpec.csv([graph.lines[0]]).utf8),name:"边界信号.csv")}
                            catch{issue=error.localizedDescription}
                        }
                    }
                }
                if let issue {StudioNotice(text:issue,warning:true)}
            }.padding(16).frame(minWidth:320)
        }.disabled(working)
            .task(id:signal){await preview()}
            .sheet(isPresented:$library){waveLibrary}
    }
    private var waveLibrary:some View {
        VStack(alignment:.leading,spacing:14){
            Text("本地波形库").font(.title2.bold())
            List(names,id:\.self){item in Button(item){name=item}.buttonStyle(.plain)}
            TextField("波形名称",text:$name)
            if !message.isEmpty {Text(message).foregroundStyle(.secondary)}
            HStack{
                Button("载入"){wave("get")}.disabled(!names.contains(name))
                Button("保存当前波形"){wave("save")}.disabled(name.isEmpty)
                Button("删除",role:.destructive){askDelete=true}.disabled(!names.contains(name))
                Spacer()
                Button("关闭"){library=false}
            }.disabled(working)
        }.padding(20).frame(width:478,height:425)
            .confirmationDialog("删除“\(name)”？",isPresented:$askDelete){
                Button("删除",role:.destructive){wave("delete")}
            }
    }
}
