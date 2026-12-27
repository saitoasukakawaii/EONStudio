using System.Globalization;
using System.IO;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace EONStudio;

public sealed record ModuleIcon(string Title,string Ink,string Tint,string Shape)
{
    static ModuleIcon Blue(string title,string path)=>new(title,"#1979D9","#E8F3FF",path);
    static ModuleIcon Rose(string title,string path)=>new(title,"#E34364","#FEEBEF",path);
    static ModuleIcon Violet(string title,string path)=>new(title,"#8054DC","#F2EDFF",path);
    static ModuleIcon Teal(string title,string path)=>new(title,"#00978B","#DEF7F4",path);

    public static ModuleIcon For(string kind)=>kind switch {
        "Z_Cuff"=>Violet("袖带时程","M3 18H6L10 5H15L21 18"),
        "Z_CuffSegment"=>Teal("袖带受压段","M2 9H22 M2 15H22 M7 4H17V20H7Z"),
        "Z_MynardHeart"=>Rose("四腔心相互作用","M3 6H21V18H3Z M12 6V18 M3 12H21"),
        "Z_Net"=>For("Junction"),
        "Z_Bed"=>For("R") with{Title="末梢血管床"},
        "Z_Diaphragm"=>For("Z_MynardHeart") with{Title="房室间隔"},
        "Z_MynardValve"=>For("Valve") with{Title="Mynard 动态瓣膜"},
        "Z_Leaflet"=>For("Valve") with{Title="动态瓣叶"},
        "Z_Orifice"=>For("Valve") with{Title="单向孔口"},
        "Z_RC"=>For("RCR") with{Title="RC 负载"},
        "Z_RCL"=>For("RCR") with{Title="RCL 负载"},
        _ when kind.StartsWith("Z_Chamber_")=>For("Chamber") with{Title="心腔 · "+kind[10..]},
        _ when ZeroModels.Extended(kind)=>For(kind[2..]),
        "Chamber"=>Rose("心腔","M12 21 L3 12 C-3 4 7 -1 12 6 C17 -1 27 4 21 12 Z M12 6 Q8 11 12 20"),
        "Valve"=>Rose("单向瓣膜","M2 12 H6 M6 5 L18 12 L6 19 Z M18 5 V19 M18 12 H22"),
        "C"=>Blue("顺应性","M2 12 H9 M9 5 V19 M15 5 V19 M15 12 H22"),
        "R"=>Blue("阻力","M1 12H4 L6 7 10 17 14 7 18 17 20 12H23"),
        "RL"=>Blue("阻力惯性","M1 12H3 L5 7 9 17 11 12 H12 C12 5 17 5 17 12 C17 5 22 5 22 12H23"),
        "RCR"=>Blue("三元负载","M1 8H3 L5 4 8 12 10 8H14 L16 4 19 12 21 8H23 M12 8 V15 M8 15H16 M8 19H16 M12 19V22"),
        "Junction"=>Violet("连接节点","M2 12H9 M15 12H22 M12 3V9 M12 15V21 M9 12 A3 3 0 1 0 15 12 A3 3 0 1 0 9 12"),
        "Ground"=>Violet("接地","M12 2 V13 M3 13 H21 M6 17 H18 M9 21 H15"),
        "BC_flow"=>Violet("流量边界","M2 12H5 M19 12H22 M5 12 A7 7 0 1 0 19 12 A7 7 0 1 0 5 12 M8 12H16 L13 9 M16 12L13 15"),
        "Pressure" or "BC_pressure"=>Violet("压力边界","M2 12H5 M19 12H22 M5 12 A7 7 0 1 0 19 12 A7 7 0 1 0 5 12 M9 12H15"),
        TerminalBoundary.Kind=>Teal("1D 出口负载","M1 12 H4 L6 8 L9 16 L12 8 L15 16 L17 12 H22 M17 12 V5 H22 M17 12 V19 H22"),
        "BC_pairedTree"=>Violet("配对结构树","M1 12 H5 L10 5 H14 L19 12 H23 M5 12 L10 19 H14 L19 12 M10 5 V19 M14 5 V19"),
        "BC_pairedMultiWK"=>Violet("动静脉 WK","M1 12 H5 V6 H19 V18 H5 V12 M19 12 H23 M10 6 V10 M7 10 H13 M7 14 H13 M10 14 V18"),
        "BC_velocity"=>Teal("速度边界","M2 7 H17 M2 12 H22 L16 6 M22 12 L16 18 M2 17 H11"),
        "Network1D"=>Teal("血管树","M2 12 H9 L16 5 H22 M9 12 L16 19 H22 M9 12 H22"),
        _ when TreeModel.Trees[kind]!=null=>Teal(TreeModel.Trees[kind]!["title"]!.ToString(),"M2 12 H8 L14 5 H22 M8 12 L14 19 H22 M8 12 H22"),
        "Vessel1D"=>Teal("等径动脉","M2 6H22 M2 18H22 M4 12H19 L16 9 M19 12 L16 15"),
        "TaperedVessel1D"=>Teal("渐缩动脉","M2 4 L22 8 M2 20 L22 16 M4 12H18 L15 9 M18 12 L15 15"),
        "Vein1D"=>Teal("静脉","M2 5 H22 M2 19H22 M7 5L15 10 M7 19L15 14"),
        _=>Blue(kind,"M3 3H21V21H3Z")
    };
}

