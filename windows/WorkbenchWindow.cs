using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace EONStudio;

internal sealed class WorkbenchWindow : Window
{
    readonly TabControl tabs = new();
    readonly Process service = new();
    readonly CancellationTokenSource lifetime = new();
    readonly TextBlock loading = new() { Text="正在检查本机求解器和组件库…", Margin=new Thickness(30) };
    CoreWebView2Environment? browser;
    Uri? origin;
    MainWindow? desktop;
    bool started, testing;

    public WorkbenchWindow()
    {
        Title="EON Studio  ·  心血管建模与分析";
        Width=1480; Height=930; MinWidth=1000; MinHeight=650;
        WindowState=WindowState.Maximized;
        var root=new DockPanel();
        var bar=new StackPanel { Orientation=Orientation.Horizontal, Background=new SolidColorBrush(Color.FromRgb(18,44,71)) };
        void ActionButton(string label, RoutedEventHandler action)
        {
            var b=new Button { Content=label };
            b.Click+=action;
            bar.Children.Add(b);
        }
        ActionButton("研究首页",(_,_)=>tabs.SelectedIndex=0);
        ActionButton("关闭当前页",(_,_)=>{
            if(tabs.SelectedIndex>0 && tabs.SelectedItem is TabItem tab &&
                MessageBox.Show(this,"请先保存模型和结果。关闭当前工作页？","EON Studio",MessageBoxButton.OKCancel)==MessageBoxResult.OK)
            {
                tabs.Items.Remove(tab);
                (tab.Content as WebView2)?.Dispose();
            }
        });
        ActionButton("桌面曲线与旧版工程",(_,_)=>OpenDesktop());
        ActionButton("AI 助手",(_,_)=>AssistantWindow.Open(this,"插入页面选文",SelectedText));
        DockPanel.SetDock(bar,Dock.Top);
        root.Children.Add(bar);
        tabs.Items.Add(new TabItem { Header="研究首页", Content=loading });
        root.Children.Add(tabs);
        Content=root;
        Loaded+=async (_,_)=>{ if(!testing)await StartEditors(); };
        Closing+=(_,e)=>{
            if(!testing && tabs.Items.Count>1 && MessageBox.Show(this,"退出将关闭所有工作页。已保存工程和结果？","EON Studio",MessageBoxButton.OKCancel)!=MessageBoxResult.OK)
            { e.Cancel=true; return; }
            desktop?.Close();
            if(desktop?.IsVisible==true)e.Cancel=true;
        };
        Closed+=(_,_)=>{
            lifetime.Cancel();
            foreach(TabItem tab in tabs.Items)(tab.Content as WebView2)?.Dispose();
            if(started && !service.HasExited)
            {
                service.StandardInput.Close();
                if(!service.WaitForExit(2000))service.Kill(true);
            }
            service.Dispose();
        };
    }

    async Task<string> SelectedText()
    {
        if(tabs.SelectedItem is not TabItem { Content: WebView2 view } ||
            view.CoreWebView2==null || view.Source==null || !Local(view.Source)) return "";
        var json=await view.CoreWebView2.ExecuteScriptAsync("window.getSelection().toString().slice(0,12001)");
        return System.Text.Json.JsonSerializer.Deserialize<string>(json)??"";
    }

    void OpenDesktop()
    {
        if(desktop!=null){desktop.Activate();return;}
        desktop=new MainWindow();
        desktop.Closed+=(_,_)=>desktop=null;
        desktop.Show();
        desktop.OfferRecovery();
    }

    internal async Task SmokeEditors()
    {
        testing=true;
        Show();
        await StartEditors();
        async Task Check(string condition)
        {
            for(int i=0;i<140;i++)
            {
                await Task.Delay(125);
                if(tabs.SelectedItem is TabItem { Content:WebView2 view } && view.CoreWebView2 is { } core &&
                   await core.ExecuteScriptAsync(condition)=="true")return;
            }
            var detail=(tabs.SelectedItem as TabItem)?.Content as TextBlock;
            throw new InvalidDataException($"Embedded editor check failed: {condition} {detail?.Text}");
        }
        await Check("document.querySelectorAll('#modes a').length===6 && document.querySelectorAll('.case').length===17");
        await Check("(()=>{const s=window.getSelection();s.selectAllChildren(document.querySelector('h1'));return s.toString().length>0;})()");
        var assistant=new AssistantWindow(this,"插入页面选文",SelectedText);
        assistant.Show();
        await assistant.Smoke();
        assistant.Close();
        await OpenPage(new Uri(origin!,"/?case=shi_hose_2009"));
        await Check("document.querySelectorAll('.drawflow-node').length===14 && !!document.querySelector('.model-equation')");
        await OpenPage(new Uri(origin!,"multiscale.html?study=tree"));
        await Check("!!document.querySelector('#solve-tree') && !!document.querySelector('.node.network')");
    }

