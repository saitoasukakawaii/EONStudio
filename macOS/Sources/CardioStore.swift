import SwiftUI
import AppKit
import UniformTypeIdentifiers

enum CardioPanel:String, Identifiable {
    case solver="求解设置", history="计算历史", tree="血管树", equation="模块方程", boundary="边界信号",
         load="末端负载", locate="定位模块", research="研究工具", study="参数研究", refinement="离散加密",
         profiles="沿程场", waves="波分析", assistant="助手", tools="工具路径", scenarios="算例库", recovery="恢复工程"
    var id:String { rawValue }
}
enum CardioPage:String,CaseIterable { case canvas="模型", results="曲线", table="数据表", log="日志" }

@MainActor final class CardioStore: ObservableObject {
    let service:CardioService
    @Published var library:SJ = [:]
    @Published var project:SJ = [:]
    @Published var selection:Set<String> = []
    @Published var selectedLink:Int?
    @Published var page:CardioPage = .canvas
    @Published var panel:CardioPanel?
    @Published var busy:String?
    @Published var status = "准备就绪"
    @Published var failure:String?
    struct LogRecord:Identifiable {
        let id=UUID()
        let date=Date()
        var message:String
        var error:Bool
    }
    @Published var log:[LogRecord] = []
    @Published var errorsOnly=false
    @Published var preview=false
    @Published var previewHeight:CGFloat=248
    @Published var measuring=false
    @Published var output:SJ = [:]
    @Published var comparisons:[SJ] = []
    @Published var channelNames:[String] = []
    @Published var scale:SignalUnits = .medical
    @Published var zoom:CGFloat = 1
    var camera:CGPoint = .zero
    var autoFrame=true
    var cameraFit = -1
    var cameraJump = 0
    @Published var fitID = 0
    @Published var jumpID = 0
    @Published var findID = 0
    func findModule(){
        if page == .results {NotificationCenter.default.post(name:Notification.Name("org.eonstudio.findChannel"),object:nil)}
        else {page = .canvas;hideLibrary=false;findID += 1}
    }
    static func matches(_ row:SJ,_ text:String)->Bool {
        if text.isEmpty{return true}
        let names=["key","title","kind","id","treeTitle"].map{row[$0].text}
        let ports=row["ports"].items.flatMap{p in ["key","hint","caption","origin"].map{p[$0].text}}
        return (names+ports).joined(separator:" ").localizedCaseInsensitiveContains(text)
    }
    @Published var file:URL?
    @Published var name = "左心室与体循环"
    @Published var recent:[String] = []
    @Published var currentBaseline:SJ = .null
    @Published var activePreset = "default"
    @Published var history:[SJ] = []
    @Published var revision = 0
    @Published var stored:SJ = .null
    @Published var hideLibrary = false
    @Published var hideInspector = false
    @Published var tools:SJ = .null
    @Published var began:Date?
    @Published var draftStatus=""
    @Published var drafts:[URL]=[]
    @Published var pending:[String:SJ]=[:]
    var lease:DraftLease?
    var scheduledDraft:Task<Void,Never>?
    var assistantInsert=false
    var assistantSeed=""
    var assistantPaths=[String:String]()
    func askAboutSelection(_ text:String?=nil){
        guard !running else {return}
        assistantInsert=text==nil && selectedID != nil
        assistantSeed=text ?? ""
        panel = .assistant
    }
    var undoStack:[SJ] = [], redoStack:[SJ] = []
    private var current:Task<Void,Never>?
    private var currentID = UUID()
    private var clipboard:SJ = .null
    private var pasteCount = 0
    private var settingsFile:URL { service.root.child("workspace.json") }

    init(service:CardioService = CardioService()) {
        self.service = service
        if let bytes=try? Data(contentsOf:service.root.child("workspace.json")),let json=try? SJ(data:bytes) {
            recent = json["recent"].items.map(\.text)
            tools = json["tools"]
        }
    }

