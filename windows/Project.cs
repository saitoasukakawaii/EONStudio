using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
#if !STUDIO_PORTABLE
using System.Windows;
#endif
using System.Windows.Input;

namespace EONStudio;

public sealed class Port(string id, string name) : INotifyPropertyChanged
{
    public string Id => id;
    public string Name => name;
    public string Label => $"{id}.{name}";
    public string Hint {get;init;}="";
    public bool Inlet {get;init;}
    public JsonObject Endpoint() => new() { ["node"] = id, ["port"] = name };
    HorizontalAlignment side=HorizontalAlignment.Left;
    public HorizontalAlignment Side
    {
        get=>side;
        internal set {if(value!=side){side=value;PropertyChanged?.Invoke(this,new(nameof(Side)));}}
    }
    // Both drawing contacts of a single pressure node share one endpoint.
    internal Port? Opposite {get;set;}
    internal bool Mirror {get;set;}
    internal bool Supply {get;set;}
    internal Port Outgoing=>!Mirror&&Opposite!=null?Opposite:this;
    internal Port Incoming=>Mirror&&Opposite!=null?Opposite:this;
    Point anchor;
    public Point Anchor
    {
        get => anchor;
        set { anchor = value; PropertyChanged?.Invoke(this, new(nameof(Anchor))); }
    }
    public event PropertyChangedEventHandler? PropertyChanged;
}

public sealed record Link(Port A, Port B)
{
    bool Reversed => A.Hint.Length>0?A.Inlet:B.Hint.Length>0?!B.Inlet:A.Name=="in"||A.Name=="ref"||B.Name=="out"||A.Name=="p"&&B.Name=="p"&&B.Supply;
    public Port Source
    {
        get{var p=Reversed?B:A;return p.Outgoing;}
    }
    public Port Target => (Reversed?A:B).Incoming;
    public string Label => $"{A.Label}  —  {B.Label}";
}

