import SwiftUI

struct ProfilePanel:View {
    @ObservedObject var model:CardioStore
    @State private var data:FieldData?
    @State private var vessel=0
    @State private var unit="Pa"
    @State private var cell=0
    @State private var frame=0
    @State private var mode=0
    @State private var speed=5
    @State private var loop=true
    @State private var playing=false
    @State private var wave=false
    @State private var task:Task<Void,Never>?
    @State private var pending=false
    @State private var left=0
    @State private var right=0
    @State private var newCursor=false
    @State private var view:PlotBounds?
    private var folder:SJ {model.output["folder"]}
    private func load(vessel:Int,unit:String,frame:Int,cell:Int,continuing:Bool=false) {
        let sameSource=self.vessel==vessel && self.unit==unit && data != nil
        task?.cancel();pending=true;model.failure=nil
        if !continuing {playing=false}
        let request:SJ=["folder":folder,"vessel":.integer(vessel),"unit":.string(unit),"frame":.integer(frame)]
        task=Task{
            do{
                let raw=try await model.service.request("profiles",request)
                let next=try await Task.detached{try FieldData(raw)}.value
                try Task.checkCancellation()
                self.frame=min(frame,next.times.count-1);self.cell=min(cell,next.x.count-1)
                self.vessel=vessel;self.unit=next.unit
                data=next;pending=false
                if !sameSource || next.times.count<=max(left,right) {left=0;right=next.times.count-1;newCursor=false;view=nil}
            }catch{if !Task.isCancelled {model.failure=error.localizedDescription;pending=false;playing=false}}
        }
    }
    private func select(_ v:Int,_ c:Int,_ f:Int) {
        if let data,v==vessel,f>=data.first && f<data.end {frame=f;cell=c}
        else {load(vessel:v,unit:unit,frame:f,cell:c,continuing:playing && v==vessel)}
    }
    private func graph(_ data:FieldData)->PlotSpec {
        let c=model.scale.conversion(data.unit)
        let label=data.segments[vessel]["label"].text
        if mode==3 {
            let name=label+" · 单元 \(cell)"
            let trace=PlotLine(name,data.times,data.values.map{$0[cell]*c.factor},unit:c.label)
            var chart=PlotSpec(xTitle:data.periodic ? "周期相位 (s)":"时间 (s)",yTitle:c.label,lines:[trace])
            chart.notes=[PlotNote(vertical:true,x:data.times[left],y:0,label:"A",color:"#088774"),
                         PlotNote(vertical:true,x:data.times[right],y:0,label:"B")]
            chart.view=view
            return chart
        }
        let length=model.scale == .si ? 1.0:model.scale == .cgs ? 100.0:1000.0
        let axis=model.scale == .si ? "m":model.scale == .cgs ? "cm":"mm"
        let curve=PlotLine(label,data.x.map{$0*length},data.values[frame].map{$0*c.factor},unit:c.label)
        return PlotSpec(xTitle:"位置 (\(axis))",yTitle:c.label,lines:[curve],
                        notes:[PlotNote(vertical:true,x:data.x[cell]*length,y:0,label:"\(cell)")],view:view)
    }
    private func export(_ field:FieldData,image:Bool) {
        do{
            let plot=graph(field)
            if !image {
                let csv=PlotSpec.csv(plot.lines,axis:mode==3 ? (field.periodic ? "phase_s":"time_s"):plot.xTitle)
                try StudioFiles.write(Data(csv.utf8),name:"沿程数据.csv")
            } else if mode==3 {
                try StudioFiles.write(PlotDrawing.measurementImage(plot,line:plot.lines[0],a:left,b:right),name:"单元波形.png")
            } else if mode==0 {
                try StudioFiles.write(PlotDrawing.export(plot,width:1440,height:830,format:"png"),name:"沿程曲线.png")
            } else {
                let renderer=ImageRenderer(content:FieldMap(data:field,frame:frame,cell:cell,network:mode==2,measure:model.scale)
                    .frame(width:1040,height:600).environment(\.colorScheme,.light))
                renderer.scale=2
                guard let cg=renderer.cgImage,let bytes=NSBitmapImageRep(cgImage:cg).representation(using:.png,properties:[:]) else {
                    throw StudioFailure("无法生成图片")
                }
                try StudioFiles.write(bytes,name:mode==2 ? "血管网络.png":"时空云图.png")
            }
        }catch{model.failure=error.localizedDescription}
    }
    var body:some View{
        CardioDialog(model:model,title:"沿程分布",subtitle:"沿程坐标取单元中心，播放速度按帧设置。",width:968,height:665){
            if let data {
                VStack(alignment:.leading,spacing:13) {
                    HStack {
                        Picker("血管",selection:Binding(get:{vessel},set:{load(vessel:$0,unit:unit,frame:frame,cell:0)})){
                            ForEach(data.segments.indices,id:\.self){i in Text(data.segments[i]["label"].text).tag(i)}
                        }.frame(maxWidth:302)
                        Picker("物理量",selection:Binding(get:{unit},set:{load(vessel:vessel,unit:$0,frame:frame,cell:cell)})){
                            ForEach(data.units,id:\.self){u in Text(["Pa":"压力","m³/s":"流量","m²":"面积"][u] ?? u).tag(u)}
                        }.frame(width:136)
                        Picker("单位",selection:$model.scale){
                            ForEach(SignalUnits.allCases,id:\.self){Text($0.rawValue).tag($0)}
                        }.labelsHidden().frame(width:103)
                        Spacer()
                        if mode==0 || mode==3 {Button("适应"){view=nil}}
                        Button("波分析…"){playing=false;wave=true}.disabled(data.units.count<3)
                        Button("导出 CSV"){export(data,image:false)}
                        Button("导出 PNG"){export(data,image:true)}
                    }
                    Picker("视图",selection:$mode){
                        Text("沿程曲线").tag(0);Text("时空云图").tag(1);Text("血管网络").tag(2);Text("单元波形").tag(3)
                    }.pickerStyle(.segmented).labelsHidden()
                    if mode==1 || mode==2 {
                        FieldMap(data:data,frame:frame,cell:cell,network:mode==2,measure:model.scale,pick:select)
                    } else {
                        let spec=graph(data)
                        StudioPlot(spec:spec,pick:{x,shift in
                            let i=spec.lines[0].nearest(x)
                            if mode==0 {cell=i}
                            else if shift || newCursor {right=i;newCursor=false}else{left=i;newCursor=true}
                        },change:{view=$0.view})
                        if mode==3 {
                            MeasurementControls(spec:spec,selection:.constant(0),a:$left,b:$right,periodic:data.periodic,failed:{model.failure=$0})
                        }
                    }
                    HStack{
                        Stepper("单元 \(cell) / \(data.x.count-1)",value:$cell,in:0...(data.x.count-1))
                        Text("x = \(studioFormat(data.x[cell]*1000)) mm")
                        let c=model.scale.conversion(unit)
                        Text(studioFormat(data.values[frame][cell]*c.factor)+" "+c.label).fontWeight(.semibold)
                        Spacer()
                        Text("第 \(frame+1) / \(data.times.count) 帧 · \(studioFormat(data.times[frame])) s")
                    }.monospacedDigit()
                    playback(data)
                }.padding(16).disabled(pending)
                    .sheet(isPresented:$wave){WaveInspector(model:model,data:data,cell:cell)}
            } else if pending {ProgressView("读取沿程场").frame(maxWidth:.infinity,maxHeight:.infinity)}
            else {StudioEmpty("未载入数据","chart.line.downtrend.xyaxis","请检查任务目录和计算日志。")}
        }.onAppear{load(vessel:0,unit:"Pa",frame:0,cell:0)}
            .onDisappear{task?.cancel();playing=false}
            .onChange(of:mode){_,_ in view=nil}
            .onChange(of:model.scale){_,_ in view=nil}
            .task(id:playing) {
                while playing && !Task.isCancelled {
                    do{try await Task.sleep(for:.seconds(1.0/Double(speed)))}catch{return}
                    if pending {continue}
                    guard let data else{return}
                    if frame+1>=data.times.count && !loop {playing=false;break}
                    select(vessel,cell,(frame+1)%data.times.count)
                }
            }
    }
    private func playback(_ data:FieldData)->some View {
        HStack{
            Button{playing.toggle()}label:{Image(systemName:playing ? "pause.fill":"play.fill")}
            Button{select(vessel,cell,max(0,frame-1))}label:{Image(systemName:"backward.frame")}
            Slider(value:Binding(get:{Double(frame)},set:{select(vessel,cell,min(data.times.count-1,Int($0)))}),
                   in:0...Double(max(1,data.times.count-1)),step:1)
            Button{select(vessel,cell,min(data.times.count-1,frame+1))}label:{Image(systemName:"forward.frame")}
            Picker("速度",selection:$speed){ForEach([2,5,10,20],id:\.self){Text("\($0) 帧/秒").tag($0)}}
                .labelsHidden().frame(width:104)
            Toggle("循环",isOn:$loop)
        }.controlSize(.small)
    }
}