    var state:SJ { project["state"] }
    var nodes:[SJ] { state["canvas"]["nodes"].items }
    var blocks:[SJ] { project["blocks"].items }
    var wires:[SJ] { project["wires"].items }
    var selectedID:String? { selection.count == 1 ? selection.first : nil }
    var selected:SJ { nodes.first { $0["id"].text==selectedID } ?? .null }
    var block:SJ { blocks.first { $0["id"].text==selectedID } ?? .null }
    var route:String { project["route"].text }
    var dirty:Bool { !state.isNull && (stored != state || !pending.isEmpty) }
    var title:String { (file?.deletingPathExtension().lastPathComponent ?? name) + (dirty ? " · 已修改" : "") }
    var hasOutput:Bool { !output["traces"].items.isEmpty }
    var diagnostic:Bool {
        if !output["zeroCycle"]["converged"].isNull{return !output["zeroCycle"]["converged"].flag}
        if !output["audit"]["converged"].isNull{return !output["audit"]["converged"].flag}
        return output["status"].text.contains("未收敛")
    }
    var stale:Bool {
        guard hasOutput else{return false}
        if !pending.isEmpty {return true}
        return state != currentBaseline && simulationState(state) != simulationState(currentBaseline)
    }
    private func simulationState(_ state:SJ)->SJ {
        var copy=state
        copy["canvas"]["nodes"] = .array(state["canvas"]["nodes"].items.map{$0.with("x",.null).with("y",.null)})
        return copy
    }
    var running:Bool { busy != nil }
    var canUndo:Bool { (!pending.isEmpty || !undoStack.isEmpty) && !running }
    var canRedo:Bool { pending.isEmpty && !redoStack.isEmpty && !running }
    var hasClipboard:Bool { !clipboard.isNull || NSPasteboard.general.availableType(from:[Self.graphType]) != nil }
    static let graphType = NSPasteboard.PasteboardType("org.eonstudio.graph-selection")
    var routeName:String { Self.routeName(route) }
    static func routeName(_ key:String)->String {
        switch key { case "zero": "0D 集总模型"; case "tree": "1D 血管网络"; case "mixed": "0D–1D 耦合"; default: "自动选择" }
    }
    func record(_ message:String,error:Bool=false) {
        if log.count >= 1200 { log.removeFirst(200) }
        log.append(LogRecord(message:message,error:error))
        status=message
    }
    func perform(_ action:String, _ parameters:SJ = [:], label:String, then:@escaping @MainActor (SJ)->Void) {
        guard !running else { return }
        let id=UUID()
        currentID=id
        busy=label; began=Date(); failure=nil
        let service=self.service
        current=Task { [weak self] in
            guard let self else { return }
            do {
                let value = try await service.request(action,parameters) { [weak self] text,error in
                    Task { @MainActor [weak self] in
                        if let self, self.currentID==id,self.running { self.record(text,error:error) }
                    }
                }
                try Task.checkCancellation()
                self.busy=nil; self.began=nil; self.current=nil
                then(value)
            } catch {
                self.busy=nil; self.began=nil; self.current=nil
                if Task.isCancelled { self.record("操作已停止") }
                else { self.failure=error.localizedDescription; self.record(error.localizedDescription,error:true) }
            }
        }
    }
    func stop() { current?.cancel() }
    func settled() async { while let task=current { await task.value } }
    func start() {
        guard library["modules"].isNull else { return }
        perform("startup",label:"正在载入心血管模型库") { data in
            self.library=data["library"]
            if self.state.isNull { self.replace(data["workspace"],name:"左心室与体循环") }
            self.findDrafts(automatic:true)
        }
    }
    func replace(_ value:SJ,name:String,url:URL?=nil,unsaved:Bool=false) {
        discardDraft();pending=[:]
        project=value
        self.name=name; file=url
        stored=unsaved ? .null : state
        undoStack=[]; redoStack=[]; selection=[]; selectedLink=nil
        output=[:]; comparisons=[]; currentBaseline = .null; channelNames=[];preview=false;measuring=false
        page = .canvas; panel=nil; fit(); revision += 1
        if let url { remember(url) }
        if unsaved {draftChanged()}
        record("已载入 \(name) · \(nodes.count) 个模块 · \(wires.count) 条连接")
    }
    func confirmDiscard() -> Bool {
        if running { return false }
        if !dirty { return true }
        let alert=NSAlert()
        alert.messageText="保留“\(title)”的修改吗？"
        alert.informativeText="未保存的画布修改将在切换工程时丢失。"
        alert.addButton(withTitle:"取消")
        alert.addButton(withTitle:"放弃修改")
        return alert.runModal() == .alertSecondButtonReturn
    }
    func example(_ key:String) {
        guard confirmDiscard() else { return }
        let label=library["examples"].items.first { $0["key"].text==key }?["title"].text ?? "未命名工程"
        perform("example",["example":.string(key)],label:"正在载入算例") { model in
            self.activePreset=key; self.replace(model,name:label)
        }
    }
    func persist() {
        do {
            try FileManager.default.createDirectory(at:service.root,withIntermediateDirectories:true)
            let config:SJ=["recent":.strings(recent),"tools":tools]
            try config.data().write(to:settingsFile,options:.atomic)
        } catch { failure=error.localizedDescription }
    }
    private func remember(_ url:URL) {
        recent=Array(([url.path]+recent.filter{$0 != url.path}).prefix(12))
        persist()
    }
    func chooseOpen(importModel:Bool=false) {
        let dialog=NSOpenPanel()
        dialog.allowedContentTypes=(importModel ? ["yaml","yml","json"] : ["eon","yaml","yml","json"]).compactMap{UTType(filenameExtension:$0)}
        dialog.allowsMultipleSelection=false
        if dialog.runModal() == .OK,let url=dialog.url { open(url,importModel:importModel) }
    }
    static func isWorkspace(_ raw:SJ)->Bool {
        ["eon-studio-workspace","eon-1d-workspace"].contains(raw["format"].text) || !raw["nodes"].isNull
    }
    func open(_ url:URL,importModel:Bool=false,projectJSON:Bool?=nil) {
        guard confirmDiscard() else { return }
        let ext=url.pathExtension.lowercased()
        var model=importModel || ["yaml","yml","json"].contains(ext)
        if !importModel && model {
            if let projectJSON {model = !projectJSON}
            else if let raw=try? SJ(json:StudioFiles.read(url)) {model = !Self.isWorkspace(raw)}
        }
        perform(model ? "import" : "open",["path":.string(url.path)],label:"读取工程") { next in
            self.activePreset=""
            self.replace(next,name:url.deletingPathExtension().lastPathComponent,url:model ? nil:url,unsaved:model)
        }
    }
    func save(asCopy:Bool=false) {
        guard !running,!state.isNull else { return }
        if !pending.isEmpty {applyFields{self.save(asCopy:asCopy)};return}
        var destination=file
        if destination==nil || asCopy {
            let dialog=NSSavePanel()
            dialog.nameFieldStringValue=(file?.deletingPathExtension().lastPathComponent ?? name)+".eon"
            dialog.allowedContentTypes=[UTType(filenameExtension:"eon") ?? .json]
            guard dialog.runModal() == .OK else {return}
            destination=dialog.url
        }
        guard let url=destination else {return}
        perform("save",["state":state,"path":.string(url.path)],label:"正在保存") { _ in
            self.file=url; self.stored=self.state; self.remember(url); self.discardDraft()
            self.record("已保存 \(url.lastPathComponent)")
        }
    }

