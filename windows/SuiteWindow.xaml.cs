using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace EONStudio;

internal partial class SuiteWindow:Window
{
    internal SuiteModule Module {get;}
    SuiteResult? result,series;
    int frameTicket,shownTime,shownDomain;
    CancellationTokenSource? running,rendering;
    bool setting,closed;
    string source="",lastFolder="";
    double yaw,pitch,zoom;
    Point? grabbed;
    bool IsVolume=>Module.Key=="image";
    bool IsMesh=>Module.Key=="mesh";
    string InputFilter=>Module.Key switch{
        "image"=>"三维标量影像|*.npz;*.nii;*.nii.gz;*.mha;*.nrrd",
        "mesh"=>"EONMesh 配方或 Gmsh 网格|*.json;*.msh",
        _=>"EONSim 算例、网格或结果|*.eoncase;*.yaml;*.yml;*.json;*.msh;*.vtu;*.pvtu;*.pvd"
    };
    static Visibility VisibleIf(bool show)=>show?Visibility.Visible:Visibility.Collapsed;
    internal SuiteWindow(SuiteModule module,string? path=null)
    {
        Module=module;
        InitializeComponent();
        Title=module.Name+"  ·  "+module.Description;
        Switch.Content=module.Name+"   ▾";
        Summary.Text=module.Description;
        var (icon,color,label,description,scope)=module.Key switch {
            "image"=>("M2 8V3H7 M17 3H22V8 M22 16V21H17 M7 21H2V16 M6 12A6 6 0 1 0 18 12 A6 6 0 1 0 6 12 M12 8V16 M8 12H16",
                "#078D83","影像分割与血管重建","打开 CTA 或选择左侧的 Y 形示例，按 F5 分割。提取中心线后可编辑截面、指定入口，并生成 1D 和 3D 模型。",
                "支持经典单序列 CT/MR、NIfTI、MHA、NRRD 和 NPZ。按体素轴显示，保留 LPS 空间信息。仅供研究。"),
            "mesh"=>("M12 2L22 8V18L12 23L2 18V8Z M12 2V13L22 8 M12 13L2 8 M12 13V23 M2 18L12 13L22 18",
                "#6453D5","管道网格与单元质量","编辑管道截面和划分参数，生成 Tet4 网格。也可导入 Gmsh 文件查看网格与质量分布。",
                "管道配方支持流体或共形流固双域。生成后显示流体域，固体域可单独打开 solid.msh。网格坐标单位为 m。"),
            _=>("M2 6C9 1 15 12 22 5 M2 12C9 7 15 18 22 11 M2 18C9 13 15 24 22 17",
                "#2563EB","三维有限元与场分析","运行旋转通道示例，或载入 EONSim 算例。打开已有 VTU 文件可直接查看压力、速度及其他节点场。",
                "可导入共形双域清单并按时间联读流固快照。多进程需与求解器匹配的 MPI。源文件保持不变。")
        };
        ModuleIconPath.Data=EmptyIcon.Data=Geometry.Parse(icon);
        IconTile.Background=EmptyIcon.Stroke=(Brush)new BrushConverter().ConvertFromString(color)!;
        EmptyTitle.Text=label;EmptyBody.Text=description;Scope.Text=scope;
        ViewTitle.Text=IsVolume?"影像后处理":IsMesh?"网格后处理":"场后处理";
        ConfigLabel.Text=IsMesh?"网格配方 · JSON":"求解算例 · YAML";
        Imaging.Visibility=VisibleIf(IsVolume);
        FastReview.Visibility=VisibleIf(IsVolume);
        Alternative.Visibility=Audit.Visibility=VisibleIf(IsMesh);
        Solver.Visibility=VisibleIf(module.Key=="sim");
        SolverFile.Text=SuiteRunner.DefaultSolver;
        Root.Text=Path.Combine(SuiteRunner.Output,module.Exe);
        Plane.Visibility=SlicePanel.Visibility=VisibleIf(IsVolume);
        Scale.Visibility=VisibleIf(!IsVolume);
        Overlay.Content=IsVolume?"叠加掩膜":"显示网格";
        GestureHint.Text=IsVolume?"滚轮翻层   ·   Shift + 单击选种子   ·   双击绘图":"左键旋转   ·   滚轮缩放   ·   双击查看节点分布";
        TransferHint.Text=IsVolume?"沿体素 Z 轴构造等截面积直管近似，忽略弯曲和分叉。":"仅传递流体域。默认按沿 +X 的直管施加 1 Pa 压差，请核对边界条件。";
        Next.Content=IsVolume?"等面积直管 → EONMesh":"传至 EONSim  →";
        KeyDown+=async (_,e)=>{if(e.Key==Key.F5&&running==null){e.Handled=true;await RunJob();}};
        Closing+=(_,e)=>{if(running!=null){running.Cancel();e.Cancel=true;Status.Text="正在取消，任务结束后可关闭";}};
        Closed+=(_,_)=>{closed=true;StopScene();};
        Scene.LostMouseCapture+=(_,_)=>{if(grabbed!=null){grabbed=null;Draw();}};
        foreach(var field in new[]{Editor,Sigma,High,Low,Seed,FalseSeed,SolverFile,Ranks})
            field.TextChanged+=(_,_)=>{
                if(setting||result==null)return;
                if(IsVolume&&(field==Seed||field==FalseSeed))StaleSegmentation();
                else ClearView("输入已修改，请重新计算");
            };
        Select(path??Sample());
        _=DetectAdapters();
    }

