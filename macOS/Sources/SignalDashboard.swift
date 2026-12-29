import SwiftUI

struct SignalDashboard:View {
    @ObservedObject var model:CardioStore
    @State private var search=""
    @State private var chart=PlotSpec()
    @State private var a=0
    @State private var b=0
    @State private var nextB=false
    private var measure:Bool {model.measuring}
    @State private var audit=false
    @State private var measured=0
    private var measuredLine:PlotLine? {chart.lines.indices.contains(measured) ? chart.lines[measured]:chart.lines.first}
    @FocusState private var focused:Bool
    private var traces:[SJ] {
        model.output["traces"].items.filter {row in
            search.isEmpty || [row["name"],row["caption"],row["unit"]].map(\.text).joined(separator:" ").localizedCaseInsensitiveContains(search)
        }
    }
    private var sourceID:String {
        let sources=model.comparisons.map{$0["folder"].text}
        return ([model.output["folder"].text,model.scale.rawValue]+model.channelNames+sources).joined(separator:"|")
    }
    private var drawing:PlotSpec {
        var result=chart
        if measure,let t=measuredLine,t.x.indices.contains(a),t.x.indices.contains(b){
            result.notes=[
                PlotNote(vertical:true,x:t.x[a],y:0,label:"A",color:"#078F88"),
                PlotNote(vertical:true,x:t.x[b],y:0,label:"B",color:"#D97E19")]
        }
        return result
    }
    private func rebuild(){
        let lines=model.series()
        let axis=model.phaseAxis ? "周期相位 (s)":"时间 (s)"
        chart=PlotSpec(xTitle:axis,yTitle:lines.first?.unit ?? "",lines:lines)
        measured=0;a=0;b=max(0,(lines.first?.count ?? 1)-1);nextB=false
    }
    private func select(_ x:Double,_ shift:Bool) {
        guard let line=measuredLine else {return}
        let index=line.nearest(x)
        if shift || nextB {b=index;nextB=false}else{a=index;nextB=true}
        model.measuring=true
    }
    var body:some View {
        Group {
            if !model.hasOutput {StudioEmpty("没有计算结果","chart.xyaxis.line","按 F5 运行当前工程，或从历史记录载入曲线。")}
            else {
                StudioPanes(hideRight:true,leading:245,minimumCenter:610){
                    channelList
                }center:{
                    VStack(alignment:.leading,spacing:14) {
                        HStack{
                            Text(model.output["status"].text).font(.headline).lineLimit(2)
                                .foregroundStyle(model.diagnostic ? Color.orange:Color.primary)
                            Spacer()
                            Picker("单位",selection:$model.scale){
                                ForEach(SignalUnits.allCases,id:\.self){Text($0.rawValue).tag($0)}
                            }.frame(width:190).labelsHidden().pickerStyle(.segmented)
                        }
                        if model.diagnostic,!model.stale {
                            HStack(spacing:10){
                                let cycle=model.output["zeroCycle"]
                                if let error=cycle["beat_error"].double,let tolerance=cycle["tol"].double {
                                    Text("相邻拍误差 \(studioFormat(error)) · 容差 \(studioFormat(tolerance))")
                                        .monospacedDigit().lineLimit(1).minimumScaleFactor(0.8)
                                }else{Text("尚未达到连续稳定拍数")}
                                Spacer()
                                Button("检查求解设置…"){model.panel = .solver}.controlSize(.small)
                            }.font(.callout)
                        }
                        if !model.output["steps"].isNull {Text(model.output["steps"]["summary"].text).foregroundStyle(.secondary)}
                        toolbar
                        if chart.lines.isEmpty {
                            StudioEmpty("选择一个数据通道","waveform","单击通道替换曲线，使用加号叠加最多四条同单位曲线。")
                        }else{
                            StudioPlot(spec:drawing,pick:select,change:{value in chart.view=value.view;chart.legendX=value.legendX;chart.legendY=value.legendY})
                                .frame(minHeight:205).clipShape(RoundedRectangle(cornerRadius:10))
                                .overlay(RoundedRectangle(cornerRadius:10).stroke(.separator))
                            if measure,let line=measuredLine,line.count>0 {
                                MeasurementControls(spec:drawing,selection:$measured,a:$a,b:$b,periodic:model.phaseAxis,failed:{model.failure=$0})
                            }
                            else if let line=chart.lines.first {summary(line)}
                        }
                    }.padding(18).frame(minWidth:610,maxWidth:.infinity)
                }right:{EmptyView()}
            }
        }.onAppear{rebuild()}.onChange(of:sourceID){_,_ in rebuild()}
            .onReceive(NotificationCenter.default.publisher(for:.studioFindChannel)){_ in focused=true}
            .sheet(isPresented:$audit){
                if model.output["zeroCycle"].isNull {periodicAudit}
                else {ZeroCyclePanel(model:model){audit=false}}
            }
    }
    private var channelList:some View {
        let list=traces
        return VStack(alignment:.leading,spacing:10){
            StudioSectionTitle("结果通道","\(list.count)").padding(.top,14).padding(.horizontal,12)
            TextField("查找名称、物理量或单位",text:$search).focused($focused)
                .textFieldStyle(.roundedBorder).padding(.horizontal,10)
            if model.output["canCompareRegulation"].flag {
                Button{model.compareRegulation()}label:{
                    Label(model.regulationStudy.isNull ? "计算调节对照":"查看调节对照",systemImage:"chart.xyaxis.line")
                        .frame(maxWidth:.infinity)
                }.buttonStyle(.borderedProminent).disabled(model.running).padding(.horizontal,10)
                    .help("按本次运行快照关闭反馈，另算一组并保留原画布与结果。")
            }
            if model.output["traces"].items.contains(where:{$0["name"].text.hasSuffix("_updates")}) {
                HStack(spacing:6){
                    Button("阻力"){search="_Rdc"}
                    Button("半径"){search="_radius_ratio"}
                    Button("更新"){search="_updates"}
                    Button{search=""}label:{Image(systemName:"xmark.circle")}.help("清除筛选")
                }.controlSize(.small).padding(.horizontal,10)
            }
            ScrollView{
                LazyVStack(spacing:3) {
                    ForEach(list.indices,id:\.self){i in
                        let t=list[i],name=t["name"].text
                        let index=model.channelNames.firstIndex(of:name)
                        HStack(spacing:6){
                            Button{model.chooseChannel(name,add:false)}label:{
                                VStack(alignment:.leading,spacing:3){
                                    Text(t["caption"].text).lineLimit(1).truncationMode(.middle)
                                    let converted=model.scale.conversion(t["unit"].text)
                                    Text(studioFormat(t["mean"].value*converted.factor,5)+" "+converted.label)
                                        .font(.caption.monospacedDigit()).foregroundStyle(.secondary)
                                }.frame(maxWidth:.infinity,alignment:.leading).contentShape(Rectangle())
                            }.help(name)
                            Button{model.chooseChannel(name,add:true)}label:{
                                Image(systemName:index==nil ? "plus.circle":"checkmark.circle.fill").font(.body)
                                    .foregroundStyle(index.map{Color(nsColor:NSColor(studio:PlotLine.palette[$0%8]))} ?? Color.secondary)
                            }.help(index==nil ? "叠加曲线":"移除曲线")
                        }.buttonStyle(.plain).padding(8)
                            .background(index==nil ? Color.clear:Color.accentColor.opacity(0.11),in:RoundedRectangle(cornerRadius:7))
                    }
                }.padding(.horizontal,8)
            }
            Divider()
            Text("点击替换 · ＋ 叠加同单位通道").font(.caption).foregroundStyle(.secondary).padding([.horizontal,.bottom],12)
        }.background(.bar)
    }
    private var toolbar:some View {
        HStack(spacing:8){
            Toggle("测量",isOn:$model.measuring).toggleStyle(.button)
            Button("适应数据"){chart.view=nil}
            Button("独立绘图"){FigureController.show(drawing)}
            Button("导出 CSV…"){
                do{
                    let csv=PlotSpec.csv(chart.lines,axis:model.phaseAxis ? "phase_s":"time_s")
                    try StudioFiles.write(Data(csv.utf8),name:"曲线.csv")
                }catch{model.failure=error.localizedDescription}
            }
            Spacer()
            if model.channelNames.count+model.comparisons.count>1 {
                Menu("清除叠加"){
                    Button("保留主曲线"){model.comparisons=[];model.channelNames=Array(model.channelNames.prefix(1))}
                    ForEach(model.comparisons.map{$0["folder"].text},id:\.self){id in
                        Button("移除 "+URL(fileURLWithPath:id).lastPathComponent){
                            model.comparisons.removeAll{$0["folder"].text==id}
                        }
                    }
                }.fixedSize()
            }
            Button("历史对比"){model.runs()}.disabled(model.running || model.channelNames.isEmpty || model.channelNames.count+model.comparisons.count>=4)
            if !model.output["audit"].isNull || !model.output["zeroCycle"].isNull {Button("收敛检查"){audit=true}}
            if model.output["profiles"].flag {Button("沿程场"){model.panel = .profiles}}
        }.controlSize(.small)
    }
    private func value(_ name:String,_ text:String)->some View{
        VStack(alignment:.leading,spacing:4){
            Text(name).font(.caption).foregroundStyle(.secondary)
            Text(text).font(.system(.body,design:.monospaced)).lineLimit(1).minimumScaleFactor(0.75).textSelection(.enabled)
        }.frame(maxWidth:.infinity,alignment:.leading)
    }
    private func summary(_ line:PlotLine)->some View{
        HStack{
            value("采样数","\(line.count)")
            value("最小值",studioFormat(line.y.min() ?? 0))
            value("最大值",studioFormat(line.y.max() ?? 0))
            value("均值",studioFormat(line.y.reduce(0,+)/Double(max(1,line.count))))
            value("单位",line.unit)
        }
    }
    private var periodicAudit:some View {
        let data=model.output["audit"],rows=data["rows"].items
        return VStack(alignment:.leading,spacing:14){
            StudioSectionTitle("周期收敛检查",data["converged"].flag ? "已收敛":"未收敛")
            Text(data["summary"].text).foregroundStyle(.secondary)
            List(rows.indices,id:\.self){i in
                let row=rows[i]
                HStack{
                    value("拍数",row["cycle"].text)
                    value("稳定拍数",row["stable"].text)
                    value("最大误差",row["worst"].isNull ? "—":studioFormat(row["worst"].value))
                    value("相位",row["phase"].text)
                    value("接受 / 拒绝",row["accepted"].text+" / "+row["rejected"].text)
                    value("守恒残差",studioFormat(row["budget"].value))
                    Button(row["channel"].text.isEmpty ? "基准拍":row["channel"].text) {
                        model.chooseChannel(row["channel"].text,add:false);audit=false
                    }.disabled(row["channel"].text.isEmpty).frame(width:148)
                }.padding(.vertical,4)
            }
            HStack{Spacer();Button("关闭"){audit=false}.keyboardShortcut(.cancelAction)}
        }.padding(20).frame(width:852,height:490)
    }
}
extension Notification.Name {
    static let studioFindChannel=Notification.Name("org.eonstudio.findChannel")
}