public sealed class Block:INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    internal void AlignTree(Dictionary<string,HorizontalAlignment> desired){
        var change=false;
        foreach(var port in Terminals){
            if(!desired.TryGetValue(port.Name,out var side)||port.Side==side)continue;
            var free=Terminals.LastOrDefault(p=>p.Side==side&&!desired.ContainsKey(p.Name));
            if(free!=null)free.Side=port.Side;
            port.Side=side;change=true;
        }
        if(change){
            PropertyChanged?.Invoke(this,new(nameof(West)));PropertyChanged?.Invoke(this,new(nameof(East)));
            PropertyChanged?.Invoke(this,new(nameof(Height)));
        }
    }
    public string Id { get; }
    public string Kind { get; }
    public string Label => $"{Id}   ·   {Kind}";
    public string Accent => Kind.EndsWith("1D") ? "#007C78" : Kind=="Junction" ? "#8551A0" : "#315EAE";
    public Point Location { get; set; }
    public JsonObject Parameters { get; set; }
    public ModuleIcon Icon=>ModuleIcon.For(Kind);
    public bool IsTree=>Kind==TreeModel.Kind;
    public List<Port> Terminals {get;}=[];
    public IEnumerable<Port> West=>Terminals.Where(x=>x.Side==HorizontalAlignment.Left);
    public IEnumerable<Port> East=>Terminals.Where(x=>x.Side==HorizontalAlignment.Right);
    public string TreeTitle=>IsTree?TreeModel.Vessels(Parameters).Count+" 段血管  ·  "+Terminals.Count+" 个端口":"";
    public bool NoHydraulicPorts=>ZeroModels.Special(Kind);
    public double Width=>IsTree?280:172;
    public double Height=>IsTree?76+24*Math.Max(West.Count(),East.Count()):80;
    public Port? Reference { get; }
    public Port Output { get; }
    public Port Left { get; }
    public Port? Right { get; }
    public Visibility HasRight => Right == null ? Visibility.Collapsed : Visibility.Visible;

    public Block(string id, string kind, Point position, JsonObject? values = null)
    {
        Id = id;
        Kind = kind;
        Location = position;
        if(IsTree){
            Parameters=values!.DeepClone().AsObject();
            var ends=TreeModel.Ports(TreeModel.Vessels(Parameters)).OrderByDescending(t=>t.Inlet).ToList();
            foreach(var t in ends)Terminals.Add(new(id,t.Name){Hint=t.ToString(),Inlet=t.Inlet,
                Side=Terminals.Count<(ends.Count+1)/2?HorizontalAlignment.Left:HorizontalAlignment.Right});
            Left=Output=Terminals[0];
            return;
        }
        var entry = Project.Entry(kind);
        if(kind=="C")Reference=new Port(id,"ref"){Side=HorizontalAlignment.Center};
        var ports = entry["ports"]!.AsArray();
        Left = new(id, ports[0]!.ToString());
        if (ports.Count == 2) Right = new(id, ports[1]!.ToString());
        Output=Right??new Port(id,Left.Name);
        Left.Supply=Output.Supply=BoundarySignal.IsSource(kind)||kind is "Pressure" or "Ground";
        Output.Side=HorizontalAlignment.Right;
        if(Right==null){Left.Opposite=Output;Output.Opposite=Left;Output.Mirror=true;}
        Parameters = entry["defaults"]!.DeepClone().AsObject();
        if(values!=null&&ZeroModels.Extended(kind))Parameters=new();
        if(values==null&&BoundarySignal.IsSource(kind))Parameters=BoundarySignal.Default(kind).Encode();
        if(values==null&&kind==TerminalBoundary.Kind)Parameters=TerminalBoundary.Create("RCR");
        if (values != null)
            foreach (var (k,v) in values) Parameters[k] = v?.DeepClone();
    }

    public JsonObject Export() => new()
    {
        ["id"] = Id, ["type"] = Kind, ["params"] = Parameters.DeepClone(),
        ["x"] = Location.X, ["y"] = Location.Y
    };
}

internal sealed class ActionCommand(Action<object?> action) : ICommand
{
    public event EventHandler? CanExecuteChanged { add {} remove {} }
    public bool CanExecute(object? parameter) => true;
    public void Execute(object? parameter) => action(parameter);
}

public sealed class Graph
{
    public ObservableCollection<Block> Nodes { get; } = [];
    public ObservableCollection<Link> Edges { get; } = [];
    public JsonObject Settings { get; set; } = new();
    public string Solver {get;set;}="auto";
    internal string Route=>TreeRun.Standalone(this)?"tree":ZeroSolver.Applies(this)?"zero":"mixed";
    internal void ValidateRoute(){
        if(Solver!="auto"&&Solver!=Route)
            throw new InvalidDataException("手动指定的求解器与拓扑不符。请在求解菜单切换到自动选择或修改连接。");
    }
    public ZeroOptions Zero { get; set; }=new();
    public ICommand Connect { get; }
    public ICommand Disconnect { get; }

    internal event Action? ConnectionsChanged;
    internal event Action<string>? Rejected;

    public Graph()
    {
        Connect = new ActionCommand(arg =>
        {
            if (arg is not ValueTuple<object,object> pair ||
                pair.Item1 is not Port a || pair.Item2 is not Port b || a.Id==b.Id ||
                Edges.Count>=1024 || Edges.Any(l=>(l.A.Label==a.Label && l.B.Label==b.Label)||(l.B.Label==a.Label && l.A.Label==b.Label))) return;
            try{BoundaryPorts.Check(this,a,b);}
            catch(InvalidDataException ex){Rejected?.Invoke(ex.Message);return;}
            Edges.Add(new(a,b));
            ConnectionsChanged?.Invoke();
        });
        Disconnect = new ActionCommand(arg => { if (arg is Link line && Edges.Remove(line)) ConnectionsChanged?.Invoke(); });
    }

