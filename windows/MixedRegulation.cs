using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace EONStudio;

internal sealed class CoupledBeats(double[] time)
{
    int count;
    internal readonly double[] Accepted=new double[time.Length],Pressure=new double[time.Length],Flow=new double[time.Length];

    internal static Dictionary<int,CoupledBeats> Read(string dir,JsonArray controls,double period,double duration,
                                                     double macro,CancellationToken token){
        var path=new FileInfo(Path.Combine(dir,"regulation_hemodynamics.csv"));
        if(!path.Exists||path.Length>24*1024*1024)throw new InvalidDataException("耦合逐拍记录缺失或超限");
        using var reader=File.OpenText(path.FullName);
        if(reader.ReadLine()!="time_s,node,cycle,accepted_s,mean_pressure_pa,mean_flow_m3_s")
            throw new InvalidDataException("耦合逐拍记录表头无效");
        int beats=(int)Math.Floor(duration/period*(1+16*OutletRegulation.Epsilon));
        var time=Enumerable.Range(1,beats).Select(i=>i*period).ToArray();
        var series=controls.ToDictionary(row=>row!["node"]!.GetValue<int>(),_=>new CoupledBeats(time));
        double eps=64*OutletRegulation.Epsilon*Math.Max(1,duration);
        for(int i=0;i<controls.Count*beats;i++){
            token.ThrowIfCancellationRequested();
            var f=(reader.ReadLine()??"").Split(',');
            if(f.Length!=6||!int.TryParse(f[1],out var id)||!series.TryGetValue(id,out var p)||p.count>=beats)
                throw new InvalidDataException("耦合逐拍记录的端口或行数有误");
            int k=p.count++;
            var h=f.Select(Result.Number).ToArray();
            if(h[0]!=time[k]||h[2]!=k+1||h[3]<time[k]-eps||h[3]>time[k]+macro+eps||
               h[3]>duration+eps||h[3]<=(k==0?0:p.Accepted[k-1]))
                throw new InvalidDataException($"n{id} 的逐拍压力、流量或生效时刻无效，心拍 {k+1}");
            p.Accepted[k]=Math.Min(h[3],duration);p.Pressure[k]=h[4];p.Flow[k]=h[5];
        }
        if(reader.ReadLine()!=null)throw new InvalidDataException("耦合逐拍记录过长");
        return series;
    }
    internal void Append(List<Trace> traces,string key){
        if(time.Length==0)return;
        traces.Add(new Trace(key+"_beat_p",time,Pressure,"Pa"){BedLabel=key+" · 逐拍平均压力",Elapsed=true});
        traces.Add(new Trace(key+"_beat_q",time,Flow,"m³/s"){BedLabel=key+" · 逐拍净流量",Elapsed=true});
    }
}

internal sealed record MixedPlan(byte[] Model,JsonArray Drivers,byte[] Editor,JsonArray Regulation)
{
    internal bool Monitor {get;init;}
    public byte[] StaticInput()=>Drivers.Count==0&&Regulation.Count==0?Model:
        throw new InvalidDataException("该模型含时变驱动或末梢调节，需要运行完整耦合任务");
}

// Editor IDs survive graph expansion. Native model and port indices are
// determined only after compilation, including for RCR branches in a 0D loop.
internal static class MixedRegulation
{
    internal static bool ValidName(string? id)=>id is {Length:>0 and <=128}&&char.IsAsciiLetter(id[0])&&
        id.All(c=>char.IsAsciiLetterOrDigit(c)||c is '_' or '.');

    internal static double Duration(JsonNode settings,double period)=>settings["periodic"] is JsonObject ctl?
        period*(ctl["max_cycles"]?.Deserialize<int>()??60):settings["duration_s"]?.Deserialize<double>()??.02;

    internal static void Check(JsonArray controls,JsonNode settings,bool monitor=false){
        if(controls.Count==0)return;
        var period=60/(settings["hr"]?.Deserialize<double>()??75);
        double duration=Duration(settings,period);
        if(!double.IsFinite(period)||period<=0||!double.IsFinite(duration)||duration<=0||
           (settings["macro_dt_s"]?.Deserialize<double>()??.0004)>period)
            throw new InvalidDataException("请检查耦合心率和时长，宏步长不能超过一个心动周期");
        if(controls.Count>64||controls.Count*Math.Ceiling(duration/period)>100000)
            throw new InvalidDataException("最多 64 个调节出口，逐拍记录总数不能超过 10 万行");
        var names=new HashSet<string>();
        var labels=new HashSet<string>();
        foreach(var row in controls){
            if(row is not JsonObject spec||!ValidName(spec["name"]?.ToString())||!names.Add(spec["name"]!.ToString())||
               !ValidName(spec["label"]?.ToString())||!labels.Add(spec["label"]!.ToString())||
               !OutletRegulation.Supports(spec["kind"]?.ToString())||OutletRegulation.Read(spec,"parameters").Enabled==monitor)
                throw new InvalidDataException("重复或无效的调节出口");
            OutletRegulation.Read(spec,"parameters").Interval(period);
        }
    }

