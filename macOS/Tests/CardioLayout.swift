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
        try await Task.sleep(for:.milliseconds(name=="wave" ? 1700:name=="lumen" ? 625:300))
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
        editor.start()
        session.launchArguments(["EONStudio","--open",external.path])
        await session.opening?.value
        await editor.settled()
        guard shown==["cardio"],editor.file==external,editor.state==star["state"],!editor.dirty,editor.failure==nil
            else{throw StudioFailure(editor.failure ?? "冷启动工程没有正确载入")}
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
        editor.example("boundary");try await check()
        if let id=editor.nodes.first(where:{$0["type"].text=="BC_flow"})?["id"].text {
            editor.selection=[id]
            try await preview(BoundaryPanel(model:editor),out,"boundary",870,609)
        }
    }
}