public partial class MainWindow
{
    const string DragType="EONStudio.Native.Module";
    Point? pressed;
    internal static string FieldTitle(string key,bool vessel)=>key switch {
        "R"=>"阻力","L"=>vessel?"长度":"惯性","C"=>"顺应性","Vinit"=>"初始容积","V0"=>"零压容积",
        "P"=>"压力","P_pa"=>"接口初压","Pext"=>"外压","Ep"=>"被动弹性","Ea"=>"主动弹性","S"=>"黏性阻力",
        "Slope"=>"黏性斜率","activation"=>"激活函数","K"=>"二次损失","Qinit"=>"初始流量","M"=>"网格单元数",
        "E"=>"杨氏模量","h0"=>"壁厚","Pd"=>"参考压力","Pinit"=>"初始压力","R0"=>vessel?"参考半径":"参考阻力",
        "Ptm0"=>"参考跨壁压","Pzf"=>"零流阈值","rho"=>"密度","Amin"=>"最小开口面积","Amax"=>"最大开口面积",
        "Kvo"=>"开启速率系数","Kvc"=>"关闭速率系数","length"=>"有效长度","zeta0"=>"初始开度","CQ"=>"流量系数",
        "start"=>"激活起点","rise"=>"上升时间","fall"=>"回落时间","tau1"=>"上升时间尺度","tau2"=>"回落时间尺度",
        "m1"=>"上升指数","m2"=>"回落指数","Pactive"=>"主动压力增量","transmission"=>"压力传递系数",
        "peak_mmhg"=>"指令峰压","air_ml"=>"初始气体容积","start_s"=>"开始时间","inflate_s"=>"充气时长",
        "hold_s"=>"保压时长","deflate_s"=>"放气时长","min_deg"=>"最小角","max_deg"=>"最大角","ref_deg"=>"参考角",
        "Rp"=>vessel?"近端半径":"近端阻力","Rd"=>vessel?"远端半径":"远端阻力","gamma_profile"=>"速度剖面系数",
        "R_proximal"=>"近端阻力","R_distal"=>"远端阻力","beta"=>"顺应性衰减",_=>""
    };
    void RefreshWorkbench()
    {
        if(Counts==null)return;
        Counts.Text=$"{graph.Nodes.Count} 个组件 · {graph.Edges.Count} 条连线";
        EmptyHint.Visibility=graph.Nodes.Count==0?Visibility.Visible:Visibility.Collapsed;
        RouteLabel.Text=graph.Nodes.Count==0?"等待建模":ZeroSolver.Applies(graph)?"0D 集总":
            TreeRun.Standalone(graph)?(graph.Nodes.Count(JointNetwork.Vessel)>1?"1D 联合网络":"1D 血管树"):graph.Nodes.All(n=>n.Kind.EndsWith("1D"))?"请接入集总边界":"0D–1D 耦合";
        FileLabel.Text=(filename==null?"未命名工程":System.IO.Path.GetFileName(filename))+(history.Dirty?" *":"");
        FileLabel.ToolTip=filename??"Ctrl+S 保存当前工程";
    }

