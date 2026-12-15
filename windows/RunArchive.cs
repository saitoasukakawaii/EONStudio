using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace EONStudio;

internal sealed record ArchivedRun(string Folder,DateTime Completed,string Status)
{
    public string Id => Path.GetFileName(Folder);
}

internal static class RunArchive
{
    const string Index="studio-result.json";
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
            !JsonNode.DeepEquals(requested?["coupling"],settings["coupling"]))
            throw new InvalidDataException("图编译器未保留计算模式或耦合参数");
        return manifest;
    }

    public static Result ReadOutput(string dir,JsonNode manifest,CancellationToken token)
    {
        var output=Path.Combine(dir,"output");
        var result=Result.Read(output,manifest["settings"]!,token);
        var junctions=manifest["junctions"]!.AsArray();
        var names=junctions.Select(j=>j!["name"]!.GetValue<string>()).ToHashSet();
        if (names.Count!=junctions.Count) throw new InvalidDataException("重复的接口名称");
        if (result.Periodic)
        {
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
        }
        return result;
    }

    // Only fixed filenames can be read, even when a receipt is edited.
    static Dictionary<string,string> Fingerprint(string dir,bool periodic,int version,CancellationToken token)
    {
        string[] files=periodic
            ? ["input.eon","manifest.json","output/complete.json","output/periodic.json",
               "output/periodic_channels.csv","output/periodic_last.csv"]
            : ["input.eon","manifest.json","output/complete.json","output/interfaces.csv"];
        if (!periodic && version==2) files=[..files,"output/fields.csv"];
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
        var record=new Receipt(2,result.Status,result.Periodic,Fingerprint(dir,result.Periodic,2,token));
        var index=Path.Combine(dir,Index);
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
        if (receipt is not { Version:1 or 2, Files:not null } || string.IsNullOrWhiteSpace(receipt.Status))
            throw new InvalidDataException("结果索引无效");
        return receipt;
    }

    public static List<ArchivedRun> List(string root,CancellationToken token)
    {
        List<ArchivedRun> runs=[];
        if (!Directory.Exists(root)) return runs;
        foreach (string dir in Directory.EnumerateDirectories(root))
        {
            token.ThrowIfCancellationRequested();
            var file=Path.Combine(dir,Index);
            if (!File.Exists(file)) continue;
            try { runs.Add(new(dir,File.GetLastWriteTime(file),ReadReceipt(dir).Status)); }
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
        var result=ReadOutput(dir,Manifest(dir,input["settings"]),token);
        if (result.Periodic!=receipt.Periodic || result.Status!=receipt.Status)
            throw new InvalidDataException("历史状态与求解回执不一致");
        return result;
    }

    public static Profiles LoadProfiles(string dir,CancellationToken token)
    {
        var result=Open(dir,token);
        var manifest=JsonNode.Parse(File.ReadAllText(Path.Combine(dir,"manifest.json")))!;
        if (result.Periodic) return Profiles.Read(manifest,result,null,token);
        if (ReadReceipt(dir).Version<2)
            throw new InvalidDataException("旧版瞬态任务未校验空间数据，请重新运行后查看沿程分布");
        using var reader=File.OpenText(Path.Combine(dir,"output","fields.csv"));
        return Profiles.Read(manifest,result,reader,token);
    }
}
