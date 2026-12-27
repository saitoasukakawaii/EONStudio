using System.IO;
using System.Text.Json;

namespace EONStudio;

internal static partial class RunArchive
{
    // Index standalone results without loading the desktop graph or any signal arrays.
    internal const string LocalIndex="studio-local.json";
    sealed record LocalReceipt(int Version,string Route,string Model,string Status,Dictionary<string,string> Files);

    internal static string[] LocalNames(string? dir,string route)
    {
        string[] files=route switch{
            "0D"=>["input.eon","model.yaml","model.csv","summary.json"],
            "1D"=>["input.eon","waves.json","ports.csv","summary.json"],
            _=>throw new InvalidDataException("未知求解类型")
        };
        string optional=route=="0D"?"boundaries.json":"port-map.json";
        if(dir==null||File.Exists(Path.Combine(dir,optional)))files=[..files,optional];
        if(route=="1D"&&(dir==null||File.Exists(Path.Combine(dir,"regulation.csv"))))
            files=[..files,"regulation.csv"];
        return files;
    }

    static Dictionary<string,string> LocalFiles(string dir,string route,CancellationToken token)=>
        HashFiles(dir,LocalNames(dir,route),token);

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
}
