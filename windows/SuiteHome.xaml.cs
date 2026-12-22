using Microsoft.Win32;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;

namespace EONStudio;

internal partial class SuiteHome:Window
{
    public SuiteHome()
    {
        InitializeComponent();
        Add("cardio","0D / 1D 血流建模","集总回路、血管树和多尺度耦合。求解后查看波形、波分析及参数研究。","#2563EB",
            "M12 59 L24 59 32 42 41 78 50 20 61 86 69 50 77 59 98 59",
            "M15 27H95 M15 42H95 M15 57H95 M15 72H95 M15 87H95 M26 19V92 M44 19V92 M62 19V92 M80 19V92");
        Add("image","医学影像处理","分割 CTA 管腔，提取中心线、编辑正交截面，生成 1D 血管树和 3D 分叉模型。","#00887F",
            "M18 37V19H36 M74 19H92V37 M92 73V91H74 M36 91H18V73 M30 55A25 25 0 1 0 80 55A25 25 0 1 0 30 55 M46 55A9 9 0 1 0 64 55A9 9 0 1 0 46 55",
            "M55 23V87 M23 55H87 M39 55A16 16 0 1 0 71 55A16 16 0 1 0 39 55");
        Add("mesh","网格生成与检查","由管道配方生成流体或流固网格，检查四面体质量、体积与边界。","#7953CB",
            "M55 14L91 35V76L55 97L19 76V35Z M19 35L55 56L91 35 M55 56V97",
            "M19 35L55 97L91 35L19 76L55 56L91 76L19 35 M55 14V56 M19 35H91 M19 76L55 14L91 76 M37 25V86 M73 25V86");
        Add("sim","三维有限元求解","载入 EONSim 算例或接收流体网格，查看压力、速度与其他节点场。","#1474AD",
            "M15 30C49 30 43 45 59 45S79 30 95 30 M15 80C49 80 43 65 59 65S79 80 95 80 M15 55H90 M82 49L91 55L82 61",
            "M15 38C48 38 40 49 59 49S78 38 95 38 M15 46C47 46 43 52 59 52S76 46 95 46 M15 72C48 72 40 61 59 61S78 72 95 72 M15 64C47 64 43 58 59 58S76 64 95 64");
    }

    void Add(string key,string title,string description,string tint,string shape,string accent)
    {
        var module=SuiteModule.All.Single(m=>m.Key==key);
        var tile=new Button{Content=new{module.Name,Title=title,Description=description,Tint=tint,Shape=shape,Accent=accent},
            ContentTemplate=(DataTemplate)FindResource("Detail"),Style=(Style)FindResource("WorkspaceTile"),
            ToolTip="独立启动程序  "+module.Exe+".exe",Tag=key};
        System.Windows.Automation.AutomationProperties.SetName(tile,module.Name+" "+title);
        tile.Click+=(_,_)=>SuiteModule.FocusOrOpen(key);
        Tiles.Children.Add(tile);
    }
    async void Restore(object sender,RoutedEventArgs e)
    {
        var dialog=new OpenFileDialog{Filter="模块计算结果|*.eonview",Title="打开影像、网格或三维计算结果"};
        if(dialog.ShowDialog(this)!=true)return;
        try{
            if(new FileInfo(dialog.FileName).Length>1048576)throw new InvalidDataException("结果索引过大");
            using var doc=JsonDocument.Parse(File.ReadAllBytes(dialog.FileName));
            string key=doc.RootElement.GetProperty("module").GetString()??"";
            if(key is not ("image" or "mesh" or "sim"))throw new InvalidDataException("不支持的工作区结果类型");
            var window=(SuiteWindow)SuiteModule.Open(key);
            await window.ShowSaved(dialog.FileName);
        }catch(Exception ex){Hint.Text=ex.Message;}
    }

    internal async Task Check(string folder)
    {
        Directory.CreateDirectory(folder);
        await MainWindow.CaptureWorkflow((FrameworkElement)Content,folder,"home");
        foreach(Button tile in Tiles.Children){
            tile.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var window=Application.Current.Windows.Cast<Window>().Single(w=>w!=this);
            if(window is MainWindow?(string)tile.Tag!="cardio":((SuiteWindow)window).Module.Key!=(string)tile.Tag)
                throw new InvalidDataException("错误的工作区入口");
            window.UpdateLayout();
            window.Close();
        }
        File.WriteAllText(Path.Combine(folder,"passed.txt"),"four workspaces opened");
    }
}