struct MeasurementControls:View {
    let spec:PlotSpec
    @Binding var selection:Int
    @Binding var a:Int
    @Binding var b:Int
    let periodic:Bool
    var failed:(String)->Void
    private func export(_ line:PlotLine,image:Bool){
        do{
            let data=image ? try PlotDrawing.measurementImage(spec,line:line,a:a,b:b):try line.measurementCSV(a,b,periodic:periodic)
            try StudioFiles.write(data,name:image ? "测量.png":"测量.csv")
        } catch {failed(error.localizedDescription)}
    }
    private func reading(_ label:String,_ value:Double,subtitle:String="")->some View {
        VStack(alignment:.leading,spacing:3){
            Text(label).font(.caption).foregroundStyle(.secondary)
            Text(studioFormat(value,7)).lineLimit(1).minimumScaleFactor(0.7)
            if !subtitle.isEmpty {Text(subtitle).font(.caption2).foregroundStyle(.secondary)}
        }.frame(maxWidth:.infinity,alignment:.topLeading).monospacedDigit().textSelection(.enabled)
    }
    var body:some View {
        if spec.lines.indices.contains(selection){
            let line=spec.lines[selection]
            if let m=line.measure(a,b) {
                VStack(alignment:.leading,spacing:9){
                    HStack{
                        Picker("测量通道",selection:$selection){
                            ForEach(spec.lines.indices,id:\.self){index in Text(spec.lines[index].name).tag(index)}
                        }.labelsHidden().frame(maxWidth:168)
                        Stepper("A  "+studioFormat(line.x[a],6)+" s",value:$a,in:0...(line.count-1))
                        Stepper("B  "+studioFormat(line.x[b],6)+" s",value:$b,in:0...(line.count-1))
                        Spacer()
                        Button("全段"){a=0;b=line.count-1}
                        Menu("导出测量"){
                            Button("统计 CSV…"){export(line,image:false)}
                            Button("视图与读数 PNG…"){export(line,image:true)}
                        }.fixedSize()
                    }.controlSize(.small)
                    HStack(alignment:.top,spacing:7){
                        reading("A",line.y[a]);reading("B",line.y[b])
                        reading("Δt (s)",m.dt);reading("Δy",m.dy)
                        reading("最小",m.low,subtitle:studioFormat(m.minTime,5)+" s")
                        reading("最大",m.high,subtitle:studioFormat(m.maxTime,5)+" s")
                        reading("均值",m.mean,subtitle:"\(m.count) 点")
                        reading("峰峰值",m.range,subtitle:line.unit)
                    }
                }.help("点按曲线交替移动游标，按住 ⇧ 移动 B。数值取自完整采样。")
            }
        }
    }
}

