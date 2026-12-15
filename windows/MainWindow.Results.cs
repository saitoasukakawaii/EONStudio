using Microsoft.Win32;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace EONStudio;

public partial class MainWindow
{
    Result? displayed;
    readonly List<Trace> curves=[];
    static string RunsRoot => Path.Combine(Tools.Home,"runs");

    void SetBusy(CancellationTokenSource? job)
    {
        active=job;
        Stop.IsEnabled=job!=null;
        Start.IsEnabled=Validate.IsEnabled=Toolbar.IsEnabled=Explorer.IsEnabled=
            Inspector.IsEnabled=Editor.IsEnabled=job==null;
        ResultTools.IsEnabled=job==null && displayed!=null;
    }

    void ClearChart()
    {
        displayed=null;
        curves.Clear();
        Channels.ItemsSource=Comparison.ItemsSource=null;
        ResultTools.IsEnabled=false;
        ResultSource.Text="运行工程或打开运行历史以查看曲线";
        ResultSource.ToolTip=null;
        ResultSummary.Text="";
        Chart.Plot.Clear();
        Chart.Plot.HideLegend();
        Chart.Plot.XLabel("");
        Chart.Plot.YLabel("");
        Chart.Refresh();
    }

    void DisplayResult(Result result,string folder,bool historical)
    {
        ClearChart();
        displayed=result;
        lastRun=folder;
        ResultSource.Text=(historical ? "历史结果" : "本次运行")+"   ·   "+result.Status+"   ·   "+Path.GetFileName(folder);
        ResultSource.ToolTip=folder;
        ResultTools.IsEnabled=active==null;
        Channels.ItemsSource=result.Traces;
        Channels.SelectedIndex=0;
        PlotTab.IsActive=true;
    }

    void PlotChannel(object sender,SelectionChangedEventArgs e)
    {
        if (displayed==null || Channels.SelectedItem is not Trace trace) return;
        curves.Clear();
        curves.Add(trace);
        DrawCurves();
    }

    void Overlay(object sender,RoutedEventArgs e)
    {
        if (Comparison.SelectedItem is not Trace next || curves.Count is 0 or >=Waveforms.Limit ||
            curves.Contains(next) || !Waveforms.Compatible(curves[0],next)) return;
        curves.Add(next);
        DrawCurves();
    }

    void ResetOverlay(object sender,RoutedEventArgs e)
    {
        if (curves.Count<2) return;
        curves.RemoveRange(1,curves.Count-1);
        DrawCurves();
    }

    void ChangeUnits(object sender,RoutedEventArgs e) => DrawCurves();

    Trace[] VisibleCurves()
    {
        bool practical=Practical.IsChecked==true;
        return curves.Select(t=>Analysis.Display(t,practical)).ToArray();
    }

    void CompareWith(Result other,string id)
    {
        if (displayed==null || curves.Count is 0 or >=Waveforms.Limit) return;
        var match=Analysis.Match(displayed.Periodic,curves[0],other,id);
        if (curves.Any(t=>t.Name==match.Name)) throw new InvalidDataException("已添加该任务");
        curves.Add(match);
        DrawCurves();
        Message("已叠加   "+id+"   ·   "+other.Status);
    }

    void DrawCurves()
    {
        if (displayed==null || curves.Count==0) return;
        var main=curves[0];
        var options=displayed.Traces.Where(t=>!curves.Contains(t) && Waveforms.Compatible(main,t)).ToList();
        Comparison.ItemsSource=options;
        Comparison.SelectedIndex=options.Count>0 ? 0 : -1;
        Comparison.IsEnabled=OverlayButton.IsEnabled=options.Count>0 && curves.Count<Waveforms.Limit;
        ResetButton.IsEnabled=curves.Count>1;
        CompareRun.IsEnabled=curves.Count<Waveforms.Limit;
        Chart.Plot.Clear();
        Trace[] visible;
        try { visible=VisibleCurves(); }
        catch (InvalidDataException ex) { ResultSummary.Text=ex.Message; Chart.Refresh(); return; }
        main=visible[0];
        foreach (var trace in visible)
        {
            var line=Chart.Plot.Add.Scatter(trace.X,trace.Y);
            int suffix=trace.Name.IndexOf(" @ ",StringComparison.Ordinal);
            line.LegendText=suffix<0 ? trace.Name : trace.Name[..Math.Min(trace.Name.Length,suffix+25)];
            line.MarkerSize=trace.X.Length>100 ? 0 : 3;
        }
        if (curves.Count>1) Chart.Plot.ShowLegend();
        else Chart.Plot.HideLegend();
        Chart.Plot.XLabel(displayed.Periodic ? "Phase [s]" : "Time [s]");
        Chart.Plot.YLabel(main.Unit);
        Chart.Plot.Axes.AutoScale();
        Chart.Refresh();
        ResultSummary.Text=$"{curves.Count} 条曲线   ·   每条 {main.X.Length} 点   ·   主曲线范围 {main.Y.Min():G6} 至 {main.Y.Max():G6} {main.Unit}";
        if (visible.Length>1)
        {
            var delta=main.Y.Zip(visible[^1].Y,(a,b)=>Math.Abs(a-b)).Max();
            ResultSummary.Text+=$"   ·   与最后叠加曲线最大绝对差 {delta:G6} {main.Unit}";
        }
    }

