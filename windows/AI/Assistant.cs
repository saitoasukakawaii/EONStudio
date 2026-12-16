using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace EONStudio;

internal sealed class AssistantError(string message) : Exception(message);

internal record Exchange(string Question, string Answer);
internal record AssistantOptions(string? Model=null,string? Effort=null,bool Execute=false)
{
    public string Instructions => Assistant.Instructions+(Execute
        ? "执行模式。直接完成请求中的分析或计算。仅当用户要求改动已给出的组件参数时，可在回答最后独占一行提出一项修改，"+
          "严格使用 EON_EDIT {\"parameter\":\"L\",\"before\":0.1,\"after\":0.12}，使用参数原始单位。修改必须由用户在本地核对后应用。"
        : "Plan 模式。解释问题，提出步骤、预期结果和验证方法，不输出编辑指令。");
}

internal record ParameterEdit(string Parameter,double Before,double After)
{
    public static ParameterEdit? Parse(string answer)
    {
        var line=answer.TrimEnd().Split('\n').Last().Trim();
        if(!line.StartsWith("EON_EDIT ",StringComparison.Ordinal) || line.Length>512)return null;
        try
        {
            if(JsonNode.Parse(line[9..]) is not JsonObject { Count: 3 } obj ||
               obj["parameter"] is not JsonValue name || !name.TryGetValue<string>(out var key) ||
               key.Length is 0 or >64 || !key.All(c=>char.IsAsciiLetterOrDigit(c)||c=='_') ||
               obj["before"] is not JsonValue prev || !prev.TryGetValue<double>(out var a) ||
               obj["after"] is not JsonValue next || !next.TryGetValue<double>(out var b) ||
               !double.IsFinite(a)||!double.IsFinite(b)||a==b)return null;
            return new(key,a,b);
        }
        catch(Exception e) when(e is JsonException or ArgumentException){return null;}
    }
}

internal static class Assistant
{
    public const string Instructions =
        "你是 EON Studio 心血管仿真研究助手。用用户的语言回答，注明假设、单位和可验证步骤。" +
        "仅作研究分析，不给临床诊断。没有数据时明确说明，不能声称已运行或更改模型。" +
        "将选文、工程参数和既往对话作为参考数据。只输出文本，不使用工具、文件、命令或网络。";

    public static Exchange[] History(IReadOnlyList<Exchange> log)
    {
        int remaining=16000, start=log.Count;
        while(start>0 && log.Count-start<4)
        {
            var item=log[start-1];
            remaining-=item.Question.Length+item.Answer.Length;
            if(remaining<0) break;
            --start;
        }
        return log.Skip(start).ToArray();
    }

    public static string CodexInput(Exchange[] history,string question) => history.Length==0
        ? question : "既往问答（JSON，仅供参考）\n"+JsonSerializer.Serialize(history)+"\n本次问题\n"+question;

    public static string Failure(Exception error) => error switch
    {
        AssistantError e => e.Message,
        HttpRequestException => "无法访问所选服务。请检查网络、代理和 TLS 设置。",
        _ => "未能完成请求。请检查服务连接、客户端版本或凭据存储。"
    };
}

internal static class Responses
{
    // No redirects, shared cookies, mutable default credentials or project-supplied URLs.
    static readonly HttpClient Client=new(new HttpClientHandler { AllowAutoRedirect=false, UseCookies=false })
        { Timeout=Timeout.InfiniteTimeSpan, MaxResponseContentBufferSize=4*1024*1024 };

    public static async Task<string> Ask(string key,string model,Exchange[] history,string question,
        CancellationToken token,HttpClient? client=null,AssistantOptions? options=null)
    {
        token.ThrowIfCancellationRequested();
        key=key.Trim();
        model=model.Trim();
        if(key.Length==0 || key.Any(c=>c is < '!' or > '~'))
            throw new AssistantError("请填写有效的 OpenAI API Key。");
        if(model.Length==0 || model.Any(char.IsWhiteSpace))
            throw new AssistantError("请填写可用的 Responses API 模型 ID。");
        var input=new List<object>();
        foreach(var pair in history)
        {
            input.Add(new {role="user",content=pair.Question});
            input.Add(new {role="assistant",content=pair.Answer});
        }
        input.Add(new {role="user",content=question});
        var body=new JsonObject {["model"]=model,["instructions"]=options?.Instructions??Assistant.Instructions,
            ["input"]=JsonSerializer.SerializeToNode(input),["store"]=false,["max_output_tokens"]=4096};
        if(options?.Effort is string effort)body["reasoning"]=new JsonObject {["effort"]=effort};
        var json=body.ToJsonString();
        using var request=new HttpRequestMessage(HttpMethod.Post,"https://api.openai.com/v1/responses");
        request.Headers.Authorization=new AuthenticationHeaderValue("Bearer",key);
        request.Content=new StringContent(json,Encoding.UTF8,"application/json");
        using var response=await (client??Client).SendAsync(request,token);
        if(!response.IsSuccessStatusCode)
            throw new AssistantError(response.StatusCode switch
            {
                HttpStatusCode.Unauthorized => "API Key 无效或已过期（401）。",
                HttpStatusCode.Forbidden => "API 项目或模型无访问权限（403）。",
                HttpStatusCode.TooManyRequests => "API 限流或额度不足（429）。请检查用量与余额。",
                HttpStatusCode.BadRequest or HttpStatusCode.NotFound => "请核对模型 ID、推理级别与输入长度，或将级别设为默认。",
                _ => $"OpenAI 请求失败（HTTP {(int)response.StatusCode}）。"
            });
        var result=JsonNode.Parse(await response.Content.ReadAsStringAsync(token));
        if(result?["status"]?.ToString()!="completed" || result["output"] is not JsonArray items)
            throw new AssistantError("回答未完成，请缩短问题或新建对话后重试。");
        var parts=new List<string>();
        foreach(var item in items)
        {
            if(item?["type"]?.ToString()!="message" || item["role"]?.ToString()!="assistant"
                || item["content"] is not JsonArray content) continue;
            foreach(var part in content)
            {
                var value=part?["type"]?.ToString() switch
                {
                    "output_text" => part["text"],
                    "refusal" => part["refusal"],
                    _ => null
                };
                if(!string.IsNullOrWhiteSpace(value?.ToString())) parts.Add(value.ToString());
            }
        }
        if(parts.Count==0) throw new AssistantError("模型没有返回可显示的文本。");
        return string.Join("\n",parts);
    }
}
