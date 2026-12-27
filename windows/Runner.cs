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
    public static Task<Result?> Run(Tools tools,MixedPlan plan,string dir,bool compileOnly,
        Action<bool,string> report,CancellationToken token)=>
        Run(tools,plan.Model,dir,compileOnly,report,token,plan.Drivers,plan.Editor,plan.Regulation,plan.Monitor);

    public static async Task<Result?> Run(Tools tools, byte[] input, string dir, bool compileOnly,
        Action<bool,string> report, CancellationToken token,JsonArray? drivers=null,byte[]? editor=null,JsonArray? regulation=null,bool monitor=false)
    {
        var timer=Stopwatch.StartNew();
        Project.Check(input, true);
        var graph=JsonNode.Parse(input)!;
        var requested=graph["settings"];
        var beds=graph["nodes"]!.AsArray().Where(n=>n!["type"]!.ToString() is "BC_pairedTree" or "BC_pairedMultiWK" or TerminalBoundary.Kind)
            .ToDictionary(n=>n!["id"]!.ToString(),n=>n!["type"]!.ToString()==TerminalBoundary.Kind?
                n["params"]!["kind"]!.ToString():n["type"]!.ToString()[3..]);
        bool needsFeedback=regulation is {Count:>0}||beds.Values.Any(kind=>!kind.StartsWith("paired",StringComparison.Ordinal));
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
                        bool update=line.StartsWith("progress ",StringComparison.Ordinal)||line.StartsWith("eon_diag ",StringComparison.Ordinal);
                        if (++count==1||(!update&&count<=100)||timer.ElapsedMilliseconds>=100)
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
            var solver=tools.Solver;
            if(editor!=null)await File.WriteAllBytesAsync(Path.Combine(dir,"editor.eon"),editor,token);
            bool variable=requested?["adaptive"]!=null||requested?["study_substeps"]!=null;
            if(variable||beds.Count!=0||drivers is {Count:>0}||needsFeedback){
                if(tools.Solver==bundled.Solver){
                    var dedicated=Path.Combine(RuntimeFiles.Root,"native",RuntimeFiles.NativeName("eon-driven"));
                    if(File.Exists(dedicated)){
                        var index=JsonNode.Parse(File.ReadAllBytes(Path.Combine(RuntimeFiles.Root,"files.json")))!;
                        if(index["native/"+RuntimeFiles.NativeName("eon-driven")]==null)throw new InvalidDataException("时变求解器未列入校验清单");
                        solver=dedicated;
                    }
                }
                if(needsFeedback&&await Execute(solver,"--studio-regulation-version")!="STUDIO_REGULATION_1")
                    throw new InvalidDataException("此内核不支持耦合末梢调节与单端负载，请切换到当前随包版本");
                if(variable&&await Execute(solver,"--studio-variable-version")!="STUDIO_VARIABLE_1")
                    throw new InvalidDataException("求解器不支持自适应时间步或指定子步，请使用当前随包版本");
                if(beds.Count!=0&&await Execute(solver,"--studio-bed-version")!="STUDIO_BEDS_1")
                    throw new InvalidDataException("耦合求解器不支持成对动静脉负载，请切换到当前随包内核");
            }
            if(drivers is {Count:>0}){
                if(await Execute(solver,"--studio-drive-version")!="STUDIO_DRIVES_1")
                    throw new InvalidDataException("耦合内核不支持时变驱动，请切换到匹配的随包工具");
                await File.WriteAllTextAsync(Path.Combine(dir,"drives.json"),drivers.ToJsonString(),token);
                await Execute(tools.Python,"-I","-B",tools.Compiler,"input.eon","--out","manifest.json","--studio-drives","drives.json");
            }else await Execute(tools.Python,"-I","-B",tools.Compiler,"input.eon","--out","manifest.json");
            var manifest = RunArchive.Manifest(dir,requested);
            if(drivers is {Count:>0}&&manifest["domains"]!.AsArray().Sum(d=>d!["drives"]?.AsArray().Count??0)!=drivers.Count)
                throw new InvalidDataException("编译后的边界数量不匹配");
            foreach(var domain in manifest["domains"]!.AsArray().Where(d=>d!["dimension"]!.ToString()=="bed")){
                var cfg=domain!["config"]!;
                if(!beds.Remove(cfg["name"]!.ToString(),out var type)||type!=cfg["type"]!.ToString()||
                   domain["ports"]!.AsArray().Count!=(type.StartsWith("paired",StringComparison.Ordinal)?2:1))
                    throw new InvalidDataException("末梢负载的名称、类型或端口不匹配");
            }
            if(beds.Count!=0)throw new InvalidDataException("编译后的网络丢失了末梢负载");
            MixedRegulation.Attach(dir,manifest,regulation,monitor);
            var settings=manifest["settings"]!;
            if(monitor)await Announce("关闭调节，仅记录出口逐拍压力与净流量。按相同计算时长运行。");
            else if(regulation is {Count:>0}){
                var period=60/settings["hr"]!.GetValue<double>();
                var duration=MixedRegulation.Duration(settings,period);
                foreach(var row in regulation){
                    var options=OutletRegulation.Read(row!.AsObject(),"parameters");
                    uint n=options.Interval(period);
                    await Announce($"{row["label"]}   τ = {options.Tau:G6} s，T = {period:G6} s，每 {n} 拍检查阻抗"+
                        (duration<=n*period*(1+8*OutletRegulation.Epsilon)?"，本次时长不足以看到更新后的波形":""));
                }
                if(settings["periodic"]!=null)await Announce("慢调节已开启，按最大拍数计算。周期误差仅反映相邻拍的波形差异。");
            }
            if (compileOnly) return null;
            if (!File.Exists(tools.Solver)) throw new FileNotFoundException("请在工具设置中指定 "+RuntimeFiles.NativeName("eon-multiscale"));
            if (settings["coupling"] is JsonObject { Count: > 0 } &&
                await Execute(solver,"--coupling-options-version")!="EON_MULTISCALE_CONTROLS_1")
                throw new InvalidDataException("求解器不支持当前耦合参数，请更新 eon-multiscale");
            await Announce("启动求解器   "+solver);
            double ready=timer.Elapsed.TotalSeconds;
            await Execute(solver,"manifest.json","output");
            double solved=timer.Elapsed.TotalSeconds;
            var result=RunArchive.ReadOutput(dir,manifest,token);
            RunArchive.Complete(dir,result,token);
            await Announce($"用时   校验及编译 {ready:F3} s   求解进程 {solved-ready:F3} s   结果读取与归档 {timer.Elapsed.TotalSeconds-solved:F3} s");
            return result;
        }
        catch (Exception ex)
        {
            await errors.WriteLineAsync(ex.Message);
            throw;
        }
    }
}
