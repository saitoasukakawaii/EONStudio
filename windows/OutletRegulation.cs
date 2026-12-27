using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace EONStudio;

// Keep the load schema available to both desktop and headless validation.
internal sealed partial class TerminalBoundary
{
    internal const string Kind="BC_terminal";
    internal static JsonObject Create(string kind)=>new(){
        ["kind"]=kind,["params"]=TreeModel.Loads[kind]!["defaults"]!.DeepClone()
    };
    internal static void Check(JsonObject block){
        string? kind=block["kind"]?.ToString();
        if(block.Count!=2||!OutletRegulation.Supports(kind)||TreeModel.Loads[kind!]?["paired"]?.GetValue<bool>()!=false||
           block["params"] is not JsonObject values)throw new InvalidDataException("请选择单端 Windkessel 或小血管树");
        TreeModel.CheckLoad(kind!,values);
    }
}

// Studio owns the switch on each hydraulic load. Time is always in seconds,
// referenceFlow is stored in SI. The editor alone converts it to mL/s.
internal sealed record OutletRegulation(bool Enabled=false,double Tau=300,uint UpdateCycles=0,
    double Gain=.2,double ReferenceFlow=0,bool Pulsatility=true,double RadiusTolerance=1e-6)
{
    internal const double Epsilon=2.2204460492503131e-16;
    internal static bool Supports(string? kind)=>kind is "R" or "RC" or "RCR" or "RCRL" or
        "multiWK" or "singleTree" or "pairedMultiWK" or "pairedTree";
    internal static bool Active(JsonNode? values)=>values?["regulation"]?["enabled"]?.GetValue<bool>()==true;

    internal static OutletRegulation Read(JsonObject values,string property="regulation"){
        if(!values.ContainsKey(property))return new();
        if(values[property] is not JsonObject data||!data.ContainsKey("enabled")||
           data.Any(k=>k.Key is not ("enabled" or "tau" or "gain" or "referenceFlow" or
               "pulsatility" or "updateCycles" or "radiusTolerance")))
            throw new InvalidDataException("末梢调节设置缺少开关或包含未知参数");
        bool Flag(string key,bool fallback)=>!data.ContainsKey(key)?fallback:
            data[key] is JsonValue v&&v.TryGetValue<bool>(out var b)?b:
            throw new InvalidDataException("调节开关应为布尔值 "+key);
        double Number(string key,double fallback)=>!data.ContainsKey(key)?fallback:
            data[key] is JsonValue v&&v.GetValueKind()==JsonValueKind.Number?TreeModel.Value(v):
            throw new InvalidDataException("调节参数应为数值 "+key);
        double cycles=Number("updateCycles",0);
        if(cycles is <0 or >uint.MaxValue||cycles!=Math.Truncate(cycles)||
           data["updateCycles"]?.ToJsonString().IndexOfAny(['.','e','E'])>=0)
            throw new InvalidDataException("更新间隔应为非负整数，0 表示自动");
        return new OutletRegulation(Flag("enabled",false),Number("tau",300),(uint)cycles,Number("gain",.2),
            Number("referenceFlow",0),Flag("pulsatility",true),Number("radiusTolerance",1e-6)).Validate();
    }
    internal OutletRegulation Validate(){
        if(!double.IsFinite(Tau)||Tau<=0)throw new InvalidDataException("时间常数 τ 必须大于 0 秒");
        if(!(Gain is >=0 and <=.5))throw new InvalidDataException("调节增益应为 0 至 0.5");
        if(!double.IsFinite(ReferenceFlow*1e6)||ReferenceFlow<0)throw new InvalidDataException("参考流量应为非负有限值");
        if(!(RadiusTolerance is >=0 and <1))throw new InvalidDataException("半径阈值应大于等于 0 且小于 1");
        return this;
    }
    internal uint Interval(double period){
        if(!double.IsFinite(period)||period<=0)throw new InvalidDataException("请检查全局心率");
        if(UpdateCycles>0)return UpdateCycles;
        var beats=Tau/period/10;
        if(beats>uint.MaxValue)throw new InvalidDataException("自动间隔过大，请指定更新间隔");
        return (uint)Math.Max(1,Math.Floor(beats+8*Epsilon*beats));
    }
    internal JsonObject Encode()=>new(){
        ["enabled"]=Enabled,["tau"]=Tau,["updateCycles"]=UpdateCycles,["gain"]=Gain,
        ["referenceFlow"]=ReferenceFlow,["pulsatility"]=Pulsatility,["radiusTolerance"]=RadiusTolerance
    };

    internal static void CheckRun(JsonArray waves,double period,double duration){
        int active=0;
        foreach(var w in waves){
            if(w?["params"] is not JsonObject values||!values.ContainsKey("regulation"))continue;
            if(!Supports(w["kind"]?.ToString()))throw new InvalidDataException($"n{w["node"]} 不支持末梢调节");
            var options=Read(values);
            if(!options.Enabled)continue;
            options.Interval(period);
            if(++active*Math.Ceiling(duration/period)>100000)throw new InvalidDataException("逐拍调节记录不能超过 10 万行，请缩短时长或减少调节出口");
        }
        if((duration>60||waves.Any(w=>w?["repeat"]!=null))&&waves.All(w=>w?["kind"]?.ToString() is "pressure" or "flow" or "velocity"))
            throw new InvalidDataException("纯波形计算时长上限 60 秒，长时计算请使用出口负载");
    }
}
