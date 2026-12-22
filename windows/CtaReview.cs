using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using Path=System.IO.Path;

namespace EONStudio;

internal partial class CtaWindow
{
    readonly HashSet<int> approved=[];
    readonly HashSet<int> blind=[];
    readonly Stack<(string Folder,int Branch,int Station)> moves=[];
    int horizontal,vertical;
    double projectionScale;
    Point? down;
    Point anchor;
    Line? preview;

    void ChooseBlind(object sender,RoutedEventArgs e)
    {
        if(Inlet.SelectedItem is not CtaNode inlet){Status.Text="请先选择入口";return;}
        var dlg=new Window{Owner=this,Title="确认末端类型",WindowStartupLocation=WindowStartupLocation.CenterOwner,
            Width=415,Height=380,MinWidth=340,MinHeight=230,Background=Background};
        var panel=new DockPanel{Margin=new Thickness(18)};
        var msg=new TextBlock{Text="勾选盲端。1D 施加零流量，3D 保留壁面。至少保留一个开放出口。",
            TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,12)};
        var apply=new Button{Content="应用",HorizontalAlignment=HorizontalAlignment.Right,Padding=new Thickness(18,6,18,6)};
        DockPanel.SetDock(msg,Dock.Top);panel.Children.Add(msg);
        DockPanel.SetDock(apply,Dock.Bottom);panel.Children.Add(apply);
        var list=new StackPanel();
        var choices=new Dictionary<int,CheckBox>();
        foreach(var n in study.Nodes.Where(n=>n.Degree==1&&n.Id!=inlet.Id)){
            var b=study.Branches.Single(b=>b.Start==n.Id||b.End==n.Id);
            var lumen=b.Sections[b.Start==n.Id?0:b.Sections.Length-1].Lumen;
            var prefix=lumen==2?"假腔":lumen==1?"真腔":"末端";
            var item=new CheckBox{Content=$"{prefix}  {n}",IsChecked=blind.Contains(n.Id),Margin=new Thickness(4,8,4,8)};
            list.Children.Add(item);choices.Add(n.Id,item);
        }
        panel.Children.Add(new ScrollViewer{Content=list});
        apply.Click+=(_,_)=>{
            if(choices.Values.All(c=>c.IsChecked==true)){msg.Text="请保留至少一个开放出口";return;}
            blind.Clear();blind.UnionWith(choices.Where(c=>c.Value.IsChecked==true).Select(c=>c.Key));
            dlg.DialogResult=true;
        };
        dlg.Content=panel;
        if(dlg.ShowDialog()==true){InvalidateModel();Project();}
    }
    void ConfigureContacts()
    {
        approved.Clear();
        ContactPanel.Visibility=study.Contacts.Length>0?Visibility.Visible:Visibility.Collapsed;
        Contacts.ItemsSource=study.Contacts;
        if(study.Contacts.Length>0){
            Contacts.SelectedIndex=0;Approve.IsChecked=false;
            UpdateContact(study.Contacts[0]);
        }
    }
    void UpdateContact(Contact c)
    {
        Approve.IsChecked=approved.Contains(c.Id);
        ContactInfo.Text=$"已确认 {approved.Count} / {study.Contacts.Length}  ·  偏距 {c.Distance:F2} mm";
    }
    void ContactSelected(object sender,SelectionChangedEventArgs e)
    {
        if(!ready||Contacts.SelectedItem is not Contact c)return;
        FocusContact(c);
    }
    void FocusContact(Contact c)
    {
        UpdateContact(c);
        Branches.SelectedItem=study.Branches.Single(b=>b.Id==c.Branch);
        Station.Value=Array.FindIndex(Branch.Sections,s=>s.Id==c.Pair[0]);
        ShowSection();
    }
    void Confirm(object sender,RoutedEventArgs e)
    {
        if(Contacts.SelectedItem is not Contact c)return;
        if(Approve.IsChecked==true)approved.Add(c.Id);else approved.Remove(c.Id);
        UpdateContact(c);InvalidateModel();Project();
    }
    void Inspect(object sender,RoutedEventArgs e)
    {
        if(Contacts.SelectedItem is not Contact c||volume is not {Spatial:not null} data)return;
        FocusContact(c);
        ContactView(c,data).ShowDialog();
    }
    Window ContactView(Contact c,SuiteResult data)
    {
        var space=data.Spatial!;
        var pos=Enumerable.Range(0,3).Select(k=>Enumerable.Range(0,3)
            .Sum(i=>(c.Point[i]-space.Origin[i])*space.Direction[i][k])/data.Spacing[k]).ToArray();
        var win=new Window{Owner=this,Title=$"T{c.Id}  ·  交通口复核",Width=960,Height=670,MinWidth=650,
            MinHeight=420,WindowStartupLocation=WindowStartupLocation.CenterOwner,Background=Background};
        var root=new DockPanel();
        var plane=new ComboBox{ItemsSource=new[]{"XY","XZ","YZ"},SelectedIndex=1,Width=98};
        var tools=new DockPanel{Margin=new Thickness(0,0,0,12)};
        DockPanel.SetDock(plane,Dock.Right);tools.Children.Add(plane);
        tools.Children.Add(new TextBlock{Text=$"T{c.Id}   ·   LPS ({string.Join(", ",c.Point.Select(x=>x.ToString("F2")))}) mm    ·    接触面积 {c.Area:F2} mm²",
            VerticalAlignment=VerticalAlignment.Center,FontWeight=FontWeights.SemiBold,FontSize=15});
        DockPanel.SetDock(tools,Dock.Top);root.Children.Add(tools);
        var bar=new Slider{TickFrequency=1,IsSnapToTickEnabled=true,Margin=new Thickness(0,12,0,4)};
        var hint=new TextBlock{TextWrapping=TextWrapping.Wrap};
        DockPanel.SetDock(hint,Dock.Bottom);root.Children.Add(hint);
        DockPanel.SetDock(bar,Dock.Bottom);root.Children.Add(bar);
        var panels=new Grid();
        panels.ColumnDefinitions.Add(new());panels.ColumnDefinitions.Add(new());
        var images=new Image[2];
        var dots=new Ellipse[2];
        for(int k=0;k<2;k++){
            var pane=new Grid{ClipToBounds=true,Background=Brushes.Black,Margin=new Thickness(3)};
            images[k]=new Image{Stretch=Stretch.Fill};
            dots[k]=new Ellipse{Width=27,Height=27,Stroke=Brushes.Gold,StrokeThickness=2};
            pane.Children.Add(images[k]);pane.Children.Add(dots[k]);Grid.SetColumn(pane,k);panels.Children.Add(pane);
        }
        root.Children.Add(panels);win.Content=new Border{Padding=new Thickness(18),Background=Background,Child=root};
        void ShowPair(){
            int axis=2-plane.SelectedIndex,x=axis==0?1:0,y=axis==2?1:2;
            int j=(int)bar.Value;
            double ratio=data.Shape[x]*data.Spacing[x]/(data.Shape[y]*data.Spacing[y]);
            double w=Math.Min(panels.ActualWidth/2-6,(panels.ActualHeight-6)*ratio);
            if(w<=0||j>=data.Shape[axis])return;
            for(int k=0;k<2;k++){
                images[k].Width=w;images[k].Height=w/ratio;
                images[k].Source=data.Slice(axis,j,k==1);
                dots[k].RenderTransform=new TranslateTransform(((pos[x]+.5)/data.Shape[x]-.5)*w,
                    ((pos[y]+.5)/data.Shape[y]-.5)*w/ratio);
            }
            hint.Text=$"第 {j+1} / {data.Shape[axis]} 层   ·   距中心 {(j-pos[axis])*data.Spacing[axis]:F2} mm   ·   左侧灰度，右侧真腔青色、假腔橙色。黄圈为位置投影。请逐层核对。";
        }
        void Locate(){
            int axis=2-plane.SelectedIndex;
            bar.Maximum=data.Shape[axis]-1;
            bar.Value=Math.Round(pos[axis]);ShowPair();
        }
        plane.SelectionChanged+=(_,_)=>Locate();
        bar.ValueChanged+=(_,_)=>ShowPair();
        panels.SizeChanged+=(_,_)=>ShowPair();
        panels.MouseWheel+=(_,a)=>bar.Value=Math.Clamp(bar.Value+Math.Sign(a.Delta),0,bar.Maximum);
        Locate();return win;
    }

    void StartMove(Point p,Point center)
    {
        if(Station.Value==0||Station.Value==Station.Maximum){Status.Text="端点与共享分叉点已锁定";return;}
        if(edits.Count!=0){Status.Text="请先撤销轮廓修改，避免在旧平面上应用新截面";return;}
        if(!Tree.CaptureMouse())return;
        down=p;anchor=center;
        preview=new Line{X1=center.X,Y1=center.Y,X2=center.X,Y2=center.Y,Stroke=Brushes.DeepPink,StrokeThickness=3};
        Tree.Children.Add(preview);
    }
    void PreviewMove(object sender,MouseEventArgs e)
    {
        if(down is not Point start||preview==null)return;
        var p=anchor+(e.GetPosition(Tree)-start);
        preview.X2=p.X;preview.Y2=p.Y;
    }
    void DropMove(object sender,MouseEventArgs e)
    {
        if(preview!=null)Tree.Children.Remove(preview);
        down=null;preview=null;
    }
    async void CommitMove(object sender,MouseButtonEventArgs e)
    {
        if(down is not Point start)return;
        Vector delta=e.GetPosition(Tree)-start;
        Tree.ReleaseMouseCapture();
        if(delta.Length<2)return;
        var point=Current.Point.ToArray();
        point[horizontal]+=delta.X/projectionScale;
        point[vertical]-=delta.Y/projectionScale;
        try{await Recenter(point);}
        catch(OperationCanceledException){Status.Text="已取消，保留原始中心线";}
        catch(Exception ex){Status.Text=ex.Message;}
    }
    async Task Recenter(double[] point)
    {
        if(work!=null||edits.Count>0)throw new InvalidOperationException("请先完成当前修改");
        string dest=Path.Combine(Path.GetDirectoryName(source)!,"CTA-move-"+Guid.NewGuid().ToString("N")[..10]);
        using var cts=work=new();
        Body.IsEnabled=Build.IsEnabled=Outputs.IsEnabled=false;
        Cancel.Visibility=Visibility.Visible;
        Status.Text="正在检查中心线并重新测量正交截面…";
        var before=(Folder:source,Branch:Branches.SelectedIndex,Station:(int)Station.Value);
        try{
            await SuiteRunner.Execute(dest,new{module="move_center",source,section=Current.Id,point},cts.Token);
            var data=await Task.Run(()=>CtaStudy.Read(dest),cts.Token);
            cts.Token.ThrowIfCancellationRequested();
            Reload(dest,data,before.Branch,before.Station);
            moves.Push(before);UndoCenter.IsEnabled=true;
        }finally{
            work=null;Body.IsEnabled=true;Cancel.Visibility=Visibility.Collapsed;
            Outputs.IsEnabled=output!=null;Build.IsEnabled=Inlet.SelectedItem!=null&&approved.Count==study.Contacts.Length;
        }
    }
    void Reload(string folder,CtaStudy data,int branch,int index)
    {
        var frames=File.ReadAllBytes(Path.Combine(folder,"sections.bin"));
        var inlet=Inlet.SelectedIndex;
        ready=false;source=folder;study=data;images=frames;history.Clear();
        Inlet.ItemsSource=data.Nodes.Where(n=>n.Degree==1).ToArray();Inlet.SelectedIndex=inlet;
        ConfigureContacts();
        Branches.ItemsSource=data.Branches;Branches.SelectedIndex=branch;
        Station.Maximum=Branch.Sections.Length-1;Station.Value=index;
        ready=true;InvalidateModel();ShowSection();
    }
    void UndoMove(object sender,RoutedEventArgs e)
    {
        if(edits.Count>0){Status.Text="请先撤销轮廓修改";return;}
        if(!moves.TryPeek(out var old))return;
        try{
            Reload(old.Folder,CtaStudy.Read(old.Folder),old.Branch,old.Station);
            moves.Pop();UndoCenter.IsEnabled=moves.Count>0;
        }catch(Exception ex){Status.Text=ex.Message;}
    }
}
