import SwiftUI

enum StudyMethod:String,CaseIterable {
    case local="局部有限差分", morris="Morris", sobol="Sobol", newton="Gauss–Newton", pattern="模式搜索"
    var inverse:Bool {self == .newton || self == .pattern}
    var global:Bool {self == .morris || self == .sobol}
    var key:String {
        switch self {case .local:"sensitivity";case .morris:"morris";case .sobol:"sobol";default:"inverse"}
    }
}

struct StudyPanel:View {
    @ObservedObject var model:CardioStore
    @State private var fields:SJ=[]
    @State private var snapshot:SJ = .null
    @State private var targets:[SJ]=[]
    @State private var method:StudyMethod = .local
    @State private var search=""
    @State private var onlySelected=false
    @State private var choice=""
    @State private var metric="波形"
    @State private var weight="1"
    @State private var scale="1"
    @State private var observed=""
    @State private var chart=PlotSpec()
    @State private var budget="32"
    @State private var samples="4"
    @State private var levels="4"
    @State private var seed="42"
    @State private var step="0.002"
    @State private var reply:SJ=[:]
    @State private var showResults=false
    @State private var ready=false
    private var traces:[SJ]{model.output["traces"].items}
    private var trace:SJ {traces.first{$0["name"].text==choice} ?? .null}
    private var selected:[SJ] {fields.items.filter{$0["selected"].flag}}
    private var indexes:[Int] {
        let rows=fields.items
        return rows.indices.filter{i in
            let f=rows[i]
            return (!onlySelected || f["selected"].flag) &&
                (search.isEmpty || (f["owner"].text+"."+f["key"].text).localizedCaseInsensitiveContains(search))
        }
    }
    var body:some View {
        CardioDialog(model:model,title:"参数敏感性与反演",subtitle:model.title+"   ·   响应和观测使用原始通道单位",width:990,height:652){
            VStack(alignment:.leading,spacing:12){
                HStack {
                    Picker("方法",selection:$method){
                        ForEach(StudyMethod.allCases,id:\.self){m in Text(m.rawValue).tag(m)}
                    }.frame(width:226).disabled(showResults)
                    if ready {
                        Text("\(selected.count) / 8 个参数    ·    \(targets.count) / 8 个响应")
                            .foregroundStyle(.secondary).monospacedDigit()
                    }
                    Spacer()
                    if !reply["report"].isNull {
                        Button(showResults ? "返回设置":"上次报告"){showResults.toggle()}
                    }
                    if showResults {
                        Button("打开结果目录"){NSWorkspace.shared.open(URL(fileURLWithPath:reply["folder"].text))}
                        if !reply["candidate"].isNull {
                            Button("将参数应用到工程",action:apply).buttonStyle(.borderedProminent)
                        }
                    } else {
                        Button(ready ? "运行研究":"计算基线"){ if ready {run()} else {prepare()} }
                            .buttonStyle(.borderedProminent).disabled(ready && (selected.isEmpty || targets.isEmpty))
                    }
                }.padding(.horizontal,16)
                Divider()
                if showResults {
                    StudyReport(data:reply["report"]).padding(.horizontal,16)
                } else if ready {
                    HStack(spacing:0){
                        inputs.frame(width:526)
                        Divider()
                        responses
                    }
                }else{
                    StudioEmpty(model.running ? "正在准备基线":"需要工程基线","waveform.path",
                                "保存当前参数和计算通道用于比较。研究过程使用独立的工程副本。")
                }
            }.padding(.vertical,12)
        }.onAppear(perform:prepare)
            .onChange(of:choice){_,_ in selectTrace()}
            .onChange(of:method){old,next in
                if old.inverse != next.inverse {targets=[];metric=next.inverse ? "均值":"波形";observed=""}
                if next.global {metric="波形";targets.removeAll{$0["metric"].text != "波形"}}
            }
    }
    private var inputs:some View {
        VStack(alignment:.leading,spacing:12){
            HStack{
                TextField("筛选模块或参数",text:$search).textFieldStyle(.roundedBorder)
                Toggle("仅已选",isOn:$onlySelected).toggleStyle(.checkbox)
            }
            HStack(spacing:7){
                Text("模块与参数").frame(maxWidth:.infinity,alignment:.leading)
                Text("初值").frame(width:72,alignment:.trailing)
                Text("下界").frame(width:83);Text("上界").frame(width:83)
                if method.inverse {Text("先验 σ").frame(width:72)}
            }.font(.caption).foregroundStyle(.secondary)
            ScrollView{
                LazyVStack(alignment:.leading,spacing:6) {
                    ForEach(indexes,id:\.self){i in parameter(i)}
                }
            }
            Divider()
            HStack(spacing:20){
                number("求解预算",$budget);number("差分步长",$step)
            }
            if method.global {
                HStack {
                    number("样本",$samples);number("种子",$seed)
                    if method == .morris {number("水平",$levels)}
                }
            }
            Text(method.global ? "按时间积分得到波形均值。有限样本下全局敏感性指数可能超出 0–1 范围。":
                 (method.inverse ? "先验标准差可留空。反演完成后可以核对每项参数，再决定是否回填。":"每条波形最多取 128 个基线时刻，总计最多 512 点。改变心率时请注意时域覆盖，也可选择均值等指标。"))
                .font(.callout).foregroundStyle(.secondary).fixedSize(horizontal:false,vertical:true)
        }.padding(.horizontal,16)
    }
    private func number(_ name:String,_ value:Binding<String>)->some View {
        HStack(spacing:6){
            Text(name)
            TextField(name,text:value).font(.body.monospacedDigit()).textFieldStyle(.roundedBorder).frame(width:76)
        }
    }
    private func parameter(_ i:Int)->some View {
        let f=fields[i],binding=$fields.entry(i)
        let label=f["owner"].text+"."+f["key"].text
        return HStack(spacing:7){
            Toggle(isOn:binding.field("selected").flag){
                VStack(alignment:.leading,spacing:2){
                    Text(label).lineLimit(1).truncationMode(.middle)
                    Text(f["unit"].text).font(.caption2).foregroundStyle(.secondary)
                }
            }.toggleStyle(.checkbox).frame(maxWidth:.infinity,alignment:.leading).help(label)
            Text(studioFormat(f["initial"].value)).lineLimit(1).minimumScaleFactor(0.7).frame(width:72,alignment:.trailing).help(f["initial"].text)
            TextField("下界",text:binding.field("lower").text).frame(width:83)
            TextField("上界",text:binding.field("upper").text).frame(width:83)
            if method.inverse {TextField("可选",text:binding.field("prior").text).frame(width:72)}
        }.font(.callout.monospacedDigit()).textFieldStyle(.roundedBorder).padding(.vertical,2)
    }
    private var responses:some View {
        VStack(alignment:.leading,spacing:11){
            Picker("响应",selection:$choice){
                ForEach(traces.indices,id:\.self){i in
                    let s=traces[i]
                    Text(s["caption"].text+"  ["+s["unit"].text+"]").tag(s["name"].text)
                }
            }
            if chart.lines.isEmpty {
                Button("读取完整基线曲线…",action:full).frame(maxWidth:.infinity,minHeight:100)
            } else {StudioPlot(spec:chart).frame(minHeight:113,maxHeight:205)}
            HStack{
                Picker("指标",selection:$metric){
                    ForEach(["波形","均值","最大值","最小值","末值"],id:\.self){Text($0).tag($0)}
                }.disabled(method.global)
                number("权重",$weight);number("尺度",$scale)
            }
            if method.inverse {
                if metric=="波形" {
                    HStack{
                        Text("观测值  time_s,value   ·   \(trace["unit"].text)").font(.callout)
                        Spacer()
                        Button("导入 CSV…",action:load)
                    }
                    TextEditor(text:$observed).font(.callout.monospaced())
                        .frame(height:60).overlay(RoundedRectangle(cornerRadius:4).stroke(.separator))
                }else{
                    HStack{
                        Text("观测值")
                        TextField("输入目标",text:$observed).textFieldStyle(.roundedBorder)
                        Text(trace["unit"].text)
                    }
                }
            }
            HStack{
                Text("已添加的响应").font(.headline);Spacer()
                Button("添加响应",action:add).disabled(choice.isEmpty || targets.count>=8)
            }
            ScrollView{
                VStack(spacing:6){
                    ForEach(targets.indices,id:\.self){i in
                        let t=targets[i]
                        HStack {
                            Text(t["name"].text).lineLimit(1).truncationMode(.middle)
                            Spacer()
                            Text(t["metric"].text+"  × "+t["weight"].text+"   ·   "+studioFormat(t["scale"].value))
                                .font(.caption).foregroundStyle(.secondary)
                            Button{targets.remove(at:i)}label:{Image(systemName:"minus.circle")}.buttonStyle(.plain)
                        }.padding(6).background(.quaternary,in:RoundedRectangle(cornerRadius:5))
                    }
                }
            }.frame(minHeight:64)
        }.padding(.horizontal,16)
    }
    private func prepare(){
        snapshot=model.state
        let reuse=model.hasOutput && !model.stale
        let request:SJ=["state":snapshot,"tools":model.tools,"title":.string(model.title)]
        model.perform(reuse ? "parameters":"baseline",request,label:reuse ? "读取可调参数":"正在计算当前工程的基线"){data in
            if !reuse {model.show(data["output"],baseline:snapshot)}
            ready=true;fields=data["fields"]
            choice=model.channelNames.first ?? traces.first?["name"].text ?? ""
            selectTrace()
        }
    }
    private func selectTrace(){
        let row=trace
        scale=String(max(1e-16,abs(row["low"].value),abs(row["high"].value)))
        observed="";preview(row)
    }
    private func preview(_ row:SJ){
        if row["x"].isNull {chart=PlotSpec();return}
        chart=PlotSpec(xTitle:model.output["periodic"].flag ? "相位 (s)":"时间 (s)",yTitle:row["unit"].text,
                       lines:[PlotLine(row["caption"].text,row["x"].numbers,row["y"].numbers)])
    }
    private func full(){
        model.perform("replay",["folder":model.output["folder"],"channels":.strings([choice])],label:"正在读取完整通道"){data in
            if let row=data["output"]["traces"].items.first(where:{$0["name"].text==choice}) {preview(row)}
        }
    }
    private func load(){
        guard let file=StudioFiles.pick(["csv","txt"]) else {return}
        do {observed=try StudioFiles.read(file)}catch{model.failure=error.localizedDescription}
    }
    private func add(){
        guard let w=Double(weight),let s=Double(scale), w.isFinite,s.isFinite,w>0,s>0 else {model.failure="尺度和权重须为正数";return}
        if method.inverse && (metric=="波形" ? observed.isEmpty:Double(observed)?.isFinite != true){
            model.failure="请输入观测值或导入包含两列数据的 CSV";return
        }
        targets.append(["name":.string(choice),"metric":.string(metric),"scale":.number(s),"weight":.number(w),"text":.string(observed)])
        model.failure=nil
    }
    private func run(){
        guard model.state==snapshot,!model.stale else {model.failure="工程已更改，请重新打开参数研究";return}
        guard (1...8).contains(selected.count),!targets.isEmpty else {model.failure="请选择 1–8 个参数和响应";return}
        guard let b=Int(budget),(2...192).contains(b),let h=Double(step), h>0,h<=0.5 else {
            model.failure="预算应为 2–192，差分步长应大于 0 且不超过 0.5";return
        }
        var inputs=selected
        for i in inputs.indices {
            for name in ["lower","upper"]{
                guard let number=inputs[i][name].double,number.isFinite else {model.failure="请检查参数上下界";return}
                inputs[i][name] = .number(number)
            }
            if !method.inverse {inputs[i]["prior"] = .null}
        }
        var request:SJ=["state":snapshot,"tools":model.tools,"folder":model.output["folder"],"fields":.array(inputs),
                        "targets":.array(targets),"mode":.string(method.key),"budget":.integer(b),"step":.number(h),
                        "algorithm":method == .pattern ? "pattern":"gauss_newton"]
        if method.global {
            guard let count=Int(samples),let n=Int(levels),let random=Int32(seed),count>0,count<=192,(2...192).contains(n) else {
                model.failure="请核对样本数、随机种子和水平数";return
            }
            request["samples"] = .integer(count);request["levels"] = .integer(n);request["seed"] = .integer(Int(random))
        }
        reply=[:]
        model.perform("study",request,label:"正在运行 "+method.rawValue){result in
            reply=result;showResults=true
            model.record("完成 \(result["report"]["native_evaluations"].text) 次候选求解 · "+method.rawValue)
        }
    }
    private func apply(){
        guard model.state==snapshot,!reply["candidate"].isNull else {model.failure="原工程已变化，无法应用旧的反演结果";return}
        model.apply(reply["candidate"]);model.page = .canvas;model.panel=nil
        model.record("已应用反演参数，按 F5 重新计算。可用撤销恢复原值。")
    }
}
