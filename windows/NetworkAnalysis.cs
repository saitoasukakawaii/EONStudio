using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace EONStudio;

internal static class NetworkAnalysis
{
    static (int first,int count) Cycle(Trace[] traces,double period,int beat){
        var t=traces[0].X;
        if(t.Length<2||!(t[1]>t[0])||beat<1)throw new InvalidDataException("缺少有效的时域数据");
        double dt=t[1]-t[0];
        int n=checked((int)Math.Round(period/dt));
        if(n is <16 or >4096||Math.Abs(dt*n-period)>1e-6*dt||beat>t.Length/n)
            throw new InvalidDataException("请使用完整心动周期，每拍 16–4096 个等间距样本");
        if(traces.Any(c=>!c.X.SequenceEqual(t))||t.Where((x,i)=>Math.Abs(x-t[0]-i*dt)>dt*1e-6).Any())
            throw new InvalidDataException("请使用时间同步的等间隔通道");
        return (t.Length-beat*n,n);
    }
    internal static string Three(Trace?[] selected,double period){
        if(selected.Any(s=>s==null)||selected.Distinct().Count()!=6)
            throw new InvalidDataException("请选择不同的三个压力和三个流量通道");
        var channels=selected.Cast<Trace>().ToArray();
        var (start,n)=Cycle(channels,period,1);
        var text=new StringBuilder("t,prox_p,mid_p,dist_p,prox_q,mid_q,dist_q\n");
        for(int i=0;i<n;i++){
            text.Append(BoundarySignal.Format(i*period/n));
            foreach(var trace in channels)text.Append(',').Append(BoundarySignal.Format(trace.Y[start+i]));
            text.AppendLine();
        }
        return text.ToString();
    }

    internal static void Prepare(JsonObject body,Graph model,Result? result){
        if(!TreeRun.Standalone(model)||model.Nodes.Count(JointNetwork.Vessel)!=1||!model.Nodes.Any(n=>n.IsTree))
            throw new InvalidDataException("网络波分析需要一棵独立动脉树，联合回路可用沿程分析或三点分析");
        var state=TreeRun.Compile(model);var cfg=state["config"]!;
        var network=cfg["network"]!.AsArray();
        var ports=TreeModel.Ports(network).ToList();
        if(ports.Count(p=>p.Inlet)!=1)throw new InvalidDataException("网络分析需要单一入口");
        int root=ports.Single(p=>p.Inlet).Number;
        double rho=TreeModel.Value(cfg["blood"]!["rho"]),sigma=TreeModel.Value(cfg["blood"]!["sigma"]);
        var stations=new JsonArray();var loads=new JsonArray();
        var seen=new HashSet<int>();
        void Visit(JsonNode v,bool first){
            int id=v[first?"sn":"tn"]!.GetValue<int>();
            if(!seen.Add(id)||v["vesselType"]?.ToString()=="vein")throw new InvalidDataException("仅支持无汇聚的动脉树");
            double r=TreeModel.Value(v["R0"]??v[first?"Rp":"Rd"]);
            double speed=body["speed"]!=null?TreeModel.Value(body["speed"]):
                Math.Sqrt(TreeModel.Value(v["E"])*TreeModel.Value(v["h0"])/(2*rho*(1-sigma*sigma)*r));
            stations.Add(new JsonObject{["node"]=id,["parent"]=first?null:v["sn"]!.DeepClone(),
                ["length"]=first?0:TreeModel.Value(v["L"]),["area"]=Math.PI*r*r,["speed"]=speed,["manual"]=body["speed"]!=null});
        }
        Visit(network.First(n=>n!["sn"]!.GetValue<int>()==root)!,true);
        var todo=network.ToList();
        while(todo.Count!=0){
            int i=todo.FindIndex(n=>seen.Contains(n!["sn"]!.GetValue<int>()));
            if(i<0)throw new InvalidDataException("无法按入口方向遍历血管树");
            Visit(todo[i]!,false);todo.RemoveAt(i);
        }
        foreach(var wave in state["waves"]!.AsArray()){
            if(wave!["kind"]!.ToString() is not ("R" or "RCR"))continue;
            var load=wave["params"]!.DeepClone();load["node"]=wave["node"]!.DeepClone();
            load["kind"]=wave["kind"]!.DeepClone();loads.Add(load);
        }
        body["rho"]=rho;body["stations"]=stations;body["loads"]=loads;
        if(body["kind"]!.ToString()=="wave-track")return;
        if(result==null)throw new InvalidDataException("请先运行当前动脉树");
        var wanted=body["nodes"]?.ToString().Split([',','，',' '],StringSplitOptions.RemoveEmptyEntries)
            .Select(s=>int.Parse(s.TrimStart('n'))).ToHashSet()??ports.Select(p=>p.Number).ToHashSet();
        wanted.Add(root);
        if(!wanted.IsSubsetOf(ports.Select(t=>t.Number)))throw new InvalidDataException("测点必须是树的端口节点");
        Trace Get(int id,string suffix)=>result.Traces.FirstOrDefault(s=>s.Name=="n"+id+suffix)
            ??throw new InvalidDataException("当前结果缺少 n"+id+suffix+"，请重新运行");
        double period=BoundaryPorts.Period(model);
        double beat=TreeModel.Value(body["beat"]);
        if(beat!=Math.Truncate(beat))throw new InvalidDataException("拍号须为正整数");
        var traces=wanted.SelectMany(i=>new[]{Get(i,"_Pa"),Get(i,"_m3_s")}).ToArray();
        var (start,count)=Cycle(traces,period,(int)beat);
        if(count*wanted.Count>24000)throw new InvalidDataException("请选择较少的测点，总样本数上限为 24000");
        body["period"]=period;
        body["time"]=JsonSerializer.SerializeToNode(Enumerable.Range(0,count).Select(i=>period*i/count));
        body["channels"]=JsonSerializer.SerializeToNode(wanted.Select(node=>new{node,
            p=Get(node,"_Pa").Y[start..(start+count)],q=Get(node,"_m3_s").Y[start..(start+count)]}));
    }
}