struct WaveChart {
    let result:SJ
    let periodic:Bool
    let near:Int
    let far:Int
    var trip:SJ {result["travel"]}
    var axis:String {periodic ? "周期相位 (s)":"时间 (s)"}
    static let factor=1/133.322387415
    func graph(_ mode:Int)->PlotSpec {
        let times=result["times"].numbers
        if mode==4 {
            return PlotSpec(xTitle:"面积 (mm²)",yTitle:"压力 (mmHg)",lines:[
                PlotLine("P–A",result["area"].numbers.map{$0*1e6},result["pressure"].numbers.map{$0*Self.factor})])
        }
        if mode==3 {
            let up=PlotLine("近端 · \(near)",times,result["nearPressure"].numbers.map{$0*Self.factor},unit:"mmHg",index:2)
            let down=PlotLine("远端 · \(far)",times,result["farPressure"].numbers.map{$0*Self.factor},unit:"mmHg",index:1)
            var chart=PlotSpec(xTitle:axis,yTitle:"压力 (mmHg)",lines:[up,down])
            if !trip.isNull {
                chart.notes=[PlotNote(vertical:true,x:trip["near"].value,y:0,label:"近端足点",color:up.color),
                             PlotNote(vertical:true,x:trip["far"].value,y:0,label:"远端足点",color:down.color)]
            }
            return chart
        }
        if mode==2 {
            let t=zip(times,times.dropFirst()).map{ ($0+$1)*0.5 }
            return PlotSpec(xTitle:axis,yTitle:"dI (W/m²)",lines:[
                PlotLine("净波强",t,result["net"].numbers,index:0),
                PlotLine("前向波强",t,result["forward"].numbers,index:2),
                PlotLine("后向波强",t,result["backward"].numbers,index:1)])
        }
        let pressure=mode==0
        let scale=pressure ? Self.factor:1.0
        let key=pressure ? "pressure":"u"
        let reference=result[key][0].value
        let unit=pressure ? "mmHg":"m/s"
        return PlotSpec(xTitle:axis,yTitle:(pressure ? "压力增量":"速度增量")+" (\(unit))",lines:[
            PlotLine("总增量",times,result[key].numbers.map{($0-reference)*scale},unit:unit,index:0),
            PlotLine("前向波",times,result[pressure ? "pf":"uf"].numbers.map{$0*scale},unit:unit,index:2),
            PlotLine("后向波",times,result[pressure ? "pb":"ub"].numbers.map{$0*scale},unit:unit,index:1)])
    }
    var travelText:String {
        if trip.isNull {return "两点 PWV 未估计 · "+result["travelIssue"].text}
        return "PWV \(studioFormat(trip["speed"].value)) m/s   ·   间距 \(studioFormat(trip["distance"].value*1000)) mm   ·   足点 \(studioFormat(trip["near"].value*1000)) → \(studioFormat(trip["far"].value*1000)) ms   ·   时延 \(studioFormat(trip["delay"].value*1000)) ms"
    }
    func description(_ mode:Int,x:[Double])->String {
        if mode==2 {
            let peak=result["forward"].numbers.max() ?? 0,trough=result["backward"].numbers.min() ?? 0
            return "前向峰值 \(studioFormat(peak)) W/m²，后向谷值 \(studioFormat(trough)) W/m²。dI = ΔP × ΔU，横坐标取相邻采样区间中点。"
        }
        if mode==3 {
            let distance="近端 \(studioFormat(x[near]*1000)) mm，远端 \(studioFormat(x[far]*1000)) mm。"
            return distance+"足点取最大上升斜率线与基线的交点。请核对两个测点是否对应同一波前。"
        }
        if mode==4{return "每点对应同一时刻的面积和压力。局部波速用整段数据线性拟合。"}
        return "首帧参考 P = \(studioFormat(result["pressure"][0].value*Self.factor)) mmHg，U = \(studioFormat(result["u"][0].value)) m/s。分离计算采用同一单元的压力和流量除以面积所得的速度。"
    }
}

