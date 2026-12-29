import Foundation

/// The native canvas and the other Studio desktop share the project format, validation and solvers.
/// No network listener or embedded web view. Only the signed bundled host receives JSON over a pipe.
struct CardioService: Sendable {
    let root: URL
    let runtime: URL
    let host: URL

    init(root: URL? = nil, runtime: URL? = nil, host: URL? = nil) {
        let appSupport = FileManager.default.urls(for:.applicationSupportDirectory, in:.userDomainMask).first!
        self.root = root ?? appSupport.child("EONStudio/Cardio")
        #if SWIFT_PACKAGE
        let development = URL(fileURLWithPath:Configuration.defaultWorkspace).child("build")
        let package=Configuration.developmentApp?.child("Contents/Resources/Cardio")
        let selected=runtime ?? package ?? development.child("mac-port/runtime")
        self.runtime = selected
        let embedded=selected.child("dotnet/dotnet")
        self.host = host ?? (package != nil || FileManager.default.isExecutableFile(atPath:embedded.path)
                             ? embedded:development.child("dotnet/dotnet"))
        #else
        let embedded = runtime ?? (Configuration.workerResources ?? Bundle.main.bundleURL).child("Cardio")
        self.runtime = embedded
        self.host = host ?? embedded.child("dotnet/dotnet")
        #endif
    }

    func request(_ action:String, _ input:SJ = [:],
                 progress:@escaping @Sendable(String,Bool)->Void = {_,_ in}) async throws -> SJ {
        let request = input.with("action",.string(action)).with("root",.string(root.path))
        let program = runtime.child("Cardio.dll")
        guard FileManager.default.isExecutableFile(atPath:host.path),
              FileManager.default.fileExists(atPath:program.path) else {
            throw StudioFailure("未找到本机心血管引擎。请将此工作区与同一版本的 EONStudio.app 放在同一目录。")
        }
        try FileManager.default.createDirectory(at:root,withIntermediateDirectories:true)
        let child = Process()
        child.executableURL = host
        child.arguments = [program.path]
        child.currentDirectoryURL = root
        var env = ProcessInfo.processInfo.environment
        for key in Array(env.keys) where key.hasPrefix("DOTNET_") || key.hasPrefix("COMPlus_") ||
            key.hasPrefix("CORECLR_") || key.hasPrefix("PYTHON") || key.hasPrefix("CODEX_") ||
            key.hasPrefix("OPENAI_") || ["GEMINI_API_KEY","GOOGLE_API_KEY","DEEPSEEK_API_KEY"].contains(key) { env.removeValue(forKey:key) }
        env["DOTNET_ROOT"] = host.deletingLastPathComponent().path
        env["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1"
        env["DOTNET_NOLOGO"] = "1"
        env["DOTNET_EnableDiagnostics"] = "0"
        env["PATH"] = "/usr/bin:/bin:/usr/sbin:/sbin:/opt/homebrew/bin:/usr/local/bin"
        child.environment = env
        let pipe = Pipe(), output = Pipe()
        child.standardInput = pipe
        child.standardOutput = output
        child.standardError = FileHandle.nullDevice
        let payload = try request.data() + Data([10])
        try Task.checkCancellation()
        try child.run()
        return try await withTaskCancellationHandler {
            defer {
                try? pipe.fileHandleForWriting.close()
                try? output.fileHandleForReading.close()
                if child.isRunning { child.terminate() }
            }
            try pipe.fileHandleForWriting.write(contentsOf:payload)
            try pipe.fileHandleForWriting.close()
            var pending = Data()
            var result:SJ?, failure:String?
            while true {
                let chunk = output.fileHandleForReading.availableData
                guard !chunk.isEmpty else { break }
                pending.append(chunk)
                guard pending.count <= 256 << 20 else { throw StudioFailure("单次返回结果过大，请减少选中的通道") }
                // Remember the previous end, otherwise searching a multi-MiB trace repeatedly is quadratic.
                var offset = pending.endIndex - chunk.count
                while let newline = pending[offset...].firstIndex(of:10) {
                    let message = try SJ(data: Data(pending[..<newline]))
                    pending.removeSubrange(..<pending.index(after:newline))
                    offset = pending.startIndex
                    if !message["progress"].isNull { progress(message["progress"].text,message["error"].flag) }
                    if !message["failure"].isNull { failure = message["failure"].text }
                    if !message["result"].isNull { result = message["result"] }
                }
            }
            child.waitUntilExit()
            try Task.checkCancellation()
            if let failure { throw StudioFailure(failure) }
            guard child.terminationStatus == 0,let result else {
                throw StudioFailure("本机心血管引擎已退出，状态码 \(child.terminationStatus)")
            }
            return result
        } onCancel: {
            if child.isRunning { child.terminate() }
        }
    }
}
