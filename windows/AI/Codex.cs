using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace EONStudio;

// One local stdio server per operation. Only Codex handles the browser callback and tokens.
internal static class Codex
{
    public static ProcessStartInfo StartInfo(string executable,string home)
    {
        var utf8=new UTF8Encoding(false);
        var start=new ProcessStartInfo(executable) {
            WorkingDirectory=Path.Combine(home,"empty"), UseShellExecute=false, CreateNoWindow=true,
            RedirectStandardInput=true, RedirectStandardOutput=true, RedirectStandardError=true,
            StandardInputEncoding=utf8, StandardOutputEncoding=utf8, StandardErrorEncoding=utf8,
            ArgumentList={"app-server","--listen","stdio://"}
        };
        foreach(string setting in new[]{
            "cli_auth_credentials_store=\"keyring\"","forced_login_method=\"chatgpt\"",
            "project_doc_max_bytes=0","web_search=\"disabled\"","features.shell_tool=false",
            "features.unified_exec=false","features.apps=false","features.plugins=false",
            "features.hooks=false","features.view_image=false","features.multi_agent=false",
            "features.memories=false","history.persistence=\"none\"","shell_environment_policy.inherit=\"none\""
        })
        {
            start.ArgumentList.Add("-c");
            start.ArgumentList.Add(setting);
        }
        foreach(string name in start.Environment.Keys.Where(k=>k is "GEMINI_API_KEY" or "DEEPSEEK_API_KEY" or "GOOGLE_API_KEY" ||
            k.StartsWith("OPENAI_",StringComparison.OrdinalIgnoreCase)
            || k.StartsWith("CODEX_",StringComparison.OrdinalIgnoreCase)).ToArray()) start.Environment.Remove(name);
        start.Environment["CODEX_HOME"]=home;
        return start;
    }

    public static async Task<string> Run(string executable,string home,Func<CodexRpc,Task<string>> action,CancellationToken token)
    {
        if(!Path.IsPathFullyQualified(executable) || !File.Exists(executable))
            throw new AssistantError("请安装官方 Codex CLI，并选择受信任的 codex.exe。");
        var start=StartInfo(executable,home);
        Directory.CreateDirectory(start.WorkingDirectory);
        token.ThrowIfCancellationRequested();
        using var server=Process.Start(start) ?? throw new AssistantError("无法启动 Codex。");
        void Stop()
        {
            try { if(!server.HasExited) server.Kill(entireProcessTree:true); }
            catch(InvalidOperationException) { }
            catch(System.ComponentModel.Win32Exception) { }
        }
        using var cancel=token.Register(Stop);
        try
        {
            // Drain stderr without retaining diagnostic data or displaying sensitive URLs.
            _=server.StandardError.BaseStream.CopyToAsync(Stream.Null,token);
            var rpc=new CodexRpc(server.StandardOutput,server.StandardInput,token);
            await rpc.Initialize();
            return await action(rpc);
        }
        finally { Stop(); }
    }
}

internal sealed class CodexRpc(TextReader reader,TextWriter writer,CancellationToken token)
{
    int sequence;
    readonly List<JsonNode> pending=[];

    async Task Write(object message)
    {
        await writer.WriteLineAsync(JsonSerializer.Serialize(message).AsMemory(),token);
        await writer.FlushAsync(token);
    }

    async Task<JsonNode> Read()
    {
        token.ThrowIfCancellationRequested();
        var raw=await reader.ReadLineAsync(token);
        if(raw==null) throw new AssistantError("Codex 已断开。请检查 CLI 版本和 Windows 凭据管理器。");
        var message=JsonNode.Parse(raw) ?? throw new InvalidDataException();
        if(message["method"]!=null && message["id"]!=null)
            throw new AssistantError("已停止需要额外权限或工具的请求。");
        return message;
    }

    async Task<JsonNode> Call(string method,object? args=null)
    {
        var id=++sequence;
        if(args==null) await Write(new {id,method});
        else await Write(new {id,method,@params=args});
        while(true)
        {
            var msg=await Read();
            if(msg["id"]?.GetValue<int>()==id)
            {
                if(msg["error"]!=null)
                    throw new AssistantError($"Codex 调用 {method} 失败。请检查登录、权限、额度或 CLI 版本。");
                return msg["result"] ?? throw new InvalidDataException();
            }
            // Events may precede the RPC response. Never queue streamed token deltas.
            if(msg["method"]?.ToString() is "account/login/completed" or "item/completed" or "turn/completed")
                pending.Add(msg);
        }
    }

    async Task<JsonNode> Event()
    {
        if(pending.Count==0) return await Read();
        var next=pending[0];
        pending.RemoveAt(0);
        return next;
    }

