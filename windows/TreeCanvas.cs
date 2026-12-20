using System.Globalization;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace EONStudio;

// One retained drawing for the whole network. Mouse movement never serializes a
// project, fits an input signal, or creates per-vessel WPF controls.
internal sealed class TreeCanvas:FrameworkElement
{
    const double W=164,H=46;
    readonly record struct Segment(string Label,int Start,int End);
    readonly Dictionary<string,Point> positions=[];
    readonly Dictionary<string,DrawingGroup> labels=[];
    Segment[] segments=[];
    string[] hitOrder=[];
    (string From,string To)[] links=[];
    readonly DrawingGroup scene=new();
    readonly Dictionary<string,TranslateTransform> shifts=[];
    readonly Dictionary<string,DrawingGroup> cards=[];
    readonly DrawingCollection normalCard,selectedCard;
    readonly Dictionary<string,List<(string From,string To,GeometryDrawing Line)>> attached=[];
    readonly MatrixTransform view=new();
    readonly DrawingVisual drawing=new();
    readonly DrawingVisual overlay=new();
    readonly Brush blue=Paint("#2563EB"),ink=Paint("#203755"),teal=Paint("#007D77"),muted=Paint("#657E9D"),tint=Paint("#EFF5FF");
    readonly Pen wire=new(Paint("#91AAC8"),1.8),outline=new(Paint("#C7D7EA"),1.1),focus=new(Paint("#2563EB"),2);
    static Brush Paint(string s){var b=new SolidColorBrush((Color)ColorConverter.ConvertFromString(s));b.Freeze();return b;}
    public Action<string>? Selected;
    public Action<string,string?>? DoubleClicked;
    public Action<string,string,string?,string?>? Rewire;
    public Action? BeforeMove;
    public Action<double>? Zoomed;
    public string Current {get;private set;}="";
    string? moving,end;
    Point last,origin;
    bool moved,pan;
    double zoom=1;
    Vector offset;
    protected override int VisualChildrenCount=>2;
    protected override Visual GetVisualChild(int index)=>index==0?drawing:overlay;
    public TreeCanvas()
    {
        DrawingCollection Face(bool on){
            var face=new DrawingCollection{
                new GeometryDrawing(on?tint:Brushes.White,on?focus:outline,new RectangleGeometry(new Rect(0,0,W,H),8,8)),
                new GeometryDrawing(on?blue:muted,null,new EllipseGeometry(new Point(0,H/2),5,5)),
                new GeometryDrawing(teal,null,new EllipseGeometry(new Point(W,H/2),5,5))};
            face.Freeze();return face;
        }
        normalCard=Face(false);selectedCard=Face(true);
        ClipToBounds=true;Focusable=true;
        AddVisualChild(drawing);AddVisualChild(overlay);
        drawing.Transform=view;overlay.Transform=view;
        using(var d=drawing.RenderOpen())d.DrawDrawing(scene);
        MouseWheel+=(_,e)=>{Zoom(e.Delta>0?1.15:1/1.15,e.GetPosition(this));e.Handled=true;};
        MouseDown+=Down;MouseMove+=Move;MouseUp+=Up;
        LostMouseCapture+=(_,_)=>{moving=end=null;pan=false;Cursor=Cursors.Arrow;using var c=overlay.RenderOpen();};
    }
    protected override void OnRender(DrawingContext dc)=>dc.DrawRectangle(Brushes.Transparent,null,new Rect(RenderSize));
    Point World(Point p)=>new((p.X-offset.X)/zoom,(p.Y-offset.Y)/zoom);
    void Transform(){view.Matrix=new Matrix(zoom,0,0,zoom,offset.X,offset.Y);Zoomed?.Invoke(zoom);}
    public void Zoom(double factor,Point? anchor=null)
    {
        var p=anchor??new Point(ActualWidth/2,ActualHeight/2);
        var center=World(p);zoom=Math.Clamp(zoom*factor,.1,2.4);
        offset=(Vector)p-(Vector)center*zoom;Transform();
    }
    public void Fit()
    {
        var box=Rect.Empty;
        foreach(var p in positions.Values)box.Union(new Rect(p,new Size(W,H)));
        if(box.IsEmpty)return;
        zoom=Math.Clamp(Math.Min((ActualWidth-44)/box.Width,(ActualHeight-44)/box.Height),.1,1.25);
        offset=new((ActualWidth-box.Width*zoom)/2-box.X*zoom,(ActualHeight-box.Height*zoom)/2-box.Y*zoom);
        Transform();
    }
    public void Select(string name,bool center=false)
    {
        if(!positions.TryGetValue(name,out var p))return;
        if(Current!=name){
            string previous=Current;Current=name;
            void Highlight(string changed,bool on){
                if(!cards.TryGetValue(changed,out var card))return;
                card.Children=on?selectedCard:normalCard;
                foreach(var (from,to,line) in attached[changed]){
                    var pen=from==Current||to==Current?focus:wire;
                    if(line.Pen!=pen)line.Pen=pen;
                }
            }
            Highlight(previous,false);Highlight(name,true);
        }
        if(!center)return;
        zoom=Math.Clamp(zoom,.82,1.25);
        offset=new(ActualWidth*.38-(p.X+W/2)*zoom,ActualHeight*.5-(p.Y+H/2)*zoom);Transform();
    }
    public void Load(JsonArray vessels,JsonArray? layout,string selected)
    {
        segments=vessels.Select(v=>new Segment(v!["label"]!.ToString(),v["sn"]!.GetValue<int>(),v["tn"]!.GetValue<int>())).ToArray();
        var next=segments.ToLookup(s=>s.Start);
        links=segments.SelectMany(v=>next[v.End].Select(q=>(v.Label,q.Label))).ToArray();
        positions.Clear();labels.Clear();
        var columns=new List<List<Segment>>();var seen=new HashSet<string>();
        void Place(Segment v,int level){
            if(!seen.Add(v.Label))return;
            if(columns.Count==level)columns.Add([]);
            columns[level].Add(v);
            foreach(var q in next[v.End])Place(q,level+1);
        }
        var outputs=segments.Select(s=>s.End).ToHashSet();
        foreach(var v in segments.Where(s=>!outputs.Contains(s.Start)).Concat(segments))Place(v,0);
        for(int i=0;i<columns.Count;i++)for(int j=0;j<columns[i].Count;j++)
            positions[columns[i][j].Label]=new(i*224,(j-(columns[i].Count-1)/2d)*78);
        if(layout!=null)foreach(var row in layout){
            string id=row!["label"]!.ToString();
            double x=TreeModel.Value(row["x"]),y=TreeModel.Value(row["y"]);
            if(positions.ContainsKey(id)&&Math.Abs(x)<1e6&&Math.Abs(y)<1e6)positions[id]=new(x,y);
        }
        foreach(var s in segments)labels[s.Label]=Text(s);
        hitOrder=positions.Keys.Reverse().ToArray();
        Current=selected;Redraw();
    }
    public JsonArray Layout()=>new(positions.Select(p=>(JsonNode)new JsonObject{["label"]=p.Key,["x"]=p.Value.X,["y"]=p.Value.Y}).ToArray());
    DrawingGroup Text(Segment v)
    {
        var group=new DrawingGroup();
        using(var dc=group.Open()){
            var face=new Typeface("Segoe UI");
            FormattedText Make(string text,Brush brush,double size)=>new(text,CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight,face,size,brush,VisualTreeHelper.GetDpi(this).PixelsPerDip)
                {MaxTextWidth=W-28,MaxLineCount=1,Trimming=TextTrimming.CharacterEllipsis};
            dc.DrawText(Make(v.Label,ink,13),new(14,5));
            dc.DrawText(Make($"n{v.Start}    →    n{v.End}",teal,11),new(14,24));
        }
        group.Freeze();return group;
    }
    Point Tip(string label,string side)=>positions[label]+new Vector(side=="sn"?0:W,H/2);
    static void Curve(DrawingContext dc,Point a,Point b,Pen pen)=>dc.DrawGeometry(null,pen,CurvePath(a,b));
    static StreamGeometry CurvePath(Point a,Point b){
        double arm=Math.Clamp(Math.Abs(b.X-a.X)*.45,26,90);
        var path=new StreamGeometry();
        using(var c=path.Open()){
            c.BeginFigure(a,false,false);c.BezierTo(a+new Vector(arm,0),b-new Vector(arm,0),b,true,true);
        }
        path.Freeze();return path;
    }
    void Redraw()
    {
        shifts.Clear();attached.Clear();cards.Clear();
        using var dc=scene.Open();
        foreach(var name in positions.Keys)attached[name]=[];
        foreach(var (from,to) in links){
            var line=new GeometryDrawing(null,from==Current||to==Current?focus:wire,CurvePath(Tip(from,"tn"),Tip(to,"sn")));
            attached[from].Add((from,to,line));attached[to].Add((from,to,line));
            dc.DrawDrawing(line);
        }
        foreach(var (name,p) in positions){
            bool on=name==Current;
            var face=cards[name]=new DrawingGroup{Children=on?selectedCard:normalCard};
            dc.PushTransform(shifts[name]=new TranslateTransform(p.X,p.Y));
            dc.DrawDrawing(face);dc.DrawDrawing(labels[name]);
            dc.Pop();
        }
    }
    // A move touches only the translated card and its incident curves.
    void Translate(string name,Point point){
        positions[name]=point;
        shifts[name].X=point.X;shifts[name].Y=point.Y;
        foreach(var (from,to,line) in attached[name])
            line.Geometry=CurvePath(Tip(from,"tn"),Tip(to,"sn"));
    }
    (string? label,string? end) Hit(Point p)
    {
        double radius=Math.Clamp(10/zoom,7,17);
        foreach(string name in hitOrder){
            var point=positions[name];
            if(p.X<point.X-radius||p.X>point.X+W+radius||p.Y<point.Y||p.Y>point.Y+H)continue;
            double y=p.Y-point.Y-H/2,x=p.X-point.X;
            if(x*x+y*y<radius*radius)return(name,"sn");
            if((x-W)*(x-W)+y*y<radius*radius)return(name,"tn");
            if(x>=0&&x<=W)return(name,null);
        }
        return(null,null);
    }
    void Down(object sender,MouseButtonEventArgs e){
        if(e.ChangedButton is not (MouseButton.Left or MouseButton.Middle or MouseButton.Right))return;
        Focus();last=e.GetPosition(this);var hit=Hit(World(last));
        pan=hit.label==null||e.ChangedButton!=MouseButton.Left;moved=false;
        if(!pan){
            Selected?.Invoke(hit.label!);if(Current!=hit.label)return;
            if(e.ClickCount==2){e.Handled=true;DoubleClicked?.Invoke(hit.label!,hit.end);return;}
            moving=hit.label;end=hit.end;origin=positions[moving!];
        }
        Cursor=pan?Cursors.Hand:end==null?Cursors.SizeAll:Cursors.Cross;CaptureMouse();e.Handled=true;
    }
    void Move(object sender,MouseEventArgs e){
        if(!IsMouseCaptured)return;
        var p=e.GetPosition(this);var delta=p-last;
        if(!moved&&delta.Length<3)return;
        if(pan){offset+=delta;last=p;Transform();}
        else if(moving!=null){
            if(end==null){
                if(!moved)BeforeMove?.Invoke();
                Translate(moving,origin+delta/zoom);
            }else{
                using var dc=overlay.RenderOpen();
                var tip=Tip(moving,end);var target=World(p);
                if(end=="tn")Curve(dc,tip,target,focus);else Curve(dc,target,tip,focus);
            }
        }
        moved=true;
    }
    void Up(object sender,MouseButtonEventArgs e){
        if(!IsMouseCaptured)return;
        var from=moving;var side=end;var target=Hit(World(e.GetPosition(this)));
        ReleaseMouseCapture();
        if(moved&&side!=null&&from!=null&&target.label!=from&&(target.label==null||target.end!=null))
            Rewire?.Invoke(from,side,target.label,target.end);
    }
    internal (string? label,string? end) Probe(Point p)=>Hit(p);
    internal Point Anchor(string id,string side)=>Tip(id,side);
    internal void BenchmarkSelect(int count,bool rebuild){
        string saved=Current;
        for(int i=0;i<count;i++){
            var name=segments[i%segments.Length].Label;
            if(rebuild){Current=name;Redraw();}else Select(name);
        }
        Select(saved);
    }
    internal void BenchmarkDrag(string id,int frames,bool cold){
        var start=positions[id];
        for(int i=0;i<frames;i++){
            var point=start+new Vector(i%15,0);
            if(cold){
                positions[id]=point;foreach(var v in segments)labels[v.Label]=Text(v);Redraw();
            }else Translate(id,point);
        }
        Translate(id,start);
    }
}
