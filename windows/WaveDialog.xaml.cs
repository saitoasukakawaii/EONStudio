using System.Globalization;
using System.IO;
using System.Windows;

namespace EONStudio;

public partial class WaveDialog : Window
{
    readonly Profiles profiles;
    readonly Vessel vessel;
    readonly int cell;
    readonly WaveSignal signal;
    bool ready;
    Transit? transit;
    WaveSeries? waves;
    string method="";
    internal WaveDialog(Profiles source,Vessel v,int index,string caption)
    {
        profiles=source;
        vessel=v;
        cell=index;
        signal=profiles.Signal(v,index);
        signal.Validate();
        InitializeComponent();
        Heading.Text=$"{v.Label}    ·    单元 {cell}    ·    x = {v.X[cell]*1000:G7} mm";
        Caption.Text=caption;
        Caption.ToolTip=caption;
        Near.ItemsSource=Far.ItemsSource=Enumerable.Range(0,v.Count).ToArray();
        Near.SelectedIndex=(int)(.15*v.Count);
        Far.SelectedIndex=Math.Max(Near.SelectedIndex+1,(int)(.35*v.Count));
        Mode.SelectedIndex=0;
        Quantity.SelectedIndex=0;
        ready=true;
        RefreshData(this,new RoutedEventArgs());
        if (waves==null) Quantity.SelectedIndex=3;
    }

    void RefreshData(object sender,RoutedEventArgs e)
    {
        if (!ready) return;
        Manual.IsEnabled=Mode.SelectedIndex==2;
        waves=null;
        transit=null;
        Save.IsEnabled=false;
        try
        {
            transit=profiles.TransitAt(vessel,Near.SelectedIndex,Far.SelectedIndex);
            Trip.Text=$"两点 PWV   {transit.Speed:G6} m/s     ·     间距 {1000*transit.Distance:G6} mm     ·     足点 {1000*transit.Near:G6} → {1000*transit.Far:G6} ms     ·     时延 {1000*transit.Delay:G6} ms";
        }
        catch (InvalidDataException ex) { Trip.Text="两点 PWV 未估计    ·    "+ex.Message; }
        try
        {
            double c;
            string source;
            switch (Mode.SelectedIndex)
            {
                case 0:
                    var fit=signal.Local();
                    c=fit.Speed;
                    method="PA_fit";
                    source=$"局部 P–A 拟合    R² = {fit.R2:F5}";
                    break;
                case 1:
                    if (transit==null) throw new InvalidDataException("当前测点不能提供分离波速");
                    c=transit.Speed;
                    method="foot_to_foot";
                    source="两点区段估计";
                    break;
                default:
                    if (!double.TryParse(Manual.Text,NumberStyles.Float,CultureInfo.InvariantCulture,out c) || !double.IsFinite(c) || c<=0)
                        throw new InvalidDataException("请输入大于 0 的波速（m/s）");
                    method="manual";
                    source="手动指定";
                    break;
            }
            waves=signal.Split(c);
            Speed.Text=$"分离波速   {c:G6} m/s     ·     {source}     ·     ρ = {signal.Density:G7} kg/m³";
            Save.IsEnabled=true;
        }
        catch (InvalidDataException ex) { Speed.Text="未分离    ·    "+ex.Message; }
        PlotData(this,e);
    }

