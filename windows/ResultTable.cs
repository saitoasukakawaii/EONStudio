using Microsoft.VisualBasic.FileIO;
using ScottPlot.WPF;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace EONStudio;

// Only materialize the requested table. Preserve raw strings and their precision.
internal sealed class ResultTable:Window
{
    readonly ComboBox files=new(){MinWidth=235,MaxWidth=335},x=new(){Width=165},y=new(){Width=165};
    readonly TextBlock note=new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,7,0,4)};
    readonly DataGrid grid=new(){IsReadOnly=true,AutoGenerateColumns=false,EnableRowVirtualization=true,EnableColumnVirtualization=true,
        CanUserAddRows=false,Background=Brushes.White,HeadersVisibility=DataGridHeadersVisibility.Column,
        AlternatingRowBackground=Brushes.AliceBlue,BorderThickness=new Thickness(0)};
    readonly WpfPlot plot=new();
    readonly string folder;
    readonly CancellationTokenSource stop=new();
    int revision;
    string[][] rows=[];
    public ResultTable(Window owner,string directory){
        Owner=owner;folder=directory;Title="结果表与绘图";Width=1120;Height=735;MinWidth=900;MinHeight=540;
        FontFamily=owner.FontFamily;WindowStartupLocation=WindowStartupLocation.CenterOwner;
        Resources=new ResourceDictionary{Source=new Uri("NativeTheme.xaml",UriKind.Relative)};
        var panel=new DockPanel{Margin=new Thickness(18),Background=Brushes.White};Content=panel;
        var bar=new StackPanel{Orientation=Orientation.Horizontal};DockPanel.SetDock(bar,Dock.Top);panel.Children.Add(bar);
        foreach(var (label,box) in new[]{("结果表",files),("横轴",x),("纵轴",y)}){
            bar.Children.Add(new TextBlock{Text=label,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(8)});
            box.MinHeight=32;bar.Children.Add(box);
        }
        var draw=new Button{Content="绘制",Style=(Style)FindResource("Primary")};
        draw.Click+=(_,_)=>Draw();bar.Children.Add(draw);
        DockPanel.SetDock(note,Dock.Top);panel.Children.Add(note);
        DockPanel.SetDock(plot,Dock.Bottom);plot.Height=265;panel.Children.Add(plot);panel.Children.Add(grid);
        files.SelectionChanged+=async(_,_)=>await Read();
        Closed+=(_,_)=>stop.Cancel();
        Loaded+=async(_,_)=>{
            try{
                var paths=await Task.Run(()=>Directory.EnumerateFiles(directory,"*.csv",System.IO.SearchOption.AllDirectories)
                    .Select(p=>Path.GetRelativePath(directory,p)).Order().ToArray());
                files.ItemsSource=paths;if(paths.Length==0)note.Text="没有可浏览的 CSV 表。";else files.SelectedIndex=0;
            }catch(Exception ex){note.Text=ex.Message;}
        };
    }
    async Task Read(){
        if(files.SelectedItem is not string name)return;
        int version=++revision;
        grid.ItemsSource=null;grid.Columns.Clear();rows=[];x.ItemsSource=y.ItemsSource=null;
        plot.Plot.Clear();plot.Refresh();note.Text="正在读取…";
        try{
            var path=Path.Combine(folder,name);
            var table=await Task.Run(()=>{
                using var parser=new TextFieldParser(path);
                parser.SetDelimiters(",");
                var header=parser.ReadFields()??throw new InvalidDataException("结果表为空");
                if(header.Length>2000)throw new InvalidDataException("列数超过预览上限");
                int limit=Math.Min(100000,1500000/header.Length);
                List<string[]> data=[];
                while(data.Count<limit&&!parser.EndOfData){
                    stop.Token.ThrowIfCancellationRequested();
                    if(version!=Volatile.Read(ref revision))break;
                    var line=parser.ReadFields();
                    if(line?.Length==header.Length)data.Add(line);
                }
                return (header,values:data.ToArray(),partial:!parser.EndOfData);
            },stop.Token);
            if(version!=revision||stop.IsCancellationRequested)return;
            rows=table.values;
            for(int i=0;i<table.header.Length;i++)
                grid.Columns.Add(new DataGridTextColumn{Header=table.header[i],Width=142,Binding=new System.Windows.Data.Binding($"[{i}]")});
            grid.ItemsSource=rows;
            x.ItemsSource=new[]{"行号"}.Concat(table.header);y.ItemsSource=table.header;
            x.SelectedIndex=Array.FindIndex(table.header,h=>h is "time_s" or "t" or "t_s" or "hz" or "phase_s")+1;
            y.SelectedIndex=Array.FindIndex(table.header,h=>h is "p_pa" or "pressure_pa" or "prox_p");
            if(y.SelectedIndex<0)y.SelectedIndex=Math.Min(1,table.header.Length-1);
            note.Text=$"显示 {rows.Length} 行  ·  {table.header.Length} 列"+(table.partial?"  ·  当前为截取预览，完整表格保留在任务目录":"")+"  ·  选中多行后点击绘制可限定范围";
        }catch(Exception ex){if(version==revision)note.Text=ex.Message;}
    }
    void Draw(){
        try{
            int a=x.SelectedIndex-1,b=y.SelectedIndex;
            if(rows.Length==0||b<0)return;
            var selected=grid.SelectedItems.Count>1?grid.SelectedItems.Cast<string[]>().ToHashSet():null;
            var points=rows.Select((r,i)=>(r,i)).Where(p=>selected==null||selected.Contains(p.r))
                .Select(p=>(X:a<0?p.i+1:BoundarySignal.Number(p.r[a]),Y:BoundarySignal.Number(p.r[b]))).ToArray();
            plot.Plot.Clear();plot.Plot.Add.Scatter(points.Select(p=>p.X).ToArray(),points.Select(p=>p.Y).ToArray());
            plot.Plot.XLabel(x.Text);plot.Plot.YLabel(y.Text);plot.Plot.Axes.AutoScale();plot.Refresh();
            note.Text=$"{points.Length} 个点  ·  双击预览可编辑图形";
        }catch(Exception ex){note.Text=ex.Message;}
    }
}
