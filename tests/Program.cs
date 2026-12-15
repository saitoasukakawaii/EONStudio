using EONStudio;

// The child process only tests failure handling. Numerical checks use upstream eon-multiscale.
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
    Console.WriteLine("Native solver and 4 waveform channels passed");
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
    if (!stdout.Contains("stdout marker") || stdout.Contains("stderr marker") ||
        !stderr.Contains("stderr marker") || stderr.Contains("stdout marker"))
        throw new Exception("Stream separation failed");
}

using var stop=new CancellationTokenSource();
var task=Run("wait",stop.Token);
for (int i=0;i<200 && !File.Exists(Path.Combine(root,"wait","started"));i++) await Task.Delay(50);
if (!File.Exists(Path.Combine(root,"wait","started"))) throw new Exception("Child did not start");
stop.Cancel();
try { await task.WaitAsync(TimeSpan.FromSeconds(5)); throw new Exception("Cancelled run accepted"); }
catch (OperationCanceledException) {}
File.WriteAllText(Path.Combine(root,"complete.json"),"""{"status":"completed","mode":"periodic","converged":false}""");
File.WriteAllText(Path.Combine(root,"periodic_last.csv"),"phase_s,p_0,q_0\n0.1,42,1\n0.2,56,2\n");
var periodic=Result.Read(root,true,default);
if (periodic.Traces[1].Y[1]!=2 || !periodic.Status.Contains("未收敛")) throw new Exception("Periodic status");
Console.WriteLine("Runner failure, log separation, cancellation and periodic receipt tests passed");
return 0;
