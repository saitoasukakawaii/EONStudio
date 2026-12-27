import SwiftUI
import Metal

struct SuiteInput:Equatable,Sendable{
    var source:URL?
    var text=""
    var low="180",high="900",sigma="0.22",seed=""
    var ranks=1
    var solver:URL
    var ext:String {source?.pathExtension.lowercased() ?? ""}
    var post:Bool {["vtu","pvtu","pvd"].contains(ext)}
    var title:String {source?.lastPathComponent ?? "合成狭窄管"}
    func request(for module:SuiteModule)throws->SJ{
        var req:SJ=["module":.string(module.id),"source":.string(source?.path ?? "")]
        if module == .image {
            guard let l=Double(low),let h=Double(high),let s=Double(sigma),
                  l.isFinite,h.isFinite,s.isFinite,l<=h,s>=0 else {throw StudioFailure("请核对强度上下限和平滑尺度")}
            req["low"] = .number(l);req["high"] = .number(h);req["sigma"] = .number(s)
            req["seed"] = .string(seed.trimmingCharacters(in:.whitespacesAndNewlines))
        }else{
            guard source != nil else{throw StudioFailure("请选择文件或载入示例")}
            if text.utf8.count>2<<20 {throw StudioFailure("配置文件超过 2 MiB")}
            req["text"] = .string(text)
            if module == .sim {
                req["ranks"] = .integer(ranks);req["solver"] = .string(solver.path)
            }
        }
        return req
    }
}

enum SuitePanel:String,Identifiable {
    case log,audit,history,editor
    var id:String{rawValue}
}

