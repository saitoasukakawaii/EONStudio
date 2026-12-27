using System.IO;
using System.Security.Cryptography;
using System.Text.Json;

namespace EONStudio;

internal static class RuntimeFiles
{
    public static string Root => Project.Asset("engine");
    public static Tools Bundled => FromRoot(Root);
    internal static string NativeName(string name) => OperatingSystem.IsMacOS() ? name : name+".exe";
    static string PythonPath => OperatingSystem.IsMacOS() ? "python/bin/python3" : "python/python.exe";
    public static Tools FromRoot(string root) => new(Path.GetFullPath(PythonPath,root),
        Path.Combine(root,"native","multiscale_graph.py"),Path.Combine(root,"native",NativeName("eon-multiscale")));

    // Keep read handles open only for this study. Windows prevents replacement or
    // writes to the verified engine files for the lifetime of these handles.
    sealed class Batch:IDisposable
    {
        public readonly List<FileStream> Handles=[];
        public void Dispose(){
            current.Value=null;
            foreach(var f in Handles)f.Dispose();
            Handles.Clear();
        }
    }
    static readonly AsyncLocal<Batch?> current=new();
    internal static IDisposable BeginStudy(CancellationToken token){
        var batch=new Batch();
        try{
            if(!OperatingSystem.IsWindows())return batch;
            VerifyFiles(Root,token,batch);
            current.Value=batch;
            return batch;
        }catch{batch.Dispose();throw;}
    }
    public static void Verify(string root,CancellationToken token){
        token.ThrowIfCancellationRequested();
        if(root==Root&&current.Value is {Handles.Count:>0})return;
        VerifyFiles(root,token,null);
    }
    static void VerifyFiles(string root,CancellationToken token,Batch? batch)
    {
        var manifest=Path.Combine(root,"files.json");
        if (!File.Exists(manifest))
            throw new FileNotFoundException("未找到随包工具，请完整解压便携包，或在工具设置中指定外部工具");
        if(batch!=null)batch.Handles.Add(File.OpenRead(manifest));
        var files=JsonSerializer.Deserialize<Dictionary<string,string>>(File.ReadAllBytes(manifest))
            ?? throw new InvalidDataException("随包工具清单为空");
        foreach (var name in new[]{PythonPath,"native/multiscale_graph.py","native/"+NativeName("eon-multiscale")})
            if (!files.ContainsKey(name)) throw new InvalidDataException("随包工具清单缺项 "+name);
        foreach (var (relative,digest) in files)
        {
            token.ThrowIfCancellationRequested();
            if (relative.Contains('\\') || relative.Contains(':') || relative.Split('/').Any(p=>p is "" or "." or ".."))
                throw new InvalidDataException("随包工具清单中的路径无效");
            string path=Path.Combine(root,relative);
            if (!File.Exists(path)) throw new FileNotFoundException("随包工具缺失 "+relative);
            var stream=File.OpenRead(path);
            batch?.Handles.Add(stream);
            try{
                if (!Convert.ToHexString(SHA256.HashData(stream)).Equals(digest,StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("随包工具文件已改变，请重新解压。"+relative);
            }finally{if(batch==null)stream.Dispose();}
        }
    }
}
