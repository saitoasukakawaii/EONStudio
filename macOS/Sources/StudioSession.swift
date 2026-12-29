import SwiftUI
import AppKit

struct ActiveStudioKey:FocusedValueKey {typealias Value=String}
extension FocusedValues {
    var studioWindow:String?{get{self[ActiveStudioKey.self]}set{self[ActiveStudioKey.self]=newValue}}
}

struct StudioWindows {
    static let ids=["main","cardio","image","mesh","sim","viewer"]
    let order:[String]
    init(_ arguments:[String]=CommandLine.arguments,preferred:String?=Bundle.main.object(forInfoDictionaryKey:"EONPrimaryWorkspace") as? String) {
        let aliases=["eoncardio":"cardio","eonmedimage":"image","eonmesh":"mesh","eonsim":"sim"]
        var id=preferred ?? "main"
        if let i=arguments.firstIndex(of:"--workspace"),arguments.indices.contains(i+1) {
            let key=arguments[i+1].lowercased()
            id=aliases[key] ?? key
        }
        let first=Self.ids.contains(id) ? id:"main"
        order=[first]+Self.ids.filter{$0 != first}
    }
    var first:String{order[0]}
    static func size(_ id:String)->CGSize{
        switch id {
        case "main":CGSize(width:933,height:680)
        case "cardio":CGSize(width:1320,height:815)
        case "viewer":CGSize(width:1150,height:785)
        default:CGSize(width:1180,height:750)
        }
    }
    static func title(_ id:String)->String{
        if let module=SuiteModule(rawValue:id){return module.title}
        return id=="viewer" ? "EON Studio · 三维分析":id=="cardio" ? "EONCardio":"EON Studio"
    }
}

