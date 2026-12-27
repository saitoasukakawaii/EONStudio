using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
#if !STUDIO_PORTABLE
using System.Windows;
#endif

namespace EONStudio;

internal static class BoundaryPorts
{
    static bool Pressure(string kind)=>kind is "Pressure" or "BC_pressure" or "Ground";
    static bool Supply(string kind)=>Pressure(kind)||kind=="BC_flow";
    internal static double Period(Graph g)
    {
        var hr=g.Settings["hr"]?.Deserialize<double>()??75;
        if(!double.IsFinite(60/hr)||hr<=0)throw new InvalidDataException("请在计算参数中设置有效心率");
        return 60/hr;
    }
    internal static void Check(Graph g,Port a,Port b)=>Check(g.Nodes.ToDictionary(n=>n.Id),g.Edges,a,b,!ZeroSolver.Applies(g));
    static void Check(Dictionary<string,Block> nodes,IEnumerable<Link> links,Port a,Port b,bool mixed)
    {
        string Kind(Port p)=>nodes[p.Id].Kind;
        IEnumerable<Port> Peers(Port p)=>links.Where(e=>e.A.Label==p.Label||e.B.Label==p.Label)
            .Select(e=>e.A.Label==p.Label?e.B:e.A);
        if(Kind(a)==TerminalBoundary.Kind||Kind(b)==TerminalBoundary.Kind){
            if(Kind(b)==TerminalBoundary.Kind)(a,b)=(b,a);
            TerminalBoundary.CheckPort(nodes[b.Id],b);
            if(Peers(a).Any()||Peers(b).Any())throw new InvalidDataException("该出口已有负载或连线，请先断开");
            return;
        }
        if(JointNetwork.Pair(Kind(a))||JointNetwork.Pair(Kind(b))){
            if(JointNetwork.Pair(Kind(b)))(a,b)=(b,a);
            JointNetwork.CheckPort(nodes[b.Id],b,a);
            if(Peers(a).Any()||Peers(b).Any())throw new InvalidDataException("该动静脉端口已有连线");
            return;
        }
        if(nodes[a.Id].IsTree||nodes[b.Id].IsTree){
            if(nodes[b.Id].IsTree)(a,b)=(b,a);
            if(Peers(a).Any()||nodes[b.Id].IsTree&&Peers(b).Any())throw new InvalidDataException("已有外部连接，请先断开");
            if(nodes[b.Id].IsTree&&a.Inlet==b.Inlet)throw new InvalidDataException("树间连线须从出口接到入口");
            if(b.Name=="ref"||Kind(b)=="RCR"&&(a.Inlet||b.Name!="in"))throw new InvalidDataException("RCR.in 应接血管树出口，参考端不能连接血管");
            if((BoundarySignal.IsSource(Kind(b))||b.Name=="in")&&Peers(b).Any())throw new InvalidDataException(b.Label+" 已连接");
            return;
        }
        if((Kind(a)=="BC_velocity"||Kind(b)=="BC_velocity")&&!Kind(a).EndsWith("1D")&&!Kind(b).EndsWith("1D"))
            throw new InvalidDataException("速度边界仅可用于 1D 血管端口");
        if(b.Name=="ref")(a,b)=(b,a);
        if(a.Name=="ref"){
            if(Kind(a)!="C"||b.Name!="p"||!Pressure(Kind(b)))
                throw new InvalidDataException("C.ref 只能接地或接压力边界。血流支路请接 C.p。");
            if(Peers(a).Any())throw new InvalidDataException($"{a.Label} 已连接参考压力，请先断开原连线。");
            return;
        }
        // Mixed graphs use connected hydraulic nets. In/out directly wired
        // to another branch (e.g. R.out -> Vessel1D.in) is valid there.
        bool Extended(Port p)=>BoundarySignal.IsSource(Kind(p))||Kind(p)=="Ground";
        if(mixed&&!Extended(a)&&!Extended(b))return;
        if(b.Name=="p"&&(a.Name!="p"||Supply(Kind(b))))(a,b)=(b,a);
        if(a.Name!="p")throw new InvalidDataException("支路的 in 或 out 端应接到节点 p。");
        if(Kind(a)=="BC_flow"&&Peers(a).Any(p=>p.Name=="p"))
            throw new InvalidDataException("直连节点的流量源不能同时驱动其他支路。");
        if(b.Name=="p"){
            if(!Supply(Kind(a))||Kind(b) is not ("C" or "Junction"))
                throw new InvalidDataException("两个压力节点之间需要阻力等支路。");
            if(Kind(b)=="C"&&Kind(a)!="BC_flow")
                throw new InvalidDataException("参考压力请接 C.ref，向 C.p 供压请通过阻力或阀门。");
            if(Peers(b).Any(p=>p.Name=="p"))throw new InvalidDataException($"{b.Label} 已有边界源。");
            if(Kind(a)=="BC_flow"&&Peers(a).Any())throw new InvalidDataException("流量源只能直接注入一个节点。");
        }else if(Peers(b).Any())throw new InvalidDataException($"{b.Label} 只能连接一个压力节点。");
    }

