using Microsoft.Win32;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace EONStudio;

public partial class AssistantWindow : Window
{
    readonly List<Exchange> log=[];
    Func<Task<string>> selection;
    CancellationTokenSource? active;
    static string? chosen,chosenGemini;
    Provider Service => (Provider)Mode.SelectedIndex;
    bool Api => Service!=Provider.Codex;
    string? StartupKey => App.EnvironmentKeys.GetValueOrDefault(Service==Provider.GeminiCli?Provider.Gemini:Service);
    string CurrentKey => UseEnv.IsChecked==true?StartupKey??"":Key.Password;
    Dictionary<string,string[]> accountLevels=new();
    Func<ParameterEdit,Task<bool>>? commit;
    string? target;
    ParameterEdit? proposal;

    internal AssistantWindow(Window owner,string insertTitle,Func<Task<string>> selection)
    {
        InitializeComponent();
        Owner=owner;
        this.selection=selection;
        InsertButton.Content=insertTitle;
        Executable.Text=chosen??FindCli()??"未找到官方 Codex CLI";
        GeminiExecutable.Text=chosenGemini??GeminiCli.Find()??"未找到官方 gemini-api.exe";
        Mode.SelectedIndex=0;
        Model.AddHandler(TextBox.TextChangedEvent,new TextChangedEventHandler((_,_)=>UpdateLevels(Model.Text)));
        Closed+=(_,_)=>{ active?.Cancel(); Key.Clear(); log.Clear(); };
    }

    internal static AssistantWindow Open(Window owner,string title,Func<Task<string>> selection)
    {
        var previous=Application.Current.Windows.OfType<AssistantWindow>().FirstOrDefault();
        if(previous!=null)
        {
            if(previous.active==null)
            {
                previous.Owner=owner;
                previous.selection=selection;
                previous.InsertButton.Content=title;
            }
            if(previous.WindowState==WindowState.Minimized) previous.WindowState=WindowState.Normal;
            previous.Activate();
            return previous;
        }
        var window=new AssistantWindow(owner,title,selection);
        window.Show();
        return window;
    }

    internal void AskAbout(string text,string? label=null,Func<ParameterEdit,Task<bool>>? apply=null)
    {
        if(active!=null)
        {
            MessageBox.Show(this,"助手正在处理请求，请完成后重新选择。","询问 AI");
            return;
        }
        if(string.IsNullOrWhiteSpace(text))return;
        var addition=(Prompt.Text.Length==0?"请解释以下内容，说明相关参数的意义和单位。":"")+"\n"+text+"\n";
        if(Prompt.Text.Length+addition.Length>Prompt.MaxLength)
        {
            Status.Text="内容超出草稿长度，请缩小选择范围。";
            return;
        }
        DropProposal();
        target=label;
        commit=label==null?null:apply;
        Prompt.AppendText(addition);
        Prompt.CaretIndex=Prompt.Text.Length;
        Prompt.Focus();
        Status.Text="已加入草稿，核对选中内容后按 Ctrl+Enter 发送。";
    }

    internal async Task Smoke()
    {
        if(Api || Prompt.Text.Length!=0) throw new InvalidDataException("Unexpected assistant defaults");
        await InsertSelection();
        if(string.IsNullOrWhiteSpace(Prompt.Text) || log.Count!=0)
            throw new InvalidDataException("Assistant selection did not create a local draft");
        Reset(this,new RoutedEventArgs());
        Mode.SelectedIndex=1;
        Key.Password="test-only";
        Mode.SelectedIndex=(int)Provider.GeminiCli;
        if(Key.Password.Length!=0||GeminiPanel.Visibility!=Visibility.Visible||!Model.Text.StartsWith("gemini-"))
            throw new InvalidDataException("Gemini CLI settings or credential isolation failed");
        Key.Password="test-only";
        Mode.SelectedIndex=(int)Provider.DeepSeek;
        if(Key.Password.Length!=0||GeminiPanel.Visibility!=Visibility.Collapsed||!Model.Text.StartsWith("deepseek-"))
            throw new InvalidDataException("DeepSeek settings or credential isolation failed");
        Mode.SelectedIndex=0;
        if(Key.Password.Length!=0 || ApiPanel.Visibility!=Visibility.Collapsed)
            throw new InvalidDataException("Assistant retained API credentials after switching");
    }

