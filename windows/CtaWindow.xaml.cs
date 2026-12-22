using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Path=System.IO.Path;

namespace EONStudio;

internal partial class CtaWindow:Window
{
    CtaStudy study;
    string source;
    byte[] images;
    readonly SuiteResult? volume;
    readonly Dictionary<int,double[]> edits=[];
    readonly List<(CtaBranch Branch,int Section,Point P)> locations=[];
    readonly Stack<(int Id,double[]? Before)> history=[];
    CancellationTokenSource? work;
    int handle=-1;
    bool ready;
    string? output;
    CtaBranch Branch=>(CtaBranch)Branches.SelectedItem;
    CtaSection Current=>Branch.Sections[(int)Station.Value];
    double[] Values=>edits.GetValueOrDefault(Current.Id,Current.Radii);
    static readonly Brush Green=new SolidColorBrush(Color.FromRgb(13,194,176));
    static readonly Brush Navy=new SolidColorBrush(Color.FromRgb(40,88,164));
    static readonly Brush Pale=new SolidColorBrush(Color.FromRgb(143,168,201));
    static readonly Brush Orange=new SolidColorBrush(Color.FromRgb(237,142,35));
    const double Mid=194,Scale=192;

    internal CtaWindow(string folder,CtaStudy data,SuiteResult? original=null)
    {
        source=folder;study=data;volume=original;
        images=File.ReadAllBytes(Path.Combine(folder,"sections.bin"));
        InitializeComponent();
        var endpoints=study.Nodes.Where(n=>n.Degree==1).ToArray();
        Overview.Text=$"{data.Branches.Length} 条血管  ·  {endpoints.Length} 个末端  ·  {data.Cycles} 个回路\n排除 {data.Stats.Excluded:N0} 体素，填补 {data.Stats.Added:N0} 体素\n忽略 {data.Removed.Length} 条短末支";
        ConfigureContacts();
        Inlet.ItemsSource=endpoints;
        Branches.ItemsSource=study.Branches;
        ready=true;
        Branches.SelectedIndex=0;
        if(study.Contacts.Length>0)FocusContact(study.Contacts[0]);
        Outline.LostMouseCapture+=(_,_)=>handle=-1;
        Closing+=(_,e)=>{if(work!=null){work.Cancel();e.Cancel=true;}};
        InvalidateModel();
    }
    void InvalidateModel()
    {
        output=null;
        Outputs.IsEnabled=false;
        if(Inlet.SelectedItem is CtaNode node)blind.Remove(node.Id);
        Blind.Content=blind.Count==0?"设置盲端  ·  默认其余末端开放":$"盲端 {blind.Count} 个  ·  零流量";
        Build.IsEnabled=Inlet.SelectedItem!=null&&approved.Count==study.Contacts.Length&&work==null;
        UndoCenter.IsEnabled=moves.Count>0;
        if(approved.Count<study.Contacts.Length){
            Status.Text=$"已复核 {approved.Count} / {study.Contacts.Length} 处。接触面可能来自粘连或薄隔膜。若有疑问，请返回影像窗口调整种子和阈值。";
            return;
        }
        Status.Text=Inlet.SelectedItem==null?"请核对中心线并选择入口，影像本身无法确定血流方向。":
            $"已修改 {edits.Count} 个截面。蓝色入口为 N{((CtaNode)Inlet.SelectedItem).Id}。生成时自动定向并分配出口标签。";
    }
    void Changed(object sender,RoutedEventArgs e){if(ready){InvalidateModel();Project();}}
    void Choose(object sender,SelectionChangedEventArgs e)
    {
        if(!ready||Branches.SelectedIndex<0)return;
        ready=false;Station.Maximum=Branch.Sections.Length-1;
        Station.Value=Math.Floor(Station.Maximum/2);ready=true;ShowSection();
    }
    void ProjectionChanged(object sender,RoutedEventArgs e){if(ready)Project();}
    void StationChanged(object sender,RoutedPropertyChangedEventArgs<double> e){if(ready)ShowSection();}
    void Project()
    {
        if(Branches.SelectedIndex<0||Tree.ActualWidth<60||Tree.ActualHeight<60)return;
        Tree.Children.Clear();locations.Clear();
        int a=Plane.SelectedIndex==1?1:0,b=Plane.SelectedIndex==2?1:2;
        var coords=study.Branches.SelectMany(t=>t.Sections).Select(s=>s.Point).ToArray();
        double lo=coords.Min(v=>v[a]),hi=coords.Max(v=>v[a]),bot=coords.Min(v=>v[b]),top=coords.Max(v=>v[b]);
        double f=Math.Min((Tree.ActualWidth-70)/Math.Max(hi-lo,1),(Tree.ActualHeight-84)/Math.Max(top-bot,1));
        f=Math.Max(f,.1);
        projectionScale=f;horizontal=a;vertical=b;
        Point Map(double[] v)=>new(Tree.ActualWidth*.5+(v[a]-(lo+hi)*.5)*f,Tree.ActualHeight*.5-(v[b]-(top+bot)*.5)*f);
        void Dot(Point p,double d,Brush color){
            var mark=new Ellipse{Width=d,Height=d,Fill=color,Stroke=Brushes.White,StrokeThickness=1.6};
            Canvas.SetLeft(mark,p.X-d*.5);Canvas.SetTop(mark,p.Y-d*.5);Tree.Children.Add(mark);
        }
        foreach(var line in study.Branches.OrderBy(l=>l==Branch)){
            var shape=new Polyline{Stroke=line==Branch?Navy:Pale,StrokeThickness=line==Branch?4:2.6,StrokeLineJoin=PenLineJoin.Round};
            Tree.Children.Add(shape);
            if(line.Sections.Any(s=>s.Lumen!=0))shape.Stroke=Brushes.Transparent;
            for(int k=0;k<line.Sections.Length;k++){
                Point p=Map(line.Sections[k].Point);
                locations.Add((line,k,p));shape.Points.Add(p);
                if(k>0&&line.Sections[k].Lumen!=0){
                    var prev=shape.Points[k-1];
                    Tree.Children.Add(new Line{X1=prev.X,Y1=prev.Y,X2=p.X,Y2=p.Y,
                        Stroke=line.Sections[k].Lumen==1?Brushes.Teal:Brushes.DarkOrange,
                        StrokeThickness=line==Branch?4:2.6,Opacity=line==Branch?1:.58});
                }
                if(line==Branch)Dot(p,7,Navy);
            }
        }
        foreach(var node in study.Nodes){
            var p=Map(node.Point);
            bool inlet=Equals(Inlet.SelectedItem,node);
            Dot(p,inlet?16:13,inlet?Brushes.RoyalBlue:blind.Contains(node.Id)?Brushes.MediumPurple:node.Degree==1?Brushes.SlateGray:Orange);
            var text=new TextBlock{Text="N"+node.Id,Foreground=Navy,FontWeight=FontWeights.SemiBold};
            Canvas.SetLeft(text,p.X+7);Canvas.SetTop(text,p.Y-20);Tree.Children.Add(text);
        }
        foreach(var c in study.Contacts){
            var p=Map(c.Point);
            Dot(p,13,approved.Contains(c.Id)?Brushes.SeaGreen:Brushes.Crimson);
            var marker=new TextBlock{Text="T"+c.Id,Foreground=Brushes.DarkRed,FontWeight=FontWeights.Bold};
            Canvas.SetLeft(marker,p.X+6);Canvas.SetTop(marker,p.Y+3);Tree.Children.Add(marker);
        }
        var center=Map(Current.Point);
        var delta=Map(Branch.Sections[Math.Min((int)Station.Value+1,Branch.Sections.Length-1)].Point)
                   -Map(Branch.Sections[Math.Max(0,(int)Station.Value-1)].Point);
        if(delta.Length>.001){
            delta.Normalize();var t=new Vector(-delta.Y,delta.X)*14;
            Tree.Children.Add(new Line{X1=center.X-t.X,Y1=center.Y-t.Y,X2=center.X+t.X,Y2=center.Y+t.Y,Stroke=Green,StrokeThickness=3});
        }
        Dot(center,10,Green);
    }
    void PickBranch(object sender,MouseButtonEventArgs e)
    {
        if(locations.Count==0)return;
        var p=e.GetPosition(Tree);var nearest=locations.MinBy(x=>(x.P-p).LengthSquared);
        if((nearest.P-p).Length>34)return;
        Branches.SelectedItem=nearest.Branch;Station.Value=nearest.Section;
        if(MoveMode.IsChecked==true)StartMove(p,nearest.P);
    }
    void ShowSection()
    {
        var s=Current;
        int n=study.Pixels;
        var pixels=images.AsSpan(s.Id*n*n,n*n).ToArray();
        SliceImage.Source=BitmapSource.Create(n,n,96,96,PixelFormats.Gray8,null,pixels,n);
        var lumen=s.Lumen==1?"真腔":s.Lumen==2?"假腔":"截面";
        Label.Text=$"B{Branch.Id}  ·  {lumen} {Station.Value+1} / {Station.Maximum+1}";
        Position.Text=$"弧长 {s.S:F2} mm    ·    LPS ({string.Join(", ",s.Point.Select(p=>p.ToString("F1")))})";
        Notice.Text=s.Clipped>0?$"{s.Clipped} 个方向受分叉或视野影响，使用局部内切半径估计。请对照切片修正。":
            "拖动青色控制点微调管腔，滚轮切换截面。橙色虚线保留原始测量。";
        Notice.Foreground=s.Clipped>0?Brushes.DarkOrange:Brushes.SlateGray;
        Project();Paint();
    }
    static double Area(double[] r)=>.5*Math.Sin(Math.Tau/r.Length)*
        Enumerable.Range(0,r.Length).Sum(k=>r[k]*r[(k+1)%r.Length]);
    Point Vertex(double[] r,int i)
    {
        double angle=i*Math.Tau/r.Length;
        return new Point(Mid,Mid)+new Vector(Math.Cos(angle),Math.Sin(angle))*(r[i]*Scale/Current.Half);
    }
    void Paint()
    {
        Outline.Children.Clear();
        var r=Values;
        Polygon Ring(double[] values,Brush stroke){
            var polygon=new Polygon{Stroke=stroke,StrokeThickness=1.8};
            for(int k=0;k<values.Length;k++)polygon.Points.Add(Vertex(values,k));
            Outline.Children.Add(polygon);
            return polygon;
        }
        if(edits.ContainsKey(Current.Id))Ring(Current.Radii,Orange).StrokeDashArray=new DoubleCollection{3,3};
        Ring(r,Green).Fill=new SolidColorBrush(Color.FromArgb(28,0,222,192));
        for(int j=0;j<r.Length;j++){
            var p=Vertex(r,j);
            var dot=new Ellipse{Width=8,Height=8,Fill=Green,Stroke=Brushes.White,StrokeThickness=1};
            Canvas.SetLeft(dot,p.X-4);Canvas.SetTop(dot,p.Y-4);Outline.Children.Add(dot);
        }
        double area=Area(r),diameter=2*Math.Sqrt(area/Math.PI);
        Diameter.Text=diameter.ToString("F3",CultureInfo.InvariantCulture);
        Measurements.Text=$"{area:F2} mm²    ·    Ø {diameter:F2} mm    ·    原始 {Current.Area:F2} mm²";
    }
    void Remember()=>history.Push((Current.Id,edits.GetValueOrDefault(Current.Id)?.ToArray()));
    void StartDrag(object sender,MouseButtonEventArgs e)
    {
        var p=e.GetPosition(Outline);
        int best=Enumerable.Range(0,Values.Length).MinBy(i=>(Vertex(Values,i)-p).LengthSquared);
        if((Vertex(Values,best)-p).Length>14||!Outline.CaptureMouse())return;
        Remember();handle=best;
    }
    void Drag(object sender,MouseEventArgs e)
    {
        if(handle<0||!Outline.IsMouseCaptured)return;
        var r=Values.ToArray();
        var before=Current.Radii[handle];
        double angle=handle*Math.Tau/r.Length;
        var vec=e.GetPosition(Outline)-new Point(Mid,Mid);
        r[handle]=Math.Clamp(Vector.Multiply(vec,new Vector(Math.Cos(angle),Math.Sin(angle)))*Current.Half/Scale,
            .5*before,Math.Min(Current.Half,1.5*before));
        edits[Current.Id]=r;InvalidateModel();Paint();
    }
    void EndDrag(object sender,MouseButtonEventArgs e){handle=-1;Outline.ReleaseMouseCapture();}
    void Browse(object sender,MouseWheelEventArgs e){if(handle<0)Station.Value=Math.Clamp(Station.Value+Math.Sign(e.Delta),0,Station.Maximum);}
    void ScaleSection(object sender,RoutedEventArgs e)
    {
        try{
            double d=BoundarySignal.Number(Diameter.Text);
            var factor=d/(2*Math.Sqrt(Area(Values)/Math.PI));
            var radii=Values.Select(v=>v*factor).ToArray();
            if(!double.IsFinite(factor)||radii.Where((v,i)=>v<.5*Current.Radii[i]||v>1.5*Current.Radii[i]||v>Current.Half).Any())
                throw new InvalidDataException("各方向半径限于原值的 50%–150% 及图幅内");
            Remember();edits[Current.Id]=radii;InvalidateModel();Paint();
        }catch(Exception ex){Status.Text=ex.Message;}
    }
    void Reset(object sender,RoutedEventArgs e){Remember();edits.Remove(Current.Id);InvalidateModel();Paint();}
    void Undo(object sender,RoutedEventArgs e)
    {
        if(!history.TryPop(out var h))return;
        if(h.Before==null)edits.Remove(h.Id);else edits[h.Id]=h.Before;
        Branches.SelectedItem=study.Branches.Single(b=>b.Sections.Any(s=>s.Id==h.Id));
        Station.Value=Array.FindIndex(Branch.Sections,s=>s.Id==h.Id);
        InvalidateModel();ShowSection();
    }
    void Stop(object sender,RoutedEventArgs e)=>work?.Cancel();
    async void Generate(object sender,RoutedEventArgs e)
    {
        try{await Export();}
        catch(OperationCanceledException){Status.Text="已取消，保留原始测量";}
        catch(Exception ex){Status.Text=ex.Message;}
    }
    async Task Export()
    {
        if(Inlet.SelectedItem is not CtaNode node||work!=null||approved.Count!=study.Contacts.Length)
            throw new InvalidDataException("请复核候选交通口并指定入口");
        bool mesh=Volume.IsChecked==true;
        double step=mesh?BoundarySignal.Number(Step.Text):0;
        string dest=Path.Combine(source,"model-"+Guid.NewGuid().ToString("N")[..10]);
        using var cts=work=new();
        Body.IsEnabled=Build.IsEnabled=Outputs.IsEnabled=false;
        Cancel.Visibility=Visibility.Visible;
        Status.Text="正在重建血管分叉并检查单元方向…";
        try{
            await SuiteRunner.Execute(dest,new{module="reconstruct",source,inlet=node.Id,edits,step,mesh,approved,blind},cts.Token);
            cts.Token.ThrowIfCancellationRequested();
            var graph=MainWindow.CtaGraph(dest);
            var bytes=graph.Export();
            TreeRun.Compile(Graph.Restore(bytes));
            await File.WriteAllBytesAsync(Path.Combine(dest,"cardio.eon"),bytes,cts.Token);
            output=dest;Outputs.IsEnabled=true;Mesh.IsEnabled=mesh;
            Status.Text="已生成 "+(mesh?"1D 工程、OBJ 和 EONMesh 配方":"1D 工程和中心线")+"。请打开结果核对端面和半径。";
        }finally{work=null;Body.IsEnabled=Build.IsEnabled=true;Cancel.Visibility=Visibility.Collapsed;}
    }
    void Folder(object sender,RoutedEventArgs e)
    {
        try{if(output!=null)Process.Start(new ProcessStartInfo(output){UseShellExecute=true});}
        catch(Exception ex){Status.Text=ex.Message;}
    }
    void Cardio(object sender,RoutedEventArgs e)
    {
        try{if(output!=null)MainWindow.OpenCtaGraph(Path.Combine(output,"cardio.eon"));}
        catch(Exception ex){Status.Text=ex.Message;}
    }
    async void Meshing(object sender,RoutedEventArgs e)
    {
        try{if(output!=null)await SuiteWindow.OpenCtaMesh(Path.Combine(output,"eonmesh.json"));}
        catch(Exception ex){Status.Text=ex.Message;}
    }
}
