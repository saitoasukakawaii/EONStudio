using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace EONStudio;

internal sealed record Terminal(int Number,string Label,bool Inlet)
{
    public string Name=>"n"+Number;
    public string Key=>Label+(Inlet?".in":".out");
    public override string ToString()=>Name+(Inlet?" 入口  ":" 出口  ")+Label;
}

// The numeric ID addresses the solver. Label + end follows the vessel when
// editing topology, so a compacted junction can never inherit another load.
internal static class TreeModel
{
    internal const string Kind="Network1D";
    static readonly Lazy<JsonObject> Assets=new(()=>{
        string path=Project.Asset("engine/native-trees.json");
        return File.Exists(path)?JsonNode.Parse(File.ReadAllBytes(path))!.AsObject():new(){["trees"]=new JsonObject(),["outlets"]=new JsonObject()};
    });
    public static JsonObject Trees=>Assets.Value["trees"]!.AsObject();
    public static JsonObject Loads=>Assets.Value["outlets"]!.AsObject();
    public static double Value(JsonNode? node)=>BoundarySignal.Number(node?.ToString());
    public static JsonArray Vessels(JsonObject p)=>p["config"]!["network"]!.AsArray();
    public static JsonObject Trial(JsonObject p)=>p["trial"]!.AsObject();
    public static JsonObject Preset(string type,string id)
    {
        var entry=Trees[type]??throw new InvalidDataException("缺少随包血管树预设");
        var trial=entry["trial"]!.DeepClone();trial["id"]=id;
        return new(){["config"]=entry["config"]!.DeepClone(),["trial"]=trial};
    }
    public static List<Terminal> Ports(JsonArray vessels)
    {
        var ends=new List<Terminal>();
        foreach(var v in vessels){
            var label=v!["label"]!.GetValue<string>();
            ends.Add(new(v["sn"]!.GetValue<int>(),label,true));
            ends.Add(new(v["tn"]!.GetValue<int>(),label,false));
        }
        return ends.GroupBy(e=>e.Number).Where(g=>g.Count()==1).Select(g=>g.First()).OrderBy(p=>p.Number).ToList();
    }
    public static Dictionary<string,JsonObject> States(JsonObject p)=>Trial(p)["states"]!.AsArray()
        .ToDictionary(x=>x![0]!.GetValue<string>(),x=>x![1]!.AsObject());
    public static string Source(string unit)=>unit switch{
        "mL/s" or "cm³/s" or "m³/s" or "L/min"=>"BC_flow","m/s" or "cm/s"=>"BC_velocity",_=>"BC_pressure"};
    public static BoundarySignal Signal(JsonObject state)
    {
        var clean=state.DeepClone().AsObject();clean.Remove("load");clean.Remove("auto");clean.Remove("linkedRcr");
        return BoundarySignal.Read(Source(clean["unit"]!.ToString()),clean);
    }
    public static void ValidateTopology(JsonArray network)
    {
        if(network.Count is <1 or >256)throw new InvalidDataException("血管数须为 1–256");
        var labels=new HashSet<string>();
        var degree=new Dictionary<int,List<bool>>();
        var neighbors=new Dictionary<int,List<int>>();
        int cells=0;
        foreach(var v in network){
            string label=v!["label"]!.GetValue<string>();
            if(!Regex.IsMatch(label,@"\A[A-Za-z][A-Za-z0-9_]{0,63}\z")||!labels.Add(label))
                throw new InvalidDataException("血管标识非法或重复 "+label);
            int a=v["sn"]!.GetValue<int>(),b=v["tn"]!.GetValue<int>();
            if(a==b||a<1||b<1)throw new InvalidDataException(label+" 的两端应为不同的正整数节点");
            foreach(var (x,y,input) in new[]{(a,b,true),(b,a,false)}){
                if(!degree.ContainsKey(x)){degree[x]=[];neighbors[x]=[];}
                degree[x].Add(input);neighbors[x].Add(y);
            }
            int m=v["M"]!.GetValue<int>();
            if(m is <2 or >4000)throw new InvalidDataException(label+" 的网格数需在 2–4000 之间");
            cells+=m;
        }
        if(cells>100000||degree.Keys.Max()!=degree.Count)throw new InvalidDataException("请检查总网格数与节点连续编号");
        foreach(var (id,ends) in degree)
            if(ends.Count>1&&(ends.Count>4||!ends.Contains(true)||!ends.Contains(false)))
                throw new InvalidDataException($"n{id} 必须同时有流入、流出，单个连接点最多四端");
        var visited=new HashSet<int>();var stack=new Stack<int>();stack.Push(1);
        while(stack.TryPop(out int id))if(visited.Add(id))foreach(int n in neighbors[id])stack.Push(n);
        if(visited.Count!=degree.Count)throw new InvalidDataException("存在孤立血管，请重新连线后应用");
        if(Ports(network).Count is <1 or >64)throw new InvalidDataException("外部端口数量须为 1–64");
    }
    static void CheckConvolution(JsonObject values){
        if(values.ContainsKey("convolution") && values["convolution"]?.ToString() is not ("admittance" or "impedance"))
            throw new InvalidDataException("请选择导纳或阻抗卷积");
        if(values.ContainsKey("tailTolerance") &&
           (values["tailTolerance"] is not JsonValue tol || tol.GetValueKind()!=JsonValueKind.Number ||
            !(Value(tol) is >=0 and <=.01)))
            throw new InvalidDataException("卷积尾项容差须为 0 至 0.01");
    }
    public static void CheckLoad(string kind,JsonObject values){
        if(kind=="singleTree")CheckConvolution(values);
        var meta=Loads[kind]?.AsObject()??throw new InvalidDataException("未识别的出口负载 "+kind);
        if(values.ContainsKey("regulation")&&!OutletRegulation.Supports(kind))
            throw new InvalidDataException("该边界不支持末梢调节");
        var control=OutletRegulation.Read(values);
        void Fields(JsonObject data,JsonObject spec,bool main){
            foreach(var key in data.Select(p=>p.Key))
                if(!(main && (key=="regulation" || key=="sections" && kind is ("multiWK" or "pairedMultiWK") ||
                   kind=="singleTree" && key is ("convolution" or "tailTolerance"))) &&
                   !spec.ContainsKey(key))throw new InvalidDataException("未识别的负载参数 "+key);
            foreach(var (key,field) in spec){
                if(field!["type"]!.ToString()=="boolean"){_ = data[key]!.GetValue<bool>();continue;}
                if(data[key] is not JsonValue value||value.GetValueKind()!=JsonValueKind.Number)
                    throw new InvalidDataException("负载需要数值 "+key);
                double number=Value(value);var domain=field["domain"]?.ToString();
                if(domain=="positive"&&number<=0||domain=="nonnegative"&&number<0||
                   field["min"]!=null&&number<Value(field["min"])||field["max"]!=null&&number>Value(field["max"]))
                    throw new InvalidDataException("请检查负载参数 "+key);
            }
        }
        Fields(values,meta["fields"]!.AsObject(),true);
        if(kind is "pairedTree" or "singleTree"){
            if(values.ContainsKey("sections")||Value(values["root"])<Value(values["cutoff"]))
                throw new InvalidDataException("请检查结构树根半径与截止半径");
            if(Value(values["asym"])>1)throw new InvalidDataException("分支面积比应大于 0 且不超过 1");
        }else if(kind is "multiWK" or "pairedMultiWK"){
            if(values["sections"] is not JsonArray {Count:>0 and <=64} sections)throw new InvalidDataException("多支路 WK 需 1–64 条支路");
            for(int i=0;i<sections.Count;i++){
                var s=sections[i]!.AsObject();
                Fields(s,meta["section"]!.AsObject(),false);
                if(s["parallel"]?.GetValue<bool>()==true&&Value(s["I"])<=0)
                    throw new InvalidDataException($"并联支路 {i+1} 的惯性 I 必须大于 0");
            }
            if(control.Enabled&&kind=="pairedMultiWK"&&!sections.Any(s=>s!["parallel"]!.GetValue<bool>()==false&&Value(s["wa"])!=Value(s["wv"])))
                throw new InvalidDataException("调节需要至少一条动静脉权重不同的非并联支路");
        }
    }
    public static void Validate(JsonObject p,bool solver)
    {
        var network=Vessels(p);ValidateTopology(network);
        if(p.Count!=(solver?1:2)||p["config"]!.AsObject().Any(k=>k.Key is not ("network" or "solver" or "blood" or "project_name"))||
           p["config"]!["solver"]?["couplingConservativeJunctions"]?.GetValue<bool>()!=true)
            throw new InvalidDataException("需要明确采用守恒连接的血管树工程");
        if(solver)return;
        var trial=Trial(p);
        var states=States(p);
        var ports=Ports(network);
        if(states.Count!=ports.Count||ports.Any(t=>!states.ContainsKey(t.Key)))throw new InvalidDataException("血管树端口与边界记录不一致");
        var steps=Value(trial["steps"]);
        if(steps!=Math.Truncate(steps)||steps is <1 or >10000||steps*ports.Count>100000||Value(trial["duration"]) is <=0 or >1800)
            throw new InvalidDataException("计算时长须在 1800 秒内，区间数为 1–10000，端口总采样不超过 10 万");
        foreach(var port in ports){
            var state=states[port.Key];
            if(state.ContainsKey("linkedRcr")){
                if(port.Inlet||state["linkedRcr"] is not JsonObject link||link.Count!=2||
                   string.IsNullOrWhiteSpace(link["owner"]?.GetValue<string>())||!link.ContainsKey("regulation"))
                    throw new InvalidDataException("外接 R 或 RCR 的调节记录无效 "+port);
                OutletRegulation.Read(link);
            }
            if(state["load"] is JsonObject load){
                if(port.Inlet)throw new InvalidDataException(port+" 入口不能使用出口负载");
                if(Loads[load["kind"]!.ToString()]?["paired"]?.GetValue<bool>()!=false)
                    throw new InvalidDataException("成对负载请放在主画布上，并分别连接动脉出口和静脉入口");
                try{CheckLoad(load["kind"]!.ToString(),load["params"]!.AsObject());}
                catch(InvalidDataException ex){throw new InvalidDataException(port+" · "+ex.Message,ex);}
            }else Signal(state).Samples(null);
        }
    }