struct WaveInspector:View {
    @ObservedObject var model:CardioStore
    let data:FieldData
    let cell:Int
    @Environment(\.dismiss) var dismiss
    @State private var method="local"
    @State private var speed:SJ=5
    @State private var near:Int
    @State private var far:Int
    @State private var mode=0
    @State private var result:SJ = [:]
    @State private var issue:String?
    @State private var loading=false
    @State private var exporting=false
    @State private var view:PlotBounds?
    @State private var refresh=0
    init(model:CardioStore,data:FieldData,cell:Int) {
        self.model=model;self.data=data;self.cell=cell
        let first=Int(0.15*Double(data.x.count))
        _near=State(initialValue:first)
        _far=State(initialValue:min(data.x.count-1,max(first+1,Int(0.35*Double(data.x.count)))))
    }
    private var request:SJ {
        ["folder":model.output["folder"],"vessel":.integer(data.index),"cell":.integer(cell),
         "method":.string(method),"near":.integer(near),"far":.integer(far),"speed":speed,"allowPartial":true]
    }
    private var taskID:String { "\(method)|\(speed.text)|\(near)|\(far)|\(refresh)" }
    private var chart:WaveChart {WaveChart(result:result,periodic:data.periodic,near:near,far:far)}
    private var plot:PlotSpec {
        var spec=chart.graph(mode)
        spec.view=view
        return spec
    }
    private var ready:Bool {!result["speed"].isNull || (mode>=3 && !result["pressure"].isNull)}
    private func run()async{
        issue=nil;result=[:];view=nil;loading=true
        do{
            try await Task.sleep(for:.milliseconds(150))
            guard method != "manual" || (speed.double ?? 0)>0 else{throw StudioFailure("请输入大于零的波速")}
            let response=try await model.service.request("separate",request)
            try Task.checkCancellation()
            result=response
        }catch{
            if Task.isCancelled{return}
            issue=error.localizedDescription
        }
        loading=false
    }
    private func saveCSV(){
        guard let url=StudioFiles.target("波分离.csv") else{return}
        exporting=true
        let message=request.with("export",.string(url.path))
        Task{
            defer{exporting=false}
            do{_=try await model.service.request("separate",message)}
            catch{issue=error.localizedDescription}
        }
    }
    private func saveImage(){
        do{
            var copy=plot
            copy.title=data.segments[data.index]["label"].text+" · 单元 \(cell) · "+copy.yTitle
            let reading=chart.description(mode,x:data.x)
            let bytes=try PlotDrawing.reportImage(copy,rows:[speedLabel,chart.travelText,reading])
            try StudioFiles.write(bytes,name:"波分析.png")
        }catch{issue=error.localizedDescription}
    }
    private var speedLabel:String {
        if result["speed"].isNull{return result["issue"].text}
        let text="波速 \(studioFormat(result["speed"].value)) m/s"
        return result["r2"].isNull ? text:text+"    ·    局部 P–A 拟合 R² = "+studioFormat(result["r2"].value)
    }
    var body:some View{
        VStack(alignment:.leading,spacing:13) {
            HStack {
                Text("波分离与传播速度").font(.title2.bold())
                Spacer()
                Text(data.segments[data.index]["label"].text+" · 单元 \(cell)")
            }
            HStack{
                Picker("波速",selection:$method){
                    Text("局部 P–A 拟合").tag("local")
                    Text("两点足点法").tag("pwv")
                    Text("指定波速").tag("manual")
                }.frame(width:193)
                if method=="manual"{ScalarField("c",$speed,units:"m/s").frame(width:139)}
                Stepper("近端 \(near)",value:$near,in:0...max(0,data.x.count-1))
                Stepper("远端 \(far)",value:$far,in:0...max(0,data.x.count-1))
                Spacer()
                Button("重新分析"){refresh += 1}.disabled(loading)
            }.disabled(exporting)
            Picker("曲线",selection:$mode) {
                Text("压力分离").tag(0);Text("速度分离").tag(1);Text("增量波强度").tag(2)
                Text("两点压力与足点").tag(3);Text("压力 · 面积").tag(4)
            }.labelsHidden().pickerStyle(.segmented)
            if loading {ProgressView().frame(maxWidth:.infinity,maxHeight:.infinity)}
            else if ready{
                StudioPlot(spec:plot,change:{view=$0.view})
                VStack(alignment:.leading,spacing:6){
                    Text(speedLabel).fontWeight(.semibold)
                    Text(chart.travelText)
                    Text(chart.description(mode,x:data.x)).foregroundStyle(.secondary)
                }.monospacedDigit().textSelection(.enabled)
            }else{
                StudioEmpty("无法分离波形","waveform.path.ecg",issue ?? (result["issue"].text+"。可查看两点压力，或核对后手动指定波速。"))
            }
            if let issue,ready{Text(issue).foregroundStyle(.red).lineLimit(2)}
            HStack {
                Button("导出 SI 数据…"){saveCSV()}.disabled(loading || exporting || result["speed"].isNull)
                Button("导出 PNG…"){saveImage()}.disabled(!ready || loading || exporting)
                if exporting{ProgressView().controlSize(.small)}
                Spacer()
                Button("适应数据"){view=nil}
                Button("关闭"){dismiss()}.keyboardShortcut(.cancelAction).disabled(exporting)
            }
        }.padding(20).frame(width:864,height:589)
            .interactiveDismissDisabled(exporting)
            .task(id:taskID){await run()}
            .onChange(of:mode){_,_ in view=nil}
    }
}
