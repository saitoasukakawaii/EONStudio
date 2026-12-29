using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json.Nodes;

namespace EONStudio;

// Each arm retains its own accepted time grid. Compare full beat integrals,
// never pair transient samples by their row number after a retry.
internal sealed record RegulationComparison(double Period,int Count,bool Periodic,List<RegulationComparison.Row> Rows,
    double ControlBudget,double ActiveBudget,int Updates,string ControlId,string ActiveId)
{
    internal sealed record Curve(double[] Seconds,double[] Values,double[] Means);
    internal sealed record Row(string Name,string Unit,Curve Off,Curve On,string Method)
    {
        public double Control=>Off.Means[^1];
        public double Active=>On.Means[^1];
        public double Difference=>Active-Control;
        public string Change=>Difference.ToString("+0.000;-0.000;0.000",CultureInfo.InvariantCulture);
        public string Metric=>Name+"  ("+Unit+")";
    }
    static JsonNode Manifest(string dir)=>JsonNode.Parse(File.ReadAllBytes(Path.Combine(dir,"manifest.json")))!;
    static double Budget(string dir,Result result,int domains,CancellationToken token){
        if(result.Periodic)return result.Audit!.Rows.Max(r=>Math.Abs(r.Budget))*1e6;
        using var f=File.OpenText(Path.Combine(dir,"output","ledger.csv"));
        if(f.ReadLine()!="t0_s,t1_s,domain,delta_storage_m3,port_inward_m3,other_inward_m3,residual_m3")
            throw new InvalidDataException("体积收支表头无效");
        double start=0,total=0,peak=0;
        foreach(double end in result.Traces[0].X){
            token.ThrowIfCancellationRequested();
            for(int i=0;i<domains;i++){
                var row=(f.ReadLine()??"").Split(',');
                if(row.Length!=7||Result.Number(row[0])!=start||Result.Number(row[1])!=end||Result.Number(row[2])!=i)
                    throw new InvalidDataException("体积收支与接受步不一致");
                total+=Result.Number(row[3])-Result.Number(row[5]);
            }
            peak=Math.Max(peak,Math.Abs(total));start=end;
        }
        if(f.ReadLine()!=null||!double.IsFinite(peak))throw new InvalidDataException("体积收支无效");
        return peak*1e6;
    }
    static Curve Outlet(Trace waveform,Trace mean,double period,bool periodic){
        var wave=Analysis.Display(waveform,true);
        double offset=periodic?0:(mean.X.Length-1)*period;
        double limit=periodic?period:mean.X[^1];
        double eps=64*OutletRegulation.Epsilon*Math.Max(1,limit);
        int start=Array.FindIndex(wave.X,t=>t>offset+eps);
        int stop=Array.FindIndex(wave.X,t=>t>=limit-eps);
        if(start<0||stop<start)throw new InvalidDataException("末拍接口波形不完整");
        var phase=wave.X[start..(stop+1)];
        for(int k=0;k<phase.Length;k++)phase[k]=Math.Min(period,phase[k]-offset);
        return new(phase,wave.Y[start..(stop+1)],Analysis.Display(mean,true).Y);
    }
    // The lumped table is sampled at field_stride, unlike port exchange
    // volumes. Interpolate both beat endpoints before trapezoidal averaging.
    internal static Curve SampledCurve(Trace series,double period,int count){
        var s=Analysis.Display(series,true);
        var means=new double[count];
        var phase=new List<double>();var wave=new List<double>();
        int index=1;
        double Interpolate(double t){
            while(index<s.X.Length-1&&s.X[index]<t)index++;
            double a=Math.Clamp((t-s.X[index-1])/(s.X[index]-s.X[index-1]),0d,1d);
            return s.Y[index-1]+a*(s.Y[index]-s.Y[index-1]);
        }
        for(int k=0;k<count;k++){
            double start=k*period,end=(k+1)*period,left=start,value=Interpolate(start);
            bool last=k==count-1;
            if(last){phase.Add(0);wave.Add(value);}
            void Interval(double right,double y){
                if(right<=left)return;
                means[k]+=(right-left)*(.5*value+.5*y)/period;
                if(last){phase.Add(right-start);wave.Add(y);}
                left=right;value=y;
            }
            while(index<s.X.Length&&s.X[index]<end){
                Interval(s.X[index],s.Y[index]);index++;
            }
            index=Math.Min(index,s.X.Length-1);
            Interval(end,Interpolate(end));
        }
        return new(phase.ToArray(),wave.ToArray(),means);
    }

    internal static RegulationComparison Create(string offDir,Result off,string onDir,Result on,CancellationToken token){
        var a=Manifest(offDir).AsObject();var b=Manifest(onDir).AsObject();
        var targets=b["regulation"]!.AsArray();
        var watch=targets.DeepClone().AsArray();
        foreach(var entry in watch)entry!["parameters"]!["enabled"]=false;
        if(!JsonNode.DeepEquals(a["outlet_monitors"],watch)||off.Periodic!=on.Periodic)
            throw new InvalidDataException("对照组出口与调节组不一致");
        a.Remove("outlet_monitors");b.Remove("regulation");
        if(!JsonNode.DeepEquals(a,b))throw new InvalidDataException("两次编译的网格、初值、边界或求解设置不一致，无法对照");
        var period=60/b["settings"]!["hr"]!.GetValue<double>();
        var ds=b["domains"]!.AsArray();
        var rows=new List<Row>();
        int beats=0,updates=0;
        var x=off.Traces.ToDictionary(t=>t.Name);var y=on.Traces.ToDictionary(t=>t.Name);
        foreach(var r in targets){
            token.ThrowIfCancellationRequested();
            string label=r!["label"]!.ToString();
            int m=r["model"]!.GetValue<int>(),p=r["port"]!.GetValue<int>();
            var j=b["junctions"]![r["node"]!.GetValue<int>()-1]!["name"]!.ToString();
            string pressure=on.Periodic?"p_"+j:j+" · P";
            string flow=on.Periodic||ds[m]!["dimension"]!.ToString()!="bed"?$"q_d{m}_p{p}":$"d{m}_bed_arterial_in";
            foreach(var (suffix,channel,title,unit) in new[]{("_beat_p",pressure,"压力","mmHg"),("_beat_q",flow,"净流量","mL/s")}){
                var key=label+suffix;
                if(!x.TryGetValue(key,out var control)||!y.TryGetValue(key,out var active)||!Waveforms.Compatible(control,active))
                    throw new InvalidDataException("未满一拍或缺少同一时段的出口记录");
                beats=active.X.Length;
                rows.Add(new(label+" · "+title,unit,Outlet(x[channel],control,period,off.Periodic),
                    Outlet(y[channel],active,period,on.Periodic),"accepted_1d_interface"));
            }
            updates+=(int)y[label+"_updates"].Y[^1];
        }
        foreach(var t in on.Traces){
            if(t.CardiacMean==null||t.Elapsed||!x.TryGetValue(t.Name,out var original))continue;
            token.ThrowIfCancellationRequested();
            var offMean=x.GetValueOrDefault(t.CardiacMean);
            var onMean=y.GetValueOrDefault(t.CardiacMean);
            if((offMean==null)!=(onMean==null))throw new InvalidDataException("两组的心脏记录不匹配");
            if(onMean==null&&(on.Periodic||t.X.Length<beats*4+1||original.X.Length<beats*4+1))continue;
            Curve Heart(Trace series,Trace? mean){
                if(mean==null)return SampledCurve(series,period,beats);
                if(mean.X.Length!=beats||mean.Unit!=series.Unit)throw new InvalidDataException("心脏逐拍数据不完整");
                var values=Analysis.Display(mean,true).Y;
                if(!on.Periodic)return SampledCurve(series,period,beats) with {Means=values};
                var w=Analysis.Display(series,true);
                return new(w.X,w.Y,values);
            }
            string method=onMean==null?"sampled_0d_trapezoid":t.Unit=="m³/s"?"native_0d_flux":"native_0d_trapezoid";
            rows.Add(new(t.Caption.Replace("瞬时流量","流量"),Analysis.Display(t with{Y=[0]},true).Unit,
                Heart(original,offMean),Heart(t,onMean),method));
        }
        if(beats<1||rows.Count<1)throw new InvalidDataException("请至少运行一个完整心动周期");
        return new(period,beats,on.Periodic,rows,Budget(offDir,off,ds.Count,token),Budget(onDir,on,ds.Count,token),
            updates,Path.GetFileName(offDir),Path.GetFileName(onDir));
    }

    internal static async Task<RegulationComparison> RunControl(Tools tools,string original,string target,
                                                               Action<bool,string> report,CancellationToken token){
        // Always recover the verified editor snapshot. The user may have
        // changed the live canvas after the displayed result was produced.
        var run=RunArchive.Describe(original);
        var on=RunArchive.Replay(run,token);
        var offPlan=MixedDrivers.MatchedControl(RunArchive.Snapshot(run));
        var off=await Runner.Run(tools,offPlan,target,false,report,token).ConfigureAwait(false)
            ??throw new InvalidDataException("缺少关闭调节的运行结果");
        token.ThrowIfCancellationRequested();
        return RegulationComparison.Create(target,off,original,on,token);
    }

    internal void Export(string path){
        using var writer=new StreamWriter(path,false,new UTF8Encoding(true));
        WriteCsv(writer);
    }

    internal void WriteCsv(TextWriter writer){
        writer.WriteLine("cycle,time_s,channel,unit,control_mean,regulated_mean,change,method,control_net_ml,regulated_net_ml,control_l_min,regulated_l_min");
        for(int i=0;i<Count;i++)foreach(var row in Rows){
            var off=row.Off.Means[i];var on=row.On.Means[i];
            var flow=row.Unit=="mL/s"?FormattableString.Invariant($"{off*Period:R},{on*Period:R},{off*.06:R},{on*.06:R}"):",,,";
            writer.WriteLine(FormattableString.Invariant($"{i+1},{(i+1)*Period:R},{row.Name},{row.Unit},{off:R},{on:R},{on-off:R},{row.Method},{flow}"));
        }
    }
}
