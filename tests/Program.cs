using System.Text.Json.Nodes;
using System.Text.Json;
using EONStudio;

if (args[0]=="--draft-child") return await SessionTests.Child(args[1]);
if (args[0]=="--assistant") { await AssistantTests.Run(); return 0; }

// The child process only tests failure handling. Numerical checks use upstream eon-multiscale.
if (args[0]=="--coupling-options-version") { Console.WriteLine("UNKNOWN"); return 0; }
if (args[0]=="manifest.json")
{
    Console.WriteLine("stdout marker");
    Console.Error.WriteLine("stderr marker");
    switch (Path.GetFileName(Environment.CurrentDirectory))
    {
        case "fail": return 17;
        case "wait":
            File.WriteAllText("started","1");
            await Task.Delay(30000);
            return 0;
        case "partial":
            Directory.CreateDirectory("output");
            File.WriteAllText("output/complete.json","{\"status\":\"completed\",\"accepted_steps\":1}");
            File.WriteAllText("output/interfaces.csv","time_s,junction,pressure_pa,residual_m3,iterations,rejected_steps\n0.1,broken\n");
            return 0;
        default: return 0;
    }
}

var root=Path.GetFullPath(args[1]);
Directory.CreateDirectory(root);
await AssistantTests.Run();
await SessionTests.Run(root);
ResultTests.Export(root);
RuntimeTests.Run(root);
var input=File.ReadAllBytes(Project.Asset("pulse.eon"));
var tools=new Tools(OperatingSystem.IsWindows() ? "python.exe" : "python3",
    Path.GetFullPath(args[0]),Environment.ProcessPath!);
Task<Result?> Run(string name,CancellationToken token=default) =>
    Runner.Run(tools,input,Path.Combine(root,name),false,(_,line)=>Console.WriteLine(line),token);

if (args.Length==3)
{
    tools=tools with { Solver=Path.GetFullPath(args[2]) };
    var result=await Run("native");
    if (result?.Traces.Count!=4 || result.Traces.Any(t=>t.X.Length<20 || Math.Abs(t.X[^1]-.008)>1e-12))
        throw new Exception("Incomplete native pressure/residual response");
    ResultTests.Replay(root,"native",result);
    Console.WriteLine("Native solver and 4 waveform channels passed");
    var doc=JsonNode.Parse(input)!;
    doc["settings"]!["periodic"]=new JsonObject { ["phases"]=16, ["max_cycles"]=2, ["consecutive"]=2 };
    doc["settings"]!["coupling"]=new JsonObject { ["linear_solver"]="sparse_gmres", ["gmres_restart"]=12 };
    input=JsonSerializer.SerializeToUtf8Bytes(doc);
    var beats=await Run("native-periodic");
    if (beats==null || !beats.Status.Contains("未收敛") || !beats.Status.Contains("共 2 拍") ||
        !beats.Traces.Any(t=>t.Name=="p_EON_J1") || beats.Traces.Any(t=>t.X.Length!=16 || t.X[^1]!=.8))
        throw new Exception("Periodic native integration failed");
    ResultTests.Replay(root,"native-periodic",beats);
    Console.WriteLine($"Native periodic sparse GMRES passed with {beats.Traces.Count} channels");
    return 0;
}

foreach (string name in new[]{"fail","missing","partial"})
{
    try { await Run(name); throw new Exception("Invalid task accepted: "+name); }
    catch (InvalidOperationException ex) when (name=="fail" && ex.Message.Contains("17")) {}
    catch (IOException) when (name=="missing") {}
    catch (InvalidDataException) when (name=="partial") {}
    string stdout=File.ReadAllText(Path.Combine(root,name,"run.log"));
    string stderr=File.ReadAllText(Path.Combine(root,name,"error.log"));
    if (!stdout.Contains("图编译器   "+tools.Compiler) || !stdout.Contains("启动求解器   "+tools.Solver))
        throw new Exception("Missing runner messages in the on-disk run log");
    if (!stdout.Contains("stdout marker") || stdout.Contains("stderr marker") ||
        !stderr.Contains("stderr marker") || stderr.Contains("stdout marker"))
        throw new Exception("Stream separation failed");
}

if (RunArchive.List(root,default).Count!=0) throw new Exception("Failed task was archived");
var custom=JsonNode.Parse(input)!;
custom["settings"]!["coupling"]=new JsonObject { ["linear_solver"]="sparse_gmres" };
try
{
    await Runner.Run(tools,JsonSerializer.SerializeToUtf8Bytes(custom),Path.Combine(root,"legacy"),
        false,(_,_)=>{},default);
    throw new Exception("Unsupported solver accepted");
}
catch (InvalidDataException ex) when (ex.Message.Contains("求解器不支持")) {}

using var stop=new CancellationTokenSource();
var task=Run("wait",stop.Token);
for (int i=0;i<200 && !File.Exists(Path.Combine(root,"wait","started"));i++) await Task.Delay(50);
if (!File.Exists(Path.Combine(root,"wait","started"))) throw new Exception("Child did not start");
stop.Cancel();
try { await task.WaitAsync(TimeSpan.FromSeconds(5)); throw new Exception("Cancelled run accepted"); }
catch (OperationCanceledException) {}
File.WriteAllText(Path.Combine(root,"complete.json"),"""{"status":"completed","mode":"periodic","converged":false}""");
File.WriteAllText(Path.Combine(root,"periodic_channels.csv"),"channel,kind,abs_tol,junction\np_0,pressure_pa,1,\nq_0,flow_m3_s,1e-9,\n");
File.WriteAllText(Path.Combine(root,"periodic_last.csv"),"phase_s,p_0,q_0\n0.1,42,1\n0.2,56,2\n");
var settings=JsonNode.Parse("""{"hr":300,"periodic":{"phases":2,"max_cycles":2,"consecutive":2}}""")!;
var metadata=JsonNode.Parse("""{"period_s":0.2,"phases":2,"max_cycles":2,"required_stable_cycles":2,"cycles":2,"stable_cycles":1,"converged":false,"accepted_steps":4}""")!;
var metaFile=Path.Combine(root,"periodic.json");
File.WriteAllText(metaFile,metadata.ToJsonString());
var periodic=Result.Read(root,settings,default);
if (periodic.Traces[1].Y[1]!=2 || !periodic.Status.Contains("未收敛")) throw new Exception("Periodic status");
void Reject()
{
    try { Result.Read(root,settings,default); throw new Exception("Invalid periodic evidence accepted"); }
    catch (InvalidDataException) {}
}
string channelsFile=Path.Combine(root,"periodic_channels.csv");
string channelMap=File.ReadAllText(channelsFile);
File.WriteAllText(channelsFile,channelMap.Replace("pressure_pa","bogus"));
Reject();
File.WriteAllText(channelsFile,channelMap.Replace("q_0","p_0"));
Reject();
File.WriteAllText(channelsFile,channelMap);
metadata["converged"]=true;
File.WriteAllText(metaFile,metadata.ToJsonString());
Reject();
metadata["converged"]=false;
File.WriteAllText(metaFile,metadata.ToJsonString());
File.WriteAllText(Path.Combine(root,"periodic_last.csv"),"phase_s,p_0,q_0\n0.09,42,1\n0.2,56,2\n");
Reject();
Console.WriteLine("Runner failures, split logs, cancellation, periodic receipts and phase grids passed");
return 0;