@MainActor final class StudioSession:ObservableObject {
    let cardio:CardioStore
    let image:SuiteStore
    let mesh:SuiteStore
    let sim:SuiteStore
    let viewer=Workspace()
    var suites:[SuiteStore]{[image,mesh,sim]}
    var launch:((String)->Void)?
    @Published var alert:String?
    @Published var searchArea:String?
    var chosenAction:StudioAction?
    var preset:String?
    init(cardio:CardioStore=CardioStore(),service:SuiteService=SuiteService()){
        self.cardio=cardio;image=SuiteStore(.image,service:service)
        mesh=SuiteStore(.mesh,service:service);sim=SuiteStore(.sim,service:service)
    }
    func model(_ module:SuiteModule)->SuiteStore{
        switch module{case .image:image;case .mesh:mesh;case .sim:sim}
    }
    func show(_ area:String){launch?(area)}
    func openViewer(_ url:URL){
        guard !viewer.isRunning else{message("三维分析仍有任务正在运行");return}
        viewer.open(url);show("viewer")
    }
    func handoff(_ url:URL,_ area:SuiteModule){
        let target=model(area)
        guard !target.running else{message(target.module.title+" 仍在计算，请等待完成后再传入数据");return}
        guard target.panel==nil,target.catalog==nil,!target.reviewOpen else{message("请先完成 "+area.title+" 当前操作。");return}
        target.select(url)
        if target.input.source==url || target.error != nil {show(area.id)}
        if area == .mesh,target.input.source==url,target.input.referenceMesh,!target.dirty,target.error==nil {
            target.run()
        }
    }
    private(set) var opening:Task<Void,Never>?
    func useCardio(_ next:@escaping @MainActor (CardioStore)->Void){
        guard opening==nil else{message("正在载入心血管工程，请稍后再打开其他工程");return}
        guard cardio.panel==nil else{show("cardio");cardio.failure="请先应用或关闭当前面板，再切换任务。";return}
        let startup=cardio.library["modules"].isNull
        if cardio.running && !startup {message("心血管工作区仍有任务正在运行");return}
        if startup{cardio.explicitOpenPending=true}
        show("cardio")
        if startup {
            cardio.start()
            opening=Task{[weak self] in
                guard let self else{return}
                await cardio.settled()
                opening=nil;cardio.explicitOpenPending=false
                guard !Task.isCancelled,!cardio.library["modules"].isNull else{return}
                guard cardio.panel==nil else{message("请先完成心血管工作区当前操作，再打开工程。");return}
                next(cardio)
            }
        }else{next(cardio)}
    }
    func imageExample(_ example:ImageExample){
        guard !image.running,!image.reviewOpen,image.catalog==nil,image.panel==nil else{message("请先完成当前影像任务。");return}
        image.setImageExample(example);show("image")
    }
    func message(_ text:String){alert=text;show("main")}
    func choose(){
        if let url=StudioFiles.pick(["eon","eoncase","eoncta","eonview","msh","vtu","pvtu","pvd","yaml","yml","json","npz","nii","gz","mha","nrrd","zip"]){open(url)}
    }
    static func route(_ url:URL)throws->String {
        let file=StudioFiles.resolvedInput(url)
        if (try? file.resourceValues(forKeys:[.isDirectoryKey]).isDirectory)==true{return "image"}
        let ext=file.pathExtension.lowercased()
        switch ext{
        case "eon","zip":return "cardio"
        case "eoncase","pvtu","vtu","pvd":return "sim"
        case "msh":return "mesh"
        case "eonview":
            let raw=try SJ(data:Data(contentsOf:file.deletingLastPathComponent().checked(file.lastPathComponent,maxBytes:8<<20)))
            guard let area=SuiteModule(rawValue:raw["module"].text)else{throw StudioFailure("结果未标明所属工作区")}
            return area.id
        case "json","yaml","yml":
            let config=try StudioFiles.read(file,limit:2<<20)
            if let raw=try? SJ(data:Data(config.utf8)){
                if raw["format"].text=="eonstudio-cta" && file.lastPathComponent=="tree1d.json" {return "ctaTree"}
                if !raw["geometry"].isNull {return "mesh"}
                if !raw["mesh"].isNull {return "sim"}
                if CardioStore.isWorkspace(raw) {return "project"}
                if !raw["modules"].items.isEmpty{return "cardio"}
            }
            return config.range(of:#"(?m)^\s*['"]?mesh['"]?\s*:"# ,options:.regularExpression) != nil ? "sim":"cardio"
        default:
            if SuiteModule.image.formats.contains(ext){return "image"}
            throw StudioFailure("无法根据文件类型确定工作区")
        }
    }
    func open(_ url:URL){
        guard url.isFileURL else{return}
        let file=StudioFiles.resolvedInput(url)
        do{
            let area=try Self.route(file)
            if area=="ctaTree" {
                useCardio{$0.importVascular(file.deletingLastPathComponent())}
            }else if area=="cardio" || area=="project"{
                useCardio{store in
                    if file.pathExtension.lowercased()=="zip"{store.importPackage(file)}
                    else{store.open(file,projectJSON:area=="project")}
                }
            }else if let kind=SuiteModule(rawValue:area){
                let store=model(kind)
                guard !store.running else{message(kind.title+" 仍在计算");return}
                guard !store.reviewOpen,store.catalog==nil,store.panel==nil else{message("请先完成 "+kind.title+" 的当前操作。");return}
                store.select(file)
                show(area)
            }
        }catch{message(error.localizedDescription)}
    }
    func launchArguments(_ arguments:[String]){
        if let index=arguments.firstIndex(of:"--open"),arguments.indices.contains(index+1){
            open(URL(fileURLWithPath:arguments[index+1]))
        }
    }
    var active:[String] {
        var work=suites.filter{$0.running}.map{$0.module.title}
        if viewer.isRunning{work.append("三维分析")}
        if cardio.running{work.append("EONCardio")}
        return work
    }
    var unsaved:[String]{
        var list=suites.filter{$0.dirty}.map{$0.module.title}
        if cardio.dirty {list.append("EONCardio")}
        return list
    }
    func stopAll()async{
        opening?.cancel();cardio.stop();viewer.stop();viewer.cancel()
        for item in suites{item.pause();item.stop()}
        await cardio.settled()
        for item in suites{await item.settled()}
        while viewer.isRunning {try? await Task.sleep(for:.milliseconds(65))}
    }
}
