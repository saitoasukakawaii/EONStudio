using System.Text.Json;
using System.Text.Json.Nodes;

namespace EONStudio;

static partial class Program
{
    static readonly Dictionary<string,string> Joints = new(){
        ["series"]="双树串联 · 上肢与腕部",["pairedMultiWK"]="动静脉 · 多支路 WK",
        ["pairedTree"]="动静脉 · 配对结构树",["avFork"]="动脉分叉 · 双负载回流",
        ["avWK"]="三树闭环 · 动静脉 WK",["avTree"]="三树闭环 · 配对结构树",
        ["jointLoop"]="双树与时变闭环",["loop"]="时变驱动闭环",
        ["heartRegulated"]="四腔心脏与末梢调节",["heartControl"]="四腔心脏与固定末梢负载",
        ["heartSlow"]="慢调节 480 拍 · 自动间隔",["heartEvery"]="慢调节 480 拍 · 每拍检查"
    };
    static readonly Dictionary<string,string> Benchmarks = new(){
        ["Matthys37-12"]="Matthys37 · 12 拍入口总阻力",
        ["Willis33-2"]="Willis33 · 完整环 2 拍快速试算",
        ["JCJ58-ref"]="JCJ58 · 原压力参考",
        ["JCJ58-Emid"]="JCJ58 · 原压力参考与逐段等效壁刚度",
        ["JCJ58-raw"]="JCJ58 · 零参考对照",
        ["JCJ58-DC"]="JCJ58 · 零参考下匹配总阻力"
    };
    static Graph Example(string key) => key switch{
        "empty"=>new Graph(),
        "default"=>ZeroSolver.Example(),
        "boundary"=>BoundaryPorts.Example(),
        "pulse" or "fork"=>Graph.Load(Project.Asset(key+".eon")),
        _ when Joints.ContainsKey(key)=>CanvasExamples.JointExample(key),
        _ when key.StartsWith("Willis33/",StringComparison.Ordinal)=>WillisModels.WillisTrial(key["Willis33/".Length..]),
        _ when key=="RegulatedOutlets"||Benchmarks.ContainsKey(key)||TreeModel.Trees[key]!=null=>CanvasExamples.TreeSample(key),
        _ when key.StartsWith("zero/") && ZeroModels.Examples[key[5..]] is JsonObject example=>ZeroModels.Import(example),
        _=>throw new InvalidDataException("未找到示例工程 "+key)
    };
    static object Library()
    {
        List<object> examples=[];
        void Add(string key,string title,string group)=>examples.Add(new {key,title,group});
        Add("default","左心室与体循环","0D");
        Add("boundary","时变流量与参考压力","0D");
        Add("RegulatedOutlets","末梢调节 · 双出口","1D");
        foreach(var (name,model) in ZeroModels.Examples){
            string label=name switch{"cuff_arm"=>"上臂袖带","cuff_wrist"=>"腕部袖带","mynard"=>"Mynard 四腔心",_=>model?["title"]?.ToString()??name};
            Add("zero/"+name,label,"0D 示例库");
        }
        foreach(var (name,data) in TreeModel.Trees)
            Add(name,name=="ADAN77"?"ADAN77 与 RCR · n38":data!.Str("title"),"1D");
        foreach(var (name,title) in Joints)Add(name,title,name is "series" or "pairedTree" or "pairedMultiWK"?"1D":"0D–1D");
        foreach(var (name,title) in Benchmarks)Add(name,title,"1D 对照");
        foreach(var row in WillisModels.WillisCases.Value)
            examples.Add(new {key="Willis33/"+row.Id,title="Willis33 · "+row.Title+" · 10 拍",group="Willis33",row.MeanMlS});
        Add("pulse","脉动输入","0D–1D");
        Add("fork","动脉分叉","0D–1D");
        var modules=Project.Kinds.Concat(TreeModel.Trees.Select(t=>t.Key)).Select(kind=>{
            var icon=ModuleIcon.For(kind);
            string group=TreeModel.Trees[kind]!=null?"血管树":kind.StartsWith("BC_")||kind=="Ground"?"边界与负载":
                kind.EndsWith("1D")?"1D 血管":kind.StartsWith("Z_")?"0D 扩展":"0D 模块";
            return new {kind,icon.Title,icon.Ink,group,fields=Project.Entry(kind)?["fields"]};
        });
        var boundaries=new[]{"BC_flow","BC_pressure","BC_velocity"}.ToDictionary(k=>k,k=>BoundarySignal.Units(k));
        return new {modules,examples,boundaries,providers=AssistantList(),experiments=Experiments(),methods=BoundarySignal.Methods,loads=TreeModel.Loads,
            adaptive=VariableStep.Defaults(),tools=RuntimeFiles.Bundled,
            regulation=new OutletRegulation().Encode(),
            adjustable=TreeModel.Loads.Select(k=>k.Key).Where(OutletRegulation.Supports)};
    }
    static IEnumerable<Port> Contacts(Block b){
        if(b.NoHydraulicPorts)yield break;
        if(b.IsTree){foreach(var port in b.Terminals)yield return port;yield break;}
        yield return b.Left;
        yield return b.Output;
        if(b.Reference!=null)yield return b.Reference;
    }
    static object Workspace(Graph graph)
    {
        graph.Orient();
        var state=new {format="eon-studio-workspace",version=1,solver=graph.Solver,
            zero=graph.Zero.Values(),canvas=graph.EditorDocument()};
        var blocks=graph.Nodes.Select(b=>{
            var units=b.Parameters.ToDictionary(k=>k.Key,k=>ParameterUnits.Unit(k.Key,b.Kind.EndsWith("1D")));
            var terminals=b.IsTree?TreeModel.Ports(TreeModel.Vessels(b.Parameters)).ToDictionary(t=>t.Name):null;
            var states=b.IsTree?TreeModel.States(b.Parameters):null;
            var ports=Contacts(b).Select(p=>{
                var t=terminals?.GetValueOrDefault(p.Name);
                var boundary=t==null?null:TreeRun.Resolve(graph,b,t,states![t.Key]);
                var peer=t==null?null:TreeRun.Peers(graph,b.Id,p.Name).SingleOrDefault();
                var owner=peer==null?null:graph.Nodes.Single(n=>n.Id==peer.Id);
                var linkedOwner=peer?.Name=="in"&&!p.Inlet&&owner?.Kind is "RCR" or "R"?owner.Id:null;
                return new {p.Name,p.Hint,p.Inlet,side=p.Side.ToString(),p.Mirror,t?.Key,
                    boundary?.Origin,boundary?.Caption,boundary?.Issue,owner=owner?.Id,ownerKind=owner?.Kind,
                    linkedOwner,regulated=OutletRegulation.Active(boundary?.RegulationValues)};
            }).ToArray();
            return new {b.Id,b.Kind,b.Icon.Title,b.Icon.Ink,b.TreeTitle,b.Width,b.Height,ports,units,
                equations=ModuleEquations.For(b.Kind,b.Parameters)};
        }).ToArray();
        var wires=graph.Edges.Select(e=>new {from=e.Source.Endpoint(),to=e.Target.Endpoint(),
            left=e.Source.Side.ToString(),right=e.Target.Side.ToString()});
        return new {state,blocks,wires,route=graph.Route};
    }
    static Graph Edit(Graph g,JsonObject r)
    {
        Block Node(string id)=>g.Nodes.Single(b=>b.Id==id);
        Port Endpoint(JsonNode id)=>Contacts(Node(id.Str("node"))).First(p=>p.Name==id.Str("port"));
        switch(r["op"]?.ToString()){
            case "add":{
                string kind=r.Str("kind");
                Point point=new(r.Num("x"),r.Num("y"));
                if(TreeModel.Trees[kind]!=null){CanvasExamples.AddTree(g,kind,point);break;}
                if(!Project.Kinds.Contains(kind))throw new InvalidDataException("未知的模块 "+kind);
                int n=1;while(g.Nodes.Any(b=>b.Id==kind+n))n++;
                g.Nodes.Add(new(kind+n,kind,point));break;
            }
            case "tree":{
                var tree=Node(r.Str("id"));
                var data=r["params"]!.AsObject();
                TreeModel.Validate(data,false);
                foreach(var state in TreeModel.States(data).Values)
                    if(state["load"] is JsonObject load && load.Str("kind") is "singleTree" or "multiWK")
                        TreeModel.CheckLoad(load.Str("kind"),load["params"]!.AsObject());
                g=g.ReplaceTree(tree,data);break;
            }
            case "link":{
                Port a=Endpoint(r["a"]!),b=Endpoint(r["b"]!);
                if(a.Id==b.Id||g.Edges.Any(e=>(e.A.Label==a.Label&&e.B.Label==b.Label)||(e.A.Label==b.Label&&e.B.Label==a.Label)))
                    throw new InvalidDataException("不可连接同一模块或重复布线");
                BoundaryPorts.Check(g,a,b);
                g.Edges.Add(new(a,b));break;
            }
            case "unlink":g.Edges.RemoveAt(r["index"]!.GetValue<int>());break;
            case "delete":foreach(string id in r["ids"]!.Deserialize<string[]>()!)g.Delete(Node(id));break;
            case null or "check":break;
            default: throw new InvalidDataException("未知编辑命令");
        }
        return Graph.Restore(g.Export());
    }
    static object Signal(JsonObject r)
    {
        var signal=BoundarySignal.Read(r.Str("kind"),r["params"]!.AsObject());
        var target=r["unit"]?.GetValue<string>()??signal.Unit;
        if(!BoundarySignal.Units(r.Str("kind")).Contains(target))throw new InvalidDataException("该信号不支持此单位");
        double factor=BoundarySignal.Scale(signal.Unit)/BoundarySignal.Scale(target);
        double? period=r["period"]?.GetValue<double>();
        signal=signal with {Unit=target,Value=signal.Value*factor,Text=string.IsNullOrWhiteSpace(signal.Text)?"":BoundarySignal.ConvertCsv(signal.Text,factor,period)};
        var samples=signal.Samples(period).Select(pair=>new[]{pair[0],pair[1]/BoundarySignal.Scale(signal.Unit)});
        var parameters=signal.Encode();
        if(signal.Value==null && r["params"]!["repeat"] is JsonValue repeat)parameters["repeat"]=repeat.DeepClone();
        return new {parameters,samples};
    }
}
