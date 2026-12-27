using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace EONStudio;

public partial class MeasureDialog : Window
{
    readonly bool periodic;
    Trace? trace;
    ScottPlot.Plottables.VerticalLine? markA,markB;

    internal MeasureDialog(Trace[] traces,bool isPeriodic,string caption)
    {
        InitializeComponent();
        periodic=isPeriodic;
        Caption.Text=caption;
        Caption.ToolTip=caption;
        PointA.Maximum=PointB.Maximum=traces[0].X.Length-1;
        PointB.Value=PointB.Maximum;
        Channels.ItemsSource=traces;
        Channels.SelectedIndex=0;
    }

    void Choose(object sender,SelectionChangedEventArgs e)
    {
        if (Channels.SelectedItem is not Trace t) return;
        trace=t;
        Plot.Plot.Clear();
        var line=Plot.Plot.Add.Scatter(t.X,t.Y);
        if(t.Hold)line.ConnectStyle=ScottPlot.ConnectStyle.StepHorizontal;
        line.MarkerSize=t.X.Length>150 ? 0 : 4;
        line.Color=ScottPlot.Color.FromHex("#315E93");
        markA=Plot.Plot.Add.VerticalLine(t.X[(int)PointA.Value]);
        markB=Plot.Plot.Add.VerticalLine(t.X[(int)PointB.Value]);
        markA.Color=ScottPlot.Color.FromHex("#008584");
        markB.Color=ScottPlot.Color.FromHex("#D46425");
        markA.LineWidth=markB.LineWidth=2;
        Plot.Plot.XLabel(periodic ? "Phase [s]" : "Time [s]");
        Plot.Plot.YLabel(t.Unit);
        Plot.Plot.Axes.AutoScale();
        MovePoint(this,e);
    }

    void Reset(object sender,RoutedEventArgs e)
    {
        PointA.Value=0;
        PointB.Value=PointB.Maximum;
        Plot.Plot.Axes.AutoScale();
        Plot.Refresh();
    }

    void MovePoint(object sender,RoutedEventArgs e)
    {
        if (trace is not Trace t || markA==null || markB==null) return;
        int a=(int)PointA.Value,b=(int)PointB.Value;
        var m=Measurement.Read(t,a,b);
        markA.X=t.X[a];
        markB.X=t.X[b];
        ReadA.Text=$"A     {t.X[a]:G8} s    ·    {t.Y[a]:G8} {t.Unit}";
        ReadB.Text=$"B     {t.X[b]:G8} s    ·    {t.Y[b]:G8} {t.Unit}";
        Difference.Text=$"B − A     {m.Dt:G7} s     /     {m.Dy:G7} {t.Unit}        峰峰值   {m.Range:G7} {t.Unit}";
        Statistics.Text=$"{m.Count} 点    ·    均值 {m.Mean:G7}    ·    最小 {t.Y[m.Min]:G7} ({t.X[m.Min]:G6} s)    ·    最大 {t.Y[m.Max]:G7} ({t.X[m.Max]:G6} s)    [{t.Unit}]";
        Plot.Refresh();
    }

    void SaveImage(object sender,RoutedEventArgs e) => ProfileDialog.SaveView(this,"measurement");

    void SaveStats(object sender,RoutedEventArgs e)
    {
        var picker=new Microsoft.Win32.SaveFileDialog { DefaultExt=".csv",Filter="CSV 文件|*.csv",FileName="measurement.csv" };
        if (trace==null || picker.ShowDialog(this)!=true) return;
        try { Measurement.Save(MainWindow.ExportPath(picker.FileName),trace,periodic,(int)PointA.Value,(int)PointB.Value); }
        catch (Exception ex) { MessageBox.Show(this,ex.Message,"无法导出"); }
    }

    internal void Smoke(string folder)
    {
        PointA.Value=1;
        PointB.Value=PointB.Maximum-1;
        if (trace==null || markA?.X!=trace.X[1] || markB?.X!=trace.X[^2] || Statistics.Text.Length==0)
            throw new InvalidDataException("Measurement cursors failed");
        Measurement.Save(Path.Combine(folder,"measurement.csv"),trace,periodic,1,trace.X.Length-2);
        Reset(this,new RoutedEventArgs());
    }
}
