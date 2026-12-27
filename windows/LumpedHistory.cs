using System.IO;
using System.Text.Json.Nodes;

namespace EONStudio;

// Keep the interface grid (with retries) separate from the sampled 0D
// state grid. Branch q here is an endpoint state, not exchanged volume / dt.
internal static class LumpedHistory
{
    internal static bool Cardiac(JsonNode manifest)=>manifest["domains"]!.AsArray().Any(d=>
        d!["config"]!["type"]?.ToString()=="Chamber"||
        d["config"]!["modules"] is JsonArray modules&&modules.Any(m=>m!["type"]?.ToString()=="Chamber"));

    static string Label(string name,string unit)=>name+" · "+(unit switch{
        "Pa"=>"压力","m³"=>"容积","m³/s"=>"瞬时流量",_=>throw new InvalidDataException("未知的心脏量纲")});
    static string Channel(int m,string name,string unit)=>$"d{m}_0d_{name}_"+(unit switch{
        "Pa"=>"p","m³"=>"v","m³/s"=>"q",_=>throw new InvalidDataException("未知的心脏量纲")});

    // The shared time grid covers every completed cardiac cycle, even
    // when a periodic job retains only the last two full waveforms.
    internal static void Beats(string output,JsonNode manifest,List<Trace> traces,double period,int count,CancellationToken token){
        var domains=manifest["domains"]!.AsArray();
        var signals=new List<(string Key,string Unit,string Caption)>();
        for(int m=0;m<domains.Count;m++){
            var d=domains[m]!;
            if(d["dimension"]!.ToString()!="0d"||d["config"]!["modules"] is not JsonArray modules||
               !modules.Any(b=>b!["type"]!.ToString()=="Chamber"))continue;
            foreach(var b in modules){
                string kind=b!["type"]!.ToString();
                if(kind is not ("Chamber" or "C" or "Valve"))continue;
                string id=b["name"]!.ToString();
                if(!MixedRegulation.ValidName(id))throw new InvalidDataException("无效的心脏测量名称");
                void Add(string unit,string title)=>signals.Add((Channel(m,id,unit),unit,id+" · 逐拍"+title));
                if(kind=="Valve")Add("m³/s","净流量");
                else {Add("Pa","平均压力");Add("m³","平均容积");}
            }
        }
        var file=new FileInfo(Path.Combine(output,"regulation_cardiac.csv"));
        if(signals.Count==0){
            if(file.Exists)throw new InvalidDataException("多余的心脏逐拍记录");
            return;
        }
        if(!file.Exists||file.Length>64*1024*1024||(long)signals.Count*count>2_000_000)
            throw new InvalidDataException("心脏逐拍记录缺失或超限");
        using var reader=file.OpenText();
        if(reader.ReadLine()!="time_s,cycle,"+string.Join(",",signals.Select(s=>s.Key)))
            throw new InvalidDataException("心脏逐拍记录与 0D 模型不符");
        var time=Enumerable.Range(1,count).Select(i=>i*period).ToArray();
        var data=signals.Select(_=>new double[count]).ToArray();
        for(int k=0;k<count;k++){
            token.ThrowIfCancellationRequested();
            var f=(reader.ReadLine()??"").Split(',');
            if(f.Length!=signals.Count+2||Result.Number(f[0])!=time[k]||Result.Number(f[1])!=k+1)
                throw new InvalidDataException("心脏逐拍记录与调节时钟不一致");
            for(int i=0;i<signals.Count;i++)data[i][k]=Result.Number(f[i+2]);
        }
        if(reader.ReadLine()!=null)throw new InvalidDataException("心脏逐拍记录过长");
        if(count==0)return;
        for(int i=0;i<signals.Count;i++){
            var s=signals[i];
            traces.Add(new(s.Key+"_mean",time,data[i],s.Unit){Elapsed=true,BedLabel=s.Caption});
        }
    }