    public static Graph Load(string path)
    {
        if(new FileInfo(path).Length>1048576)throw new InvalidDataException("工程超过 1 MiB");
        return Restore(File.ReadAllBytes(path));
    }
    internal static Graph Restore(byte[] bytes)
    {
        var (raw,doc,options,solver)=ZeroOptions.ReadDocument(bytes);
        Project.CheckEditor(raw,false);
        var result=FromDocument(doc);
        result.Zero=options;
        result.Solver=solver;
        return result;
    }

    internal Graph WithDocument(JsonObject doc)
    {
        Project.CheckEditor(JsonSerializer.SerializeToUtf8Bytes(doc),false);
        var result=FromDocument(doc);
        result.Zero=Zero;
        result.Solver=Solver;
        return result;
    }

    static Graph FromDocument(JsonObject doc)
    {
        Graph graph = new() { Settings = doc["settings"]?.AsObject() ?? new() };
        Dictionary<string,Port> ports = [];
        foreach (var n in doc["nodes"]!.AsArray())
        {
            var i = graph.Nodes.Count;
            Point position = new(n!["x"]?.GetValue<double>() ?? 180*(i%5),
                                 n["y"]?.GetValue<double>() ?? 115*(i/5));
            Block item = new(n["id"]!.ToString(), n["type"]!.ToString(), position, n["params"]?.AsObject());
            graph.Nodes.Add(item);
            if(item.IsTree){foreach(var t in item.Terminals)ports.Add(t.Label,t);continue;}
            ports.Add(item.Left.Label, item.Left);
            if(item.Reference is Port r)ports.Add(r.Label,r);
            if (item.Right is Port p) ports.Add(p.Label, p);
        }
        Port Find(JsonNode p)=>ports[p["node"]!.ToString()+"."+p["port"]!.ToString()];
        foreach (var e in doc["edges"]!.AsArray())
            graph.Edges.Add(new(Find(e!["a"]!),Find(e["b"]!)));
        return graph;
    }

    internal void Orient()
    {
        var blocks=Nodes.ToDictionary(n=>n.Id);
        var scores=Nodes.ToDictionary(n=>n.Id,n=>0d);
        foreach(var link in Edges)
        {
            var from=link.Source.Id;var to=link.Target.Id;
            var delta=blocks[to].Location.X-blocks[from].Location.X;
            // A nearby horizontal neighbor sets the port direction on a return loop.
            delta/=Math.Pow(1+Math.Abs(blocks[to].Location.Y-blocks[from].Location.Y)/80,2);
            scores[from]+=delta;
            if(link.Target.Name!="ref")scores[to]+=delta;
        }
        foreach(var n in Nodes)
        {
            if(n.IsTree){
                var desired=new Dictionary<string,HorizontalAlignment>();
                foreach(var line in Edges.Where(e=>e.A.Id==n.Id||e.B.Id==n.Id)){
                    var (local,other)=line.A.Id==n.Id?(line.A,line.B):(line.B,line.A);
                    var peer=blocks[other.Id];
                    desired[local.Name]=peer.Location.X+peer.Width/2>=n.Location.X+n.Width/2?HorizontalAlignment.Right:HorizontalAlignment.Left;
                }
                n.AlignTree(desired);continue;
            }
            var reverse=scores[n.Id]<-1;
            n.Left.Side=reverse?HorizontalAlignment.Right:HorizontalAlignment.Left;
            n.Output.Side=reverse?HorizontalAlignment.Left:HorizontalAlignment.Right;
        }
    }

