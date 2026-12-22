using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace EONStudio;

internal sealed record SuiteModule(string Key,string Exe,string Name,string Description)
{
    internal static readonly SuiteModule[] All=[
        new("cardio","EONCardio","EONCardio","0D、1D 与耦合建模"),
        new("image","EONMedImage","EONMedImage","三维影像与分割"),
        new("mesh","EONMesh","EONMesh","网格生成与质量检查"),
        new("sim","EONSim","EONSim","三维有限元求解")
    ];
    internal static SuiteModule? Entry=>All.FirstOrDefault(x=>string.Equals(
        x.Exe,Path.GetFileNameWithoutExtension(Environment.ProcessPath),StringComparison.OrdinalIgnoreCase));

    public static Window Open(string key,string? input=null)
    {
        var descriptor=All.Single(x=>x.Key==key);
        Window window;
        if(key=="cardio"){
            var card=new MainWindow();
            card.LoadNativeExample();
            window=card;
        }else window=new SuiteWindow(descriptor,input);
        window.Show();
        if(window is MainWindow studio)studio.OfferRecovery();
        return window;
    }

    public static void FocusOrOpen(string key)
    {
        var existing=Application.Current.Windows.Cast<Window>().FirstOrDefault(w=>key switch{
            "home"=>w is SuiteHome,"cardio"=>w is MainWindow,_=>w is SuiteWindow page&&page.Module.Key==key
        });
        if(existing==null){
            if(key=="home")new SuiteHome().Show();
            else Open(key);
            return;
        }
        if(existing.WindowState==WindowState.Minimized)existing.WindowState=WindowState.Normal;
        existing.Activate();
    }

    public static void Select(Button host,string current)
    {
        if(!SuiteRunner.Installed){
            MessageBox.Show("当前为心血管精简包。请使用包含 modules 目录的 EONStudio 完整包。","EONStudio");
            return;
        }
        var menu=new ContextMenu{PlacementTarget=host,Placement=PlacementMode.Bottom};
        var home=new MenuItem{Header="EONStudio    ·    工作区首页",Padding=new Thickness(10,8,16,8)};
        home.Click+=(_,_)=>FocusOrOpen("home");
        menu.Items.Add(home);menu.Items.Add(new Separator());
        foreach(var module in All){
            var row=new MenuItem{Header=module.Name+"    ·    "+module.Description,
                IsChecked=current==module.Key,Padding=new Thickness(10,8,16,8)};
            row.Click+=(_,_)=>{
                if(module.Key==current)return;
                FocusOrOpen(module.Key);
            };
            menu.Items.Add(row);
        }
        menu.IsOpen=true;
    }
}

public partial class MainWindow
{
    void SelectWorkspace(object sender,RoutedEventArgs e)=>SuiteModule.Select((Button)sender,"cardio");
    void OpenWorkspace(object sender,RoutedEventArgs e)
    {
        if(SuiteRunner.Installed)SuiteModule.FocusOrOpen((string)((MenuItem)sender).Tag);
        else Message("影像、网格和三维求解需要包含 modules 目录的完整包。");
    }
}

internal static class SuiteRunner
{
    public static string Modules=>Path.Combine(AppContext.BaseDirectory,"modules");
    public static string Asset(string name)=>Path.Combine(Modules,name);
    public static bool Installed=>File.Exists(Asset("files.json"));
    public static string DefaultSolver=>File.Exists(Asset("eonsim.exe"))?Asset("eonsim.exe"):Asset("eonsim");
    public static string Output=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"EONStudio","Workspaces");

    static void Verify(string python,string worker,CancellationToken token)
    {
        if(!File.Exists(python)||!File.Exists(worker)||!File.Exists(Asset("files.json")))
            throw new FileNotFoundException("缺少模块计算环境。请使用含 modules 和 engine 的完整便携包。");
        void Validate(string file,string checksum){
            token.ThrowIfCancellationRequested();
            using var input=File.OpenRead(file);
            if(!Convert.ToHexString(SHA256.HashData(input)).Equals(checksum,StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("模块文件校验失败 "+Path.GetFileName(file));
        }
        var index=JsonSerializer.Deserialize<Dictionary<string,string>>(File.ReadAllBytes(Asset("files.json")))!;
        if(!index.ContainsKey("lib/eonmesh/bundle.py")||!index.ContainsKey("lib/eonmedimage/backend.py"))
            throw new InvalidDataException("模块清单不完整");
        foreach(var (name,hash) in index){
            var path=Path.GetFullPath(Asset(name));
            if(!path.StartsWith(Modules+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("无效模块路径");
            Validate(path,hash);
        }
        using var versions=JsonDocument.Parse(File.ReadAllBytes(Asset("sources.json")));
        Validate(worker,versions.RootElement.GetProperty("worker_sha256").GetString()!);
        var runtime=Path.Combine(AppContext.BaseDirectory,"engine");
        var engine=JsonSerializer.Deserialize<Dictionary<string,string>>(File.ReadAllBytes(Path.Combine(runtime,"files.json")))!;
        if(!engine.ContainsKey("python/python.exe")||!engine.ContainsKey("python/python313.dll"))
            throw new InvalidDataException("Python 运行库清单不完整");
        foreach(var (name,hash) in engine.Where(p=>p.Key.StartsWith("python/",StringComparison.Ordinal)))
            Validate(Path.Combine(runtime,name),hash);
    }

    public static async Task<SuiteResult> Run(string folder,object request,CancellationToken token)
    {
        await Execute(folder,request,token);
        return await Task.Run(()=>SuiteResult.Read(Path.Combine(folder,"result.eonview")),token);
    }
    internal static async Task Execute(string folder,object request,CancellationToken token)
    {
        var python=Path.Combine(AppContext.BaseDirectory,"engine","python","python.exe");
        var worker=Path.Combine(AppContext.BaseDirectory,"SuiteWorker.py");
        await Task.Run(()=>Verify(python,worker,token),token);
        Directory.CreateDirectory(folder);
        await using(var file=new FileStream(Path.Combine(folder,"request.json"),FileMode.CreateNew,FileAccess.Write))
            await JsonSerializer.SerializeAsync(file,request,cancellationToken:token);
        var settings=new ProcessStartInfo(python){WorkingDirectory=folder,UseShellExecute=false,
            RedirectStandardOutput=true,RedirectStandardError=true,CreateNoWindow=true,StandardErrorEncoding=Encoding.UTF8,
            StandardOutputEncoding=Encoding.UTF8};
        foreach(var arg in new[]{"-I","-B","-X","utf8",worker})settings.ArgumentList.Add(arg);
        settings.Environment["PATH"]=Environment.SystemDirectory+";"+Environment.GetEnvironmentVariable("SystemRoot");
        using var child=Process.Start(settings)??throw new IOException("计算进程启动失败");
        var stdout=child.StandardOutput.ReadToEndAsync();
        var stderr=child.StandardError.ReadToEndAsync();
        using var reg=token.Register(()=>{
            try{child.Kill(entireProcessTree:true);}catch(InvalidOperationException){}catch(System.ComponentModel.Win32Exception){}
        });
        await child.WaitForExitAsync();
        string log=(await stdout+"\n"+await stderr).Trim();
        await File.WriteAllTextAsync(Path.Combine(folder,"run.log"),log);
        token.ThrowIfCancellationRequested();
        if(child.ExitCode!=0)throw new InvalidDataException(log.Length==0?"计算进程退出，代码 "+child.ExitCode:log);
    }
}
