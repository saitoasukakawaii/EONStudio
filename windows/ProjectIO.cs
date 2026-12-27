using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;

namespace EONStudio;

internal static class Project
{
    public static string Asset(string name) => Path.Combine(AppContext.BaseDirectory, name);
    static readonly string CatalogText = File.ReadAllText(Asset("catalog.json"));
    public static readonly JsonObject Catalog = JsonNode.Parse(CatalogText)!.AsObject();

    [DllImport("eon_studio", CallingConvention = CallingConvention.Cdecl)]
    static extern IntPtr eon_validate_v2(byte[] data, nuint size,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string catalog, int strict);

    public static void Check(byte[] bytes, bool strict)
    {
        if(bytes.AsSpan().IndexOf("Network1D"u8)>=0||bytes.AsSpan().IndexOf("BC_paired"u8)>=0||bytes.AsSpan().IndexOf("BC_terminal"u8)>=0){
            CheckEditor(bytes,strict,solver:true);return;
        }
        if(bytes.AsSpan().IndexOf("adaptive"u8)>=0||bytes.AsSpan().IndexOf("study_substeps"u8)>=0){
            var doc=JsonNode.Parse(bytes)!.AsObject();
            VariableStep.ValidateAndDetach(doc);
        if(doc["settings"] is JsonObject opts)
            foreach(var name in new[]{"cycle_norm","stable_cycles","leaflet_contact"})opts.Remove(name);
            bytes=System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(doc);
        }
        var error = eon_validate_v2(bytes, (nuint)bytes.Length, CatalogText, strict ? 1 : 0);
        if (error != IntPtr.Zero) throw new InvalidDataException(Marshal.PtrToStringUTF8(error));
    }

    // The v2 DLL still checks IDs, geometry, numeric fields and all required
    // endpoints. Give it a temporary type for C only when ref is wired.
    const string Referenced="__studio_referenced_C";
    static JsonObject CreateEditorCatalog()
    {
        var cat=Catalog.DeepClone().AsObject();
        ZeroModels.Register(cat);
        foreach(var key in new[]{"BC_flow","BC_pressure","BC_velocity","Ground"})
            cat[key]=new JsonObject{["ports"]=new JsonArray("p"),["defaults"]=new JsonObject()};
        if(TreeModel.Loads["RCR"]!=null)
            cat[TerminalBoundary.Kind]=new JsonObject{["ports"]=new JsonArray("p"),["defaults"]=new JsonObject()};
        foreach(var name in new[]{"pairedMultiWK","pairedTree"})
            if(TreeModel.Loads[name] is JsonObject entry)
                cat["BC_"+name]=new JsonObject{["ports"]=new JsonArray("in","out"),["defaults"]=entry["defaults"]!.DeepClone()};
        cat[Referenced]=cat["C"]!.DeepClone();
        cat[Referenced]!["ports"]=new JsonArray("p","ref");
        return cat;
    }
    static readonly JsonObject Editor=CreateEditorCatalog();
    static readonly string EditorText=Editor.ToJsonString();
    public static IEnumerable<string> Kinds=>Editor.Where(e=>e.Key!=Referenced&&e.Key!="Pressure"&&
        e.Value?["importOnly"]?.GetValue<bool>()!=true&&e.Value?["ports"] is JsonArray {Count:1 or 2}).Select(e=>e.Key);
    public static JsonNode Entry(string kind)=>Editor[kind]!;
    public static void CheckEditor(byte[] bytes,bool strict,bool validateSamples=true,bool solver=false)
    {
        if(bytes.Length>1048576)throw new InvalidDataException("工程超过 1 MiB");
        var doc=JsonNode.Parse(bytes)!.AsObject();
        VariableStep.ValidateAndDetach(doc);
        if(doc["settings"] is JsonObject opts)
            foreach(var name in new[]{"cycle_norm","stable_cycles","leaflet_contact"})opts.Remove(name);
        JsonObject? active=null;
        var refs=new HashSet<string>();
        foreach(var e in doc["edges"]!.AsArray())
            foreach(var p in new[]{e!["a"],e["b"]})
                if(p?["port"]?.ToString()=="ref")refs.Add(p["node"]!.ToString());
        foreach(var item in doc["nodes"]!.AsArray()){
            var n=item!.AsObject();
            string kind=n["type"]!.GetValue<string>();
            if(kind==Referenced||kind.StartsWith("__tree_",StringComparison.Ordinal))throw new InvalidDataException("非法模块类型");
            if(ZeroModels.Extended(kind)){
                ZeroModels.Check(kind,n["params"]!.AsObject(),strict);
                active??=Editor.DeepClone().AsObject();
                active[kind]=new JsonObject{["ports"]=Editor[kind]!["ports"]!.DeepClone(),["defaults"]=new JsonObject()};
                if(ZeroModels.Special(kind))active[kind]!["ports"]=new JsonArray();
                n["params"]=new JsonObject();continue;
            }
            if(kind==TreeModel.Kind){
                var p=n["params"]!.AsObject();
                if(validateSamples)TreeModel.Validate(p,solver);
                string id=n["id"]!.ToString(),key="__tree_"+id;
                var ports=TreeModel.Ports(TreeModel.Vessels(p)).Select(t=>t.Name).ToHashSet();
                var used=doc["edges"]!.AsArray().SelectMany(e=>new[]{e!["a"],e["b"]})
                    .Where(e=>e!["node"]!.ToString()==id).Select(e=>e!["port"]!.ToString()).ToArray();
                if(used.Distinct().Count()!=used.Length||used.Any(port=>!ports.Contains(port)))
                    throw new InvalidDataException(id+" 的外部端口不存在或被重复连接");
                active??=Editor.DeepClone().AsObject();
                active[key]=new JsonObject{["ports"]=System.Text.Json.JsonSerializer.SerializeToNode(solver?ports.ToArray():used),["defaults"]=new JsonObject()};
                n["type"]=key;n["params"]=new JsonObject();continue;
            }
            if(kind=="C"&&refs.Contains(n["id"]!.ToString()))n["type"]=Referenced;
            if(kind==TerminalBoundary.Kind){
                TerminalBoundary.Check(n["params"]!.AsObject());n["params"]=new JsonObject();continue;
            }
            if(kind is "BC_pairedMultiWK" or "BC_pairedTree"){
                TreeModel.CheckLoad(kind[3..],n["params"]!.AsObject());n["params"]=new JsonObject();continue;
            }
            if(!BoundarySignal.IsSource(kind))continue;
            var signal=BoundarySignal.Read(kind,n["params"]!.AsObject());
            if(validateSamples)signal.Samples(null);
            n["params"]=new JsonObject();
        }
        var data=System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(doc);
        var error=eon_validate_v2(data,(nuint)data.Length,active?.ToJsonString()??EditorText,strict?1:0);
        if(error!=IntPtr.Zero)throw new InvalidDataException(Marshal.PtrToStringUTF8(error));
    }

