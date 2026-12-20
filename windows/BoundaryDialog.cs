using Microsoft.Win32;
using ScottPlot.WPF;
using System.IO;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace EONStudio;

internal sealed partial class BoundaryDialog:Window
{
    readonly TextBox scalar=new(),csv=new(){AcceptsReturn=true,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
        HorizontalScrollBarVisibility=ScrollBarVisibility.Auto,FontFamily=new FontFamily("Consolas"),FontSize=14,
        VerticalContentAlignment=VerticalAlignment.Top,MinHeight=115};
    readonly TextBlock status=new(){TextWrapping=TextWrapping.Wrap,VerticalAlignment=VerticalAlignment.Center};
    readonly ComboBox mode=new(){ItemsSource=new[]{"恒定值","周期波形"}},unit=new(),method=new(),
        order=new(){ItemsSource=Enumerable.Range(1,32)};
    readonly WpfPlot plot=new();
    readonly StackPanel options=new();
    readonly Button apply=new(){Content="应用边界",IsDefault=true};
    readonly DispatcherTimer delay=new(){Interval=TimeSpan.FromMilliseconds(270)};
    readonly double period;
    readonly string kind;
    readonly bool tree;
    readonly CheckBox repeat=new(){Content="重复波形至计算结束",Margin=new Thickness(4,8,0,2)};
    string previous;
    public JsonObject? Result {get;private set;}

