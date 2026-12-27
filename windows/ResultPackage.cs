using System.IO;
using System.IO.Compression;
#if !STUDIO_PORTABLE
using System.Windows;
#endif

namespace EONStudio;

internal static class ResultPackage
{
    internal sealed record Imported(Result Output,Graph Snapshot,bool Standalone);
    const long Limit=256L*1024*1024;
    const int MaxEntries=128;
    static readonly HashSet<string> Coupled=[RunArchive.Index,"input.eon","editor.eon","manifest.json",
        "drives.json","run.log","error.log"];

    static bool CoupledFile(string name)=>Coupled.Contains(name)||
        name.StartsWith("output/",StringComparison.Ordinal)&&name.Length is >11 and <100&&
        name[7..].All(c=>char.IsAsciiLetterOrDigit(c)||c is '_' or '-' or '.')&&
        !name.Contains("..")&&Path.GetExtension(name) is ".csv" or ".json";

    static IEnumerable<string> Files(ArchivedRun run)
    {
        if(run.Route!="0D–1D")return RunArchive.LocalNames(run.Folder,run.Route).Append(RunArchive.LocalIndex);
        return Coupled.Where(name=>File.Exists(Path.Combine(run.Folder,name)))
            .Concat(Directory.EnumerateFiles(Path.Combine(run.Folder,"output"))
                .Select(p=>"output/"+Path.GetFileName(p)).Where(CoupledFile));
    }

    static void Copy(Stream input,Stream output,long length,byte[] buffer,CancellationToken token)
    {
        long written=0;
        int n;
        while((n=input.Read(buffer))>0){
            token.ThrowIfCancellationRequested();
            if(n>length-written)throw new InvalidDataException("结果文件长度不匹配");
            output.Write(buffer,0,n);
            written+=n;
        }
        if(written!=length)throw new InvalidDataException("结果文件不完整");
    }

    internal static void Write(string source,string target,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var run=RunArchive.Describe(source);
        RunArchive.Replay(run,token);
        var temp=target+"."+Guid.NewGuid().ToString("N")+".tmp";
        try{
            using(var zip=ZipFile.Open(temp,ZipArchiveMode.Create)){
                long total=0;
                int count=0;
                byte[] buffer=new byte[65536];
                foreach(var name in Files(run)){
                    token.ThrowIfCancellationRequested();
                    using var file=File.OpenRead(Path.Combine(source,name));
                    if(++count>MaxEntries||file.Length>Limit-total)throw new InvalidDataException("结果包超过 128 项或 256 MiB");
                    total+=file.Length;
                    using var entry=zip.CreateEntry(name,CompressionLevel.Fastest).Open();
                    Copy(file,entry,file.Length,buffer,token);
                }
            }
            token.ThrowIfCancellationRequested();
            File.Move(temp,target,true);
        }finally{if(File.Exists(temp))File.Delete(temp);}
    }

    // Keep unverified files out of the history list. Publish a complete directory only after replay.
    internal static Imported Read(string source,string target,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if(Directory.Exists(target)||File.Exists(target))throw new IOException("需要新的任务目录");
        using var zip=ZipFile.OpenRead(source);
        bool local=zip.GetEntry(RunArchive.LocalIndex)!=null;
        if(zip.Entries.Count>MaxEntries||local==(zip.GetEntry(RunArchive.Index)!=null))
            throw new InvalidDataException("请选择包含单个 0D、1D 或耦合任务的 EONStudio 结果包");
        var staging=Path.Combine(Path.GetDirectoryName(Path.GetFullPath(target))!,".imports",Guid.NewGuid().ToString("N"));
        var allowed=new HashSet<string>(StringComparer.Ordinal){RunArchive.LocalIndex};
        if(local){
            foreach(var route in new[]{"0D","1D"})allowed.UnionWith(RunArchive.LocalNames(null,route));
        }
        var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long total=0;
        foreach(var entry in zip.Entries){
            string name=entry.FullName;
            if(!(local?allowed.Contains(name):CoupledFile(name))||!names.Add(name)||entry.Length>Limit-total)
                throw new InvalidDataException("结果包出现不支持的文件、重复条目或数据过大");
            total+=entry.Length;
        }
        Directory.CreateDirectory(staging);
        try{
            if(!local)Directory.CreateDirectory(Path.Combine(staging,"output"));
            byte[] buffer=new byte[65536];
            foreach(var entry in zip.Entries){
                token.ThrowIfCancellationRequested();
                using var input=entry.Open();
                using var output=new FileStream(Path.Combine(staging,entry.FullName),FileMode.CreateNew,FileAccess.Write);
                Copy(input,output,entry.Length,buffer,token);
            }
            var run=RunArchive.Describe(staging);
            if(local&&!names.SetEquals(Files(run)))throw new InvalidDataException("独立结果包的文件与求解类型不符");
            var result=RunArchive.Replay(run,token);
            var graph=RunArchive.Snapshot(run);
            if(local&&graph.Route!=(run.Route=="0D"?"zero":"tree"))
                throw new InvalidDataException("快照拓扑与求解类型不符");
            token.ThrowIfCancellationRequested();
            Directory.Move(staging,target);
            return new(result,graph,local);
        }finally{
            if(Directory.Exists(staging))Directory.Delete(staging,true);
        }
    }
}

#if !STUDIO_PORTABLE
public partial class MainWindow
{
    void BrowseRun(object sender,RoutedEventArgs e){
        if(lastRun!=null&&Directory.Exists(lastRun))new ResultTable(this,lastRun).ShowDialog();
        else Message("请先运行模型或导入结果包");
    }
    async void Package(object sender,RoutedEventArgs e){
        if(active!=null)return;
        bool save=Equals(((FrameworkElement)sender).Tag,"save");
        string? source=lastRun;
        if(save&&(displayed==null||source==null)){
            Message("请先运行模型、打开历史记录或导入结果包");return;
        }
        Microsoft.Win32.FileDialog picker=save
            ?new Microsoft.Win32.SaveFileDialog{FileName=$"EONStudio-{Path.GetFileName(source)}.zip"}
            :new Microsoft.Win32.OpenFileDialog();
        picker.Filter="EONStudio 结果包|*.zip";
        if(picker.ShowDialog(this)!=true)return;
        using var job=new CancellationTokenSource();SetBusy(job);
        try{
            if(save){
                var file=ExportPath(picker.FileName,".zip");
                Message("正在校验并导出结果包…");
                await Task.Run(()=>ResultPackage.Write(source!,file,job.Token));
                Message("已导出结果包   "+file);return;
            }
            var input=picker.FileName;
            var target=DesktopWorker.DirectoryFor("runs");
            Message("正在核对工程快照和原始结果…");
            var imported=await Task.Run(()=>ResultPackage.Read(input,target,job.Token));
            DisplayResult(imported.Output,target,true,imported.Standalone,imported.Snapshot);
            Message("已导入运行历史，当前画布保持不变。按 Ctrl+H 可恢复工程副本");
        }catch(OperationCanceledException){Message("已取消");}
        catch(Exception ex){Message(ex.Message,true);}
        finally{SetBusy(null);}
    }
}
#endif
