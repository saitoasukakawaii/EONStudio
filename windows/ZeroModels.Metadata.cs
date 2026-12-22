using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace EONStudio;

internal static partial class ZeroModels
{
    static readonly Lazy<JsonObject> Library=new(()=>{
        var path=Project.Asset("engine/native-models.json");
        return File.Exists(path)?JsonNode.Parse(File.ReadAllBytes(path))!.AsObject():new();
    });
    public static JsonObject Examples=>Library.Value["examples"]?.AsObject()??new();
    public static bool Special(string kind)=>kind is "Z_Cuff" or "Z_MynardHeart" or "Z_Diaphragm";
    public static string Kind(string type)=>"Z_"+type.Replace('/','_');
    public static string Type(string kind)=>kind[2..].Split('_')[0];
    public static bool Extended(string kind)=>kind.StartsWith("Z_",StringComparison.Ordinal);
    public static JsonObject? Schema(string kind)=>Extended(kind)?Project.Entry(kind)?["fields"]?.AsObject():null;
    internal static void Register(JsonObject catalog){
        var library=Library.Value;
        if(library["fields"] is not JsonObject fields)return;
        foreach(var (key,def) in fields){
            var name=Kind(key);
            // Older schemas omit units. Resolve ambiguous names on the module,
            // so the inspector and parameter studies use the same dimensions.
            if(key=="Bed"&&def?["R0"] is JsonObject r)r["unit"]??="mmHg·s/mL";
            if(key=="MynardValve"&&def?["rho"] is JsonObject rho)rho["unit"]??="g/cm³";
            var defaults=library["defaults"]?[key];
            var ports=def!["from"]==null?new JsonArray("p"):new JsonArray("in","out");
            catalog[name]=new JsonObject{["ports"]=ports,["defaults"]=defaults?.DeepClone()??new JsonObject(),
                ["fields"]=def.DeepClone(),["importOnly"]=defaults==null||catalog.ContainsKey(key)};
        }
        catalog["Z_Net"]=new JsonObject{["ports"]=new JsonArray("p"),["defaults"]=new JsonObject(),["fields"]=new JsonObject(),["importOnly"]=true};
    }
    internal static void Check(string kind,JsonObject data,bool strict){
        var schema=Schema(kind)??throw new InvalidDataException("未知的 0D 模块 "+kind);
        foreach(var (key,value) in data){
            var field=schema[key]??throw new InvalidDataException("未识别的参数 "+key);
            if(key is "name" or "from" or "to" or "type"||value==null)throw new InvalidDataException("非法参数 "+key);
            if(field["type"]!.ToString()=="text"){
                if(value.GetValueKind()!=JsonValueKind.String||value.ToString().Length is 0 or >128)throw new InvalidDataException("请核对 "+key);
            }else if(value.GetValueKind()!=JsonValueKind.Number||!double.IsFinite(TreeModel.Value(value)))throw new InvalidDataException("请核对 "+key);
        }
        if(strict)foreach(var (key,field) in schema)
            if(key is not ("type" or "name" or "from" or "to")&&field!["optional"]?.GetValue<bool>()==false&&!data.ContainsKey(key))
                throw new InvalidDataException(kind+" 缺少参数 "+key);
    }
}