    internal BoundaryDialog(Window owner,Block block,double period,bool tree=false)
    {
        kind=block.Kind;this.period=period;this.tree=tree;
        var initial=BoundarySignal.Read(kind,block.Parameters);
        Owner=owner;Title=$"{block.Icon.Title}   ·   {block.Id}";
        Width=920;Height=620;MinWidth=770;MinHeight=520;
        FontFamily=new FontFamily("Microsoft YaHei UI");FontSize=13;
        WindowStartupLocation=WindowStartupLocation.CenterOwner;
        Resources=new ResourceDictionary{Source=new Uri("NativeTheme.xaml",UriKind.Relative)};
        var panel=new DockPanel{LastChildFill=true};
        Content=new Border{Padding=new Thickness(22),Background=Brushes.White,Child=panel};
        void DockTo(DockPanel parent,FrameworkElement child,Dock where){
            DockPanel.SetDock(child,where);parent.Children.Add(child);
        }
        var foot=new DockPanel{Margin=new Thickness(0,14,0,0)};
        DockTo(panel,foot,Dock.Bottom);
        apply.Style=(Style)FindResource("Primary");
        DockTo(foot,apply,Dock.Right);
        DockTo(foot,new Button{Content="取消",IsCancel=true,Margin=new Thickness(12,0,8,0)},Dock.Right);
        foot.Children.Add(status);
        var left=new DockPanel{Width=296,Margin=new Thickness(0,0,20,0)};
        DockTo(panel,left,Dock.Left);
        var head=new StackPanel();
        DockTo(left,head,Dock.Top);
        head.Children.Add(new TextBlock{Text=Title,Style=(Style)FindResource("HeadingStyle")});
        void Pair(StackPanel host,string label,FrameworkElement first,FrameworkElement? second=null){
            host.Children.Add(new TextBlock{Text=label,Style=(Style)FindResource("Caption")});
            var line=new DockPanel();
            if(second!=null){second.Width=94;second.Margin=new Thickness(8,0,0,0);DockTo(line,second,Dock.Right);}
            first.MinHeight=32;line.Children.Add(first);host.Children.Add(line);
        }
        mode.SelectedIndex=initial.Value!=null?0:1;
        unit.ItemsSource=BoundarySignal.Units(kind);unit.SelectedItem=previous=initial.Unit;
        method.ItemsSource=BoundarySignal.Methods;method.DisplayMemberPath="Value";method.SelectedValuePath="Key";
        method.SelectedValue=initial.Method;order.SelectedItem=initial.Order;order.ToolTip="谐波数";
        Pair(head,"输入方式与单位",mode,unit);
        scalar.Text=BoundarySignal.Format(initial.Value??BoundarySignal.Parse(initial.Text).y[0]);
        var single=new StackPanel();Pair(single,"边界值",scalar);head.Children.Add(single);
        head.Children.Add(options);
        if(tree){
            repeat.IsChecked=initial.Value!=null||block.Parameters["repeat"]?.GetValue<bool>()==true;
            options.Children.Add(repeat);
            repeat.Click+=(_,_)=>Preview(false);
        }
        Pair(options,"插值或拟合方式",method,order);
        var actions=new StackPanel{Orientation=Orientation.Horizontal,Margin=new Thickness(0,12,0,6)};
        options.Children.Add(actions);
        void Action(string title,Action action){
            var button=new Button{Content=title,Style=(Style)FindResource("Outline"),Margin=new Thickness(0,0,6,0)};
            button.Click+=(_,_)=>{try{action();}catch(Exception ex){Error(ex.Message);}};
            actions.Children.Add(button);
        }
        Action("波形库",OpenLibrary);
        Action("导入 CSV",()=>{
            var file=new OpenFileDialog{Filter="采样表|*.csv;*.txt|所有文件|*.*"};
            if(file.ShowDialog(this)!=true)return;
            if(new FileInfo(file.FileName).Length>1048576)throw new InvalidDataException("波形文件超过 1 MiB");
            csv.Text=File.ReadAllText(file.FileName);
        });
        Action("匹配心率",()=>csv.Text=BoundarySignal.ConvertCsv(csv.Text,1,period));
        options.Children.Add(new TextBlock{Text="时间 (s), 数值     ·     每行一个点",Style=(Style)FindResource("Caption")});
        left.Children.Add(csv);
        csv.Text=initial.Text;
        var right=new DockPanel{Margin=new Thickness(4,0,0,0)};
        panel.Children.Add(right);
        DockTo(right,new TextBlock{Text="求解输入预览",Style=(Style)FindResource("HeadingStyle")},Dock.Top);
        DockTo(right,new TextBlock{Text=$"心率 {60/period:G6} 次/分    ·    单周期 {period:G9} s    ·    蓝线为求解输入，橙点为原始采样",
            Style=(Style)FindResource("Caption"),TextWrapping=TextWrapping.Wrap},Dock.Top);
        DockTo(right,new TextBlock{Text=tree?"从 0 秒开始递增。非重复波形需覆盖整个时段，重复插值须首末值相同。傅里叶拟合按输入周期重复。":"时间从 0 开始并严格递增。匹配心率会等比例调整时间轴。插值要求首末值相同，傅里叶拟合不使用末点的数值。",
            Foreground=(Brush)FindResource("Muted"),TextWrapping=TextWrapping.Wrap,Margin=new Thickness(10,12,0,8)},Dock.Bottom);
        right.Children.Add(plot);
        void Schedule(){
            bool wave=mode.SelectedIndex==1;
            single.Visibility=wave?Visibility.Collapsed:Visibility.Visible;
            options.Visibility=csv.Visibility=wave?Visibility.Visible:Visibility.Collapsed;
            order.Visibility=(string?)method.SelectedValue=="fourier"?Visibility.Visible:Visibility.Collapsed;
            if(wave&&csv.Text.Length==0&&double.TryParse(scalar.Text,System.Globalization.NumberStyles.Float,System.Globalization.CultureInfo.InvariantCulture,out double value)&&double.IsFinite(value))
                csv.Text="time_s,value\n0,"+BoundarySignal.Format(value)+"\n"+BoundarySignal.Format(period)+","+BoundarySignal.Format(value);
            delay.Stop();delay.Start();
        }
        unit.SelectionChanged+=(_,_)=>{
            if(unit.SelectedItem is not string next||next==previous)return;
            try{
                double factor=BoundarySignal.Scale(previous)/BoundarySignal.Scale(next);
                var value=BoundarySignal.Format(BoundarySignal.Number(scalar.Text)*factor);
                var converted=csv.Text.Length==0?"":BoundarySignal.ConvertCsv(csv.Text,factor);
                previous=next;scalar.Text=value;csv.Text=converted;Schedule();
            }catch(Exception ex){unit.SelectedItem=previous;Error("单位未改变，请检查输入。"+ex.Message);}
        };
        mode.SelectionChanged+=(_,_)=>Schedule();method.SelectionChanged+=(_,_)=>Schedule();
        order.SelectionChanged+=(_,_)=>Schedule();
        scalar.TextChanged+=(_,_)=>Queue();csv.TextChanged+=(_,_)=>Queue();
        void Queue(){delay.Stop();delay.Start();}
        delay.Tick+=(_,_)=>Preview(false);
        apply.Click+=(_,_)=>Preview(true);
        Closed+=(_,_)=>delay.Stop();
        Loaded+=(_,_)=>{Schedule();Preview(false);};
    }
    void Error(string text){
        status.Foreground=Brushes.Firebrick;status.Text=text;
        plot.Plot.Clear();plot.Refresh();
    }
    void Preview(bool accept)
    {
        delay.Stop();
        try{
            bool wave=mode.SelectedIndex==1;
            var spec=new BoundarySignal(previous,wave?(string)method.SelectedValue:"linear",wave?(int)order.SelectedItem:1,
                wave?csv.Text.Replace("\r\n","\n"):"",wave?null:BoundarySignal.Number(scalar.Text));
            if(spec.Text.Length>500000||spec.Value is double value&&!double.IsFinite(value*BoundarySignal.Scale(previous)))
                throw new InvalidDataException("波形文本超过 50 万字符或单位换算超出数值范围");
            double? required=period;
            if(tree&&wave)required=repeat.IsChecked==true?BoundarySignal.Parse(spec.Text).x[^1]:null;
            var data=spec.Samples(required);
            if(accept){
                Result=spec.Encode();
                if(tree&&wave)Result["repeat"]=spec.Method=="fourier"||repeat.IsChecked==true;
                DialogResult=true;return;
            }
            var chart=plot.Plot;chart.Clear();
            var line=chart.Add.Scatter(data.Select(p=>p[0]).ToArray(),data.Select(p=>p[1]/BoundarySignal.Scale(spec.Unit)).ToArray());
            line.LegendText=wave?"边界波形":"恒定边界";
            line.Color=ScottPlot.Color.FromHex("#2563EB");line.LineWidth=2.5f;line.MarkerSize=0;
            if(wave){
                var (x,y)=BoundarySignal.Parse(spec.Text);
                var pts=chart.Add.Scatter(x,y);pts.LineWidth=0;pts.MarkerSize=x.Length>500?3:7;
                pts.LegendText="输入采样";pts.Color=ScottPlot.Color.FromHex("#E88944");
            }
            chart.XLabel("t (s)");chart.YLabel((kind=="BC_pressure"?"P":kind=="BC_velocity"?"U":"Q")+" ("+previous+")");
            chart.Axes.AutoScale();plot.Refresh();
            status.Foreground=Brushes.Teal;
            status.Text=spec.Summary+(wave?$"    ·    拟合范围 {data.Min(p=>p[1])/BoundarySignal.Scale(previous):G6} – {data.Max(p=>p[1])/BoundarySignal.Scale(previous):G6}":"");
        }catch(Exception ex){Error(ex.Message);}
    }
}
