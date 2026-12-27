using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json.Nodes;

namespace EONStudio;

internal sealed record Trace(string Name, double[] X, double[] Y, string Unit)
{
    internal string? BedLabel {get;init;}
    internal bool Hold {get;init;}
    internal bool Elapsed {get;init;}
    internal string? CardiacMean {get;init;}
    public string Caption=>BedLabel??Name;
    public string Label => $"{Name} [{Unit}]";
}
internal sealed record Result(string Status, List<Trace> Traces, bool Periodic)
{
    public VariableStep? Steps {get;init;}
    public PeriodicAudit? Audit {get;init;}
    // Selected fields from the 0D solver's receipt. A transient run has no cycle test.
    internal JsonObject? ZeroCycle {get;init;}
    internal static double Number(string raw)
    {
        if (!double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture,out var value)) throw new InvalidDataException("结果数值格式错误");
        if (!double.IsFinite(value)) throw new InvalidDataException("结果包含非有限数值");
        return value;
    }

    static Dictionary<string,string> PeriodicUnits(string folder,string[] columns,CancellationToken token)
    {
        using var map=File.OpenText(Path.Combine(folder,"periodic_channels.csv"));
        if (map.ReadLine()!="channel,kind,abs_tol,junction")
            throw new InvalidDataException("周期通道表头无效");
        Dictionary<string,string> units=[];
        for (int i=1; i<columns.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            var fields=(map.ReadLine() ?? "").Split(',');
            string name=columns[i];
            if (fields.Length!=4 || fields[0]!=name || !char.IsAsciiLetter(name[0]) ||
                name.Any(c=>!char.IsAsciiLetterOrDigit(c) && c!='_') || Number(fields[2])<=0)
                throw new InvalidDataException("周期通道与末拍数据不匹配");
            units.Add(name,fields[1] switch
            {
                "pressure_pa" or "interface_pressure_pa" => "Pa",
                "flow_m3_s" or "interface_inward_flow_m3_s" => "m³/s",
                "volume_m3" => "m³",
                "area_m2" => "m²",
                _ => throw new InvalidDataException("未知周期通道类型 "+fields[1])
            });
        }
        if (map.ReadLine()!=null) throw new InvalidDataException("周期通道表过长");
        return units;
    }

    public static Result Read(string folder, JsonNode settings, CancellationToken token,bool feedback=false)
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

        Dictionary<string,string> units=periodic ? PeriodicUnits(folder,columns,token) : new();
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
                string id=fields[1];
                if (!char.IsAsciiLetter(id[0]) || id.Any(c=>!char.IsAsciiLetterOrDigit(c) && c!='_'))
                    throw new InvalidDataException("接口名称无效");
                units[id+" · P"]="Pa";
                units[id+" · ΔV"]="m³";
                Add(id+" · P", t, Number(fields[2]));
                Add(id+" · ΔV", t, Number(fields[3]));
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
                stable<0 || stable>=cycles || (!feedback&&stable>required) || converged!=(stable>=required) ||
                ((feedback||!converged) && cycles!=limit) || meta["accepted_steps"]!.GetValue<long>()<cycles*phases)
                throw new InvalidDataException("周期回执与计算参数或完成状态不一致");
            // All columns share the same phase grid, written with 17 significant digits.
            var grid=series.First().Value.X;
            if (grid.Count!=phases || grid.Where((t,i)=>t!=period*((i+1.0)/phases)).Any())
                throw new InvalidDataException("周期相位网格与计算参数不一致");
            if(feedback)status=converged?"调节计算完成，末拍波形稳定":"调节计算完成，末拍波形尚未稳定";
            status+=feedback?$" · 共 {cycles} 拍 · 连续稳定 {stable} 拍（要求 {required} 拍）":
                $" · 共 {cycles} 拍 · 连续稳定 {stable}/{required} 拍";
        }
        // Preserve one immutable time axis for channels on the same grid.
        var shared=series.First().Value.X.ToArray();
        var curves=new List<Trace>(series.Count);
        foreach(var (key,points) in series){
            var x=System.Runtime.InteropServices.CollectionsMarshal.AsSpan(points.X);
            curves.Add(new(key,x.SequenceEqual(shared)?shared:x.ToArray(),points.Y.ToArray(),units[key]));
        }
        return new(status,curves,periodic);
    }
}

internal static class Waveforms
{
    public const int Limit=4;

    public static bool Compatible(Trace first,Trace next) =>
        first.Unit==next.Unit && first.Elapsed==next.Elapsed &&
        (ReferenceEquals(first.X,next.X)||first.X.AsSpan().SequenceEqual(next.X));

    public static void Export(string path,bool periodic,IReadOnlyList<Trace> selected,CancellationToken token) =>
        ExportTable(path,periodic&&selected.FirstOrDefault()?.Elapsed!=true ? "phase_s" : "time_s",selected,token);

    public static void ExportTable(string path,string axis,IReadOnlyList<Trace> selected,CancellationToken token)
    {
        if (selected.Count is <1 or >Limit || selected.Select(t=>t.Name).Distinct().Count()!=selected.Count ||
            selected.Any(t=>t.X.Length==0 || t.X.Length!=t.Y.Length || !Compatible(selected[0],t)))
            throw new InvalidDataException("请选择单位相同、采样点一致的不同通道");
        var temporary=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            using (var writer=new StreamWriter(temporary,false,new UTF8Encoding(true)))
            {
                writer.Write(axis);
                foreach (var t in selected) writer.Write(","+t.Label);
                writer.WriteLine();
                for (int i=0; i<selected[0].X.Length; i++)
                {
                    token.ThrowIfCancellationRequested();
                    writer.Write(selected[0].X[i].ToString("R",CultureInfo.InvariantCulture));
                    foreach (var t in selected)
                    {
                        writer.Write(',');
                        writer.Write(t.Y[i].ToString("R",CultureInfo.InvariantCulture));
                    }
                    writer.WriteLine();
                }
            }
            token.ThrowIfCancellationRequested();
            File.Move(temporary,path,true);
        }
        finally { File.Delete(temporary); }
    }
}
