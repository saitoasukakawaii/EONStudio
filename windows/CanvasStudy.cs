using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace EONStudio;

internal static class CanvasStudy
{
    internal sealed class Field(string owner,string key,double value,string unit,string domain,Action<Graph,double> change)
    {
        public string Owner=>owner;
        public string Key=>key;
        public double Initial=>value;
        public string Unit=>unit;
        public bool Selected{get;set;}
        public double Lower{get;set;}=value==0?(domain=="signed"?-1:0):value-Math.Abs(value)*.25;
        public double Upper{get;set;}=value==0?1:value+Math.Abs(value)*.25;
        public string Prior{get;set;}="";
        internal void Set(Graph g,double v){
            if(!double.IsFinite(v)||v<Lower||v>Upper||domain=="positive"&&v<=0||domain=="nonnegative"&&v<0)
                throw new InvalidDataException(Owner+"."+Key+" 超出可行域");
            change(g,v);
        }
        internal void Check(){
            if(!(Lower<Upper&&Lower<=Initial&&Initial<=Upper&&double.IsFinite(Upper-Lower))||
               domain=="positive"&&Lower<=0||domain=="nonnegative"&&Lower<0)
                throw new InvalidDataException(Owner+"."+Key+" 请核对上下限及初值");
        }
    }

    static readonly Lazy<JsonObject> Schema=new(()=>JsonNode.Parse(File.ReadAllBytes(Path.Combine(RuntimeFiles.Root,"parameters.json")))!.AsObject());
    internal static List<Field> Fields(Graph g)
    {
        List<Field> result=[];
        var schema=Schema.Value;
        void Add(string name,JsonObject data,JsonNode? specs,Func<Graph,JsonObject> find,string unit=""){
            foreach(var (key,node) in data){
                if(node is not JsonValue v||!double.TryParse(v.ToString(),System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture,out double number)||!double.IsFinite(number))continue;
                var spec=specs?[key];
                if(specs!=null&&spec?["study"]?.GetValue<bool>()!=true)continue;
                if(specs==null&&key!="constant")continue;
                if(spec?["type"]?.ToString()=="integer")continue;
                result.Add(new(name,key,number,spec?["unit"]?.ToString()??(unit!=""?unit:ParameterUnits.Unit(key,data.ContainsKey("L")&&(data.ContainsKey("R0")||data.ContainsKey("Rp")||data.ContainsKey("M")))),spec?["domain"]?.ToString()??"signed",(model,x)=>{
                    find(model)[key]=x;
                    if(name!="@global")return;
                    foreach(var tree in model.Nodes.Where(t=>t.IsTree)){
                        var cfg=tree.Parameters["config"]!;
                        if(cfg["blood"]?[key]!=null)cfg["blood"]![key]=x;
                        if(key=="hr"&&cfg["solver"]?["Period"]!=null)cfg["solver"]!["Period"]=60/x;
                    }
                }));
            }
        }
        void Feedback(string name,JsonObject values,Func<Graph,JsonObject> find){
            if(!OutletRegulation.Active(values))return;
            var options=OutletRegulation.Read(values);
            void Register(string key,double initial,string unit,string domain){
                result.Add(new(name+"/regulation",key,initial,unit,domain,(m,x)=>{
                    var parameters=find(m);
                    var edit=parameters["regulation"]!.DeepClone().AsObject();
                    edit[key]=x;
                    var data=new JsonObject{["regulation"]=edit};
                    OutletRegulation.Read(data).Interval(BoundaryPorts.Period(m));
                    parameters["regulation"]=edit.DeepClone();
                }));
            }
            Register("tau",options.Tau,"s","positive");
            Register("gain",options.Gain,"1","nonnegative");
            if(options.ReferenceFlow>0)Register("referenceFlow",options.ReferenceFlow,"m³/s","positive");
        }
        void Load(string name,string kind,JsonObject values,Func<Graph,JsonObject> find){
            var meta=schema["outlets"]?[kind];
            Add(name,values,meta?["fields"],find);
            Feedback(name,values,find);
            foreach(var (key,arr) in values.Where(p=>p.Value is JsonArray))
                foreach(var i in Enumerable.Range(0,arr!.AsArray().Count))
                    if(arr[i] is JsonObject section)
                        Add(name+"/"+key+"["+(i+1)+"]",section,meta?["section"],m=>find(m)[key]![i]!.AsObject());
        }
        var globals=g.Settings.DeepClone().AsObject();
        foreach(var (key,spec) in schema["shared"]!.AsObject())
            if(!globals.ContainsKey(key)&&spec!["default"]!=null&&(key=="hr"||!ZeroSolver.Applies(g)))globals[key]=spec["default"]!.DeepClone();
        Add("@global",globals,schema["shared"],m=>m.Settings);
        foreach(var b in g.Nodes){
            JsonObject Find(Graph m)=>m.Nodes.Single(n=>n.Id==b.Id).Parameters;
            if(!b.IsTree){
                if(b.Kind==TerminalBoundary.Kind)Load(b.Id,b.Parameters["kind"]!.ToString(),b.Parameters["params"]!.AsObject(),m=>Find(m)["params"]!.AsObject());
                else if(JointNetwork.Pair(b.Kind))Load(b.Id,b.Kind[3..],b.Parameters,Find);
                else Add(b.Id,b.Parameters,ZeroModels.Schema(b.Kind)??schema["mixed"]?[b.Kind]?["fields"],Find,b.Parameters["unit"]?.ToString()??"");
                continue;
            }
            foreach(var item in TreeModel.Vessels(b.Parameters)){
                var v=item!.AsObject();var id=v["label"]!.ToString();
                string kind=v["vesselType"]?.ToString()=="vein"?"Vein1D":v.ContainsKey("Rp")?"TaperedVessel1D":"Vessel1D";
                Add(b.Id+"/"+id,v,schema["mixed"]![kind]!["fields"],
                    m=>TreeModel.Vessels(Find(m)).Single(a=>a!["label"]!.ToString()==id)!.AsObject());
            }
            var ports=TreeModel.Ports(TreeModel.Vessels(b.Parameters)).ToDictionary(p=>p.Key,p=>p.Name);
            foreach(var (key,state) in TreeModel.States(b.Parameters)){
                if(state["linkedRcr"] is JsonObject link&&TreeRun.Peers(g,b.Id,ports[key]).Any(p=>p.Id==link["owner"]?.ToString()))
                    Feedback(b.Id+"/"+key,link,m=>TreeModel.States(Find(m))[key]["linkedRcr"]!.AsObject());
                if(state["load"] is not JsonObject load||g.Edges.Any(e=>e.A.Label==b.Id+"."+ports[key]||e.B.Label==b.Id+"."+ports[key]))continue;
                Load(b.Id+"/"+key,load["kind"]!.ToString(),load["params"]!.AsObject(),
                    m=>TreeModel.States(Find(m))[key]["load"]!["params"]!.AsObject());
            }
        }
        return result;
    }

