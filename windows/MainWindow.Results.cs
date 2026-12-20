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
    readonly Dictionary<string,List<Trace>> channelsByUnit=[];
    static string RunsRoot => Path.Combine(Tools.Home,"runs");

    void SetBusy(CancellationTokenSource? job)
    {
        active=job;
        Stop.IsEnabled=job!=null;
        Stop.Visibility=job!=null?Visibility.Visible:Visibility.Collapsed;
        RunSettings.IsEnabled=job==null;
        Start.IsEnabled=Validate.IsEnabled=Toolbar.IsEnabled=Explorer.IsEnabled=
            Inspector.IsEnabled=Editor.IsEnabled=job==null;
        ResultTools.IsEnabled=job==null && displayed!=null;
    }

    Window AuditWindow(PeriodicAudit audit)
    {
        var window=new Window { Owner=this, Title="周期收敛检查",Width=882,Height=464,MinWidth=660,MinHeight=344,
            FontFamily=FontFamily,FontSize=13,Foreground=Foreground,Background=System.Windows.Media.Brushes.White,
            WindowStartupLocation=WindowStartupLocation.CenterOwner };
        var pane=new DockPanel{Margin=new Thickness(22,18,22,16)};
        var title=new TextBlock{Text=$"{(audit.Converged?"周期已收敛":"达到拍数上限，未收敛")}   ·   第 {audit.Rows.Count} 拍   ·   连续稳定 {audit.Rows[^1].Stable}/{audit.Required} 拍",
            FontSize=18,FontWeight=FontWeights.SemiBold,Foreground=audit.Converged?System.Windows.Media.Brushes.Teal:System.Windows.Media.Brushes.DarkOrange};
        DockPanel.SetDock(title,Dock.Top);pane.Children.Add(title);
        var hint=new TextBlock{Text="相邻两拍在相同相位逐通道比较。最大归一化误差 ≤ 1 记为稳定一拍。容积差单独列出。\n"+audit.Summary,
            Margin=new Thickness(0,8,0,16),TextWrapping=TextWrapping.Wrap,LineHeight=21};
        DockPanel.SetDock(hint,Dock.Top);pane.Children.Add(hint);
        var bar=new DockPanel{Margin=new Thickness(0,14,0,0)};
        var jump=new Button{Content="查看所选通道",Style=(Style)FindResource("Primary")};
        DockPanel.SetDock(jump,Dock.Right);bar.Children.Add(jump);
        bar.Children.Add(new TextBlock{Text="表中容积差为累计储量变化减外部净流入量。首拍仅作基准。",VerticalAlignment=VerticalAlignment.Center,TextWrapping=TextWrapping.Wrap});
        DockPanel.SetDock(bar,Dock.Bottom);pane.Children.Add(bar);
        var table=new DataGrid{IsReadOnly=true,AutoGenerateColumns=false,CanUserAddRows=false,CanUserSortColumns=false,
            HeadersVisibility=DataGridHeadersVisibility.Column,SelectionMode=DataGridSelectionMode.Single,
            Background=System.Windows.Media.Brushes.White,BorderThickness=new Thickness(0),
            GridLinesVisibility=DataGridGridLinesVisibility.Horizontal,HorizontalGridLinesBrush=(System.Windows.Media.Brush)new System.Windows.Media.BrushConverter().ConvertFromString("#E7EEF8")!,
            RowHeight=29,ColumnHeaderHeight=32};
        void Column(string header,string key,double w,string? format=null){
            table.Columns.Add(new DataGridTextColumn{Header=header,Width=new DataGridLength(w,DataGridLengthUnitType.Star),
                Binding=new System.Windows.Data.Binding(key){StringFormat=format,TargetNullValue="—"}});
        }
        Column("拍数","Cycle",.65);Column("连续稳定","Stable",.91);Column("最大误差","Worst",1.13,"G5");
        Column("相位","Phase",.64);Column("最大误差通道","Channel",2.35);
        Column("累计步数","Accepted",.95);Column("拒绝步","Rejected",.78);Column("容积差 (m³)","Budget",1.4,"E3");
        table.ItemsSource=audit.Rows;
        void Jump(){
            if(table.SelectedItem is BeatCheck row&&displayed?.Traces.FirstOrDefault(t=>t.Name==row.Channel) is Trace curve){
                Channels.SelectedItem=curve;PreviewVisible(true);window.Close();
            }
        }
        table.SelectionChanged+=(_,_)=>jump.IsEnabled=table.SelectedItem is BeatCheck {Cycle:>1};
        table.SelectedIndex=audit.Rows.Count-1;
        table.Loaded+=(_,_)=>table.ScrollIntoView(audit.Rows[^1]);
        jump.Click+=(_,_)=>Jump();table.MouseDoubleClick+=(_,_)=>Jump();
        table.Resources[SystemColors.InactiveSelectionHighlightBrushKey]=new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(224,239,255));
        table.Resources[SystemColors.InactiveSelectionHighlightTextBrushKey]=Foreground;
        pane.Children.Add(table);window.Content=new Border{Background=System.Windows.Media.Brushes.White,Child=pane};
        return window;
    }
    void ShowAudit(object sender,RoutedEventArgs e){
        if(active==null&&displayed?.Audit is PeriodicAudit audit)AuditWindow(audit).ShowDialog();
    }

    void ClearChart()
    {
        channelsByUnit.Clear();
        displayed=null;
        AuditButton.Visibility=Visibility.Collapsed;
        PreviewVisible(false);ComparePanel.Visibility=Visibility.Collapsed;
        curves.Clear();
        Channels.ItemsSource=Comparison.ItemsSource=null;
        ResultTools.IsEnabled=false;
        ResultSource.Text="拖动端口连线   ·   滚轮缩放   ·   右键拖动画布   ·   F5 运行";
        ResultSource.ToolTip=null;
        ResultSummary.Text="";
        Chart.Plot.Clear();
        Chart.Plot.HideLegend();
        Chart.Plot.XLabel("");
        Chart.Plot.YLabel("");
        Chart.Refresh();
    }

    void DisplayResult(Result result,string folder,bool historical,bool zero=false)
    {
        ClearChart();
        displayed=result;
        lastRun=folder;
        ResultSource.Text=(historical ? "历史结果" : "本次运行")+"   ·   "+result.Status+"   ·   "+Path.GetFileName(folder);
        AuditButton.Visibility=result.Audit==null?Visibility.Collapsed:Visibility.Visible;
        AuditButton.ToolTip=result.Audit?.Summary;
        ResultSource.ToolTip=result.Steps is VariableStep steps?$"{result.Status}\n最大归一化步长误差 {steps.Worst:G5}\n{folder}":folder;
        ResultTools.IsEnabled=active==null;
        ProfileButton.IsEnabled=!zero;
        CompareRun.Visibility=zero?Visibility.Collapsed:Visibility.Visible;
        Channels.ItemsSource=result.Traces;
        var bed=result.Traces.FindIndex(t=>t.Name.EndsWith("_bed_arterial_in",StringComparison.Ordinal));
        Channels.SelectedIndex=Math.Max(0,bed);
        LogPane.Visibility=Visibility.Collapsed;
        PreviewVisible(true);
        FitLater();
    }

    void PlotChannel(object sender,SelectionChangedEventArgs e)
    {
        if (displayed==null || Channels.SelectedItem is not Trace trace) return;
        curves.Clear();
        Channels.ToolTip=trace.Label;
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

    static Trace CgsDisplay(Trace t){
        var (unit,scale)=t.Unit switch{
            "Pa"=>("dyn/cm²",10d),"m³/s"=>("cm³/s",1e6),"m³"=>("cm³",1e6),"m²"=>("cm²",1e4),"m/s"=>("cm/s",100d),_=>(t.Unit,1d)};
        return scale==1?t:new Trace(t.Name,t.X,t.Y.Select(v=>v*scale).ToArray(),unit);
    }
    void ChangeUnits(object sender,RoutedEventArgs e){
        if(Practical==null||Cgs==null)return;
        if(Cgs.IsChecked==true&&Practical.IsChecked==true){
            (sender==Cgs?Practical:Cgs).IsChecked=false;return;
        }
        DrawCurves();
    }

    Trace[] VisibleCurves()
    {
        bool practical=Practical.IsChecked==true;
        return curves.Select(t=>Cgs.IsChecked==true?CgsDisplay(t):Analysis.Display(t,practical)).ToArray();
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
        if(!channelsByUnit.TryGetValue(main.Unit,out var candidates)){
            candidates=displayed.Traces.Where(t=>t.Unit==main.Unit).ToList();
            channelsByUnit[main.Unit]=candidates;
        }
        var options=candidates.Where(t=>!curves.Contains(t)&&Waveforms.Compatible(main,t)).ToList();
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
            line.LegendText=suffix<0 ? trace.Caption : trace.Name[..Math.Min(trace.Name.Length,suffix+25)];
            line.LineWidth=2;
            line.MarkerSize=trace.X.Length>100 ? 0 : 3;
        }
        Chart.Plot.Legend.FontName="Microsoft YaHei UI";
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
