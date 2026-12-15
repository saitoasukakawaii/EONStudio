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
    static string? chosen;
    bool Api => Mode.SelectedIndex==1;

    internal AssistantWindow(Window owner,string insertTitle,Func<Task<string>> selection)
    {
        InitializeComponent();
        Owner=owner;
        this.selection=selection;
        InsertButton.Content=insertTitle;
        Executable.Text=chosen??FindCli()??"未找到官方 Codex CLI";
        UseEnv.IsEnabled=!string.IsNullOrWhiteSpace(App.EnvironmentKey);
        Mode.SelectedIndex=0;
        Closed+=(_,_)=>{ active?.Cancel(); Key.Clear(); log.Clear(); };
    }

    internal static void Open(Window owner,string title,Func<Task<string>> selection)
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
            return;
        }
        new AssistantWindow(owner,title,selection).Show();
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

    static void Browser(Uri url) => Process.Start(new ProcessStartInfo(url.AbsoluteUri){UseShellExecute=true});
    void Visit(string address)
    {
        try { Browser(new Uri(address)); }
        catch { Status.Text="请在浏览器中访问 "+address; }
    }
    void Guide(object s,RoutedEventArgs e) => Visit("https://developers.openai.com/codex/cli/");
    void KeyPage(object s,RoutedEventArgs e) => Visit("https://platform.openai.com/api-keys");

    void ModeChanged(object sender,SelectionChangedEventArgs e)
    {
        AccountPanel.Visibility=Api?Visibility.Collapsed:Visibility.Visible;
        ApiPanel.Visibility=Api?Visibility.Visible:Visibility.Collapsed;
        Key.Clear();
        UseEnv.IsChecked=false;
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
        log.Clear();
        Transcript.Clear();
        Notice.Text="只发送输入框内容。请勿提交个人、患者或密钥信息。";
        Status.Text=Api?"输入问题，选择可用的模型 ID。":"登录或查询已保存的账号，即可开始提问。";
    }

    void Reset(object s,RoutedEventArgs e) { ClearHistory(); Prompt.Clear(); }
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
        await Perform("正在等待回答…",async token=>{
            var history=Assistant.History(log);
            var answer=Api
                ? await Responses.Ask(UseEnv.IsChecked==true?App.EnvironmentKey??"":Key.Password,Model.Text,history,question,token)
                : await Codex.Run(Executable.Text,Path.Combine(Tools.Home,"Codex"),rpc=>rpc.Ask(history,question),token);
            token.ThrowIfCancellationRequested();
            log.Add(new(question,answer));
            Transcript.AppendText($"你\n{question}\n\n{(Api?"OpenAI API":"ChatGPT · Codex")}\n{answer}\n\n");
            Transcript.ScrollToEnd();
            Prompt.Clear();
            Notice.Text=$"下次附带最近 {Assistant.History(log).Length} 轮对话。新对话可清除上下文。请勿提交敏感信息。";
            return "已收到回答。";
        });
    }
}
