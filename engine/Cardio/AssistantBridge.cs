using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Globalization;

namespace EONStudio;

static partial class Program {
    static object AssistantList() => Enum.GetValues<Provider>().Select(p=>{
        var models=Providers.Presets(p);
        return new {
            id=p.ToString(),models,levels=Providers.Levels(p,""),
            efforts=models.ToDictionary(m=>m,m=>Providers.Levels(p,m)),
            endpoint=p==Provider.Codex ? "ChatGPT":new Uri(Providers.Endpoint(p==Provider.GeminiCli ? Provider.Gemini:p)).Host,
            environment=Providers.KeyName(p)
        };
    }).ToArray();

    // Only the user-approved text appears in the provider request. The local snapshot never leaves this process.
    static async Task<object> AssistantBridge(JsonObject request,CancellationToken token) {
        using var timer=CancellationTokenSource.CreateLinkedTokenSource(token);
        timer.CancelAfter(TimeSpan.FromMinutes(4));
        try {
            var ct=timer.Token;
            if(!Enum.TryParse<Provider>(request.Str("provider"),out var provider)||!Enum.IsDefined(provider))
                throw new AssistantError("请选择可用的服务");
            var operation=request.Str("operation");
            var key=request["key"]?.GetValue<string>()??"";
            var cli=request["executable"]?.ToString()??"";
            var home=Path.Combine(Root(request),"Assistant","Codex");
            if(provider==Provider.Codex && (!Path.IsPathFullyQualified(cli)||Path.GetFileName(cli)!="codex"||!File.Exists(cli)))
                throw new AssistantError("请选择受信任的官方 codex 命令行程序");
            if(operation=="models"){
                if(provider==Provider.Codex){
                    var efforts=new Dictionary<string,string[]>();
                    await Codex.Run(cli,home,async rpc=>{efforts=await rpc.Models();return "";},ct);
                    return new {models=efforts.Keys,efforts};
                }
                var list=provider==Provider.GeminiCli?await GeminiCli.Models(cli,key,ct):await Providers.Models(provider,key,ct);
                return new {models=list,efforts=list.ToDictionary(m=>m,m=>Providers.Levels(provider,m))};
            }
            if(provider==Provider.Codex && operation is "login" or "status" or "logout"){
                var status=await Codex.Run(cli,home,async rpc=>operation switch {
                    "login"=>await rpc.Login(url=>{
                        // CodexRpc.Login checks https, hostname, port and userInfo first.
                        using var opener=Process.Start(new ProcessStartInfo("/usr/bin/open"){
                            UseShellExecute=false,ArgumentList={url.AbsoluteUri}
                        });
                        if(opener==null) throw new AssistantError("无法打开登录页面");
                    }),
                    "logout"=>await rpc.Logout(),
                    _ => await rpc.Account()??"尚未登录 ChatGPT"
                },ct);
                return new {status};
            }
            if(operation!="ask")throw new AssistantError("服务不支持此操作");
            var question=request.Str("question").Trim();
            if(question.Length is <1 or >12000) throw new AssistantError("请填写 1–12000 个字符的问题");
            string? Option(string name) => request[name]?.ToString().Trim() is {Length:>0} value?value:null;
            var options=new AssistantOptions(Option("model"),Option("effort"),request["execute"]?.GetValue<bool>()??false);
            if(options.Model is string model && (model.Length>128||model.Any(char.IsWhiteSpace)))
                throw new AssistantError("请检查模型标识");
            var history=Assistant.History(request["history"]?.Deserialize<Exchange[]>(Json)??[]);
            var answer=provider switch {
                Provider.Codex=>await Codex.Run(cli,home,rpc=>rpc.Ask(history,question,options),ct),
                Provider.GeminiCli=>await GeminiCli.Ask(cli,key,options,history,question,ct),
                _=>await Providers.Ask(provider,key,options,history,question,ct)
            };
            var proposal=options.Execute ? ParameterEdit.Parse(answer):null;
            return new {answer,proposal,retained=Assistant.History([..history,new Exchange(question,answer)]).Length};
        } catch(OperationCanceledException) {
            throw new AssistantError("操作已取消或超时，已发出的请求仍可能计费");
        } catch(Exception error) {
            throw new AssistantError(Assistant.Failure(error));
        }
    }

    static object AssistantContext(JsonObject request){
        var model=Model(request);
        var node=model.Nodes.SingleOrDefault(b=>b.Id==request.Str("id"))
            ??throw new InvalidDataException("请先选中一个模块");
        bool external=BoundarySignal.IsSource(node.Kind);
        string details=node.IsTree?node.TreeTitle:external?
            BoundarySignal.Read(node.Kind,node.Parameters).Summary:node.Parameters.ToJsonString(Json);
        var fields=Project.Entry(node.Kind)?["fields"]?.ToJsonString(Json);
        return new {text=(node.Id+"  "+node.Kind+"  "+details+"  "+fields).Trim(),
                    editable=!node.IsTree&&!external&&!JointNetwork.Pair(node.Kind)};
    }
    static object AssistantApply(JsonObject request){
        var model=Model(request);
        var node=model.Nodes.SingleOrDefault(b=>b.Id==request.Str("id"));
        var edit=ParameterEdit.Parse(request.Str("answer"))??throw new InvalidDataException("未找到有效的修改建议");
        var key=edit.Parameter;
        if(node==null || node.IsTree || BoundarySignal.IsSource(node.Kind)||JointNetwork.Pair(node.Kind)||
           node.Parameters[key] is not JsonValue value ||
           !double.TryParse(value.ToJsonString(),NumberStyles.Float,CultureInfo.InvariantCulture,out var before) ||
           before!=edit.Before||!ParameterUnits.ValidScalar(key,edit.After,node))
            throw new InvalidDataException("原参数已变化或新值不满足参数约束，本次未修改");
        if(key=="M")node.Parameters[key]=(int)edit.After;
        else node.Parameters[key]=edit.After;
        return Workspace(Graph.Restore(model.Export()));
    }
}
