using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows.Controls;
using System.Windows;

namespace EONStudio;

public partial class MainWindow
{
    void OpenModules(object sender,RoutedEventArgs e)
    {
        if (!File.Exists(Path.Combine(RuntimeFiles.Root,"native","lab.py")))
        {
            MessageBox.Show(this,"请完整解压含 engine 文件夹的便携包。","模型与分析");
            return;
        }
        try{
            string id=(string)((FrameworkElement)sender).Tag;
            var panel=new ModuleDialog(this,id,resultGraph??graph,resultGraph==null?null:displayed);
            panel.ShowDialog();
        }catch(Exception ex){Message(ex.Message,true);}
    }
}

public partial class ModuleDialog : Window
{
    record ModeInfo(string Id,string Title,string Module,string Help);
    record Curve(string Name,string XLabel,string YLabel,double[] X,double[] Y,double[]? Z,string Legend);
    record Results(string Summary,Curve[] Plots,Dictionary<string,string> Modules);
    const string Cuff="独立充气、保压与放气。压力指令来自合成方案，单次计算覆盖 8 秒。";
    static readonly ModeInfo[] Items=[
        new("heart","心脏与 55 段动脉","EONWaveAnalysis","单心房、单心室与双动态瓣膜联算 20 拍。显示最后一拍，入口波强度按时间导数计算。波事件及有效反射见 waves 目录。"),
        new("periodic","55 段动脉周期响应","EONWaveAnalysis","指定入口流量，计算线性管网频域响应，并与匹配末端比较。入口波强度按时间导数计算。"),
        new("paths","多路径波反射","EONWaveAnalysis","在五段树中追踪多次反射，测点位于首段中点。每个点代表同一时刻所有到达波的增益之和。"),
        new("fit","Windkessel 参数辨识","EONOpt","两元模型，出口压为零。CSV 表头为 time_s,pressure_mmhg,flow_ml_s。区间流量取左端值，首点压力作为初值。可先运行示例查看输入格式。"),
        new("micro","1D    动静脉微循环","EONCardio1D","动静脉配对树与理想容积泵闭合。节点 2 流出量为入床流量，节点 3 流出量取负得到静脉回流。血量曲线只含显式 1D 血管。"),
        new("zero-arm","0D    上臂袖带","EONCardio0D",Cuff+" 可查看肱动脉跨壁压。"),
        new("zero-wrist","0D    腕部袖带","EONCardio0D",Cuff+" 桡、尺动脉共用气囊。"),
        new("one-arm","1D    上臂袖带","EONCardio1D",Cuff+" 肱动脉受压段两端自动采用节点黎曼求解。"),
        new("liang-reflection","Liang 2012    肱动脉反射","EONCardio1D","三段树合成入口。分别计算开放和全反射终端，比较肱动脉端面压力与流量。"),
        new("liang-arm","Liang 2013    1D 上臂","EONCardio1D","16 cm 袖带，对照组壁参数，含黏弹性和气囊迭代。8 秒加速加载。"),
        new("liang-lumped","Liang 2013    0D 上臂","EONCardio0D","肱动脉集总近似，含变阻力、黏弹性、气囊反馈及自适应 RK4 子步。"),
        new("liang-segmented","Liang 扩展    0D 分段复张","EONCardio0D","7 个独立储血腔，共用气囊。比较两端腔压、中心容积和流入流出，观察放气后复张。"),
        new("liang-contact","Liang 扩展    1D 局部闭塞","EONCardio1D","试验性截面闭塞。相邻面积比均低于 0.15 时关闭，达到 0.23 时全开。阈值未经实测标定。"),
        new("liang-loop","混合闭环    1D 袖带","EONCardioCoupling","四腔心、四瓣膜、肺循环和体循环与三段上臂动脉双向耦合，加载 8 拍。"),
        new("liang-zero-loop","混合闭环    0D 袖带","EONCardioCoupling","0D 三腔袖带与 1D 血管串联。可查看中心容积、跨壁压、左右心室容积和血量漂移。"),
        new("liang-tree","混合闭环    55 段动脉","EONCardioCoupling","左肱动脉袖带、28 个外周床和心肺循环。12 拍加速加载，需要数分钟。原始结果在 output 目录中。"),
        new("one-wrist","1D    腕部袖带","EONCardio1D",Cuff+" 桡、尺动脉共用气囊，受压段两端自动采用节点黎曼求解。")];
    ModeInfo Current => (ModeInfo)Mode.SelectedItem;
    string? input,folder;
    CancellationTokenSource? active;

    public ModuleDialog() : this(false) {}

    internal ModuleDialog(bool liangOnly)
    {
        InitializeComponent();
        Mode.ItemsSource=liangOnly?Items.Where(m=>m.Id.StartsWith("liang-",StringComparison.Ordinal)).ToArray():Items;
        Mode.SelectedIndex=liangOnly?5:0;
        if(liangOnly)Title="EONStudio · Liang 袖带试验";
    }

