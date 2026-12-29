using System.Runtime.InteropServices;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace EONStudio;

// Only geometry is needed by the shared canvas model. All views live in SwiftUI/AppKit.
public readonly record struct Point(double X,double Y);
public enum HorizontalAlignment { Left, Right, Center }
public enum Visibility { Visible, Collapsed }

static partial class Program
{
    static readonly JsonSerializerOptions Json = new() {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };
    static string Str(this JsonNode obj,string key) =>
        obj[key]?.GetValue<string>() ?? throw new InvalidDataException("缺少字段 "+key);
    static double Num(this JsonNode obj,string key) => TreeModel.Value(obj[key]);
    static void Emit(object data) => Console.WriteLine(JsonSerializer.Serialize(data,Json));
    static void Progress(string line,bool error=false) => Emit(new {progress=line,error});
    static string Root(JsonObject request)
    {
        var root = request["root"]?.GetValue<string>() ?? Tools.Home;
        if (!Path.IsPathFullyQualified(root)) throw new InvalidDataException("请指定完整工作目录");
        return root;
    }
    static string NewFolder(JsonObject request,string group) =>
        Path.Combine(Root(request),group,DateTime.Now.ToString("yyyyMMdd-HHmmss")+"-"+Guid.NewGuid().ToString("N"));
    static Graph Model(JsonObject request) => request["state"] is JsonObject state
        ? Graph.Restore(JsonSerializer.SerializeToUtf8Bytes(state,Json))
        : Example(request.Str("example"));
    static async Task<int> Main()
    {
        Console.InputEncoding = new UTF8Encoding(false);
        Console.OutputEncoding = new UTF8Encoding(false);
        using var cancel = new CancellationTokenSource();
        using var signal = PosixSignalRegistration.Create(PosixSignal.SIGTERM,ctx=>{
            ctx.Cancel = true;
            cancel.Cancel();
        });
        try {
            // One request per process. A failed or cancelled solve cannot taint the next job.
            var input = await Console.In.ReadLineAsync(cancel.Token);
            if (input == null || input.Length>64*1024*1024) throw new InvalidDataException("请求为空或过大");
            var request=JsonNode.Parse(input)!.AsObject();
            var result=await Dispatch(request,cancel.Token);
            cancel.Token.ThrowIfCancellationRequested();
            Emit(new {result});
            return 0;
        } catch (Exception error) {
            if (Environment.GetEnvironmentVariable("EON_DEBUG_CORE")=="1") Console.Error.WriteLine(error);
            Emit(new {failure=cancel.IsCancellationRequested?"已停止计算":error.Message});
            return cancel.IsCancellationRequested?130:1;
        }
    }

