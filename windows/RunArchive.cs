using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace EONStudio;

internal sealed record ArchivedRun(string Folder,DateTime Completed,string Status,string Route="0D–1D",string Model="")
{
    public string Id => Path.GetFileName(Folder);
}

internal static partial class RunArchive
{
    internal const string Index="studio-result.json";
    sealed record Receipt(int Version,string Status,bool Periodic,Dictionary<string,string> Files);

    public static void Begin(string dir)
    {
        if (File.Exists(Path.Combine(dir,Index)) || Directory.Exists(Path.Combine(dir,"output")) ||
            File.Exists(Path.Combine(dir,"manifest.json")))
            throw new IOException("任务目录已有数据，请使用新的目录");
    }

    public static JsonNode Manifest(string dir,JsonNode? requested)
    {
        var manifest=JsonNode.Parse(File.ReadAllText(Path.Combine(dir,"manifest.json")))!;
        if (manifest["version"]!.GetValue<int>()!=1 || manifest["domains"]!.AsArray().Count<2 ||
            manifest["junctions"]!.AsArray().Count<1) throw new InvalidDataException("编译清单不完整");
        var settings=manifest["settings"]!;
        if ((requested?["periodic"]!=null)!=(settings["periodic"]!=null) ||
            !JsonNode.DeepEquals(requested?["study_substeps"],settings["study_substeps"])||
            !JsonNode.DeepEquals(requested?["adaptive"],settings["adaptive"])||
            !JsonNode.DeepEquals(requested?["coupling"],settings["coupling"]))
            throw new InvalidDataException("图编译器未保留计算模式或耦合参数");
        return manifest;
    }

    public static Result ReadOutput(string dir,JsonNode manifest,CancellationToken token,bool audit=true,bool includeLumped=true)
    {
        var output=Path.Combine(dir,"output");
        bool monitor=manifest["outlet_monitors"] is JsonArray {Count:>0};
        bool feedback=monitor||manifest["regulation"] is JsonArray {Count:>0};
        var result=Result.Read(output,manifest["settings"]!,token,feedback);
        if(monitor)result=result with {Status=result.Status.Replace("调节计算完成","对照计算完成")};
        if(manifest["settings"]!["adaptive"]!=null){
            var steps=VariableStep.Read(output,manifest["settings"]!,token);
            result=result with {Steps=steps,Status=result.Status+" · "+steps.Summary};
        }
        var junctions=manifest["junctions"]!.AsArray();
        var names=junctions.Select(j=>j!["name"]!.GetValue<string>()).ToHashSet();
        if (names.Count!=junctions.Count) throw new InvalidDataException("重复的接口名称");
        if (result.Periodic)
        {
            if(audit)result=result with {Audit=PeriodicAudit.Read(output,manifest["settings"]!["periodic"]!,result.Traces,token,feedback)};
            if(includeLumped)LumpedHistory.PeriodicLabels(output,manifest,result.Traces,token);
            var channels=result.Traces.Where(t=>t.Unit=="Pa").Select(t=>t.Name).ToHashSet();
            if (names.Any(n=>!channels.Contains("p_"+n)))
                throw new InvalidDataException("周期结果缺少接口压力");
        }
        else
        {
            var steps=JsonNode.Parse(File.ReadAllText(Path.Combine(output,"complete.json")))!
                ["accepted_steps"]!.GetValue<long>();
            var end=manifest["settings"]!["duration_s"]!.GetValue<double>();
            var grid=result.Traces[0].X;
            if (result.Traces.Count!=2*names.Count || result.Traces.Any(t=>
                !names.Contains(t.Name.Split(' ')[0]) || t.X.Length!=steps || t.X[^1]!=end ||
                t.X[0]<=0 || !grid.AsSpan().SequenceEqual(t.X)))
                throw new InvalidDataException("接口名称、采样时间或步数与清单和回执不匹配");
            if(audit)ReadBedExchange(output,manifest,result.Traces,grid,token);
            if(includeLumped)LumpedHistory.Append(output,manifest,result.Traces,token);
        }
        // Keep channel IDs stable for CSV, history checks and spatial profiles.
        var labels=new Dictionary<string,string>();
        var domains=manifest["domains"]!.AsArray();
        for(int i=0;i<domains.Count;i++)if(domains[i]!["dimension"]!.ToString()=="bed"){
            var name=domains[i]!["config"]!["name"]!.ToString();
            labels[$"d{i}_bed_arterial_in"]=name+(domains[i]!["ports"]!.AsArray().Count==1?" · 出口流量":" · 动脉端流入");
            labels[$"d{i}_bed_venous_in"]=name+" · 静脉端流入";
            labels[$"d{i}_bed_delta_v"]=name+" · 储量变化";
            labels[$"d{i}_bed_pc"]=name+" · 顺应腔压力";
        }
        if(labels.Count!=0)for(int i=0;i<result.Traces.Count;i++){
            var t=result.Traces[i];
            if(labels.TryGetValue(t.Name,out var label))result.Traces[i]=t with {BedLabel=label};
        }
        return feedback?result with {Status=result.Status+MixedRegulation.Append(output,manifest,result.Traces,token)}:result;
    }