    string Sample()=>IsVolume?"":SuiteRunner.Asset(IsMesh?"tube-cfd.json":"rotated_channel.yaml");
    void ChangeWorkspace(object sender,RoutedEventArgs e)=>SuiteModule.Select(Switch,Module.Key);
    void InspectMesh(object sender,RoutedEventArgs e)=>new MeshWindow{Owner=this}.Show();
    void OpenAxial(object sender,RoutedEventArgs e)=>new AxialWindow(Root.Text,source){Owner=this}.Show();
    void Demo(object sender,RoutedEventArgs e)=>Select(Sample());
    void WallExample(object sender,RoutedEventArgs e)=>Select(SuiteRunner.Asset("tube-fsi.json"));

    void OpenAnatomy(object sender,RoutedEventArgs e)
    {
        var dialog=new OpenFileDialog{Filter="EON 解剖模型|*.eoncase"};
        if(dialog.ShowDialog(this)!=true)return;
        if(Module.Key=="sim")Select(dialog.FileName);
        else SuiteModule.Open("sim",dialog.FileName);
    }

    void SelectInput(object sender,RoutedEventArgs e)
    {
        var dlg=new OpenFileDialog{Filter=InputFilter};
        if(dlg.ShowDialog(this)==true)Select(dlg.FileName);
    }
    void Dicom(object sender,RoutedEventArgs e)
    {
        var dlg=new OpenFolderDialog{Title="选择只含一组经典 CT 或 MR 的 DICOM 目录"};
        if(dlg.ShowDialog(this)==true)Select(dlg.FolderName);
    }
    void SelectSolver(object sender,RoutedEventArgs e)
    {
        var dlg=new OpenFileDialog{Filter="EONSim 求解器|eonsim*|所有文件|*.*"};
        if(dlg.ShowDialog(this)==true)SolverFile.Text=dlg.FileName;
    }
    void OutputFolder(object sender,RoutedEventArgs e)
    {
        var dlg=new OpenFolderDialog{Title="选择新任务的输出位置"};
        if(dlg.ShowDialog(this)==true)Root.Text=dlg.FolderName;
    }
    void Select(string file,bool branchExample=false)
    {
        try{
            bool msh=file.EndsWith(".msh",StringComparison.OrdinalIgnoreCase);
            bool manifest=file.EndsWith(".eoncase",StringComparison.OrdinalIgnoreCase);
            bool post=IsMesh&&msh||Path.GetExtension(file).ToLowerInvariant() is ".vtu" or ".pvtu" or ".pvd";
            string config="";
            if(!IsVolume&&!post){
                if(msh)config=FlowTemplate(Path.GetFileName(file));
                else{
                    if(new FileInfo(file).Length>2*1024*1024)throw new InvalidDataException("配置文件超过 2 MiB");
                    config=File.ReadAllText(file);
                }
            }
            ClearView(post?"可直接读取场或网格":"输入已就绪。按 F5 运行");
            bifurcation=branchExample;
            source=file;SourceName.Text=branchExample?"合成 Y 形 CTA  ·  97 × 65 × 97":file.Length==0?"合成狭窄管  ·  96 × 96 × 81":Path.GetFileName(file);
            SourceName.ToolTip=file.Length==0?null:file;
            ConfigLabel.Text=manifest?"解剖模型 · 已绑定输入":IsMesh?"网格配方 · JSON":"求解算例 · YAML";
            Editor.IsReadOnly=manifest;
            Hint.Text=manifest?"直接使用双域、材料和入口数据，启动前核对清单与文件校验值。":IsVolume?"F5 分割后，点击「提取中心线与编辑截面」生成分叉模型。":
                post?"只读取现有数据，不重新求解。":IsMesh?"修改 stations、网格尺寸和周向分区数。":
                msh?"模板假定 X 轴管道，入口 1、出口 2、壁面 3。请核对标签和载荷方向。":"请检查网格相对路径、物理参数与边界标签。";
            Config.Visibility=VisibleIf(!post&&!IsVolume);
            Solver.Visibility=VisibleIf(Module.Key=="sim"&&!post);
            Editor.Text=config;
            if(IsMesh&&config.Contains("fsi.npz"))
                Hint.Text="夹层共形网格。复核流固界面后显示固体域。流体、固体与 case.yaml 在结果目录中。";
            else if(IsMesh&&Path.GetFileName(file)=="eonmesh.json"&&config.Contains("tet_mesh"))
                Hint.Text="CTA 四面体网格。分区视图中蓝色为入口，青色为管壁，红色为出口。端面为估计区域，须复核。";
            if(IsVolume){
                loopExample=blindExample=false;Seed.Clear();FalseSeed.Clear();
                Dual.IsChecked=Loops.IsChecked=false;
                UpdateAnatomy();
            }
            if(file.Length==0){Low.Text="180";High.Text="900";Sigma.Text="0.22";}
            ExampleRun.Content=post?"读取并后处理":"运行当前输入";
            RunButton.Content=post?"读取结果   F5":"运行计算   F5";
        }catch(Exception ex){Failure(ex);}
    }