    func apply(_ replacement:SJ,selected ids:Set<String>?=nil) {
        guard replacement["state"] != state else { return }
        undoStack.append(project)
        if undoStack.count>60 { undoStack.removeFirst() }
        redoStack=[]
        update(replacement,ids:ids ?? selection)
    }
    private func update(_ replacement:SJ,ids:Set<String>) {
        project=replacement; selection=ids.intersection(nodes.map{$0["id"].text}); selectedLink=nil
        revision += 1
        status="\(nodes.count) 个模块 · \(wires.count) 条连接"
        draftChanged()
    }
    func undo() {
        if !running && !pending.isEmpty {resetFields();return}
        guard canUndo,let old=undoStack.popLast() else {return}
        redoStack.append(project); update(old,ids:selection)
    }
    func redo() {
        guard canRedo,let next=redoStack.popLast() else {return}
        undoStack.append(project); update(next,ids:selection)
    }
    func edit(_ args:SJ,select ids:Set<String>?=nil,close:Bool=false) {
        guard !running,!state.isNull else{return}
        if !pending.isEmpty && (args["op"].text=="delete" || args["op"].text=="tree") {
            failure="有尚未应用的参数，请先应用或还原。";return
        }
        var request=args
        if request["state"].isNull { request["state"]=state }
        let inserting=request["op"].text=="add"
        perform("edit",request,label:"验证模型") { model in
            let newID=model["blocks"].items.last?["id"].text
            self.apply(model,selected:inserting ? newID.map { Set([$0]) }:ids)
            if close { self.panel=nil }
        }
    }
    func commit(_ candidate:SJ,close:Bool=false) { edit(["state":candidate],close:close) }
    func parameters(_ parameters:SJ,id:String,close:Bool=false) {
        guard let index=nodes.firstIndex(where:{$0["id"].text==id}) else {return}
        var next=state
        next["canvas"]["nodes"][index]["params"]=parameters
        commit(next,close:close)
    }
    func add(_ kind:String,at point:CGPoint?=nil) {
        let location=point ?? CGPoint(x:60+(nodes.count%4)*214,y:70+(nodes.count/4)*152)
        edit(["op":"add","kind":.string(kind),"x":.number(location.x),"y":.number(location.y)])
    }
    func connect(_ a:SJ,_ b:SJ) { edit(["op":"link","a":a,"b":b]) }
    func deleteSelection() {
        if let index=selectedLink { edit(["op":"unlink","index":.integer(index)]) }
        else if !selection.isEmpty { edit(["op":"delete","ids":.strings(Array(selection))]) }
    }
    func move(_ ids:Set<String>,by offset:CGSize) {
        guard !running,offset != .zero else { return }
        var next=state
        var values=nodes
        for i in values.indices where ids.contains(values[i]["id"].text) {
            values[i]["x"] = .number(values[i]["x"].value+offset.width)
            values[i]["y"] = .number(values[i]["y"].value+offset.height)
        }
        next["canvas"]["nodes"] = .array(values)
        commit(next)
    }
    func copy(cut:Bool=false) {
        guard !selection.isEmpty else {return}
        let links=state["canvas"]["edges"].items.filter { selection.contains($0["a"]["node"].text) && selection.contains($0["b"]["node"].text) }
        clipboard=["nodes":.array(nodes.filter{selection.contains($0["id"].text)}),"edges":.array(links)]
        pasteCount=0
        if let bytes=try? clipboard.data() {
            NSPasteboard.general.clearContents()
            NSPasteboard.general.setData(bytes,forType:Self.graphType)
        }
        if cut {deleteSelection()}
    }
    func paste() {
        if let bytes=NSPasteboard.general.data(forType:Self.graphType),bytes.count<=1048576,let data=try? SJ(data:bytes){clipboard=data}
        guard !clipboard["nodes"].items.isEmpty else {return}
        var list=nodes,edges=state["canvas"]["edges"].items,ids=[String:String]()
        pasteCount += 1
        var used=Set(nodes.map{$0["id"].text})
        for var node in clipboard["nodes"].items {
            let old=node["id"].text
            let prefix=String(old.prefix(53))
            var n=1
            while used.contains(prefix+"_\(n)") { n+=1 }
            let id=prefix+"_\(n)"
            used.insert(id);ids[old]=id;node["id"] = .string(id)
            if node["type"].text=="Network1D" {node["params"]["trial"]["id"] = .string(id)}
            for axis in ["x","y"] {node[axis] = .number(node[axis].value+Double(pasteCount*36))}
            list.append(node)
        }
        for var edge in clipboard["edges"].items {
            guard let a=ids[edge["a"]["node"].text],let b=ids[edge["b"]["node"].text] else {continue}
            edge["a"]["node"] = .string(a); edge["b"]["node"] = .string(b);edges.append(edge)
        }
        var candidate=state
        candidate["canvas"]["nodes"] = .array(list);candidate["canvas"]["edges"] = .array(edges)
        edit(["state":candidate],select:Set(ids.values))
    }
    func fit(){ autoFrame=true;fitID += 1 }
    func locate(_ id:String) {
        autoFrame=false;selection=[id];selectedLink=nil;page = .canvas;panel=nil;jumpID += 1
    }
    func solve(check:Bool=false) {
        if !pending.isEmpty {applyFields{self.solve(check:check)};return}
        var input:SJ=["state":state,"title":.string(title)]
        input["tools"]=tools
        record(check ? "开始编译检查":"开始计算 · \(routeName)")
        let baseline=state
        perform(check ? "validate":"run",input,label:check ? "正在编译":"正在计算") { result in
            if !check { self.show(result,baseline:baseline) }
            self.record(result["status"].text)
        }
    }
    func show(_ result:SJ,baseline:SJ) {
        output=result;currentBaseline=baseline;comparisons=[];preview=false;measuring=false
        channelNames=Array(result["traces"].items.prefix(1).map{$0["name"].text})
        page = .results
    }
    func runs() {
        perform("history",label:"读取计算历史") { data in self.history=data["runs"].items;self.panel = .history }
    }
    func replay(_ folder:String,restore:Bool=false,overlay:Bool=false) {
        if restore && !confirmDiscard() {return}
        var request:SJ=["folder":.string(folder)]
        if overlay {
            guard let primary=channelNames.first else{failure="请先选择对比通道";return}
            guard channelNames.count+comparisons.count<4 else{failure="最多同时显示四条曲线";return}
            guard folder != output["folder"].text && !comparisons.contains(where:{$0["folder"].text==folder}) else{
                failure="当前图中已经有该任务";return
            }
            request["channels"] = .strings([primary])
        }
        perform("replay",request,label:"核验结果与快照") { data in
            self.panel=nil
            if restore { self.replace(data["workspace"],name:"历史工程",unsaved:true) }
            if overlay {
                guard data["output"]["periodic"]==self.output["periodic"] else {self.failure="周期相位与非周期时间不能叠加";return}
                guard let primary=self.channelNames.first,
                      let main=self.output["traces"].items.first(where:{$0["name"].text==primary}),
                      let trace=data["output"]["traces"].items.first(where:{$0["name"].text==primary}),
                      !trace["x"].isNull,trace["x"]==main["x"],trace["unit"]==main["unit"] else{
                    self.failure="对比任务缺少同名、同单位、同采样时刻的通道";return
                }
                self.comparisons.append(["folder":.string(folder),"trace":trace])
                self.page = .results
            } else { self.show(data["output"],baseline:data["workspace"]["state"]) }
            self.record(data["output"]["status"].text)
        }
    }
}