    public static JsonObject Read(string path)
    {
        if (new FileInfo(path).Length > 1048576) throw new InvalidDataException("工程超过 1 MiB");
        return Parse(File.ReadAllBytes(path));
    }

    public static JsonObject Parse(byte[] bytes)
    {
        Check(bytes, false);
        return JsonNode.Parse(bytes)!.AsObject();
    }

    public static void Save(string path, byte[] bytes)
    {
        var (graph,_)=ZeroOptions.Unpack(bytes);
        CheckEditor(graph, false);
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temp, bytes);
            File.Move(temp, path, true);
        }
        finally { File.Delete(temp); }
    }
}

// Optional 0D controls use the existing Studio envelope. Only accept the
// subset we can round-trip, and validate the enclosed graph with the v2 DLL.
public sealed record ZeroOptions(int Steps=800,int Minimum=2,int Maximum=80,double Tolerance=1e-5)
{
    public void Validate()
    {
        if(Steps is <2 or >100000||Minimum<2||Maximum<2||Maximum>100000||Minimum>Maximum||
           !double.IsFinite(Tolerance)||Tolerance<=0||Tolerance>=1)
            throw new InvalidDataException("每拍步数应为 2–100000，计算拍数须满足 2 ≤ 最少拍数 ≤ 最多拍数 ≤ 100000，容差须大于 0 且小于 1。");
    }
    internal JsonObject Values()=>new(){["steps_per_cycle"]=Steps,["min_cycles"]=Minimum,
        ["max_cycles"]=Maximum,["tol"]=Tolerance};
    internal static (byte[] graph,ZeroOptions options) Unpack(byte[] input)
    {
        var (raw,_,options,_)=ReadDocument(input);
        return (raw,options);
    }

    internal static (byte[] raw,JsonObject document,ZeroOptions options,string solver) ReadDocument(byte[] input)
    {
        if(input.Length>1048576)throw new InvalidDataException("工程超过 1 MiB");
        JsonObject obj;
        try{obj=JsonNode.Parse(input) as JsonObject??throw new InvalidDataException("需要 EON 工程");}
        catch(System.Text.Json.JsonException ex){throw new InvalidDataException("工程 JSON 损坏，无法读取。",ex);}
        if(!obj.ContainsKey("format"))return (input,obj,new(),"auto");
        if(obj["format"]?.ToString()=="eon-1d-workspace")
        {
            var tree=TreeModel.Unwrap(obj);
            return (System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(tree),tree,new(),"auto");
        }
        if(obj["canvas"]?["format"]?.ToString()=="eon-1d-workspace"){
            obj["canvas"]=TreeModel.Unwrap(obj["canvas"]!.AsObject()).DeepClone();
            if(obj["zero"] is JsonObject {Count:0})obj["zero"]=new ZeroOptions().Values();
        }
        if(obj.Count!=5||obj["format"]?.ToString()!="eon-studio-workspace"||obj["version"]?.GetValue<int>()!=1||
           obj["solver"]?.ToString() is not ("auto" or "zero" or "mixed" or "tree")||obj["canvas"] is not JsonObject canvas||canvas["version"]?.GetValue<int>()!=2||
           obj["zero"] is not JsonObject zero||zero.Count!=4||
           !new[]{"steps_per_cycle","min_cycles","max_cycles","tol"}.All(k=>zero[k] is JsonValue))
            throw new InvalidDataException("工程设置、布局或试算数据版本不兼容，未修改当前画布。");
        var options=new ZeroOptions(zero["steps_per_cycle"]!.GetValue<int>(),zero["min_cycles"]!.GetValue<int>(),
            zero["max_cycles"]!.GetValue<int>(),zero["tol"]!.GetValue<double>());
        options.Validate();
        return (System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(canvas),canvas,options,obj["solver"]!.ToString());
    }
    internal byte[] Pack(JsonObject graph,string solver="auto")
    {
        Validate();
        var bytes=System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new JsonObject{
            ["format"]="eon-studio-workspace",["version"]=1,["solver"]=solver,
            ["zero"]=Values(),["canvas"]=TreeModel.Wrap(graph)});
        if(bytes.Length>1048576)throw new InvalidDataException("工程超过 1 MiB");
        return bytes;
    }
}
