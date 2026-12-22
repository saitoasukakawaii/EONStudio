using System.IO;
using System.IO.Compression;
using System.Windows;

namespace EONStudio;

// Import only data produced by a coupled run. Never extract executable content,
// caller-selected paths, extra directories or unbounded compressed entries.
internal static class ResultPackage
{
    static readonly HashSet<string> RootFiles=["studio-result.json","input.eon","editor.eon","manifest.json",
        "drives.json","run.log","error.log"];
    static bool Allowed(string name)=>RootFiles.Contains(name)||
        name.StartsWith("output/",StringComparison.Ordinal)&&name.Length is >11 and <100&&
        name[7..].All(c=>char.IsAsciiLetterOrDigit(c)||c is '_' or '-' or '.')&&
        !name.Contains("..")&&Path.GetExtension(name) is ".csv" or ".json";
    const long Limit=256L*1024*1024;
    internal static void Write(string source,string target,CancellationToken token){
        _=RunArchive.Open(source,token);
        var temp=target+"."+Guid.NewGuid().ToString("N")+".tmp";
        try{
            using(var zip=ZipFile.Open(temp,ZipArchiveMode.Create)){
                long total=0;
                var names=RootFiles.Concat(Directory.EnumerateFiles(Path.Combine(source,"output")).Select(p=>"output/"+Path.GetFileName(p)));
                foreach(var name in names){
                    token.ThrowIfCancellationRequested();
                    var file=Path.Combine(source,name);
                    if(!Allowed(name)||!File.Exists(file))continue;
                    if((total+=new FileInfo(file).Length)>Limit)throw new InvalidDataException("结果包超过 256 MiB");
                    zip.CreateEntryFromFile(file,name,CompressionLevel.Fastest);
                }
            }
            token.ThrowIfCancellationRequested();
            File.Move(temp,target,true);
        }finally{if(File.Exists(temp))File.Delete(temp);}
    }
    internal static Result Read(string source,string target,CancellationToken token){
        if(Directory.Exists(target))throw new IOException("需要新的任务目录");
        using var zip=ZipFile.OpenRead(source);
        if(zip.Entries.Count>128||zip.GetEntry("studio-result.json")==null)throw new InvalidDataException("请选择原生耦合结果包");
        var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);long total=0;
        foreach(var entry in zip.Entries){
            if(!Allowed(entry.FullName)||!names.Add(entry.FullName)||entry.Length>Limit-total)
                throw new InvalidDataException("结果包出现不支持的文件、重复条目或数据过大");
            total+=entry.Length;
        }
        Directory.CreateDirectory(Path.Combine(target,"output"));
        byte[] buffer=new byte[65536];
        foreach(var entry in zip.Entries){
            using var input=entry.Open();
            using var output=new FileStream(Path.Combine(target,entry.FullName),FileMode.CreateNew,FileAccess.Write);
            int n;
            while((n=input.Read(buffer))>0){
                token.ThrowIfCancellationRequested();
                if(output.Length+n>entry.Length)throw new InvalidDataException("解压数据长度不匹配");
                output.Write(buffer,0,n);
            }
            if(output.Length!=entry.Length)throw new InvalidDataException("结果表不完整");
        }
        return RunArchive.Open(target,token);
    }
}

public partial class MainWindow
{
    void BrowseRun(object sender,RoutedEventArgs e){
        if(lastRun!=null&&Directory.Exists(lastRun))new ResultTable(this,lastRun).ShowDialog();
        else Message("请先运行模型或打开耦合结果包");
    }
    async void Package(object sender,RoutedEventArgs e){
        if(active!=null)return;
        bool save=Equals(((FrameworkElement)sender).Tag,"save");
        string? source=lastRun;
        if(save&&(source==null||!File.Exists(Path.Combine(source,"studio-result.json")))){
            Message("请先运行耦合模型或打开耦合结果");return;
        }
        Microsoft.Win32.FileDialog picker=save?new Microsoft.Win32.SaveFileDialog{FileName="EONStudio-result.zip"}:new Microsoft.Win32.OpenFileDialog();
        picker.Filter="WPF 耦合结果包|*.zip";if(picker.ShowDialog(this)!=true)return;
        var file=picker.FileName;
        using var job=new CancellationTokenSource();SetBusy(job);
        try{
            if(save){
                await Task.Run(()=>ResultPackage.Write(source!,file,job.Token));
                Message("已导出耦合结果包");return;
            }
            var target=DesktopWorker.DirectoryFor("imports");
            var result=await Task.Run(()=>ResultPackage.Read(file,target,job.Token));
            var snapshot=RunArchive.Snapshot(new ArchivedRun(target,DateTime.Now,result.Status));
            DisplayResult(result,target,true,source:snapshot);Message("已校验并打开耦合结果包，当前工程保持不变");
        }catch(OperationCanceledException){Message("已取消");}
        catch(Exception ex){Message(ex.Message,true);}
        finally{SetBusy(null);}
    }
}