    static string? FindCli()
    {
        var dirs=(Environment.GetEnvironmentVariable("PATH")??"").Split(Path.PathSeparator)
            .Select(d=>d.Trim().Trim('"')).Where(Path.IsPathFullyQualified);
        return dirs.Select(d=>Path.Combine(d,"codex.exe")).FirstOrDefault(File.Exists);
    }

    void Browse(object sender,RoutedEventArgs e)
    {
        var picker=new OpenFileDialog {Title="选择受信任的官方 Codex CLI",Filter="Codex CLI|codex.exe"};
        if(picker.ShowDialog(this)!=true) return;
        if(!Path.GetFileName(picker.FileName).Equals("codex.exe",StringComparison.OrdinalIgnoreCase)) return;
        Executable.Text=chosen=picker.FileName;
        ClearHistory();
    }

    void BrowseGemini(object sender,RoutedEventArgs e)
    {
        var picker=new OpenFileDialog {Title="选择 Google 官方 Gemini API CLI",Filter="Gemini API CLI|gemini-api.exe"};
        if(picker.ShowDialog(this)!=true||
           !Path.GetFileName(picker.FileName).Equals("gemini-api.exe",StringComparison.OrdinalIgnoreCase))return;
        GeminiExecutable.Text=chosenGemini=picker.FileName;
        UseEnv.IsChecked=false;
        Key.Clear();
        ClearHistory();
    }

    static void Browser(Uri url) => Process.Start(new ProcessStartInfo(url.AbsoluteUri){UseShellExecute=true});
    void Visit(string address)
    {
        try { Browser(new Uri(address)); }
        catch { Status.Text="请在浏览器中访问 "+address; }
    }
    void Guide(object s,RoutedEventArgs e) => Visit("https://developers.openai.com/codex/cli/");
    void GeminiGuide(object s,RoutedEventArgs e) => Visit("https://github.com/google-gemini/gemini-api-cli");
    void KeyPage(object s,RoutedEventArgs e) => Visit(Service switch {
        Provider.Gemini or Provider.GeminiCli=>"https://aistudio.google.com/apikey",
        Provider.DeepSeek=>"https://platform.deepseek.com/api_keys",
        _=>"https://platform.openai.com/api-keys"});

    void UpdateLevels(string model)
    {
        var levels=accountLevels.GetValueOrDefault(model)??Providers.Levels(Service,model);
        Level.ItemsSource=new[]{"默认"}.Concat(levels).ToArray();
        Level.SelectedIndex=0;
    }
    void ModelChanged(object s,SelectionChangedEventArgs e)=>UpdateLevels(Model.SelectedItem?.ToString()??"");

    async void RefreshModels(object sender,RoutedEventArgs e)
    {
        await Perform("正在读取所选服务的模型列表…",async token=>{
            var before=Model.Text;
            string[] list;
            if(Service==Provider.GeminiCli)list=await GeminiCli.Models(GeminiExecutable.Text,CurrentKey,token);
            else if(Api)list=await Providers.Models(Service,CurrentKey,token);
            else
            {
                await Codex.Run(Executable.Text,Path.Combine(Tools.Home,"Codex"),async rpc=>{
                    accountLevels=await rpc.Models();return "";
                },token);
                list=accountLevels.Keys.ToArray();
            }
            if(list.Length==0)return "未发现可选模型。可手动输入模型 ID。";
            Model.ItemsSource=list;
            Model.Text=list.Contains(before)?before:list[0];
            UpdateLevels(Model.Text);
            return $"已获取 {list.Length} 个模型，请选择支持文本问答的模型。";
        });
    }

