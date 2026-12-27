using System.Globalization;
using System.IO;
using System.Text.Json.Nodes;

namespace EONStudio;

internal static class Analysis
{
    public static Trace Display(Trace trace,bool practical)
    {
        if (!practical) return trace;
        var (unit,factor)=trace.Unit switch
        {
            "Pa" => ("mmHg",1.0/133.322387415),
            "m³/s" => ("mL/s",1e6),
            "m³" => ("mL",1e6),
            "m²" => ("mm²",1e6),
            "m/s" => ("cm/s",100d),
            "Pa·s/m³" => ("mmHg·s/mL",1.0/133.322387415e6),
            "次" or "1" => (trace.Unit,1d),
            _ => throw new InvalidDataException("无法转换未知单位 "+trace.Unit)
        };
        var values=trace.Y.Select(y=>y*factor).ToArray();
        if (values.Any(v=>!double.IsFinite(v))) throw new InvalidDataException("转换超出数值范围");
        return trace with { Unit=unit,Y=values };
    }

    public static Trace Match(bool periodic,Trace primary,Result other,string id)
    {
        if (periodic!=other.Periodic) throw new InvalidDataException("不能将时间与周期相位叠加");
        var trace=other.Traces.SingleOrDefault(t=>t.Name==primary.Name);
        if (trace==null || !Waveforms.Compatible(primary,trace))
            throw new InvalidDataException("所选任务缺少同名、同单位且采样点一致的通道");
        return WithSource(trace,id);
    }

    public static Trace WithSource(Trace trace,string id)
    {
        // A folder can be renamed outside Studio. Keep it out of CSV syntax.
        if (id.Length is 0 or >128 || id.Any(c=>!char.IsAsciiLetterOrDigit(c) && c!='-' && c!='_'))
            throw new InvalidDataException("请使用原始任务目录名称");
        return trace with { Name=trace.Name+" @ "+id };
    }
}

internal sealed record Vessel(int Domain,string Name,int Count,double Length,int Start,int End)
{
    public string Label => $"D{Domain} · {Name}";
    public double[] X { get; }=Enumerable.Range(0,Count).Select(i=>(i+0.5)*(Length/Count)).ToArray();
}

internal sealed partial class Profiles
{
    public readonly Vessel[] Vessels;
    public readonly double[] Times;
    public readonly bool Periodic;
    public readonly double Density;
    readonly Dictionary<(Vessel,string),double[]> data=[];
    public IEnumerable<string> Units(Vessel v) => new[]{"Pa","m³/s","m²"}.Where(u=>data.ContainsKey((v,u)));

    Profiles(Vessel[] vessels,double[] times,bool periodic,double density)
    {
        Vessels=vessels;
        Times=times;
        Periodic=periodic;
        Density=density;
    }

    public Trace Slice(Vessel vessel,string unit,int frame,bool practical)
    {
        var x=practical ? vessel.X.Select(value=>value*1000).ToArray() : vessel.X;
        var y=data[(vessel,unit)].AsSpan(frame*vessel.Count,vessel.Count).ToArray();
        var axis=Periodic ? "phase" : "time";
        string name=FormattableString.Invariant($"{vessel.Label} {axis}={Times[frame]:R}s");
        return Analysis.Display(new Trace(name,x,y,unit),practical);
    }

    static Vessel[] Geometry(JsonNode manifest)
    {
        List<Vessel> vessels=[];
        var domains=manifest["domains"]!.AsArray();
        int total=0;
        for (int d=0;d<domains.Count;d++)
        {
            if ((string?)domains[d]!["dimension"]!="1d") continue;
            foreach (var node in domains[d]!["config"]!["network"]!.AsArray())
            {
                string name=node!["label"]!.GetValue<string>();
                int n=node["M"]!.GetValue<int>();
                double length=node["L"]!.GetValue<double>();
                if (n<=0 || n>20_000-total || length<=0 || !double.IsFinite(length) ||
                    name.Length==0 || name.Any(c=>!char.IsAsciiLetterOrDigit(c) && c!='_'))
                    throw new InvalidDataException("血管几何参数无效");
                total+=n;
                int start=node["sn"]!.GetValue<int>(),end=node["tn"]!.GetValue<int>();
                if (start<1 || end<1 || start==end) throw new InvalidDataException("血管端点无效");
                vessels.Add(new Vessel(d,name,n,length,start,end));
            }
        }
        if (vessels.Count==0 || vessels.Select(v=>v.Label).Distinct().Count()!=vessels.Count)
            throw new InvalidDataException("未找到有效的 1D 血管");
        return vessels.ToArray();
    }

    // Use the native coordinate, checking it against the compiled uniform mesh.
    static void SetPosition(Vessel vessel,int cell,string text,bool first)
    {
        double x=Result.Number(text);
        if (first ? Math.Abs(x-vessel.X[cell])>1e-10*vessel.Length : x!=vessel.X[cell])
            throw new InvalidDataException("单元中心坐标不一致 "+vessel.Label);
        if (first) vessel.X[cell]=x;
    }

    static Dictionary<string,string[]> Labels(TextReader fields,Result result,CancellationToken token)
    {
        if (fields.ReadLine()!="channel,domain,object,cell,x_m")
            throw new InvalidDataException("周期坐标表头无效");
        Dictionary<string,string[]> rows=[];
        foreach (var trace in result.Traces.Where(t=>!t.Elapsed))
        {
            token.ThrowIfCancellationRequested();
            var row=(fields.ReadLine()??"").Split(',');
            if (row.Length!=5 || row[0]!=trace.Name || !rows.TryAdd(row[0],row))
                throw new InvalidDataException("周期坐标表与通道不匹配");
        }
        if (fields.ReadLine()!=null) throw new InvalidDataException("周期坐标表过长");
        return rows;
    }