    static JsonArray Bind(JsonNode manifest,JsonArray controls,bool monitor){
        Check(controls,manifest["settings"]!,monitor);
        var ds=manifest["domains"]!.AsArray();
        var js=manifest["junctions"]!.AsArray();
        var targets=new JsonArray();
        var used=new HashSet<int>();
        foreach(var spec in controls){
            string name=spec!["name"]!.ToString(),kind=spec["kind"]!.ToString();
            string? junction=null;
            int model=-1,port=-1;
            for(int i=0;i<ds.Count;i++){
                var d=ds[i]!;
                var config=d["config"]!;
                var ports=d["ports"]!.AsArray();
                if(d["dimension"]!.ToString()=="bed"&&config["name"]!.ToString()==name&&config["type"]!.ToString()==kind){
                    model=i;port=0;junction=ports[0]!.ToString();
                }else if(d["dimension"]!.ToString()=="0d"&&kind is "R" or "RCR"){
                    var modules=config["modules"]!.AsArray();
                    var branch=modules.SingleOrDefault(m=>m!["name"]!.ToString()==name&&m["type"]!.ToString()==kind);
                    if(branch==null)continue;
                    junction=branch["from"]!.ToString();
                    if(modules.Count(m=>m!["from"]?.ToString()==junction||m["to"]?.ToString()==junction)!=1)
                        throw new InvalidDataException(name+" 调节需要独占一个 1D 出口，入口节点不可分流");
                    model=i;port=ports.ToList().FindIndex(p=>p!.ToString()==junction);
                }
            }
            int j=js.ToList().FindIndex(x=>x!["name"]!.ToString()==junction);
            if(model<0||port<0||j<0||!used.Add(j)||js[j]!["ports"] is not JsonArray {Count:2} ends||
               !ends.Any(x=>x!["model"]!.GetValue<int>()==model&&x["port"]!.GetValue<int>()==port))
                throw new InvalidDataException(name+" 无法匹配独立的调节接口");
            var peer=ends.Single(x=>x!["model"]!.GetValue<int>()!=model)!;
            var one=ds[peer["model"]!.GetValue<int>()]!;
            string id=one["ports"]![peer["port"]!.GetValue<int>()]!.ToString();
            if(one["dimension"]!.ToString()!="1d"||!one["config"]!["network"]!.AsArray().Any(v=>
                v!["tn"]!.ToString()==id&&v["outletType"]?.ToString()=="external"))
                throw new InvalidDataException(name+" 必须连接在 1D 血管的出口");
            var target=spec.DeepClone().AsObject();
            target["node"]=j+1;target["model"]=model;target["port"]=port;targets.Add(target);
        }
        return targets;
    }

    internal static void Attach(string dir,JsonNode manifest,JsonArray? controls,bool monitor){
        if(manifest["regulation"]!=null||manifest["outlet_monitors"]!=null)throw new InvalidDataException("图编译器返回了未请求的调节参数");
        if(controls is not {Count:>0})return;
        manifest[monitor?"outlet_monitors":"regulation"]=Bind(manifest,controls,monitor);
        File.WriteAllBytes(Path.Combine(dir,"manifest.json"),JsonSerializer.SerializeToUtf8Bytes(manifest));
    }

    internal static string Append(string output,JsonNode manifest,List<Trace> traces,CancellationToken token){
        bool monitor=manifest["outlet_monitors"]!=null;
        if(monitor&&manifest["regulation"]!=null)throw new InvalidDataException("对照和调节任务不能并存");
        if(manifest[monitor?"outlet_monitors":"regulation"] is not JsonArray {Count:>0} controls)return "";
        if(!JsonNode.DeepEquals(Bind(manifest,controls,monitor),controls))throw new InvalidDataException("调节接口与编译清单不一致");
        var settings=manifest["settings"]!;
        var period=60/settings["hr"]!.GetValue<double>();
        var waves=new JsonArray();
        var names=new JsonObject();
        foreach(var row in controls){
            var id=row!["node"]!.GetValue<int>();
            names["n"+id]=row["label"]!.ToString();
            waves.Add(new JsonObject{["node"]=id,["kind"]=row["kind"]!.ToString(),
                ["params"]=new JsonObject{["regulation"]=row["parameters"]!.DeepClone()}});
        }
        double duration=Duration(settings,period);
        var beats=CoupledBeats.Read(output,controls,period,duration,settings["macro_dt_s"]!.GetValue<double>(),token);
        var body=new JsonObject{["waves"]=waves,["duration"]=duration,
            ["config"]=new JsonObject{["solver"]=new JsonObject{["Period"]=period}}};
        var status=monitor?"   ·   关闭调节对照":RegulationHistory.Append(output,body,names,traces,token,beats);
        foreach(var (id,series) in beats)series.Append(traces,names["n"+id]!.ToString());
        LumpedHistory.Beats(output,manifest,traces,period,beats.Values.First().Flow.Length,token);
        return status;
    }
}