    void FilterPalette(object sender,TextChangedEventArgs e)
    {
        if(Palette==null)return;
        if(paletteDelay==null){
            paletteDelay=new(){Interval=TimeSpan.FromMilliseconds(60)};
            paletteDelay.Tick+=(_,_)=>{paletteDelay.Stop();BuildPalette();};
        }
        paletteDelay.Stop();paletteDelay.Start();
    }
    System.Windows.Threading.DispatcherTimer? paletteDelay;
    void SetRoute(object sender,RoutedEventArgs e){
        if(active!=null||invalidField)return;
        graph.Solver=(string)((MenuItem)sender).Tag;
        RecordEdit();
        try{graph.ValidateRoute();Message("已更新求解器选择");}
        catch(Exception ex){Message(ex.Message,true);}
    }
    void BuildPalette()
    {
        string query=Search.Text.Trim();
        SearchPrompt.Visibility=query.Length==0?Visibility.Visible:Visibility.Collapsed;
        paletteDelay?.Stop();
        if(paletteRows.Count==0)CreatePalette();
        var terms=query.Split(' ',StringSplitOptions.RemoveEmptyEntries);
        int count=0;
        foreach(var section in paletteRows){
            int matches=0;
            foreach(var (button,keywords) in section.Rows){
                bool visible=terms.All(term=>keywords.Contains(term,StringComparison.OrdinalIgnoreCase));
                button.Visibility=visible?Visibility.Visible:Visibility.Collapsed;
                if(visible)matches++;
            }
            section.Header.Visibility=matches==0?Visibility.Collapsed:Visibility.Visible;
            count+=matches;
        }
        noMatches.Visibility=count==0?Visibility.Visible:Visibility.Collapsed;
        PaletteScroll.ScrollToTop();
    }
    void SearchKey(object sender,KeyEventArgs e){
        if(e.Key==Key.Escape){Search.Clear();Editor.Focus();e.Handled=true;}
        if(e.Key!=Key.Enter)return;
        e.Handled=true;
        BuildPalette();
        var matches=Palette.Children.OfType<Button>().Where(b=>b.Visibility==Visibility.Visible&&b.Tag is string).ToArray();
        if(matches.Length==1)matches[0].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        else Message(matches.Length==0?"组件库中没有匹配项":$"有 {matches.Length} 个匹配项，请选择一个组件");
    }
    readonly List<(TextBlock Header,List<(Button Button,string Keywords)> Rows)> paletteRows=[];
    readonly Button noMatches=new(){Content="无匹配组件 · 清空搜索"};
    void CreatePalette()
    {
        var entries=Project.Kinds.Concat(TreeModel.Trees.Select(p=>p.Key));
        var items=entries.Distinct();
        string Category(string key)=>key switch {
            _ when key.StartsWith("Z_Chamber_")||key is "Z_Leaflet" or "Z_MynardValve" or "Z_MynardHeart"=>"心腔与瓣膜",
            "Chamber" or "Valve"=>"心腔与瓣膜","Junction" or "BC_pressure" or "BC_flow" or "Ground"=>"节点与边界",
            _ when JointNetwork.Pair(key)||key==TerminalBoundary.Kind=>"节点与边界",
            _ when TreeModel.Trees[key]!=null=>"1D 血管树",
            _ when key.EndsWith("1D")||key=="BC_velocity"=>"1D 血管",_=>"0D 集总元件"};
        foreach(var group in items.OrderBy(k=>Category(k) switch {"心腔与瓣膜"=>0,"0D 集总元件"=>1,"节点与边界"=>2,"1D 血管树"=>3,_=>4}).GroupBy(Category))
        {
            var header=new TextBlock{Text=group.Key,Style=(Style)FindResource("Caption")};
            Palette.Children.Add(header);
            List<(Button,string)> rows=[];
            paletteRows.Add((header,rows));
            foreach(var type in group)
            {
                var icon=ModuleIcon.For(type);
                var row=new DockPanel();
                var symbol=new ContentControl{Content=icon,ContentTemplate=(DataTemplate)FindResource("Symbol")};
                row.Children.Add(symbol);
                row.Children.Add(new TextBlock{Text=icon.Title,Margin=new Thickness(10,0,0,0),VerticalAlignment=VerticalAlignment.Center});
                var button=new Button{Content=row,Height=43,Padding=new Thickness(4,2,3,2),HorizontalContentAlignment=HorizontalAlignment.Stretch,
                    ToolTip=type+"  ·  点击添加，或拖至画布",Tag=type};
                PaletteEquations(button,type,icon);
                button.Click+=(_,_)=>Insert(type,Editor.ViewportLocation+(Vector)Editor.ViewportSize/2-new Vector(86,40));
                button.PreviewMouseLeftButtonDown+=(_,e)=>pressed=e.GetPosition(button);
                button.PreviewMouseMove+=(_,e)=>{
                    if(pressed is not Point p||e.LeftButton!=MouseButtonState.Pressed||(p-e.GetPosition(button)).Length<6)return;
                    pressed=null;button.ReleaseMouseCapture();
                    DragDrop.DoDragDrop(button,new DataObject(DragType,type),DragDropEffects.Copy);
                };
                rows.Add((button,type+" "+icon.Title+" "+group.Key+(type==TerminalBoundary.Kind?" 末梢调节 小血管树 Windkessel RCRL multiWK":"")));
                Palette.Children.Add(button);
            }
        }
        noMatches.Click+=(_,_)=>Search.Clear();
        Palette.Children.Add(noMatches);
    }
    void DragModule(object sender,DragEventArgs e)
    {
        e.Effects=e.Data.GetDataPresent(DragType)?DragDropEffects.Copy:DragDropEffects.None;
        e.Handled=true;
    }
    void DropModule(object sender,DragEventArgs e)
    {
        if(e.Data.GetData(DragType) is not string kind||!Palette.Children.OfType<Button>().Any(b=>Equals(b.Tag,kind)))return;
        Insert(kind,Editor.ViewportLocation+(Vector)e.GetPosition(Editor)/Editor.ViewportZoom-new Vector(86,40));
        e.Handled=true;
    }
    void Insert(string kind,Point location)
    {
        if(active!=null||invalidField||Editor.IsDragging)return;
        if(graph.Nodes.Count>=256){Message("已达到 256 个节点上限",true);return;}
        var bounds=TreeModel.Trees[kind]!=null?new Size(280,475):new Size(172,80);
        foreach(var n in graph.Nodes.OrderBy(b=>b.Location.X)){
            var occupied=new Rect(n.Location,new Size(n.Width,n.Height));
            if(occupied.IntersectsWith(new Rect(location,bounds)))location.X=occupied.Right+55;
        }
        if(TreeModel.Trees[kind]!=null){
            var tree=AddTree(graph,kind,location);
            graph.Orient();RecordEdit();Tree.SelectedItem=tree;FitLater();return;
        }
        int i=1;
        while(graph.Nodes.Any(n=>n.Id==kind+i))i++;
        var node=new Block(kind+i,kind,location);
        graph.Nodes.Add(node);
        RecordEdit();
        Tree.SelectedItem=node;
        Editor.BringIntoView(new Rect(location,new Size(172,80)));
        Message("已添加 "+node.Label+"，拖动圆形端口连接组件");
    }
    internal void LoadBoundaryExample()=>LoadGraph(BoundaryPorts.Example(),null);
    void BoundaryExample(object sender,RoutedEventArgs e)
    {
        if(active==null&&Discard())LoadBoundaryExample();
    }
    void DoubleClickBlock(object sender,MouseButtonEventArgs e)
    {
        if(e.ClickCount!=2||sender is not FrameworkElement {DataContext:Block item})return;
        if(item.Kind==TerminalBoundary.Kind){e.Handled=true;EditTerminal(item);return;}
        if(JointNetwork.Pair(item.Kind)){e.Handled=true;EditPair(item);return;}
        if(item.IsTree){e.Handled=true;OpenTree(item);return;}
        if(!CanEditBoundary(item))return;
        e.Handled=true;
        EditBoundary(item);
    }
    bool CanEditBoundary(Block item)=>BoundarySignal.IsSource(item.Kind)||item.Kind=="Pressure";
    void BoundarySummary(Block item)
    {
        var spec=BoundarySignal.Read(item.Kind,item.Parameters);
        Fields.Children.Add(new TextBlock{Text=spec.Summary,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(5,8,5,8)});
        if(spec.Value!=null)return;
        try{
            var data=spec.Samples(!ZeroSolver.Applies(graph)?null:BoundaryPorts.Period(graph));
            double lo=data.Min(p=>p[1]),hi=data.Max(p=>p[1]),scale=BoundarySignal.Scale(spec.Unit);
            double duration=data[^1][0];
            var path=new StreamGeometry();
            using(var ctx=path.Open()){
                Point Position(double[] p)=>new(4+212*p[0]/duration,hi>lo?8+62*((hi-p[1])/(hi-lo)):39);
                ctx.BeginFigure(Position(data[0]),false,false);
                for(int i=1;i<data.Length;i++)ctx.LineTo(Position(data[i]),true,false);
            }
            path.Freeze();
            var preview=new Canvas{Width=220,Height=78,Background=Brushes.Transparent};
            preview.Children.Add(new System.Windows.Shapes.Path{Data=path,Stroke=(Brush)FindResource("Brand"),StrokeThickness=2});
            Fields.Children.Add(new Border{CornerRadius=new CornerRadius(8),Background=new SolidColorBrush(Color.FromRgb(246,249,255)),
                Child=new Viewbox{Child=preview,Stretch=Stretch.Uniform,MaxHeight=100},ToolTip="双击模块编辑波形"});
            Fields.Children.Add(new TextBlock{Text=$"{duration:G6} s   ·   {lo/scale:G5} – {hi/scale:G5} {spec.Unit}",
                TextWrapping=TextWrapping.Wrap,FontSize=12,Foreground=(Brush)FindResource("Muted"),Margin=new Thickness(5,6,5,12)});
        }catch(Exception ex){
            Fields.Children.Add(new TextBlock{Text=ex.Message,TextWrapping=TextWrapping.Wrap,Foreground=Brushes.Firebrick,Margin=new Thickness(5,4,5,8)});
        }
    }
    void EditBoundary(Block item)
    {
        if(active!=null||invalidField||!graph.Nodes.Contains(item))return;
        Tree.SelectedItem=item;
        try{
            var editor=item;
            if(item.Kind=="Pressure"){
                double value=BoundarySignal.Number(item.Parameters["P"]!.ToJsonString());
                editor=new Block(item.Id,"BC_pressure",item.Location,(BoundarySignal.Default("BC_pressure") with {Value=value}).Encode());
            }
            var dialog=new BoundaryDialog(this,editor,BoundaryPorts.Period(graph),!ZeroSolver.Applies(graph));
            if(dialog.ShowDialog()==true&&dialog.Result!=null)ApplyBoundary(item,dialog.Result);
        }catch(Exception ex){Message(ex.Message,true);}
    }
    void ApplyBoundary(Block item,JsonObject parameters)
    {
        // Upgrade legacy scalar Pressure on explicit edit only, retaining its
        // endpoints and history. Validate the complete snapshot before binding.
        var doc=graph.EditorDocument();
        var node=doc["nodes"]!.AsArray().Single(n=>n!["id"]!.ToString()==item.Id)!;
        if(item.Kind=="Pressure")node["type"]="BC_pressure";
        node["params"]=parameters.DeepClone();
        var replacement=graph.WithDocument(doc);
        if(history.Current.SequenceEqual(replacement.Export()))return;
        BindGraph(replacement,item.Id);RecordEdit();
    }
    void LoopExample(object sender,RoutedEventArgs e)
    {
        if(active==null&&Discard())LoadGraph(ZeroSolver.Example(),null);
    }
    void ShowExamples(object sender,RoutedEventArgs e)
    {
        var button=(Button)sender;
        if(button==FileMenu)PopulateRecent();
        foreach(var item in button.ContextMenu.Items.OfType<MenuItem>().Where(i=>i.IsCheckable))
            item.IsChecked=Equals(item.Tag,graph.Solver);
        button.ContextMenu.PlacementTarget=button;
        button.ContextMenu.Placement=PlacementMode.Bottom;
        button.ContextMenu.IsOpen=true;
    }
    void PickWire(object sender,MouseButtonEventArgs e)
    {
        if(active!=null||sender is not FrameworkElement {DataContext:Link link})return;
        if(!Links.Items.Contains(link))Tree.SelectedItem=graph.Nodes.First(n=>n.Id==link.Source.Id);
        Links.SelectedItem=link;Links.ScrollIntoView(link);e.Handled=true;
        if(Keyboard.Modifiers==ModifierKeys.Alt)graph.Disconnect.Execute(link);
    }
    void ZoomIn(object sender,RoutedEventArgs e)=>Editor.ZoomIn();
    void ZoomOut(object sender,RoutedEventArgs e)=>Editor.ZoomOut();
    void ViewLog(bool errors,bool toggle=false)
    {
        bool close=toggle&&LogPane.IsVisible&&(Errors.IsVisible==errors);
        LogPane.Visibility=close?Visibility.Collapsed:Visibility.Visible;
        Errors.Visibility=errors?Visibility.Visible:Visibility.Collapsed;
        Log.Visibility=errors?Visibility.Collapsed:Visibility.Visible;
        if(!close)(errors?Errors:Log).ScrollToEnd();
    }
    void ToggleLog(object sender,RoutedEventArgs e)=>ViewLog(false,true);
    void ToggleErrors(object sender,RoutedEventArgs e)=>ViewLog(true,true);
    void PreviewVisible(bool show)
    {
        ResultPane.Visibility=show?Visibility.Visible:Visibility.Collapsed;
        ToggleResult.Visibility=DetailButton.Visibility=displayed==null?Visibility.Collapsed:Visibility.Visible;
        ToggleResult.Content=show?"收起":"展开";
    }
    void ResizePreview(object sender,DragDeltaEventArgs e)
    {
        ResultPane.Height=Math.Clamp(ResultPane.ActualHeight-e.VerticalChange,220,ResultPane.MaxHeight);
    }
    void ResetPreviewHeight(object sender,MouseButtonEventArgs e)=>ResultPane.Height=248;
    void TogglePreview(object sender,RoutedEventArgs e)=>PreviewVisible(!ResultPane.IsVisible);
    void MoreCurves(object sender,RoutedEventArgs e)=>ComparePanel.Visibility=ComparePanel.IsVisible?Visibility.Collapsed:Visibility.Visible;
    void OpenDetail(object sender,RoutedEventArgs e)=>NativeFigure.Open(this,Chart);
    void Shortcuts(object sender,KeyEventArgs e)
    {
        if(e.Handled||active!=null||e.IsRepeat||Editor.IsDragging)return;
        if(Keyboard.Modifiers==(ModifierKeys.Control|ModifierKeys.Shift)&&e.Key==Key.S){
            e.Handled=true;SaveProject(true);return;
        }
        if(Keyboard.Modifiers==ModifierKeys.Control)
        {
            if(Keyboard.FocusedElement is not TextBoxBase&&e.Key is Key.C or Key.X or Key.V or Key.A){
                if(e.Key==Key.A)Editor.SelectAll();
                else SelectionAction(e.Key==Key.C?"copy":e.Key==Key.X?"cut":"paste");
                e.Handled=true;return;
            }
            switch(e.Key){
                case Key.S: SaveProject(false);break;
                case Key.N: New(sender,e);break;
                case Key.O: Open(sender,e);break;
                case Key.G: LocateNode(sender,e);break;
                case Key.L: LocateChannel(sender,e);break;
                case Key.H: History(sender,e);break;
                case Key.F: Search.Focus();Search.SelectAll();break;
                default:return;
            }
            e.Handled=true;
        }
        else if(Keyboard.Modifiers==ModifierKeys.None)
        {
            if(e.Key==Key.Home&&Keyboard.FocusedElement is not TextBoxBase){FitLater();e.Handled=true;}
            if(e.Key==Key.F4){Settings(sender,e);e.Handled=true;}
            if(e.Key==Key.F5){Run(Start,e);e.Handled=true;}
            if(e.Key==Key.Delete&&Keyboard.FocusedElement is not TextBoxBase && Editor.IsKeyboardFocusWithin)
            {Remove(sender,e);e.Handled=true;}
        }
    }
    void ZeroSettings()
    {
        var form=new StackPanel{Margin=new Thickness(24)};
        var dialog=new Window{Owner=this,Title="0D 计算参数",Content=form,SizeToContent=SizeToContent.Height,
            Width=375,ResizeMode=ResizeMode.NoResize,WindowStartupLocation=WindowStartupLocation.CenterOwner,
            Resources=new ResourceDictionary{Source=new Uri("NativeTheme.xaml",UriKind.Relative)}};
        form.Children.Add(new TextBlock{Text="心率 (bpm)",Margin=new Thickness(0,0,0,6)});
        var hr=new TextBox{Text=graph.Settings["hr"]?.ToString()??"75"};
        form.Children.Add(hr);
        form.Children.Add(new TextBlock{Text="积分方法",Margin=new Thickness(0,15,0,6)});
        var choice=new ComboBox{ItemsSource=new[]{"backward_euler","rk4"},SelectedItem=graph.Settings["integrator"]?.ToString()??"backward_euler"};
        form.Children.Add(choice);
        TextBox Number(string title,string text)
        {
            form.Children.Add(new TextBlock{Text=title,Margin=new Thickness(0,11,0,5)});
            var entry=new TextBox{Text=text};
            form.Children.Add(entry);return entry;
        }
        var steps=Number("每拍步数",graph.Zero.Steps.ToString(CultureInfo.InvariantCulture));
        var min=Number("最少计算拍数",graph.Zero.Minimum.ToString(CultureInfo.InvariantCulture));
        var max=Number("最多计算拍数",graph.Zero.Maximum.ToString(CultureInfo.InvariantCulture));
        var tolerance=Number("周期收敛容差",graph.Zero.Tolerance.ToString("G",CultureInfo.InvariantCulture));
        form.Children.Add(new TextBlock{Text="固定拍数时将最少、最多拍数设为同一值。结果显示末拍。"+
            (graph.Settings.ContainsKey("periodic")||graph.Settings.ContainsKey("coupling")?"应用后将清除耦合专用控制项。":""),
            TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,14,0,14)});
        var ok=new Button{Content="应用",IsDefault=true,Style=(Style)FindResource("Primary")};
        form.Children.Add(ok);
        ok.Click+=(_,_)=>{
            if(!double.TryParse(hr.Text,NumberStyles.Float,CultureInfo.InvariantCulture,out var value)||!(value>0&&double.IsFinite(value)))
            {MessageBox.Show(dialog,"请填写正数心率");return;}
            if(!int.TryParse(steps.Text,out var s)||!int.TryParse(min.Text,out var low)||!int.TryParse(max.Text,out var high)||
                !double.TryParse(tolerance.Text,NumberStyles.Float,CultureInfo.InvariantCulture,out var tol))
            {MessageBox.Show(dialog,"请检查每拍步数、拍数和收敛容差");return;}
            var options=new ZeroOptions(s,low,high,tol);
            try{options.Validate();}catch(InvalidDataException ex){MessageBox.Show(dialog,ex.Message);return;}
            var next=graph.Settings.DeepClone().AsObject();
            graph.Zero=options;
            next.Remove("periodic");next.Remove("coupling");next.Remove("adaptive");
            next["hr"]=value;next["integrator"]=(string)choice.SelectedItem;
            ApplySettings(next);dialog.DialogResult=true;
        };
        dialog.ShowDialog();
    }
}