    // A terminal belongs to the named vessel end, even if a topology edit renumbers all nodes.
    internal Graph ReplaceTree(Block tree,JsonObject values,double? heartRate=null)
    {
        var old=TreeModel.Ports(TreeModel.Vessels(tree.Parameters)).ToDictionary(p=>p.Name);
        var next=TreeModel.Ports(TreeModel.Vessels(values)).ToDictionary(p=>p.Key);
        var doc=EditorDocument();
        foreach(var e in doc["edges"]!.AsArray())foreach(var end in new[]{e!["a"],e["b"]}){
            if(end!["node"]!.ToString()!=tree.Id)continue;
            var key=old[end["port"]!.ToString()].Key;
            if(!next.TryGetValue(key,out var match))throw new InvalidDataException(key+" 仍连接外部模块");
            end["port"]=match.Name;
        }
        doc["nodes"]!.AsArray().Single(n=>n!["id"]!.ToString()==tree.Id)!["params"]=values.DeepClone();
        if(TreeRun.Standalone(this))foreach(var other in doc["nodes"]!.AsArray().Where(n=>n!["type"]!.ToString()==TreeModel.Kind))
            JointNetwork.ShareTime(TreeModel.Trial(values),other!["params"]!["trial"]!.AsObject());
        if(heartRate is double rate){
            doc["settings"]!["hr"]=rate;
            foreach(var other in doc["nodes"]!.AsArray().Where(n=>n!["type"]!.ToString()==TreeModel.Kind)){
                var config=other!["params"]!["config"]!;
                if(config["solver"]?["Period"]!=null)config["solver"]!["Period"]=60/rate;
            }
        }
        return WithDocument(doc);
    }

    public void Delete(Block node)
    {
        foreach (var line in Edges.Where(l => l.A.Id==node.Id || l.B.Id==node.Id).ToArray())
            Edges.Remove(line);
        Nodes.Remove(node);
    }

    internal JsonObject EditorDocument() => new()
        {
            ["version"] = 2, ["settings"] = Settings.DeepClone(),
            ["nodes"] = new JsonArray(Nodes.Select(n => (JsonNode)n.Export()).ToArray()),
            ["edges"] = new JsonArray(Edges.Select(l => (JsonNode)new JsonObject
                { ["a"] = l.A.Endpoint(), ["b"] = l.B.Endpoint() }).ToArray())
        };

    static readonly JsonSerializerOptions Indented=new(){WriteIndented=true};

    // ItemsMoved changes positions only. Preserve the previously validated parameters,
    // topology, solver and trials. Save, restore and solve still validate the full graph.
    internal byte[] LayoutSnapshot(byte[] previous)
    {
        var root=JsonNode.Parse(previous)!.AsObject();
        var canvas=root["canvas"]??root;
        var nodes=(canvas["workspace"]??canvas)["nodes"]!.AsArray();
        if(nodes.Count!=Nodes.Count)return Export();
        for(int i=0;i<nodes.Count;i++){
            var b=Nodes[i];var p=b.Location;
            if(nodes[i]!["id"]!.ToString()!=b.Id||!(Math.Abs(p.X)<=1e7&&Math.Abs(p.Y)<=1e7))return Export();
            nodes[i]!["x"]=p.X;nodes[i]!["y"]=p.Y;
        }
        var bytes=JsonSerializer.SerializeToUtf8Bytes(root,root.ContainsKey("format")?null:Indented);
        // A packed canvas can be smaller than the 1 MiB editor limit.
        if(bytes.Length>1048576||previous.Length<bytes.Length&&root.ContainsKey("format"))return Export();
        return bytes;
    }

    public byte[] Export(bool strict = false)
    {
        var doc=EditorDocument();
        var bytes = JsonSerializer.SerializeToUtf8Bytes(doc,Indented);
        Project.CheckEditor(bytes,strict,validateSamples:false);
        if(strict)return bytes;
        if(Zero!=new ZeroOptions()||Solver!="auto")return Zero.Pack(doc,Solver);
        return Nodes.Any(n=>n.IsTree)?JsonSerializer.SerializeToUtf8Bytes(TreeModel.Wrap(doc)):bytes;
    }
}