    public async Task Initialize()
    {
        await Call("initialize",new {clientInfo=new {name="eon_studio",title="EON Studio",version="1.0"}});
        await Write(new {method="initialized",@params=new {}});
    }

    public async Task<string?> Account()
    {
        var account=(await Call("account/read",new {refreshToken=false}))["account"];
        if(account?["type"]?.ToString()!="chatgpt") return null;
        return ("已登录 ChatGPT  "+account["email"]+"  "+account["planType"]).Trim();
    }

    public async Task<string> Login(Action<Uri> open)
    {
        if(await Account() is string current) return current;
        var result=await Call("account/login/start",new {type="chatgpt"});
        var id=result["loginId"]?.ToString();
        if(string.IsNullOrWhiteSpace(id) || result["type"]?.ToString()!="chatgpt"
            || !Uri.TryCreate(result["authUrl"]?.ToString(),UriKind.Absolute,out var url)
            || url.Scheme!="https" || !url.IsDefaultPort || url.UserInfo.Length!=0
            || url.IdnHost is not ("auth.openai.com" or "chatgpt.com" or "auth.chatgpt.com"))
            throw new AssistantError("登录地址不符合预期，已停止。请检查官方 Codex CLI。");
        open(url);
        while(true)
        {
            var msg=await Event();
            if(msg["method"]?.ToString()!="account/login/completed" || msg["params"]?["loginId"]?.ToString()!=id) continue;
            if(msg["params"]?["success"]?.GetValue<bool>()!=true)
                throw new AssistantError("授权未完成。请重试并检查账号权限和 Windows 凭据管理器。");
            return await Account() ?? throw new AssistantError("未确认 ChatGPT 登录状态。");
        }
    }

    public async Task<string> Logout()
    {
        await Call("account/logout");
        if(await Account()!=null) throw new AssistantError("仍处于登录状态，请重试。");
        return "已退出本应用的 ChatGPT 账号。";
    }

    public async Task<Dictionary<string,string[]>> Models()
    {
        var models=new Dictionary<string,string[]>();
        string? cursor=null;
        do
        {
            var page=await Call("model/list",new {limit=100,cursor});
            foreach(var m in page["data"]!.AsArray())
                if(m?["hidden"]?.GetValue<bool>()!=true && m?["model"]?.ToString() is { Length: >0 } id)
                    models[id]=m["supportedReasoningEfforts"]?.AsArray()
                        .Select(e=>e?["reasoningEffort"]?.ToString()).OfType<string>().Distinct().ToArray()??[];
            cursor=page["nextCursor"]?.ToString();
        }while(!string.IsNullOrEmpty(cursor));
        return models;
    }

    public async Task<string> Ask(Exchange[] history,string question,AssistantOptions? options=null)
    {
        if(await Account()==null) throw new AssistantError("请先登录 ChatGPT。");
        var session=await Call("thread/start",new {modelProvider="openai",ephemeral=true,model=options?.Model,
            approvalPolicy="never",sandbox="read-only",developerInstructions=options?.Instructions??Assistant.Instructions});
        if(session["sandbox"]?["type"]?.ToString()!="readOnly" || session["sandbox"]?["networkAccess"]?.GetValue<bool>()!=false
            || session["approvalPolicy"]?.ToString()!="never" || session["modelProvider"]?.ToString()!="openai")
            throw new AssistantError("无法确认只读会话设置，问题未发送。");
        var threadId=session["thread"]?["id"]?.GetValue<string>() ?? throw new InvalidDataException();
        var turn=await Call("turn/start",new {threadId,effort=options?.Effort,input=new[]{
            new {type="text",text=Assistant.CodexInput(history,question),text_elements=Array.Empty<object>()}}});
        var turnId=turn["turn"]?["id"]?.GetValue<string>() ?? throw new InvalidDataException();
        string? answer=null;
        while(true)
        {
            var msg=await Event();
            var data=msg["params"];
            if(data?["threadId"]?.ToString()!=threadId) continue;
            switch(msg["method"]?.ToString())
            {
                case "item/completed" when data["turnId"]?.ToString()==turnId:
                    var item=data["item"];
                    if(item?["type"]?.ToString()=="agentMessage" && item["phase"]?.ToString() is null or "final_answer")
                        answer=item["text"]?.ToString();
                    break;
                case "turn/completed" when (data["turn"]?["id"]?.ToString()==turnId):
                    if(data["turn"]?["status"]?.ToString()!="completed" || string.IsNullOrWhiteSpace(answer))
                        throw new AssistantError("Codex 未完成回答。请检查账号额度和网络后重试。");
                    return answer;
            }
        }
    }
}