extension CardioStore {
    func exportPackage() {
        guard hasOutput,let destination=StudioFiles.target("EONStudio-"+URL(fileURLWithPath:output["folder"].text).lastPathComponent+".zip") else {return}
        perform("package",["folder":output["folder"],"path":.string(destination.path)],label:"正在打包结果"){_ in
            self.record("已保存 \(destination.lastPathComponent)")
        }
    }
    func importPackage(_ url:URL?=nil) {
        guard let source=url ?? StudioFiles.pick(["zip"]),confirmDiscard() else {return}
        perform("unpack",["path":.string(source.path)],label:"检查结果包中的校验清单"){ data in
            self.replace(data["workspace"],name:source.deletingPathExtension().lastPathComponent,unsaved:true)
            self.show(data["output"],baseline:self.state)
            self.record("结果包已核验")
        }
    }
}

// The inspector is detached from the current selection. A click on another node, a
// layout change, or hiding the pane must not destroy unfinished text or a rename.
@MainActor extension CardioStore {
    func fields(for id:String)->SJ {
        pending[id] ?? nodes.first{$0["id"].text==id} ?? .null
    }
    func stageFields(_ value:SJ,for id:String){
        guard !running,let original=nodes.first(where:{$0["id"].text==id})else{return}
        if original["params"]==value["params"] && original["id"]==value["id"] {pending.removeValue(forKey:id)}
        else {pending[id]=["id":value["id"],"params":value["params"]]}
        draftChanged()
    }
    func resetFields(_ id:String?=nil){
        if let id {pending.removeValue(forKey:id)}else{pending.removeAll()}
        revision += 1;draftChanged()
    }
    func applyFields(then:@escaping @MainActor ()->Void={}){
        guard !running else{return}
        guard !pending.isEmpty else{then();return}
        let edits=pending
        var next=state,updated=nodes,edges=state["canvas"]["edges"].items
        func renamed(_ name:String)->String {edits[name]?["id"].text ?? name}
        var used=Set<String>()
        for i in updated.indices {
            let old=updated[i]["id"].text,newID=renamed(old)
            guard !newID.isEmpty,used.insert(newID).inserted else{failure="模块标识不能为空或重复，请检查 “\(newID)”";return}
            if let change=edits[old] {
                updated[i]["id"] = .string(newID)
                updated[i]["params"]=change["params"]
                if updated[i]["type"].text=="Network1D" && newID != old {
                    updated[i]["params"]["trial"]["id"] = .string(newID)
                }
            }
        }
        for i in edges.indices {
            for end in ["a","b"] {
                let id=edges[i][end]["node"].text
                if edits[id] != nil {edges[i][end]["node"] = .string(renamed(id))}
            }
        }
        let selected=Set(selection.map(renamed))
        next["canvas"]["nodes"] = .array(updated)
        next["canvas"]["edges"] = .array(edges)
        perform("edit",["state":next],label:"检查模块参数"){model in
            self.pending.removeAll()
            self.apply(model,selected:selected)
            self.draftChanged()
            then()
        }
    }
}