@MainActor final class SuiteStore:ObservableObject {
    let module:SuiteModule
    let service:SuiteService
    @Published var input:SuiteInput
    @Published var initial=""
    @Published var jobRoot:URL
    @Published var folder:URL?
    @Published var status="准备就绪"
    @Published var error:String?
    @Published var panel:SuitePanel?
    @Published var busy:String?
    @Published var start:Date?
    @Published var result:SuiteResult?
    @Published var snapshot:SuiteInput?
    @Published var audit:SJ=[:]
    @Published var field=""
    @Published var frame=0
    @Published var solid=false
    @Published var cut=false
    @Published var locked=false
    @Published var overlay=true
    @Published var mesh:Surface?
    @Published var camera=SurfaceCamera()
    @Published var renderer=MTLCreateSystemDefaultDevice()?.registryID ?? 0
    @Published var renderNote=""
    @Published var axis=2
    @Published var slice=0
    @Published var marking=false
    @Published var playing=false
    @Published var loadingFrame=false
    @Published var sidebar=true
    @Published var reset=0
    @Published var logs=""
    @Published var previewCurve:PlotSpec?
    @Published var showCurve=false
    var recent:[URL]=[]
    private var job:Task<Void,Never>?
    private var frameJob:Task<Void,Never>?
    private var player:Task<Void,Never>?
    private var key=UUID()
    private var initialized=false
    private var rootKey:String{"EONStudio.output."+module.id}
    init(_ module:SuiteModule,service:SuiteService=SuiteService(),usePreferences:Bool=true){
        self.module=module;self.service=service
        let prefs=UserDefaults.standard
        let root=usePreferences ? prefs.string(forKey:"EONStudio.output."+module.id):nil
        jobRoot=root.map{URL(fileURLWithPath:$0)} ?? service.output.child(module.title)
        let custom=usePreferences ? prefs.string(forKey:"solver"):nil
        let solver=custom?.isEmpty==false ? URL(fileURLWithPath:(custom! as NSString).expandingTildeInPath):service.solver
        input=SuiteInput(solver:solver)
        overlay=module != .sim
    }
    func syncSolver(){
        let path=UserDefaults.standard.string(forKey:"solver") ?? ""
        input.solver=path.isEmpty ? service.solver:URL(fileURLWithPath:(path as NSString).expandingTildeInPath)
    }
    var running:Bool {busy != nil}
    var dirty:Bool {editable && input.text != initial}
    var viewingHistory:Bool {result != nil && snapshot==nil}
    var stale:Bool {result != nil && snapshot != nil && input != snapshot}
    var editable:Bool {
        input.source != nil && module != .image && !(module == .mesh && input.ext=="msh") && !input.post && input.ext != "eoncase"
    }
    var outputTitle:String {
        if let result,snapshot==nil{return result.root.lastPathComponent}
        return input.title
    }
    var fields:[String] {result?.volume?.labels ?? mesh?.metadata.fields ?? []}
    var paired:Bool {result?.dataset?.isPaired==true}
    var times:[Double]{result?.dataset?.times ?? []}
    var metrics:[[String]]{mesh?.metadata.metrics ?? result?.metrics ?? []}
    var fieldIndex:Int {fields.firstIndex(of:field) ?? 0}
    var ready:Bool {result != nil && !loadingFrame && !running}
    var axisCount:Int {result?.volume?.shape[axis] ?? 1}
    var sourcePreview:Bool {input.post || (module == .mesh && input.ext=="msh")}
    var alternateMesh:URL? {
        guard module == .mesh,let job=result?.root else{return nil}
        return try? job.checked("mesh/solid.msh",maxBytes:1<<30)
    }
    var auditSource:URL?{
        if let url=result?.transfer,module == .mesh {return url}
        return input.ext=="msh" ? input.source:nil
    }
    func loadSampleIfNeeded(){
        if !initialized {sample()}
    }
    func chooseRoot(){
        if let url=StudioFiles.pick([],directory:true){jobRoot=url;UserDefaults.standard.set(url.path,forKey:rootKey)}
    }
    func confirmReplace()->Bool{
        if running {return false}
        if !dirty {return true}
        let alert=NSAlert()
        alert.messageText="要保留当前配置吗？"
        alert.informativeText="编辑后的配方或求解输入尚未另存。"
        alert.addButton(withTitle:"取消");alert.addButton(withTitle:"放弃修改")
        return alert.runModal() == .alertSecondButtonReturn
    }
    func sample(wall:Bool=false){
        if let url=service.sample(module,wall:wall) {select(url)}
        else if confirmReplace(){
            initialized=true;clear();input=SuiteInput(solver:input.solver);initial=""
            status="合成狭窄管 · 96 × 96 × 81 体素"
        }
    }
    func choose(directory:Bool=false){
        if let url=StudioFiles.pick(module.formats+["eonview"],directory:directory){select(url)}
    }
    func select(_ url:URL){
        let file=StudioFiles.resolvedInput(url)
        if file.pathExtension.lowercased()=="eonview"{reopen(file);return}
        guard confirmReplace() else{return}
        do{
            let ext=file.pathExtension.lowercased()
            let isDir=(try? file.resourceValues(forKeys:[.isDirectoryKey]).isDirectory)==true
            guard isDir ? module == .image:module.formats.contains(ext) else{throw StudioFailure("文件与当前工作区不匹配")}
            if ext=="gz" && !file.lastPathComponent.lowercased().hasSuffix(".nii.gz"){throw StudioFailure("请选择 .nii.gz 影像")}
            var next=SuiteInput(source:file,solver:input.solver)
            next.ranks=input.ranks
            if module == .sim && ext=="msh"{next.text=SuiteService.template(mesh:file.lastPathComponent)}
            else if module != .image && ext != "msh" && !next.post {next.text=try StudioFiles.read(file,limit:2<<20)}
            clear();initialized=true;input=next;initial=next.text
            status=sourcePreview ? "已选择数据文件，点击读取结果即可查看。":"已载入 "+file.lastPathComponent
        }catch{self.error=error.localizedDescription}
    }
    func clear(){
        pause();frameJob?.cancel();key=UUID();loadingFrame=false
        result=nil;snapshot=nil;folder=nil;mesh=nil
        field="";error=nil;logs="";panel=nil;renderNote="";previewCurve=nil;marking=false;showCurve=false
        overlay=module != .sim;axis=2;frame=0;solid=false;cut=false;locked=false
        restore()
    }
    func restore(){
        camera=SurfaceCamera();reset+=1
        if result?.volume != nil {slice=axisCount/2}
    }
    func stop(){job?.cancel()}
    func settled()async{while let task=job {await task.value};if let frameJob {await frameJob.value}}
    func perform(_ message:String,work:@escaping @MainActor ()async throws->Void){
        guard !running else{return}
        pause();busy=message;start=Date();error=nil
        job=Task{
            defer{busy=nil;job=nil;start=nil}
            do{try Task.checkCancellation();try await work()}
            catch{
                if Task.isCancelled {status="已停止任务，已写入的文件保留在输出目录"}
                else {status="操作未完成";self.error=error.localizedDescription}
                if let folder {logs=SuiteService.tail(folder)}
            }
        }
    }
    func run(){
        guard !running else{return}
        let label=sourcePreview ? "读取已有结果":module.heading
        perform(label){[self] in
            let request=try input.request(for:module)
            let settings=input
            let dest=try service.create(jobRoot)
            clear();folder=dest;status=label
            try await service.run(request,in:dest)
            try Task.checkCancellation()
            try await display(dest.child("result.eonview"))
            snapshot=settings
        }
    }
    func reopen(_ file:URL){
        guard !running else{return}
        perform("检查结果目录"){[self] in
            try await display(file)
            initialized=true;panel=nil
        }
    }
    private func display(_ file:URL)async throws{
        let module=self.module
        let (value,surface)=try await Task.detached(priority:.userInitiated){
            let data=try SuiteResult.load(file,for:module)
            let surface=try data.dataset?.frame(0,solid:false,field:nil,cut:false)
            return (data,surface)
        }.value
        try Task.checkCancellation()
        clear();result=value;mesh=surface;folder=value.root
        field=surface?.field ?? value.volume?.labels.first ?? ""
        restore();logs=SuiteService.tail(value.root)
        status="已载入 \(module.title) 结果 · "+value.root.lastPathComponent
    }
    func change(frame requested:Int?=nil,solid nextSolid:Bool?=nil,field nextField:String?=nil,
                cut nextCut:Bool?=nil,locked nextLock:Bool?=nil){
        if let nextField,result?.volume != nil {field=nextField;return}
        guard !running,let data=result?.dataset else{return}
        let index=requested ?? frame,wall=nextSolid ?? solid,cross=nextCut ?? cut,fixed=nextLock ?? locked
        let label=nextField ?? (wall==solid ? field:nil)
        let token=UUID();key=token;loadingFrame=true
        frameJob?.cancel()
        let request=Task.detached(priority:.userInitiated){
            try Task.checkCancellation()
            return try data.frame(index,solid:wall,field:label,cut:cross,locked:fixed)
        }
        frameJob=Task{[weak self] in
            do{
                let view=try await withTaskCancellationHandler{try await request.value}onCancel:{request.cancel()}
                guard let self,key==token else{return}
                frame=index;solid=wall;mesh=view;field=view.field;cut=cross && view.metadata.cut;locked=fixed
                loadingFrame=false
            }catch{
                guard let self,key==token else{return}
                pause();loadingFrame=false
                if !Task.isCancelled{self.error=error.localizedDescription}
            }
        }
    }
    func pause(){player?.cancel();player=nil;playing=false}
    func play(){
        if playing {pause();return}
        guard times.count>1 else{return}
        playing=true
        player=Task{[weak self] in
            while let self,!Task.isCancelled,playing,times.count>1 {
                if !loadingFrame{change(frame:(frame+1)%times.count)}
                try? await Task.sleep(for:.milliseconds(110))
            }
        }
    }
    func step(_ count:Int){
        pause()
        if times.count>1 {change(frame:(frame+count+times.count)%times.count)}
    }
    func findHistory(){
        do{
            let folders=try FileManager.default.contentsOfDirectory(at:jobRoot,includingPropertiesForKeys:[.contentModificationDateKey],options:.skipsHiddenFiles)
            recent=folders.compactMap{url->(URL,Date)? in
                let path=url.child("result.eonview")
                guard let time=try? path.resourceValues(forKeys:[.contentModificationDateKey]).contentModificationDate else{return nil}
                return (path,time)
            }.sorted{$0.1>$1.1}.map{$0.0}
            panel = .history
        }catch{recent=[];panel = .history}
    }
    func inspect(_ url:URL?=nil){
        guard let file=url ?? StudioFiles.pick(["msh"]) else{return}
        perform("四面体拓扑与质量检查"){[self] in
            audit=try await service.audit(file);panel = .audit;status="已检查 "+file.lastPathComponent
        }
    }
    func saveInput(){
        let name=module == .mesh ? "recipe.json":"model.yaml"
        guard editable,let url=StudioFiles.target(name) else{return}
        do{
            try input.text.write(to:url,atomically:true,encoding:.utf8)
            initial=input.text;status="配置已另存为 "+url.lastPathComponent
        }catch{self.error=error.localizedDescription}
    }
    func setPlane(_ i:Int){
        if result?.volume?.shape.indices.contains(i)==true {axis=i;slice=axisCount/2;reset+=1}
    }
    func chooseSeed(x:Double,y:Double){
        guard !viewingHistory else {error="历史影像与当前输入没有关联，请先运行当前输入再选点";return}
        guard let values=result?.volume?.point(axis:axis,index:slice,x:x,y:y)else{
            error="此结果缺少完整 LPS 坐标信息";return
        }
        input.seed=values.map{studioFormat($0,10)}.joined(separator:",")
        marking=false;status="已选种子 · 重新计算以进行六邻域生长"
    }
    func nodeField()throws->NodeField{
        guard let mesh,let dataset=result?.dataset else{throw StudioFailure("请先载入节点场")}
        return try NodeField(data:dataset,surface:mesh,frame:frame,solid:solid)
    }
    func plot(){
        guard ready else{return}
        if let volume=result?.volume{FigureController.show(volume.plot(field:fieldIndex));return}
        perform("统计全部节点"){[self] in
            let values=try nodeField()
            let spec=try await Task.detached{try values.histogram()}.value
            try Task.checkCancellation()
            FigureController.show(spec)
        }
    }
    func exportCSV(){
        guard ready,let result else{return}
        if result.volume != nil {saveArtifact("profile.csv");return}
        guard let url=StudioFiles.target("nodes-\(fieldIndex)-\(frame).csv")else{return}
        perform("导出各节点坐标和原始数值"){[self] in
            let values=try nodeField()
            let request=Task.detached{try values.export(url)}
            try await withTaskCancellationHandler{try await request.value}onCancel:{request.cancel()}
            status="已保存 "+url.lastPathComponent
        }
    }
    func saveArtifact(_ relative:String){
        guard let root=result?.root,let url=StudioFiles.target((relative as NSString).lastPathComponent)else{return}
        perform("保存结果文件"){[self] in
            try await Task.detached{
                let src=try root.checked(relative,maxBytes:2<<30)
                if src.standardizedFileURL != url.standardizedFileURL{
                    try Data(contentsOf:src,options:.mappedIfSafe).write(to:url,options:.atomic)
                }
            }.value
            status="已保存 "+url.lastPathComponent
        }
    }
    func savePicture(){
        guard ready,let url=StudioFiles.target("\(module.title)-\(result?.volume==nil ? frame:slice).png")else{return}
        perform("生成 PNG 图像"){[self] in
            let volume=result?.volume,axis=self.axis,slice=self.slice,overlay=self.overlay,mesh=self.mesh,camera=self.camera
            let task=Task.detached(priority:.userInitiated){
                let image:PixelImage
                if let volume {image=try volume.slice(axis:axis,index:slice,overlay:overlay)}
                else if let mesh {image=try SurfaceRaster.render(mesh,camera:camera,wire:overlay,width:2048,height:1536)}
                else {throw StudioFailure("没有可保存的图像")}
                try Task.checkCancellation()
                let data=try image.png()
                try Task.checkCancellation()
                try data.write(to:url,options:.atomic)
            }
            try await withTaskCancellationHandler{try await task.value}onCancel:{task.cancel()}
            status="已保存 "+url.lastPathComponent
        }
    }
}
