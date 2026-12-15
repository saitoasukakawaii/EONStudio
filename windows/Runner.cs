using System.Diagnostics;
using System.Globalization;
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

internal sealed record Trace(string Name, double[] X, double[] Y);
internal sealed record Result(string Status, List<Trace> Traces)
{
    static double Number(string raw)
    {
        var value = double.Parse(raw, NumberStyles.Float, CultureInfo.InvariantCulture);
        if (!double.IsFinite(value)) throw new InvalidDataException("结果包含非有限数值");
        return value;
    }

    public static Result Read(string folder, JsonNode settings, CancellationToken token)
    {
        bool periodic = settings["periodic"] != null;
        var receipt = JsonNode.Parse(File.ReadAllText(Path.Combine(folder,"complete.json")))!;
        if (receipt["status"]?.GetValue<string>() != "completed" ||
            (periodic ? receipt["mode"]?.GetValue<string>() != "periodic" : receipt["mode"] != null))
            throw new InvalidDataException("完成回执与任务不一致");

        string status = "瞬态计算完成";
        if (periodic)
            status = receipt["converged"]!.GetValue<bool>() ? "周期计算收敛" : "周期计算完成，未收敛";
        else if (receipt["accepted_steps"]!.GetValue<long>() < 1)
            throw new InvalidDataException("没有已接受时间步");

        string file = Path.Combine(folder, periodic ? "periodic_last.csv" : "interfaces.csv");
        using var reader = File.OpenText(file);
        string header = reader.ReadLine() ?? "";
        var columns = header.Split(',');
        if (periodic ? columns.Length<2 || columns[0]!="phase_s" || columns.Any(string.IsNullOrWhiteSpace) || columns.Distinct().Count()!=columns.Length
            : header!="time_s,junction,pressure_pa,residual_m3,iterations,rejected_steps")
            throw new InvalidDataException("不支持的结果表头");

        Dictionary<string,(List<double> X,List<double> Y)> series = [];
        int samples = 0;
        void Add(string name, double time, double value)
        {
            if (++samples > 2_000_000) throw new InvalidDataException("超出预览上限，请查看原始 CSV");
            if (!series.TryGetValue(name, out var points)) series[name] = points = ([],[]);
            if (points.X.Count>0 && points.X[^1]>=time) throw new InvalidDataException("时间序列非递增");
            points.X.Add(time);
            points.Y.Add(value);
        }
        while (reader.ReadLine() is string line)
        {
            token.ThrowIfCancellationRequested();
            var fields = line.Split(',');
            if (fields.Length!=columns.Length || fields[1].Length==0) throw new InvalidDataException("结果行缺失");
            var t = Number(fields[0]);
            if (periodic)
            {
                for (int i=1; i<columns.Length; i++) Add(columns[i],t,Number(fields[i]));
            }
            else
            {
                Add(fields[1]+" · P [Pa]", t, Number(fields[2]));
                Add(fields[1]+" · ΔV [m³]", t, Number(fields[3]));
            }
        }
        if (samples==0) throw new InvalidDataException("结果为空");
        if (periodic)
        {
            var controls=settings["periodic"]!;
            var meta=JsonNode.Parse(File.ReadAllText(Path.Combine(folder,"periodic.json")))!;
            int phases=controls["phases"]!.GetValue<int>();
            int limit=controls["max_cycles"]!.GetValue<int>();
            int required=controls["consecutive"]!.GetValue<int>();
            int cycles=meta["cycles"]!.GetValue<int>();
            int stable=meta["stable_cycles"]!.GetValue<int>();
            bool converged=receipt["converged"]!.GetValue<bool>();
            double period=60.0/settings["hr"]!.GetValue<double>();
            if (!double.IsFinite(period) || period<=0 || meta["period_s"]!.GetValue<double>()!=period ||
                meta["phases"]!.GetValue<int>()!=phases || meta["max_cycles"]!.GetValue<int>()!=limit ||
                meta["required_stable_cycles"]!.GetValue<int>()!=required ||
                meta["converged"]!.GetValue<bool>()!=converged || cycles<1 || cycles>limit ||
                stable<0 || stable>=cycles || stable>required || converged!=(stable==required) ||
                (!converged && cycles!=limit) || meta["accepted_steps"]!.GetValue<long>()<cycles*phases)
                throw new InvalidDataException("周期回执与计算参数或完成状态不一致");
            // All columns share the same phase grid, written with 17 significant digits.
            var grid=series.First().Value.X;
            if (grid.Count!=phases || grid.Where((t,i)=>t!=period*((i+1.0)/phases)).Any())
                throw new InvalidDataException("周期相位网格与计算参数不一致");
            status+=$" · 共 {cycles} 拍 · 连续稳定 {stable}/{required} 拍";
        }
        return new(status, series.Select(p => new Trace(p.Key,p.Value.X.ToArray(),p.Value.Y.ToArray())).ToList());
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
            var manifest = JsonNode.Parse(File.ReadAllText(Path.Combine(dir,"manifest.json")))!;
            if (manifest["version"]!.GetValue<int>()!=1 || manifest["domains"]!.AsArray().Count<2 ||
                manifest["junctions"]!.AsArray().Count<1) throw new InvalidDataException("编译清单不完整");
            var settings=manifest["settings"]!;
            if ((requested?["periodic"]!=null)!=(settings["periodic"]!=null) ||
                !JsonNode.DeepEquals(requested?["coupling"],settings["coupling"]))
                throw new InvalidDataException("图编译器未保留计算模式或耦合参数");
            if (compileOnly) return null;
            if (!File.Exists(tools.Solver)) throw new FileNotFoundException("请在工具设置中指定 eon-multiscale.exe");
            if (settings["coupling"] is JsonObject { Count: > 0 } &&
                await Execute(tools.Solver,"--coupling-options-version")!="EON_MULTISCALE_CONTROLS_1")
                throw new InvalidDataException("求解器不支持当前耦合参数，请更新 eon-multiscale");
            report(false,"启动 eon-multiscale");
            await Execute(tools.Solver,"manifest.json","output");
            var result=Result.Read(Path.Combine(dir,"output"),settings,token);
            if (settings["periodic"]==null)
            {
                var steps=JsonNode.Parse(File.ReadAllText(Path.Combine(dir,"output","complete.json")))!
                    ["accepted_steps"]!.GetValue<long>();
                var end=manifest["settings"]!["duration_s"]!.GetValue<double>();
                var names=manifest["junctions"]!.AsArray().Select(j=>j!["name"]!.ToString()).ToHashSet();
                if (result.Traces.Count!=2*names.Count || result.Traces.Any(t=>
                    !names.Contains(t.Name.Split(' ')[0]) || t.X.Length!=steps || t.X[^1]!=end || t.X[0]<=0))
                    throw new InvalidDataException("接口名称、步数或终止时间与回执不匹配");
            }
            return result;
        }
        catch (Exception ex)
        {
            await errors.WriteLineAsync(ex.Message);
            throw;
        }
    }
}
