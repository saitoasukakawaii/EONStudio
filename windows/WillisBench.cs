using System.Windows;
using System.Windows.Controls;

namespace EONStudio;

public partial class MainWindow
{
    static Lazy<WillisModels.WillisRow[]> WillisCases=>WillisModels.WillisCases;

    void WillisMenu(object sender,RoutedEventArgs e)
    {
        if(sender is not MenuItem menu || menu.Items.Count!=2)return;
        foreach(var row in WillisCases.Value){
            var item=new MenuItem{Header=row.Title+" · 10 拍",Tag="Willis33/"+row.Id,
                ToolTip="Alastruey 2007 表 2  ·  右、左大脑前动脉，中动脉，后动脉平均流量 (mL/s)\n"+
                    string.Join("    ",row.MeanMlS.Select(v=>v.ToString("F2")))};
            item.Click+=TreeExample;
            menu.Items.Add(item);
        }
    }
}
