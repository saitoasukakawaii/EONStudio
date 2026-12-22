using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace EONStudio;

internal static partial class RunArchive
{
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
