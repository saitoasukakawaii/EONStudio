using System.IO;
using System.Text.Json.Nodes;

namespace EONStudio;

internal static class RegulationHistory
{
    const string Header="time_s,node,cycle,period_s,tau_s,update_cycles,mean_abs_flow_m3_s,reference_flow_m3_s,"+
        "rpsi_per_s,shear_ratio,target_radius_ratio,radius_ratio,applied_radius_ratio,"+
        "resistance_Pa_s_m3,updated,updates,initial_resistance_Pa_s_m3";

    sealed class Port(OutletRegulation control,int size)
    {
        public readonly OutletRegulation Control=control;
        public int Count;
        public readonly double[] Radius=new double[size],Applied=new double[size],Rdc=new double[size],Updates=new double[size];
        public readonly double[] Accepted=new double[size];
        public double Reference=control.ReferenceFlow;
    }

    // Read the full beat grid independently from the P/Q interval means. A
    // 30-minute trial can have more heartbeats than requested output samples.
    internal static string Append(string dir,JsonObject body,JsonObject? names,List<Trace> traces,CancellationToken token,
                                  Dictionary<int,CoupledBeats>? coupled=null){
        var active=body["waves"]!.AsArray().Where(w=>OutletRegulation.Active(w?["params"])).ToArray();
        if(active.Length==0)return "";
        var path=new FileInfo(Path.Combine(dir,"regulation.csv"));
        if(!path.Exists||path.Length>48*1024*1024)throw new InvalidDataException("末梢调节记录缺失或超限");
        double period=TreeModel.Value(body["config"]!["solver"]!["Period"]),duration=TreeModel.Value(body["duration"]);
        if(!(period>0&&duration>0&&active.Length<=64&&active.Length*Math.Ceiling(duration/period)<=100000))
            throw new InvalidDataException("调节记录的周期、时长或出口数量无效");
        int beats=(int)Math.Floor(duration/period*(1+16*OutletRegulation.Epsilon));
        bool partial=beats*period<duration*(1-16*OutletRegulation.Epsilon);
        int size=beats+(partial?2:1);
        var time=new double[size];
        for(int i=1;i<=beats;i++)time[i]=i*period;
        if(partial)time[^1]=duration;
        var series=active.ToDictionary(w=>w!["node"]!.GetValue<int>(),
            w=>new Port(OutletRegulation.Read(w!["params"]!.AsObject()),size));
        using var reader=File.OpenText(path.FullName);
        if(reader.ReadLine()!=Header)throw new InvalidDataException("调节记录的表头或单位无效");
        for(int i=0;i<active.Length*beats;i++){
            token.ThrowIfCancellationRequested();
            var row=(reader.ReadLine()??"").Split(',');
            if(row.Length!=17||!int.TryParse(row[1],out int id)||!series.TryGetValue(id,out var p)||p.Count>=beats)
                throw new InvalidDataException("调节记录缺列、缺拍或端口不符");
            var a=row.Select(Result.Number).ToArray();
            int j=++p.Count;
            if(j==1){p.Rdc[0]=a[16];p.Applied[0]=p.Radius[0]=1;}
            uint interval=p.Control.Interval(period);
            bool update=j%interval==0&&Math.Abs(a[11]-p.Applied[j-1])>p.Control.RadiusTolerance;
            if(p.Reference==0)p.Reference=a[7];
            var expected=p.Radius[j-1]+(1-Math.Exp(-period/p.Control.Tau))*(a[10]-p.Radius[j-1]);
            if(a[0]!=time[j]||a[2]!=j||a[3]!=period||a[4]!=p.Control.Tau||a[5]!=interval||
               a[7]!=p.Reference||Math.Abs(expected-a[11])>2e-13||
               a[6]<0||a[7]<0||a[8]<0||a[9]<0||a[10] is <.5 or >1.5||a[11] is <.5 or >1.5||
               a[12]!=(update?a[11]:p.Applied[j-1])||a[13]<=0||!update&&a[13]!=p.Rdc[j-1]||
               a[14]!=(update?1:0)||a[15]!=p.Updates[j-1]+a[14]||a[16]!=p.Rdc[0]||a[16]<=0)
                throw new InvalidDataException($"n{id} 的调节记录与工况不符，心拍 {j}");
            if(coupled!=null){
                if(Math.Abs(coupled[id].Flow[j-1])>a[6]+Math.Max(1e-17,1e-10*a[6]))
                    throw new InvalidDataException($"n{id} 逐拍净流量大于绝对流量，心拍 {j}");
                p.Accepted[j]=coupled[id].Accepted[j-1];
            }
            p.Radius[j]=a[11];p.Applied[j]=a[12];p.Rdc[j]=a[13];p.Updates[j]=a[15];
        }
        if(reader.ReadLine()!=null||series.Values.Any(p=>p.Count!=beats))throw new InvalidDataException("调节记录的心拍数有误");
        if(beats==0)return $"   ·   {active.Length} 个调节出口，未满一拍";
        int total=0;
        foreach(var (id,p) in series){
            string key=names?["n"+id]?.ToString()??"n"+id;
            if(partial)p.Accepted[^1]=duration;
            void Add(string field,string title,double[] values,string unit,bool hold){
                if(partial)values[^1]=values[^2];
                var grid=coupled!=null&&hold?p.Accepted:time;
                if(partial&&grid[^1]<=grid[^2]){grid=grid[..^1];values=values[..^1];}
                traces.Add(new Trace(key+"_"+field,grid,values,unit){BedLabel=key+" · "+title,Hold=hold,Elapsed=coupled!=null});
            }
            Add("Rdc","末梢直流阻力",p.Rdc,"Pa·s/m³",true);
            Add("radius_ratio","半径比",p.Radius,"1",false);
            Add("applied_radius_ratio","生效半径比",p.Applied,"1",true);
            Add("updates","阻抗更新次数",p.Updates,"次",true);
            total+=(int)p.Updates[beats];
        }
        return $"   ·   调节 {active.Length} 个出口   ·   {beats} 拍，共更新 {total} 次";
    }
}