    void PlotData(object sender,RoutedEventArgs e)
    {
        if (!ready) return;
        var plot=Plot.Plot;
        plot.Clear();
        plot.HideLegend();
        KeyBar.Visibility=Visibility.Visible;
        TotalKey.Visibility=Quantity.SelectedIndex==3 ? Visibility.Collapsed : Visibility.Visible;
        TotalKey.Text=Quantity.SelectedIndex==2 ? "━━  净波强度" : "━━  总变化";
        ForwardKey.Text=Quantity.SelectedIndex==3 ? $"━━  近端 · 单元 {Near.SelectedIndex}" : "━━  前向波";
        BackwardKey.Text=Quantity.SelectedIndex==3 ? $"━━  远端 · 单元 {Far.SelectedIndex}" : "━━  后向波";
        plot.XLabel(profiles.Periodic ? "Phase [s]" : "Time [s]");
        plot.YLabel("");
        Summary.Text="";
        Note.Text="";
        var t=signal.Time;
        void Add(double[] x,double[] y,string label,string hex)
        {
            var line=plot.Add.Scatter(x,y);
            line.LegendText=label;
            line.Color=ScottPlot.Color.FromHex(hex);
            line.MarkerSize=x.Length>100 ? 0 : 3;
            line.LineWidth=2;
        }
        const string total="#244A80",forward="#008574",backward="#D65B2D";
        if (Quantity.SelectedIndex==3)
        {
            var a=profiles.Probe(vessel,"Pa",Near.SelectedIndex,true);
            var b=profiles.Probe(vessel,"Pa",Far.SelectedIndex,true);
            Add(t,a.Y,"Near",forward);
            Add(t,b.Y,"Far",backward);
            plot.YLabel("Pressure [mmHg]");
            if (transit!=null)
            {
                plot.Add.VerticalLine(transit.Near).Color=ScottPlot.Color.FromHex(forward);
                plot.Add.VerticalLine(transit.Far).Color=ScottPlot.Color.FromHex(backward);
            }
            Summary.Text=$"近端 x = {vessel.X[Near.SelectedIndex]*1000:G7} mm     ·     远端 x = {vessel.X[Far.SelectedIndex]*1000:G7} mm";
            Note.Text="按最大上升斜率与此前最低压力基线的交点估计足点。请核对两处是否属于同一波前，未跨周期拼接。";
        }
        else if (waves is WaveSeries s)
        {
            if (Quantity.SelectedIndex==2)
            {
                var middle=Enumerable.Range(1,t.Length-1).Select(i=>t[i-1]+.5*(t[i]-t[i-1])).ToArray();
                Add(middle,s.Net,"Net",total);
                Add(middle,s.Forward,"Forward",forward);
                Add(middle,s.Backward,"Backward",backward);
                plot.YLabel("dI [W/m²]");
                Summary.Text=$"前向峰值   {s.Forward.Max():G6} W/m²     ·     后向谷值   {s.Backward.Min():G6} W/m²";
                Note.Text="dI = ΔP × ΔU，绘于相邻采样区间中点。未平滑或除以时间步长的平方，比较时应保持采样间隔一致。";
            }
            else
            {
                bool pressure=Quantity.SelectedIndex==0;
                var y=pressure ? signal.Pressure : s.U;
                double scale=pressure ? 133.322387415 : 1;
                Add(t,y.Select(x=>(x-y[0])/scale).ToArray(),"Total",total);
                Add(t,(pressure ? s.Pf:s.Uf).Select(x=>x/scale).ToArray(),"Forward",forward);
                Add(t,(pressure ? s.Pb:s.Ub).Select(x=>x/scale).ToArray(),"Backward",backward);
                plot.YLabel(pressure ? "Pressure change [mmHg]" : "Velocity change [m/s]");
                Summary.Text=$"首帧参考    P = {signal.Pressure[0]/133.322387415:G7} mmHg    ·    U = {s.U[0]:G7} m/s    ·    {t.Length} 个采样点";
                Note.Text="按同一单元的 U = Q/A 与压力增量分离，前、后向曲线以首帧为零。局部拟合使用整个窗口的线性近似，两点 PWV 表示区段平均。";
            }
        }
        else
        {
            KeyBar.Visibility=Visibility.Collapsed;
            Note.Text="当前无法进行分离。可查看两点压力，或核对后手动指定波速。";
            Plot.Refresh();
            return;
        }
        plot.Axes.AutoScale();
        Plot.Refresh();
    }

    void Picture(object sender,RoutedEventArgs e) => ProfileDialog.SaveView(this,"waves");

    void Write(string path) => waves!.Export(path,vessel,cell,profiles.Periodic,method,Near.SelectedIndex,Far.SelectedIndex,transit);

    void Export(object sender,RoutedEventArgs e)
    {
        var picker=new Microsoft.Win32.SaveFileDialog { DefaultExt=".csv",Filter="CSV 文件|*.csv",FileName="waves.csv" };
        if (waves==null || picker.ShowDialog(this)!=true) return;
        try { Write(MainWindow.ExportPath(picker.FileName)); }
        catch (Exception ex) { MessageBox.Show(this,ex.Message,"无法导出"); }
    }

    internal void Smoke(string folder)
    {
        if (profiles.Periodic)
        {
            if (transit!=null || Save.IsEnabled) throw new InvalidDataException("Unresolved pressure accepted");
            Mode.SelectedIndex=2;
            Manual.Text="6";
        }
        else
        {
            if (transit==null || waves==null) throw new InvalidDataException("Missing transient PWV or separation");
            Mode.SelectedIndex=1;
            if (waves?.Speed!=transit.Speed) throw new InvalidDataException("PWV choice ignored");
            Mode.SelectedIndex=0;
        }
        if (waves==null || !Save.IsEnabled) throw new InvalidDataException("Wave separation disabled");
        Write(Path.Combine(folder,"waves.csv"));
        foreach (int view in new[]{0,1,2,3})
        {
            Quantity.SelectedIndex=view;
            if (KeyBar.Visibility!=Visibility.Visible || string.IsNullOrEmpty(ForwardKey.Text) ||
                (TotalKey.Visibility==Visibility.Collapsed)!=(view==3))
                throw new InvalidDataException("Wave legend is missing or inconsistent");
            if (!Plot.Plot.GetPlottables().Any()) throw new InvalidDataException("Missing wave plot");
            if (!profiles.Periodic && view!=1)
                ProfileDialog.Capture((FrameworkElement)Content,Path.Combine(folder,$"wave-{view}.png"));
        }
        Mode.SelectedIndex=2;
        Manual.Text="0";
        if (Save.IsEnabled || waves!=null) throw new InvalidDataException("Invalid manual speed kept old data");
    }
}
