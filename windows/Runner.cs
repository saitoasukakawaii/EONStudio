using System.Diagnostics;
using System.IO;
using System.Text.Json.Nodes;

namespace EONStudio;

internal record Tools(string Python, string Compiler, string Solver)
{
    public static string Home => Path.Combine(Environment.GetFolderPath(
        Environment.SpecialFolder.LocalApplicationData), "EONStudio");
    public static string Config => Path.Combine(Home, "tools.json");

    public static Tools Load() => File.Exists(Config)
        ? System.Text.Json.JsonSerializer.Deserialize<Tools>(File.ReadAllText(Config))!
        : new("python.exe", Project.Asset("multiscale_graph.py"), Project.Asset("eon-multiscale.exe"));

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
            if (!File.Exists(tools.Compiler)) throw new FileNotFoundException("请在工具设置中指定 multiscale_graph.py");
            await Execute(tools.Python,"-I",tools.Compiler,"input.eon","--out","manifest.json");
            var manifest = RunArchive.Manifest(dir,requested);
            var settings=manifest["settings"]!;
            if (compileOnly) return null;
            if (!File.Exists(tools.Solver)) throw new FileNotFoundException("请在工具设置中指定 eon-multiscale.exe");
            if (settings["coupling"] is JsonObject { Count: > 0 } &&
                await Execute(tools.Solver,"--coupling-options-version")!="EON_MULTISCALE_CONTROLS_1")
                throw new InvalidDataException("求解器不支持当前耦合参数，请更新 eon-multiscale");
            report(false,"启动 eon-multiscale");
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