    void DropProposal()
    {
        proposal=null;
        ApplyButton.Visibility=Visibility.Collapsed;
    }

    void TaskModeChanged(object s,SelectionChangedEventArgs e)
    {
        if(!IsInitialized)return;
        DropProposal();
        ModeHint.Text=TaskMode.SelectedIndex==0?"Plan 仅生成解释和验证步骤。":
            "执行模式可完成文本计算。右键指定组件后，可核对并应用单个数值参数。不会自动运行仿真。";
    }

    async void ApplyEdit(object sender,RoutedEventArgs e)
    {
        if(active!=null||TaskMode.SelectedIndex!=1||proposal is not {} edit||commit is not {} apply)return;
        var message=$"{target}\n{edit.Parameter}    {edit.Before:R} → {edit.After:R}\n\n使用工程原始单位，修改后原结果将失效。应用到画布？";
        if(MessageBox.Show(this,message,"核对 AI 参数建议",MessageBoxButton.YesNo,MessageBoxImage.Question,
            MessageBoxResult.No)!=MessageBoxResult.Yes)return;
        DropProposal();
        await Perform("正在检查原参数…",async _=>await apply(edit)
            ?"已修改一个参数。可在画布撤销，请重新检查和求解。":"原组件已变化、参数不合法或当前页面无法编辑。请重新右键选择。");
        target=null;commit=null;
    }

    void ModeChanged(object sender,SelectionChangedEventArgs e)
    {
        AccountPanel.Visibility=Api?Visibility.Collapsed:Visibility.Visible;
        ApiPanel.Visibility=Api?Visibility.Visible:Visibility.Collapsed;
        GeminiPanel.Visibility=Service==Provider.GeminiCli?Visibility.Visible:Visibility.Collapsed;
        Key.Clear();
        UseEnv.IsChecked=false;
        UseEnv.Content="使用启动时的 "+Providers.KeyName(Service);
        UseEnv.IsEnabled=!string.IsNullOrWhiteSpace(StartupKey);
        EndpointNotice.Text=Service==Provider.GeminiCli?"请核对官方 CLI 路径。密钥仅传给该程序，使用 Google API 额度。":
            Api?$"仅发往 {new Uri(Providers.Endpoint(Service)).Host}。密钥只在本窗口使用，按服务商规则计费。":"";
        accountLevels.Clear();
        Model.ItemsSource=Providers.Presets(Service);
        Model.Text=Providers.Presets(Service).FirstOrDefault()??"";
        UpdateLevels(Model.Text);
        ClearHistory();
    }

    void EnvChanged(object s,RoutedEventArgs e)
    {
        Key.Clear();
        Key.IsEnabled=UseEnv.IsChecked!=true;
        ClearHistory();
    }

    void KeyChanged(object s,RoutedEventArgs e) => ClearHistory();
    void ClearHistory()
    {
        DropProposal();
        log.Clear();
        Transcript.Clear();
        Notice.Text="只发送输入框内容。请勿提交个人、患者或密钥信息。";
        Status.Text=Api?"输入问题，选择可用的模型 ID。":"登录或查询已保存的账号，即可开始提问。";
    }

    void Reset(object s,RoutedEventArgs e) { ClearHistory(); Prompt.Clear(); target=null;commit=null; }
    void Cancel(object s,RoutedEventArgs e) => active?.Cancel();

    async Task Perform(string status,Func<CancellationToken,Task<string>> work)
    {
        if(active!=null) return;
        using var job=new CancellationTokenSource(TimeSpan.FromMinutes(4));
        active=job;
        Settings.IsEnabled=Composer.IsEnabled=SendButton.IsEnabled=ResetButton.IsEnabled=false;
        StopButton.IsEnabled=true;
        Status.Text=status;
        try { Status.Text=await work(job.Token); }
        catch(Exception error)
        {
            Status.Text=job.IsCancellationRequested?"操作已取消或超时。已发出的请求仍可能计费。":Assistant.Failure(error);
        }
        finally
        {
            active=null;
            StopButton.IsEnabled=false;
            Settings.IsEnabled=Composer.IsEnabled=SendButton.IsEnabled=ResetButton.IsEnabled=true;
        }
    }