    public static Profiles Read(JsonNode manifest,Result result,TextReader fields,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var vessels=Geometry(manifest);
        var settings=manifest["settings"]!;
        double density=settings["rho"]!.GetValue<double>();
        if (!double.IsFinite(density) || density<=0) throw new InvalidDataException("血液密度无效");
        if (result.Periodic)
        {
            var labels=Labels(fields,result,token);
            var phases=result.Traces[0].X;
            var profiles=new Profiles(vessels,phases,true,density);
            var channels=result.Traces.ToDictionary(t=>t.Name);
            foreach (var v in vessels)
            foreach (var (key,unit) in new[]{("a","m²"),("q","m³/s"),("p","Pa")})
            {
                string prefix=$"d{v.Domain}_{v.Name}_{key}_";
                if (key=="p" &&
                    !Enumerable.Range(0,v.Count).Any(i=>channels.ContainsKey(prefix+i))) continue;
                if ((long)v.Count*phases.Length>2_000_000) throw new InvalidDataException("空间结果过大");
                var values=new double[v.Count*phases.Length];
                for (int i=0;i<v.Count;i++)
                {
                    token.ThrowIfCancellationRequested();
                    if (!channels.TryGetValue(prefix+i,out var trace) || trace.Unit!=unit || trace.Y.Length!=phases.Length)
                        throw new InvalidDataException("末拍血管通道不完整 "+prefix+i);
                    var row=labels[trace.Name];
                    if (row[1]!=v.Domain.ToString(CultureInfo.InvariantCulture) || row[2]!=v.Name ||
                        row[3]!=i.ToString(CultureInfo.InvariantCulture))
                        throw new InvalidDataException("周期通道的血管或单元编号不一致");
                    SetPosition(v,i,row[4],key=="a");
                    for (int j=0;j<phases.Length;j++)
                    {
                        if (key=="a" && trace.Y[j]<=0) throw new InvalidDataException("血管面积必须为正");
                        values[j*v.Count+i]=trace.Y[j];
                    }
                }
                profiles.data.Add((v,unit),values);
            }
            return profiles;
        }

        if (fields.ReadLine()!="time_s,domain,vessel,cell,x_m,area_m2,flow_m3_s,pressure_pa")
            throw new InvalidDataException("空间数据表头无效");
        double end=settings["duration_s"]!.GetValue<double>();
        int windows=checked((int)Math.Ceiling(end/settings["macro_dt_s"]!.GetValue<double>()));
        int stride=settings["field_stride"]!.GetValue<int>();
        if (windows is <1 or >200000 || stride<=0) throw new InvalidDataException("空间采样设置无效");
        int frames=2+(windows-1)/stride;
        if ((long)vessels.Sum(v=>v.Count)*(frames-1)>2_000_000)
            throw new InvalidDataException("空间结果超过预览上限");
        var times=Enumerable.Range(0,frames).Select(i=>end*(Math.Min((long)i*stride,windows)/(double)windows)).ToArray();
        var output=new Profiles(vessels,times,false,density);
        var lookup=vessels.ToDictionary(v=>(v.Domain,v.Name));
        var seen=new HashSet<Vessel>();
        for (int frame=0;frame<frames;frame++)
        {
            seen.Clear();
            for (int k=0;k<vessels.Length;k++)
            {
                Vessel? current=null;
                double[]? area=null,flow=null,pressure=null;
                for (int i=0;i<(current?.Count ?? 1);i++)
                {
                    token.ThrowIfCancellationRequested();
                    string[] row=(fields.ReadLine()??"").Split(',');
                    if (row.Length!=8 || Result.Number(row[0])!=times[frame] ||
                        !int.TryParse(row[1],NumberStyles.None,CultureInfo.InvariantCulture,out int d) ||
                        !lookup.TryGetValue((d,row[2]),out var v) || i>=v.Count || row[3]!=i.ToString(CultureInfo.InvariantCulture))
                        throw new InvalidDataException("空间数据与血管网格或采样时刻不一致");
                    if (i==0)
                    {
                        if (!seen.Add(v)) throw new InvalidDataException("空间数据中血管重复");
                        current=v;
                        if (frame==0)
                        {
                            output.data[(v,"m²")]=new double[frames*v.Count];
                            output.data[(v,"m³/s")]=new double[frames*v.Count];
                            if (row[7]!="") output.data[(v,"Pa")]=new double[frames*v.Count];
                        }
                        area=output.data[(v,"m²")];
                        flow=output.data[(v,"m³/s")];
                        output.data.TryGetValue((v,"Pa"),out pressure);
                    }
                    if (current!=v || (pressure==null)!=(row[7]==""))
                        throw new InvalidDataException("空间数据中血管或压力列不连续");
                    SetPosition(v,i,row[4],frame==0);
                    int at=frame*v.Count+i;
                    area![at]=Result.Number(row[5]);
                    if (area[at]<=0) throw new InvalidDataException("血管面积必须为正");
                    flow![at]=Result.Number(row[6]);
                    if (pressure!=null) pressure[at]=Result.Number(row[7]);
                }
            }
        }
        if (fields.ReadLine()!=null) throw new InvalidDataException("空间数据有多余采样点");
        return output;
    }
}
