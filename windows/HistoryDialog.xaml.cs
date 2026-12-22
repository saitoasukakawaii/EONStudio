using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace EONStudio;

public partial class HistoryDialog : Window
{
    internal bool Restore{get;private set;}
    internal ArchivedRun? Selection => Entries.SelectedItem as ArchivedRun;

    internal HistoryDialog(List<ArchivedRun> runs,bool compare=false)
    {
        InitializeComponent();
        if (compare)
        {
            Heading.Text="选择对比任务 · 仅叠加同名同采样通道";
            RestoreButton.Visibility=Visibility.Collapsed;
            Hint.Text="双击任务，在当前图形上叠加同名、同单位且采样一致的通道。";
            ActionButton.Content="叠加曲线";
        }
        var index=runs.Select(r=>(Run:r,Text:$"{r.Route} {r.Model} {r.Completed:yyyy-MM-dd HH:mm:ss} {r.Status} {r.Id}")).ToList();
        void Search(){
            var terms=Filter.Text.Split(' ',StringSplitOptions.RemoveEmptyEntries);
            var matches=index.Where(x=>terms.All(t=>x.Text.Contains(t,StringComparison.OrdinalIgnoreCase))).Select(x=>x.Run).ToList();
            Entries.ItemsSource=matches;
            RestoreButton.IsEnabled=ActionButton.IsEnabled=matches.Count>0;
            if(matches.Count>0)Entries.SelectedIndex=0;
            CountLabel.Text=$"{matches.Count} / {runs.Count} 条记录";
        }
        Filter.TextChanged+=(_,_)=>Search();
        Loaded+=(_,_)=>Filter.Focus();
        Search();
    }

    void DoubleClick(object sender,MouseButtonEventArgs e)
    {
        if(e.OriginalSource is DependencyObject origin&&ItemsControl.ContainerFromElement(Entries,origin) is DataGridRow)
            OpenSelected(sender,e);
    }

    void RestoreProject(object sender,RoutedEventArgs e)
    {
        if(Selection==null)return;
        Restore=true;DialogResult=true;
    }

    void OpenSelected(object sender,RoutedEventArgs e)
    {
        if (Selection!=null) DialogResult=true;
    }
}
