using System.Text.Json;
using System.Text.Json.Nodes;

namespace EONStudio;

static partial class Program {
    static IEnumerable<object> Experiments() {
        object F(string key,string label,object? value=null,string type="real")=>new{key,label,value,type};
        object M(string key,string title,string group,params object[] fields)=>new{key,title,group,fields};
        object[] Loss()=>[F("lossLength","等效长度 (mm)",48),F("lossPercent","面积损失 (%)",75),F("viscosity","黏度 (mPa·s)",4),F("kt","分离损失系数 Kt",1.52)];
        object[] AnalysisFields()=>[F("area","两端参考面积 (mm²)",20),F("rho","密度 (kg/m³)",1060),F("spectrum","分析频谱",true,"bool"),
            F("speed","共同波速 (m/s)",5),F("bins","谐波数",8),F("floor","相对幅值阈值",.0001),F("timing","计时误差 (ms)",0),F("symmetric","对称散射",false,"bool")];
        const string cuff="袖带",network="心脏与血管",waves="波分析",liang="Liang 模型";
        yield return M("heart","心脏与 55 段动脉",network,F("factor","末端总阻力倍率 (1–1.5)",1));
        yield return M("fit","Windkessel 联合反演与置信区域",network,F("model","导入观测 CSV",null,"file"),
            F("sigma","压力标准差 (mmHg)",2),F("cutoff","Δχ² 阈值",5.99),F("span","中心两侧范围 (%)",5));
        yield return M("micro","动静脉微循环",network);
        yield return M("heart-loss","心脏与狭窄闭环",network,[F("scale","末端阻力倍率",1),..Loss()]);
        yield return M("lesion","病变与直管对照",network,[F("ratio","中心与正常面积比 (%)",25),F("length","病变长度 (mm)",48),
            F("rp","Rp (mmHg·s/mL)",1.8658),F("rd","Rd (mmHg·s/mL)",14.0239),F("compliance","C (mL/mmHg)",.0234),
            F("mean","平均流量 (mL/s)",6),F("period","周期 (s)",1.1),F("inlet","入口 CSV",null,"file"),..AnalysisFields()]);
        foreach(var (id,label) in new[]{("zero-arm","0D 上臂"),("zero-wrist","0D 腕部"),("one-arm","1D 上臂"),("one-wrist","1D 腕部")}){
            bool arm=id.EndsWith("arm");
            object[] sites=arm?[F("brachial","肱动脉传压系数",1)]:[F("radial","桡动脉传压系数",1),F("ulnar","尺动脉传压系数",.85)];
            yield return M(id,label+"袖带",cuff,[F("peak","指令峰值 (mmHg)",150),F("compare","同时运行 0D 和 1D 对照",false,"bool"),
                F("air_ml","参考气量 (mL)",arm?180:70),F("start_s","开始时刻 (s)",1),F("inflate_s","充气 (s)",2),
                F("hold_s","平台 (s)",1),F("deflate_s","放气 (s)",3),..sites]);
        }
        yield return M("branch","袖带与下游分叉响应",cuff,F("threshold","总压差阈值 (Pa)",10));
        yield return M("liang-reflection","2012 · 肱动脉反射",liang);
        foreach(var (id,title) in new[]{("arm","2013 · 1D 上臂"),("lumped","2013 · 0D 上臂"),("segmented","0D 分段复张"),
            ("contact","1D 局部闭塞"),("loop","混合闭环 · 1D 袖带"),("zero-loop","混合闭环 · 0D 袖带"),("tree","混合闭环 · 55 段动脉")}){
            List<object> fields=[F("factor","指令峰值 (mmHg)",id=="tree"?180:160)];
            if(id is "loop" or "zero-loop" or "tree")fields.Add(F("calibration","模型版本",0,id=="tree"?"calibration":"nonlinear"));
            if(id=="tree")fields.Add(F("level","刚度等级 0–5",0));
            yield return M("liang-"+id,title,liang,fields.ToArray());
        }
        yield return M("periodic","55 段动脉周期频域响应",waves,F("factor","末端总阻力倍率",1));
        yield return M("paths","五段树多路径波反射",waves);
        yield return M("wave","病变三点波分析",waves,[F("model","三点压力或流量 CSV",null,"file"),F("reference","参考 CSV",null,"file"),
            F("useProbes","使用当前结果的三点通道",false,"bool"),F("loss","回放狭窄压降",false,"bool"),..Loss(),..AnalysisFields()]);
        yield return M("wave-track","当前血管树 · 路径追踪",waves,F("probe","测点节点",2),F("fraction","相对位置",.5),
            F("horizon","追踪时长 (s)",.3),F("floor","幅值阈值",.001),F("via","途经节点"));
        yield return M("wave-beat","当前血管树 · 全周期波分析",waves,F("beat","倒数第几拍",1),
            F("nodes","测点编号，逗号分隔",null,"text"),F("station","绘图节点，如 n1",null,"text"),F("speed","指定波速 (m/s)"),
            F("bins","谐波数",8),F("events","事件筛选阈值",.01),F("smooth","平滑处理",false,"bool"),
            F("shoulder","肩峰时间 (ms)"),F("timing","计时误差 (s)"),F("valve","瓣膜关闭时间 (s)"),
            F("tau","历史时间常数 (s)"),F("pout","下游压力 (Pa)",0),F("rcR","储库阻力 (Pa·s/m³)"),
            F("rcC","顺应性 (m³/Pa)"),F("rcInf","远端压力 (Pa)",0),F("rcInitial","初始压力 (Pa)",10000),
            F("distance","自定义路径长度 (m)"),F("up","上游节点"),F("down","下游节点"));
    }
    static async Task<JsonObject> Research(JsonObject request,string folder,CancellationToken token) {
        var body=request["body"]!.DeepClone().AsObject();
        var id=body.Str("kind");
        if(id is "wave-track" or "wave-beat" || (id=="wave" && body["useProbes"]?.GetValue<bool>()==true)){
            Graph model;
            Result? result=null;
            if(request["folder"] is JsonValue location && id!="wave-track"){
                var run=RunArchive.Describe(location.GetValue<string>());
                result=RunArchive.Replay(run,token);
                model=RunArchive.Snapshot(run);
            }else model=Model(request);
            if(id=="wave"){
                if(result==null)throw new InvalidDataException("请先运行含三组压力和流量的模型");
                var keys=request["probes"]!.Deserialize<string[]>()!;
                if(keys.Length!=6)throw new InvalidDataException("请选择三个压力和三个流量通道");
                var probes=keys.Select((name,i)=>result.Traces.SingleOrDefault(t=>t.Name==name && t.Unit==(i<3?"Pa":"m³/s"))).ToArray();
                body["model"]=NetworkAnalysis.Three(probes,BoundaryPorts.Period(model));
            }else NetworkAnalysis.Prepare(body,model,result);
        }
        if(id=="lesion")body["kind"]="periodic";
        bool direct=id is "heart" or "periodic" or "paths" or "micro" || id.StartsWith("liang-",StringComparison.Ordinal);
        Progress("计算模块 "+id+" · "+folder);
        var resultData=await DesktopWorker.Run(direct?"lab":"research",body,folder,token);
        if(!direct)await File.WriteAllTextAsync(Path.Combine(folder,"charts.json"),resultData.ToJsonString(),token);
        return resultData;
    }
}
