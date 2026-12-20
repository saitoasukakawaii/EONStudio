using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace EONStudio;

internal static class DesktopWorker
{
    internal static string DirectoryFor(string family) => Path.Combine(Tools.Home,family,
        DateTime.Now.ToString("yyyyMMdd-HHmmss")+"-"+Guid.NewGuid().ToString("N"));
    internal static async Task<JsonObject> Run(string task,object request,string folder,CancellationToken token,
        Func<double[],Task<double[]>>? evaluate=null)
    {
        Directory.CreateDirectory(folder);
        await Task.Run(()=>RuntimeFiles.Verify(RuntimeFiles.Root,token),token);
        var data=JsonSerializer.Serialize(request);
        if(task is not ("waves" or "model"))await File.WriteAllTextAsync(Path.Combine(folder,"request.json"),data,token);
        var utf8=new UTF8Encoding(false);
        var start=new ProcessStartInfo(RuntimeFiles.Bundled.Python){
            WorkingDirectory=folder,UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,
            RedirectStandardError=true,RedirectStandardOutput=true,StandardInputEncoding=utf8,
            StandardOutputEncoding=utf8,StandardErrorEncoding=utf8};
        using var reader=new StreamReader(typeof(DesktopWorker).Assembly.GetManifestResourceStream("DesktopWorker.py")!);
        foreach(var arg in new[]{"-I","-B","-X","utf8","-c",reader.ReadToEnd(),RuntimeFiles.Root,task})
            start.ArgumentList.Add(arg);
        token.ThrowIfCancellationRequested();
        using var proc=Process.Start(start)??throw new IOException("无法启动本地计算引擎");
        void Stop(){
            try{if(!proc.HasExited)proc.Kill(true);}
            catch(InvalidOperationException){}
            catch(System.ComponentModel.Win32Exception){}
        }
        using var cancel=token.Register(Stop);
        var errors=proc.StandardError.ReadToEndAsync();
        try{
            await proc.StandardInput.WriteLineAsync(data);
            JsonObject? result=null;
            while(await proc.StandardOutput.ReadLineAsync(token) is string line){
                var msg=JsonNode.Parse(line)!.AsObject();
                if(msg["evaluate"] is JsonArray x&&evaluate!=null){
                    double[] y=await evaluate(x.Deserialize<double[]>()!);
                    await proc.StandardInput.WriteLineAsync(JsonSerializer.Serialize(y));
                }else result=msg["result"]!.AsObject();
            }
            await proc.WaitForExitAsync(token);
            var log=await errors;
            if(proc.ExitCode!=0||result==null){
                if(task is not ("waves" or "model"))await File.WriteAllTextAsync(Path.Combine(folder,"error.log"),log,token);
                throw new InvalidDataException(log.Trim().Split('\n').LastOrDefault()??"任务无结果");
            }
            return result;
        }finally{Stop();token.ThrowIfCancellationRequested();}
    }
}