    async Task StartEditors()
    {
        try
        {
            var root=RuntimeFiles.Root;
            await Task.Run(()=>RuntimeFiles.Verify(root,lifetime.Token));
            lifetime.Token.ThrowIfCancellationRequested();
            service.StartInfo=new ProcessStartInfo(RuntimeFiles.Bundled.Python)
            {
                UseShellExecute=false, CreateNoWindow=true, WorkingDirectory=root,
                RedirectStandardInput=true, RedirectStandardOutput=true, RedirectStandardError=true,
                ArgumentList={"-I","-B","-X","utf8",Path.Combine(root,"serve.py")}
            };
            string lastError="";
            service.ErrorDataReceived+=(_,e)=>{ if(!string.IsNullOrWhiteSpace(e.Data))lastError=e.Data; };
            started=service.Start();
            service.BeginErrorReadLine();
            var line=await service.StandardOutput.ReadLineAsync(lifetime.Token).AsTask().WaitAsync(TimeSpan.FromSeconds(25));
            if(!int.TryParse(line,out int port)||port is <1 or >65535)
                throw new InvalidDataException("本机组件服务启动失败。"+lastError);
            origin=new Uri($"http://127.0.0.1:{port}/");
            browser=await CoreWebView2Environment.CreateAsync(null,Path.Combine(Tools.Home,"WebView2"));
            await OpenPage(new Uri(origin,"studio.html"),(TabItem)tabs.Items[0]);
        }
        catch(Exception e)
        {
            if(lifetime.IsCancellationRequested)return;
            loading.Text="组件工作台启动失败。请完整解压便携包，并确认已安装 Microsoft Edge WebView2 运行时。\n"+e.Message;
            ((TabItem)tabs.Items[0]).Content=loading;
        }
    }

    bool Local(Uri uri)=>origin!=null && uri.Scheme==origin.Scheme && uri.Authority==origin.Authority;

    async Task OpenPage(Uri address,TabItem? existing=null)
    {
        if(!Local(address)||lifetime.IsCancellationRequested)return;
        var tab=existing??new TabItem { Header="正在载入…" };
        if(existing==null)tabs.Items.Add(tab);
        var view=new WebView2();
        tab.Content=view;
        tabs.SelectedItem=tab;
        try
        {
            await view.EnsureCoreWebView2Async(browser);
            var core=view.CoreWebView2;
            core.Settings.AreHostObjectsAllowed=false;
            core.Settings.IsWebMessageEnabled=false;
            core.Settings.IsZoomControlEnabled=true;
            core.NavigationStarting+=(_,e)=>{if(!Uri.TryCreate(e.Uri,UriKind.Absolute,out var url)||!Local(url))e.Cancel=true;};
            core.DocumentTitleChanged+=(_,_)=>tab.Header=existing==null?core.DocumentTitle:"研究首页";
            core.NewWindowRequested+=async (_,e)=>{
                e.Handled=true;
                if(!Uri.TryCreate(e.Uri,UriKind.Absolute,out var url))return;
                if(Local(url))
                {
                    if(url.AbsolutePath=="/studio.html")tabs.SelectedIndex=0;
                    else await OpenPage(url);
                }
                else if(e.IsUserInitiated && url.Scheme=="https" &&
                    MessageBox.Show(this,"在默认浏览器中打开此链接？\n"+url,"外部资料",MessageBoxButton.YesNo)==MessageBoxResult.Yes)
                {
                    try { Process.Start(new ProcessStartInfo(url.AbsoluteUri){UseShellExecute=true}); }
                    catch(Exception ex){ MessageBox.Show(this,ex.Message); }
                }
            };
            core.Navigate(address.AbsoluteUri);
        }
        catch(Exception ex)
        {
            view.Dispose();
            tab.Content=new TextBlock { Text=ex.Message,Margin=new Thickness(24) };
        }
    }
}
