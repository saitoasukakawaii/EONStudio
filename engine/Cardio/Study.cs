using System.Text.Json;
using System.Text.Json.Nodes;

namespace EONStudio;
static partial class Program {
    // Positions are saved for editing and never consulted by any numerical solver.
    static JsonObject StudyDocument(Graph graph) {
        var document=graph.EditorDocument();
        foreach(var item in document["nodes"]!.AsArray().OfType<JsonObject>()) {
            item.Remove("x");item.Remove("y");
        }
        return document;
    }
    static async Task<object> Study(JsonObject request,CancellationToken token) {
        var graph=Model(request);
        var source=graph.Export();
        var tools=request["tools"]?.Deserialize<Tools>(Json)??RuntimeFiles.Bundled;
        var available=CanvasStudy.Fields(graph);
        if(request.Str("action")=="baseline"){
            var reply=(await Solve(graph,request.WithRun(),token));
            return new {output=reply,fields=available};
        }
        var mode=request.Str("mode");
        var algorithm=request["algorithm"]?.ToString()??"gauss_newton";
        if(mode is not ("sensitivity" or "morris" or "sobol" or "inverse") || algorithm is not ("gauss_newton" or "pattern"))
            throw new InvalidDataException("未知的研究算法");
        var baselineRun=RunArchive.Describe(request.Str("folder"));
        var baseline=RunArchive.Replay(baselineRun,token);
        var original=RunArchive.Snapshot(baselineRun);
        if(!JsonNode.DeepEquals(StudyDocument(original),StudyDocument(graph))||original.Zero!=graph.Zero||original.Solver!=graph.Solver)
            throw new InvalidDataException("基线算例和当前工程不一致，请重新计算");
        var fields=request["fields"]!.AsArray().Select(raw=>{
            var f=raw!.AsObject();
            var field=available.Single(v=>v.Owner==f.Str("owner")&&v.Key==f.Str("key"));
            field.Lower=f.Num("lower");field.Upper=f.Num("upper");field.Prior=f["prior"]?.ToString()??"";
            return field;
        }).ToArray();
        if(fields.Distinct().Count()!=fields.Length)throw new InvalidDataException("请勿重复选择同一参数");
        var targets=request["targets"]!.AsArray().Select(raw=>{
            var t=raw!.AsObject();
            var trace=baseline.Traces.SingleOrDefault(s=>s.Name==t.Str("name"))
                ??throw new InvalidDataException("请选择基线中可用的响应通道");
            if(t.Str("metric") is not ("均值" or "波形" or "最大值" or "最小值" or "末值"))
                throw new InvalidDataException("无效的响应指标");
            return CanvasStudy.Target.Create(trace,t.Str("metric"),t.Num("weight"),t.Num("scale"),t["text"]?.ToString()??"",mode=="inverse");
        }).ToArray();
        int Read(string key,int fallback)=>request[key]?.GetValue<int>()??fallback;
        var folder=NewFolder(request,"studies");
        var result=await CanvasStudy.Compute(source,baseline,fields,targets,mode,algorithm,Read("budget",32),
            Read("samples",4),Read("seed",42),Read("levels",4),request["step"]?.GetValue<double>()??.002,
            folder,n=>Progress($"正在计算第 {n} 组参数"),token,tools);
        object? calibrated=null;
        if(mode=="inverse"){
            var values=result["final_parameters"]!.Deserialize<double[]>()!;
            var next=CanvasStudy.With(source,fields,values);
            await File.WriteAllBytesAsync(Path.Combine(folder,"calibrated.eon"),next.Export(),token);
            calibrated=Workspace(next);
        }
        return new {report=result,folder,candidate=calibrated,fields};
    }
    static JsonObject WithRun(this JsonObject obj){
        var copy=obj.DeepClone().AsObject();copy["action"]="run";return copy;
    }
    private sealed class RefinementProgress:IProgress<string>{public void Report(string value)=>Progress(value);}
    static async Task<object> Refine(JsonObject request,CancellationToken token){
        var graph=Model(request);graph.ValidateRoute();
        var folder=NewFolder(request,"refinement");
        var tools=request["tools"]?.Deserialize<Tools>(Json)??RuntimeFiles.Bundled;
        var substeps=request["substeps"]?.GetValue<int>()??4;
        if(substeps is <2 or >512)throw new InvalidDataException("子步数须在 2–512 范围内");
        double limit=request["limit"]?.GetValue<double>()??1;
        if(!(limit>0&&double.IsFinite(limit))) throw new InvalidDataException("相对阈值须大于零");
        var result=await Refinement.Run(graph.Export(),tools,folder,new RefinementProgress(),token,substeps);
        var rows=result.Channels.Select(c=>new{c.Name,c.Label,c.Unit,c.Rows,pass=c.Pass(limit),verdict=c.Verdict(limit)});
        return new {folder,levels=result.Levels,channels=rows};
    }
}