    void Choose(object sender,RoutedEventArgs e)
    {
        if (Mode.SelectedIndex<0) return;
        Heading.Text=Current.Title+"     ·     "+Current.Module;
        Hint.Text=Current.Help;
        bool network=Current.Id is "heart" or "periodic";
        FactorBox.Visibility=Current.Id is "fit" or "paths" or "micro" or "liang-reflection" or "liang-hold" or "liang-fig5" or "branch" or "heart-loss" or "wave" or "lesion" or "wave-beat" or "wave-track" ? Visibility.Collapsed : Visibility.Visible;
        FitBox.Visibility=Current.Id=="fit" ? Visibility.Visible : Visibility.Collapsed;
        LabelText.Text=network ? "末端总阻力倍率  (1–1.5)" : "指令峰值  (50–180 mmHg)";
        Factor.Text=network ? "1" : Current.Id.StartsWith("liang-",StringComparison.Ordinal) ? (Current.Id=="liang-tree"?"180":"160") : "150";
        ConfigureStudy();
        InvalidatePlot(sender,e);
    }

    void InvalidatePlot(object sender,RoutedEventArgs e)
    {
        View.ItemsSource=null;
        Key1.Text=Key2.Text="";
        Chart.Visibility=Visibility.Hidden;
        Picture.IsEnabled=Folder.IsEnabled=false;
        Empty.Text="运行后可在此切换结果曲线";
        Summary.Text="就绪    ·    采用随包求解器";
        Footer.Text="结果与日志按任务分开保存。原始数据请在运行后打开任务目录查看。";
    }

    void UseDemo(object sender,RoutedEventArgs e)
    {
        input=null;
        InputLabel.Text="合成示例";
        InvalidatePlot(sender,e);
    }

    void Import(object sender,RoutedEventArgs e)
    {
        var picker=new Microsoft.Win32.OpenFileDialog { Filter="观测数据|*.csv" };
        if (picker.ShowDialog(this)!=true) return;
        input=picker.FileName;
        InputLabel.Text=Path.GetFileName(input);
        InvalidatePlot(sender,e);
    }

    static async Task<Results> Compute(string id,double factor,string? csv,string dir,CancellationToken token)
    {
        Directory.CreateDirectory(dir);
        string error=Path.Combine(dir,"error.log");
        try
        {
            RuntimeFiles.Verify(RuntimeFiles.Root,token);
            if (csv!=null)
            {
                if (new FileInfo(csv).Length>2000000) throw new InvalidDataException("CSV 超过 2 MB");
                File.Copy(csv,Path.Combine(dir,"observations.csv"));
            }
            var start=new ProcessStartInfo(RuntimeFiles.Bundled.Python) {
                UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=dir,
                RedirectStandardOutput=true,RedirectStandardError=true
            };
            foreach (var arg in new[]{"-I","-B","-X","utf8",Path.Combine(RuntimeFiles.Root,"native","lab.py"),
                id,factor.ToString("R",CultureInfo.InvariantCulture)}) start.ArgumentList.Add(arg);
            token.ThrowIfCancellationRequested();
            using var proc=Process.Start(start) ?? throw new IOException("无法启动模块");
            using var stop=token.Register(()=>{
                try { if (!proc.HasExited) proc.Kill(true); }
                catch (InvalidOperationException) {}
                catch (System.ComponentModel.Win32Exception) {}
            });
            using var output=File.Create(Path.Combine(dir,"run.log"));
            using (var log=File.Create(error))
                await Task.WhenAll(proc.StandardOutput.BaseStream.CopyToAsync(output),
                    proc.StandardError.BaseStream.CopyToAsync(log),proc.WaitForExitAsync());
            token.ThrowIfCancellationRequested();
            if (proc.ExitCode!=0)
                throw new InvalidDataException(File.ReadLines(error).LastOrDefault() ?? $"进程退出码 {proc.ExitCode}");
            var result=JsonSerializer.Deserialize<Results>(File.ReadAllBytes(Path.Combine(dir,"charts.json")));
            if (result==null || result.Plots.Length==0 || result.Plots.Any(c=>
                c.X.Length<2 || c.X.Length!=c.Y.Length || (c.Z!=null && c.X.Length!=c.Z.Length)))
                throw new InvalidDataException("未生成有效曲线");
            return result;
        }
        catch (Exception ex)
        {
            File.AppendAllText(error,ex.Message+Environment.NewLine);
            throw;
        }
    }