    // Work on a separate execution graph. The editor keeps the original ports,
    // unit, samples and source nodes for undo, save and subsequent solves.
    internal static (Graph Model,JsonArray Drivers) Lower(Graph source,bool mixed)
    {
        var original=source.Nodes.ToDictionary(n=>n.Id);
        var used=new HashSet<string>();
        var alias=new Dictionary<string,string>();
        var omit=new HashSet<string>();
        var keep=new List<Link>();
        var checkedLinks=new List<Link>();
        var drivers=new JsonArray();
        var offsets=new Dictionary<string,double>();
        var signals=new Dictionary<string,double[][]>();
        var period=Period(source);
        foreach(var n in source.Nodes.Where(n=>BoundarySignal.IsSource(n.Kind))){
            if(n.Kind=="BC_velocity"&&(!mixed||!TreeRun.Peers(source,n.Id,"p").All(p=>original[p.Id].Kind.EndsWith("1D"))))
                throw new InvalidDataException("速度边界仅适用于 1D 血管");
            var spec=BoundarySignal.Read(n.Kind,n.Parameters);
            try{signals[n.Id]=mixed?MixedDrivers.Series(source,spec,n.Parameters,false):spec.Samples(period);}
            catch(InvalidDataException ex){throw new InvalidDataException(n.Id+" · "+ex.Message,ex);}
        }
        void Drive(string id,string kind,double[][] series)=>drivers.Add(new JsonObject{
            ["name"]=id,["kind"]=kind,["samples"]=JsonSerializer.SerializeToNode(series)});
        foreach(var line in source.Edges){
            var (a,b)=line;
            Check(original,checkedLinks,a,b,mixed);
            checkedLinks.Add(line);
            if(b.Name=="ref"||a.Name=="p"&&b.Name=="p"&&Supply(original[a.Id].Kind))(a,b)=(b,a);
            var supply=original[b.Id];
            if(a.Name=="ref"){
                omit.Add(b.Id);
                if(supply.Kind=="Ground")continue;
                var p=supply.Parameters["P"]?.Deserialize<double>()??0;
                double[][] series=signals.GetValueOrDefault(b.Id)??[[0,p],[period,p]];
                if(mixed&&!(supply.Kind=="BC_pressure"&&!supply.Parameters.ContainsKey("constant")))offsets[a.Id]=series[0][1];
                else Drive(a.Id,"reference",series);
            }else if(a.Name=="p"&&b.Name=="p"&&(!mixed||supply.Kind is "BC_pressure" or "BC_flow" or "Ground")){
                if(original[a.Id].Kind=="C"){
                    omit.Add(b.Id);
                    Drive(a.Id,"injection",signals[b.Id]);
                }else{
                    alias[a.Id]=b.Id;omit.Add(a.Id);
                }
            }else keep.Add(line);
        }
        string Resolve(Port p)=>alias.GetValueOrDefault(p.Id,p.Id);
        foreach(var link in keep){used.Add(Resolve(link.A));used.Add(Resolve(link.B));}
        var model=new Graph{Settings=source.Settings.DeepClone().AsObject(),Zero=source.Zero};
        var ports=new Dictionary<(string,string),Port>();
        foreach(var n in source.Nodes){
            if(omit.Contains(n.Id)&&!used.Contains(n.Id))continue;
            if(!used.Contains(n.Id)&&Supply(n.Kind))throw new InvalidDataException($"请将 {n.Id} 接入血流支路");
            Block copy;
            if(n.Kind=="Ground")copy=new(n.Id,"Pressure",n.Location,new(){["P"]=0d});
            else if(signals.TryGetValue(n.Id,out var series)){
                bool flow=n.Kind=="BC_flow";
                copy=new(n.Id,flow&&!mixed?"Junction":"Pressure",n.Location);
                copy.Parameters[flow&&!mixed?"Qsource":"P"]=mixed&&flow?0:series[0][1];
                if(mixed&&flow||!n.Parameters.ContainsKey("constant"))Drive(n.Id,flow?"flow":"pressure",series);
            }else copy=new(n.Id,n.Kind,n.Location,n.Parameters);
            if(offsets.TryGetValue(n.Id,out double offset))
                copy.Parameters["Pext"]=(n.Parameters["Pext"]?.Deserialize<double>()??0)+offset;
            model.Nodes.Add(copy);
            if(copy.IsTree){foreach(var p in copy.Terminals)ports[(n.Id,p.Name)]=p;continue;}
            ports[(n.Id,copy.Left.Name)]=copy.Left;
            if(copy.Right!=null)ports[(n.Id,copy.Right.Name)]=copy.Right;
        }
        Port Find(Port p)=>ports[(Resolve(p),p.Name)];
        foreach(var line in keep)model.Edges.Add(new(Find(line.A),Find(line.B)));
        return (model,drivers);
    }

    internal static byte[] Coupled(Graph g)=>MixedDrivers.Compile(g).StaticInput();
    internal static Graph Example()
    {
        var g=new Graph{Settings=new(){["hr"]=75,["integrator"]="backward_euler"}};
        Block Add(string id,string kind,int x,int y,BoundarySignal? signal=null){
            var block=new Block(id,kind,new Point(x,y),signal?.Encode());
            g.Nodes.Add(block);return block;
        }
        var flow=Add("Inlet","BC_flow",10,20,new("mL/s","spline",1,"time_s,value\n0,65\n0.13,115\n0.31,85\n0.5,60\n0.8,65",null));
        var c=Add("C1","C",240,20);
        var r=Add("R1","R",470,20);r.Parameters["R"]=1d;
        var ground=Add("GND","Ground",700,20);
        var pressure=Add("Pext","BC_pressure",10,195,new("mmHg","fourier",1,"time_s,value\n0,0\n0.2,3\n0.4,6\n0.6,3\n0.8,0",null));
        g.Edges.Add(new(flow.Output,c.Left));g.Edges.Add(new(c.Output,r.Left));
        g.Edges.Add(new(r.Right!,ground.Left));g.Edges.Add(new(pressure.Output,c.Reference!));
        return g;
    }
}

internal sealed partial class TerminalBoundary
{
    internal static void CheckPort(Block vessel,Port end){
        if(!JointNetwork.Vessel(vessel)||(vessel.IsTree?end.Inlet:end.Name!="out"))
            throw new InvalidDataException("1D 出口负载只能连接一个血管出口");
    }
}
