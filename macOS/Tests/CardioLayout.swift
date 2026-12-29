import AppKit
import SwiftUI
import Foundation

// Render only detached NSHostingViews. This never orders a window or reads from the display.
@MainActor @main struct CardioLayout {
    static func preview(_ body:some View,_ output:URL,_ name:String,_ width:CGFloat=1190,_ height:CGFloat=715,dark:Bool=false)async throws {
        let content=body.frame(width:width,height:height)
            .environment(\.colorScheme,dark ? .dark:.light)
            .background(Color(nsColor:dark ? .black:.windowBackgroundColor))
        let host=NSHostingView(rootView:content)
        host.appearance=NSAppearance(named:dark ? .darkAqua:.aqua)
        host.frame=NSRect(x:0,y:0,width:width,height:height)
        host.layoutSubtreeIfNeeded()
        // Wait for the worker-backed NSView to submit its first offscreen frame.
        try await Task.sleep(for:.milliseconds(name.hasPrefix("dicom-") ? 2900:name=="wave" ? 1700:name=="lumen" ? 625:300))
        host.layoutSubtreeIfNeeded()
        guard let rep=host.bitmapImageRepForCachingDisplay(in:host.bounds) else {throw StudioFailure(name+" 无法渲染")}
        host.cacheDisplay(in:host.bounds,to:rep)
        guard let data=rep.representation(using:.png,properties:[:]),data.count>8000 else {throw StudioFailure(name+" 视图为空")}
        if (name=="lumen" || name=="wave") && data.count<46000 {
            throw StudioFailure(name+" 未完整绘制数据")
        }
        try data.write(to:output.child(name+".png"))
        print("PASS",name,data.count)
    }
    static func main()async throws{
        let stage=URL(fileURLWithPath:CommandLine.arguments[1])
        let out=stage.child("layouts")
        try FileManager.default.createDirectory(at:out,withIntermediateDirectories:true)
        let runtime=CommandLine.arguments.count>2 ? URL(fileURLWithPath:CommandLine.arguments[2]):stage.child("runtime")
        let host=CommandLine.arguments.count>2 ? runtime.child("dotnet/dotnet"):stage.deletingLastPathComponent().child("dotnet/dotnet")
        let service=CardioService(root:stage.child("layout-work"),runtime:runtime,host:host)
        let editor=CardioStore(service:service)
        let suite=SuiteService(runtime:runtime,output:stage.child("layout-work/runs"))
        let session=StudioSession(cardio:editor,service:suite)
        let resources=CommandLine.arguments.count>2 ? runtime.deletingLastPathComponent():stage.deletingLastPathComponent().child("mac/EONStudio.app/Contents/Resources")
        if CommandLine.arguments.contains("--vascular-only"){
            try await vascularWorkflow(session,suite,out)
            return
        }
        if CommandLine.arguments.contains("--plans-only"){
            try await allPlans(service,out)
            return
        }
        if CommandLine.arguments.contains("--dicom-only"){
            try await dicomWorkflow(session,suite,out,URL(fileURLWithPath:CommandLine.arguments.last!))
            return
        }
        let adjacent=resources.deletingLastPathComponent().deletingLastPathComponent().deletingLastPathComponent()
        for (name,id) in [("EONCardio","cardio"),("EONMedImage","image"),("EONMesh","mesh"),("EONSim","sim")] {
            let bundle=adjacent.child(name+".app")
            if FileManager.default.fileExists(atPath:bundle.path){
                guard let app=Bundle(url:bundle),
                      let preferred=app.object(forInfoDictionaryKey:"EONPrimaryWorkspace") as? String,
                      let available=Configuration.resourceOwner(app),
                      available.resolvingSymlinksInPath().path==resources.resolvingSymlinksInPath().path,
                      StudioWindows([name],preferred:preferred).first==id else {throw StudioFailure(name+" 无法定位共享运行时")}
                print("PASS",name,preferred,"resources")
            }
        }
        // Simulate Finder delivering an open event while the first scene starts its model library.
        let external=stage.child("首次打开 旧工程.json")
        let star=try await service.request("example",["example":"Arm5"])
        _=try await service.request("save",["path":.string(external.path),"state":star["state"]])
        var shown=[String]()
        session.launch={shown.append($0)}
        // Reproduce an interrupted session. Opening a requested file must
        // preserve the old draft and offer recovery without swallowing the URL.
        var leftover:DraftLease?=try DraftLease.create(in:editor.recoveryFolder)
        guard let copy=leftover?.file else{throw StudioFailure("草稿未创建")}
        try leftover?.write(star["state"])
        leftover=nil
        editor.start()
        session.launchArguments(["EONStudio","--open",external.path])
        await session.opening?.value
        await editor.settled()
        guard shown==["cardio"],editor.file==external,editor.state==star["state"],!editor.dirty,editor.failure==nil
            else{throw StudioFailure(editor.failure ?? "冷启动工程没有正确载入")}
        guard editor.recoveryNotice,editor.drafts.contains(copy),let old=DraftLease.acquire(copy,in:editor.recoveryFolder)
            else{throw StudioFailure("主动打开工程后丢失恢复副本")}
        editor.findDrafts()
        guard editor.panel == .recovery else{throw StudioFailure("不能重新进入草稿列表")}
        editor.panel=nil;try old.discard()
        session.open(resources.child("Demo"))
        await session.sim.settled()
        guard shown.last=="sim",session.sim.result != nil else{throw StudioFailure(session.sim.error ?? "未识别三维结果目录")}
        session.launch=nil
        editor.example("default");await editor.settled()
        print("PASS cold open while starting, wrapped JSON project, result folder dispatch")
        let manual=CommandLine.arguments.count>2 ? resources:URL(fileURLWithPath:#filePath).deletingLastPathComponent().deletingLastPathComponent()
        let index=GuideIndex.load(manual)
        guard index.sections.count==5,index.sections[1].entries.compactMap(\.destination)==StudioWindows.ids,
              !index.items(0,query:"求解").isEmpty else{throw StudioFailure("未加载完整离线手册")}
        try await preview(StudioGuide(guide:index),out,"guide",846,608)
        let icon=NSImage(contentsOf:resources.child("AppIcon.icns"))
        try await preview(StudioHome(session:session,icon:icon),out,"home",885,590)
        try await preview(StudioHome(session:session,icon:icon),out,"home-dark",885,590,dark:true)
        try await preview(TaskSearch(session:session),out,"quick-search",632,520)
        let matches=StudioAction.list(session,catalog:editor.library).filter{$0.matches("Willis33 右 P1")}
        guard !matches.isEmpty,matches.allSatisfy({$0.key.hasPrefix("example/Willis33/")}) else{
            throw StudioFailure("组合关键词未正确筛选")
        }
        session.beginSearch(in:"main")
        session.chosenAction=StudioAction.list(session,catalog:editor.library).first{$0.key=="outlets"}
        session.finishSearch()
        await editor.settled()
        guard editor.activePreset=="RegulatedOutlets",session.chosenAction==nil else{throw StudioFailure("快捷操作未载入调节示例")}
        editor.example("default");await editor.settled()
        print("PASS quick search and safe navigation to the selected example")
        for module:SuiteModule in [.image,.mesh,.sim]{
            let store=SuiteStore(module,service:suite,usePreferences:false)
            store.renderer=0
            store.sample()
            try await preview(SuiteWorkbench(model:store),out,module.id+"-input",958,620)
            if module == .sim {store.reopen(resources.child("Demo/result.eonview"))}
            else {store.run()}
            await store.settled()
            guard store.result != nil else {throw StudioFailure(store.error ?? "工作区未能执行样例")}
            try await preview(SuiteWorkbench(model:store),out,module.id)
            try await preview(SuiteWorkbench(model:store),out,module.id+"-small",958,620,dark:true)
        }
        func check()async throws{
            await editor.settled()
            if let fail=editor.failure{throw StudioFailure(fail)}
        }
        editor.start();try await check()
        editor.selection=["LV"]
        try await preview(CardioWorkbench(model:editor),out,"cardio")
        try await preview(CardioWorkbench(model:editor),out,"cardio-small",926,600)
        try await preview(CardioWorkbench(model:editor),out,"cardio-dark",1190,715,dark:true)
        try await preview(SolverEditor(model:editor),out,"solver",820,630)
        try await preview(AssistantPanel(model:editor),out,"assistant",929,638)
        try await preview(ResearchPanel(model:editor),out,"research",976,640)
        try await preview(ProjectPicker(model:editor,locate:false),out,"scenarios",695,564)
        editor.solve();try await check()
        guard !editor.diagnostic,editor.output["zeroCycle"]["converged"].flag else{throw StudioFailure("未获得 0D 判稳记录")}
        try await preview(ZeroCyclePanel(model:editor,close:{}),out,"cycle",606,477)
        try await preview(CardioWorkbench(model:editor),out,"curves")
        let first=editor.output["folder"].text
        editor.solve();try await check()
        let second=editor.output["folder"].text
        editor.solve();try await check()
        editor.chooseChannel("P_SA",add:true);try await check()
        editor.replay(first,overlay:true);try await check()
        editor.replay(second,overlay:true);try await check()
        let lines=editor.series()
        precondition(lines.count==4 && lines[2].x==lines[0].x && lines[2].y==lines[0].y && Set(lines.map(\.channel)).count==4)
        editor.chooseChannel("P_SV",add:true)
        precondition(editor.failure != nil);editor.failure=nil
        editor.measuring=true
        try await preview(SignalDashboard(model:editor),out,"measure",926,510)
        editor.page = .canvas;editor.preview=true
        try await preview(CardioWorkbench(model:editor),out,"preview",980,634)
        editor.chooseChannel("V_LV",add:false)
        precondition(editor.comparisons.isEmpty && editor.channelNames==["V_LV"])
        let fields=try await service.request("parameters",["state":editor.state])["fields"].items
        let reply=try await service.request("study",["state":editor.state,"folder":editor.output["folder"],
            "fields":.array(Array(fields.dropFirst().prefix(2))),"targets":[["name":"P_LV","metric":"波形","scale":10000,"weight":1]],"mode":"sensitivity"])
        try await preview(StudyReport(data:reply["report"]).padding(20),out,"study-report",970,526)
        editor.example("pulse");try await check()
        var transient=editor.state
        transient["canvas"]["settings"]["field_stride"]=1
        transient["canvas"]["settings"]["macro_dt_s"]=0.0001
        transient["canvas"]["settings"]["duration_s"]=0.08
        editor.commit(transient);try await check()
        editor.solve();try await check()
        let signals=try await service.request("profiles",["folder":editor.output["folder"]])
        let field=try FieldData(signals)
        let response=try await service.request("separate",["folder":editor.output["folder"],"vessel":0,"cell":1,"method":"pwv","near":1,"far":10])
        let chart=WaveChart(result:response,periodic:false,near:1,far:10)
        precondition(chart.graph(0).lines.count==3 && chart.graph(1).lines[0].y.first==0 && chart.graph(3).notes.count==2)
        precondition(chart.graph(2).lines[0].count==field.times.count-1)
        let image=try PlotDrawing.reportImage(chart.graph(3),rows:[chart.travelText,chart.description(3,x:field.x)])
        try image.write(to:out.child("feet.png"))
        try await preview(FieldMap(data:field,frame:1,cell:1,network:false,measure:.medical),out,"heat",900,385)
        try await preview(FieldMap(data:field,frame:1,cell:1,network:true,measure:.medical),out,"network",900,408)
        try await preview(WaveInspector(model:editor,data:field,cell:1),out,"wave",864,589)
        try await preview(ResultBrowser(model:editor),out,"tables",946,588)
        var lesion=LumenShape(vessel:["R0":0.002,"L":0.085])
        lesion.delta = -0.5
        try await preview(LumenEditor(shape:lesion,editable:true,software:true,apply:{_ in}),out,"lumen",818,535)
        try lesion.stl().write(to:out.child("lumen.stl"))
        editor.discardDraft()
        editor.stored=editor.state
        editor.example("zero/ks_simple");try await check()
        editor.solve();try await check()
        guard editor.diagnostic,editor.output["zeroCycle"]["cycles"].int==11 else{throw StudioFailure("缺失周期未收敛提示")}
        try await preview(CardioWorkbench(model:editor),out,"unsettled",992,624)
        try await preview(ZeroCyclePanel(model:editor,close:{}),out,"cycle-diagnostic",606,477,dark:true)
        try await preview(SolverEditor(model:editor),out,"cycle-options",800,630)
        editor.example("avWK");try await check()
        try await preview(CardioWorkbench(model:editor),out,"mixed")
        editor.example("Arm5");try await check()
        if let id=editor.nodes.first(where:{$0["type"].text=="Network1D"})?["id"].text {
            editor.selection=[id]
            try await preview(TreeEditor(model:editor),out,"tree",1190,760)
        }
        editor.example("RegulatedOutlets");try await check()
        editor.selection=["Regulation_1"]
        let arteries=ArteryGraph(node:editor.selected,block:editor.block)
        let port=arteries.ends.first{$0.id=="DistalWK.out"}!
        let condition=arteries.conditions[port.id]!
        try await preview(TreeEditor(model:editor),out,"outlet-tree",1190,760)
        try await preview(EndEditor(model:editor,end:port,initial:condition,clock:CirculationClock(editor)){_ in},
                          out,"outlet",860,584)
        editor.example("heartRegulated");try await check()
        editor.selection=["WK"]
        try await preview(LoadPanel(model:editor),out,"paired-load",846,602,dark:true)
        editor.solve();try await check()
        let selected=editor.output["traces"].items.filter{$0["name"].text.hasSuffix("_Rdc")}
        guard selected.count==2 else{throw StudioFailure("缺少两个阻力通道")}
        for (i,channel) in selected.enumerated(){editor.chooseChannel(channel["name"].text,add:i>0);try await check()}
        guard editor.series().count==2,editor.series().allSatisfy({$0.unit=="mmHg·s/mL" && $0.hold}) else {
            throw StudioFailure("调节单位或阶梯时序错误")
        }
        try await preview(CardioWorkbench(model:editor),out,"regulation",965,616)
        let original=editor.state,active=editor.output["folder"]
        editor.compareRegulation();try await check()
        guard editor.panel == .regulation,editor.state==original,editor.output["folder"]==active,
              editor.regulationStudy["study"]["updates"].int==11 else{throw StudioFailure("对照修改了画布或原任务")}
        try await preview(RegulationComparisonPanel(model:editor),out,"regulation-comparison",1070,754)
        let cached=editor.regulationStudy["folder"]
        editor.panel=nil;editor.compareRegulation()
        guard !editor.running,editor.regulationStudy["folder"]==cached else{throw StudioFailure("重复查看对照触发重算")}
        editor.panel=nil
        editor.example("boundary");try await check()
        if let id=editor.nodes.first(where:{$0["type"].text=="BC_flow"})?["id"].text {
            editor.selection=[id]
            try await preview(BoundaryPanel(model:editor),out,"boundary",870,609)
        }
        try await allPlans(service,out)
        let ct=stage.child("selection/混合 序列")
        if CommandLine.arguments.count>2 || FileManager.default.fileExists(atPath:ct.path){
            try await dicomWorkflow(session,suite,out,ct)
        }
        try await vascularWorkflow(session,suite,out)
    }
}

extension CardioLayout {
    static func vascularWorkflow(_ session:StudioSession,_ service:SuiteService,_ out:URL)async throws{
        let model=session.image,mesh=session.mesh,editor=session.cardio
        model.renderer=0;mesh.renderer=0
        model.jobRoot=service.output.child("CTA");mesh.jobRoot=service.output.child("CTA Mesh")
        func ready(_ store:SuiteStore)async throws{
            await store.settled()
            if let error=store.error {throw StudioFailure(error)}
        }
        func review()->VascularPanel{
            VascularPanel(model:model,transfer:session.handoff,openCardio:session.open)
        }
        session.imageExample(.branch)
        model.input.loops=true
        guard model.input.example == .branch else{throw StudioFailure("未正确载入分叉示例")}
        model.run();try await ready(model)
        guard let volume=model.result?.volume,!volume.dual,!volume.handoff else{throw StudioFailure("未显示分叉分割")}
        try await preview(SuiteWorkbench(model:model),out,"cta-branch",1066,675)
        guard let entry=StudioAction.list(session,catalog:editor.library).first(where:{$0.key=="review" && $0.matches("CTA 分叉")}) else{
            throw StudioFailure("分割结果缺少复核快捷入口")
        }
        entry.perform(session);try await ready(model)
        guard let y=model.vascular.study,model.vascular.loops,y.branches.count==3,y.outlets.count==3,
              y.rows.count==32,model.reviewOpen else{throw StudioFailure("Y 形模型缺少支路")}
        let index=3
        model.vascular.section=index
        let old=model.vascular.area
        guard abs(old-y.rows[index]["area"].value)<1e-7,model.vascular.canMove else{throw StudioFailure("截面单位或面积不符")}
        let initialDiameter=model.vascular.diameter
        guard model.vascular.resized(initialDiameter*1.6)==nil,
              let changed=model.vascular.resized(initialDiameter*1.05),
              abs(VascularStudy.area(changed)-old*1.05*1.05)<1e-8 else{throw StudioFailure("等效直径或修订范围错误")}
        let center=model.vascular.centerOffset(x:0.15,y:0)
        model.moveCenter(center);try await ready(model)
        guard model.vascular.study?.digest != y.digest,model.vascular.row["point"].numbers==center,
              model.vascular.dirty else{throw StudioFailure("中心未更新")}
        model.vascular.undoCenter()
        guard model.vascular.study?.digest==y.digest else{throw StudioFailure("未恢复原始中心")}
        model.vascular.edit(model.vascular.radii.map{$0*1.04})
        model.vascular.section=12
        model.vascular.undoEdit()
        guard model.vascular.section==index,model.vascular.area==old else{throw StudioFailure("轮廓撤销未定位原层")}
        model.vascular.edit(model.vascular.radii.map{$0*1.04})
        guard abs(model.vascular.area-old*1.04*1.04)<1e-7,!model.vascular.canMove else{throw StudioFailure("轮廓面积更新不符")}
        try await preview(review(),out,"cta-review",1012,640)
        try await preview(review(),out,"cta-review-small",902,554,dark:true)
        let trace=BranchProfile(y,branch:0,edits:model.vascular.edits)
        let cp=try await service.curvedStrip(y,request:StripRequest(0))
        guard trace.points.count==9,trace.points[index].edited,cp.plain.count==4,cp.depthSamples==1,
              abs(trace.points[index].diameter/trace.points[index].original-1.04)<1e-8,
              trace.points.indices.allSatisfy({trace.nearest(trace.position($0))==$0}),
              trace.points[trace.minimum].area==trace.points.map(\.area).min(),
              trace.next(after:index,where:{$0.edited})==index,
              String(decoding:trace.csv,as:UTF8.self).split(separator:"\n").count==10 else{
            throw StudioFailure("沿程位置、直径或 CSV 与修订不一致")
        }
        let binding=Binding(get:{model.vascular},set:{model.vascular=$0})
        try await preview(BranchProfilePanel(y,draft:binding,service:service,initial:cp),out,"cta-profile",911,608)
        let archive=out.deletingLastPathComponent().child("截面 复核.eoncta")
        model.vascular.phase = .diastole
        try model.vascular.saveReview(archive)
        model.vascular.dirty=false
        model.reviewOpen=false
        session.open(archive);try await ready(model)
        guard model.reviewOnly,model.reviewOpen,model.vascular.section==index,model.vascular.study?.digest==y.digest,
              model.vascular.edits[index] != nil,model.vascular.phase == .diastole,!model.vascular.dirty else{throw StudioFailure("复核文件未恢复")}
        model.generateVessels();try await ready(model)
        guard let root=model.vascular.built,model.vascular.summary["segments"].items.count==29,
              model.vascular.summary["tetrahedra"].int>0,model.vascular.summary["automatic_step"].flag,
              model.vascular.summary["mesh_step_mm"].value==0.8 else{throw StudioFailure("1D 和网格未生成")}
        try await preview(review(),out,"cta-built",1075,652)
        model.reviewOpen=false
        let exported=try VascularModel.export(root,to:out.deletingLastPathComponent())
        let artifacts=try FileManager.default.contentsOfDirectory(atPath:exported.path)
        let meta=try SJ(data:Data(contentsOf:exported.child(VascularModel.manifest)))
        let summary=model.vascular.summary
        guard Set(artifacts)==VascularModel.artifacts(summary).union([VascularModel.manifest]),
              !meta.pretty.contains(root.deletingLastPathComponent().path),meta["source"]["phase"].text=="diastole",
              meta["ports"].items.count==3,meta["ports"][0]["waveform"]["unit"].text=="Pa",
              meta["assumptions"]["young_modulus_pa"].value==500000,
              try String(contentsOf:exported.child("sections.csv"),encoding:.utf8).split(separator:"\n").count==33,
              try String(contentsOf:exported.child("segment-map.csv"),encoding:.utf8).split(separator:"\n").count==30
        else{throw StudioFailure("模型目录的空间、边界、材料、管段或导出文件不完整")}
        session.handoff(exported.child("eonmesh.json"),.mesh)
        guard mesh.running,mesh.input.referenceMesh,mesh.input.source==exported.child("eonmesh.json") else{throw StudioFailure("未传入网格")}
        try await ready(mesh)
        guard let boundaries=mesh.result?.vascularMesh,boundaries["ports"].items.count==3,
              Set(boundaries["faces"].keys)==Set(["1","2","3","100"]) else{throw StudioFailure("网格边界标签读取不完整")}
        guard mesh.result != nil,mesh.result?.transfer==nil,mesh.auditSource != nil,mesh.generatedMesh != nil else{
            throw StudioFailure("分叉网格误用了直管模板或未开放检查")
        }
        let tags=VascularMeshSummary.csv(boundaries)
        guard tags.contains("3,outlet,100,"),tags.contains(",wall,3,") else{throw StudioFailure("端口 CSV 误用了显示编号")}
        try await preview(SuiteWorkbench(model:mesh),out,"cta-mesh",1060,680)
        model.vascular.toggleBlind(y.outlets[1])
        guard model.vascular.dirty,model.vascular.built==nil else{throw StudioFailure("端口变化后继续显示旧网格")}
        model.vascular.dirty=false
        session.open(exported);await session.opening?.value;await editor.settled()
        guard editor.route=="tree",editor.selection==["CTA_1"],editor.file==nil,editor.dirty,editor.failure==nil else{
            throw StudioFailure(editor.failure ?? "没有载入可编辑的 CTA 副本")
        }
        editor.solve();await editor.settled()
        guard editor.failure==nil,editor.output["traces"].items.count==6 else{throw StudioFailure(editor.failure ?? "1D 求解失败")}
        try await preview(TreeEditor(model:editor),out,"cta-tree",1150,731)
        try await preview(SolverEditor(model:editor),out,"solver-cta",752,634)
        var alteredTree=summary
        alteredTree["inlet"]=2
        try alteredTree.data().write(to:exported.child("tree1d.json"),options:.atomic)
        guard (try? VascularModel.export(exported,to:out))==nil,
              (try? await editor.service.request("ctaTree",["folder":.string(exported.path)]))==nil else{
            throw StudioFailure("错误接受已替换的端口记录")
        }
        mesh.run();await mesh.settled()
        guard mesh.error != nil,mesh.generatedMesh != nil else{throw StudioFailure("网格入口未拒绝改变的模型文件")}
        mesh.error=nil
        try Data(contentsOf:root.child("tree1d.json")).write(to:exported.child("tree1d.json"),options:.atomic)
        print("PASS independent model folder, verified materials, links, ports, hashes and stale tree rejection")
        print("PASS native bifurcation, centre / contour undo, review archive, reference mesh and 1D solve")
        session.imageExample(.dual)
        model.run();try await ready(model)
        guard model.result?.volume?.dual==true,model.axis==1 else{throw StudioFailure("双腔影像未载入")}
        try await preview(SuiteWorkbench(model:model),out,"cta-dual",1090,692)
        model.locateSeed(secondary:true)
        model.setPlane(0)
        guard model.slice==50,model.focusSeed?.secondary==true else{throw StudioFailure("跨平面假腔定位失效")}
        model.setPlane(2)
        guard model.slice==56,model.seedMarkers.count==2 else{throw StudioFailure("种子层号偏移")}
        model.input.falseSeed="12.6,0,39.2;12.6,0,35"
        model.locateSeed(secondary:true)
        guard model.slice==50 else{throw StudioFailure("同腔种子切换失效")}
        model.input.falseSeed="12.6,0,39.2"
        let previous=model.result?.root
        model.input.falseSeed="0.1,0,39.2"
        model.run()
        guard model.error?.contains("同一体素")==true,!model.running,model.failedJob==nil else{
            throw StudioFailure("重叠种子未提前拦截")
        }
        model.error=nil
        model.input.falseSeed="4.9,5.6,39.2"
        model.run();await model.settled()
        guard model.error != nil,model.stale,model.result?.root==previous,model.failedJob != nil else{
            throw StudioFailure("双腔选点失败丢失上次结果")
        }
        model.error=nil
        model.refreshLog()
        guard let log=model.failedJob,log != previous,model.logFolder==log,
              model.logs==SuiteService.tail(log),!model.logs.isEmpty,!model.canStartReview else{
            throw StudioFailure("分割失败后仍在阅读上次任务的日志或允许重建")
        }
        try await preview(SuiteWorkbench(model:model),out,"cta-retry",962,620)
        model.restoreImageSettings()
        guard model.input==model.snapshot,model.canStartReview,model.alternateInput?.falseSeed=="4.9,5.6,39.2" else{
            throw StudioFailure("还原分割参数失败")
        }
        model.restoreImageSettings()
        guard model.input.falseSeed=="4.9,5.6,39.2",model.stale,!model.canStartReview else{
            throw StudioFailure("撤回还原时种子丢失")
        }
        model.restoreImageSettings()
        print("PASS failed worker log, reversible seed recovery and contextual CTA shortcut")
        model.startReview();try await ready(model)
        guard let dual=model.vascular.study,dual.dual,dual.contacts.count==2,model.vascular.pending==[1,2],
              (try? model.vascular.reconstruction())==nil else{throw StudioFailure("未拦截未确认的双腔连接")}
        model.vascular.section=dual.nearest(dual.contacts[0])
        let b=dual.branchIndex(model.vascular.section)
        let thick=try await service.curvedStrip(dual,request:StripRequest(b,.mip))
        guard thick.request.thickness==4,thick.depthSamples>1,thick.plain[0].bytes != thick.overlay[0].bytes else{
            throw StudioFailure("沿程厚层采样或双腔标签缺失")
        }
        try await preview(BranchProfilePanel(dual,draft:binding,service:service,initial:thick),out,"cta-cpr-small",825,526,dark:true)
        print("PASS physical CPR navigation, four planes, thick maximum, contour delta and CSV")
        try await preview(review(),out,"cta-ports",1020,646,dark:true)
        try await preview(VascularContacts(dual,draft:Binding(get:{model.vascular},set:{model.vascular=$0}),initial:1),
                          out,"cta-contact",796,574)
        model.vascular.approve(1,true)
        guard model.vascular.pending==[2],(try? model.vascular.reconstruction())==nil else{throw StudioFailure("复核遗漏")}
        model.vascular.approve(2,true)
        model.vascular.mesh=false
        model.generateVessels();try await ready(model)
        guard let dir=model.vascular.built,model.vascular.summary["segments"].items.count==70,
              !FileManager.default.fileExists(atPath:dir.child("eonmesh.json").path) else{throw StudioFailure("仅生成 1D 未生效")}
        model.vascular.approve(1,false)
        guard model.vascular.built==nil,model.vascular.pending==[1] else{throw StudioFailure("撤销确认后仍可打开旧结果")}
        editor.discardDraft()
        print("PASS native dual segmentation, retained previous result on failed input, explicit review and 1D-only export")
    }
}

extension CardioLayout {
    static func allPlans(_ service:CardioService,_ out:URL)async throws{
        let library=try await service.request("catalog")
        let sample=CardioStore(service:service)
        sample.library=library
        var issues=[String](),totals=[String:Int]()
        for row in library["examples"].items{
            let key=row["key"].text
            let project=try await service.request("example",["example":.string(key)])
            let route=project["route"].text
            let state=project["state"]
            let nodes=state["canvas"]["nodes"].items
            let trial=nodes.first{$0["type"].text=="Network1D"}?["params"]["trial"] ?? .null
            let plan=SolverPlan.make(route,nodes,state["canvas"]["settings"],trial,state["zero"])
            totals[route,default:0]+=1
            if let error=plan.issue() {issues.append(key+" · "+error.message)}
            if ["heartRegulated","RegulatedOutlets","default"].contains(key) {
                sample.project=project
                try await preview(SolverEditor(model:sample),out,"solver-"+route,774,646,dark:route=="mixed")
            }
        }
        guard issues.isEmpty,totals.values.reduce(0,+)>=69 else{throw StudioFailure("预设与设置不一致 · "+issues.joined(separator:" / "))}
        print("PASS native solver settings, presets by route",totals)
    }
}

extension CardioLayout{
    static func dicomWorkflow(_ session:StudioSession,_ service:SuiteService,_ out:URL,_ source:URL)async throws {
        let image=session.image
        image.jobRoot=service.output.child("DICOM");image.renderer=0
        image.setImageExample(.branch)
        session.open(source);await image.settled()
        guard let catalog=image.catalog,catalog.series.count==2,let y=catalog.series.first(where:{$0.count==91}),
              image.input.example == .branch else{throw StudioFailure(image.error ?? "扫描目录提前替换了现有影像")}
        let cache=try await service.dicomPreview(source,row:y)
        for axis in 0..<3{
            let dims=VolumeStack.axes(axis)
            let plane=try cache.plane(axis,layer:y.dimensions[axis]/2)
            guard plane.width==cache.shape[dims.0],plane.height==cache.shape[dims.1] else{
                throw StudioFailure("采样预览方向不一致")
            }
        }
        try await preview(DicomBrowser(model:image,catalog:catalog),out,"dicom-series",964,596)
        var selected=DicomChoice(y)
        selected.crop.set(0,lower:4,upper:92)
        selected.crop.set(1,lower:7,upper:59)
        selected.crop.set(2,lower:5,upper:83)
        let expected:SJ=[3,92,6,59,4,83]
        guard selected.crop.box==expected else{throw StudioFailure("范围基准不一致")}
        image.acceptSeries(selected,runNow:true);await image.settled()
        guard image.catalog==nil,let volume=image.result?.volume,volume.shape==[89,53,79],!image.stale else{
            throw StudioFailure(image.error ?? "裁剪数据未正确分割")
        }
        let origin=[-105.6,98.3,15.4]
        guard zip(origin,volume.origin).allSatisfy({abs($0-$1)<1e-8}) else{throw StudioFailure("裁剪后位移不正确")}
        image.input.seed="-95.4,122.2,37"
        image.locateSeed(secondary:false);image.setPlane(2)
        guard image.slice==36,image.focusSeed?.voxel==[45,26,36] else{throw StudioFailure("裁剪后选点偏移")}
        image.run();await image.settled()
        guard image.result != nil,!image.stale,image.error==nil else{throw StudioFailure(image.error ?? "裁剪后种子分割失败")}
        image.scanSeries(source);await image.settled()
        guard let again=image.catalog,again.series.contains(y) else{throw StudioFailure("无法再次裁剪当前序列")}
        try await preview(DicomBrowser(model:image,catalog:again),out,"dicom-crop",894,555,dark:true)
        image.catalog=nil
        guard image.input.dicom==selected,!image.stale else{throw StudioFailure("取消裁剪更改了当前结果")}
        print("PASS native DICOM series chooser, three projections, rotated crop, seed location, segmentation and cancel")
    }
}
