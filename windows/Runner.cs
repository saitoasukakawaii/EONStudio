using System.Diagnostics;
using System.IO;
using System.Text.Json.Nodes;

namespace EONStudio;

internal record Tools(string Python, string Compiler, string Solver)
{
    public static string Home => Path.Combine(Environment.GetFolderPath(
        Environment.SpecialFolder.LocalApplicationData), "EONStudio");
    public static string Config => Path.Combine(Home, "tools.json");

    public static Tools Load() => Load(Config);
    internal static Tools Load(string config)
    {
        if (!File.Exists(config)) return RuntimeFiles.Bundled;
        var custom=System.Text.Json.JsonSerializer.Deserialize<Tools>(File.ReadAllText(config));
        if (custom==null || string.IsNullOrWhiteSpace(custom.Python) ||
            string.IsNullOrWhiteSpace(custom.Compiler) || string.IsNullOrWhiteSpace(custom.Solver))
            throw new InvalidDataException("工具设置不完整，请重新选择工具");
        return custom;
    }

    public void Save()
    {
        Directory.CreateDirectory(Home);
        File.WriteAllText(Config, System.Text.Json.JsonSerializer.Serialize(this));
    }
}

internal static class Runner
{
    public static async Task<Result?> Run(Tools tools, byte[] input, string dir, bool compileOnly,
        Action<bool,string> report, CancellationToken token)
    {
        Project.Check(input, true);
        var requested = JsonNode.Parse(input)!["settings"];
        Directory.CreateDirectory(dir);
        RunArchive.Begin(dir);
        await File.WriteAllBytesAsync(Path.Combine(dir,"input.eon"),input,token);
        using var output = new StreamWriter(Path.Combine(dir,"run.log")) { AutoFlush=true };
        using var errors = new StreamWriter(Path.Combine(dir,"error.log")) { AutoFlush=true };

        // Only between child processes, while neither drain owns the writer.
        async Task Announce(string message)
        {
            await output.WriteLineAsync(message);
            report(false,message);
        }

        async Task<string?> Execute(string exe, params string[] args)
        {
            token.ThrowIfCancellationRequested();
            ProcessStartInfo info = new(exe) {
                WorkingDirectory=dir, UseShellExecute=false, RedirectStandardOutput=true,
                RedirectStandardError=true, CreateNoWindow=true
            };
            foreach (string arg in args) info.ArgumentList.Add(arg);
            using var process = Process.Start(info) ?? throw new IOException("无法启动 "+exe);
            using var kill = token.Register(() =>
            {
                try { if (!process.HasExited) process.Kill(entireProcessTree:true); }
                catch (InvalidOperationException) { }
                catch (System.ComponentModel.Win32Exception) { }
            });
            string? firstLine=null;
            async Task Drain(StreamReader source, StreamWriter log, bool error)
            {
                var timer = Stopwatch.StartNew();
                int count = 0;
                try
                {
                    while (await source.ReadLineAsync().ConfigureAwait(false) is string line)
                    {
                        if (!error) firstLine ??= line;
                        await log.WriteLineAsync(line).ConfigureAwait(false);
                        if (++count<=100 || timer.ElapsedMilliseconds>=100)
                        {
                            report(error,line);
                            timer.Restart();
                        }
                    }
                }
                catch
                {
                    if (!process.HasExited) process.Kill(true);
                    throw;
                }
            }
            await Task.WhenAll(Drain(process.StandardOutput,output,false),
                Drain(process.StandardError,errors,true),process.WaitForExitAsync());
            token.ThrowIfCancellationRequested();
            if (process.ExitCode!=0) throw new InvalidOperationException($"{Path.GetFileName(exe)} 退出码 {process.ExitCode}");
            return firstLine;
        }

        try
        {
            var bundled=RuntimeFiles.Bundled;
            if (tools.Python==bundled.Python || tools.Compiler==bundled.Compiler || (!compileOnly && tools.Solver==bundled.Solver))
            {
                RuntimeFiles.Verify(RuntimeFiles.Root,token);
                await Announce("随包工具文件校验通过");
            }
            await Announce("图编译器   "+tools.Compiler);
            if (!File.Exists(tools.Compiler)) throw new FileNotFoundException("请在工具设置中指定 multiscale_graph.py");
            await Execute(tools.Python,"-I",tools.Compiler,"input.eon","--out","manifest.json");
            var manifest = RunArchive.Manifest(dir,requested);
            var settings=manifest["settings"]!;
            if (compileOnly) return null;
            if (!File.Exists(tools.Solver)) throw new FileNotFoundException("请在工具设置中指定 eon-multiscale.exe");
            if (settings["coupling"] is JsonObject { Count: > 0 } &&
                await Execute(tools.Solver,"--coupling-options-version")!="EON_MULTISCALE_CONTROLS_1")
                throw new InvalidDataException("求解器不支持当前耦合参数，请更新 eon-multiscale");
            await Announce("启动求解器   "+tools.Solver);
            await Execute(tools.Solver,"manifest.json","output");
            var result=RunArchive.ReadOutput(dir,manifest,token);
            RunArchive.Complete(dir,result,token);
            return result;
        }
        catch (Exception ex)
        {
            await errors.WriteLineAsync(ex.Message);
            throw;
        }
    }
}
