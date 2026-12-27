using Microsoft.Win32;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace EONStudio;

public partial class MainWindow
{
    Result? displayed;
    bool currentSolution;
    Graph? resultGraph;
    readonly List<Trace> curves=[];
    ScottPlot.IPanel? regulationLegend;
    readonly Dictionary<string,List<Trace>> channelsByUnit=[];
    static string RunsRoot => Path.Combine(Tools.Home,"runs");

    void SetBusy(CancellationTokenSource? job)
    {
        active=job;
        if(job!=null){jobTime.Restart();jobTimer.Start();}
        else{jobTime.Stop();jobTimer.Stop();}
        ShowTime();
        HistoryButton.IsEnabled=job==null;
        FeedbackCompare.IsEnabled=job==null;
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
        bool ports=audit.PortComparison;
        var outcome=audit.FullDuration?(audit.Converged?"末拍波形稳定":"末拍波形尚未稳定"):
            ports?(audit.Converged?"端口波形稳定":"端口波形尚未稳定"):(audit.Converged?"周期已收敛":"达到拍数上限，未收敛");
        var title=new TextBlock{Text=$"{outcome}   ·   第 {audit.Rows.Count} 拍   ·   连续稳定 {audit.Rows[^1].Stable} 拍，要求 {audit.Required} 拍",
            FontSize=18,FontWeight=FontWeights.SemiBold,Foreground=audit.Converged?System.Windows.Media.Brushes.Teal:System.Windows.Media.Brushes.DarkOrange};
        DockPanel.SetDock(title,Dock.Top);pane.Children.Add(title);
        var rule=ports?$"按设定心率分拍。各端口压力、流量和速度相邻两拍的相对 L2 差均 ≤ {PeriodicAudit.PortLimitPercent}% 记为稳定一拍。":
            "相邻两拍在相同相位逐通道比较。最大归一化误差 ≤ 1 记为稳定一拍。容积差单独列出。";
        if(audit.FullDuration||ports&&displayed?.Traces.Any(t=>t.Hold)==true)
            rule+="\n已启用末梢调节。相邻拍波形稳定时，半径仍可能缓慢变化。请另查半径比和跨多次更新的直流阻力。";
        var hint=new TextBlock{Text=rule+"\n"+audit.Summary,
            Margin=new Thickness(0,8,0,16),TextWrapping=TextWrapping.Wrap,LineHeight=21};
        DockPanel.SetDock(hint,Dock.Top);pane.Children.Add(hint);
        var bar=new DockPanel{Margin=new Thickness(0,14,0,0)};
        var jump=new Button{Content="查看所选通道",Style=(Style)FindResource("Primary")};
        DockPanel.SetDock(jump,Dock.Right);bar.Children.Add(jump);
        bar.Children.Add(new TextBlock{Text=ports?"首拍仅作基准。每拍容积残差为各输出区间有符号残差之和。":
            "表中容积差为累计储量变化减外部净流入量。首拍仅作基准。",VerticalAlignment=VerticalAlignment.Center,TextWrapping=TextWrapping.Wrap});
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
        Column("拍数","Cycle",.65);Column("连续稳定","Stable",.91);Column(ports?"最大差 (%)":"最大误差","Worst",1.13,"G5");
        if(!ports)Column("相位","Phase",.64);
        Column("最大误差通道","Channel",2.35);
        Column(ports?"累计区间":"累计步数","Accepted",.95);
        if(!ports)Column("拒绝步","Rejected",.78);
        Column(ports?"每拍容积残差 (m³)":"容积差 (m³)","Budget",1.4,"E3");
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

    void ClearLines()
    {
        if(regulationLegend!=null){Chart.Plot.Remove(regulationLegend);regulationLegend=null;}
        Chart.Plot.Clear();
    }

    void ClearChart()
    {
        channelsByUnit.Clear();
        previews.Clear();
        displayed=null;
        resultGraph=null;
        currentSolution=false;
        AuditButton.Visibility=Visibility.Collapsed;
        FeedbackCompare.Visibility=Visibility.Collapsed;
        PreviewVisible(false);ComparePanel.Visibility=Visibility.Collapsed;
        curves.Clear();
        Channels.ItemsSource=Comparison.ItemsSource=null;
        ResultTools.IsEnabled=false;
        ResultSource.Text="拖动端口连线   ·   滚轮缩放   ·   右键拖动画布   ·   F5 运行";
        ResultSource.ToolTip=null;
        ResultSummary.Text="";
        if(!Chart.Plot.GetPlottables().Any())return;
        ClearLines();
        Chart.Plot.HideLegend();
        Chart.Plot.XLabel("");
        Chart.Plot.YLabel("");
        Chart.Refresh();
    }

    void DisplayResult(Result result,string folder,bool historical,bool zero=false,Graph? source=null)
    {
        bool first=displayed==null;
        var previous=historical?[]:curves.Select(t=>t.Name).ToArray();
        displayed=null;
        channelsByUnit.Clear();
        previews.Clear();
        curves.Clear();
        Channels.ItemsSource=null;
        Comparison.ItemsSource=null;
        if(first||historical)ComparePanel.Visibility=Visibility.Collapsed;
        displayed=result;
        currentSolution=!historical;
        resultGraph=historical?source:graph;
        lastRun=folder;
        ResultSource.Text=(historical ? "历史结果" : "本次运行")+"   ·   "+result.Status+"   ·   "+Path.GetFileName(folder);
        AuditButton.Visibility=result.Audit==null?Visibility.Collapsed:Visibility.Visible;
        FeedbackCompare.Visibility=result.Traces.Any(t=>t.Elapsed&&t.Hold)?Visibility.Visible:Visibility.Collapsed;
        AuditButton.ToolTip=result.Audit?.Summary;
        ResultSource.ToolTip=result.Steps is VariableStep steps?$"{result.Status}\n最大归一化步长误差 {steps.Worst:G5}\n{folder}":folder;
        ResultTools.IsEnabled=active==null;
        ProfileButton.Visibility=zero?Visibility.Collapsed:Visibility.Visible;
        Channels.ItemsSource=result.Traces;
        var bed=result.Traces.FindIndex(t=>t.Name.EndsWith("_bed_arterial_in",StringComparison.Ordinal));
        var selected=previous.Length==0?-1:result.Traces.FindIndex(t=>t.Name==previous[0]);
        Channels.SelectedIndex=selected<0?Math.Max(0,bed):selected;
        if(selected>=0&&previous.Length>1){
            foreach(var name in previous.Skip(1))
                if(result.Traces.Find(t=>t.Name==name) is Trace other&&Waveforms.Compatible(curves[0],other))
                    curves.Add(other);
            if(curves.Count>1)DrawCurves();
        }
        LogPane.Visibility=Visibility.Collapsed;
        PreviewVisible(true);
        if(first)FitLater();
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
            "Pa"=>("dyn/cm²",10d),"m³/s"=>("cm³/s",1e6),"m³"=>("cm³",1e6),"m²"=>("cm²",1e4),"m/s"=>("cm/s",100d),
            "Pa·s/m³"=>("dyn·s/cm⁵",1e-5),_=>(t.Unit,1d)};
        return scale==1?t:t with{Y=t.Y.Select(v=>v*scale).ToArray(),Unit=unit};
    }
    void ChangeUnits(object sender,RoutedEventArgs e){
        if(Practical==null||Cgs==null)return;
        if(Cgs.IsChecked==true&&Practical.IsChecked==true){
            (sender==Cgs?Practical:Cgs).IsChecked=false;return;
        }
        DrawCurves(false);
    }

