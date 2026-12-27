import SwiftUI
import AppKit

struct WavePanel:View {
    @ObservedObject var model:CardioStore
    var body:some View {ResearchPanel(model:model,wavesOnly:true)}
}

enum Experiment {
    static let notes:[String:String]=[
        "heart":"心脏、瓣膜与 55 段动脉联算 20 拍。图中显示末拍，入口波强度取时间导数。",
        "periodic":"在给定入口流量下，对照当前末端和匹配末端的线性频域响应。",
        "paths":"在五段树中跟踪多次反射。首段中点的每个样本为同一时刻各到达波的增益之和。",
        "fit":"以首点压力为初值，出口压力为零。可直接运行示例，或导入 time_s,pressure_mmhg,flow_ml_s 三列数据。区间流量取左端值。",
        "micro":"动静脉配对树接入理想容积泵。节点 2 为入床流量，节点 3 取负代表回流。血量仅统计显式 1D 血管。",
        "heart-loss":"联算心脏和等效狭窄。比较不同损失系数下的压力和流量。",
        "lesion":"指定狭窄长度和中心面积比，比较病变管和直管。可自定义周期入口和下游负载。",
        "zero-arm":"集总上臂气囊与肱动脉联算，可检查跨壁压。",
        "zero-wrist":"集总腕带模型中，桡动脉与尺动脉共用气囊。",
        "one-arm":"在肱动脉受压段两端进行节点黎曼求解。",
        "one-wrist":"桡动脉和尺动脉共用气囊，自动求解受压段两端的节点状态。",
        "branch":"分析受压段与下游分叉之间的响应，按总压差筛选异常。",
        "liang-reflection":"三段树合成入口，对照开放和全反射末端的肱动脉端面压力及流量。",
        "liang-arm":"16 cm 袖带，对照组壁参数，含黏弹性和气囊迭代。加速加载 8 秒。",
        "liang-lumped":"肱动脉集总近似，含变阻力、黏弹性、气囊反馈和自适应 RK4 子步。",
        "liang-segmented":"7 个独立储血腔共用气囊，比较两端腔压、中心容积和流入流出。",
        "liang-contact":"试验性截面闭塞。相邻面积比均低于 0.15 时关闭，达到 0.23 时全开。阈值未经实测标定。",
        "liang-loop":"心脏、肺循环和体循环双向耦合三段上臂动脉，加载 8 拍。",
        "liang-zero-loop":"0D 三腔袖带与 1D 血管串联，记录中心容积、跨壁压、心室容积和血量漂移。",
        "liang-tree":"左肱动脉袖带、28 个外周床和心肺循环。12 拍加速加载，完整数据保存在 output 目录。",
        "wave":"按上游、病变处、下游的顺序导入三组压力和流量，或使用当前计算结果。分析传播和反射，并可回放压降。",
        "wave-track":"沿当前工程中的血管树跟踪波路径。可指定必经节点。",
        "wave-beat":"基于已计算的血管树，在选定周期上分析波强度、反射事件和储库压力。未设置的可选参数由引擎处理。"
    ]
    static func defaults(_ mode:SJ)->SJ {
        var input:SJ=["kind":mode["key"]]
        for f in mode["fields"].items where !f["value"].isNull { input[f["key"].text]=f["value"] }
        return input
    }
    static func plot(_ data:SJ)->PlotSpec {
        let labels=data["Legend"].text.components(separatedBy:"  /  ")
        let x=data["X"].numbers
        var lines=[PlotLine(labels.first?.isEmpty==false ? labels[0]:data["Name"].text,x,data["Y"].numbers)]
        if !data["Z"].items.isEmpty {
            lines.append(PlotLine(labels.count>1 ? labels[1]:"参考",x,data["Z"].numbers,index:1))
        }
        return PlotSpec(title:data["Name"].text,xTitle:data["XLabel"].text,yTitle:data["YLabel"].text,lines:lines)
    }
}

