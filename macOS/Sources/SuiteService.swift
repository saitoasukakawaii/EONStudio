import Foundation
import CryptoKit

enum SuiteModule:String,Identifiable,CaseIterable,Sendable {
    case image,mesh,sim
    var id:String{rawValue}
    var title:String{switch self{case .image:"EONMedImage";case .mesh:"EONMesh";case .sim:"EONSim"}}
    var heading:String{switch self{case .image:"影像分割与截面测量";case .mesh:"管道网格与单元质量";case .sim:"三维有限元求解"}}
    var symbol:String{switch self{case .image:"square.3.layers.3d";case .mesh:"cube.transparent";case .sim:"water.waves"}}
    var tint:String{switch self{case .image:"#008D80";case .mesh:"#7452CF";case .sim:"#2571CD"}}
    var formats:[String]{
        switch self {
        case .image:["npz","nii","gz","mha","nrrd","eoncta"]
        case .mesh:["json","msh"]
        case .sim:["eoncase","yaml","yml","json","msh","vtu","pvtu","pvd"]
        }
    }
    var hint:String {
        switch self {
        case .image:"打开一组经典 CT 或 MR、NIfTI、MHA、NRRD、NPZ，或运行合成狭窄管。查看正交切片、掩膜和沿程曲线。"
        case .mesh:"编辑管道配方，生成流体或共形流固双域四面体网格。也可打开已有的 Gmsh 网格，检查单元质量。"
        case .sim:"打开 YAML、JSON、MSH 或解剖模型，运行本机 PETSc 求解。已有 VTU、PVTU 和配对 PVD 可直接回放。"
        }
    }
}

private actor SuiteIntegrity {
    static let shared=SuiteIntegrity()
    private var verified=Set<URL>()
    private func check(_ url:URL,_ sha:String)throws{
        let input=try FileHandle(forReadingFrom:url)
        defer{try? input.close()}
        var digest=SHA256()
        while let block=try input.read(upToCount:1<<20),!block.isEmpty {
            try Task.checkCancellation();digest.update(data:block)
        }
        guard digest.finalize().map({String(format:"%02x",$0)}).joined()==sha else {
            throw StudioFailure("随包文件校验失败 · "+url.lastPathComponent)
        }
    }
    func verify(_ runtime:URL,numerics:Bool)throws {
        let modules=runtime.child("modules")
        if !verified.contains(modules){
            let versions=try SJ(data:Data(contentsOf:modules.checked("sources.json")))
            try check(runtime.checked("SuiteWorker.py"),versions["worker_sha256"].text)
            try check(runtime.checked("libeonmesh_sdk.dylib"),versions["mesh_sdk_sha256"].text)
            let files=try modules.decode([String:String].self,file:"files.json")
            guard !files.isEmpty else {throw StudioFailure("缺少工作区运行库清单")}
            for (name,expected) in files {try check(modules.checked(name,maxBytes:512<<20),expected)}
            verified.insert(modules)
        }
        let kit=runtime.child("solver")
        if numerics && !verified.contains(kit){
            let files=try SJ(data:Data(contentsOf:kit.checked("manifest.json")))["provenance"]
            guard !files["bin/eonsim"].isNull else {throw StudioFailure("求解器清单不完整")}
            for (name,record) in files.fields {try check(kit.checked(name,maxBytes:256<<20),record["sha256"].text)}
            verified.insert(kit)
        }
    }
}

