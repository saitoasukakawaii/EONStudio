using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json.Nodes;

namespace EONStudio;

// Google Gemini API CLI (gemini-api), distinct from the interactive gemini agent.
// Fixed subcommands only. Never use a shell or put API keys or prompts in argv.
internal static class GeminiCli
{
    #if STUDIO_PORTABLE
    const string Binary="gemini-api";
    #else
    const string Binary="gemini-api.exe";
    #endif
    const string Server="https://generativelanguage.googleapis.com";
    public static string? Find()
    {
        var local=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return (Environment.GetEnvironmentVariable("PATH")??"").Split(Path.PathSeparator)
            .Select(d=>d.Trim().Trim('"')).Prepend(Path.Combine(local,"Programs","gemini-api"))
            .Where(Path.IsPathFullyQualified).Select(d=>Path.Combine(d,Binary)).FirstOrDefault(File.Exists);
    }

    internal static ProcessStartInfo StartInfo(string executable,string key,bool list)
    {
        key=key.Trim();
        if(key.Length==0||key.Any(c=>c is < '!' or > '~'))throw new AssistantError("请填写 Gemini API Key。");
        if(!Path.IsPathFullyQualified(executable)||!Path.GetFileName(executable).Equals(Binary,StringComparison.OrdinalIgnoreCase))
            throw new AssistantError($"请选择 Google 官方 {Binary}。");
        var utf8=new UTF8Encoding(false);
        var info=new ProcessStartInfo(executable) {
            UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,
            RedirectStandardError=true,StandardInputEncoding=utf8,StandardOutputEncoding=utf8,StandardErrorEncoding=utf8,
            WorkingDirectory=Path.GetDirectoryName(executable)!
        };
        info.Environment.Clear();
        foreach(var name in new[]{"SystemRoot","TEMP","TMP","LOCALAPPDATA","APPDATA","USERPROFILE",
            "HTTPS_PROXY","HTTP_PROXY","NO_PROXY"})
            if(Environment.GetEnvironmentVariable(name) is string value)info.Environment[name]=value;
        #if STUDIO_PORTABLE
        foreach(var name in new[]{"PATH","TMPDIR","HOME","LANG"})
            if(Environment.GetEnvironmentVariable(name) is string item)info.Environment[name]=item;
        #endif
        info.Environment["GEMINI_API_KEY"]=key;
        string[] cmd=list?["models","list","--page-size","1000"]:["generate","--body","@-","--stream=false"];
        foreach(var arg in cmd.Concat(new[]{"--no-interactive","--no-keyring","--server-url",Server,
            "--api-version","v1beta","--output-format","json","--timeout","210s"}))
            info.ArgumentList.Add(arg);
        return info;
    }

    internal static JsonObject Body(AssistantOptions options,Exchange[] history,string question)
    {
        var model=options.Model?.Trim();
        if(string.IsNullOrEmpty(model)||model.Length>128||model.Any(char.IsWhiteSpace))
            throw new AssistantError("请填写 Gemini 模型 ID。");
        var config=new JsonObject {["max_output_tokens"]=8192};
        if(options.Effort is string level)
        {
            if(!Providers.Levels(Provider.Gemini,model).Contains(level))
                throw new AssistantError("请重新选择 Gemini 推理级别。");
            config["thinking_level"]=level;
        }
        return new JsonObject {["model"]=model,["input"]=Assistant.CodexInput(history,question),
            ["system_instruction"]=options.Instructions,["store"]=false,["generation_config"]=config};
    }

    internal static async Task<JsonNode> Invoke(ProcessStartInfo info,JsonObject? input,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if(!File.Exists(info.FileName))throw new AssistantError($"未找到 {Binary}，请安装或选择官方程序。");
        using var process=Process.Start(info)??throw new AssistantError("无法启动 Gemini API CLI。");
        try
        {
            var output=process.StandardOutput.ReadToEndAsync(token);
            var errors=process.StandardError.BaseStream.CopyToAsync(Stream.Null,token);
            if(input!=null)await process.StandardInput.WriteAsync(input.ToJsonString().AsMemory(),token);
            process.StandardInput.Close();
            await process.WaitForExitAsync(token);
            await errors;
            var json=await output;
            if(process.ExitCode!=0)
                throw new AssistantError($"Gemini API CLI 退出码 {process.ExitCode}。请核对版本、密钥、模型、级别和服务可用性。");
            return JsonNode.Parse(json)??throw new AssistantError("Gemini API CLI 没有返回 JSON。");
        }
        finally
        {
            try{if(!process.HasExited)process.Kill(true);}catch(InvalidOperationException){}
        }
    }

    internal static string Answer(JsonNode data)
    {
        if(data["status"]?.ToString()!="completed"||data["steps"] is not JsonArray steps)
            throw new AssistantError("Gemini 未完成回答，请检查输入和模型。");
        var parts=new List<string>();
        foreach(var step in steps)
        {
            if(step?["type"]?.ToString()!="model_output"||step["content"] is not JsonArray content)continue;
            foreach(var part in content)
                if(part?["type"]?.ToString()=="text"&&part["text"]?.GetValue<string>() is {Length:>0} text)
                    parts.Add(text);
        }
        var answer=string.Join("\n",parts).Trim();
        if(answer.Length==0)throw new AssistantError("Gemini 未返回文本，请选择支持文本的模型。");
        return answer;
    }

    public static async Task<string> Ask(string executable,string key,AssistantOptions options,
        Exchange[] history,string question,CancellationToken token) =>
        Answer(await Invoke(StartInfo(executable,key,false),Body(options,history,question),token));

    public static async Task<string[]> Models(string executable,string key,CancellationToken token)
    {
        var response=await Invoke(StartInfo(executable,key,true),null,token);
        if(response["models"] is not JsonArray models)throw new AssistantError("模型列表不可用，可手动填写 ID。");
        return models.Select(m=>m?["name"]?.ToString()).OfType<string>()
            .Select(id=>id.StartsWith("models/",StringComparison.Ordinal)?id[7..]:id)
            .Where(id=>id.Length is >0 and <=128&&!id.Any(char.IsWhiteSpace)).Distinct().Order().ToArray();
    }
}