    static void ReadBedExchange(string output,JsonNode manifest,List<Trace> traces,double[] time,CancellationToken token)
    {
        var domains=manifest["domains"]!.AsArray();
        var beds=domains.Select((n,i)=>(n,i)).Where(x=>x.n!["dimension"]!.ToString()=="bed")
            .ToDictionary(x=>x.i,x=>x.n!);
        var keys=new Dictionary<(int,int),(string Name,string? Label)>();
        foreach(var (i,bed) in beds)for(int j=0;j<bed["ports"]!.AsArray().Count;j++)
            keys[(i,j)]=($"d{i}_bed_"+(j==0?"arterial_in":"venous_in"),null);
        if((manifest["regulation"]??manifest["outlet_monitors"]) is JsonArray outlets)foreach(var row in outlets){
            int i=row!["model"]!.GetValue<int>(),j=row["port"]!.GetValue<int>();
            if(!beds.ContainsKey(i))keys[(i,j)]=($"q_d{i}_p{j}",row["label"]+" · 支路流入");
        }
        if(keys.Count==0)return;
        if((long)(traces.Count+keys.Count)*time.Length>2000000)
            throw new InvalidDataException("接口与负载超出预览点数，请缩短瞬态计算");
        var count=keys.Keys.ToDictionary(key=>key,_=>0);
        var series=new Dictionary<(int,int),double[]>();
        using var reader=File.OpenText(Path.Combine(output,"exchanges.csv"));
        if(reader.ReadLine()!="t0_s,t1_s,junction,domain,port,inward_volume_m3")throw new InvalidDataException("交换量表头不匹配");
        while(reader.ReadLine() is string line){
            token.ThrowIfCancellationRequested();
            var row=line.Split(',');
            if(row.Length!=6||!int.TryParse(row[3],out int i)||!int.TryParse(row[4],out int j)||i<0||i>=domains.Count)
                throw new InvalidDataException("无效的交换记录");
            if(!keys.ContainsKey((i,j))&&!beds.ContainsKey(i))continue;
            if(j<0||j>=domains[i]!["ports"]!.AsArray().Count||row[2]!=domains[i]!["ports"]![j]!.ToString())
                throw new InvalidDataException("负载与接口映射不一致");
            int k=count[(i,j)]++;
            double t0=Result.Number(row[0]),t1=Result.Number(row[1]);
            if(k>=time.Length||t1!=time[k]||t0!=(k==0?0:time[k-1]))throw new InvalidDataException("负载交换时间错误");
            if(k==0)series[(i,j)]=new double[time.Length];
            double flow=Result.Number(row[5])/(t1-t0);
            if(!double.IsFinite(flow))throw new InvalidDataException("负载流量错误");
            series[(i,j)][k]=flow;
        }
        foreach(var (key,item) in keys){
            if(count[key]!=time.Length)throw new InvalidDataException("缺失负载交换记录");
            traces.Add(new(item.Name,time,series[key],"m³/s"){BedLabel=item.Label});
        }
    }

    // Only fixed filenames can be read, even when a receipt is edited.
    static Dictionary<string,string> Fingerprint(string dir,bool periodic,int version,CancellationToken token)
    {
        string[] files=periodic
            ? ["input.eon","manifest.json","output/complete.json","output/periodic.json",
               "output/periodic_channels.csv","output/periodic_last.csv"]
            : ["input.eon","manifest.json","output/complete.json","output/interfaces.csv"];
        if (version>=2) files=[..files,periodic ? "output/periodic_labels.csv" : "output/fields.csv"];
        if(version>=3){
            if(File.Exists(Path.Combine(dir,"output","adaptive.csv")))files=[..files,"output/adaptive.csv"];
            if(periodic){
                files=[..files,"output/periodic_history.csv"];
                if(File.Exists(Path.Combine(dir,"output","periodic_previous.csv")))files=[..files,"output/periodic_previous.csv"];
            }else files=[..files,"output/ledger.csv","output/exchanges.csv"];
            if(File.Exists(Path.Combine(dir,"drives.json")))files=[..files,"drives.json"];
        }
        else if(File.Exists(Path.Combine(dir,"drives.json")))files=[..files,"drives.json",periodic?"output/periodic_history.csv":"output/ledger.csv"];
        if(version>=4){
            if(!periodic)files=[..files,"output/lumped.csv"];
            foreach(var name in new[]{"regulation.csv","regulation_hemodynamics.csv","regulation_cardiac.csv"})
                if(File.Exists(Path.Combine(dir,"output",name)))files=[..files,"output/"+name];
        }
        if(File.Exists(Path.Combine(dir,"editor.eon")))files=[..files,"editor.eon"];
        return HashFiles(dir,files,token);
    }

