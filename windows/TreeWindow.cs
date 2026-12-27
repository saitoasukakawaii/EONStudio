using System.IO;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace EONStudio;

internal sealed partial class TreeWindow:Window
{
    readonly Graph graph;
    readonly Block tree;
    readonly JsonObject draft;
    JsonArray Vessels=>TreeModel.Vessels(draft);
    JsonObject Trial=>TreeModel.Trial(draft);
    readonly Dictionary<string,Terminal> original;
    readonly Dictionary<string,JsonObject> states;
    readonly Dictionary<string,JsonObject> initial;
    readonly TreeCanvas canvas=new();
    readonly TextBox search=new(){ToolTip="搜索血管名或 n38 等节点编号"};
    readonly ListBox list=new(){BorderThickness=new Thickness(0),HorizontalContentAlignment=HorizontalAlignment.Stretch};
    readonly ScrollViewer side=new();
    readonly StackPanel details=new(){Margin=new Thickness(12,0,15,15)};
    readonly TextBlock note=new(){VerticalAlignment=VerticalAlignment.Center,TextTrimming=TextTrimming.CharacterEllipsis};
    readonly TextBlock count=new(),percent=new(){VerticalAlignment=VerticalAlignment.Center,MinWidth=42,TextAlignment=TextAlignment.Center};
    readonly TextBox seconds=new(){Width=72},steps=new(){Width=66},dt=new(){Width=76};
    internal readonly TextBox HeartRate=new(){Width=66,ToolTip="全局心率，决定调节心拍和按周期换算的时长。已导入波形的时间轴保持原值。"};
    internal double? EditedHeartRate{
        get{
            double rate=BoundarySignal.Number(HeartRate.Text);
            if(rate<=0||!double.IsFinite(60/rate))throw new InvalidDataException("心率必须为正的有效数值");
            double previous=graph.Settings["hr"]==null?75:TreeModel.Value(graph.Settings["hr"]);
            return previous==rate?null:rate;
        }
    }
    double Beat=>EditedHeartRate is double hr?60/hr:BoundaryPorts.Period(graph);
    readonly List<Action> fields=[];
    internal RegulationEditor? Regulation {get;private set;}
    internal ComboBox? OutletPicker {get;private set;}
    readonly Stack<(JsonArray Network,JsonArray Layout)> history=new();
    List<Terminal> ports=[];
    string current="";
    bool populating;
    public JsonObject? Result{get;private set;}
    static string Id(JsonNode? v)=>v!["label"]!.ToString();
    JsonObject Vessel(string id)=>Vessels.Single(v=>Id(v)==id)!.AsObject();
    static Brush Ink(string s)=>new SolidColorBrush((Color)ColorConverter.ConvertFromString(s));
    static TextBlock Text(string s,double size=13,string color="#223953")=>new(){Text=s,FontSize=size,
        Foreground=Ink(color),VerticalAlignment=VerticalAlignment.Center,TextWrapping=TextWrapping.Wrap};
    Button Button(string label,Action action,string? style=null){
        var b=new Button{Content=label,Margin=new Thickness(2,0,2,0)};
        if(style!=null)b.Style=(Style)FindResource(style);
        b.Click+=(_,_)=>Try(action);return b;
    }
    void Tip(string text,bool error=false){
        note.Text=text;note.ToolTip=text;note.Foreground=error?Brushes.Firebrick:Ink("#426080");
    }
    void Try(Action action){try{action();}catch(Exception ex){Tip(ex.Message,true);}}
    double RunSeconds()=>HeartRate.IsReadOnly?TerminalBoundary.DurationOf(graph):BoundarySignal.Number(seconds.Text);
    static void Add(DockPanel parent,FrameworkElement item,Dock dock){DockPanel.SetDock(item,dock);parent.Children.Add(item);}
    public TreeWindow(Window owner,Graph g,Block node,string? focus=null)
    {
        Owner=owner;graph=g;tree=node;draft=node.Parameters.DeepClone().AsObject();
        original=TreeModel.Ports(Vessels).ToDictionary(p=>p.Key);
        states=TreeModel.States(draft);
        var preset=TreeModel.Trees[node.Id.Split('_')[0]];
        initial=preset!=null?TreeModel.States(preset.AsObject()):[];
        Title="1D 血管树   /   "+node.Id+"   ·   EONStudio";
        Width=Math.Min(1380,SystemParameters.WorkArea.Width-26);Height=Math.Min(850,SystemParameters.WorkArea.Height-38);
        MinWidth=Math.Min(1000,Width);MinHeight=Math.Min(610,Height);
        WindowStartupLocation=WindowStartupLocation.CenterOwner;
        FontFamily=new FontFamily("Segoe UI, Microsoft YaHei UI");FontSize=13;
        Resources=new ResourceDictionary{Source=new Uri("NativeTheme.xaml",UriKind.Relative)};
        var panel=new DockPanel{Background=Brushes.White};Content=panel;
        var head=new DockPanel{MinHeight=60,Margin=new Thickness(17,3,14,3)};
        Add(panel,head,Dock.Top);
        var apply=Button("应用到工作台",Apply,"Primary");apply.VerticalAlignment=VerticalAlignment.Center;Add(head,apply,Dock.Right);
        var cancel=Button("取消",Close);cancel.IsCancel=true;cancel.VerticalAlignment=VerticalAlignment.Center;Add(head,cancel,Dock.Right);
        var title=Text("1D   /   "+node.Id,17,"#205ACA");title.FontWeight=FontWeights.SemiBold;title.MaxWidth=210;title.ToolTip=node.Id;
        title.TextWrapping=TextWrapping.NoWrap;title.TextTrimming=TextTrimming.CharacterEllipsis;Add(head,title,Dock.Left);
        var controls=new WrapPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center};
        head.Children.Add(controls);
        void Field(string label,TextBox box,string key){
            var row=new StackPanel{Orientation=Orientation.Horizontal,Margin=new Thickness(11,2,0,2)};
            var text=Text(label,12,"#5B718C");text.Margin=new Thickness(0,0,5,0);
            controls.Children.Add(row);row.Children.Add(text);
            box.Text=key=="hr"?(g.Settings["hr"]?.ToString()??"75"):Trial[key]?.ToString()??"";
            row.Children.Add(box);
            if(key!="hr"&&HeartRate.IsReadOnly)row.Visibility=Visibility.Collapsed;
        }
        Field("心率 (次/分)",HeartRate,"hr");
        HeartRate.IsReadOnly=!TreeRun.Standalone(g);
        if(HeartRate.IsReadOnly)HeartRate.ToolTip="耦合回路请在全局计算参数中修改心率";
        HeartRate.TextChanged+=(_,_)=>{
            try{
                double beat=Beat;
                HeartRate.ClearValue(Control.ForegroundProperty);
                Regulation?.SetPeriod(beat);
                Tip($"心动周期 {beat:G6} s。已有波形保持原时间轴，需同步时请在波形编辑器点击“匹配心率”。");
            }catch(InvalidDataException e){
                HeartRate.Foreground=Brushes.Firebrick;Regulation?.SetPeriod(double.NaN);Tip(e.Message,true);
            }
        };
        Field("时长 (s)",seconds,"duration");Field("输出区间",steps,"steps");Field("最大步长 (s)",dt,"maxDt");
        seconds.ToolTip="出口负载最长 1800 s，纯波形最长 60 s。时长应超过首次阻抗更新时刻。";
        seconds.TextChanged+=(_,_)=>Regulation?.Preview();
        dt.ToolTip="有末端负载时可选，留空自动选择";
        double initialBeats=TreeModel.Value(Trial["duration"])/Beat;
        var cycles=new TextBox{Text=BoundarySignal.Format(Math.Max(1,Math.Round(initialBeats))),Width=57,Margin=new Thickness(10,0,0,0),ToolTip="周期数，按右侧按钮更新计算时长"};
        var convert=new StackPanel{Orientation=Orientation.Horizontal,Margin=new Thickness(0,2,0,2)};
        if(HeartRate.IsReadOnly){
            convert.Visibility=Visibility.Collapsed;
            controls.Children.Add(Text($"    耦合时长 {RunSeconds():G6} s    ·    在全局计算参数中修改",13,"#355F76"));
        }
        controls.Children.Add(convert);convert.Children.Add(cycles);convert.Children.Add(Button("按周期",()=>{
            double n=BoundarySignal.Number(cycles.Text);
            if(n<1||n!=Math.Truncate(n))throw new InvalidDataException("周期数须为正整数");
            seconds.Text=BoundarySignal.Format(n*Beat);Tip($"已按 {n} 个周期更新时长。输出区间为整段计算的区间总数。");
        }));
        var footer=new DockPanel{Height=34,Margin=new Thickness(14,0,12,0)};Add(panel,footer,Dock.Bottom);
        count.VerticalAlignment=VerticalAlignment.Center;count.Foreground=Ink("#647A95");Add(footer,count,Dock.Right);footer.Children.Add(note);
        var left=new DockPanel{Width=213,Margin=new Thickness(12,0,9,0)};Add(panel,left,Dock.Left);
        var label=Text("血管列表",15);label.FontWeight=FontWeights.SemiBold;label.Height=40;Add(left,label,Dock.Top);
        var find=new Grid{Margin=new Thickness(0,0,0,8)};Add(left,find,Dock.Top);
        find.Children.Add(search);
        var prompt=Text("搜索血管名或节点编号，如 n38",12,"#718AA6");
        prompt.IsHitTestVisible=false;prompt.Margin=new Thickness(8,0,0,0);find.Children.Add(prompt);
        search.TextChanged+=(_,_)=>prompt.Visibility=search.Text.Length==0?Visibility.Visible:Visibility.Collapsed;
        var filter=new ComboBox{ItemsSource=new[]{"全部血管","入口与出口","仅外接端口","仅启用调节的出口"},SelectedIndex=0,Height=31,Margin=new Thickness(0,0,0,6)};
        Add(left,filter,Dock.Top);left.Children.Add(list);
        side.Width=335;side.Content=details;side.HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled;
        side.VerticalScrollBarVisibility=ScrollBarVisibility.Auto;
        Add(panel,side,Dock.Right);
        var center=new DockPanel{Background=(Brush)FindResource("Dots")};panel.Children.Add(center);
        var bar=new StackPanel{Orientation=Orientation.Horizontal,Height=48,Background=Brushes.White};Add(center,bar,Dock.Top);
        bar.Children.Add(Button("＋ 血管",Insert));bar.Children.Add(Button("删除",Remove));
        bar.Children.Add(Button("撤销拓扑",Undo));bar.Children.Add(Button("自动排列",()=>{SaveStep();canvas.Load(Vessels,null,current);canvas.Fit();}));
        bar.Children.Add(Button("全图",canvas.Fit));bar.Children.Add(Button("定位",()=>canvas.Select(current,true)));
        bar.Children.Add(Button("−",()=>canvas.Zoom(.8)));bar.Children.Add(percent);bar.Children.Add(Button("＋",()=>canvas.Zoom(1.25)));
        center.Children.Add(canvas);
        canvas.Zoomed=z=>percent.Text=$"{z:P0}";
        canvas.Selected=id=>Try(()=>Select(id,false));canvas.BeforeMove=SaveStep;
        canvas.DoubleClicked=(id,end)=>Try(()=>OpenLoad(id,end));
        list.MouseDoubleClick+=(_,e)=>{
            if(e.OriginalSource is DependencyObject source&&ItemsControl.ContainerFromElement(list,source) is ListBoxItem {Content:VesselItem row})
                Try(()=>OpenLoad(row.Name,null));
        };
        canvas.Rewire=(a,b,c,d)=>Try(()=>Rewire(a,b,c,d));
        Filter=filter;
        search.TextChanged+=(_,_)=>RefreshList();filter.SelectionChanged+=(_,_)=>RefreshList();
        list.ItemTemplate=(DataTemplate)FindResource("VesselRow");list.ItemContainerStyle=(Style)FindResource("VesselItem");
        VirtualizingPanel.SetVirtualizationMode(list,VirtualizationMode.Recycling);
        list.SelectionChanged+=(_,_)=>{
            if(!populating&&list.SelectedItem is VesselItem { Name:string id})Try(()=>Select(id,true));
        };
        current=original.Values.FirstOrDefault(t=>t.Name==focus)?.Label??Vessels.Select(Id).FirstOrDefault(id=>id==focus)??original.Values.FirstOrDefault(t=>t.Inlet)?.Label??Id(Vessels[0]);
        Refresh(Trial["layout"] as JsonArray);
        Loaded+=(_,_)=>{Select(current,true);if(Vessels.Count<=4)canvas.Fit();};
        Tip(TreeRun.Standalone(g)&&g.Nodes.Count(n=>n.IsTree)>1?
            "联合网络 · 应用时统一各树时长、输出区间和最大步长。外部连接优先。":
            "双击末端血管查看负载示意图。拖动端点连线，拖到空白处断开。滚轮缩放，拖动背景平移。");
    }
    sealed record VesselItem(string Name,string Caption,string Ink);
    readonly ComboBox Filter;
    void RefreshList()
    {
        populating=true;var items=new List<VesselItem>();
        var links=ports.ToDictionary(p=>p.Key,Linked);
        var external=ports.Where(p=>links[p.Key]!=null).Select(t=>t.Label).ToHashSet();
        var regulated=new HashSet<string>();
        foreach(var p in ports.Where(p=>!p.Inlet)){
            if(links[p.Key] is TerminalInput bound){
                if(OutletRegulation.Active(bound.RegulationValues))regulated.Add(p.Label);
            }else if(OutletRegulation.Active(states.GetValueOrDefault(p.Key)?["load"]?["params"]))regulated.Add(p.Label);
        }
        var ends=ports.Select(t=>t.Label).ToHashSet();
        string query=search.Text.Trim();
        foreach(var v in Vessels){
            string name=Id(v);
            if(Filter.SelectedIndex==1&&!ends.Contains(name)||Filter.SelectedIndex==2&&!external.Contains(name)||
               Filter.SelectedIndex==3&&!regulated.Contains(name))continue;
            var sn="n"+v!["sn"];var tn="n"+v["tn"];
            if(!name.Contains(query,StringComparison.OrdinalIgnoreCase)&&query!=sn&&query!=tn&&query!=""+v["tn"]&&query!=""+v["sn"])continue;
            string? kind=states.GetValueOrDefault(name+".out")?["load"]?["kind"]?.ToString();
            string tag=kind switch {"singleTree"=>"小血管树","multiWK"=>"多支路 WK","R" or "RC" or "RCR" or "RCRL"=>kind,_=>"边界"};
            string badge=external.Contains(name)?"外接":ends.Contains(name)?tag:"";
            if(regulated.Contains(name))badge+=" · 调节";
            items.Add(new(name,sn+"  →  "+tn+(badge==""?"":"  ·  "+badge),
                regulated.Contains(name)?"#00766B":external.Contains(name)?"#7D47AA":"#53708B"));
        }
        list.ItemsSource=items;list.SelectedItem=items.FirstOrDefault(x=>x.Name==current);
        populating=false;
    }
    TerminalInput? Linked(Terminal p)
    {
        if(!original.TryGetValue(p.Key,out var old))return null;
        var input=TreeRun.Resolve(graph,tree,old,states.GetValueOrDefault(p.Key)??new JsonObject());
        return input.Linked?input:null;
    }
    void Select(string id,bool center)
    {
        bool change=id!=current;
        if(change){
            try{Flush();}
            catch{canvas.Select(current,false);RefreshList();throw;}
        }
        current=id;canvas.Select(id,center);
        populating=true;
        var target=list.Items.OfType<VesselItem>().FirstOrDefault(row=>row.Name==id);
        list.SelectedItem=target;if(target!=null)list.ScrollIntoView(target);
        populating=false;if(change){Inspect();side.ScrollToTop();}
    }
    void Refresh(JsonArray? layout){
        ports=TreeModel.Ports(Vessels);
        count.Text=$"{Vessels.Count} 段血管   ·   {ports.Count} 个端口";
        canvas.Load(Vessels,layout,current);
        RefreshList();Inspect();
    }
    void SaveStep(){
        if(history.Count>=60){
            var recent=history.Take(59).Reverse().ToArray();
            history.Clear();foreach(var step in recent)history.Push(step);
        }
        history.Push((Vessels.DeepClone().AsArray(),canvas.Layout()));
    }
    void Undo(){
        if(!history.TryPop(out var step))return;
        draft["config"]!["network"]=step.Network;
        if(!Vessels.Any(v=>Id(v)==current))current=Id(Vessels[0]);
        Refresh(step.Layout);Tip("已撤销一次拓扑或位置修改");
    }
    internal void Rewire(string a,string side,string? b,string? target){
        Flush();var v=Vessel(a);var layout=canvas.Layout();
        int node=b==null?NewId():Vessel(b)[target!]!.GetValue<int>();
        if(v[side]!.GetValue<int>()==node)return;
        if(v[side=="sn"?"tn":"sn"]!.GetValue<int>()==node)throw new InvalidDataException("不能将同段血管的两端连在一起");
        SaveStep();v[side]=node;
        Compact();Refresh(layout);Tip(b==null?"已断开端点。请重新连接后应用。":"已更新连接，应用时将校验完整网络");
    }
    int NewId()=>1+Vessels.Max(v=>Math.Max(v!["sn"]!.GetValue<int>(),v["tn"]!.GetValue<int>()));
    void Compact(){
        var ids=Vessels.SelectMany(v=>new[]{v!["sn"]!.GetValue<int>(),v["tn"]!.GetValue<int>()}).Distinct().Order().Select((v,i)=>(v,i)).ToDictionary(p=>p.v,p=>p.i+1);
        foreach(var v in Vessels)foreach(var side in new[]{"sn","tn"})v![side]=ids[v[side]!.GetValue<int>()];
    }
    void Insert(){
        Flush();if(Vessels.Count>=256)throw new InvalidDataException("已达到 256 段上限");
        SaveStep();var layout=canvas.Layout();
        var v=Vessel(current).DeepClone().AsObject();
        int i=1;while(Vessels.Any(x=>Id(x)=="Branch"+i))i++;
        var p=layout.Single(x=>Id(x)==current)!;
        current="Branch"+i;v["label"]=current;v["sn"]=v["tn"]!.DeepClone();v["tn"]=NewId();
        v.Remove("inlet");v.Remove("outletType");
        layout.Add(new JsonObject{["label"]=current,["x"]=TreeModel.Value(p["x"])+210,["y"]=TreeModel.Value(p["y"])+72});
        Vessels.Add(v);Refresh(layout);canvas.Select(current,true);
        Tip("已从所选血管下游增加一段。请指定新增端口的边界条件。");
    }
    void Remove(){
        if(Vessels.Count==1)throw new InvalidDataException("请至少保留一段血管");
        SaveStep();var layout=canvas.Layout();Vessels.Remove(Vessel(current));current=Id(Vessels[0]);
        Compact();Refresh(layout);canvas.Select(current,true);Tip("已删除血管，可撤销拓扑");
    }
    void Flush(){
        _=Beat;
        foreach(var update in fields)update();
    }
    void Heading(string text){
        var t=Text(text,14);t.FontWeight=FontWeights.SemiBold;t.Margin=new Thickness(0,13,0,7);details.Children.Add(t);
    }
    void Numbers(JsonObject values,JsonObject specs,bool readOnly=false)
    {
        foreach(var (key,field) in specs){
            if(!values.ContainsKey(key))continue;
            string captionText=field!["label"]?.ToString()??MainWindow.FieldTitle(key,!readOnly);
            string title=string.IsNullOrEmpty(captionText)?key:captionText+"  ·  "+key;
            string unit=field["unit"]?.ToString()??MainWindow.Unit(key,!readOnly);
            if(unit.Length>0)title+="  ("+unit+")";
            var caption=Text(title,12,"#51698A");caption.Margin=new Thickness(0,6,0,3);details.Children.Add(caption);
            if(field["type"]?.ToString()=="boolean"){
                var check=new CheckBox{IsChecked=values[key]!.GetValue<bool>(),IsEnabled=!readOnly};
                details.Children.Add(check);if(!readOnly)fields.Add(()=>values[key]=check.IsChecked==true);continue;
            }
            var box=new TextBox{Text=values[key]!.ToString(),IsReadOnly=readOnly};details.Children.Add(box);
            if(readOnly)continue;
            string old=box.Text;
            fields.Add(()=>{
                if(box.Text==old)return;
                double number=BoundarySignal.Number(box.Text);
                string domain=field["domain"]?.ToString()??"";
                bool integer=key=="M"||field["type"]?.ToString()=="integer";
                if(domain=="positive"&&number<=0||domain=="nonnegative"&&number<0||integer&&(number!=Math.Truncate(number)||number is <2 or >4000))
                    throw new InvalidDataException("请检查 "+title);
                if(integer)values[key]=(int)number;else values[key]=number;
                old=box.Text;
            });
        }
    }
    void Inspect(){
        details.Children.Clear();fields.Clear();Regulation=null;OutletPicker=null;var vessel=Vessel(current);
        Heading(current);
        details.Children.Add(Text($"n{vessel["sn"]}  →  n{vessel["tn"]}    ·    血管参数采用 SI",12,"#007D77"));
        foreach(var port in ports.Where(p=>p.Label==current))Condition(port);
        GeometryActions(vessel);
        Heading("血管参数");
        string kind=vessel.ContainsKey("Rp")?"TaperedVessel1D":vessel.ContainsKey("vesselType")?"Vein1D":"Vessel1D";
        Numbers(vessel,Project.Catalog[kind]!["fields"]!.AsObject());
    }
    internal LoadDialog? LoadEditor(Terminal p){
        if(Linked(p)!=null){
            var peer=TreeRun.Peers(graph,tree.Id,original[p.Key].Name).Single();
            var block=graph.Nodes.Single(n=>n.Id==peer.Id);
            return JointNetwork.Pair(block.Kind)?LoadDialog.ForPair(this,graph,block,true):null;
        }
        var load=states.GetValueOrDefault(p.Key)?["load"];
        var kind=load?["kind"]?.ToString();
        if(!LoadDialog.Supports(kind))return null;
        return new LoadDialog(this,kind!,load!["params"]!.AsObject(),tree.Id+"."+p.Name,
            p.Label+"   ·   "+p.Name+" 出口   →   "+TreeModel.Loads[kind!]!["title"]+"   →   远端压力",
            period:Beat,duration:RunSeconds(),coupled:HeartRate.IsReadOnly);
    }
    void OpenLoad(string id,string? end){
        if(id!=current)return;
        Flush();
        foreach(var p in ports.Where(p=>p.Label==id&&(end==null||p.Inlet==(end=="sn"))).OrderBy(p=>p.Inlet)){
            var dialog=LoadEditor(p);
            if(dialog==null)continue;
            if(dialog.ShowDialog()==true){
                int updated=ApplyLoad(p,dialog);
                Inspect();RefreshList();Tip(updated>1?$"已同步 {updated} 个单端出口的卷积设置。点击“应用到工作台”保存修改。":
                    p.Name+" 负载已更新。点击“应用到工作台”保存修改。");
            }
            return;
        }
        if(end==null&&!ports.Any(p=>p.Label==id))EditShape();
    }
    internal int ApplyLoad(Terminal p,LoadDialog dialog){
        states[p.Key]["load"]!["params"]=dialog.Values.DeepClone();
        int count=1;
        if(dialog.AllSingles.IsChecked==true && states[p.Key]["load"]!["kind"]?.ToString()=="singleTree"){
            foreach(var other in ports){
                if(other.Inlet || other.Key==p.Key ||
                    states.GetValueOrDefault(other.Key)?["load"] is not JsonObject load ||
                    load["kind"]?.ToString()!="singleTree" || Linked(other)!=null)continue;
                foreach(var key in new[]{"convolution","tailTolerance"})
                    load["params"]![key]=dialog.Values[key]!.DeepClone();
                count++;
            }
        }
        return count;
    }
    void LoadButton(Terminal p,bool linked){
        var edit=Button(linked?"查看外接负载示意图":"结构示意与参数",()=>OpenLoad(p.Label,p.Inlet?"sn":"tn"),"Outline");
        edit.ToolTip="也可双击血管卡片或对应端口打开";
        edit.Margin=new Thickness(0,7,0,3);details.Children.Add(edit);
    }
    void AddRegulation(JsonObject values,Action? store=null){
        var control=new RegulationEditor(values,Beat,RunSeconds);
        Regulation=control;
        bool active=OutletRegulation.Active(values);
        control.Edited+=()=>{
            if(control.Error!=null)return;
            store?.Invoke();
            if(OutletRegulation.Active(values)!=active){active=!active;RefreshList();}
        };
        fields.Add(control.EnsureValid);
        details.Children.Add(control);
        if(HeartRate.IsReadOnly)
            details.Children.Add(Text("按全局心率分拍。仅统计已接受的耦合步，更新后的阻抗从下一步生效。",12,"#355F76"));
    }
    void Condition(Terminal p){
        Heading(p.Name+(p.Inlet?"   入口边界":"   出口边界"));
        var linked=Linked(p);
        if(linked!=null){
            var box=new StackPanel();
            box.Children.Add(Text("主画布  ·  "+linked.Origin,13,"#7345A1"));
            box.Children.Add(Text(linked.Issue??linked.Caption,12,"#544B80"));
            box.Children.Add(Text("由外部模块控制，断开后恢复树内条件。",12,"#625487"));
            details.Children.Add(new Border{Background=Ink("#F3EFFF"),CornerRadius=new CornerRadius(7),Padding=new Thickness(10),Child=box});
            var owner=TreeRun.Peers(graph,tree.Id,original[p.Key].Name).Single();
            var block=graph.Nodes.Single(n=>n.Id==owner.Id);
            if(block.Kind==TerminalBoundary.Kind){
                string label=OutletRegulation.Active(block.Parameters["params"])?"已启用":"未启用";
                details.Children.Add(Text(label+"末梢调节。双击主画布上的 "+block.Id+" 修改参数。",12,"#544B80"));
                details.Children.Add(Button("查看出口负载与调节",()=>new TerminalBoundary(this,graph,block,true).ShowDialog(),"Outline"));
            }
            if(JointNetwork.Pair(block.Kind)){
                LoadButton(p,true);
                details.Children.Add(Text((OutletRegulation.Active(block.Parameters)?"已启用":"未启用")+"末梢调节。双击画布上的 "+block.Id+" 修改配对参数。",12,"#544B80"));
            }
            if(!p.Inlet&&owner.Name=="in"&&block.Kind is "RCR" or "R"){
                var link=new JsonObject{["owner"]=block.Id};
                if(linked.RegulationValues?["regulation"] is JsonObject saved)link["regulation"]=saved.DeepClone();
                AddRegulation(link,()=>states[p.Key]["linkedRcr"]=link.DeepClone());
                details.Children.Add(Text("此处的调节只应用于外接 "+block.Id+"。断开后恢复树内设置。",12,"#544B80"));
            }
            if(Project.Catalog[block.Kind]?["fields"] is JsonObject specs){
                Heading("外接参数  ·  只读");Numbers(block.Parameters,specs,true);
            }
            return;
        }
        states.TryGetValue(p.Key,out var state);
        var choices=new Dictionary<string,string>{{"","选择边界条件"},{"BC_pressure","压力边界"},{"BC_flow","流量边界"},{"BC_velocity","速度边界"}};
        if(!p.Inlet)foreach(var (key,spec) in TreeModel.Loads)
            if(spec!["paired"]!.GetValue<bool>()==false)choices[key]=spec["title"]!.ToString();
        var kind=state?["load"]?["kind"]?.ToString()??(state==null?"":TreeModel.Source(state["unit"]!.ToString()));
        var pick=new ComboBox{ItemsSource=choices,DisplayMemberPath="Value",SelectedValuePath="Key",SelectedValue=kind,Height=31};
        if(!p.Inlet)OutletPicker=pick;
        details.Children.Add(pick);
        if(!p.Inlet&&OutletRegulation.Supports(kind))AddRegulation(state!["load"]!["params"]!.AsObject());
        if(kind=="RCRL")details.Children.Add(Text("近端 Rp 串联并联网络 C ∥ (Rd + I)，调节作用于 Rd。",12,"#34598C"));
        if(state!=null)details.Children.Add(Button("批量复制到同类端口",()=>Batch(p)));
        pick.SelectionChanged+=(_,_)=>Try(()=>{
            if(pick.SelectedValue is not string key||key==kind)return;
            try{Flush();}
            catch{pick.SelectedValue=kind;throw;}
            if(key=="")states.Remove(p.Key);
            else if(BoundarySignal.IsSource(key))states[p.Key]=BoundarySignal.Default(key).Encode();
            else{
                var load=TreeModel.Loads[key]!["defaults"]!.DeepClone();
                if(load["Pa0"]!=null)load["Pa0"]=Vessel(current)["Pd"]?.DeepClone()??10000;
                if(OutletRegulation.Supports(key)&&state?["load"]?["params"]?["regulation"] is JsonNode q)
                    load["regulation"]=q.DeepClone();
                var fallback=BoundarySignal.Default("BC_pressure").Encode();
                fallback["load"]=new JsonObject{["kind"]=key,["params"]=load};
                states[p.Key]=fallback;
            }
            if(key!=""&&state?["linkedRcr"] is JsonNode linkedSettings)states[p.Key]["linkedRcr"]=linkedSettings.DeepClone();
            Inspect();RefreshList();
        });
        if(initial.TryGetValue(p.Key,out var start))details.Children.Add(Button("恢复该端口预设",()=>{
            Flush();states[p.Key]=start.DeepClone().AsObject();Inspect();RefreshList();
        }));
        if(state==null)return;
        if(state["load"] is JsonObject load){
            var spec=TreeModel.Loads[kind]!;
            if(LoadDialog.Supports(kind))LoadButton(p,false);
            if(kind=="singleTree"){
                var mode=load["params"]!["convolution"]?.ToString()=="impedance"?"阻抗 Z":"导纳 Y";
                var history=load["params"]!["tailTolerance"] is JsonNode t && TreeModel.Value(t)>0?
                    $"自适应截断 {TreeModel.Value(t):G3}":"完整历史";
                if(HeartRate.IsReadOnly)history="耦合步历史自动保留";
                details.Children.Add(Text($"{mode} 卷积   ·   {history}",12,"#34598C"));
            }
            Numbers(load["params"]!.AsObject(),spec["fields"]!.AsObject());
            if(load["params"]!["sections"] is JsonArray sections){
                int index=0;
                foreach(var part in sections){
                    Heading("支路 "+(++index));Numbers(part!.AsObject(),spec["section"]!.AsObject());
                }
            }
        }else{
            var signal=TreeModel.Signal(state);
            details.Children.Add(Text(signal.Summary,12,"#34598C"));
            var edit=Button("编辑边界与波形",()=>{
                Flush();
                var node=new Block(p.Name,kind,new Point(),signal.Encode());
                node.Parameters=state.DeepClone().AsObject();node.Parameters.Remove("auto");node.Parameters.Remove("linkedRcr");
                var dlg=new BoundaryDialog(this,node,Beat,true);
                if(dlg.ShowDialog()==true){
                    states[p.Key]=dlg.Result!;
                    if(state["linkedRcr"] is JsonNode linkedSettings)states[p.Key]["linkedRcr"]=linkedSettings.DeepClone();
                    Inspect();
                }
            },"Outline");
            edit.Margin=new Thickness(0,7,0,3);details.Children.Add(edit);
        }
    }
    internal JsonObject Snapshot()
    {
        Flush();TreeModel.ValidateTopology(Vessels);
        var keys=ports.Select(t=>t.Key).ToHashSet();
        foreach(var old in original.Values)
            if(!keys.Contains(old.Key)&&Linked(old)!=null)
                throw new InvalidDataException(old+" 仍连接主画布，请先断开外接模块");
        foreach(var v in Vessels){
            foreach(var (suffix,flag) in new[]{(".in","inlet"),(".out","outletType")}){
                if(keys.Contains(Id(v)+suffix))v![flag]="external";else v!.AsObject().Remove(flag);
            }
        }
        var rows=new JsonArray();
        foreach(var p in ports){
            if(!states.TryGetValue(p.Key,out var state))throw new InvalidDataException("请为新端口设置边界  "+p);
            rows.Add(new JsonArray(p.Key,state.DeepClone()));
        }
        Trial["states"]=rows;Trial["layout"]=canvas.Layout();
        Trial["duration"]=BoundarySignal.Number(seconds.Text);
        double intervals=BoundarySignal.Number(steps.Text);
        if(intervals!=Math.Truncate(intervals)||intervals is <1 or >10000)throw new InvalidDataException("输出区间数需为 1–10000 的整数");
        Trial["steps"]=(int)intervals;
        Trial["maxDt"]=string.IsNullOrWhiteSpace(dt.Text)?"":BoundarySignal.Format(BoundarySignal.Number(dt.Text));
        if(dt.Text.Trim()!=""&&BoundarySignal.Number(dt.Text)<=0)throw new InvalidDataException("最大步长须为正数");
        TreeModel.Validate(draft,false);
        return draft;
    }
    void Apply(){Result=Snapshot();DialogResult=true;}
    internal TreeCanvas Diagram=>canvas;
}