    internal async Task Execute(string dir)
    {
        double factor=1;
        if (FactorBox.Visibility==Visibility.Visible &&
            (!double.TryParse(Factor.Text,NumberStyles.Float,CultureInfo.InvariantCulture,out factor) ||
            !double.IsFinite(factor) || (Current.Id is "heart" or "periodic" ? factor<1 || factor>1.5 : factor<50 || factor>180)))
            throw new InvalidDataException("请按标注范围输入数值，小数点使用英文句点。");
        var mode=Current;
        string? csv=mode.Id=="fit" ? input : null;
        folder=dir;
        InvalidatePlot(this,new RoutedEventArgs());
        Options.IsEnabled=Launch.IsEnabled=false;
        StopButton.IsEnabled=true;
        active=new CancellationTokenSource();
        var token=active.Token;
        Summary.Text="正在计算    ·    "+mode.Title;
        Empty.Text="正在等待求解器输出";
        try
        {
            var request=ReadRequest(factor,csv);
            var result=request==null?await Task.Run(()=>Compute(mode.Id,factor,csv,dir,token),token):
                await Task.Run(()=>Analyze(request,dir,token),token);
            token.ThrowIfCancellationRequested();
            Summary.Text=result.Summary;
            Footer.Text=mode.Module+"   "+(result.Modules.TryGetValue(mode.Module,out var hash)?hash[..10]:"")+"     ·     数据与设置保存在任务目录";
            Empty.Text="";
            Picture.IsEnabled=true;
            View.ItemsSource=result.Plots;
            View.SelectedIndex=0;
        }
        finally
        {
            active.Dispose();
            active=null;
            Options.IsEnabled=Launch.IsEnabled=true;
            StopButton.IsEnabled=false;
            Folder.IsEnabled=Directory.Exists(dir);
        }
    }

    async void LaunchClick(object sender,RoutedEventArgs e)
    {
        try { await Execute(Path.Combine(Tools.Home,"modules",DateTime.Now.ToString("yyyyMMdd-HHmmss")+"-"+Guid.NewGuid().ToString("N")[..10])); }
        catch (OperationCanceledException) { Summary.Text="已停止"; Empty.Text="未加载中断任务"; }
        catch (Exception ex) { Summary.Text="未完成    ·    "+ex.Message; Empty.Text="请检查输入和错误日志"; }
    }

    void CancelClick(object sender,RoutedEventArgs e) => active?.Cancel();

    void OnClosingModule(object? sender,System.ComponentModel.CancelEventArgs e)
    {
        if (active==null) return;
        e.Cancel=true;
        active.Cancel();
        Summary.Text="正在停止，进程退出后可关闭窗口";
    }

    void BrowseTables(object sender,RoutedEventArgs e){if(folder!=null)new ResultTable(this,folder).ShowDialog();}

    void OpenFolder(object sender,RoutedEventArgs e)
    {
        try { if (folder!=null) Process.Start(new ProcessStartInfo(folder){UseShellExecute=true}); }
        catch (Exception ex) { MessageBox.Show(this,ex.Message); }
    }

    void Draw(object sender,RoutedEventArgs e)
    {
        if (View.SelectedItem is not Curve curve) return;
        Chart.Visibility=Visibility.Visible;
        var plot=Chart.Plot;
        plot.Clear();
        plot.Legend.FontName="Microsoft YaHei UI";
        plot.XLabel(curve.XLabel);
        plot.YLabel(curve.YLabel);
        var legend=curve.Legend.Split("  /  ");
        Key1.Text="━━  "+legend[0];
        Key2.Text=curve.Z==null ? "" : "━━  "+(legend.ElementAtOrDefault(1)??"参考");
        void Add(double[] y,string color)
        {
            var line=plot.Add.Scatter(curve.X,y);
            line.LegendText=ReferenceEquals(y,curve.Y)?legend[0]:legend.ElementAtOrDefault(1)??"Reference";
            line.Color=ScottPlot.Color.FromHex(color);
            line.LineWidth=Current.Id=="paths" ? 0 : 2;
            line.MarkerSize=Current.Id=="paths" ? 5 : 0;
        }
        Add(curve.Y,"#2563EB");
        if (curve.Z!=null) Add(curve.Z,"#C34F26");
        plot.Axes.AutoScale();
        Chart.Refresh();
    }

    void Export(object sender,RoutedEventArgs e) => ProfileDialog.SaveView(this,Current.Id);

    internal async Task Smoke(string root,string evidence)
    {
        foreach (ModeInfo info in Mode.Items)
        {
            Mode.SelectedItem=info;
            var dir=Path.Combine(root,info.Id);
            await Execute(dir);
            if (View.Items.Count==0 || !Picture.IsEnabled) throw new InvalidDataException(info.Id);
            for(int i=0;i<View.Items.Count;i++)
            {
                View.SelectedIndex=i;
                if (!Chart.Plot.GetPlottables().Any()) throw new InvalidDataException("No chart for "+info.Id);
            }
            View.SelectedIndex=0;
            await Dispatcher.InvokeAsync(()=>UpdateLayout(),System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            ProfileDialog.Capture((FrameworkElement)Content,Path.Combine(evidence,info.Id+".png"));
            File.Copy(Path.Combine(dir,"run.log"),Path.Combine(evidence,info.Id+".log"));
        }
    }
}
