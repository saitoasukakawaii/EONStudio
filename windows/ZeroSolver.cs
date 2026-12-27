#if !STUDIO_PORTABLE
using System.Windows;
#endif
using System.Diagnostics;
using System.IO;
using System.Text.Json.Nodes;

namespace EONStudio;

// The v2 graph uses undirected endpoint pairs. Port names determine branch
// direction; p is a pressure node, never a substitute for a flow branch.
internal static class ZeroSolver
{
    internal static bool Applies(Graph g) => g.Nodes.Count>0 && g.Nodes.All(n=>!n.Kind.EndsWith("1D",StringComparison.Ordinal));

    internal static JsonObject Compile(Graph g)
    {
        if(!Applies(g))throw new InvalidDataException("请先添加集总元件");
        if(g.Nodes.Any(n=>n.Kind==TerminalBoundary.Kind))throw new InvalidDataException("1D 出口负载需要连接到 1D 血管出口");
        if(g.Settings.ContainsKey("periodic") || g.Settings.ContainsKey("coupling"))
            throw new InvalidDataException("当前 0D 工程含耦合专用设置，请在计算参数中关闭周期耦合及自定义耦合控制。");
        var lowered=BoundaryPorts.Lower(g,false);
        g=lowered.Model;
        var endpoints=new Dictionary<string,string>();
        foreach(var line in g.Edges)
        {
            var (a,b)=line;
            if(b.Name=="p")(a,b)=(b,a);
            if(a.Name!="p"||b.Name is not ("in" or "out"))
                throw new InvalidDataException($"{line.Label} 需要将支路的 in 或 out 端连接到压力节点 p");
            var endpoint=g.Nodes.Single(n=>n.Id==a.Id);
            string net=endpoint.Kind=="Z_Net"&&a.Id.StartsWith("net_")?a.Id[4..]:a.Id;
            if(!endpoints.TryAdd(b.Label,net))throw new InvalidDataException(b.Label+" 只能连接一个压力节点");
        }
        var modules=new JsonArray();
        foreach(var n in g.Nodes)
        {
            var m=n.Parameters.DeepClone().AsObject();
            if(n.Kind=="Junction")m.Remove("P_pa"); // Initial interface guess, not a prescribed 0D pressure.
            if(n.Kind=="Z_Net")continue;
            if(n.Kind!="Z_Cuff")m["name"]=n.Id;
            m["type"]=ZeroModels.Extended(n.Kind)?ZeroModels.Type(n.Kind):n.Kind;
            if(n.Right!=null)
            {
                foreach(var p in new[]{n.Left,n.Right})
                {
                    if(!endpoints.TryGetValue(p.Label,out var id))throw new InvalidDataException("请连接 "+p.Label);
                    m[p.Name=="in"?"from":"to"]=id;
                }
                if(m["from"]!.ToString()==m["to"]!.ToString())throw new InvalidDataException(n.Id+" 两端不能接到同一个节点");
            }
            modules.Add(m);
        }
        if(endpoints.Count==0&&!lowered.Drivers.Any(d=>d!["kind"]?.ToString()=="injection"))
            throw new InvalidDataException("请连接支路两端，或向 C.p 注入流量");
        g.Zero.Validate();
        if((long)g.Zero.Steps*modules.Count>1000000)throw new InvalidDataException("单拍数据过多，请减少每拍步数");
        var cfg=g.Zero.Values();
        cfg["hr"]=g.Settings["hr"]?.DeepClone()??75;
        cfg["integrator"]=g.Settings["integrator"]?.DeepClone()??"backward_euler";
        cfg["modules"]=modules;
        foreach(var key in new[]{"cycle_norm","stable_cycles","leaflet_contact"})
            if(g.Settings[key]!=null)cfg[key]=g.Settings[key]!.DeepClone();
        if(lowered.Drivers.Count>0)cfg["studioDrivers"]=lowered.Drivers;
        return cfg;
    }

    internal static async Task<Result> Run(JsonObject config,byte[] graph,string dir,CancellationToken token)
    {
        RuntimeFiles.Verify(RuntimeFiles.Root,token);
        var exe=Path.Combine(RuntimeFiles.Root,"native",RuntimeFiles.NativeName("eon-cardio0d"));
        if(!File.Exists(exe))throw new FileNotFoundException("缺少随包 0D 求解器，请检查 engine/native");
        Directory.CreateDirectory(dir);
        await File.WriteAllBytesAsync(Path.Combine(dir,"input.eon"),graph,token);
        // JSON is accepted by the bundled YAML parser. Keep the exact solver input.
        var model=config.DeepClone().AsObject();
        var drivers=model["studioDrivers"];
        model.Remove("studioDrivers");
        await File.WriteAllTextAsync(Path.Combine(dir,"model.yaml"),model.ToJsonString(),token);
        using var process=new Process { StartInfo=new ProcessStartInfo(exe){
            UseShellExecute=false,WorkingDirectory=dir,CreateNoWindow=true,
            RedirectStandardOutput=true,RedirectStandardError=true,
            ArgumentList={"model.yaml","--out","."}
        }};
        if(drivers!=null){
            await File.WriteAllTextAsync(Path.Combine(dir,"boundaries.json"),drivers.ToJsonString(),token);
            process.StartInfo.ArgumentList.Add("--studio-boundaries");
            process.StartInfo.ArgumentList.Add("boundaries.json");
        }
        token.ThrowIfCancellationRequested();
        if(!process.Start())throw new InvalidOperationException("无法启动 0D 求解器");
        using var cancellation=token.Register(()=>{
            try{if(!process.HasExited)process.Kill(true);}catch(InvalidOperationException){}catch(System.ComponentModel.Win32Exception){}
        });
        var stdout=process.StandardOutput.ReadToEndAsync();
        var stderr=process.StandardError.ReadToEndAsync();
        await Task.WhenAll(stdout,stderr,process.WaitForExitAsync());
        token.ThrowIfCancellationRequested();
        await File.WriteAllTextAsync(Path.Combine(dir,"run.log"),await stderr,token);
        if(process.ExitCode is not (0 or 2))
            throw new InvalidDataException("0D 求解失败   "+(await stderr).Trim());
        var summary=JsonNode.Parse(await stdout)!.AsObject();
        bool transient=summary["mode"]?.ToString()=="cuff_transient";
        var converged=transient?process.ExitCode==0:summary["converged"]!.GetValue<bool>();
        if(converged!=(process.ExitCode==0))throw new InvalidDataException("0D 退出码与收敛状态不一致");
        await File.WriteAllTextAsync(Path.Combine(dir,"summary.json"),summary.ToJsonString(),token);
        return Read(dir,config,summary,token);
    }

