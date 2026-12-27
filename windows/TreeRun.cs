using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace EONStudio;

internal sealed record TerminalInput(string Origin,JsonObject? State,string? Issue=null)
{
    internal JsonObject? Attached {get;init;}
    internal JsonObject? RegulationValues=>Attached??State?["load"]?["params"] as JsonObject;
    public bool Linked=>Origin!="树内设置";
    public string Caption=>State?["load"]?["kind"]?.ToString()??(State==null?"外部连接":TreeModel.Signal(State).Summary);
}

internal static class TreeRun
{
    public static byte[] Coupled(Graph g)=>MixedDrivers.Compile(g).StaticInput();
    const double H=133.322387415;
    public static bool Standalone(Graph g){
        if(!g.Nodes.Any(JointNetwork.Vessel))return false;
        foreach(var n in g.Nodes){
            if(JointNetwork.Vessel(n)||JointNetwork.Pair(n.Kind)||BoundarySignal.IsSource(n.Kind)||n.Kind is "Ground" or "Pressure" or TerminalBoundary.Kind)continue;
            if(n.Kind!="RCR")return false;
            var downstream=Peers(g,n.Id,"out");
            if(downstream.Count>1||downstream.Count==1&&Fixed(g.Nodes.Single(b=>b.Id==downstream[0].Id))==null)return false;
            if(Peers(g,n.Id,"in").Any(p=>!JointNetwork.Vessel(g.Nodes.Single(b=>b.Id==p.Id))))return false;
        }
        return true;
    }
    public static List<Port> Peers(Graph graph,string id,string name)=>graph.Edges
        .Where(e=>e.A.Id==id&&e.A.Name==name||e.B.Id==id&&e.B.Name==name)
        .Select(e=>e.A.Id==id?e.B:e.A).ToList();
    static double Read(Block n,string key)=>TreeModel.Value(n.Parameters[key]);
    static double? Fixed(Block b)=>b.Kind switch{
        "Ground"=>0,"Pressure"=>Read(b,"P")*H,
        "BC_pressure" when b.Parameters.ContainsKey("constant")=>BoundarySignal.Read(b.Kind,b.Parameters).Samples(1,si:true)[0][1],
        _=>null};
    public static TerminalInput Resolve(Graph g,Block tree,Terminal port,JsonObject local)
    {
        var peer=Peers(g,tree.Id,tree.IsTree?port.Name:port.Inlet?"in":"out").SingleOrDefault();
        if(peer==null)return new("树内设置",local);
        var n=g.Nodes.Single(b=>b.Id==peer.Id);
        string origin=peer.Label+" · "+n.Icon.Title;
        if(n.Kind==TerminalBoundary.Kind){
            if(port.Inlet||Peers(g,n.Id,"p").Count!=1)return new(origin,null,"1D 出口负载须独占一个血管出口");
            TerminalBoundary.Check(n.Parameters);
            return new(origin,new JsonObject{["load"]=n.Parameters.DeepClone()});
        }
        if(JointNetwork.Vessel(n))return new(origin,null,"树间连接，联合求解时在此处连续传递压力与流量");
        if(JointNetwork.Pair(n.Kind)){
            var remote=Peers(g,n.Id,peer.Name=="in"?"out":"in").SingleOrDefault();
            return new(origin+(remote==null?"":" → "+remote.Label),null,remote==null?"请补全动静脉端口":peer.Name=="in"?"动脉端 · 成对负载":"静脉端 · 接收回流"){Attached=peer.Name=="in"?n.Parameters:null};
        }
        if(BoundarySignal.IsSource(n.Kind))return new(origin,n.Parameters);
        if(Fixed(n) is double pressure)return new(origin,new BoundarySignal("Pa","linear",1,"",pressure).Encode());
        if(n.Kind is not ("RCR" or "R")||peer.Name!="in"||port.Inlet)return new(origin,null,"该端口由外部网络控制，请使用耦合求解");
        var attached=local["linkedRcr"] is JsonObject saved&&saved["owner"]?.ToString()==n.Id?saved:null;
        if(n.Kind=="R")return new(origin,null,"0D 阻力支路 · 与下游网络同步求解"){Attached=attached};
        var sinks=Peers(g,n.Id,"out");
        if(sinks.Count!=1)return new(origin,null,n.Id+".out 需要连接下游网络或压力边界"){Attached=attached};
        var sink=g.Nodes.Single(b=>b.Id==sinks[0].Id);
        if(Fixed(sink) is not double pout)return new(origin,null,"0D RCR · 与下游网络同步求解"){Attached=attached};
        double rp=Read(n,"Rp"),rd=Read(n,"Rd"),c=Read(n,"C");
        if(rp<=0||rd<=0||c<=0)return new(origin,null,"RCR 的阻力和顺应性必须大于零");
        double pc=(Read(n,"Pext")+(Read(n,"Vinit")-Read(n,"V0"))/c)*H;
        JsonObject values=new(){["Rp"]=rp*H*1e6,["Rd"]=rd*H*1e6,["C"]=c*1e-6/H,
            ["Pout"]=pout,["Pa0"]=pout+(pc-pout)*(rp+rd)/rd};
        if(local["linkedRcr"] is JsonObject link&&link["owner"]?.ToString()==n.Id)
            values["regulation"]=link["regulation"]!.DeepClone();
        return new(origin+" → "+sink.Id,new(){["load"]=new JsonObject{["kind"]="RCR",["params"]=values}});
    }

