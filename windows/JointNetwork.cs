using System.IO;
using System.Text.Json.Nodes;
#if !STUDIO_PORTABLE
using System.Windows;
#endif

namespace EONStudio;

// A compiled port is addressed by (block, local endpoint). Numeric node IDs
// are unique only within a tree. The original graph and its fallback trials
// remain intact when links are merged into one finite-volume network.
internal static class JointNetwork
{
    public static bool Pair(string kind)=>kind is "BC_pairedMultiWK" or "BC_pairedTree";
    public static bool Vessel(Block b)=>b.Kind.EndsWith("1D",StringComparison.Ordinal);
    public static void CheckPort(Block b,Port end,Port pair){
        if(!Vessel(b))throw new InvalidDataException("成对负载需要连接动脉出口和静脉入口");
        bool vein=b.Kind=="Vein1D",inlet=end.Name=="in";
        if(b.IsTree){
            var port=TreeModel.Ports(TreeModel.Vessels(b.Parameters)).Single(p=>p.Name==end.Name);
            vein=TreeModel.Vessels(b.Parameters).Single(v=>v!["label"]!.ToString()==port.Label)!["vesselType"]?.ToString()=="vein";
            inlet=port.Inlet;
        }
        if(pair.Name=="in"?(vein||inlet):(!vein||!inlet))
            throw new InvalidDataException(pair.Name=="in"?"负载左端接动脉出口":"负载右端接静脉入口");
    }
    internal static void ShareTime(JsonObject from,JsonObject to){
        foreach(var key in new[]{"duration","steps","maxDt"})to[key]=from[key]?.DeepClone();
    }
    internal static JsonObject Compile(Graph graph)
    {
        var by=graph.Nodes.ToDictionary(n=>n.Id);
        var all=graph.Nodes.Where(Vessel).ToArray();
        var first=all.FirstOrDefault(n=>n.IsTree);
        var trial=first==null?new JsonObject{["duration"]=graph.Settings["duration_s"]?.DeepClone()??.02,["steps"]=200,["maxDt"]=""}:TreeModel.Trial(first.Parameters);
        var neighbors=graph.Edges.Where(e=>(Vessel(by[e.A.Id])||Pair(by[e.A.Id].Kind))&&
            (Vessel(by[e.B.Id])||Pair(by[e.B.Id].Kind))).SelectMany(e=>new[]{(e.A.Id,e.B.Id),(e.B.Id,e.A.Id)}).ToLookup(x=>x.Item1,x=>x.Item2);
        var visited=new HashSet<string>();var queue=new Queue<string>();queue.Enqueue(all[0].Id);
        while(queue.TryDequeue(out var id0))if(visited.Add(id0))foreach(var id1 in neighbors[id0])queue.Enqueue(id1);
        if(all.Any(n=>!visited.Contains(n.Id)))throw new InvalidDataException("多棵血管树需要通过出口与入口或动静脉负载实际连接");
        var duration=TreeModel.Value(trial["duration"]);int steps=(int)TreeModel.Value(trial["steps"]);
        var ids=new Dictionary<string,int>();
        var parent=new List<int>{0};
        var connections=graph.Edges.SelectMany(e=>new[]{(e.A,e.B),(e.B,e.A)}).ToLookup(x=>x.Item1.Label,x=>x.Item2);
        var local=new Dictionary<string,(Block block,Terminal end,JsonObject? state)>();
        var merged=new JsonArray();
        int New(){int i=parent.Count;parent.Add(i);return i;}
        int Root(int id){while(id!=parent[id]){parent[id]=parent[parent[id]];id=parent[id];}return id;}
        foreach(var block in all){
            JsonArray segments;Dictionary<string,JsonObject> states=[];
            if(block.IsTree){
                TreeModel.Validate(block.Parameters,false);
                var control=TreeModel.Trial(block.Parameters);
                if(TreeModel.Value(control["duration"])!=duration||TreeModel.Value(control["steps"])!=steps||
                   control["maxDt"]?.ToString()!=trial["maxDt"]?.ToString())
                    throw new InvalidDataException("各树时长、区间数或步长不一致。打开一棵树应用工况，统一到所有树。");
                segments=TreeModel.Vessels(block.Parameters);
                states=TreeModel.States(block.Parameters);
            }else{
                var v=block.Parameters.DeepClone().AsObject();
                v["sn"]=1;v["tn"]=2;v["label"]=block.Id;
                if(block.Kind=="Vein1D"){v["vesselType"]="vein";v["Pd"]=0;}
                if(block.Kind=="TaperedVessel1D")v["wellBalancedArtery"]=true;
                segments=new JsonArray(v);
            }
            var numbers=new Dictionary<int,int>();
            int Number(int n){if(!numbers.ContainsKey(n))numbers[n]=New();return numbers[n];}
            foreach(var source in segments){
                var v=source!.DeepClone().AsObject();
                v["sn"]=Number(v["sn"]!.GetValue<int>());v["tn"]=Number(v["tn"]!.GetValue<int>());
                v.Remove("inlet");v.Remove("outletType");
                v["label"]="T"+(merged.Count+1)+"_"+source["label"]!.ToString()[..Math.Min(56,source["label"]!.ToString().Length)];
                merged.Add(v);
            }
            foreach(var end in TreeModel.Ports(segments)){
                string key=block.Id+"."+(block.IsTree?end.Name:end.Inlet?"in":"out");
                ids[key]=Number(end.Number);
                local[key]=(block,end,states.GetValueOrDefault(end.Key));
            }
        }
        if(merged.Count>256)throw new InvalidDataException("联合网络超过 256 段血管");
        foreach(var entry in ids){
            if(connections[entry.Key].Count()>1)throw new InvalidDataException(entry.Key+" 同时连接多个模块");
            var peer=connections[entry.Key].SingleOrDefault();
            if(peer==null||!ids.TryGetValue(peer.Label,out int right))continue;
            if(local[entry.Key].end.Inlet==local[peer.Label].end.Inlet)
                throw new InvalidDataException("血管间须出口接入口，检查 "+entry.Key);
            parent[Root(entry.Value)]=Root(right);
        }
        var compact=new Dictionary<int,int>();
        int Index(int n){int root=Root(n);if(!compact.ContainsKey(root))compact[root]=compact.Count+1;return compact[root];}
        var degree=new Dictionary<int,int>();
        foreach(var v in merged)foreach(string k in new[]{"sn","tn"}){
            int node=Index(v![k]!.GetValue<int>());v[k]=node;degree[node]=degree.GetValueOrDefault(node)+1;
        }
        foreach(var v in merged){
            if(degree[v!["sn"]!.GetValue<int>()]==1)v["inlet"]="external";
            if(degree[v["tn"]!.GetValue<int>()]==1)v["outletType"]="external";
        }
        var waves=new JsonArray();var labels=new JsonObject();
        var used=new HashSet<string>();
        var paired=new Dictionary<string,JsonObject>();
        foreach(var bed in graph.Nodes.Where(b=>Pair(b.Kind))){
            TreeModel.CheckLoad(bed.Kind[3..],bed.Parameters);
            Port Find(Port end){
                var peers=connections[end.Label].ToArray();
                if(peers.Length!=1||!ids.ContainsKey(peers[0].Label))throw new InvalidDataException(end.Label+" 需要一个血管端口");
                CheckPort(by[peers[0].Id],peers[0],end);return peers[0];
            }
            var arterial=Find(bed.Left);var venous=Find(bed.Right!);
            int a=Index(ids[arterial.Label]),b=Index(ids[venous.Label]);
            paired.Add(arterial.Label,new(){["node"]=a,["kind"]=bed.Kind[3..],["vein"]=b,["params"]=bed.Parameters.DeepClone()});
            paired.Add(venous.Label,new(){["node"]=b,["kind"]="return",["artery"]=a});
            used.Add(bed.Id);
        }
        foreach(var (key,(block,terminal,state)) in local){
            int id=Index(ids[key]);if(degree[id]>1)continue;
            labels["n"+id]=key;
            if(paired.TryGetValue(key,out var pair)){waves.Add(pair);continue;}
            var other=connections[key].SingleOrDefault();
            if(other!=null){
                used.Add(other.Id);
                if(by[other.Id].Kind=="RCR"){
                    var sink=connections[other.Id+".out"].SingleOrDefault();
                    if(sink!=null)used.Add(sink.Id);
                }
            }
            if(other==null&&state==null)throw new InvalidDataException(key+" 未连接");
            var resolved=TreeRun.Resolve(graph,block,terminal,state??new JsonObject());
            if(resolved.State is not JsonObject signal)throw new InvalidDataException(key+" · "+resolved.Issue);
            var w=new JsonObject{["node"]=id};
            if(signal["load"] is JsonObject load){
                if(terminal.Inlet)throw new InvalidDataException(key+" 入口不能接负载");
                w["kind"]=load["kind"]!.DeepClone();w["params"]=load["params"]!.DeepClone();
            }else{
                w["kind"]=TreeModel.Source(signal["unit"]!.ToString())[3..];
                w["samples"]=TreeRun.Samples(signal,duration,steps,w);
            }
            waves.Add(w);
        }
        foreach(var b in graph.Nodes.Where(n=>!Vessel(n)))if(!used.Contains(b.Id))throw new InvalidDataException(b.Id+" 未参与联合网络");
        if(waves.Count is <1 or >64||steps*waves.Count>100000)throw new InvalidDataException("联合网络限制为 64 个外端口和 10 万个端口区间");
        var body=TreeRun.Body(graph,trial,merged,waves,duration,steps);
        body["studioLabels"]=labels;
        return body;
    }