    public static JsonObject Unwrap(JsonObject envelope)
    {
        if(envelope.Count!=4||envelope["version"]?.GetValue<int>()!=1)throw new InvalidDataException("不支持的血管树工程版本");
        var graph=envelope["workspace"]!.AsObject();
        if(graph["format"]?.ToString()=="eon-multiscale-workspace"){
            var layout=graph["layout"]!.AsObject();
            if(graph.Count!=4||graph["schema_version"]?.GetValue<int>()!=1||layout.Any(k=>k.Key=="routing"?k.Value?.ToString()!="orthogonal":k.Key!="groups"||k.Value is not JsonArray {Count:0}))
                throw new InvalidDataException("此工程包含其他分组或布局，未修改当前画布");
            graph=graph["graph"]!.AsObject();
        }
        foreach(var t in envelope["trials"]!.AsArray()){
            var node=graph["nodes"]!.AsArray().SingleOrDefault(n=>n!["id"]!.ToString()==t!["id"]?.ToString()&&n["type"]!.ToString()==Kind)
                ??throw new InvalidDataException("试算记录不属于单棵血管树，未修改当前画布");
            if(node["params"]!.AsObject().ContainsKey("trial"))throw new InvalidDataException("同一血管树存在重复的工况记录");
            node["params"]!.AsObject().Add("trial",t!.DeepClone());
        }
        return graph;
    }
    public static JsonObject Wrap(JsonObject doc)
    {
        var trials=new JsonArray();
        foreach(var node in doc["nodes"]!.AsArray().Where(n=>n!["type"]!.ToString()==Kind)){
            var p=node!["params"]!.AsObject();var t=Trial(p);p.Remove("trial");t["id"]=node["id"]!.ToString();trials.Add(t);
        }
        return trials.Count==0?doc:new(){["format"]="eon-1d-workspace",["version"]=1,["workspace"]=doc,["trials"]=trials};
    }
}