    internal static JsonArray Samples(JsonObject state,double duration,int steps,JsonObject? wave=null)
    {
        var spec=TreeModel.Signal(state);
        // Preserve SI samples bit-for-bit. A detour through mL/s changes
        // low bits and can change subsequent samples on long vessel trees.
        if(spec.Value!=null)return JsonSerializer.SerializeToNode(spec.Samples(duration,si:true))!.AsArray();
        var data=spec.Samples(null,steps,si:true);
        double period=data[^1][0];
        bool repeat=spec.Method=="fourier"||state["repeat"]?.GetValue<bool>()==true;
        int count=1;
        if(duration>period+period*1e-10){
            if(!repeat)throw new InvalidDataException("波形未覆盖计算时段，请启用周期重复或补充数据");
            if(Math.Abs(data[0][1]-data[^1][1])>1e-10*Math.Max(1e-12,data.Max(p=>Math.Abs(p[1]))))
                throw new InvalidDataException("重复波形的首末值必须相同");
            if(duration>60||Math.Ceiling(duration/period)*(data.Length-1)>20000){
                if(wave==null||duration/period>1000000)throw new InvalidDataException("重复波形采样过多");
                wave["repeat"]=true;
                return JsonSerializer.SerializeToNode(data)!.AsArray();
            }
            count=(int)Math.Ceiling(duration/period);
        }
        var samples=new JsonArray();
        for(int cycle=0;cycle<count;cycle++)
            for(int j=0;j<data.Length-(cycle==count-1?0:1);j++)
                samples.Add(new JsonArray(data[j][0]+cycle*period,data[j][1]));
        if(TreeModel.Value(samples[^1]![0])<duration)samples[^1]![0]=duration;
        return samples;
    }

