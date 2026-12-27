using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace EONStudio;

internal static class MixedDrivers
{
    // Build a separate, fully editable control arm, never changing the
    // current canvas or a previously archived model.
    internal static MixedPlan MatchedControl(Graph source){
        var on=Compile(source);
        if(on.Regulation.Count==0)throw new InvalidDataException("没有已启用的调节出口");
        var copy=Graph.Restore(on.Editor);
        void Disable(JsonNode? p){
            if(OutletRegulation.Active(p))p!["regulation"]!["enabled"]=false;
        }
        foreach(var n in copy.Nodes){
            if(JointNetwork.Pair(n.Kind))Disable(n.Parameters);
            if(n.Kind==TerminalBoundary.Kind)Disable(n.Parameters["params"]);
            if(n.IsTree)foreach(var s in TreeModel.States(n.Parameters).Values){
                Disable(s["load"]?["params"]);Disable(s["linkedRcr"]);
            }
        }
        var off=Compile(copy);
        if(off.Regulation.Count!=0||!JsonNode.DeepEquals(JsonNode.Parse(on.Model),JsonNode.Parse(off.Model))||
           !JsonNode.DeepEquals(on.Drivers,off.Drivers))
            throw new InvalidDataException("关闭调节改变了水力输入或驱动，对照已中止");
        var observed=on.Regulation.DeepClone().AsArray();
        foreach(var item in observed)item!["parameters"]!["enabled"]=false;
        return off with {Regulation=observed,Monitor=true};
    }

    public static MixedPlan Compile(Graph source)
    {
        if(!source.Nodes.Any(n=>n.Kind.EndsWith("1D")))throw new InvalidDataException("耦合计算需要 1D 血管");
        var regulation=new JsonArray();
        void Register(string name,string kind,JsonObject values,string? label=null){
            var options=OutletRegulation.Read(values);
            if(!options.Enabled)return;
            if(!OutletRegulation.Supports(kind))throw new InvalidDataException(name+" 不支持调节");
            regulation.Add(new JsonObject{["name"]=name,["kind"]=kind,["label"]=label??name,["parameters"]=options.Encode()});
        }
        foreach(var bed in source.Nodes.Where(n=>n.Kind==TerminalBoundary.Kind)){
            TerminalBoundary.Check(bed.Parameters);
            var peers=TreeRun.Peers(source,bed.Id,"p");
            if(peers.Count!=1)throw new InvalidDataException(bed.Id+" 需要独占一个血管出口");
            TerminalBoundary.CheckPort(source.Nodes.Single(n=>n.Id==peers[0].Id),peers[0]);
            Register(bed.Id,bed.Parameters["kind"]!.ToString(),bed.Parameters["params"]!.AsObject());
        }
        foreach(var bed in source.Nodes.Where(n=>JointNetwork.Pair(n.Kind))){
            TreeModel.CheckLoad(bed.Kind[3..],bed.Parameters);
            Register(bed.Id,bed.Kind[3..],bed.Parameters);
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
                var links=TreeRun.Peers(model,tree.Id,terminal.Name);
                if(links.Count>0){
                    if(states[terminal.Key]["linkedRcr"] is JsonObject linked&&OutletRegulation.Active(linked)&&
                       links.Any(p=>p.Id==linked["owner"]?.ToString())){
                        var owner=model.Nodes.Single(b=>b.Id==links[0].Id);
                        if(terminal.Inlet||links.Count!=1||links[0].Name!="in"||owner.Kind is not ("R" or "RCR")||
                           TreeRun.Peers(model,owner.Id,"in").Count!=1)
                            throw new InvalidDataException(tree.Id+"."+terminal.Name+" 需要独占 R 或 RCR 的入口");
                        Register(owner.Id,owner.Kind,linked);
                    }
                    continue;
                }
                var end=tree.Terminals.Single(t=>t.Name==terminal.Name);
                var state=states[terminal.Key];
                if(state["load"] is not JsonObject load){
                    var marker=new Block(Unique("Drive"),"Pressure",new());
                    AddDirect(source,drivers,marker.Id,state);
                    model.Nodes.Add(marker);model.Edges.Add(new(end,marker.Left));continue;
                }
                if(terminal.Inlet)throw new InvalidDataException(tree.Id+"."+terminal.Name+" 入口不能使用末梢负载");
                TerminalBoundary.Check(load);
                var kind=load["kind"]!.ToString();
                string id=Unique("Terminal");
                Register(id,kind,load["params"]!.AsObject(),tree.Id+"."+terminal.Name);
                if(kind is not ("R" or "RCR")){
                    var bed=new Block(id,TerminalBoundary.Kind,new(),load);
                    model.Nodes.Add(bed);model.Edges.Add(new(end,bed.Left));continue;
                }
                double V(string key)=>TreeModel.Value(load["params"]![key]);
                double factor=133.322387415e6,pout=V("Pout");
                var values=new JsonObject();
                if(kind=="R"){values["R"]=V("R")/factor;values["K"]=0d;}
                else{
                    double pc=pout+(V("Pa0")-pout)*V("Rd")/(V("Rp")+V("Rd"));
                    values["Rp"]=V("Rp")/factor;values["Rd"]=V("Rd")/factor;values["C"]=V("C")*factor;
                    values["Vinit"]=pc*V("C")*1e6;values["V0"]=0d;values["Pext"]=0d;
                }
                var branch=new Block(id,kind,new(),values);
                var sink=new Block(Unique("Reference"),"Pressure",new(),new(){["P"]=pout/133.322387415});
                model.Nodes.Add(branch);model.Nodes.Add(sink);
                model.Edges.Add(new(end,branch.Left));model.Edges.Add(new(branch.Right!,sink.Left));
            }
        }
        var doc=JsonNode.Parse(model.Export(true))!.AsObject();
        foreach(var n in doc["nodes"]!.AsArray().Where(n=>n!["type"]!.ToString()==TerminalBoundary.Kind))
            n!["params"]!["params"]!.AsObject().Remove("regulation");
        foreach(var n in doc["nodes"]!.AsArray().Where(n=>JointNetwork.Pair(n!["type"]!.ToString())))
            n!["params"]!.AsObject().Remove("regulation");
        foreach(var n in doc["nodes"]!.AsArray().Where(n=>n!["type"]!.ToString()==TreeModel.Kind))
            n!["params"]!.AsObject().Remove("trial");
        var data=JsonSerializer.SerializeToUtf8Bytes(doc);
        Project.Check(data,true);
        if(regulation.Count!=0&&TreeRun.Standalone(source))
            throw new InvalidDataException("此工程没有动态 0D 回路，请使用 1D 计算运行末梢调节");
        MixedRegulation.Check(regulation,source.Settings);
        return new(data,drivers,editor,regulation);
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
