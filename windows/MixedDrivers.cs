using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace EONStudio;

internal sealed record MixedPlan(byte[] Model,JsonArray Drivers,byte[] Editor)
{
    public byte[] StaticInput()=>Drivers.Count==0?Model:
        throw new InvalidDataException("该模型含时变或流量驱动，需要运行完整耦合任务");
}

internal static class MixedDrivers
{
    public static MixedPlan Compile(Graph source)
    {
        if(!source.Nodes.Any(n=>n.Kind.EndsWith("1D")))throw new InvalidDataException("耦合计算需要 1D 血管");
        foreach(var bed in source.Nodes.Where(n=>JointNetwork.Pair(n.Kind))){
            TreeModel.CheckLoad(bed.Kind[3..],bed.Parameters);
            foreach(var side in new[]{bed.Left,bed.Right!}){
                var peers=TreeRun.Peers(source,bed.Id,side.Name);
                if(peers.Count!=1)throw new InvalidDataException(side.Label+" 需独占一个血管端口");
                var peer=peers[0];
                JointNetwork.CheckPort(source.Nodes.Single(n=>n.Id==peer.Id),peer,side);
            }
        }
        var editor=source.Export();
        var (model,drivers)=BoundaryPorts.Lower(source,true);
        foreach(var d in drivers)d!["scope"]="0d";
        foreach(var n in source.Nodes.Where(n=>BoundarySignal.IsSource(n.Kind)||n.Kind is "Ground" or "Pressure")){
            var peers=TreeRun.Peers(source,n.Id,"p");
            if(!peers.Any(p=>source.Nodes.Single(x=>x.Id==p.Id).Kind.EndsWith("1D")))continue;
            if(peers.Count!=1)throw new InvalidDataException(n.Id+" 作为直接血管边界时只能连接一个端口");
            var original=drivers.FirstOrDefault(d=>d!["name"]!.ToString()==n.Id);
            if(original!=null)drivers.Remove(original);
            var state=BoundarySignal.IsSource(n.Kind)?n.Parameters:new BoundarySignal("mmHg","linear",1,"",
                n.Kind=="Ground"?0:TreeModel.Value(n.Parameters["P"])).Encode();
            AddDirect(source,drivers,n.Id,state);
        }
        var names=model.Nodes.Select(n=>n.Id).ToHashSet();
        string Unique(string prefix){
            int i=1;while(!names.Add(prefix+i))i++;return prefix+i;
        }
        foreach(var tree in model.Nodes.Where(n=>n.IsTree).ToArray()){
            var states=TreeModel.States(tree.Parameters);
            foreach(var terminal in TreeModel.Ports(TreeModel.Vessels(tree.Parameters))){
                if(TreeRun.Peers(model,tree.Id,terminal.Name).Count>0)continue;
                var end=tree.Terminals.Single(t=>t.Name==terminal.Name);
                var state=states[terminal.Key];
                if(state["load"] is not JsonObject load){
                    var marker=new Block(Unique("Drive"),"Pressure",new());
                    AddDirect(source,drivers,marker.Id,state);
                    model.Nodes.Add(marker);model.Edges.Add(new(end,marker.Left));continue;
                }
                if(terminal.Inlet||load["kind"]?.ToString() is not ("R" or "RCR"))
                    throw new InvalidDataException($"{tree.Id}.{terminal.Name} 需外接支路。耦合仅自动转换 R 和 RCR 负载。");
                var kind=load["kind"]!.ToString();
                double V(string key)=>TreeModel.Value(load["params"]![key]);
                double factor=133.322387415e6,pout=V("Pout");
                var values=new JsonObject();
                if(kind=="R"){values["R"]=V("R")/factor;values["K"]=0d;}
                else{
                    double pc=pout+(V("Pa0")-pout)*V("Rd")/(V("Rp")+V("Rd"));
                    values["Rp"]=V("Rp")/factor;values["Rd"]=V("Rd")/factor;values["C"]=V("C")*factor;
                    values["Vinit"]=pc*V("C")*1e6;values["V0"]=0d;values["Pext"]=0d;
                }
                var branch=new Block(Unique("Terminal"),kind,new(),values);
                var sink=new Block(Unique("Reference"),"Pressure",new(),new(){["P"]=pout/133.322387415});
                model.Nodes.Add(branch);model.Nodes.Add(sink);
                model.Edges.Add(new(end,branch.Left));model.Edges.Add(new(branch.Right!,sink.Left));
            }
        }
        var doc=JsonNode.Parse(model.Export(true))!.AsObject();
        foreach(var n in doc["nodes"]!.AsArray().Where(n=>n!["type"]!.ToString()==TreeModel.Kind))
            n!["params"]!.AsObject().Remove("trial");
        var data=JsonSerializer.SerializeToUtf8Bytes(doc);
        Project.Check(data,true);
        return new(data,drivers,editor);
    }
    static void AddDirect(Graph g,JsonArray drivers,string id,JsonObject state){
        var signal=TreeModel.Signal(state);
        var samples=Series(g,signal,state,true);
        drivers.Add(new JsonObject{["scope"]="1d",["name"]=id,["kind"]=TreeModel.Source(signal.Unit)[3..],
            ["samples"]=JsonSerializer.SerializeToNode(samples)});
    }
    // A periodic solve repeats a complete beat. A finite transient instead
    // preserves its last value at t=end, including a non-closing waveform.
    internal static double[][] Series(Graph g,BoundarySignal signal,JsonObject state,bool si)
    {
        bool periodic=g.Settings["periodic"]!=null;
        double beat=BoundaryPorts.Period(g);
        double duration=periodic?beat:g.Settings["duration_s"]==null?.02:TreeModel.Value(g.Settings["duration_s"]);
        if(!(duration>0&&double.IsFinite(duration)))throw new InvalidDataException("耦合计算时长无效");
        bool repeat=periodic||signal.Method=="fourier"||state["repeat"]?.GetValue<bool>()==true;
        var data=signal.Samples(periodic?beat:null,si:si);
        if(signal.Value!=null)return [[0,data[0][1]],[duration,data[0][1]]];
        if(repeat){
            if(Math.Abs(data[0][1]-data[^1][1])>1e-9*Math.Max(1e-12,data.Max(x=>Math.Abs(x[1]))))
                throw new InvalidDataException("重复边界须首末值相同");
            if(duration/data[^1][0]*data.Length>2000000)throw new InvalidDataException("波形重复次数过多");
        }else{
            if(data[^1][0]<duration-1e-10*duration)throw new InvalidDataException($"波形需覆盖 {duration:G8} s 的耦合计算");
            data=[..data,[data[^1][0]+Math.Max(1d,duration),data[^1][1]]];
        }
        return data;
    }
}
