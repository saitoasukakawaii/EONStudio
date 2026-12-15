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

    void DrawCurves()
    {
        if (displayed==null || curves.Count==0) return;
        var main=curves[0];
        var options=displayed.Traces.Where(t=>!curves.Contains(t) && Waveforms.Compatible(main,t)).ToList();
        Comparison.ItemsSource=options;
        Comparison.SelectedIndex=options.Count>0 ? 0 : -1;
        Comparison.IsEnabled=OverlayButton.IsEnabled=options.Count>0 && curves.Count<Waveforms.Limit;
        ResetButton.IsEnabled=curves.Count>1;
        Chart.Plot.Clear();
        foreach (var trace in curves)
        {
            var line=Chart.Plot.Add.Scatter(trace.X,trace.Y);
            line.LegendText=trace.Name;
            line.MarkerSize=trace.X.Length>100 ? 0 : 3;
        }
        if (curves.Count>1) Chart.Plot.ShowLegend();
        else Chart.Plot.HideLegend();
        Chart.Plot.XLabel(displayed.Periodic ? "Phase [s]" : "Time [s]");
        Chart.Plot.YLabel(main.Unit);
        Chart.Plot.Axes.AutoScale();
        Chart.Refresh();
        ResultSummary.Text=$"{curves.Count} 条曲线   ·   每条 {main.X.Length} 点   ·   主曲线范围 {main.Y.Min():G6} 至 {main.Y.Max():G6} {main.Unit}";
    }

    async void History(object sender,RoutedEventArgs e)
    {
        if (active!=null) return;
        using var job=new CancellationTokenSource();
        SetBusy(job);
        try
        {
            var runs=await Task.Run(()=>RunArchive.List(RunsRoot,job.Token),job.Token);
            job.Token.ThrowIfCancellationRequested();
            if (runs.Count==0) { Message("暂无可重开的运行记录，旧版任务请查看任务目录"); return; }
            var dialog=new HistoryDialog(runs) { Owner=this };
            if (dialog.ShowDialog()!=true || dialog.Selection is not ArchivedRun run) return;
            Message("正在核对历史结果   "+run.Id);
            var result=await Task.Run(()=>RunArchive.Open(run.Folder,job.Token),job.Token);
            job.Token.ThrowIfCancellationRequested();
            DisplayResult(result,run.Folder,true);
            Message("已打开历史曲线，当前工程保持不变");
        }
        catch (OperationCanceledException) { Message("已取消读取历史结果"); }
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
            var path=Path.GetFullPath(picker.FileName);
            if (!path.EndsWith(".csv",StringComparison.OrdinalIgnoreCase) ||
                path.StartsWith(RunsRoot+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("请将 CSV 保存在任务目录之外，避免覆盖原始结果");
            var selection=curves.ToArray();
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
    }
}
