using EONStudio;
using System.Net;
using System.Text.Json.Nodes;

internal static class AssistantTests
{
    static void Check(bool ok)
    {
        if(!ok) throw new InvalidDataException("Assistant contract failed");
    }

    static async Task Reject(Func<Task> call,string expected)
    {
        try { await call(); }
        catch(AssistantError e)
        {
            Check(e.Message.Contains(expected) && !e.Message.Contains("private-marker"));
            return;
        }
        throw new Exception("Expected request rejection");
    }

    sealed class FakeOpenAI(HttpStatusCode status,string reply):HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
        {
            Check(request.RequestUri?.AbsoluteUri=="https://api.openai.com/v1/responses");
            Check(request.Method==HttpMethod.Post && request.Headers.Authorization?.ToString()=="Bearer private-marker");
            var raw=await request.Content!.ReadAsStringAsync(token);
            var body=JsonNode.Parse(raw)!;
            Check(!raw.Contains("private-marker") && !body["store"]!.GetValue<bool>() && body["tools"]==null);
            Check(body["model"]!.ToString()=="test-model" && body["instructions"]!.ToString()==Assistant.Instructions);
            var input=body["input"]!.AsArray();
            Check(input.Count==3 && input[1]!["role"]!.ToString()=="assistant" && input[2]!["content"]!.ToString()=="压差？");
            return new HttpResponseMessage(status){Content=new StringContent(reply)};
        }
    }

    sealed class FakeChat(Provider provider):HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
        {
            var host=provider==Provider.Gemini?"https://generativelanguage.googleapis.com/v1beta/openai/":"https://api.deepseek.com/";
            Check(request.Headers.Authorization?.ToString()=="Bearer private-marker");
            if(request.Method==HttpMethod.Get)
            {
                Check(request.RequestUri?.AbsoluteUri==host+"models");
                return new(HttpStatusCode.OK){Content=new StringContent("""{"data":[{"id":"models/demo"}]}""")};
            }
            Check(request.RequestUri?.AbsoluteUri==host+"chat/completions");
            var raw=await request.Content!.ReadAsStringAsync(token);
            var body=JsonNode.Parse(raw)!;
            Check(!raw.Contains("private-marker") && body["reasoning_effort"]?.ToString()=="high");
            Check(body["messages"]![0]!["content"]!.ToString().Contains("执行模式"));
            Check(body["messages"]!.AsArray().Count==4 && body["model"]!.ToString()=="demo");
            Check((body["thinking"]?["type"]?.ToString()=="enabled")==(provider==Provider.DeepSeek));
            return new(HttpStatusCode.OK){Content=new StringContent("""
                {"choices":[{"finish_reason":"stop","message":{"content":"answer","reasoning_content":"private"}}]}
                """)};
        }
    }

    static async Task<string> Request(HttpStatusCode status,string reply,CancellationToken token=default)
    {
        using var client=new HttpClient(new FakeOpenAI(status,reply));
        return await Responses.Ask("private-marker","test-model",[new("first","second")],"压差？",token,client);
    }

    public static async Task Run()
    {
        var cliOptions=new AssistantOptions("gemini-4-hydrogen","high",true);
        var payload=GeminiCli.Body(cliOptions,[new("first","second")],"血管参数");
        Check(payload["input"]!.ToString().Contains("血管参数")&&!payload["store"]!.GetValue<bool>());
        Check(payload["generation_config"]!["thinking_level"]!.ToString()=="high");
        var executable=Path.GetFullPath("gemini-api.exe");
        var launch=GeminiCli.StartInfo(executable,"private-marker",false);
        Check(!launch.UseShellExecute&&launch.RedirectStandardInput&&launch.Environment["GEMINI_API_KEY"]=="private-marker");
        Check(!launch.Environment.ContainsKey("OPENAI_API_KEY")&&!launch.Environment.ContainsKey("DEEPSEEK_API_KEY"));
        Check(!launch.ArgumentList.Any(a=>a.Contains("private-marker"))&&launch.ArgumentList.Contains("@-"));
        Check(GeminiCli.Answer(JsonNode.Parse("""
            {"status":"completed","steps":[{"type":"thought","content":[{"type":"text","text":"hidden"}]},
            {"type":"model_output","content":[{"type":"text","text":"输出"},{"type":"text","text":"结果"}]}]}
            """)!)=="输出\n结果");
        await Reject(()=>Task.FromResult(GeminiCli.Answer(JsonNode.Parse("""{"status":"incomplete"}""")!)),"未完成");
        // Opt in to a real CLI parse, with a placeholder key and network-free dry run only.
        if(Environment.GetEnvironmentVariable("EON_TEST_GEMINI_CLI") is {Length:>0} path)
        {
            foreach(var listModels in new[]{true,false})
            {
                var info=GeminiCli.StartInfo(path,"offline-placeholder",listModels);
                info.ArgumentList.Add("--dry-run");
                using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(15));
                var preview=await GeminiCli.Invoke(info,listModels?null:payload,timeout.Token);
                var req=preview["request"]!;
                Check(preview["dry_run"]!.GetValue<bool>()&&!preview.ToJsonString().Contains("offline-placeholder"));
                Check(req["url"]!.ToString().StartsWith("https://generativelanguage.googleapis.com/v1beta/"+
                    (listModels?"models":"interactions")));
                if(!listModels)Check(req["body"]!["input"]!.ToString()==payload["input"]!.ToString() &&
                    req["body"]!["stream"]!.GetValue<bool>()==false && req["body"]!["store"]!.GetValue<bool>()==false);
            }
            Console.WriteLine("Gemini API CLI generate and models list dry runs passed");
        }
        foreach(var provider in new[]{Provider.Gemini,Provider.DeepSeek})
        {
            using var client=new HttpClient(new FakeChat(provider));
            Check((await Providers.Models(provider,"private-marker",default,client)).Single()=="demo");
            Check(await Providers.Ask(provider,"private-marker",new("demo","high",true),
                [new("first","second")],"task",default,client)=="answer");
        }
        Check(ParameterEdit.Parse("建议\nEON_EDIT {\"parameter\":\"L\",\"before\":0.1,\"after\":0.2}")==new ParameterEdit("L",.1,.2));
        Check(ParameterEdit.Parse("EON_EDIT {\"parameter\":\"L\",\"before\":0.1,\"after\":0.2,\"run\":true}")==null);
        Check(ParameterEdit.Parse("EON_EDIT malformed")==null);
        Check(Assistant.History(Enumerable.Repeat(new Exchange("q","a"),6).ToArray()).Length==4);
        Check(Assistant.History([new("q",new string('a',16000))]).Length==0);
        const string ok="""
        {"status":"completed","output":[{"type":"reasoning"},{"type":"message","role":"assistant",
         "content":[{"type":"output_text","text":"Pa"},{"type":"output_text","text":"mmHg"}]}]}
        """;
        Check(await Request(HttpStatusCode.OK,ok)=="Pa\nmmHg");
        await Reject(()=>Request(HttpStatusCode.OK,ok.Replace("completed","incomplete")),"未完成");
        await Reject(()=>Request(HttpStatusCode.Unauthorized,"private-marker"),"401");
        await Reject(()=>Request(HttpStatusCode.TooManyRequests,"private-marker"),"429");
        await Reject(()=>Responses.Ask("key\r\nx","m",[],"q",default),"API Key");
        try { await Request(HttpStatusCode.OK,ok,new CancellationToken(true)); throw new Exception("Not canceled"); }
        catch(OperationCanceledException){ }
        Check(!Assistant.Failure(new Exception("private-marker")).Contains("private-marker"));

        var start=Codex.StartInfo("codex.exe",Path.GetTempPath());
        Check(!start.UseShellExecute && !start.Environment.ContainsKey("OPENAI_API_KEY"));
        Check(start.ArgumentList.Contains("features.shell_tool=false")
              && start.ArgumentList.Contains("cli_auth_credentials_store=\"keyring\""));
        var sent=new StringWriter();
        CodexRpc Server(string data) => new(new StringReader(data),sent,default);
        var list=await Server("""
        {"id":1,"result":{"data":[{"model":"demo","supportedReasoningEfforts":[{"reasoningEffort":"medium"}]}]}}
        """).Models();
        Check(list["demo"].Single()=="medium");
        const string login="""
        {"id":1,"result":{}}
        {"id":2,"result":{"account":null}}
        {"id":3,"result":{"type":"chatgpt","authUrl":"https://auth.openai.com/oauth/authorize","loginId":"login"}}
        {"method":"account/login/completed","params":{"loginId":"other","success":false}}
        {"method":"account/login/completed","params":{"loginId":"login","success":true}}
        {"id":4,"result":{"account":{"type":"chatgpt","email":"test@example.org","planType":"test"}}}
        {"id":5,"result":{}}
        {"id":6,"result":{"account":null}}
        """;
        var rpc=Server(login);
        await rpc.Initialize();
        Uri? browser=null;
        Check((await rpc.Login(url=>browser=url)).Contains("test@example.org") && browser?.Host=="auth.openai.com");
        Check((await rpc.Logout()).Contains("退出"));
        Check(sent.ToString().Contains("account/logout") && !sent.ToString().Contains("authUrl"));
        var bad=Server(login.Replace("auth.openai.com","auth.openai.com.example.org"));
        await bad.Initialize();
        await Reject(()=>bad.Login(_=>throw new Exception("Unexpected navigation")),"登录地址");
        var failed=Server(login.Replace("\"success\":true","\"success\":false"));
        await failed.Initialize();
        await Reject(()=>failed.Login(_=>{}),"授权未完成");
        const string reply="""
        {"id":1,"result":{"account":{"type":"chatgpt"}}}
        {"id":2,"result":{"thread":{"id":"t"},"modelProvider":"openai","approvalPolicy":"never","sandbox":{"type":"readOnly","networkAccess":false}}}
        {"method":"item/completed","params":{"threadId":"t","turnId":"x","item":{"type":"agentMessage","phase":"final_answer","text":"有效"}}}
        {"id":3,"result":{"turn":{"id":"x"}}}
        {"method":"item/completed","params":{"threadId":"t","turnId":"y","item":{"type":"agentMessage","text":"错误"}}}
        {"method":"item/completed","params":{"threadId":"t","turnId":"x","item":{"type":"agentMessage","phase":"commentary","text":"中间状态"}}}
        {"method":"turn/completed","params":{"threadId":"t","turn":{"id":"x","status":"completed"}}}
        """;
        sent.GetStringBuilder().Clear();
        Check(await Server(reply).Ask([],"question")=="有效");
        var calls=sent.ToString().Trim().Split('\n').Select(x=>JsonNode.Parse(x)!).ToArray();
        Check(calls[1]["params"]!["ephemeral"]!.GetValue<bool>() && calls[1]["params"]!["sandbox"]!.ToString()=="read-only");
        Check(calls[2]["params"]!["input"]![0]!["text"]!.ToString()=="question");
        sent.GetStringBuilder().Clear();
        await Server(reply).Ask([],"task",new("demo","medium"));
        calls=sent.ToString().Trim().Split('\n').Select(x=>JsonNode.Parse(x)!).ToArray();
        Check(calls[1]["params"]!["model"]!.ToString()=="demo" &&
              calls[1]["params"]!["developerInstructions"]!.ToString().Contains("Plan") &&
              calls[2]["params"]!["effort"]!.ToString()=="medium");
        sent.GetStringBuilder().Clear();
        await Reject(()=>Server(reply.Replace("readOnly","workspaceWrite")).Ask([],"private-marker"),"只读");
        Check(!sent.ToString().Contains("private-marker"));
        await Reject(()=>Server(reply.Replace("chatgpt","apiKey")).Ask([],"private-marker"),"请先登录");
        await Reject(()=>Server(reply.Replace("\"status\":\"completed\"","\"status\":\"failed\"")).Ask([],"q"),"未完成");
        await Reject(()=>Server("""{"method":"item/commandExecution/requestApproval","id":88}""").Ask([],"q"),"权限");
        Console.WriteLine("Assistant auth, privacy, turn isolation, error and API contracts passed");
    }
}
