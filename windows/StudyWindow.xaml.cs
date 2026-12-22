using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using static EONStudio.CanvasStudy;

namespace EONStudio;

public partial class MainWindow
{
    void Study(object sender,RoutedEventArgs e){
        if(active!=null||invalidField)return;
        try{
            graph.ValidateRoute();
            var dialog=new StudyWindow(this,graph,Equals(((MenuItem)sender).Tag,"inverse"),currentSolution?displayed:null);
            if(dialog.ShowDialog()==true&&dialog.Candidate is Graph candidate){
                BindGraph(candidate,(Tree.SelectedItem as Block)?.Id);
                RecordEdit();Message("已应用反演参数，可撤销。请重新运行计算。");
            }
        }catch(Exception ex){Message(ex.Message,true);}
    }
}

public partial class StudyWindow:Window
{
    readonly byte[] snapshot;
    readonly List<Field> fields;
    readonly bool inverse;
    readonly string root=DesktopWorker.DirectoryFor("studies");
    Result? baseline;
    CancellationTokenSource? active;
    internal Graph? Candidate{get;private set;}
    internal StudyWindow(Window owner,Graph model,bool fit,Result? solved=null){
        InitializeComponent();Owner=owner;
        inverse=fit;Title=Heading.Text=fit?"当前模型  ·  参数反演":"当前模型  ·  参数敏感性分析";
        snapshot=model.Export();
        fields=CanvasStudy.Fields(model);
        Fields.ItemsSource=fields;
        Fields.Columns[^1].Visibility=Observed.Visibility=Apply.Visibility=fit?Visibility.Visible:Visibility.Collapsed;
        Method.ItemsSource=fit?new[]{"Gauss–Newton","模式搜索"}:new[]{"局部有限差分","Morris","Sobol"};
        Method.SelectionChanged+=(_,_)=>Design.Visibility=!fit&&Method.SelectedIndex>0?Visibility.Visible:Visibility.Collapsed;
        Method.SelectedIndex=0;
        Metric.ItemsSource=new[]{"波形","均值","最大值","最小值","末值"};Metric.SelectedIndex=fit?1:0;
        Report.Text=fit?"先验标准差可留空。目标值和尺度使用通道单位。波形按观测时间线性插值，各通道按权重与点数归一。":"双击图形可编辑或导出。全局分析使用波形的时间均值。";
        Loaded+=async(_,_)=>await Busy(async token=>{
            Status.Text="正在计算当前工程的基线…";
            if(solved==null)baseline=await Task.Run(()=>Solve(Graph.Restore(snapshot),Path.Combine(root,"base"),token),token);
            else{
                var dir=Path.Combine(root,"base");
                Directory.CreateDirectory(dir);
                await File.WriteAllBytesAsync(Path.Combine(dir,"input.eon"),snapshot,token);
                baseline=solved;
            }
            Channel.ItemsSource=baseline.Traces;Channel.SelectedIndex=0;
            Status.Text=$"{(solved==null?"基线已完成":"已复用本次求解结果")}  ·  {fields.Count} 个候选参数，{baseline.Traces.Count} 个通道。勾选参数后添加响应。";
        });
        Closing+=(_,e)=>{if(active!=null){e.Cancel=true;active.Cancel();}};
    }
    async Task Busy(Func<CancellationToken,Task> run){
        if(active!=null)return;
        active=new();
        Candidate=null;Inputs.IsEnabled=Response.IsEnabled=Run.IsEnabled=Apply.IsEnabled=false;Stop.IsEnabled=true;
        try{await run(active.Token);}
        catch(OperationCanceledException){Status.Text="已停止，当前工程未改变";}
        catch(Exception error){Status.Text=error.Message;}
        finally{
            active.Dispose();active=null;
            Inputs.IsEnabled=true;Run.IsEnabled=Response.IsEnabled=baseline!=null;
            Stop.IsEnabled=false;Apply.IsEnabled=Candidate!=null;
        }
    }
    void Filter(object sender,TextChangedEventArgs e){
        if(Fields?.ItemsSource==null||!Fields.CommitEdit(DataGridEditingUnit.Row,true))return;
        string search=Search.Text.Trim();
        CollectionViewSource.GetDefaultView(fields).Filter=o=>o is Field f&&(f.Owner+" "+f.Key).Contains(search,StringComparison.OrdinalIgnoreCase);
    }
    void SelectTrace(object sender,SelectionChangedEventArgs e){
        if(Channel.SelectedItem is not Trace s)return;
        Unit.Text=s.Unit;Scale.Text=BoundarySignal.Format(Math.Max(1e-16,s.Y.Max(Math.Abs)));
        Range.Text=$"{s.X[0]:G5} – {s.X[^1]:G5} s";
        Plot.Plot.Clear();Plot.Plot.Add.ScatterLine(s.X,s.Y);Plot.Plot.YLabel(s.Unit);Plot.Plot.XLabel("s");
        Plot.Plot.Axes.AutoScale();Plot.Refresh();Value.Clear();
    }
    void Add(object sender,RoutedEventArgs e){
        if(Channel.SelectedItem is not Trace s)return;
        try{
            var target=Target.Create(s,Metric.Text,BoundarySignal.Number(Weight.Text),BoundarySignal.Number(Scale.Text),Value.Text,inverse);
            target.Observe(baseline!);
            Targets.Items.Add(target);Targets.SelectedItem=target;
            Status.Text="已添加  ·  "+target.Caption;
        }catch(Exception ex){Status.Text=ex.Message;}
    }
    void Remove(object sender,RoutedEventArgs e){if(Targets.SelectedIndex>=0)Targets.Items.RemoveAt(Targets.SelectedIndex);}
    void Import(object sender,RoutedEventArgs e){
        var d=new Microsoft.Win32.OpenFileDialog{Filter="时间与数值|*.csv;*.txt"};
        if(d.ShowDialog(this)!=true)return;
        try{
            if(new FileInfo(d.FileName).Length>524288)throw new InvalidDataException("观测文件超过 512 KiB");
            Value.Text=File.ReadAllText(d.FileName);Metric.SelectedIndex=0;
        }catch(Exception ex){Status.Text=ex.Message;}
    }
    async void Start(object sender,RoutedEventArgs e){
        if(!Fields.CommitEdit(DataGridEditingUnit.Row,true)||baseline==null)return;
        await Busy(async token=>{
            var selected=fields.Where(f=>f.Selected).ToArray();var targets=Targets.Items.Cast<Target>().ToArray();
            string mode=inverse?"inverse":Method.SelectedIndex switch{1=>"morris",2=>"sobol",_=>"sensitivity"};
            string algorithm=Method.SelectedIndex==1?"pattern":"gauss_newton";
            string dir=Path.Combine(root,DateTime.Now.ToString("HHmmss-fff"));
            var budget=int.Parse(Budget.Text);var samples=int.Parse(Samples.Text);var seed=int.Parse(Seed.Text);
            var levels=int.Parse(Levels.Text);double step=BoundarySignal.Number(Step.Text);
            Status.Text="正在准备参数研究…";Report.Clear();
            void Progress(int n)=>Dispatcher.InvokeAsync(()=>Status.Text=$"正在求解第 {n} 组参数…");
            var data=await Task.Run(()=>Compute(snapshot,baseline,selected,targets,mode,algorithm,budget,samples,seed,levels,step,dir,Progress,token),token);
            token.ThrowIfCancellationRequested();
            var lines=new List<string>();
            if(inverse){
                var final=data["final_parameters"]!.Deserialize<double[]>()!;
                var next=With(snapshot,selected,final);
                await File.WriteAllBytesAsync(Path.Combine(dir,"calibrated.eon"),next.Export(),token);
                lines.Add($"目标函数  {data["objective_initial"]!.GetValue<double>():G5} → {data["objective_final"]!.GetValue<double>():G5}   ·   {data["calibration"]!["reason"]}");
                for(int i=0;i<final.Length;i++)lines.Add($"{selected[i].Owner}.{selected[i].Key}   {selected[i].Initial:G6} → {final[i]:G6}");
                Candidate=next;
            }
            if(data["sensitivity_columns"] is JsonArray columns)
                lines.AddRange(columns.Select(c=>$"{c!["parameter"]}    RMS   {c["rms_normalized"]!.GetValue<double>():G6}"));
            if(data["statistics"] is JsonArray stats)foreach(var row in stats){
                lines.Add(row!["channel"]!.ToString());
                for(int i=0;i<selected.Length;i++){
                    string Statistic(string key)=>row[key]?[i]?.GetValue<double>().ToString("G5")??"未定义";
                    var pair=mode=="morris"?$"μ* {Statistic("mean_absolute")}  σ {Statistic("standard_deviation")}":$"S₁ {Statistic("first")}  ST {Statistic("total")}";
                    lines.Add($"{selected[i].Owner}.{selected[i].Key}    {pair}");
                }
            }
            Report.Text=string.Join(Environment.NewLine,lines);
            Status.Text=$"已完成 {data["native_evaluations"]} 次候选求解  ·  结果目录中已保存完整报告"+(inverse?"，点击应用可回填此轮反演结果":"");
        });
    }
    void Accept(object sender,RoutedEventArgs e){if(Candidate!=null)DialogResult=true;}
    void Cancel(object sender,RoutedEventArgs e)=>active?.Cancel();
    void ShowFolder(object sender,RoutedEventArgs e){
        try{if(Directory.Exists(root))Process.Start(new ProcessStartInfo(root){UseShellExecute=true});}
        catch(Exception ex){Status.Text=ex.Message;}
    }
}