    static string FlowTemplate(string mesh)=>"mesh: "+System.Text.Json.JsonSerializer.Serialize(mesh)+"\n"+"""
output: solution.vtu
fluid:
  mode: stokes
  density: 1060
  viscosity: 0.0035
  boundaries:
    - {tag: 1, type: traction, value: [1, 0, 0]}
    - {tag: 2, type: traction, value: [0, 0, 0]}
    - {tag: 3, type: velocity, value: [0, 0, 0]}
solver:
  relative_tolerance: 1.e-8
  absolute_tolerance: 1.e-12
  maximum_iterations: 50
""";

    void ClearView(string status)
    {
        StopScene();result=series=null;++frameTicket;
        Timeline.Visibility=Visibility.Collapsed;FrameTime.ItemsSource=null;
        ViewTitle.Text=IsVolume?"影像后处理":IsMesh?"网格后处理":"场后处理";
        StartHere.Visibility=Visibility.Visible;
        Visual.Visibility=Handoff.Visibility=Visibility.Collapsed;
        Actions.IsEnabled=DirectoryButton.IsEnabled=false;
        Vascular.IsEnabled=false;
        Picture.Source=null;Metrics.Children.Clear();Fields.ItemsSource=null;
        Status.Text=status;Logs.Clear();Logs.Visibility=Visibility.Collapsed;
    }
    void Failure(Exception ex)
    {
        Status.Text=ex.Message.Split('\n')[0];
        Logs.Text=ex.Message;Logs.Visibility=Visibility.Visible;
    }
    void Busy(bool busy)
    {
        RunButton.Visibility=VisibleIf(!busy);
        StopButton.Visibility=Progress.Visibility=VisibleIf(busy);
        Progress.IsIndeterminate=busy;
        Controls.IsEnabled=ReopenButton.IsEnabled=ExampleRun.IsEnabled=!busy;
    }
    void Stop(object sender,RoutedEventArgs e)=>running?.Cancel();
    async void Start(object sender,RoutedEventArgs e)=>await RunJob();
    async Task RunJob()
    {
        if(running!=null)return;
        using var cts=running=new();
        Busy(true);
        ClearView("正在准备计算环境…");
        try{
            var folder=Path.Combine(Root.Text,DateTime.Now.ToString("yyyyMMdd-HHmmss")+"-"+Guid.NewGuid().ToString("N")[..8]);
            if(!int.TryParse(Ranks.Text,out int ranks)||ranks is <1 or >64)
                throw new InvalidDataException("请输入 1 至 64 之间的 MPI 进程数");
            var request=new{module=Module.Key,source,bifurcation,text=Editor.Text,solver=SolverFile.Text,ranks,
                dual=Dual.IsChecked==true,loops=Loops.IsChecked==true,loop_example=loopExample,blind_example=blindExample,false_seed=FalseSeed.Text,
                low=BoundarySignal.Number(Low.Text),high=BoundarySignal.Number(High.Text),
                sigma=BoundarySignal.Number(Sigma.Text),seed=Seed.Text};
            var watch=Stopwatch.StartNew();
            Status.Text=Module.Name+" 正在运行…";
            lastFolder=folder;
            var data=await SuiteRunner.Run(folder,request,cts.Token);
            cts.Token.ThrowIfCancellationRequested();
            Present(data);canSeed=IsVolume;
            Status.Text=$"已完成    ·    {watch.Elapsed.TotalSeconds:F2} s    ·    {folder}";
        }catch(OperationCanceledException){Status.Text="已取消，未加载未完成的结果";}
        catch(Exception ex){DirectoryButton.IsEnabled=Directory.Exists(lastFolder);Failure(ex);}
        finally{running=null;Busy(false);}
    }

