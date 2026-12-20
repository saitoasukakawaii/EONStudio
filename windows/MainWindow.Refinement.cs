using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace EONStudio;

public partial class MainWindow
{
    void OpenRefinement(object sender,RoutedEventArgs e){
        if(active!=null||invalidField)return;
        try{
            if(ZeroSolver.Applies(graph)||TreeRun.Standalone(graph))
                throw new InvalidDataException("请选择 0D–1D 耦合工程，例如「动脉分叉 · 双负载回流」");
            var snapshot=graph.Export();
            var folder=Path.Combine(Tools.Home,"refinement",DateTime.Now.ToString("yyyyMMdd-HHmmss")+"-"+Guid.NewGuid().ToString("N"));
            new RefinementWindow(this,snapshot,folder).ShowDialog();
        }catch(Exception ex){Message(ex.Message,true);}
    }
}

internal sealed class RefinementWindow:Window
{
    readonly byte[] source;readonly string folder;
    readonly TextBlock progress=new(){Text="待运行",Foreground=Brushes.SlateGray,TextWrapping=TextWrapping.Wrap};
    readonly TextBlock verdict=new(){FontSize=14,FontWeight=FontWeights.SemiBold,TextWrapping=TextWrapping.Wrap};
    readonly Button nextIssue=new(){Content="下一个未达标通道",Visibility=Visibility.Collapsed};
    readonly TextBlock levels=new(){TextWrapping=TextWrapping.Wrap,Foreground=Brushes.SlateGray};
    readonly ComboBox channels=new(){MinWidth=224,DisplayMemberPath="Label",IsEnabled=false};
    readonly ComboBox substeps=new(){ItemsSource=new[]{2,4,8,16,32,64,128,256,512},SelectedIndex=1,Width=74};
    readonly TextBox tolerance=new(){Text="2",Width=64,VerticalContentAlignment=VerticalAlignment.Center};
    readonly Button start=new(){Content="开始验证",MinWidth=100};
    readonly Button stop=new(){Content="停止",IsEnabled=false};
    readonly Button files=new(){Content="打开结果目录",IsEnabled=false};
    readonly DataGrid table=new(){IsReadOnly=true,AutoGenerateColumns=false,CanUserSortColumns=false,
        HeadersVisibility=DataGridHeadersVisibility.Column,CanUserAddRows=false,RowHeight=35,ColumnHeaderHeight=32,
        GridLinesVisibility=DataGridGridLinesVisibility.Horizontal,Background=Brushes.White,BorderThickness=new Thickness(0)};
    CancellationTokenSource? job;
    bool closing;
    public RefinementWindow(Window owner,byte[] snapshot,string dir){
        source=snapshot;folder=dir;Owner=owner;Width=904;Height=582;MinWidth=780;MinHeight=500;
        Title="时间步长与网格收敛";FontFamily=owner.FontFamily;FontSize=13;Foreground=owner.Foreground;
        WindowStartupLocation=WindowStartupLocation.CenterOwner;ShowInTaskbar=false;
        Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("NativeTheme.xaml",UriKind.Relative)});
        start.Style=(Style)owner.FindResource("Primary");
        table.HorizontalGridLinesBrush=(Brush)owner.FindResource("Line");
        var panel=new DockPanel{Margin=new Thickness(23,21,23,16)};
        Content=new Border{Background=Brushes.White,Child=panel};
        void Add(FrameworkElement item,Dock dock=Dock.Top){
            item.Margin=new Thickness(0,0,0,13);DockPanel.SetDock(item,dock);panel.Children.Add(item);
        }
        Add(new TextBlock{Text="时间步长与网格收敛",FontSize=20,FontWeight=FontWeights.SemiBold});
        var info=new StackPanel();
        info.Children.Add(new TextBlock{Text="①   固定原网格，依次计算 h、h/2、h/4。     ②   固定 h/4，将每根血管的网格数加密到 2 倍和 4 倍。",TextWrapping=TextWrapping.Wrap});
        info.Children.Add(new TextBlock{Margin=new Thickness(0,8,0,0),Foreground=Brushes.SlateGray,Text="5 组使用相同初值，验证副本关闭自适应，每个宏步内固定 1D 子步数。如不满足 CFL 条件，请增加子步数。",TextWrapping=TextWrapping.Wrap});
        Add(new Border{Background=(Brush)new BrushConverter().ConvertFromString("#F1F6FF")!,Padding=new Thickness(15,12,15,12),CornerRadius=new CornerRadius(9),Child=info});
        var line=new DockPanel();
        var options=new StackPanel{Orientation=Orientation.Horizontal};
        options.Children.Add(new TextBlock{Text="1D 子步",VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(12,0,8,0)});
        options.Children.Add(substeps);
        options.Children.Add(new TextBlock{Text="末次相对差阈值 (%)",Margin=new Thickness(20,0,10,0),VerticalAlignment=VerticalAlignment.Center});
        options.Children.Add(tolerance);DockPanel.SetDock(options,Dock.Right);line.Children.Add(options);
        line.Children.Add(new TextBlock{Text="比较通道",Margin=new Thickness(0,0,10,0),VerticalAlignment=VerticalAlignment.Center});
        line.Children.Add(channels);Add(line);
        var actions=new DockPanel();
        foreach(var b in new[]{start,stop,files}){b.Margin=new Thickness(9,0,0,0);DockPanel.SetDock(b,Dock.Right);actions.Children.Add(b);}
        progress.VerticalAlignment=VerticalAlignment.Center;actions.Children.Add(progress);
        Add(actions,Dock.Bottom);
        Add(new TextBlock{Text="相对差为最大绝对差除以较细一级的绝对峰值。观测阶为相邻差值之比的以 2 为底的对数。差值减小并不保证生理准确性。",
            Foreground=Brushes.SlateGray,TextWrapping=TextWrapping.Wrap},Dock.Bottom);
        Add(levels,Dock.Bottom);
        var status=new DockPanel();
        DockPanel.SetDock(nextIssue,Dock.Right);status.Children.Add(nextIssue);
        verdict.VerticalAlignment=VerticalAlignment.Center;status.Children.Add(verdict);Add(status,Dock.Bottom);
        nextIssue.Click+=(_,_)=>{
            if(!double.TryParse(tolerance.Text,NumberStyles.Float,CultureInfo.InvariantCulture,out var n))return;
            for(int i=1;i<=channels.Items.Count;i++){
                int id=(channels.SelectedIndex+i)%channels.Items.Count;
                if(!((StudySeries)channels.Items[id]).Pass(n)){channels.SelectedIndex=id;break;}
            }
        };
        void Column(string title,string prop,double w,string? format=null){
            table.Columns.Add(new DataGridTextColumn{Header=title,Width=new DataGridLength(w,DataGridLengthUnitType.Star),
                Binding=new System.Windows.Data.Binding(prop){StringFormat=format}});
        }
        Column("方向","Axis",.65);Column("级别","Pair",1.05);Column("实际加密","Mesh",1.57);Column("最大绝对差","Delta",1.3,"G6");
        Column("相对差","Peak",1.18);Column("观测阶","Rate",.85);panel.Children.Add(table);
        channels.SelectionChanged+=(_,_)=>RefreshRows();tolerance.TextChanged+=(_,_)=>RefreshRows();
        start.Click+=async (_,_)=>{try{await Run(Tools.Load());}catch(Exception e){progress.Text=e.Message;}};
        stop.Click+=(_,_)=>job?.Cancel();
        files.Click+=(_,_)=>{if(Directory.Exists(folder))Process.Start(new ProcessStartInfo(folder){UseShellExecute=true});};
        Closing+=(_,e)=>{if(job!=null){e.Cancel=true;closing=true;job.Cancel();}};
    }
    void RefreshRows(){
        if(channels.SelectedItem is not StudySeries curve)return;
        table.ItemsSource=curve.Rows;
        bool valid=double.TryParse(tolerance.Text,NumberStyles.Float,CultureInfo.InvariantCulture,out double n)&&n>0&&double.IsFinite(n);
        int total=channels.Items.Count;
        int ready=valid?channels.Items.Cast<StudySeries>().Count(c=>c.Pass(n)):0;
        nextIssue.Visibility=valid&&ready<total?Visibility.Visible:Visibility.Collapsed;
        verdict.Text=valid?$"当前通道    {curve.Verdict(n)}      ·      全部通道    {ready}/{total} 通过":"请输入正数阈值";
        verdict.Foreground=valid&&curve.Pass(n)?Brushes.Teal:Brushes.DarkOrange;
    }
    internal async Task<Refinement> Run(Tools tools){
        using var run=new CancellationTokenSource();job=run;
        start.IsEnabled=false;stop.IsEnabled=true;
        var updates=new Progress<string>(s=>{if(job==run)progress.Text=s;});
        try{
            int n=(int)substeps.SelectedItem;substeps.IsEnabled=false;
            var result=await Task.Run(()=>Refinement.Run(source,tools,folder,updates,run.Token,n));
            channels.ItemsSource=result.Channels;channels.IsEnabled=true;channels.SelectedIndex=0;
            levels.Text=string.Join("      ",result.Levels.Select(l=>l.Id+"  "+l.Accepted+" 步"+(l.Cycles>0?$" / {l.Cycles} 拍"+(l.Ready?"":" 未收敛"):"")));
            progress.Text="5 组计算完成，已保存 CSV 和各级工程。";return result;
        }catch(OperationCanceledException){throw new InvalidOperationException("已取消，原工程未改变。");}
        finally{job=null;stop.IsEnabled=false;files.IsEnabled=Directory.Exists(folder);if(closing)Close();}
    }
}
