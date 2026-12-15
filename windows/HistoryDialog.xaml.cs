using System.Windows;

namespace EONStudio;

public partial class HistoryDialog : Window
{
    internal ArchivedRun? Selection => Entries.SelectedItem as ArchivedRun;

    internal HistoryDialog(List<ArchivedRun> runs)
    {
        InitializeComponent();
        Entries.ItemsSource=runs;
        Entries.SelectedIndex=0;
        CountLabel.Text=$"共 {runs.Count} 条记录";
    }

    void OpenSelected(object sender,RoutedEventArgs e)
    {
        if (Selection!=null) DialogResult=true;
    }
}
