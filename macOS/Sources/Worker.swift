import Foundation

struct Configuration: Sendable {
    let workspace, interpreter, solver, output, resources: URL

    // The four optional workspace applications sit beside the main .app. They
    // contain their own signed Swift executable and share the main resources.
    static func resourceOwner(_ app:Bundle)->URL? {
        guard app.object(forInfoDictionaryKey:"EONPrimaryWorkspace") is String else{return app.resourceURL}
        let url=app.bundleURL.deletingLastPathComponent().child("EONStudio.app")
        guard let main=Bundle(url:url), main.bundleIdentifier=="org.eonstudio.mac",
              let build=app.object(forInfoDictionaryKey:"CFBundleVersion") as? String,
              main.object(forInfoDictionaryKey:"CFBundleVersion") as? String==build else{return nil}
        return main.resourceURL
    }
    static var workerResources: URL? {
        #if SWIFT_PACKAGE
        return Bundle.module.resourceURL
        #else
        return resourceOwner(.main)
        #endif
    }

    #if SWIFT_PACKAGE
    // Debug against one complete installation instead of mixing a staged engine,
    // frameworks and example data from different builds. Release apps ignore this.
    static var developmentApp:URL? {
        guard let path=ProcessInfo.processInfo.environment["EON_STUDIO_DEV_APP"],!path.isEmpty else{return nil}
        return URL(fileURLWithPath:(path as NSString).expandingTildeInPath).standardizedFileURL
    }
    #endif

    static var exampleResources: URL? {
        #if SWIFT_PACKAGE
        if let app=developmentApp{return app.child("Contents/Resources")}
        guard !defaultWorkspace.isEmpty else { return nil }
        return URL(fileURLWithPath: defaultWorkspace).child("build/mac/EONStudio.app/Contents/Resources")
        #else
        return resourceOwner(.main)
        #endif
    }