    static async Task<object> Dispatch(JsonObject r,CancellationToken token)
    {
        switch(r.Str("action")){
            case "startup": return new {library=Library(),workspace=Workspace(ZeroSolver.Example())};
            case "catalog": return Library();
            case "meshAudit": return new {volumeUnit="m³",report=MeshAudit.Read(r.Str("path"))};
            case "assistant": return await AssistantBridge(r,token);
            case "assistantContext": return AssistantContext(r);
            case "assistantApply": return AssistantApply(r);
            case "example": return Workspace(Example(r.Str("example")));
            case "open": return Workspace(Graph.Load(r.Str("path")));
            case "ctaTree": return Workspace(CtaCardio.CtaGraph(r.Str("folder")));
            case "import":{
                var path=r.Str("path");
                if(new FileInfo(path).Length>1048576)throw new InvalidDataException("0D 配置超过 1 MiB");
                var data=await DesktopWorker.Run("model",new {source=await File.ReadAllTextAsync(path,token)},Root(r),token);
                return Workspace(ZeroModels.Import(data));
            }
            case "save":{
                var graph=Model(r);
                Project.Save(r.Str("path"),graph.Export());
                return new {ok=true};
            }
            case "edit": return Workspace(Edit(Model(r),r));
            case "signal": return Signal(r);
            case "validate": case "run": return await Solve(Model(r),r,token);
            case "regulationControl":{
                var tools=r["tools"]?.Deserialize<Tools>(Json)??RuntimeFiles.Bundled;
                var folder=NewFolder(r,"runs");
                Progress("正在核对原任务快照并计算关闭调节的对照组");
                var study=await RegulationComparison.RunControl(tools,r.Str("folder"),folder,
                    (err,msg)=>Progress(msg,err),token);
                token.ThrowIfCancellationRequested();
                using var table=new StringWriter(System.Globalization.CultureInfo.InvariantCulture);
                study.WriteCsv(table);
                return new {study,folder,csv=table.ToString()};
            }
            case "history": return new {runs=RunArchive.List(Path.Combine(Root(r),"runs"),token)};
            case "package":{
                ResultPackage.Write(r.Str("folder"),r.Str("path"),token);
                return new {ok=true};
            }
            case "unpack":{
                var folder=NewFolder(r,"runs");
                Directory.CreateDirectory(Path.GetDirectoryName(folder)!);
                var snapshot=ResultPackage.Read(r.Str("path"),folder,token);
                return new {output=Output(snapshot.Output,folder,r),workspace=Workspace(snapshot.Snapshot)};
            }
            case "replay":{
                var run=RunArchive.Describe(r.Str("folder"));
                var result=RunArchive.Replay(run,token);
                return new {output=Output(result,run.Folder,r),workspace=Workspace(RunArchive.Snapshot(run))};
            }
            case "profiles": case "separate": return FieldStudy(r,token);
            case "parameters": return new {fields=CanvasStudy.Fields(Model(r))};
            case "baseline": case "study": return await Study(r,token);
            case "refine": return await Refine(r,token);
            case "research": {
                string folder=NewFolder(r,"research");
                var report=await Research(r,folder,token);
                return new {folder,report};
            }
            case "waves":
                Environment.SetEnvironmentVariable("LOCALAPPDATA",Root(r));
                return await DesktopWorker.Run("waves",r["body"]!.AsObject(),Root(r),token);
            default: throw new InvalidDataException("未识别的工作台请求");
        }
    }

    static async Task<object> Solve(Graph graph,JsonObject request,CancellationToken token)
    {
        graph.ValidateRoute();
        var check=request.Str("action")=="validate";
        string folder=NewFolder(request,check?"checks":"runs");
        string route=graph.Route;
        Result? result=null;
        string label=route switch{"zero"=>"0D","tree"=>"1D",_=>"0D–1D"};
        Progress("正在检查 "+label+" 工程与边界条件");
        if(route=="mixed"){
            var plan=MixedDrivers.Compile(graph);
            var tools=request["tools"]?.Deserialize<Tools>(Json)??RuntimeFiles.Bundled;
            result=await Runner.Run(tools,plan,folder,check,(err,msg)=>Progress(msg,err),token);
        } else {
            graph.Export(true);
            var config=route=="tree"?TreeRun.Compile(graph):ZeroSolver.Compile(graph);
            if(!check){
                Progress("开始计算 "+label+" · "+folder);
                result=route=="tree"?await TreeRun.Run(config,graph.Export(),folder,token):
                        await ZeroSolver.Run(config,graph.Export(),folder,token);
                token.ThrowIfCancellationRequested();
                RunArchive.CompleteLocal(folder,label,request["title"]?.ToString()??label,result,token);
            }
        }
        return result==null ? new {status=label+" 工程通过编译检查",route}
                            : Output(result,folder,request);
    }

    static object Output(Result result,string folder,JsonObject r)
    {
        // Keep large networks responsive. Replay can request any channel at original resolution.
        var selected=r["channels"]?.Deserialize<string[]>()?.ToHashSet();
        var full=selected!=null || result.Traces.Sum(t=>(long)t.Y.Length)<=300000;
        var traces=result.Traces.Select((t,i)=>{
            bool include=selected?.Contains(t.Name)??(full || i<4);
            return new {t.Name,t.Caption,t.Unit,t.Hold,t.Elapsed,count=t.Y.Length,low=t.Y.Min(),high=t.Y.Max(),mean=t.Y.Average(),
                x=include?t.X:null,y=include?t.Y:null};
        });
        return new {result.Status,result.Periodic,result.Audit,result.ZeroCycle,result.Steps,folder,traces,
            canCompareRegulation=result.Traces.Any(t=>t.Name.EndsWith("_beat_q",StringComparison.Ordinal))&&
                result.Traces.Any(t=>t.Name.EndsWith("_updates",StringComparison.Ordinal)),
            profiles=File.Exists(Path.Combine(folder,"output",result.Periodic?"periodic_labels.csv":"fields.csv"))};
    }
}
