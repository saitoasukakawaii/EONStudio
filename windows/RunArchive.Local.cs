using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace EONStudio;

internal static partial class RunArchive
{
    // Keep local standalone runs separate from the portable coupled-result format.
    const string LocalIndex="studio-local.json";
    sealed record LocalReceipt(int Version,string Route,string Model,string Status,Dictionary<string,string> Files);

    static Dictionary<string,string> LocalFiles(string dir,string route,CancellationToken token)
    {
        string[] files=route switch{
            "0D"=>["input.eon","model.yaml","model.csv","summary.json"],
            "1D"=>["input.eon","waves.json","ports.csv","summary.json"],
            _=>throw new InvalidDataException("未知求解类型")
        };
        string optional=route=="0D"?"boundaries.json":"port-map.json";
        if(File.Exists(Path.Combine(dir,optional)))files=[..files,optional];
        return HashFiles(dir,files,token);
    }

    internal static void CompleteLocal(string dir,string route,string model,Result result,CancellationToken token)
    {
        var receipt=new LocalReceipt(1,route,model,result.Status,LocalFiles(dir,route,token));
        WriteIndex(Path.Combine(dir,LocalIndex),receipt,token);
    }

    static LocalReceipt ReadLocal(string dir)
    {
        var file=new FileInfo(Path.Combine(dir,LocalIndex));
        if(file.Length>8192)throw new InvalidDataException("结果索引过大");
        var info=JsonSerializer.Deserialize<LocalReceipt>(File.ReadAllBytes(file.FullName));
        if(info is not {Version:1,Route:"0D" or "1D",Files:not null,Model:not null,Status:not null})
            throw new InvalidDataException("独立求解索引无效");
        return info;
    }

    static ArchivedRun DescribeLocal(string dir)
    {
        var info=ReadLocal(dir);
        return new(dir,File.GetLastWriteTime(Path.Combine(dir,LocalIndex)),info.Status,info.Route,info.Model);
    }

    internal static Result Replay(ArchivedRun run,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        string dir=run.Folder;
        if(run.Route=="0D–1D")return Open(dir,token);
        var info=ReadLocal(dir);
        var actual=LocalFiles(dir,info.Route,token);
        if(info.Route!=run.Route||info.Files.Count!=actual.Count||actual.Any(pair=>info.Files.GetValueOrDefault(pair.Key)!=pair.Value))
            throw new InvalidDataException("工程快照或计算结果已改变，无法打开历史曲线");
        JsonObject Data(string name){
            var file=new FileInfo(Path.Combine(dir,name));
            if(file.Length>64*1024*1024)throw new InvalidDataException("任务文件过大");
            token.ThrowIfCancellationRequested();
            return JsonNode.Parse(File.ReadAllBytes(file.FullName))?.AsObject()??throw new InvalidDataException("缺少任务数据");
        }
        var result=info.Route=="0D"
            ?ZeroSolver.Read(dir,Data("model.yaml"),Data("summary.json"),token)
            :TreeRun.Read(dir,Data("waves.json"),actual.ContainsKey("port-map.json")?Data("port-map.json"):null,token);
        if(result.Status!=info.Status)throw new InvalidDataException("求解状态与原始记录不一致");
        return result;
    }

    // Only called after verification. For coupling prefer the original graph before expansion.
    internal static Graph Snapshot(ArchivedRun run)
    {
        var editor=Path.Combine(run.Folder,"editor.eon");
        return Graph.Load(run.Route=="0D–1D"&&File.Exists(editor)?editor:Path.Combine(run.Folder,"input.eon"));
    }
}