    internal static JsonObject Compile(Graph g)
    {
        foreach(var end in g.Nodes.Where(b=>b.Kind==TerminalBoundary.Kind)){
            var peers=Peers(g,end.Id,"p");
            if(peers.Count!=1)throw new InvalidDataException(end.Id+" 需要独占一个 1D 血管出口");
            TerminalBoundary.CheckPort(g.Nodes.Single(n=>n.Id==peers[0].Id),peers[0]);
        }
        if(!g.Nodes.Any(n=>n.IsTree)||g.Nodes.Count(JointNetwork.Vessel)>1||g.Nodes.Any(n=>JointNetwork.Pair(n.Kind)))return JointNetwork.Compile(g);
        var tree=g.Nodes.Single(n=>n.IsTree);
        var trial=TreeModel.Trial(tree.Parameters);var vessels=TreeModel.Vessels(tree.Parameters);
        TreeModel.Validate(tree.Parameters,false);
        var states=TreeModel.States(tree.Parameters);
        double duration=TreeModel.Value(trial["duration"]);
        int steps=(int)TreeModel.Value(trial["steps"]);
        var waves=new JsonArray();
        foreach(var n in g.Nodes.Where(n=>!n.IsTree)){
            var peers=Peers(g,n.Id,n.Left.Name);
            if(n.Kind=="RCR"){
                if(peers.Count!=1||peers[0].Id!=tree.Id)throw new InvalidDataException(n.Id+".in 应连接树出口");
            }else if(peers.Count==0||peers.Any(p=>p.Id!=tree.Id&&
                !(p.Name=="out"&&g.Nodes.Any(b=>b.Id==p.Id&&b.Kind=="RCR"))))
                throw new InvalidDataException(n.Id+" 未接入当前血管树");
        }
        foreach(var p in TreeModel.Ports(vessels)){
            var resolved=Resolve(g,tree,p,states[p.Key]);
            if(resolved.State is not JsonObject state)throw new InvalidDataException(p+" · "+resolved.Issue);
            var wave=new JsonObject{["node"]=p.Number};
            if(state["load"] is JsonObject load){
                if(p.Inlet)throw new InvalidDataException(p+" 入口不能使用出口负载");
                wave["kind"]=load["kind"]!.DeepClone();wave["params"]=load["params"]!.DeepClone();
            }else{
                wave["kind"]=TreeModel.Source(state["unit"]!.ToString())[3..];
                try{wave["samples"]=Samples(state,duration,steps,wave);}
                catch(InvalidDataException ex){throw new InvalidDataException(p+" · "+ex.Message,ex);}
            }
            waves.Add(wave);
        }
        return Body(g,trial,vessels,waves,duration,steps);
    }
    internal static JsonObject Body(Graph g,JsonObject trial,JsonArray vessels,JsonArray waves,double duration,int steps){
        OutletRegulation.CheckRun(waves,BoundaryPorts.Period(g),duration);
        var blood=new JsonObject{["sigma"]=.5};
        foreach(var pair in Project.Catalog["Network1D"]?["globalFields"]?.AsObject()??throw new InvalidDataException("缺少求解器生成的全局参数目录，请使用完整的 WPF 便携包"))
            if(pair.Key!="hr")blood[pair.Key]=g.Settings[pair.Key]?.DeepClone()??pair.Value!["default"]!.DeepClone();
        JsonObject solver=new(){["Period"]=BoundaryPorts.Period(g),["Ccfl"]=g.Settings["cfl"]?.DeepClone()??.5,["couplingConservativeJunctions"]=true};
        // Never silently replace imported network-specific material or solver values.
        void CheckShared(Block tree,string key,JsonObject effective){
            if(tree.Parameters["config"]![key] is not JsonObject local)return;
            foreach(var (name,value) in local){
                if(name=="couplingConservativeJunctions"&&key=="solver")continue;
                if(effective[name]==null||Math.Abs(TreeModel.Value(value)/TreeModel.Value(effective[name])-1)>1e-12)
                    throw new InvalidDataException($"{tree.Id} 内部 {name} 与全局设置不一致，请核对工程");
            }
        }
        foreach(var tree in g.Nodes.Where(n=>n.IsTree)){CheckShared(tree,"blood",blood);CheckShared(tree,"solver",solver);}
        JsonObject config=new(){["network"]=vessels.DeepClone(),["solver"]=solver,["blood"]=blood};
        var body=new JsonObject{["duration"]=duration,["steps"]=steps,["config"]=config,["waves"]=waves};
        if(!string.IsNullOrEmpty(trial["maxDt"]?.ToString()))body["maxDt"]=TreeModel.Value(trial["maxDt"]);
        return body;
    }

