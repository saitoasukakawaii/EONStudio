using System.IO;
using System.Windows;

namespace EONStudio;

internal partial class AxialWindow
{
    internal static async Task Check(string folder,string source,string series,string bounds,bool solve)
    {
        if(Directory.Exists(folder))throw new IOException("测试目录已存在");
        Directory.CreateDirectory(folder);
        var view=new AxialWindow(folder,source);
        view.Series.Text=series;view.Bounds.Text=bounds;
        view.Show();
        await view.Execute(false);
        if(view.gray.Length==0||!view.Build.IsEnabled)throw new InvalidDataException("分割未载入");
        if(source.Length==0){
            if(view.Bridges.Items.Count!=1||view.Clots.Items.Count!=1)throw new InvalidDataException("合成候选数量异常");
            view.Connect.IsChecked=true;view.Confirm(view,new RoutedEventArgs());
        }
        await MainWindow.CaptureWorkflow((FrameworkElement)view.Content,folder,"review");
        await view.Execute(true);
        if(view.paths.Length!=(source.Length==0?1:2))throw new InvalidDataException("流体域数量异常");
        await MainWindow.CaptureWorkflow((FrameworkElement)view.Content,folder,"geometry");
        foreach(string part in view.paths){
            var g=Graph.Load(Path.Combine(view.model,part,"cardio.eon"));
            var cfg=TreeRun.Compile(g);
            string path=Path.Combine(folder,"trial-"+part);
            await TreeRun.Run(cfg,g.Export(),path,default);
            var rows=File.ReadAllLines(Path.Combine(path,"ports.csv"));
            if(rows.Length!=201||rows.Skip(1).Any(row=>row.Split(',').Any(v=>!double.IsFinite(BoundarySignal.Number(v)))))
                throw new InvalidDataException("1D 试算结果不完整");
        }
        foreach(string part in new[]{"fluid","solid"}){
            var page=(SuiteWindow)SuiteModule.Open("mesh",Path.Combine(view.model,"mesh",part+".msh"));
            await page.CheckDomain(folder,part);
            page.Close();
        }
        if(solve){
            var page=(SuiteWindow)SuiteModule.Open("sim",Path.Combine(view.model,"case.yaml"));
            await page.CheckDomain(folder,"fsi");
            page.Close();
        }
        File.WriteAllLines(Path.Combine(folder,"passed.txt"),[view.study,view.model]);
        view.Close();
    }
}

internal partial class SuiteWindow
{
    internal async Task CheckDomain(string folder,string part)
    {
        Root.Text=Path.Combine(folder,part+"-runs");
        await RunJob();
        if(result==null||result.Count==0)throw new InvalidDataException(Status.Text);
        Overlay.IsChecked=false;yaw=.32;pitch=.46;Draw();
        await MainWindow.CaptureWorkflow((FrameworkElement)Content,folder,part);
    }
}
