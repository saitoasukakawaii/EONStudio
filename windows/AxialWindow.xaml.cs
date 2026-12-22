using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace EONStudio;

internal partial class AxialWindow:Window
{
    readonly string root;
    string input="",study="",model="";
    int nx,ny,nz;
    byte[] gray=[],labels=[];
    readonly HashSet<int> approved=[];
    JsonElement meta;
    string studyDigest="";
    string[] paths=[];
    CancellationTokenSource? work;
    bool loading,reopened;
    readonly Stack<string> history=new();
    record Choice(int Id,int Z,string Text,int X,int Y)
    {
        public override string ToString()=>Text;
    }
    Choice? focus;
    readonly HashSet<int> filled=[];
    static readonly int[] Palette=[0,0x15D7B1,0xFF922E,0xBD79FF,0x468AFF,0xFF285A];

    internal AxialWindow(string parent,string source)
    {
        root=Path.GetFullPath(parent);
        InitializeComponent();
        foreach(var box in new[]{Series,Bounds,Low,Clot,Wall,Flap})
            box.TextChanged+=(_,_)=>{if(!loading)Clear();};
        foreach(var box in new[]{Step,Radial,Strips})
            box.TextChanged+=(_,_)=>Stale();
        Swap.Click+=(_,_)=>Clear();
        Reverse.Click+=(_,_)=>Stale();
        Closing+=(_,a)=>{if(work!=null){a.Cancel=true;work.Cancel();}};
        SourcePath(source);
    }
    void SourcePath(string file)
    {
        reopened=false;
        Analyze.IsEnabled=Low.IsEnabled=Clot.IsEnabled=Wall.IsEnabled=Flap.IsEnabled=Swap.IsEnabled=true;
        input=file;
        SourceInfo.Text=file==""?"合成双腔 · 单交通口与低增强区域":Directory.Exists(file)?"已选择本地 CT 目录":"已选择局部体文件";
        SourceInfo.ToolTip=file==""?null:file;
        DicomInput.Visibility=Directory.Exists(file)?Visibility.Visible:Visibility.Collapsed;
        Clear();
    }
    void Stale()
    {
        Outputs.IsEnabled=false;model="";MeshStats.Text="";
        if(study!="")Status.Text="建模输入有更新。重新生成后可打开各工作区。";
    }
    void Clear()
    {
        history.Clear();study="";Stale();Whole.IsEnabled=Build.IsEnabled=Folder.IsEnabled=false;
        gray=[];labels=[];approved.Clear();filled.Clear();focus=null;
        Bridges.ItemsSource=Clots.ItemsSource=null;Connect.IsEnabled=false;
        Connect.IsChecked=false;Picture.Source=null;Empty.Visibility=Visibility.Visible;
        Stats.Text=Location.Text="";Status.Text="请设置局部范围，运行自动分割。腔别、薄隔膜及候选区域均需复核。";
    }
    void DirectoryInput(object sender,RoutedEventArgs e)
    {
        var dlg=new OpenFolderDialog{Title="选择包含经典 CT 序列的目录"};
        if(dlg.ShowDialog(this)==true)SourcePath(dlg.FolderName);
    }
    void VolumeInput(object sender,RoutedEventArgs e)
    {
        var dlg=new OpenFileDialog{Filter="局部 CTA|*.npz;*.mha;*.nrrd;*.nii;*.nii.gz"};
        if(dlg.ShowDialog(this)==true)SourcePath(dlg.FileName);
    }
    void Sample(object sender,RoutedEventArgs e)
    {
        SourcePath("");Low.Text="190";Clot.Text="110";Wall.Text="1.6";Flap.Text="1.3";
        Step.Text="2";Radial.Text="3";Strips.Text="8";Swap.IsChecked=Reverse.IsChecked=false;
    }
    void Reopen(object sender,RoutedEventArgs e)
    {
        var dlg=new OpenFileDialog{Filter="双腔复核记录|axial.json"};
        if(dlg.ShowDialog(this)!=true)return;
        try{
            Clear();
            input="";reopened=true;
            SourceInfo.Text="历史分析 · 重新分割请另选数据";
            SourceInfo.ToolTip=null;DicomInput.Visibility=Visibility.Collapsed;
            Analyze.IsEnabled=Low.IsEnabled=Clot.IsEnabled=Wall.IsEnabled=Flap.IsEnabled=Swap.IsEnabled=false;
            LoadStudy(Path.GetDirectoryName(dlg.FileName)!);
        }
        catch(Exception ex){Clear();Status.Text=ex.Message;}
    }
    void LoadStudy(string folder)
    {
        var file=Path.Combine(folder,"axial.json");
        if(new FileInfo(file).Length>2000000)throw new InvalidDataException("记录过大");
        var record=File.ReadAllBytes(file);
        studyDigest=Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(record));
        meta=JsonSerializer.Deserialize<JsonElement>(record);
        int[] shape=meta.GetProperty("shape").Deserialize<int[]>()!;
        if(shape.Length!=3||shape.Any(x=>x<1||x>65536)||shape.Aggregate(1L,(a,b)=>a*b)>16000000)
            throw new InvalidDataException("体数据尺寸无效");
        (nx,ny,nz)=(shape[0],shape[1],shape[2]);
        byte[] Pixels(string name){
            var path=Path.Combine(folder,name);
            if(new FileInfo(path).Length!=nx*ny*nz)throw new InvalidDataException("切片文件尺寸不符");
            var bytes=File.ReadAllBytes(path);
            var digest=Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes));
            if(digest!=meta.GetProperty(Path.GetFileNameWithoutExtension(name)+"_sha256").GetString())
                throw new InvalidDataException("切片与复核记录不匹配");
            return bytes;
        }
        gray=Pixels("gray.bin");labels=Pixels("regions.bin");
        if(labels.Any(k=>k>=Palette.Length))throw new InvalidDataException("未知标签");
        var candidates=new List<Choice>();var clot=new List<Choice>();
        foreach(var entry in meta.GetProperty("bridges").EnumerateArray()){
            int id=entry.GetProperty("id").GetInt32();
            var p=entry.GetProperty("index");
            candidates.Add(new(id,p[2].GetInt32(),$"T{id}  ·  投影 {entry.GetProperty("projected_mm2").GetDouble():F1} mm²",
                (int)Math.Round(p[0].GetDouble()),(int)Math.Round(p[1].GetDouble())));
        }
        foreach(var row in meta.GetProperty("thrombus_candidates").EnumerateArray()){
            int id=row.GetProperty("id").GetInt32();
            var p=row.GetProperty("index");
            clot.Add(new(id,p[2].GetInt32(),$"C{id}  ·  {row.GetProperty("volume_mm3").GetDouble():F1} mm³",p[0].GetInt32(),p[1].GetInt32()));
        }
        loading=true;
        try{
            Low.Text=meta.GetProperty("low_hu").ToString();Clot.Text=meta.GetProperty("thrombus_hu").ToString();
            Flap.Text=meta.GetProperty("flap_mm").ToString();Wall.Text=meta.GetProperty("wall_mm").ToString();
            Swap.IsChecked=meta.GetProperty("swap").GetBoolean();
            Slice.Maximum=nz-1;Slice.Value=nz/2;
            foreach(var i in meta.GetProperty("interpolated").EnumerateArray())filled.Add(i.GetInt32());
            Bridges.ItemsSource=candidates;Clots.ItemsSource=clot;
            Stats.Text=$"双腔匹配 {nz-filled.Count} / {nz} 层  ·  插值 {filled.Count} 层  ·  候选交通口 {candidates.Count} 处  ·  低增强候选 {clot.Count} 处\n腔间灰度差中位数 {meta.GetProperty("median_contrast_hu").GetDouble():F1} HU。请核对腔别。";
            Empty.Visibility=Visibility.Collapsed;
            study=folder;Whole.IsEnabled=Folder.IsEnabled=Build.IsEnabled=true;
        }finally{loading=false;}
        Bridges.IsEnabled=candidates.Count>0;
        Clots.IsEnabled=clot.Count>0;
        focus=null;Slice.Value=nz/2;Draw();
        if(candidates.Count>0)Bridges.SelectedIndex=0;
        else if(clot.Count>0)Clots.SelectedIndex=0;
        Status.Text="已载入分析。请用右侧列表定位候选，关闭标签对照灰度。默认独立双腔，无自动破口。";
    }
    void Expand(object sender,RoutedEventArgs e)
    {
        if(work!=null||study=="")return;
        new AortaWindow(root,study,studyDigest,approved.ToArray(),input,Series.Text){Owner=this}.ShowDialog();
    }
    void RestoreEdit(string path)
    {
        int z=(int)Slice.Value;
        var stack=history.ToArray();
        Clear();
        foreach(var f in stack.Reverse())history.Push(f);
        LoadStudy(path);Slice.Value=z;Draw();
        Status.Text="已载入修订记录。请重新确认需要打通的交通口。";
    }
    void UndoEdit(object sender,RoutedEventArgs e)
    {
        if(work!=null||!history.TryPop(out var f))return;
        try{RestoreEdit(f);}catch(Exception ex){Status.Text=ex.Message;}
    }
    async void CorrectAt(object sender,MouseButtonEventArgs e)
    {
        if(Tool.SelectedIndex<1||work!=null||study=="")return;
        var p=e.GetPosition(Picture);
        var scale=Math.Min(Picture.ActualWidth/nx,Picture.ActualHeight/ny);
        var x=(int)Math.Floor((p.X-Picture.ActualWidth*.5)/scale+nx*.5);
        var y=(int)Math.Floor((p.Y-Picture.ActualHeight*.5)/scale+ny*.5);
        if(x<0||x>=nx||y<0||y>=ny)return;
        using var cts=work=new();
        Body.IsEnabled=Build.IsEnabled=Whole.IsEnabled=Analyze.IsEnabled=false;Stop.Visibility=Visibility.Visible;
        try{
            double[][] edits=[[Tool.SelectedIndex,x,y,Slice.Value,BoundarySignal.Number(BrushRadius.Text)]];
            var dir=NewFolder("Correction");
            Status.Text="正在应用局部校正…";
            await SuiteRunner.Execute(dir,new{module="correct",study,digest=studyDigest,edits},cts.Token);
            history.Push(study);RestoreEdit(dir);
        }catch(Exception ex){Status.Text=ex.Message;}
        finally{work=null;Body.IsEnabled=true;Analyze.IsEnabled=!reopened;Whole.IsEnabled=Build.IsEnabled=study!="";Stop.Visibility=Visibility.Collapsed;}
    }
    void FocusBridge(object sender,SelectionChangedEventArgs e)
    {
        if(loading||Bridges.SelectedItem is not Choice item)return;
        Clots.SelectedIndex=-1;
        Connect.IsEnabled=true;Connect.IsChecked=approved.Contains(item.Id);
        focus=item;Slice.Value=item.Z;Draw();
    }
    void Confirm(object sender,RoutedEventArgs e)
    {
        if(Bridges.SelectedItem is not Choice c)return;
        if(Connect.IsChecked==true)approved.Add(c.Id);else approved.Remove(c.Id);
        focus=c;Slice.Value=c.Z;Draw();Stale();
        Status.Text=$"此次重建将打开 {approved.Count} 处候选。开口按网格分带近似，需复核尺寸。";
    }
    void FocusClot(object sender,SelectionChangedEventArgs e)
    {
        if(loading||Clots.SelectedItem is not Choice c)return;
        Bridges.SelectedIndex=-1;Connect.IsEnabled=false;Connect.IsChecked=false;
        focus=c;Slice.Value=c.Z;Draw();
    }
    void Draw()
    {
        if(loading||study.Length==0)return;
        int z=(int)Slice.Value;
        int[] pixels=new int[nx*ny];
        for(int i=0;i<pixels.Length;i++){
            int j=z*pixels.Length+i,shade=gray[j],kind=labels[j],color=Palette[kind];
            int Blend(int channel)=>((channel&255)*3+shade*2)/5;
            pixels[i]=kind==0||Overlay.IsChecked!=true?shade*65793:
                (Blend(color>>16)<<16)|(Blend(color>>8)<<8)|Blend(color);
            if(Overlay.IsChecked==true&&focus is {X:>=0} c&&z==c.Z){
                double dist=Math.Sqrt(Math.Pow(i%nx-c.X,2)+Math.Pow(i/nx-c.Y,2));
                if(Math.Abs(dist-6)<.6)pixels[i]=0xFFFF40;
            }
        }
        Picture.Source=BitmapSource.Create(nx,ny,96,96,PixelFormats.Bgr32,null,pixels,nx*4);
        Location.Text=$"局部层 {z+1} / {nz}    ·    {(filled.Contains(z)?"邻层插值，需复核":"自动追踪")}    ·    滚轮翻层";
    }
    void Refresh(object sender,RoutedEventArgs e)=>Draw();
    void Browse(object sender,MouseWheelEventArgs e)=>Slice.Value=Math.Clamp(Slice.Value+Math.Sign(e.Delta),0,Slice.Maximum);
    void Cancel(object sender,RoutedEventArgs e)=>work?.Cancel();
    string NewFolder(string purpose)=>Path.Combine(root,purpose+"-"+Guid.NewGuid().ToString("N")[..10]);
    async Task Execute(bool build)
    {
        if(work!=null)return;
        using var cts=work=new();
        Stop.Visibility=Visibility.Visible;
        Body.IsEnabled=Analyze.IsEnabled=Whole.IsEnabled=Build.IsEnabled=false;
        try{
            if(build){
                Stale();Status.Text="正在划分流固网格、复核界面节点并编译 1D 工程…";
                string dest=NewFolder("FSI");
                await SuiteRunner.Execute(dest,new{module="axial_fsi",source=study,studyDigest,approved,reverse=Reverse.IsChecked==true,
                    step=BoundarySignal.Number(Step.Text),radial=int.Parse(Radial.Text),strips=int.Parse(Strips.Text)},cts.Token);
                var report=JsonSerializer.Deserialize<JsonElement>(File.ReadAllBytes(Path.Combine(dest,"model.json")));
                paths=report.GetProperty("models").Deserialize<string[]>()!;
                if(paths is not ["TL","FL"] and not ["connected"])throw new InvalidDataException("无效通道");
                foreach(var part in paths){
                    var dir=Path.Combine(dest,part);
                    var bytes=MainWindow.CtaGraph(dir).Export();
                    TreeRun.Compile(Graph.Restore(bytes));
                    await File.WriteAllBytesAsync(Path.Combine(dir,"cardio.eon"),bytes,cts.Token);
                }
                var audit=JsonSerializer.Deserialize<JsonElement>(File.ReadAllBytes(Path.Combine(dest,"interface-audit.json")));
                MeshStats.Text=$"{report.GetProperty("cells").GetInt32():N0} 个四面体  ·  {audit.GetProperty("pairs").GetInt32():N0} 对界面节点";
                foreach(var opening in report.GetProperty("openings").EnumerateArray())
                    MeshStats.Text+=$"\nT{opening.GetProperty("id")}  ·  1D 等效开口 {opening.GetProperty("equivalent_1d_mm2").GetDouble():F1} mm²";
                ChannelA.Content=paths.Length==1?"EONCardio · 连通网络":"EONCardio · 真腔";
                ChannelB.Visibility=paths.Length==1?Visibility.Collapsed:Visibility.Visible;
                model=dest;Outputs.IsEnabled=true;Status.Text="共形网格检查通过。试算前请核对假设材料、端面和流向。";
            }else{
                Clear();
                var box=Directory.Exists(input)?Bounds.Text.Replace('，',',').Split(',').Select(int.Parse).ToArray():[];
                if(Directory.Exists(input)&&box.Length!=6)throw new InvalidDataException("请按 x0,x1,y0,y1,z0,z1 输入裁剪范围");
                var dest=NewFolder("Axial");
                Status.Text="正在追踪局部双腔、筛查低增强区与候选交通口…";
                await SuiteRunner.Execute(dest,new{module="axial",source=input,series=Series.Text.Trim(),box,
                    low=BoundarySignal.Number(Low.Text),thrombus=BoundarySignal.Number(Clot.Text),
                    wall=BoundarySignal.Number(Wall.Text),flap=BoundarySignal.Number(Flap.Text),swap=Swap.IsChecked==true},cts.Token);
                LoadStudy(dest);
            }
        }finally{work=null;Stop.Visibility=Visibility.Collapsed;Body.IsEnabled=true;Analyze.IsEnabled=!reopened;Whole.IsEnabled=Build.IsEnabled=study!="";}
    }
    async Task Run(bool build)
    {
        try{await Execute(build);}
        catch(OperationCanceledException){Status.Text="操作已取消";}
        catch(Exception ex){Status.Text=ex.Message;}
    }
    async void Segment(object sender,RoutedEventArgs e)=>await Run(false);
    async void Reconstruct(object sender,RoutedEventArgs e)=>await Run(true);
    void ShowFolder(object sender,RoutedEventArgs e)
    {
        try{Process.Start(new ProcessStartInfo(model==""?study:model){UseShellExecute=true});}
        catch(Exception ex){Status.Text=ex.Message;}
    }
    void Cardio(object sender,RoutedEventArgs e)
    {
        try{MainWindow.OpenCtaGraph(Path.Combine(model,paths[sender==ChannelA?0:1],"cardio.eon"));}
        catch(Exception ex){Status.Text=ex.Message;}
    }
    async Task OpenPart(string name)
    {
        try{
            var page=(SuiteWindow)SuiteModule.Open("mesh",Path.Combine(model,"mesh",name+".msh"));
            await page.RunAxialMesh();
        }catch(Exception ex){Status.Text=ex.Message;}
    }
    async void Solid(object sender,RoutedEventArgs e)=>await OpenPart("solid");
    async void Fluid(object sender,RoutedEventArgs e)=>await OpenPart("fluid");
    void Sim(object sender,RoutedEventArgs e)=>SuiteModule.Open("sim",Path.Combine(model,"case.yaml"));
}

internal partial class SuiteWindow
{
    internal Task RunAxialMesh()=>RunJob();
}
