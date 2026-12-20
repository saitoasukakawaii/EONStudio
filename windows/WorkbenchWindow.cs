using System.Diagnostics;
using System.IO;
using System.Text.Json;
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
        ActionButton("原生 WPF 画布",(_,_)=>OpenDesktop());
        ActionButton("网格检查",(_,_)=>new MeshWindow { Owner=this }.Show());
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
        var json=await view.CoreWebView2.ExecuteScriptAsync("window.studioSelected()");
        return System.Text.Json.JsonSerializer.Deserialize<string>(json)??"";
    }

    async Task InstallMenu(WebView2 view)
    {
        var core=view.CoreWebView2;
        using var script=new StreamReader(typeof(WorkbenchWindow).Assembly.GetManifestResourceStream("Studio.Selection.js")!);
        await core.AddScriptToExecuteOnDocumentCreatedAsync(script.ReadToEnd());
        core.ContextMenuRequested+=async (_,args)=>{
            if(view.Source==null||!Local(view.Source))return;
            var deferral=args.GetDeferral();
            try
            {
                var raw=await core.ExecuteScriptAsync("""
                    (()=>{const c=window.studioContext;return c&&{text:c.text,key:c.key,label:c.label,edit:!!c.edit,remove:!!c.remove,copy:!!c.copy,cut:!!c.cut,paste:!!c.paste,count:c.count??0};})()
                    """);
                using var doc=JsonDocument.Parse(raw);
                var ctx=doc.RootElement;
                if(ctx.ValueKind!=JsonValueKind.Object)return;
                var text=ctx.GetProperty("text").GetString();
                var key=JsonSerializer.Serialize(ctx.GetProperty("key").GetString());
                var guard="window.studioContext?.key==="+key;
                var label=ctx.TryGetProperty("label",out var value)?value.GetString():null;
                void Add(string title,Action action)
                {
                    var item=core.Environment.CreateContextMenuItem(title,null,CoreWebView2ContextMenuItemKind.Command);
                    item.CustomItemSelected+=(_,_)=>Dispatcher.InvokeAsync(action);
                    args.MenuItems.Insert(0,item);
                }
                var count=ctx.GetProperty("count").GetInt32();
                var suffix=count>1?$" {count} 个模块":"模块";
                void AddCanvasAction(string field,string title)
                {
                    if(!ctx.GetProperty(field).GetBoolean())return;
                    Add(title,async ()=>{
                        if((tabs.SelectedItem as TabItem)?.Content!=view||view.Source==null||!Local(view.Source))return;
                        try
                        {
                            if(await core.ExecuteScriptAsync(guard+" && window.studioContext."+field+"()")!="true")
                                MessageBox.Show(this,"模块或工程状态已变化，请重新右键选择模块。");
                        }
                        catch(Exception ex) when(ex is InvalidOperationException or System.Runtime.InteropServices.COMException)
                        { Debug.WriteLine("Module menu closed during navigation"); }
                    });
                }
                AddCanvasAction("remove","删除"+suffix);
                AddCanvasAction("paste","粘贴模块");
                AddCanvasAction("cut","剪切"+suffix);
                AddCanvasAction("copy","复制"+suffix);
                if(ctx.GetProperty("edit").GetBoolean())
                    Add("编辑血管几何",async ()=>{
                        try{await core.ExecuteScriptAsync(guard+" && window.studioContext.edit()");}
                        catch(Exception){MessageBox.Show(this,"请重新选择血管。");}
                    });
                if(!string.IsNullOrWhiteSpace(text))
                    Add("询问 AI · 选中内容",()=>{
                        async Task<bool> Apply(ParameterEdit edit)
                        {
                            if((tabs.SelectedItem as TabItem)?.Content!=view||view.Source==null||!Local(view.Source))return false;
                            var data=JsonSerializer.Serialize(edit,JsonSerializerOptions.Web);
                            return await core.ExecuteScriptAsync(guard+" && window.studioContext.apply("+data+")")=="true";
                        }
                        AssistantWindow.Open(this,"插入页面选文",SelectedText).AskAbout(text,label,Apply);
                    });
            }
            catch(Exception ex) when(ex is InvalidOperationException or JsonException or System.Runtime.InteropServices.COMException)
            { Debug.WriteLine("Context menu unavailable during navigation"); }
            finally{deferral.Complete();}
        };
    }

    void OpenDesktop()
    {
        var desktop=Application.Current.Windows.OfType<MainWindow>().FirstOrDefault();
        if(desktop!=null){
            if(desktop.WindowState==WindowState.Minimized)desktop.WindowState=WindowState.Normal;
            desktop.Activate();return;
        }
        desktop=new MainWindow();
        desktop.LoadNativeExample();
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
        await Check("document.querySelectorAll('#modes a').length===3 && document.querySelectorAll('.case').length===17");
        var start=(WebView2)((TabItem)tabs.SelectedItem).Content;
        await start.CoreWebView2.ExecuteScriptAsync("""
            import("/research_plot.js").then(m=>m.openFigure({
                title:"兼容曲线",xlabel:"x",ylabel:"y",series:[{name:"PV",p:[[1,2],[3,4],[1,5]]}]}));
            """);
        for(int i=0;i<80&&!OwnedWindows.OfType<NativeFigure>().Any();i++)await Task.Delay(125);
        var figure=OwnedWindows.OfType<NativeFigure>().Single();
        if(figure.Data.Title!="兼容曲线"||!figure.Data.Curves[0].X.SequenceEqual(new double[]{1,3,1}))
            throw new InvalidDataException("Compatibility preview did not reach the native figure");
        figure.Close();
        await Check("(()=>{const s=window.getSelection();s.selectAllChildren(document.querySelector('h1'));return s.toString().length>0;})()");
        var assistant=new AssistantWindow(this,"插入页面选文",SelectedText);
        assistant.Show();
        await assistant.Smoke();
        assistant.Close();
        await OpenPage(new Uri(origin!,"/?case=shi_hose_2009"));
        await Check("document.querySelectorAll('.drawflow-node').length===14 && !!document.querySelector('.model-equation')");
        await OpenPage(new Uri(origin!,"multiscale.html?study=tree"));
        await Check("!!document.querySelector('#solve-tree') && document.querySelectorAll('.node.network .network-port').length===29");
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

    void InstallFigureBridge(WebView2 view)
    {
        var core=view.CoreWebView2;
        core.Settings.IsWebMessageEnabled=true;
        bool Current(Uri page)=>!lifetime.IsCancellationRequested&&Local(page)&&view.Source==page&&view.IsLoaded;
        bool pending=false;
        core.WebMessageReceived+=async (_,e)=>{
            if(pending||!Uri.TryCreate(e.Source,UriKind.Absolute,out var page)||!Current(page))return;
            pending=true;
            try{
                var message=e.WebMessageAsJson;
                var data=await Task.Run(()=>FigureData.ReadMessage(message));
                if(Current(page)&&Window.GetWindow(view) is Window owner)NativeFigure.Open(owner,data);
            }
            catch(Exception ex){
                if(Current(page)&&!testing)MessageBox.Show(this,"无法读取曲线。"+ex.Message,"独立绘图");
            }
            finally{pending=false;}
        };
    }

    async Task OpenToolWindow(WebView2 source,CoreWebView2NewWindowRequestedEventArgs request)
    {
        using var deferral=request.GetDeferral();
        var view=new WebView2();
        var tool=new Window { Owner=this,Title="EONStudio",Content=view,
            Width=System.Math.Min(1240,SystemParameters.WorkArea.Width),
            Height=System.Math.Min(840,SystemParameters.WorkArea.Height),
            MinWidth=660,MinHeight=460,WindowStartupLocation=WindowStartupLocation.CenterOwner };
        var parent=source.CoreWebView2;
        void ParentNavigated(object? sender,CoreWebView2NavigationStartingEventArgs args)=>tool.Close();
        tool.Closed+=(_,_)=>{
            if(source.CoreWebView2!=null)parent.NavigationStarting-=ParentNavigated;
            view.Dispose();
        };
        try
        {
            tool.Show();
            await view.EnsureCoreWebView2Async(browser);
            var core=view.CoreWebView2;
            core.Settings.AreHostObjectsAllowed=false;
            InstallFigureBridge(view);
            core.NavigationStarting+=(_,e)=>{
                if(!Uri.TryCreate(e.Uri,UriKind.Absolute,out var url)||!Local(url)||url.AbsolutePath!="/studio_window.html")e.Cancel=true;
            };
            core.DocumentTitleChanged+=(_,_)=>tool.Title=core.DocumentTitle;
            core.WindowCloseRequested+=(_,_)=>tool.Close();
            core.NewWindowRequested+=async (_,e)=>{
                if(Uri.TryCreate(e.Uri,UriKind.Absolute,out var url)&&Local(url)&&url.AbsolutePath=="/studio_window.html")
                    await OpenToolWindow(view,e);
                else e.Handled=true;
            };
            parent.NavigationStarting+=ParentNavigated;
            await InstallMenu(view);
            request.NewWindow=core;
        }
        catch(Exception ex)
        {
            request.Handled=true;
            tool.Close();
            if(!lifetime.IsCancellationRequested)MessageBox.Show(this,ex.Message,"无法打开工作窗口");
        }
    }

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
            InstallFigureBridge(view);
            core.Settings.IsZoomControlEnabled=true;
            await InstallMenu(view);
            core.NavigationStarting+=(_,e)=>{if(!Uri.TryCreate(e.Uri,UriKind.Absolute,out var url)||!Local(url))e.Cancel=true;};
            core.DocumentTitleChanged+=(_,_)=>tab.Header=existing==null?core.DocumentTitle:"研究首页";
            core.NewWindowRequested+=async (_,e)=>{
                if(Uri.TryCreate(e.Uri,UriKind.Absolute,out var tool)&&Local(tool)&&tool.AbsolutePath=="/studio_window.html"){
                    await OpenToolWindow(view,e);
                    return;
                }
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
