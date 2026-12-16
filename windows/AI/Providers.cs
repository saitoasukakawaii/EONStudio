using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;

namespace EONStudio;

internal enum Provider { Codex, OpenAI, GeminiCli, DeepSeek, Gemini }

internal static class Providers
{
    static readonly HttpClient Client=new(new HttpClientHandler {AllowAutoRedirect=false,UseCookies=false})
        {Timeout=Timeout.InfiniteTimeSpan,MaxResponseContentBufferSize=4*1024*1024};

    public static string Endpoint(Provider provider) => provider switch
    {
        Provider.OpenAI=>"https://api.openai.com/v1/",
        Provider.Gemini=>"https://generativelanguage.googleapis.com/v1beta/openai/",
        Provider.DeepSeek=>"https://api.deepseek.com/",
        _=>throw new AssistantError("请选择 API 服务。")
    };
    public static string KeyName(Provider provider)=>provider switch
    {
        Provider.OpenAI=>"OPENAI_API_KEY",Provider.Gemini or Provider.GeminiCli=>"GEMINI_API_KEY",
        Provider.DeepSeek=>"DEEPSEEK_API_KEY",_=>""
    };
    public static string[] Presets(Provider provider)=>provider switch
    {
        Provider.OpenAI=>["gpt-6.2-sol","gpt-6.3-astra"],
        Provider.Gemini or Provider.GeminiCli=>["gemini-4-hydrogen","gemini-4-neon","gemini-4-carbon","gemini-3.5-flash-lite"],
        Provider.DeepSeek=>["deepseek-flash","deepseek-v4-pro"],
        _=>[]
    };
    public static string[] Levels(Provider provider,string model)=>provider switch
    {
        Provider.DeepSeek=>["off","low","high","max"],
        Provider.Gemini or Provider.GeminiCli when model is "gemini-4-hydrogen" or "gemini-4-neon"=>["low","medium","high","xhigh"],
        Provider.Gemini or Provider.GeminiCli=>["low","medium","high"],
        _=>["low","medium","high","xhigh","max"]
    };

    static async Task<JsonNode> Request(Provider provider,string key,JsonObject? payload,
        CancellationToken token,HttpClient? client)
    {
        token.ThrowIfCancellationRequested();
        key=key.Trim();
        if(key.Length==0||key.Any(c=>c is < '!' or > '~'))throw new AssistantError("请填写有效的 API Key。");
        using var request=new HttpRequestMessage(payload==null?HttpMethod.Get:HttpMethod.Post,
            Endpoint(provider)+(payload==null?"models":"chat/completions"));
        request.Headers.Authorization=new AuthenticationHeaderValue("Bearer",key);
        if(payload!=null)request.Content=new StringContent(payload.ToJsonString(),Encoding.UTF8,"application/json");
        using var response=await (client??Client).SendAsync(request,token);
        if(!response.IsSuccessStatusCode)
            throw new AssistantError($"{provider} 请求失败（{(int)response.StatusCode}）。请检查密钥、模型、推理级别和额度。");
        return JsonNode.Parse(await response.Content.ReadAsStringAsync(token))??throw new InvalidDataException();
    }

    public static async Task<string[]> Models(Provider provider,string key,CancellationToken token,HttpClient? client=null)
    {
        var data=await Request(provider,key,null,token,client);
        if(data["data"] is not JsonArray models)throw new AssistantError("未获取模型列表，请手动填写模型 ID。");
        return models.Select(m=>m?["id"]?.ToString()).OfType<string>()
            .Where(id=>id.Length is >0 and <=128&&!id.Any(char.IsWhiteSpace))
            .Select(id=>id.StartsWith("models/",StringComparison.Ordinal)?id[7..]:id)
            .Distinct().Order().ToArray();
    }

    public static async Task<string> Ask(Provider provider,string key,AssistantOptions settings,
        Exchange[] history,string question,CancellationToken token,HttpClient? client=null)
    {
        var model=settings.Model?.Trim();
        if(string.IsNullOrEmpty(model)||model.Length>128||model.Any(char.IsWhiteSpace))
            throw new AssistantError("请填写模型 ID。");
        if(provider==Provider.OpenAI)return await Responses.Ask(key,model,history,question,token,client,settings);
        if(provider is not (Provider.Gemini or Provider.DeepSeek))throw new AssistantError("未知 API 服务。");
        var messages=new JsonArray();
        void Add(string role,string content)=>messages.Add(new JsonObject {["role"]=role,["content"]=content});
        Add("system",settings.Instructions);
        foreach(var pair in history){Add("user",pair.Question);Add("assistant",pair.Answer);}
        Add("user",question);
        var body=new JsonObject {["model"]=model,["messages"]=messages,["stream"]=false,["max_tokens"]=8192};
        if(settings.Effort is string level)
        {
            if(!Levels(provider,model).Contains(level))throw new AssistantError("请为所选模型重新选择推理级别。");
            if(provider==Provider.DeepSeek)
                body["thinking"]=new JsonObject {["type"]=level=="off"?"disabled":"enabled"};
            if(level!="off")body["reasoning_effort"]=level;
        }
        var result=await Request(provider,key,body,token,client);
        if(result["choices"] is not JsonArray {Count:>0} choices || choices[0]?["finish_reason"]?.ToString()!="stop" ||
            choices[0]?["message"]?["content"]?.GetValue<string>() is not string answer || string.IsNullOrWhiteSpace(answer))
            throw new AssistantError($"{provider} 未返回完整的文本回答，请核对模型或缩短输入。");
        return answer;
    }
}