// The two tangents follow their actual contact sides. A return branch can
// therefore face left without changing its in/out meaning in the solver.
public sealed class WireGeometry : System.Windows.Data.IMultiValueConverter
{
    public object Convert(object[] values,Type targetType,object parameter,CultureInfo culture)
    {
        if(values is not [Point a,Point b,HorizontalAlignment start,HorizontalAlignment end])
            return Geometry.Empty;
        int sa=start==HorizontalAlignment.Right?1:-1,sb=end==HorizontalAlignment.Right?1:-1;
        double arm=sa==sb?Math.Clamp(Math.Abs(b.Y-a.Y)*.34,22,55):Math.Clamp(Math.Abs(b.X-a.X)*.45,18,120);
        bool reference=end==HorizontalAlignment.Center;
        var e=b+(reference?new Vector(0,8):new Vector(sb*9,0));
        StreamGeometry path=new();
        using(var c=path.Open())
        {
            c.BeginFigure(a,false,false);
            if(!reference&&sa==sb&&Math.Abs(a.X-e.X)>140&&Math.Abs(a.Y-e.Y)>96){
                double x=(sa>0?Math.Max(a.X,e.X):Math.Min(a.X,e.X))+sa*38;
                double y=(a.Y+e.Y)/2;
                c.BezierTo(new Point(x,a.Y),new Point(x,a.Y),new Point(x,y),true,true);
                c.BezierTo(new Point(x,e.Y),new Point(x,e.Y),e,true,true);
            }else c.BezierTo(a+new Vector(sa*arm,0),e+(reference?new Vector(0,arm):new Vector(sb*arm,0)),e,true,true);
            var outward=reference?new Vector(0,1):new Vector(sb,0);
            var side=new Vector(outward.Y,-outward.X)*3.4;
            c.BeginFigure(e+outward*5-side,true,true);
            c.LineTo(e-outward*3,true,true);
            c.LineTo(e+outward*5+side,true,true);
        }
        path.Freeze();
        return path;
    }
    public object[] ConvertBack(object value,Type[] types,object parameter,CultureInfo culture)=>throw new NotSupportedException();
}