    public static Graph PairExample(string kind)
    {
        var demo=TreeModel.Loads[kind]!["example"]!;
        double dt=TreeModel.Value(demo["dt"]),period=TreeModel.Value(demo["solver"]!["Period"]);
        int steps=demo["steps"]!.GetValue<int>();
        var graph=new Graph{Settings=new(){["rho"]=demo["blood"]!["rho"]!.DeepClone(),
            ["mu"]=demo["blood"]!["mu"]!.DeepClone(),["hr"]=60/period,["cfl"]=demo["solver"]!["Ccfl"]!.DeepClone()}};
        Block Side(int i,string id,int x){
            var v=demo["network"]![i]!.DeepClone().AsObject();v["sn"]=1;v["tn"]=2;
            var driver=demo["drivers"]![i]!;
            double mean=TreeModel.Value(driver["mean"]),amplitude=TreeModel.Value(driver["amplitude"]);
            string F(double n)=>BoundarySignal.Format(n);
            string text=string.Join("\n",Enumerable.Range(0,33).Select(j=>F(period*j/32)+","+F((i==0?-1:1)*(mean+amplitude*Math.Sin(2*Math.PI*j/32)))));
            var drive=new BoundarySignal("m³/s","fourier",1,text,null).Encode();
            var local=new BoundarySignal("Pa","linear",1,"",TreeModel.Value(v["Pinit"]??v["Pd"])).Encode();
            var rows=new JsonArray(new JsonArray(v["label"]+".in",i==0?drive:local),new JsonArray(v["label"]+".out",i==0?local:drive));
            var data=new JsonObject{["config"]=new JsonObject{["network"]=new JsonArray(v),["solver"]=new JsonObject{["couplingConservativeJunctions"]=true}},
                ["trial"]=new JsonObject{["id"]=id,["duration"]=dt*steps,["steps"]=steps,["maxDt"]=F(dt),["states"]=rows}};
            var block=new Block(id,TreeModel.Kind,new Point(x,65),data);graph.Nodes.Add(block);return block;
        }
        var a=Side(0,"Arterial",30);var v=Side(1,"Venous",636);
        var bed=new Block("Bed1","BC_"+kind,new Point(387,99));graph.Nodes.Add(bed);
        graph.Edges.Add(new(a.Terminals.Single(t=>!t.Inlet),bed.Left));
        graph.Edges.Add(new(bed.Right!,v.Terminals.Single(t=>t.Inlet)));
        return graph;
    }
}
