import SwiftUI
import AppKit

struct StudioWindow: View {
    @ObservedObject var state: Workspace
    @Environment(\.openWindow) private var openWindow
    @State var visibility = NavigationSplitViewVisibility.all

    func item(_ page: Workspace.Page, _ icon: String) -> some View {
        Label(page.rawValue, systemImage: icon).tag(page)
    }
    var body: some View {
        NavigationSplitView(columnVisibility: $visibility) {
            List(selection: $state.page) {
                Section("工作区") {
                    if state.data != nil { item(.viewer,"cube") }
                    if !state.availableSections.isEmpty { item(.curves,"chart.xyaxis.line") }
                    if !state.availableRegions.isEmpty { item(.regions,"square.grid.2x2") }
                    if state.record != nil { item(.record,"doc.text.magnifyingglass") }
                    if state.isDemo && state.data?.dissection == nil && state.comparison != nil { item(.comparison,"chart.bar.xaxis") }
                    if state.isDemo && state.data?.dissection != nil && state.dissectionStudy != nil { item(.dissection,"chart.xyaxis.line") }
                }
                Section("样例") {
                    if let url = state.sample, FileManager.default.fileExists(atPath:url.path) {
                        Button { state.open(url) } label: {
                            Label("弓部流固回放",systemImage:"play.rectangle")
                        }.buttonStyle(.plain)
                    }
                    if let url = state.dissectionSample, FileManager.default.fileExists(atPath:url.path) {
                        Button { state.open(url) } label: {
                            Label("双腔夹层回放",systemImage:"rectangle.split.2x1")
                        }.buttonStyle(.plain)
                    }
                    if let url = state.shortCase, FileManager.default.fileExists(atPath:url.path) {
                        Button { state.open(url) } label: {
                            Label("单拍求解",systemImage:"waveform.path.ecg")
                        }.buttonStyle(.plain)
                    }
                }
            }.listStyle(.sidebar)
                .navigationSplitViewColumnWidth(min:174,ideal:198,max:270)
                .disabled(state.isRunning)
                .safeAreaInset(edge:.bottom) {
                    VStack(alignment:.leading,spacing:12) {
                        if let job = state.job {
                            Button { NSWorkspace.shared.open(job) } label: {
                                Label("显示结果目录",systemImage:"folder")
                            }.buttonStyle(.plain)
                        }
                        SettingsLink { Label("计算环境",systemImage:"gearshape") }.buttonStyle(.plain)
                    }.foregroundStyle(.secondary).frame(maxWidth:.infinity,alignment:.leading).padding(18)
                }
        } detail: {
            ZStack {
                Group {
                    if state.data == nil && state.record == nil {
                        ContentUnavailableView {
                            Label("EON Studio",systemImage:"waveform.path.ecg")
                        } description: { Text("打开解剖病例、三维网格或求解结果。") }
                        actions: { Button("打开文件…") { state.pick() } }
                    } else {
                        switch state.page {
                        case .viewer: Viewer(state:state)
                        case .comparison:
                            if state.isDemo, state.data?.dissection == nil, let comparison = state.comparison { Comparisons(data:comparison) }
                        case .dissection:
                            if state.isDemo, state.data?.dissection != nil, let study = state.dissectionStudy { DissectionReview(data:study) }
                        case .record: Overview(state:state)
                        case .regions: Regions(state:state)
                        case .curves:
                            VStack(spacing:30) {
                                Curve(state:state,small:false)
                                Timeline(state:state)
                            }.padding(24)
                        }
                    }
                }.disabled(state.busy != nil)
                if let message = state.busy {
                    HStack(spacing:14) {
                        ProgressView().controlSize(.small)
                        Text(message)
                        if state.isRunning { Button("停止") { state.cancel() } }
                    }.padding(20).background(.regularMaterial,in:RoundedRectangle(cornerRadius:14)).shadow(radius:5)
                }
            }
            .frame(minWidth:655,minHeight:558)
            .navigationTitle(state.title)
            .navigationSubtitle(state.isDemo ? "合成算例 · 第 5 拍" : state.page.rawValue)
            .toolbar {
                ToolbarItemGroup {
                    Button { openWindow(id:"main") } label: { Label("工作区",systemImage:"square.grid.2x2") }
                    Button { state.pick() } label: { Label("打开…",systemImage:"folder.badge.plus") }
                        .disabled(state.isRunning).help("打开病例或结果（⌘O）")
                }
            }
        }
        .onChange(of: state.page) { _,page in if page == .record || page == .comparison || page == .dissection { state.stop() } }
        .onDrop(of:[.fileURL],isTargeted:nil) { providers in
            guard let provider = providers.first else { return false }
            _ = provider.loadDataRepresentation(forTypeIdentifier: "public.file-url") { data,_ in
                guard let data, let url = URL(dataRepresentation:data,relativeTo:nil) else { return }
                Task { @MainActor in state.open(url) }
            }
            return true
        }
        .alert("操作未完成",isPresented:Binding(get:{ state.error != nil },set:{ _ in state.error = nil })) {
            Button("好",role:.cancel) {}
        } message: { Text(state.error ?? "") }
        .task {
            if state.data == nil, state.record == nil, state.busy == nil,
               let url = state.sample, FileManager.default.fileExists(atPath:url.path) { state.open(url) }
        }
    }
}