    Task AccountAction(string status,Func<CodexRpc,Task<string>> action) =>
        Perform(status,token=>Codex.Run(Executable.Text,Path.Combine(Tools.Home,"Codex"),action,token));

    async void Login(object s,RoutedEventArgs e) =>
        await AccountAction("正在连接 Codex，如需授权请在系统浏览器中完成登录…",rpc=>rpc.Login(Browser));
    async void Check(object s,RoutedEventArgs e) =>
        await AccountAction("正在查询…",async rpc=>await rpc.Account()??"尚未登录 ChatGPT。");
    async void Logout(object s,RoutedEventArgs e)
    {
        ClearHistory();
        await AccountAction("正在退出…",rpc=>rpc.Logout());
    }

    void Suggest(object s,RoutedEventArgs e)
    {
        var draft=((Button)s).Tag+"\n"+Prompt.Text;
        if(draft.Length>Prompt.MaxLength) { Status.Text="草稿过长，请缩短后再添加提示。"; return; }
        Prompt.Text=draft;
        Prompt.CaretIndex=Prompt.Text.Length;
        Prompt.Focus();
    }

    async void Insert(object sender,RoutedEventArgs e) => await InsertSelection();

    Task InsertSelection() =>
        Perform("正在读取当前选择…",async token=>{
            var text=await selection();
            token.ThrowIfCancellationRequested();
            if(string.IsNullOrWhiteSpace(text)) return "请先选中组件页面里的文字或桌面工程节点。";
            if(Prompt.Text.Length+text.Length+2>Prompt.MaxLength) return "选中内容太长，请缩小范围。";
            Prompt.AppendText("\n"+text+"\n");
            return "已加入草稿，请核对后再发送。";
        });

    void Shortcut(object s,KeyEventArgs e)
    {
        if(e.Key!=System.Windows.Input.Key.Enter || Keyboard.Modifiers!=ModifierKeys.Control) return;
        e.Handled=true;
        Send(s,e);
    }

    async void Send(object s,RoutedEventArgs e)
    {
        string question=Prompt.Text.Trim();
        if(question.Length==0 || question.Length>Prompt.MaxLength) { Status.Text="请输入 1 到 12000 个字符。"; return; }
        if(active!=null)return;
        DropProposal();
        var options=new AssistantOptions(string.IsNullOrWhiteSpace(Model.Text)?null:Model.Text.Trim(),
            Level.SelectedIndex>0?Level.SelectedItem?.ToString():null,TaskMode.SelectedIndex==1);
        await Perform("正在等待回答…",async token=>{
            var history=Assistant.History(log);
            var answer=Service switch
            {
                Provider.GeminiCli=>await GeminiCli.Ask(GeminiExecutable.Text,CurrentKey,options,history,question,token),
                Provider.Codex=>await Codex.Run(Executable.Text,Path.Combine(Tools.Home,"Codex"),rpc=>rpc.Ask(history,question,options),token),
                _=>await Providers.Ask(Service,CurrentKey,options,history,question,token)
            };
            token.ThrowIfCancellationRequested();
            log.Add(new(question,answer));
            Transcript.AppendText($"你\n{question}\n\n{Service} · {options.Model??"默认模型"} · {options.Effort??"默认"} · {(options.Execute?"执行":"Plan")}\n{answer}\n\n");
            if(options.Execute&&commit!=null&&ParameterEdit.Parse(answer) is {} edit)
            {
                proposal=edit;
                ApplyButton.Visibility=Visibility.Visible;
            }
            Transcript.ScrollToEnd();
            Prompt.Clear();
            Notice.Text=$"下次附带最近 {Assistant.History(log).Length} 轮对话。新对话可清除上下文。请勿提交敏感信息。";
            return "已收到回答。";
        });
    }
}