    // Reuse the packaged validator, bounded child process and output audit.
    // run_path loads definitions only. No server is bound in this process.
    const string Bridge="""
import json,runpy,sys,threading
from pathlib import Path
from types import SimpleNamespace
root=Path.cwd()
dest=Path(sys.argv[1])
tree_wave=runpy.run_path(str(root/'gui'/'server.py'))['tree_wave']
job=SimpleNamespace(available=True,slot=threading.Lock(),runner=root/'native'/('eon-multiscale.exe' if sys.platform=='win32' else 'eon-multiscale'))
result=tree_wave(job,json.loads((dest/'waves.json').read_text(encoding='utf8')),cancelled=lambda:False)
(dest/'ports.csv').write_text(result['csv'],encoding='ascii')
if 'tree_history' in result:
    (dest/'tree-history.csv').write_text(result['tree_history'],encoding='ascii')
if 'regulation' in result:
    (dest/'regulation.csv').write_text(result['regulation'],encoding='ascii')
(dest/'summary.json').write_text(json.dumps(result['summary'],allow_nan=False),encoding='utf8')
""";
    public static async Task<Result> Run(JsonObject body,byte[] snapshot,string dir,CancellationToken token)
    {
        RuntimeFiles.Verify(RuntimeFiles.Root,token);
        Directory.CreateDirectory(dir);
        await File.WriteAllBytesAsync(Path.Combine(dir,"input.eon"),snapshot,token);
        var names=body["studioLabels"] as JsonObject;
        if(names!=null){
            await File.WriteAllTextAsync(Path.Combine(dir,"port-map.json"),names.ToJsonString(),token);
            body=body.DeepClone().AsObject();body.Remove("studioLabels");
        }
        await File.WriteAllTextAsync(Path.Combine(dir,"waves.json"),body.ToJsonString(),token);
        using var child=new Process{StartInfo=new(RuntimeFiles.Bundled.Python){
            UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=RuntimeFiles.Root,
            RedirectStandardError=true,StandardErrorEncoding=System.Text.Encoding.UTF8,
            ArgumentList={"-I","-B","-X","utf8","-c",Bridge,dir}}};
        token.ThrowIfCancellationRequested();
        child.Start();
        using var stop=token.Register(()=>{try{child.Kill(true);}catch(InvalidOperationException){}catch(System.ComponentModel.Win32Exception){}});
        var errors=child.StandardError.ReadToEndAsync();
        await child.WaitForExitAsync();string log=await errors;token.ThrowIfCancellationRequested();
        await File.WriteAllTextAsync(Path.Combine(dir,"run.log"),log,token);
        if(child.ExitCode!=0)throw new InvalidDataException("1D 求解失败  "+log.Trim().Split('\n').Last());
        return Read(dir,body,names,token);
    }

    internal static Result Read(string dir,JsonObject body,JsonObject? names,CancellationToken token)
    {
        var path=Path.Combine(dir,"ports.csv");
        if(new FileInfo(path).Length>64*1024*1024)throw new InvalidDataException("端口数据超过 64 MiB");
        using var csv=File.OpenText(path);
        var columns=(csv.ReadLine()??"").Split(',');
        int steps=body["steps"]!.GetValue<int>();
        if(steps is <1 or >10000||columns.Length<4||(long)steps*columns.Length>64000000||
            columns.Distinct().Count()!=columns.Length)throw new InvalidDataException("1D 端口列或采样数不正确");
        var time=new double[steps];
        var residuals=new double[steps];
        string Channel(string key){
            int split=key.IndexOf('_');
            return split>0&&names?[key[..split]] is JsonNode label?label.ToString()+key[split..]:key;
        }
        var traces=columns.Skip(3).Select(key=>new Trace(Channel(key),time,new double[steps],
            key.EndsWith("_Pa")?"Pa":key.EndsWith("_m3_s")?"m³/s":"m/s")).ToList();
        for(int i=0;i<steps;i++){
            token.ThrowIfCancellationRequested();
            var row=(csv.ReadLine()??"").Split(',');
            if(row.Length!=columns.Length)throw new InvalidDataException("1D 端口记录不完整");
            time[i]=(Result.Number(row[0])+Result.Number(row[1]))/2;
            residuals[i]=Result.Number(row[2]);
            if(!double.IsFinite(time[i])||i>0&&time[i]<=time[i-1])throw new InvalidDataException("1D 采样时间必须递增");
            for(int j=0;j<traces.Count;j++)traces[j].Y[i]=Result.Number(row[j+3]);
        }
        if(csv.ReadLine()!=null)throw new InvalidDataException("1D 采样数与工况不符");
        var route=names==null?"1D 血管树":"1D 联合网络";
        var single=body["waves"]!.AsArray().Where(w=>w!["kind"]?.ToString()=="singleTree").Select(w=>w!["params"]!).ToList();
        if(single.Count>0){
            int z=single.Count(p=>p["convolution"]?.ToString()=="impedance");
            int shortened=single.Count(p=>p["tailTolerance"] is JsonNode t && TreeModel.Value(t)>0);
            route+=z==0?"   ·   导纳卷积":z==single.Count?"   ·   阻抗卷积":$"   ·   导纳 {single.Count-z} / 阻抗 {z}";
            route+=shortened==0?"（完整历史）":$"（自适应截断 {shortened}/{single.Count}）";
        }
        var audit=names==null && body["config"]?["solver"]?["Period"] is JsonNode period
            ? PeriodicAudit.FromPorts(TreeModel.Value(period),traces,residuals) : null;
        route+=RegulationHistory.Append(dir,body,names,traces,token);
        return new($"{route}   ·   {body["duration"]} s   ·   {steps} 区间   ·   {body["waves"]!.AsArray().Count} 个端口",traces,false){Audit=audit};
    }
}