    internal static async Task<Result> Solve(Graph model,string dir,CancellationToken token,Tools? tools=null)
    {
        model.ValidateRoute();
        var snapshot=model.Export();
        if(TreeRun.Standalone(model)){
            model.Export(true);
            return await TreeRun.Run(TreeRun.Compile(model),snapshot,dir,token);
        }
        if(ZeroSolver.Applies(model)){
            model.Export(true);
            return await ZeroSolver.Run(ZeroSolver.Compile(model),snapshot,dir,token);
        }
        var plan=MixedDrivers.Compile(model);
        return await Runner.Run(tools??Tools.Load(),plan,dir,false,(_,_)=>{},token)
            ??throw new InvalidDataException("联合求解没有返回结果");
    }

    internal sealed record Target(string Name,string Unit,string Metric,double Weight,double Scale,double[] Times,double[] Values)
    {
        public string Caption=>$"{Name}  ·  {Metric}   {Unit}   × {Weight:G5}   ({Times.Length} 点)";
        internal double[] Observe(Result result){
            var s=result.Traces.Single(t=>t.Name==Name&&t.Unit==Unit);
            var t=s.X;var y=s.Y;
            if(t.Length<2||!(t[^1]>t[0]))throw new InvalidDataException("通道时间跨度不足");
            switch(Metric){
                case "均值":
                    double area=0;
                    for(int i=1;i<t.Length;i++)area+=(t[i]-t[i-1])*(s.Hold?y[i-1]:(y[i-1]+y[i])*.5);
                    return [area/(t[^1]-t[0])];
                case "最大值":return [y.Max()];
                case "最小值":return [y.Min()];
                case "末值":return [y[^1]];
                default:
                    return Times.Select(x=>{
                        if(x<t[0]-1e-10||x>t[^1]+1e-10)throw new InvalidDataException($"观测时间 {x:G8} 超出 {Name} 的计算区间");
                        int i=Array.BinarySearch(t,x);
                        if(i>=0)return y[i];
                        i=~i;
                        if(i==0||i==t.Length)return i==0?y[0]:y[^1];
                        if(s.Hold)return y[i-1];
                        return y[i-1]+(y[i]-y[i-1])*(x-t[i-1])/(t[i]-t[i-1]);
                    }).ToArray();
            }
        }
        internal static Target Create(Trace s,string metric,double weight,double scale,string text,bool inverse){
            if(weight<=0||scale<=0)throw new InvalidDataException("权重和尺度必须为正");
            double[] times=[s.X[0]],values=[];
            if(metric=="波形"){
                if(inverse){
                    var lines=text.Split(['\r','\n'],StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries);
                    var rows=lines.Skip(lines.FirstOrDefault()?.ToLowerInvariant()=="time_s,value"?1:0)
                        .Select(l=>l.Split(',')).ToArray();
                    if(rows.Length<2||rows.Any(r=>r.Length!=2))throw new InvalidDataException("请导入 time_s,value 两列观测波形");
                    times=rows.Select(r=>BoundarySignal.Number(r[0])).ToArray();
                    values=rows.Select(r=>BoundarySignal.Number(r[1])).ToArray();
                    if(times.Zip(times.Skip(1)).Any(p=>p.First>=p.Second))throw new InvalidDataException("时间必须严格递增");
                }else{
                    int n=Math.Min(128,s.X.Length);
                    times=Enumerable.Range(0,n).Select(i=>s.X[i*(s.X.Length-1)/(n-1)]).ToArray();
                }
            }else if(inverse)values=[BoundarySignal.Number(text)];
            return new(s.Name,s.Unit,metric,weight,scale,times,values);
        }
    }
    internal static Graph With(byte[] source,Field[] fields,double[] values){
        if(values.Length!=fields.Length)throw new InvalidDataException("候选参数数量不符");
        Graph graph=Graph.Restore(source);
        for(int i=0;i<values.Length;i++)fields[i].Set(graph,values[i]);
        graph.Export(true);
        return graph;
    }
    internal static async Task<JsonObject> Compute(byte[] source,Result baseline,Field[] fields,Target[] targets,
        string mode,string algorithm,int budget,int samples,int seed,int levels,double step,string dir,
        Action<int> progress,CancellationToken token,Tools? tools=null)
    {
        if(fields.Length is <1 or >8||targets.Length is <1 or >8||targets.Sum(s=>s.Times.Length)>512)
            throw new InvalidDataException("请选择 1–8 个参数和 1–8 个响应，合计最多 512 个采样点");
        if(budget is <2 or >192||step<=0||step>.5)throw new InvalidDataException("预算范围 2–192，相对差分步长应在 (0, 0.5] 内");
        bool global=mode is "morris" or "sobol";
        if(global&&targets.Any(t=>t.Metric!="波形"))throw new InvalidDataException("全局分析请使用波形，按时间积分计算均值");
        foreach(var f in fields)f.Check();
        double[] Response(Result result)=>targets.SelectMany(t=>t.Observe(result)).ToArray();
        int n=0;
        async Task<double[]> Evaluate(double[] x){
            token.ThrowIfCancellationRequested();
            progress(++n);
            string folder=Path.Combine(dir,"candidate-"+n);
            var result=await Solve(With(source,fields,x),folder,token,tools);
            var y=Response(result);
            // Only remove transient candidate outputs inside this newly allocated study.
            Directory.Delete(folder,true);
            return y;
        }
        var config=new{
            mode,algorithm,budget,iterations=budget,fd_step=step,design=new{samples,seed,levels},
            parameters=fields.Select(f=>new{node=f.Owner,key=f.Key,initial=f.Initial,lower=f.Lower,upper=f.Upper,unit=f.Unit}),
            priors=fields.Select(f=>{
                if(string.IsNullOrWhiteSpace(f.Prior))return null;
                var sigma=BoundarySignal.Number(f.Prior);
                if(sigma<=0)throw new InvalidDataException("先验标准差须大于零");
                return new[]{f.Initial,sigma};
            }),
            baseline=Response(baseline),targets=targets.SelectMany(s=>s.Values),
            scales=targets.SelectMany(s=>Enumerable.Repeat(s.Scale*Math.Sqrt((global?1:s.Times.Length)/s.Weight),s.Times.Length)),
            series=targets.Select(s=>new{channel=s.Name,metric=s.Metric,unit=s.Unit,weight=s.Weight,
                samples=s.Times.Select(x=>new[]{x})})
        };
        using var batch=RuntimeFiles.BeginStudy(token);
        return await DesktopWorker.Run("study",config,dir,token,Evaluate);
    }
}