    static var defaultWorkspace: String {
        #if SWIFT_PACKAGE
        // Xcode puts development executables in DerivedData, outside the checkout.
        var folder = URL(fileURLWithPath: #filePath).deletingLastPathComponent()
        #else
        var folder = Bundle.main.bundleURL.deletingLastPathComponent()
        #endif
        for _ in 0..<5 {
            if FileManager.default.fileExists(atPath: folder.child("EONMesh/eonmesh").path),
               FileManager.default.fileExists(atPath: folder.child("EONSim-new").path) { return folder.path }
            folder.deleteLastPathComponent()
        }
        return ""
    }

    static var bundledResources:URL? {
        guard let base=exampleResources,
              FileManager.default.isExecutableFile(atPath:base.child("Cardio/engine/python/bin/python3").path) else{return nil}
        return base
    }

    static func load() throws -> Configuration {
        let preferences = UserDefaults.standard
        func local(_ key: String, _ fallback: String) -> URL {
            let text = preferences.string(forKey: key) ?? ""
            return URL(fileURLWithPath: ((text.isEmpty ? fallback : text) as NSString).expandingTildeInPath)
        }
        guard let bundle = workerResources else { throw StudioFailure("缺少应用资源") }
        if let bundle=bundledResources,(preferences.string(forKey:"interpreter") ?? "").isEmpty {
            let runtime=bundle.child("Cardio")
            let embedded=runtime.child("engine/python/bin/python3")
            let home=FileManager.default.urls(for:.applicationSupportDirectory,in:.userDomainMask).first!
            return Configuration(workspace:local("workspace",defaultWorkspace.isEmpty ? runtime.path:defaultWorkspace),
                                 interpreter:embedded,solver:local("solver",runtime.child("solver/bin/eonsim").path),
                                 output:local("runDirectory",home.child("EONStudio/EONSim").path),resources:bundle)
        }
        // URL(fileURLWithPath: "") would otherwise select the process's current directory.
        guard !(preferences.string(forKey: "workspace") ?? "").isEmpty || !defaultWorkspace.isEmpty else {
            throw StudioFailure("请在设置中选择包含 EONMesh 的工作区。")
        }
        let root = local("workspace", defaultWorkspace)
        guard FileManager.default.fileExists(atPath: root.child("EONMesh/eonmesh").path) else {
            throw StudioFailure("请在设置中选择包含 EONMesh 的工作区。")
        }
        return Configuration(workspace: root,
            interpreter: local("interpreter", root.child(".venv/bin/python").path),
            solver: local("solver", root.child("build/sim/eonsim").path),
            output: local("runDirectory", root.child("build/mac/runs").path),
            resources: bundle)
    }

    func prepare(source: URL, ranks: Int) throws -> (Process,URL) {
        let fs = FileManager.default
        guard fs.isExecutableFile(atPath: interpreter.path) else { throw StudioFailure("请在设置中选择 Python 解释器。") }
        let suffix = source.pathExtension.lowercased()
        guard ["eoncase","msh","pvd","pvtu","vtu"].contains(suffix), (1...64).contains(ranks) else {
            throw StudioFailure("文件类型或 MPI 进程数无效。")
        }
        if suffix == "eoncase", !fs.isExecutableFile(atPath: solver.path) {
            throw StudioFailure("请在设置中选择已编译的本机 EONSim 求解器。")
        }
        let folder = output.child(UUID().uuidString)
        try fs.createDirectory(at: folder, withIntermediateDirectories: true)
        let request: [String: Any] = ["module": suffix == "msh" ? "mesh" : "sim",
                                      "ranks": ranks, "source": source.path, "solver": solver.path]
        try JSONSerialization.data(withJSONObject: request).write(to: folder.child("request.json"), options: .atomic)
        let task = Process()
        task.currentDirectoryURL = folder
        task.executableURL = interpreter
        let runtime=resources.child("Cardio")
        let embedded=interpreter.standardizedFileURL==runtime.child("engine/python/bin/python3").standardizedFileURL
        task.arguments = ["-I","-B","-X","utf8"] + (embedded ? [runtime.child("SuiteWorker.py").path]:[resources.child("launch.py").path,workspace.path])
        task.environment=NumericalEnvironment.make(solver:solver,runtime:runtime)
        task.standardInput = FileHandle.nullDevice
        let log = folder.child("worker.log")
        try Data().write(to: log)
        let outputHandle = try FileHandle(forWritingTo: log)
        task.standardOutput = outputHandle
        task.standardError = outputHandle
        return (task,folder)
    }

    static func message(_ folder: URL) -> String {
        guard let h = try? FileHandle(forReadingFrom: folder.child("worker.log")) else { return "无法读取任务日志" }
        defer { try? h.close() }
        if let n = try? h.seekToEnd() { try? h.seek(toOffset: n > 4096 ? n - 4096:0) }
        let tail = (try? h.readToEnd()) ?? Data()
        return String(String(decoding: tail, as: UTF8.self).suffix(1500))
    }
}

/// Use the app's matched MPI launcher and runtime only for the app's own solver.
enum NumericalEnvironment {
    static func make(solver:URL?,runtime:URL)->[String:String]{
        let incoming=ProcessInfo.processInfo.environment
        var result=[String:String]()
        for key in ["USER","LOGNAME","HOME","TMPDIR","LANG","LC_CTYPE","SHELL","__CF_USER_TEXT_ENCODING"] {
            if let value=incoming[key] {result[key]=value}
        }
        for key in ["OMP_NUM_THREADS","VECLIB_MAXIMUM_THREADS","OPENBLAS_NUM_THREADS","ITK_GLOBAL_DEFAULT_NUMBER_OF_THREADS"] {
            result[key]="1"
        }
        var paths=["/usr/bin","/bin","/usr/sbin","/sbin"]
        if let solver {
            let mpi=runtime.child("solver")
            if solver.standardizedFileURL==mpi.child("bin/eonsim").standardizedFileURL {
                for key in ["OPAL_PREFIX","PRTE_PREFIX","PMIX_PREFIX"] {result[key]=mpi.path}
                paths.insert(mpi.child("bin").path,at:0)
            } else {
                paths=[solver.deletingLastPathComponent().path,"/opt/homebrew/bin","/usr/local/bin"]+paths
            }
        }
        result["PATH"]=paths.joined(separator:":")
        return result
    }
}