struct ResearchPanel:View {
    @ObservedObject var model:CardioStore
    var wavesOnly=false
    @State private var group=""
    @State private var key=""
    @State private var draft:SJ=[:]
    @State private var probes=Array(repeating:"",count:6)
    @State private var result:SJ=[:]
    @State private var index=0
    @State private var spec=PlotSpec()
    @State private var savedInputs:SJ=[:]
    @State private var savedProbes:[String]=[]
    @State private var tables=false
    var experiments:[SJ]{model.library["experiments"].items}
    var modes:[SJ]{experiments.filter{$0["group"].text==group}}
    var mode:SJ {modes.first{$0["key"].text==key} ?? .null}
    var report:SJ {result["report"]}
    var charts:[SJ]{report["Plots"].items}
    var usingProbes:Bool {key=="wave" && draft["useProbes"].flag}
    func channels(_ unit:String)->[String]{
        model.output["traces"].items.filter{$0["unit"].text==unit}.map{$0["name"].text}
    }
    var body:some View {
        CardioDialog(model:model,title:wavesOnly ? "波分析":"研究工具",
                     subtitle:"\(model.title)   ·   本机数值计算   ·   每次运行独立保留输入和结果",width:976,height:640) {
            HStack(spacing:0){
                VStack(alignment:.leading,spacing:12){
                    if !wavesOnly {
                        Picker("专题",selection:$group){
                            ForEach(["心脏与血管","袖带","Liang 模型","波分析"],id:\.self){Text($0).tag($0)}
                        }
                    }
                    Picker("试验",selection:$key){
                        ForEach(modes.indices,id:\.self){i in Text(modes[i]["title"].text).tag(modes[i]["key"].text)}
                    }.pickerStyle(.menu)
                    Divider()
                    ScrollView {
                        VStack(alignment:.leading,spacing:13) {
                            Text(Experiment.notes[key] ?? "").font(.callout).foregroundStyle(.secondary)
                                .fixedSize(horizontal:false,vertical:true)
                            if ["wave-track","wave-beat","wave"].contains(key) && model.stale {
                                Text("计算结果来自此前的工程快照。").font(.callout).foregroundStyle(.orange)
                            }
                            ForEach(mode["fields"].items.indices,id:\.self){i in field(mode["fields"][i])}
                        }.padding(.horizontal,2).padding(.vertical,5)
                    }.id(key)
                    Divider()
                    HStack {
                        Button("恢复默认"){select()}
                        Spacer()
                        Button("运行试验",action:run).buttonStyle(.borderedProminent)
                            .keyboardShortcut("r",modifiers:.command).disabled(mode.isNull)
                    }
                }.padding(16).frame(width:353)
                Divider()
                if charts.isEmpty {
                    StudioEmpty(mode["title"].text,"waveform.path.ecg","配置参数后运行试验。曲线可以单独打开，编辑图例、坐标与标注。")
                } else {chartArea}
            }
        }.onAppear {
            group=wavesOnly ? "波分析":"心脏与血管"
            key=wavesOnly ? "wave":"heart";select()
        }.onChange(of:group){old,_ in
            if !old.isEmpty {key=modes.first?["key"].text ?? "";select()}
        }.onChange(of:key){_,_ in select()}
            .sheet(isPresented:$tables){TaskTables(model:model,folder:result["folder"].text)}
    }
    private var chartArea:some View {
        VStack(alignment:.leading,spacing:12) {
            Text(report["Summary"].text).font(.headline).textSelection(.enabled).lineLimit(4).help(report["Summary"].text)
            if savedInputs != draft || (usingProbes && savedProbes != probes) {
                Label("输入已修改，图中仍为上次结果。",systemImage:"clock").foregroundStyle(.orange)
            }
            HStack{
                Picker("曲线",selection:$index){
                    ForEach(charts.indices,id:\.self){j in Text(charts[j]["Name"].text).tag(j)}
                }.labelsHidden().onChange(of:index){_,_ in redraw()}
                Button{index-=1}label:{Image(systemName:"chevron.left")}.disabled(index==0)
                Text("\(index+1) / \(charts.count)").monospacedDigit()
                Button{index+=1}label:{Image(systemName:"chevron.right")}.disabled(index>=charts.count-1)
            }
            StudioPlot(spec:spec,change:{spec=$0}).clipShape(RoundedRectangle(cornerRadius:8))
                .overlay(RoundedRectangle(cornerRadius:8).stroke(.separator))
            HStack{
                Button("结果目录"){NSWorkspace.shared.open(URL(fileURLWithPath:result["folder"].text))}
                Button("数据表…"){tables=true}
                Spacer()
                Button("导出 PNG…"){
                    do{
                        let image=try PlotDrawing.export(spec,width:1600,height:930,format:"png")
                        try StudioFiles.write(image,name:"\(key)-\(index+1).png")
                    }catch{model.failure=error.localizedDescription}
                }
                Button("导出 CSV…"){
                    do {try StudioFiles.write(Data(PlotSpec.csv(spec.lines,axis:spec.xTitle).utf8),name:"\(key)-\(index+1).csv")}
                    catch {model.failure=error.localizedDescription}
                }
                Button("编辑图形…"){FigureController.show(spec)}
            }
        }.padding(16)
    }
    @ViewBuilder private func field(_ f:SJ)->some View {
        let name=f["key"].text, label=f["label"].text
        let value=$draft.field(name)
        switch f["type"].text{
        case "file":
            if name != "model" || !usingProbes {
                HStack{
                    Button(label+"…"){if let url=StudioFiles.pick(["csv","txt"]){value.wrappedValue = .string(url.path)}}
                    if !draft[name].isNull {
                        Text(URL(fileURLWithPath:draft[name].text).lastPathComponent).lineLimit(1).truncationMode(.middle).help(draft[name].text)
                        Button{draft[name] = .null}label:{Image(systemName:"xmark.circle")}.buttonStyle(.plain)
                    }
                }
            }
        case "bool":
            Toggle(label,isOn:value.flag)
            if name=="useProbes" && usingProbes {probeChoices}
        case "calibration","nonlinear":
            Picker(label,selection:Binding(get:{draft[name].int},set:{draft[name] = .integer($0)})){
                Text("基础模型").tag(0)
                if name=="calibration" && key=="liang-tree"{Text("标定参数").tag(1)}
                Text("非线性组织").tag(2)
                if key=="liang-tree"{
                    Text("非线性组织与刚度").tag(3)
                    Text("末端反射").tag(4)
                    Text("联合调整").tag(5)
                }
            }
        default:
            if name=="level" {
                if draft["calibration"].int>=3 {
                    Stepper("肱动脉刚度等级  \(draft[name].int)",value:Binding(get:{draft[name].int},set:{draft[name] = .integer($0)}),in:0...5)
                }
            } else {
                ScalarField(label,value,numeric:f["type"].text != "text",placeholder:f["value"].isNull ? "可选":"",allowEmpty:f["value"].isNull)
            }
        }
    }
    private var probeChoices:some View {
        VStack(alignment:.leading,spacing:7){
            ForEach(0..<6,id:\.self){i in
                let unit=i<3 ? "Pa":"m³/s"
                let label=["上游","病变处","下游"][i%3]+(i<3 ? "压力":"流量")
                Picker(label,selection:$probes[i]){
                    Text("选择通道").tag("")
                    ForEach(channels(unit),id:\.self){Text($0).tag($0)}
                }
            }
        }
    }
    private func select(){
        draft=Experiment.defaults(mode);model.failure=nil
        savedInputs=[:];result=[:];index=0;spec=PlotSpec()
        let pressures=channels("Pa"), flows=channels("m³/s")
        for i in 0..<6 {
            let list=i<3 ? pressures:flows
            probes[i]=list.indices.contains(i%3) ? list[i%3]:""
        }
    }
    private func redraw(){
        if charts.indices.contains(index){spec=Experiment.plot(charts[index])}
    }
    private func run(){
        for f in mode["fields"].items where f["type"].text=="real" {
            let v=draft[f["key"].text]
            if (v.isNull && !f["value"].isNull) || (!v.isNull && v.double?.isFinite != true) {
                model.failure="请检查“\(f["label"].text)”的数值";return
            }
        }
        if usingProbes && (probes.contains("") || Set(probes).count<6) {model.failure="请指定三个不同测点的压力与流量";return}
        let request:SJ=["body":draft,"state":model.state,"folder":model.output["folder"],"probes":.strings(probes)]
        model.perform("research",request,label:"正在运行 "+mode["title"].text){reply in
            savedInputs=draft;savedProbes=probes;result=reply;index=0;redraw()
            model.record(report["Summary"].text)
        }
    }
}