    internal static void PeriodicLabels(string output,JsonNode manifest,List<Trace> traces,CancellationToken token){
        if(!Cardiac(manifest))return;
        using var reader=File.OpenText(Path.Combine(output,"periodic_labels.csv"));
        if(reader.ReadLine()!="channel,domain,object,cell,x_m")throw new InvalidDataException("周期标签表头无效");
        var ds=manifest["domains"]!.AsArray();
        for(int i=0;i<traces.Count;i++){
            token.ThrowIfCancellationRequested();
            var f=(reader.ReadLine()??"").Split(',');
            var t=traces[i];
            if(f.Length!=5||f[0]!=t.Name)throw new InvalidDataException("周期标签与通道不符");
            if(int.TryParse(f[1],out int m)&&m>=0&&m<ds.Count&&ds[m]!["dimension"]!.ToString() is "0d" or "storage"&&
                !f[2].StartsWith("EON_",StringComparison.Ordinal)&&t.Name.StartsWith($"d{m}_",StringComparison.Ordinal))
                traces[i]=t with {BedLabel=Label(f[2],t.Unit),CardiacMean=Channel(m,f[2],t.Unit)+"_mean"};
        }
        if(reader.ReadLine()!=null)throw new InvalidDataException("周期标签过多");
    }

    internal static void Append(string output,JsonNode manifest,List<Trace> traces,CancellationToken token){
        if(!Cardiac(manifest))return;
        var domains=manifest["domains"]!.AsArray();
        var settings=manifest["settings"]!;
        double duration=settings["duration_s"]!.GetValue<double>();
        int count=(int)Math.Ceiling(duration/settings["macro_dt_s"]!.GetValue<double>());
        var stride=settings["field_stride"]!.GetValue<int>();
        int samples=2+(count-1)/stride;
        var time=new double[samples];
        for(int i=1;i<samples;i++)time[i]=i==samples-1?duration:duration*((double)(i*stride)/count);
        var series=new Dictionary<(int,string,string),List<double>>();
        using var reader=File.OpenText(Path.Combine(output,"lumped.csv"));
        if(reader.ReadLine()!="time_s,domain,name,quantity,value_si")throw new InvalidDataException("0D 采样表头无效");
        while(reader.ReadLine() is string line){
            token.ThrowIfCancellationRequested();
            var f=line.Split(',');
            if(f.Length!=5||!int.TryParse(f[1],out int m)||m<0||m>=domains.Count)
                throw new InvalidDataException("0D 采样行无效");
            if(domains[m]!["dimension"]!.ToString() is not ("0d" or "storage")||f[2].StartsWith("EON_",StringComparison.Ordinal))continue;
            var key=(m,f[2],f[3]);
            if(!series.TryGetValue(key,out var points)){
                // Large jobs retain the raw table in the verified result package.
                if((long)(series.Count+1)*samples>2_000_000)return;
                if(f[2].Length is 0 or >128||f[2].Any(c=>!char.IsAsciiLetterOrDigit(c)&&c!='_'&&c!='.'))
                    throw new InvalidDataException("0D 结果名无效");
                series[key]=points=new(samples);
            }
            if(points.Count>=samples||Result.Number(f[0])!=time[points.Count])throw new InvalidDataException("0D 状态采样时间有误");
            points.Add(Result.Number(f[4]));
        }
        if(series.Count==0||series.Values.Any(v=>v.Count!=samples))throw new InvalidDataException("0D 状态采样不完整");
        foreach(var ((m,name,field),points) in series){
            var (key,unit)=field switch{
                "pressure_pa"=>("p","Pa"),"volume_m3"=>("v","m³"),"flow_m3_s"=>("q","m³/s"),
                _=>throw new InvalidDataException("未知 0D 采样量")};
            string id=$"d{m}_0d_{name}_{key}";
            traces.Add(new Trace(id,time,points.ToArray(),unit){BedLabel=Label(name,unit),CardiacMean=id+"_mean"});
        }
    }
}
