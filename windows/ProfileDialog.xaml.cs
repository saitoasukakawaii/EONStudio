using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace EONStudio;

public partial class ProfileDialog : Window
{
    readonly Profiles profiles;
    string[] units=[];
    Trace? slice;

    internal ProfileDialog(Profiles source,string caption,bool practical)
    {
        profiles=source;
        layout=Topology.Layout(profiles.Vessels);
        InitializeComponent();
        timer.Tick+=Advance;
        Closed+=(_,_)=>Pause();
        Deactivated+=(_,_)=>Pause();
        ChangeRate(this,new RoutedEventArgs());
        InitRamp();
        SourceLabel.Text=caption;
        SourceLabel.ToolTip=caption;
        Practical.IsChecked=practical;
        Frame.Maximum=source.Times.Length-1;
        Frame.Value=Frame.Maximum;
        Vessels.ItemsSource=source.Vessels;
        Vessels.SelectedIndex=0;
    }

    void SelectVessel(object sender,SelectionChangedEventArgs e)
    {
        if (Vessels.SelectedItem is not Vessel v) return;
        string? previous=Quantity.SelectedIndex<0 ? null : units[Quantity.SelectedIndex];
        slice=null;
        Quantity.SelectedIndex=-1;
        Cell.Maximum=v.Count-1;
        Cell.Value=(v.Count-1)/2;
        units=profiles.Units(v).ToArray();
        Waves.IsEnabled=units.Contains("Pa");
        Quantity.ItemsSource=units.Select(u=>u switch {"Pa"=>"压力","m³/s"=>"流量",_=>"横截面积"}).ToArray();
        Quantity.SelectedIndex=Math.Max(0,Array.IndexOf(units,previous));
    }

    void Previous(object sender,RoutedEventArgs e) => Frame.Value=Math.Max(0,Frame.Value-1);
    void Next(object sender,RoutedEventArgs e) => Frame.Value=Math.Min(Frame.Maximum,Frame.Value+1);

    void Redraw(object sender,RoutedEventArgs e)
    {
        if (Vessels?.SelectedItem is not Vessel v || Quantity?.SelectedIndex is not int q || q<0) return;
        int i=(int)Frame.Value;
        bool practical=Practical.IsChecked==true;
        Stamp.Text=(profiles.Periodic ? "末拍相位" : "时刻")+$"  {profiles.Times[i]:G8} s   ·   {i+1}/{profiles.Times.Length}";
        Plot.Plot.Clear();
        try { slice=profiles.Slice(v,units[q],i,practical); }
        catch (InvalidDataException ex) { slice=null; Summary.Text=ex.Message; Plot.Refresh(); return; }
        DrawField(v,units[q],i,practical);
        var line=Plot.Plot.Add.Scatter(slice.X,slice.Y);
        line.MarkerSize=v.Count>150 ? 0 : 4;
        Plot.Plot.XLabel(practical ? "Distance [mm]" : "Distance [m]");
        Plot.Plot.YLabel(slice.Unit);
        probeMark=Plot.Plot.Add.VerticalLine(slice.X[(int)Cell.Value]);
        probeMark.Color=ScottPlot.Color.FromHex("#00796F");
        Plot.Plot.Axes.AutoScale();
        Plot.Refresh();
        Summary.Text=$"自血管起点沿轴向   ·   {v.Count} 个单元中心   ·   {slice.Y.Min():G6} 至 {slice.Y.Max():G6} {slice.Unit}";
    }

    void ExportSlice(object sender,RoutedEventArgs e)
    {
        if (slice==null) return;
        Pause();
        var picker=new Microsoft.Win32.SaveFileDialog { DefaultExt=".csv",Filter="CSV 文件|*.csv",FileName="profile.csv" };
        if (picker.ShowDialog(this)!=true) return;
        try
        {
            Waveforms.ExportTable(MainWindow.ExportPath(picker.FileName),Practical.IsChecked==true ? "x_mm":"x_m",[slice],default);
            Summary.Text="已导出当前帧   "+picker.FileName;
        }
        catch (Exception ex) { MessageBox.Show(this,ex.Message,"无法导出"); }
    }

    internal async Task Smoke(string folder)
    {
        if (slice?.Unit!="mmHg" || Plot.Plot.GetPlottables().Count()!=2 || Quantity.Items.Count!=3)
            throw new InvalidDataException("Initial vessel profile failed");
        foreach (var (index,key) in new[]{(0,"p"),(1,"q"),(2,"a")})
        {
            Quantity.SelectedIndex=index;
            Waveforms.ExportTable(Path.Combine(folder,"profile-"+key+".csv"),"x_mm",[slice!],default);
            InspectSmoke(folder,key);
        }
        Frame.Value=0;
        Practical.IsChecked=false;
        if (slice?.Unit!="m²" || slice.Y.Length!=20 || slice.X[0]!=.0025)
            throw new InvalidDataException("Vessel navigation failed");
        View.SelectedIndex=2;
        Rate.SelectedIndex=3;
        TogglePlay(this,new RoutedEventArgs());
        for (int i=0;i<50 && Frame.Value==0;i++) await Task.Delay(20);
        if (Frame.Value==0) throw new InvalidDataException("Frame timer did not advance");
        Frame.Value=Frame.Maximum;
        Advance(this,EventArgs.Empty);
        if (timer.IsEnabled) throw new InvalidDataException("Playback ran past final frame");
        Loop.IsChecked=true;
        TogglePlay(this,new RoutedEventArgs());
        Frame.Value=Frame.Maximum;
        Advance(this,EventArgs.Empty);
        Pause();
        if (Frame.Value!=0 || timer.IsEnabled) throw new InvalidDataException("Loop/reset failed");
        var wave=new WaveDialog(profiles,profiles.Vessels.Single(),7,SourceLabel.Text) { Owner=this };
        wave.Show();
        wave.Smoke(folder);
        wave.Close();
    }
}
