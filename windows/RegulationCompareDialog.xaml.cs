using Microsoft.Win32;
using ScottPlot.WPF;
using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace EONStudio;

public partial class RegulationCompareDialog:Window
{
    readonly RegulationComparison study;
    internal RegulationCompareDialog(Window owner,RegulationComparison data){
        InitializeComponent();
        Owner=owner;study=data;
        Width=Math.Min(Width,SystemParameters.WorkArea.Width-24);
        Height=Math.Min(Height,SystemParameters.WorkArea.Height-40);
        Meta.Text=$"同一工程与初始状态    ·    {data.Count} 拍    ·    T = {data.Period:G6} s    ·    共更新 {data.Updates} 次阻抗";
        LastTitle.Text=$"第 {data.Count} 拍波形";
        Balance.Text=$"累计容积收支误差峰值    关闭 {data.ControlBudget:G4} mL    /    开启 {data.ActiveBudget:G4} mL"+
            (data.Periodic?"    ·    取各拍末端":"    ·    取所有已接受的耦合步");
        Source.Text=$"开启任务   {data.ActiveId}     /     关闭任务   {data.ControlId}";
        Source.ToolTip=Source.Text;
        Signals.ItemsSource=data.Rows;
        Signals.SelectedIndex=0;
    }
    void SelectSignal(object sender,SelectionChangedEventArgs e){
        if(Signals.SelectedItem is not RegulationComparison.Row r)return;
        Metric.Text=r.Metric;
        Method.Text=r.Method switch{
            "native_0d_flux"=>"瓣膜流量用 0D 子步的净通过量计算。上图显示采样波形。",
            "native_0d_trapezoid"=>"均值按全部已接受的 0D 子步做梯形积分。上图显示采样波形。",
            "sampled_0d_trapezoid"=>"均值按输出采样点做梯形积分。加大输出间隔可能遗漏峰值。",
            _=>"出口压力按步长加权，净流量按带符号的交换体积除以心动周期计算。正方向为流入末梢。"};
        if(r.Unit=="mL/s")Method.Text+=$"\n末拍净量  {r.Control*study.Period:F3} → {r.Active*study.Period:F3} mL"+
            $"    ·    {r.Control*.06:F3} → {r.Active*.06:F3} L/min";
        if(study.Updates==0)Method.Text+=" 本次没有切换阻抗，请检查时长、增益和半径阈值。";
        Draw(Last,r.Off.Seconds,r.Off.Values,r.On.Seconds,r.On.Values,"相位 (s)",r.Unit);
        var beats=Enumerable.Range(1,study.Count).Select(k=>(double)k).ToArray();
        Draw(Trend,beats,r.Off.Means,beats,r.On.Means,"心拍",r.Unit);
    }

    static void Draw(WpfPlot view,double[] x0,double[] y0,double[] x1,double[] y1,string axis,string unit){
        var plot=view.Plot;plot.Clear();
        var ink=ScottPlot.Color.FromHex("#435B78");
        plot.Axes.Color(ink);
        plot.Grid.MajorLineColor=ink.WithOpacity(.12);
        plot.Grid.MinorLineColor=ink.WithOpacity(.04);
        plot.XLabel(axis);plot.YLabel(unit);
        foreach(var label in new[]{plot.Axes.Left.Label,plot.Axes.Bottom.Label,plot.Axes.Left.TickLabelStyle,plot.Axes.Bottom.TickLabelStyle}){
            label.FontName="Microsoft YaHei UI";label.FontSize=12;label.ForeColor=ink;
        }
        void Add(double[] x,double[] y,string color,float width){
            var line=plot.Add.Scatter(x,y);
            line.Color=ScottPlot.Color.FromHex(color);line.LineWidth=width;line.MarkerSize=x.Length>60?0:4;
        }
        Add(x0,y0,"#7B8CA8",2);Add(x1,y1,"#008779",2.3f);
        plot.Axes.AutoScale();view.Refresh();
    }
    void SaveTable(object sender,RoutedEventArgs e){
        var picker=new SaveFileDialog{FileName="末梢调节逐拍对照.csv",Filter="CSV (*.csv)|*.csv"};
        if(picker.ShowDialog(this)!=true)return;
        try{study.Export(picker.FileName);}
        catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){
            MessageBox.Show(this,ex.Message,Title,MessageBoxButton.OK,MessageBoxImage.Warning);
        }
    }
}

public partial class MainWindow
{
    async void CompareFeedback(object sender,RoutedEventArgs e){
        if(active!=null||lastRun is not string folder||displayed==null)return;
        using var job=new CancellationTokenSource();
        SetBusy(job);
        try{
            var dir=Path.Combine(RunsRoot,DateTime.Now.ToString("yyyyMMdd-HHmmss")+"-control-"+Guid.NewGuid().ToString("N"));
            Message("正在从原始快照生成关闭调节的对照任务…");
            var tools=Tools.Load();
            void Report(bool error,string line)=>Dispatcher.InvokeAsync(()=>Message(line,error));
            var study=await Task.Run(()=>RunControl(tools,folder,dir,Report,job.Token),job.Token);
            job.Token.ThrowIfCancellationRequested();
            Message("关闭调节的对照结果已保存至运行历史   "+dir);
            SetBusy(null);
            new RegulationCompareDialog(this,study).ShowDialog();
        }catch(OperationCanceledException){Message("调节对照已取消");}
        catch(Exception ex){Message(ex.Message,true);}
        finally{if(active==job)SetBusy(null);}
    }

    internal static async Task<RegulationComparison> RunControl(Tools tools,string original,string target,
                                                               Action<bool,string> report,CancellationToken token){
        // Always recover the verified editor snapshot. The user may have
        // changed the live canvas after the displayed result was produced.
        var run=RunArchive.Describe(original);
        var on=RunArchive.Replay(run,token);
        var offPlan=MixedDrivers.MatchedControl(RunArchive.Snapshot(run));
        var off=await Runner.Run(tools,offPlan,target,false,report,token).ConfigureAwait(false)
            ??throw new InvalidDataException("缺少关闭调节的运行结果");
        token.ThrowIfCancellationRequested();
        return RegulationComparison.Create(target,off,original,on,token);
    }
}