    internal static Result Read(string dir,JsonObject config,JsonObject summary,CancellationToken token)
    {
        bool transient=summary["mode"]?.ToString()=="cuff_transient";
        bool converged=transient||summary["converged"]!.GetValue<bool>();
        var path=Path.Combine(dir,"model.csv");
        if(new FileInfo(path).Length>64*1024*1024)throw new InvalidDataException("单拍数据超过 64 MiB");
        using var csv=File.OpenText(path);
        var keys=(csv.ReadLine()??"").Split(',');
        if(keys[0]!=(transient?"time_s":"phase_s")||keys.Distinct().Count()!=keys.Length)throw new InvalidDataException("0D 采样列名不正确");
        int count=config["steps_per_cycle"]!.GetValue<int>();
        if(transient)count=checked(count*config["max_cycles"]!.GetValue<int>());
        if(count is <2 or >1000000||(long)count*keys.Length>64*1024*1024)throw new InvalidDataException("0D 数据点数不在可读取范围");
        var time=new double[count];
        List<(int column,double factor,Trace trace)> values=[];
        for(int i=1;i<keys.Length;i++)
        {
            var name=keys[i];
            if(transient&&(name is "cuff_mmhg" or "command_mmhg"||name.StartsWith("Ptm_"))){
                values.Add((i,133.322387415,new Trace(name,time,new double[count],"Pa")));continue;
            }
            if(transient&&name=="displacement_ml"){values.Add((i,1e-6,new Trace(name,time,new double[count],"m³")));continue;}
            if(name.Length<3||name[1]!='_')continue;
            var (unit,scale)=name[0] switch {
                'P'=>("Pa",133.322387415),'V'=>("m³",1e-6),'Q'=>("m³/s",1e-6),_=>("",0d)};
            if(scale>0)values.Add((i,scale,new Trace(name,time,new double[count],unit)));
        }
        if(values.Count==0)throw new InvalidDataException("缺少压力、容积或流量通道");
        for(int j=0;j<count;j++)
        {
            token.ThrowIfCancellationRequested();
            var row=(csv.ReadLine()??"").Split(',');
            if(row.Length!=keys.Length)throw new InvalidDataException("0D 采样记录不完整");
            time[j]=Result.Number(row[0]);
            if(j>0&&time[j]<=time[j-1])throw new InvalidDataException("0D 相位必须递增");
            foreach(var (column,factor,trace) in values)
            {
                double v=Result.Number(row[column])*factor;
                if(!double.IsFinite(v))throw new InvalidDataException("0D 结果超出数值范围");
                trace.Y[j]=v;
            }
        }
        if(csv.ReadLine()!=null)throw new InvalidDataException("0D 采样数与工况不符");
        if(transient)return new Result($"0D 袖带瞬态   ·   {summary["duration_s"]} s",values.Select(v=>v.trace).ToList(),false);
        var status=$"0D 集总模型   ·   {summary["cycles"]} 拍   ·   "+(converged?"已收敛":"未收敛，仅供诊断");
        var cycle=new JsonObject();
        foreach(string key in new[]{"converged","cycles","beat_error","beat_error_channel","cycle_norm",
                                    "stable_cycles","required_stable_cycles","volume_max_drift_ml","dt_s","integrator"})
            if(summary[key] is JsonValue value)cycle[key]=value.DeepClone();
        foreach(string key in new[]{"tol","min_cycles","max_cycles","steps_per_cycle"})
            if(config[key] is JsonValue value)cycle[key]=value.DeepClone();
        return new Result(status,values.Select(v=>v.trace).ToList(),true){ZeroCycle=cycle};
    }

    internal static Graph Example()
    {
        var g=new Graph{Settings=new JsonObject{["hr"]=75,["integrator"]="backward_euler"}};
        Block Add(string type,string id,int x,int y,params (string key,double value)[] fields)
        {
            var n=new Block(id,type,new Point(x,y));
            foreach(var (key,value) in fields)n.Parameters[key]=value;
            g.Nodes.Add(n);
            return n;
        }
        var lv=Add("Chamber","LV",50,65);
        var sa=Add("C","SA",556,65,("C",1.4),("Vinit",120));
        var sv=Add("C","SV",303,250,("C",50),("Vinit",440));
        var av=Add("Valve","AV",303,65,("R",.01));
        var sys=Add("R","SYS",556,250,("R",1));
        var mv=Add("Valve","MV",50,250,("R",.01));
        void Branch(Block a,Block branch,Block b)
        {
            g.Edges.Add(new Link(a.Output,branch.Left));
            g.Edges.Add(new Link(branch.Right!,b.Left));
        }
        Branch(lv,av,sa);Branch(sa,sys,sv);Branch(sv,mv,lv);
        return g;
    }
}
