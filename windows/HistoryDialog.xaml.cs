using System.Windows;

namespace EONStudio;

public partial class HistoryDialog : Window
{
    internal ArchivedRun? Selection => Entries.SelectedItem as ArchivedRun;

    internal HistoryDialog(List<ArchivedRun> runs,bool compare=false)
    {
        InitializeComponent();
        if (compare)
        {
            Heading.Text="选择对比任务 · 仅叠加同名同采样通道";
            ActionButton.Content="叠加曲线";
        }
        Entries.ItemsSource=runs;
        Entries.SelectedIndex=0;
        CountLabel.Text=$"共 {runs.Count} 条记录";
    }

    void OpenSelected(object sender,RoutedEventArgs e)
    {
        if (Selection!=null) DialogResult=true;
    }
}