struct SuiteService:Sendable {
    let runtime:URL
    let output:URL
    var solver:URL{runtime.child("solver/bin/eonsim")}
    var modules:URL{runtime.child("modules")}
    var interpreter:URL{runtime.child("engine/python/bin/python3")}
    init(runtime:URL?=nil,output:URL?=nil){
        self.runtime=runtime ?? CardioService().runtime
        self.output=output ?? FileManager.default.urls(for:.applicationSupportDirectory,in:.userDomainMask).first!.child("EONStudio")
    }
    func sample(_ module:SuiteModule,wall:Bool=false)->URL?{
        switch module {
        case .image:nil
        case .mesh:modules.child(wall ? "tube-fsi.json":"tube-cfd.json")
        case .sim:modules.child("rotated_channel.yaml")
        }
    }
    func create(_ root:URL)throws -> URL {
        let fs=FileManager.default
        try fs.createDirectory(at:root,withIntermediateDirectories:true)
        let date=Date.now.formatted(.iso8601).replacingOccurrences(of:":",with:"")
        let location=root.child(date+"-"+UUID().uuidString.prefix(10))
        try fs.createDirectory(at:location,withIntermediateDirectories:false,attributes:[.posixPermissions:0o700])
        return location
    }
    func run(_ request:SJ,in folder:URL)async throws {
        let fs=FileManager.default
        let artifact=switch request["module"].text {
        case "dicom_index":"series.json"
        case "dicom_preview":"preview.json"
        case "sections","move_center":"study.json"
        case "reconstruct":"tree1d.json"
        case "branch_cpr":"strip.json"
        default:"result.eonview"
        }
        let solve=request["module"].text=="sim" && !["vtu","pvtu","pvd"].contains(URL(fileURLWithPath:request["source"].text).pathExtension.lowercased())
        let selected=solve ? URL(fileURLWithPath:request["solver"].text):nil
        if let selected,!fs.isExecutableFile(atPath:selected.path){throw StudioFailure("请指定可执行的 EONSim 求解器")}
        guard fs.isExecutableFile(atPath:interpreter.path) else {throw StudioFailure("未找到计算组件。请将此工作区与同一版本的 EONStudio.app 放在同一目录。")}
        try await SuiteIntegrity.shared.verify(runtime,numerics:selected==solver)
        try Task.checkCancellation()
        try request.data(pretty:true).write(to:folder.child("request.json"),options:.withoutOverwriting)
        let log=folder.child("worker.log")
        try Data().write(to:log,options:.withoutOverwriting)
        let file=try FileHandle(forWritingTo:log)
        defer{try? file.close()}
        let child=Process()
        child.executableURL=interpreter
        child.currentDirectoryURL=folder
        child.environment=NumericalEnvironment.make(solver:selected,runtime:runtime)
        child.arguments=["-I","-B","-X","utf8","-u",runtime.child("SuiteWorker.py").path]
        child.standardOutput=file;child.standardError=file;child.standardInput=FileHandle.nullDevice
        try child.run()
        try await withTaskCancellationHandler{
            child.waitUntilExit()
            try Task.checkCancellation()
            guard child.terminationStatus==0 && fs.fileExists(atPath:folder.child(artifact).path) else {
                let detail=Configuration.message(folder).trimmingCharacters(in:.whitespacesAndNewlines)
                if detail=="seed outside threshold mask"{throw StudioFailure("种子不在阈值范围内，请重选种子或调整上下限")}
                throw StudioFailure(detail.isEmpty ? "计算未完成 · \(child.terminationStatus)":detail)
            }
        }onCancel:{if child.isRunning{child.terminate()}}
    }
    func audit(_ source:URL)async throws->SJ {
        try await SuiteIntegrity.shared.verify(runtime,numerics:false)
        let bridge=CardioService(root:output.child("Audit"),runtime:runtime,
                                host:FileManager.default.isExecutableFile(atPath:runtime.child("dotnet/dotnet").path) ?
                                    runtime.child("dotnet/dotnet"):runtime.deletingLastPathComponent().deletingLastPathComponent().child("dotnet/dotnet"))
        return try await bridge.request("meshAudit",["path":.string(source.path)])
    }
    static func template(mesh:String)->String{
        let file=String(decoding:(try? SJ.string(mesh).data()) ?? Data(),as:UTF8.self)
        return """
        mesh: \(file)
        output: solution.vtu
        fluid:
          mode: stokes
          density: 1060
          viscosity: 0.0035
          boundaries:
            - {tag: 1, type: traction, value: [1, 0, 0]}
            - {tag: 2, type: traction, value: [0, 0, 0]}
            - {tag: 3, type: velocity, value: [0, 0, 0]}
        solver:
          relative_tolerance: 1.e-8
          absolute_tolerance: 1.e-12
          maximum_iterations: 50
        """
    }
    static func tail(_ folder:URL)->String{
        ["worker.log","solver.log"].compactMap{name->String? in
            guard let url=try? folder.checked(name,maxBytes:2<<30),let h=try? FileHandle(forReadingFrom:url)else{return nil}
            defer{try? h.close()}
            if let size=try? h.seekToEnd(){try? h.seek(toOffset:size>128<<10 ? size-UInt64(128<<10):0)}
            let bytes=(try? h.readToEnd()) ?? Data()
            return bytes.isEmpty ? nil:name+"\n"+String(decoding:bytes,as:UTF8.self)
        }.joined(separator:"\n\n")
    }
}