    async void Reopen(object sender,RoutedEventArgs e)
    {
        var dlg=new OpenFileDialog{Filter="工作区结果|*.eonview"};
        if(dlg.ShowDialog(this)==true)await ShowSaved(dlg.FileName);
    }

    internal async Task ShowSaved(string path)
    {
        try{
            using var cts=running=new();Busy(true);
            var restored=await Task.Run(()=>SuiteResult.Read(path),cts.Token);
            if(cts.IsCancellationRequested)return;
            if(restored.Module!=Module.Key)throw new InvalidDataException("请切换到对应的 "+SuiteModule.All.Single(m=>m.Key==restored.Module).Name+" 工作区");
            ClearView("已打开历史结果，左侧计算输入保持原样");
            Present(restored);
        }catch(OperationCanceledException){Status.Text="已取消读取";}
        catch(Exception ex){Failure(ex);}
        finally{running=null;Busy(false);}
    }
    async void ChangeFrame(object sender,SelectionChangedEventArgs e)
    {
        int index=FrameTime.SelectedIndex,domain=FrameDomain.SelectedIndex;
        if(setting||series is not { } sourceSeries||index<0||domain<0)return;
        int ticket=++frameTicket;
        try{
            var loaded=await Task.Run(()=>sourceSeries.Frame(index,domain==1));
            if(ticket!=frameTicket||sourceSeries!=series||closed)return;
            StopScene();++fieldTicket;
            shownTime=index;shownDomain=domain;
            Present(loaded,true);
        }catch(Exception ex){
            if(ticket!=frameTicket||sourceSeries!=series||closed)return;
            setting=true;FrameTime.SelectedIndex=shownTime;FrameDomain.SelectedIndex=shownDomain;setting=false;
            Failure(ex);
        }
    }
    void Present(SuiteResult data,bool frame=false)
    {
        canSeed=false;
        result=data;
        setting=true;
        if(!frame){
            series=data.Times.Length>0?data:null;
            Timeline.Visibility=VisibleIf(series!=null);
            FrameTime.ItemsSource=data.Times.Select(t=>t.ToString("G7",CultureInfo.InvariantCulture)+" s").ToArray();
            FrameTime.SelectedIndex=shownTime=data.Times.Length-1;
            FrameDomain.SelectedIndex=shownDomain=0;
        }
        var job=series??data;
        lastFolder=job.Folder;
        Metrics.Children.Clear();
        Logs.Text=string.Join("\n",new[]{"solver.log","run.log"}.Select(job.PathOf)
            .Where(p=>File.Exists(p)&&new FileInfo(p).Length<2_000_000).Select(File.ReadAllText)).Trim();
        if(Logs.Text=="")Logs.Text="计算结果已保存至 "+job.Folder;
        setting=true;
        Fields.ItemsSource=data.Fields;Fields.SelectedIndex=0;
        Plane.SelectedIndex=0;
        Cut.Visibility=VisibleIf(data.Cut);
        Handoff.Visibility=VisibleIf(data.Handoff&&(IsVolume||IsMesh));
        ViewTitle.Text=(IsVolume?"分割结果":IsMesh?"网格质量":"节点场")+
            "   ·   "+(data.Output??Path.GetFileName(data.Folder));
        foreach(var row in data.Metrics){
            var panel=new StackPanel();
            panel.Children.Add(new TextBlock{Text=row[0],Style=(Style)FindResource("Note")});
            panel.Children.Add(new TextBlock{Text=row[1],FontSize=17,FontWeight=FontWeights.SemiBold,
                Margin=new Thickness(0,4,0,0),ToolTip=row[1],TextTrimming=TextTrimming.CharacterEllipsis});
            Metrics.Children.Add(new Border{Background=new SolidColorBrush(Color.FromRgb(242,247,254)),
                CornerRadius=new CornerRadius(8),Margin=new Thickness(4,0,4,0),Padding=new Thickness(12,9,12,10),Child=panel});
        }
        Actions.IsEnabled=DirectoryButton.IsEnabled=true;
        Vascular.IsEnabled=IsVolume&&File.Exists(data.PathOf("mask.npz"));
        StartHere.Visibility=Visibility.Collapsed;Visual.Visibility=Visibility.Visible;
        setting=false;if(!frame)ResetScene();PrepareScene();
    }
    string HandoffFile()=>result!.PathOf(IsVolume?"tube.json":"mesh/fluid.msh");
    void Transfer(object sender,RoutedEventArgs e)
    {
        if(result==null||!result.Handoff)return;
        if(!File.Exists(HandoffFile())){Failure(new FileNotFoundException("未找到交接文件，请重新运行"));return;}
        SuiteModule.Open(IsVolume?"mesh":"sim",HandoffFile());
    }
    void OpenDirectory(object sender,RoutedEventArgs e)
    {
        try{if(Directory.Exists(lastFolder))Process.Start(new ProcessStartInfo(lastFolder){UseShellExecute=true});}
        catch(Exception ex){Failure(ex);}
    }
    void ShowLog(object sender,RoutedEventArgs e)=>Logs.Visibility=VisibleIf(!Logs.IsVisible);
    async void ChangeField(object sender,SelectionChangedEventArgs e)
    {
        if(setting||result is not { } current||Fields.SelectedIndex<0)return;
        int index=Fields.SelectedIndex;
        int ticket=++fieldTicket;
        try{
            var next=current.Snapshot();
            if(IsVolume)next.Field(index);
            else await Task.Run(()=>next.Field(index));
            if(ticket!=fieldTicket||result!=current||closed)return;
            result=next;
            Draw();
        }catch(Exception ex){
            if(ticket!=fieldTicket||result!=current||closed)return;
            setting=true;Fields.SelectedIndex=current.Selected;setting=false;Failure(ex);
        }
    }
    void ChangeAxis(object sender,SelectionChangedEventArgs e){if(!setting&&result!=null)SetAxis();}
    void SliceChange(object sender,RoutedPropertyChangedEventArgs<double> e){if(!setting)Draw();}
    void Toggle(object sender,RoutedEventArgs e)
    {
        if(sender==Cut&&Cut.IsChecked==true){yaw=-.08;pitch=.12;}
        Draw();
    }
    void ResizeScene(object sender,SizeChangedEventArgs e){if(!setting)Draw();}
    void ResetView(object sender,RoutedEventArgs e)=>ResetScene();
    void ResetScene()
    {
        yaw=-.34;pitch=.38;zoom=1;Overlay.IsChecked=IsVolume||IsMesh;Cut.IsChecked=false;
        if(IsVolume)SetAxis();else Draw();
    }
    void SetAxis()
    {
        if(result==null)return;
        setting=true;
        Slice.Maximum=result.Shape[2-Plane.SelectedIndex]-1;
        Slice.Value=Math.Floor(Slice.Maximum/2);
        setting=false;Draw();
    }
    void Grab(object sender,MouseButtonEventArgs e)
    {
        if(IsVolume&&(Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)||Dual.IsChecked==true&&Keyboard.Modifiers.HasFlag(ModifierKeys.Control))){
            PickSeed(e.GetPosition(Picture),Dual.IsChecked==true&&Keyboard.Modifiers.HasFlag(ModifierKeys.Control));e.Handled=true;return;
        }
        if(e.ClickCount==2){Plot(sender,e);return;}
        if(!IsVolume&&Scene.CaptureMouse())grabbed=e.GetPosition(Scene);
    }
    void Release(object sender,MouseButtonEventArgs e)
    {
        if(grabbed==null)return;
        grabbed=null;Scene.ReleaseMouseCapture();Draw();
    }
    void Rotate(object sender,MouseEventArgs e)
    {
        if(grabbed is not Point p||e.LeftButton!=MouseButtonState.Pressed||!Scene.IsMouseCaptured)return;
        var next=e.GetPosition(Scene);yaw+=(next.X-p.X)/135;pitch+=(next.Y-p.Y)/135;grabbed=next;Draw();
    }
    void Wheel(object sender,MouseWheelEventArgs e)
    {
        if(IsVolume)Slice.Value=Math.Clamp(Slice.Value+Math.Sign(e.Delta),0,Slice.Maximum);
        else{zoom=Math.Clamp(zoom*Math.Pow(1.12,e.Delta/120d),.2,12);Draw();}
        e.Handled=true;
    }

    void Plot(object sender,RoutedEventArgs e)
    {
        if(result!=null)NativeFigure.Open(this,result.Curve());
    }
    async void ExportCsv(object sender,RoutedEventArgs e)
    {
        if(result is not { } data)return;
        var dlg=new SaveFileDialog{Filter="CSV|*.csv",FileName=IsVolume?"profile.csv":$"field-{data.Selected}.csv"};
        if(dlg.ShowDialog(this)!=true)return;
        int selected=data.Selected;
        try{await Task.Run(()=>data.Csv(dlg.FileName,selected));Status.Text="已保存 "+dlg.FileName;}
        catch(Exception ex){Failure(ex);}
    }
    void SavePng(object sender,RoutedEventArgs e)
    {
        if(Picture.Source==null)return;
        var dlg=new SaveFileDialog{Filter="PNG|*.png",FileName=Module.Exe+".png"};
        if(dlg.ShowDialog(this)!=true)return;
        try{
            var image=SnapshotFrame();
            if(IsVolume&&Picture.Height>0&&double.IsFinite(Picture.Width)){
                // Respect voxel spacing in the exported slice as in the viewport.
                double scale=Math.Min(2,4096/Math.Max(Picture.Width,Picture.Height));
                int w=Math.Max(1,(int)Math.Round(Picture.Width*scale)),h=Math.Max(1,(int)Math.Round(Picture.Height*scale));
                var frame=new DrawingVisual();
                using(var dc=frame.RenderOpen())dc.DrawImage(image,new Rect(0,0,w,h));
                var target=new RenderTargetBitmap(w,h,96,96,PixelFormats.Pbgra32);
                target.Render(frame);image=target;
            }
            var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(image));
            using var output=File.Create(dlg.FileName);png.Save(output);Status.Text="已保存 "+dlg.FileName;
        }catch(Exception ex){Failure(ex);}
    }
}
