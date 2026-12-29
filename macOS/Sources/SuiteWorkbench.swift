import SwiftUI
import AppKit
import Metal

struct SuiteWorkbench:View {
    @ObservedObject var model:SuiteStore
    var transfer:((URL,SuiteModule)->Void)?
    var inspect3D:((URL)->Void)?
    var openCardio:((URL)->Void)?
    @Environment(\.openWindow) private var openWindow
    var module:SuiteModule{model.module}
    var tint:Color{Color(nsColor:NSColor(studio:module.tint))}
    var body:some View{
        VStack(spacing:0){
            StudioPanes(hideLeft:!model.sidebar,hideRight:true,leading:318,minimumCenter:606){
                SuiteInputForm(model:model).disabled(model.running)
            }center:{
                main
            }right:{EmptyView()}
            Divider()
            status
        }.frame(minWidth:958,minHeight:620)
            .navigationTitle(module.title)
            .navigationSubtitle(module.heading)
            .toolbar{
                ToolbarItemGroup(placement:.navigation){
                    Button{openWindow(id:"main")}label:{Label("工作区",systemImage:"square.grid.2x2")}
                    Button{model.sidebar.toggle()}label:{Label("输入",systemImage:"sidebar.left")}
                    Button{model.choose()}label:{Label("打开",systemImage:"folder")}.disabled(model.running)
                }
                ToolbarItemGroup {
                    Button{model.findHistory()}label:{Label("历史结果",systemImage:"clock.arrow.circlepath")}.disabled(model.running)
                    Button{if let folder=model.folder{NSWorkspace.shared.open(folder)}}label:{Label("结果目录",systemImage:"folder.badge.gearshape")}.disabled(model.folder==nil)
                    if model.running {
                        Button(role:.destructive,action:model.stop){Label("取消计算",systemImage:"stop.fill")}.tint(.red)
                    }else{
                        Button(action:model.run){
                            Label(model.reviewOnly ? "继续复核":(model.sourcePreview ? "读取结果":"运行"),systemImage:model.reviewOnly ? "pencil.and.outline":"play.fill")
                        }.buttonStyle(.borderedProminent).help("运行当前输入 · F5")
                    }
                }
            }
            .onAppear{model.loadSampleIfNeeded()}
            .onDisappear{model.pause()}
            .sheet(item:$model.panel){p in SuiteDialog(model:model,panel:p)}
            .sheet(item:$model.catalog){catalog in
                DicomBrowser(model:model,catalog:catalog)
            }
            .sheet(isPresented:$model.reviewOpen) {
                VascularPanel(model:model,transfer:transfer,openCardio:openCardio)
            }
            .alert("操作未完成",isPresented:Binding(get:{model.error != nil && !model.reviewOpen && model.catalog==nil},set:{if !$0{model.error=nil}})){
                Button("好"){model.error=nil}
            }message:{Text(model.error ?? "")}
            .dropDestination(for:URL.self){urls,_ in
                guard !model.running,let url=urls.first else{return false}
                model.select(url);return true
            }
    }
    private var main:some View {
        Group{
            if let result=model.result {
                VStack(alignment:.leading,spacing:12){
                    header(result)
                    if model.stale {
                        HStack {
                            StudioNotice(text:model.hasReview ? "图像和复核均来自上次分割。重新分割后再交接新数据。":"输入已修改，图中为上一次结果。请重新运行后再交接数据。",warning:true)
                            if module == .image {
                                Spacer(minLength:0)
                                Button("还原分割参数",action:model.restoreImageSettings)
                                    .controlSize(.small).disabled(model.running).help("恢复图中结果对应的阈值、种子与分割选项，可撤回")
                            }
                        }
                    }
                    metricRow
                    if let volume=result.volume {volumeBar(volume)}else {fieldBar}
                    SuiteViewport(model:model).frame(minHeight:178)
                    if model.paired {playback}
                    if model.showCurve {curve}
                    if !model.renderNote.isEmpty {Text(model.renderNote).font(.caption).foregroundStyle(.orange)}
                    if let volume=result.volume {
                        reviewBar(volume,result.transfer).disabled(model.running)
                    }else if let file=result.transfer {
                        transferBar(file).disabled(model.stale || model.running)
                    }
                }.padding(18)
            } else {
                VStack(spacing:17) {
                    Image(systemName:module.symbol).font(.system(size:44,weight:.regular)).foregroundStyle(tint)
                        .frame(width:90,height:90).background(tint.opacity(0.095),in:RoundedRectangle(cornerRadius:23))
                    Text(model.reviewOnly ? "继续复核血管截面":module.heading).font(.title2.bold())
                    Text(model.reviewOnly ? model.input.title:module.hint).lineSpacing(4).foregroundStyle(.secondary).multilineTextAlignment(.center).frame(maxWidth:398)
                    if let task=model.busy {StudioProgress(text:task,start:model.start,stop:model.stop)}
                    else{
                        HStack(spacing:11){
                            Button("打开结果…"){if let file=StudioFiles.pick(["eonview"]){model.reopen(file)}}
                            Button(model.reviewOnly ? "继续复核…":(model.sourcePreview ? "读取数据":"运行当前输入"),action:model.run).buttonStyle(.borderedProminent)
                        }.controlSize(.large)
                    }
                    if module == .image {Text("仅供研究使用").font(.caption).foregroundStyle(.tertiary)}
                }.padding(24)
            }
        }.frame(maxWidth:.infinity,maxHeight:.infinity)
    }
    private var status:some View {
        HStack(spacing:10){
            if let message=model.busy {StudioProgress(text:message,start:model.start,stop:model.stop)}
            else{
                Circle().fill(model.stale || model.failedJob != nil ? Color.orange:Color.green).frame(width:7,height:7)
                Text(model.status).lineLimit(1).truncationMode(.middle).help(model.status)
            }
            Spacer()
            if model.alternateInput != nil && !model.stale && !model.running{
                Button("撤回还原",action:model.restoreImageSettings).buttonStyle(.link)
            }
            if model.logFolder != nil{
                Button(model.logTitle){
                    model.refreshLog();model.panel = .log
                }.buttonStyle(.link)
            }
        }.font(.callout).foregroundStyle(.secondary).padding(.horizontal,16).padding(.vertical,9).background(.bar)
    }
    private func header(_ value:SuiteResult)->some View {
        HStack(spacing:11){
            if model.viewingHistory {
                Label("历史结果",systemImage:"clock.arrow.circlepath")
                    .font(.caption.weight(.medium)).foregroundStyle(tint)
                    .help("当前仅查看已完成的任务，左侧参数属于另一个输入。运行时将使用左侧参数。")
            }
            Text(model.outputTitle).font(.headline).lineLimit(1).truncationMode(.middle).help(value.root.path)
            Spacer()
            Button{model.showCurve.toggle()}label:{Image(systemName:"chart.xyaxis.line")}.help("显示或隐藏分布图")
            Button("独立绘图",action:model.plot)
            Button("导出 CSV…",action:model.exportCSV)
            Menu("导出"){
                Button("保存 PNG…",action:model.savePicture)
                if module == .image{
                    Button("保存掩膜 MHA…"){model.saveArtifact("mask.mha")}
                    Button("保存掩膜 NPZ…"){model.saveArtifact("mask.npz")}
                    if value.volume?.dual==true {Button("保存双腔标签 NPZ…"){model.saveArtifact("anatomy.npz")}}
                    if model.hasReview {Button("保存截面复核…",action:model.saveReview)}
                    if value.transfer != nil {Button("保存等效直管配方…"){model.saveArtifact("tube.json")}}
                }
                if module == .mesh {
                    if model.generatedMesh != nil {
                        Button("保存流体网格…"){model.saveArtifact("mesh/fluid.msh")}
                        Button("保存质量报告…"){model.saveArtifact("quality.json")}
                    }
                    if model.alternateMesh != nil {Button("保存管壁网格…"){model.saveArtifact("mesh/solid.msh")}}
                    Button("四面体网格检查…"){model.inspect(model.auditSource)}
                }
                if module != .image {
                    Divider()
                    Button("在三维分析窗口打开"){inspect3D?(value.root.child("result.eonview"))}
                }
            }.fixedSize()
        }.controlSize(.small).disabled(!model.ready)
    }
    private var metricRow:some View {
        ScrollView(.horizontal,showsIndicators:false){
            HStack(spacing:16){
                ForEach(model.metrics.indices,id:\.self){i in
                    let metric=model.metrics[i]
                    if i>0 {Divider().frame(height:32)}
                    VStack(alignment:.leading,spacing:3) {
                        Text(metric.first ?? "").font(.caption).foregroundStyle(.secondary)
                        Text(metric.last ?? "").font(.system(.headline,design:.rounded)).monospacedDigit().textSelection(.enabled)
                    }
                }
            }.padding(.vertical,2)
        }
    }
    private var fieldBinding:Binding<String> {
        Binding(get:{model.field},set:{model.change(field:$0)})
    }
    private var fields:some View {
        Picker("物理量",selection:fieldBinding){
            ForEach(model.fields,id:\.self){Text($0).tag($0)}
        }.labelsHidden().frame(idealWidth:181,maxWidth:240)
    }
    private func volumeBar(_ volume:VolumeStack)->some View {
        HStack(spacing:10){
            Picker("平面",selection:Binding(get:{model.axis},set:{index in model.setPlane(index)})){
                ForEach([2,1,0],id:\.self){i in Text(VolumeStack.planeNames[i]).tag(i)}
            }.pickerStyle(.segmented).labelsHidden().frame(width:139)
            Slider(value:Binding(get:{Double(model.slice)},set:{model.slice=min(model.axisCount-1,Int($0.rounded()))}),in:0...Double(max(1,model.axisCount-1)),step:1)
                .disabled(model.axisCount<2)
            Stepper("\(model.slice+1) / \(model.axisCount)",value:$model.slice,in:0...max(0,model.axisCount-1)).fixedSize()
            Toggle("掩膜",isOn:$model.overlay)
            fields
        }.controlSize(.small)
    }
    private var fieldBar:some View {
        HStack(spacing:10){
            if model.paired {
                Picker("计算域",selection:Binding(get:{model.solid},set:{model.pause();model.change(solid:$0)})){
                    Text("流体").tag(false);Text("管壁").tag(true)
                }.labelsHidden().pickerStyle(.segmented).frame(width:105)
            }
            fields
            Toggle("网格线",isOn:$model.overlay)
            Toggle("半域",isOn:Binding(get:{model.cut},set:{model.change(cut:$0)})).disabled(model.mesh?.metadata.cut != true)
            Spacer(minLength:0)
            Menu {
                ForEach(MTLCopyAllDevices(),id:\.registryID){device in
                    Button("Metal · "+device.name){model.renderer=device.registryID;model.renderNote=""}
                }
                Button("CPU 软件渲染"){model.renderer=0;model.renderNote=""}
            }label:{Label(model.renderer==0 ? "CPU":"Metal",systemImage:"cpu")}.fixedSize()
            Button(action:model.restore){Image(systemName:"arrow.counterclockwise")}.help("复位视角")
        }.controlSize(.small)
    }
    private var playback:some View {
        HStack(spacing:9){
            Button{model.step(-1)}label:{Image(systemName:"backward.frame.fill")}
            Button(action:model.play){Image(systemName:model.playing ? "pause.fill":"play.fill")}
            Button{model.step(1)}label:{Image(systemName:"forward.frame.fill")}
            Slider(value:Binding(get:{Double(model.frame)},set:{model.pause();model.change(frame:Int($0.rounded()))}),in:0...Double(max(1,model.times.count-1)),step:1).disabled(model.times.count<=1)
            Text("\(model.frame+1) / \(model.times.count)").monospacedDigit()
            Toggle("固定色标",isOn:Binding(get:{model.locked},set:{model.change(locked:$0)}))
                .disabled(model.result?.dataset?.index.domainRanges==nil)
        }.controlSize(.small)
    }
    private var curve:some View {
        Group{
            if let spec=model.previewCurve {StudioPlot(spec:spec)}
            else {ProgressView().controlSize(.small)}
        }.frame(height:167)
            .task(id:"\(model.field)|\(model.frame)|\(model.solid)|\(model.folder?.path ?? "")"){
                do{
                    if let volume=model.result?.volume{model.previewCurve=volume.plot(field:model.fieldIndex)}
                    else{
                        let data=try model.nodeField()
                        let spec=try await Task.detached{try data.histogram()}.value
                        if !Task.isCancelled{model.previewCurve=spec}
                    }
                }catch{if !Task.isCancelled{model.error=error.localizedDescription}}
            }
    }
    private func reviewBar(_ volume:VolumeStack,_ file:URL?)->some View{
        HStack(spacing:10){
            Text(volume.dual ? "青色为真腔，橙色为假腔。请核对标签与接触候选。":"核对掩膜后提取中心线、编辑截面并生成 1D 模型。")
                .font(.callout).foregroundStyle(.secondary).lineLimit(2)
            Spacer(minLength:0)
            if let file {
                Button("等效直管…"){transfer?(file,.mesh)}.disabled(model.stale)
                    .help("交给 EONMesh 的等截面积直管只保留沿 Z 轴的面积变化，忽略弯曲和分叉。")
            }
            Button(action:model.startReview){
                Label(model.hasReview ? (model.stale ? "复核上次分割…":"继续复核…"):"血管重建…",systemImage:"point.3.connected.trianglepath.dotted")
            }.buttonStyle(.borderedProminent).disabled(model.stale && !model.hasReview)
        }
    }
    private func transferBar(_ file:URL)->some View{
        HStack(spacing:12){
            Text("仅传递流体域。直管模板沿 +X 施加 1 Pa 压差，请核对标签和边界。")
                .font(.callout).foregroundStyle(.secondary).lineLimit(2)
            Spacer()
            if let wall=model.alternateMesh{
                Button("查看管壁"){model.select(wall);if model.input.source==wall{model.run()}}
            }
            Button("传至 EONSim"){
                transfer?(file,.sim)
            }.buttonStyle(.borderedProminent)
        }
    }
}