    Trace ConvertDisplay(Trace t)=>Cgs.IsChecked==true?CgsDisplay(t):Analysis.Display(t,Practical.IsChecked==true);
    Trace[] VisibleCurves()=>curves.Select(ConvertDisplay).ToArray();

    internal FigureData FullResolution(ScottPlot.WPF.WpfPlot chart,FigureData data)
    {
        if(chart!=Chart||displayed==null||curves.Count!=data.Curves.Length)return data;
        var original=VisibleCurves();
        return data with{Curves=data.Curves.Select((c,i)=>c with{
            X=(double[])original[i].X.Clone(),Y=(double[])original[i].Y.Clone()}).ToArray()};
    }

    // Preserve both ends and the time order of all extrema. Never replace solver samples.
    readonly Dictionary<Trace,Trace> previews=new(ReferenceEqualityComparer.Instance);
    Trace Preview(Trace t)
    {
        const int buckets=1024;
        int n=t.Y.Length;
        // A peak envelope can shift the precise beat of a held load change.
        if(n<=4096||t.Hold)return t;
        if(previews.TryGetValue(t,out var hit))return hit;
        double[] x=new double[buckets*2+2],y=new double[x.Length];
        int count=0;
        void Add(int i){x[count]=t.X[i];y[count++]=t.Y[i];}
        Add(0);
        for(int k=0;k<buckets;k++){
            int start=1+(int)((long)k*(n-2)/buckets),end=1+(int)((long)(k+1)*(n-2)/buckets);
            int lo=start,hi=start;
            for(int i=start+1;i<end;i++){
                if(t.Y[i]<t.Y[lo])lo=i;
                if(t.Y[i]>t.Y[hi])hi=i;
            }
            Add(Math.Min(lo,hi));
            if(lo!=hi)Add(Math.Max(lo,hi));
        }
        Add(n-1);
        var thin=t with{X=count==x.Length?x:x[..count],Y=count==y.Length?y:y[..count]};
        if(!t.Name.Contains(" @ ",StringComparison.Ordinal)){
            if(previews.Count==32)previews.Remove(previews.Keys.First());
            previews.Add(t,thin);
        }
        return thin;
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

    void DrawCurves(bool updateChoices=true)
    {
        if (displayed==null || curves.Count==0) return;
        var main=curves[0];
        if(updateChoices){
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
        }
        ClearLines();
        Trace[] visible;
        try { visible=curves.Select(t=>ConvertDisplay(Preview(t))).ToArray(); }
        catch (InvalidDataException ex) { ResultSummary.Text=ex.Message; Chart.Refresh(); return; }
        main=visible[0];
        foreach (var trace in visible)
        {
            var line=Chart.Plot.Add.Scatter(trace.X,trace.Y);
            if(trace.Hold)line.ConnectStyle=ScottPlot.ConnectStyle.StepHorizontal;
            int suffix=trace.Name.IndexOf(" @ ",StringComparison.Ordinal);
            line.LegendText=suffix<0 ? trace.Caption : (trace.BedLabel??trace.Name[..suffix])+trace.Name[suffix..Math.Min(trace.Name.Length,suffix+25)];
            line.LineWidth=2;
            line.MarkerSize=trace.X.Length>100 ? 0 : 3;
        }
        Chart.Plot.Legend.FontName="Microsoft YaHei UI";
        if (curves.Count>1 && visible.Any(t=>t.Hold))
            regulationLegend=Chart.Plot.ShowLegend(ScottPlot.Edge.Right);
        else if (curves.Count>1) Chart.Plot.ShowLegend();
        else Chart.Plot.HideLegend();
        Chart.Plot.XLabel(displayed.Periodic&&!main.Elapsed ? "Phase [s]" : "Time [s]");
        Chart.Plot.YLabel(main.Unit);
        Chart.Plot.Axes.AutoScale();
        Chart.Refresh();
        ResultSummary.Text=$"{curves.Count} 条曲线   ·   每条 {curves[0].X.Length:N0} 点{(main.X.Length<curves[0].X.Length?"（极值预览）":"")}   ·   主曲线范围 {main.Y.Min():G6} 至 {main.Y.Max():G6} {main.Unit}";
        if (visible.Length>1)
        {
            // Each preview can use different extrema indices. Compare aligned raw samples.
            var a=curves[0].Y;var b=curves[^1].Y;
            double delta=0;
            for(int i=0;i<a.Length;i++)delta=Math.Max(delta,Math.Abs(a[i]-b[i]));
            delta*=ConvertDisplay(curves[0] with{X=[0],Y=[1]}).Y[0];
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
            var restore=dialog.Restore;
            var (result,copy)=await Task.Run(()=>{
                var replay=RunArchive.Replay(run,job.Token);
                Graph? snapshot=null;
                if(!compare){
                    try{snapshot=RunArchive.Snapshot(run);}
                    catch(Exception ex) when(!restore&&ex is InvalidDataException or IOException or System.Text.Json.JsonException){}
                }
                return (replay,snapshot);
            },job.Token);
            job.Token.ThrowIfCancellationRequested();
            if (compare) { CompareWith(result,run.Id); return; }
            if(restore&&copy!=null){
                if(!Discard())return;
                LoadGraph(copy,null,true);
                ScheduleDraft();
            }
            DisplayResult(result,run.Folder,true,run.Route!="0D–1D",copy);
            Message(!restore?"已打开历史曲线，当前工程保持不变":"已恢复求解时的工程副本，按 Ctrl+S 另存");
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
            var dialog=new MeasureDialog(VisibleCurves(),displayed.Periodic&&!curves[0].Elapsed,ResultSource.Text) { Owner=this };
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
            bool periodic=displayed.Periodic&&!curves[0].Elapsed;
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
