using System.Windows;
using System.Windows.Threading;

namespace EONStudio;

public partial class ProfileDialog
{
    readonly DispatcherTimer timer=new();

    void ChangeRate(object sender,RoutedEventArgs e)
    {
        if (Rate==null) return;
        int fps=Rate.SelectedIndex switch { 0=>2,2=>10,3=>20,_=>5 };
        timer.Interval=TimeSpan.FromMilliseconds(1000.0/fps);
    }

    void Pause()
    {
        timer.Stop();
        Play.Content="▶  播放";
    }

    void TogglePlay(object sender,RoutedEventArgs e)
    {
        if (timer.IsEnabled) { Pause(); return; }
        if (Frame.Value>=Frame.Maximum) Frame.Value=0;
        Play.Content="Ⅱ  暂停";
        timer.Start();
    }

    void Advance(object? sender,EventArgs e)
    {
        if (Frame.Value<Frame.Maximum) Frame.Value++;
        else if (Loop.IsChecked==true) Frame.Value=0;
        else Pause();
    }

    void OpenWaves(object sender,RoutedEventArgs e)
    {
        Pause();
        if (Vessels.SelectedItem is not Vessel v) return;
        try { new WaveDialog(profiles,v,(int)Cell.Value,SourceLabel.Text) { Owner=this }.ShowDialog(); }
        catch (Exception ex) { MessageBox.Show(this,ex.Message,"无法分析波形"); }
    }
}