    async void History(object sender,RoutedEventArgs e)
    {
        if (active!=null) return;
        bool compare=sender==CompareRun;
        using var job=new CancellationTokenSource();
        SetBusy(job);
        try
        {
            var runs=await Task.Run(()=>RunArchive.List(RunsRoot,job.Token),job.Token);
            job.Token.ThrowIfCancellationRequested();
            if (compare) runs.RemoveAll(r=>r.Folder==lastRun);
            if (runs.Count==0) { Message(compare ? "暂无其他已完成的任务" : "暂无可重开的运行记录，旧版任务请查看任务目录"); return; }
            var dialog=new HistoryDialog(runs,compare) { Owner=this };
            if (dialog.ShowDialog()!=true || dialog.Selection is not ArchivedRun run) return;
            Message("正在核对历史结果   "+run.Id);
            var result=await Task.Run(()=>RunArchive.Open(run.Folder,job.Token),job.Token);
            job.Token.ThrowIfCancellationRequested();
            if (compare) { CompareWith(result,run.Id); return; }
            DisplayResult(result,run.Folder,true);
            Message("已打开历史曲线，当前工程保持不变");
        }
        catch (OperationCanceledException) { Message("已取消读取历史结果"); }
        catch (Exception ex) { Message(ex.Message,true); }
        finally { SetBusy(null); }
    }

    internal static string ExportPath(string name,string extension=".csv")
    {
        var path=Path.GetFullPath(name);
        if (!path.EndsWith(extension,StringComparison.OrdinalIgnoreCase) ||
            path.StartsWith(RunsRoot+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("请将导出文件保存在任务目录之外，避免覆盖原始结果");
        return path;
    }

    void MeasureWave(object sender,RoutedEventArgs e)
    {
        if (displayed==null || curves.Count==0) return;
        try
        {
            var dialog=new MeasureDialog(VisibleCurves(),displayed.Periodic,ResultSource.Text) { Owner=this };
            dialog.ShowDialog();
        }
        catch (Exception ex) { Message(ex.Message,true); }
    }

    async void ShowProfiles(object sender,RoutedEventArgs e)
    {
        if (active!=null || displayed==null || lastRun is not string folder) return;
        using var job=new CancellationTokenSource();
        SetBusy(job);
        try
        {
            Message("正在核对沿程数据");
            var profiles=await Task.Run(()=>RunArchive.LoadProfiles(folder,job.Token),job.Token);
            job.Token.ThrowIfCancellationRequested();
            Message("已读取沿程分布");
            var dialog=new ProfileDialog(profiles,ResultSource.Text,Practical.IsChecked==true) { Owner=this };
            dialog.ShowDialog();
        }
        catch (OperationCanceledException) { Message("已取消读取空间数据"); }
        catch (Exception ex) { Message(ex.Message,true); }
        finally { SetBusy(null); }
    }

    async void ExportCurves(object sender,RoutedEventArgs e)
    {
        if (active!=null || displayed==null || curves.Count==0) return;
        SaveFileDialog picker=new() { DefaultExt=".csv",Filter="CSV 文件|*.csv",
            FileName=displayed.Periodic ? "periodic-curves.csv" : "transient-curves.csv" };
        if (picker.ShowDialog(this)!=true) return;
        using var job=new CancellationTokenSource();
        SetBusy(job);
        try
        {
            var path=ExportPath(picker.FileName);
            var selection=VisibleCurves();
            if (selection.Any(t=>t.Name.Contains(" @ ")))
            {
                var source=Path.GetFileName(lastRun!);
                selection=selection.Select(t=>t.Name.Contains(" @ ") ? t :
                    Analysis.WithSource(t,source)).ToArray();
            }
            bool periodic=displayed.Periodic;
            await Task.Run(()=>Waveforms.Export(path,periodic,selection,job.Token),job.Token);
            Message($"已导出 {selection.Length} 条曲线   {path}");
        }
        catch (OperationCanceledException) { Message("已取消导出"); }
        catch (Exception ex) { Message(ex.Message,true); }
        finally { SetBusy(null); }
    }

    async Task SmokeResults(string dir)
    {
        var before=graph.Export();
        var picker=new HistoryDialog([new ArchivedRun(dir,DateTime.Now,"周期计算收敛")]) { Owner=this };
        picker.Show();
        if (picker.Selection?.Folder!=dir) throw new InvalidDataException("History selection failed");
        picker.Close();
        DisplayResult(new Result("周期计算收敛",[
            new Trace("p_A",[0.1,0.2],[1,3],"Pa"), new Trace("q_B",[0.1,0.2],[2,3],"m³/s"),
            new Trace("p_B",[0.1,0.2],[3,4],"Pa")],true),dir,true);
        if (Comparison.Items.Count!=1) throw new InvalidDataException("Mixed units offered");
        Overlay(this,new RoutedEventArgs());
        await Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle);
        if (!Chart.IsVisible || Chart.ActualWidth<=0 || Chart.Plot.GetPlottables().Count()!=2 ||
            !before.SequenceEqual(graph.Export()) || history.Dirty)
            throw new InvalidDataException("History mutated project or overlay failed");
        ResetOverlay(this,new RoutedEventArgs());
        if (Chart.Plot.GetPlottables().Count()!=1) throw new InvalidDataException("Overlay reset failed");
        CompareWith(new Result("周期计算完成，未收敛",[new Trace("p_A",[0.1,0.2],[4,7],"Pa")],true),"test-2");
        Practical.IsChecked=true;
        if (Chart.Plot.GetPlottables().Count()!=2 || VisibleCurves()[1].Unit!="mmHg" ||
            !VisibleCurves()[1].Name.Contains("test-2") || !before.SequenceEqual(graph.Export()) || history.Dirty)
            throw new InvalidDataException("Cross-run comparison changed the project or lost source identity");
        Practical.IsChecked=false;
    }
}