    static Dictionary<string,string> HashFiles(string dir,IEnumerable<string> files,CancellationToken token)
    {
        Dictionary<string,string> digests=[];
        byte[] buffer=new byte[65536];
        foreach (var file in files)
        {
            using var stream=File.OpenRead(Path.Combine(dir,file));
            using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            int read;
            while ((read=stream.Read(buffer))>0)
            {
                token.ThrowIfCancellationRequested();
                hash.AppendData(buffer,0,read);
            }
            digests.Add(file,Convert.ToHexString(hash.GetHashAndReset()));
        }
        return digests;
    }

    public static void Complete(string dir,Result result,CancellationToken token)
    {
        var record=new Receipt(4,result.Status,result.Periodic,Fingerprint(dir,result.Periodic,4,token));
        WriteIndex(Path.Combine(dir,Index),record,token);
    }

    static void WriteIndex<T>(string index,T record,CancellationToken token)
    {
        string temp=index+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            File.WriteAllBytes(temp,JsonSerializer.SerializeToUtf8Bytes(record));
            token.ThrowIfCancellationRequested();
            File.Move(temp,index);
        }
        finally { File.Delete(temp); }
    }

    static Receipt ReadReceipt(string folder)
    {
        var file=new FileInfo(Path.Combine(folder,Index));
        if (file.Length>8192) throw new InvalidDataException("结果索引过大");
        var receipt=JsonSerializer.Deserialize<Receipt>(File.ReadAllBytes(file.FullName));
        if (receipt is not { Version:1 or 2 or 3 or 4, Files:not null } || string.IsNullOrWhiteSpace(receipt.Status))
            throw new InvalidDataException("结果索引无效");
        return receipt;
    }

    internal static ArchivedRun Describe(string dir)
    {
        var file=Path.Combine(dir,Index);
        bool coupled=File.Exists(file);
        if(coupled==File.Exists(Path.Combine(dir,LocalIndex)))
            throw new InvalidDataException("任务必须有且只有一份结果索引");
        return coupled?new(dir,File.GetLastWriteTime(file),ReadReceipt(dir).Status):DescribeLocal(dir);
    }

    public static List<ArchivedRun> List(string root,CancellationToken token)
    {
        List<ArchivedRun> runs=[];
        if (!Directory.Exists(root)) return runs;
        foreach (string dir in Directory.EnumerateDirectories(root))
        {
            token.ThrowIfCancellationRequested();
            if(!File.Exists(Path.Combine(dir,Index))&&!File.Exists(Path.Combine(dir,LocalIndex)))continue;
            try { runs.Add(Describe(dir)); }
            catch (Exception ex) when (ex is IOException or InvalidDataException or JsonException or UnauthorizedAccessException)
            {
                runs.Add(new(dir,DateTime.MinValue,"索引不可读"));
            }
        }
        return runs.OrderByDescending(r=>r.Completed).ToList();
    }

    public static Result Open(string dir,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var receipt=ReadReceipt(dir);
        var hashes=Fingerprint(dir,receipt.Periodic,receipt.Version,token);
        if (hashes.Count!=receipt.Files.Count || hashes.Any(p=>!receipt.Files.TryGetValue(p.Key,out var hash) || hash!=p.Value))
            throw new InvalidDataException("工程快照或计算结果已改变，无法打开历史曲线");
        var input=Project.Read(Path.Combine(dir,"input.eon"));
        var manifest=Manifest(dir,input["settings"]);
        if(receipt.Version<4&&(manifest["regulation"]!=null||manifest["outlet_monitors"]!=null))
            throw new InvalidDataException("旧版索引不含末梢调节记录");
        var result=ReadOutput(dir,manifest,token,receipt.Version>=3,receipt.Version>=4);
        if (result.Periodic!=receipt.Periodic || result.Status!=receipt.Status)
            throw new InvalidDataException("历史状态与求解回执不一致");
        return result;
    }

    public static Profiles LoadProfiles(string dir,CancellationToken token)
    {
        var result=Open(dir,token);
        var manifest=JsonNode.Parse(File.ReadAllText(Path.Combine(dir,"manifest.json")))!;
        if (ReadReceipt(dir).Version<2)
            throw new InvalidDataException("旧版任务未校验空间数据，请重新运行后查看沿程分布");
        using var reader=File.OpenText(Path.Combine(dir,"output",result.Periodic ? "periodic_labels.csv" : "fields.csv"));
        return Profiles.Read(manifest,result,reader,token);
    }
}