@MainActor final class DesktopDelegate:NSObject,NSApplicationDelegate {
    weak var session:StudioSession?
    private var pending=[URL]()
    private var hasStarted=false
    func install(_ session:StudioSession,open:OpenWindowAction){
        self.session=session
        session.launch={id in open(id:id)}
        if !hasStarted{
            hasStarted=true
            session.launchArguments(CommandLine.arguments)
            for url in pending{session.open(url)}
            pending=[]
        }
    }
    func application(_ application:NSApplication,open urls:[URL]){
        if let session{for file in urls{session.open(file)}}
        else{pending.append(contentsOf:urls)}
    }
    func applicationShouldHandleReopen(_ sender:NSApplication,hasVisibleWindows visible:Bool)->Bool{
        if !visible{session?.show(StudioWindows().first)}
        return true
    }
    func applicationShouldTerminate(_ sender:NSApplication)->NSApplication.TerminateReply {
        guard let session else{return .terminateNow}
        let active=session.active,dirty=session.unsaved
        if active.isEmpty && dirty.isEmpty{return .terminateNow}
        let alert=NSAlert()
        alert.messageText="退出 EON Studio？"
        var messages=[String]()
        if !dirty.isEmpty {messages.append(dirty.joined(separator:"、")+" 有未保存的修改。")}
        if !active.isEmpty {messages.append(active.joined(separator:"、")+" 仍有任务，退出将停止任务并保留已写入的结果。")}
        alert.informativeText=messages.joined(separator:"\n")
        alert.addButton(withTitle:"取消")
        alert.addButton(withTitle:active.isEmpty ? "放弃修改并退出":"停止并退出")
        if alert.runModal() != .alertSecondButtonReturn{return .terminateCancel}
        guard !active.isEmpty else{session.cardio.discardDraft();return .terminateNow}
        Task{
            await session.stopAll()
            session.cardio.discardDraft()
            sender.reply(toApplicationShouldTerminate:true)
        }
        return .terminateLater
    }
}

private struct StudioRoot:View {
    @ObservedObject var session:StudioSession
    let delegate:DesktopDelegate
    let id:String
    @Environment(\.openWindow) private var openWindow
    @ViewBuilder var workspace:some View {
        if id=="cardio" {
            CardioWorkbench(model:session.cardio)
        }else if let module=SuiteModule(rawValue:id) {
            SuiteWorkbench(model:session.model(module),transfer:session.handoff,inspect3D:session.openViewer,openCardio:session.open)
        }else if id=="viewer"{
            StudioWindow(state:session.viewer).onDisappear{session.viewer.stop()}
        }else{
            StudioHome(session:session)
        }
    }
    var body:some View {
        workspace
            .onAppear{delegate.install(session,open:openWindow)}
            .focusedSceneValue(\.studioWindow,id)
            .sheet(isPresented:Binding(get:{session.searchArea==id},set:{shown in
                if !shown && session.searchArea==id {session.searchArea=nil}
            }),onDismiss:session.finishSearch){TaskSearch(session:session)}
    }
}

@main struct EONStudio:App {
    @NSApplicationDelegateAdaptor(DesktopDelegate.self) private var delegate
    @StateObject private var session=StudioSession()
    private let order=StudioWindows().order
    // SwiftUI opens the first scene at launch. Use stable ids even when opening
    // EONCardio, EONMedImage, EONMesh or EONSim directly from Finder.
    var body:some Scene {
        window(order[0]).commands{StudioCommands(session)}
        window(order[1])
        window(order[2])
        window(order[3])
        window(order[4])
        window(order[5])
        Window("EON Studio 使用指南",id:"guide"){StudioGuide().focusedSceneValue(\.studioWindow,"guide")}
            .defaultSize(width:860,height:670).windowResizability(.contentMinSize)
        Settings{Preferences(solverChanged:{session.sim.syncSolver()})}
    }
    private func window(_ id:String)->some Scene {
        let size=StudioWindows.size(id)
        return Window(StudioWindows.title(id),id:id){
            StudioRoot(session:session,delegate:delegate,id:id)
        }.defaultSize(width:size.width,height:size.height)
            .windowResizability(.contentMinSize)
    }
}
