using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace EONStudio;

public partial class MainWindow
{
    string recentPath=Path.Combine(Tools.Home,"recent-projects.json");
    string[] RecentProjects()
    {
        try{
            var info=new FileInfo(recentPath);
            if(info.Exists && info.Length<128*1024)
                return (JsonSerializer.Deserialize<string[]>(File.ReadAllBytes(info.FullName))??[])
                    .Where(p=>!string.IsNullOrWhiteSpace(p)&&Path.IsPathFullyQualified(p)&&
                        p.EndsWith(".eon",StringComparison.OrdinalIgnoreCase)).Take(8).ToArray();
        }catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or JsonException){}
        return [];
    }
    void Remember(string? path)
    {
        try{
            var items=path==null?[]:RecentProjects().Prepend(path).Distinct(StringComparer.OrdinalIgnoreCase).Take(8).ToArray();
            Directory.CreateDirectory(Path.GetDirectoryName(recentPath)!);
            File.WriteAllBytes(recentPath,JsonSerializer.SerializeToUtf8Bytes(items));
        }catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){Message("未能保存最近工程列表  "+ex.Message);}
    }
    void PopulateRecent()
    {
        RecentFiles.Items.Clear();
        foreach(var path in RecentProjects()){
            var item=new MenuItem{Header=new TextBlock{Text=Path.GetFileName(path)+"    "+Path.GetDirectoryName(path),
                MaxWidth=470,TextTrimming=TextTrimming.CharacterEllipsis},ToolTip=path};
            item.Click+=(_,_)=>ReadFile(path,false);
            RecentFiles.Items.Add(item);
        }
        if(RecentFiles.Items.Count==0)RecentFiles.Items.Add(new MenuItem{Header="还没有打开或保存的工程",IsEnabled=false});
        else{
            RecentFiles.Items.Add(new Separator());
            var clear=new MenuItem{Header="清空列表（保留文件）"};
            clear.Click+=(_,_)=>Remember(null);
            RecentFiles.Items.Add(clear);
        }
    }

    readonly Stopwatch jobTime=new();
    readonly DispatcherTimer jobTimer=new(){Interval=TimeSpan.FromSeconds(1)};
    void ShowTime()=>Elapsed.Text=$"{(active==null?"用时":active.IsCancellationRequested?"正在取消":"已用时")}  {jobTime.Elapsed.TotalSeconds:F1} 秒";

    sealed record Destination(string Text,Action Jump);
    void Choose(string title,string hint,List<Destination> choices)
    {
        if(choices.Count==0){Message("当前没有可选择的项目");return;}
        var dialog=new Window{Title=title,Owner=this,Width=570,Height=465,MinHeight=290,MinWidth=410,
            WindowStartupLocation=WindowStartupLocation.CenterOwner,ShowInTaskbar=false,FontFamily=FontFamily,
            Resources=new ResourceDictionary{Source=new Uri("NativeTheme.xaml",UriKind.Relative)},Background=Brushes.White};
        var dock=new DockPanel{Background=Brushes.White};
        var prompt=new TextBlock{Text=hint,Margin=new Thickness(0,0,0,10),FontSize=14,FontWeight=FontWeights.SemiBold};
        var query=new TextBox{Padding=new Thickness(9,6,9,6),Margin=new Thickness(0,0,0,10)};
        var list=new ListBox{DisplayMemberPath="Text",FontSize=14,BorderBrush=(Brush)FindResource("Line")};
        list.Resources[SystemColors.InactiveSelectionHighlightBrushKey]=new SolidColorBrush(Color.FromRgb(226,238,255));
        list.Resources[SystemColors.InactiveSelectionHighlightTextBrushKey]=(Brush)FindResource("Brand");
        VirtualizingPanel.SetVirtualizationMode(list,VirtualizationMode.Recycling);
        var bar=new DockPanel{Margin=new Thickness(0,12,0,0)};
        var enter=new Button{Content="打开",IsDefault=true,Style=(Style)FindResource("Primary"),MinWidth=84};
        var count=new TextBlock{VerticalAlignment=VerticalAlignment.Center};
        DockPanel.SetDock(enter,Dock.Right);bar.Children.Add(enter);bar.Children.Add(count);
        DockPanel.SetDock(prompt,Dock.Top);DockPanel.SetDock(query,Dock.Top);DockPanel.SetDock(bar,Dock.Bottom);
        dock.Children.Add(prompt);dock.Children.Add(query);dock.Children.Add(bar);dock.Children.Add(list);
        dialog.Content=new Border{Child=dock,Padding=new Thickness(20),Background=Brushes.White};
        void Filter(){
            var words=query.Text.Split(' ',StringSplitOptions.RemoveEmptyEntries);
            var matches=choices.Where(c=>words.All(w=>c.Text.Contains(w,StringComparison.OrdinalIgnoreCase))).ToList();
            list.ItemsSource=matches;
            enter.IsEnabled=matches.Count>0;
            if(enter.IsEnabled){list.SelectedIndex=0;list.ScrollIntoView(matches[0]);}
            count.Text=matches.Count==0?"没有匹配项，试试其他关键词":$"{matches.Count} 项    ↑ ↓ 选择    Enter 打开    Esc 关闭";
        }
        Filter();
        query.TextChanged+=(_,_)=>Filter();
        dialog.Loaded+=(_,_)=>query.Focus();
        dialog.PreviewKeyDown+=(_,e)=>{
            if(e.Key==Key.Escape){dialog.Close();e.Handled=true;}
            else if(e.Key==Key.Enter&&enter.IsEnabled){dialog.DialogResult=true;e.Handled=true;}
            else if(e.Key is Key.Down or Key.Up&&list.Items.Count>0){
                list.SelectedIndex=Math.Clamp(list.SelectedIndex+(e.Key==Key.Down?1:-1),0,list.Items.Count-1);
                list.ScrollIntoView(list.SelectedItem);e.Handled=true;
            }
        };
        enter.Click+=(_,_)=>dialog.DialogResult=true;
        list.MouseDoubleClick+=(_,e)=>{
            if(e.OriginalSource is DependencyObject origin&&ItemsControl.ContainerFromElement(list,origin) is ListBoxItem)
                dialog.DialogResult=true;
        };
        if(dialog.ShowDialog()==true&&list.SelectedItem is Destination choice)choice.Jump();
    }

    void LocateNode(object sender,RoutedEventArgs e)
    {
        if(active!=null)return;
        if(invalidField){Message("请先修正红色输入框",true);return;}
        List<Destination> items=[];
        foreach(var b in graph.Nodes){
            void Jump(){
                Tree.SelectedItem=b;Tree.ScrollIntoView(b);
                Editor.BringIntoView(new Rect(b.Location,new Size(b.Width,b.Height)));
            }
            string name=b.Label+"    "+(b.IsTree?b.TreeTitle:b.Icon.Title);
            items.Add(new(name,Jump));
            if(b.IsTree)foreach(var port in TreeModel.Ports(TreeModel.Vessels(b.Parameters)))
                items.Add(new($"{name}    ·    {port}",()=>{Jump();OpenTree(b,port.Name);}));
        }
        Choose("定位模块","输入模块名称、编号或端口，选择端口可直接编辑边界",items);
    }

    void LocateChannel(object sender,RoutedEventArgs e)
    {
        if(active!=null)return;
        if(displayed==null){Message("先运行工程或按 Ctrl+H 打开历史结果");return;}
        string Label(Trace t)=>t.Unit switch{"Pa"=>"压力 mmHg","m³/s"=>"流量 mL/s","m/s"=>"速度","m²"=>"面积","m³"=>"容积",
            "Pa·s/m³"=>"末梢阻力","1" or "次"=>"末梢调节",_=>""};
        Choose("查找通道","输入通道名、物理量或单位，多个关键词用空格隔开",
            displayed.Traces.Select(t=>new Destination((t.Caption==t.Name?"":t.Caption+"    ")+t.Label+"    "+Label(t),
                ()=>{Channels.SelectedItem=t;PreviewVisible(true);})).ToList());
    }
}