struct ZeroCyclePanel:View {
    @ObservedObject var model:CardioStore
    let close:()->Void
    private var data:SJ {model.output["zeroCycle"]}
    private func number(_ field:String)->String {
        if let v=data[field].double,v.isFinite{return studioFormat(v,8)}
        return "—"
    }
    private var channel:String {data["beat_error_channel"].text}
    private var norm:String {
        switch data["cycle_norm"].text {
        case "peak":return "峰值归一化"
        case "relative_l2":return "相对 L²"
        default:return data["cycle_norm"].text
        }
    }
    private func item(_ title:String,_ text:String)->some View {
        VStack(alignment:.leading,spacing:4){
            Text(title).font(.callout).foregroundStyle(.secondary)
            Text(text.isEmpty ? "—":text).font(.system(.body,design:.monospaced)).textSelection(.enabled)
                .lineLimit(1).truncationMode(.middle).help(text)
        }.frame(maxWidth:.infinity,alignment:.leading)
    }
    var body:some View {
        VStack(alignment:.leading,spacing:17){
            HStack{
                Text("0D 周期收敛检查").font(.title2.bold())
                Spacer()
                if model.diagnostic {
                    Label("未收敛，仅供诊断",systemImage:"exclamationmark.triangle.fill").foregroundStyle(.orange)
                }else{
                    Label("已达到周期判据",systemImage:"checkmark.circle.fill").foregroundStyle(.green)
                }
            }
            Text("相邻两拍在同一相位比较，显示误差最大的通道。").foregroundStyle(.secondary)
            HStack{
                item("最大误差",number("beat_error"))
                item("收敛容差",number("tol"))
                item("误差最大通道",channel)
            }.padding(15).background(.quaternary.opacity(0.55),in:RoundedRectangle(cornerRadius:10))
            HStack{
                item("实际拍数",data["cycles"].text)
                item("允许拍数",data["min_cycles"].text+" – "+data["max_cycles"].text)
                item("连续达标 / 要求",data["stable_cycles"].text+" / "+data["required_stable_cycles"].text)
            }
            HStack{
                item("误差范数",norm)
                item("每拍步数",data["steps_per_cycle"].text)
                item("时间步长 (s)",number("dt_s"))
            }
            HStack{
                item("积分器",data["integrator"].text)
                item("最大容积漂移 (mL)",number("volume_max_drift_ml"))
                Spacer().frame(maxWidth:.infinity)
            }
            StudioNotice(text:"误差严格小于容差才累计一次达标。达到最少拍数且连续达标次数满足要求后，求解器才报告收敛。容积漂移单独记录。")
            Divider()
            HStack{
                if !channel.isEmpty && model.output["traces"].items.contains(where:{$0["name"].text==channel}) {
                    Button("查看 "+channel){model.chooseChannel(channel,add:false);close()}
                }
                Spacer()
                Button("关闭",action:close).keyboardShortcut(.cancelAction)
            }
        }.padding(22).frame(width:606)
    }
}
