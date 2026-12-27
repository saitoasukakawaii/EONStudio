using System.IO;
using System.Windows;

namespace EONStudio;

public partial class App : Application
{
    internal static readonly Dictionary<Provider,string?> EnvironmentKeys=new();

    protected override async void OnStartup(StartupEventArgs e)
    {
        // Keep the optional API key out of all child processes.
        foreach(var provider in new[]{Provider.OpenAI,Provider.Gemini,Provider.DeepSeek})
        {
            var name=Providers.KeyName(provider);
            EnvironmentKeys[provider]=Environment.GetEnvironmentVariable(name);
            Environment.SetEnvironmentVariable(name,null);
        }
        base.OnStartup(e);
        DesktopPlot.Register();
        try
        {
            var module=SuiteModule.Entry;
            if(e.Args is ["--render-check",var file,var report]){
                ShutdownMode=ShutdownMode.OnExplicitShutdown;
                await Task.Run(()=>RenderChecks.Run(file,report));
                Shutdown(0);
                return;
            }
            if(e.Args is ["--home-check",var output]){
                ShutdownMode=ShutdownMode.OnExplicitShutdown;
                var home=new SuiteHome();
                home.Show();
                await home.Check(Path.GetFullPath(output));
                Shutdown(0);
                return;
            }
            if(e.Args is ["--home"]||e.Args.Length==0&&module==null&&SuiteRunner.Installed){
                new SuiteHome().Show();
                return;
            }
            if(e.Args is ["--workspace",var key])module=SuiteModule.All.Single(x=>x.Key==key);
            if(module!=null&&module.Key!="cardio"){
                if(e.Args is ["--aorta-check",var dest,var spec,..]&&module.Key=="image"){
                    ShutdownMode=ShutdownMode.OnExplicitShutdown;
                    await AortaWindow.Check(Path.GetFullPath(dest),spec,e.Args.Contains("--solve"));
                    Shutdown(0);
                }else if(e.Args is ["--axial-check",var local,..]&&module.Key=="image"){
                    ShutdownMode=ShutdownMode.OnExplicitShutdown;
                    var arg=e.Args[2..].Where(s=>s!="--solve").ToArray();
                    await AxialWindow.Check(Path.GetFullPath(local),arg.ElementAtOrDefault(0)??"",
                        arg.ElementAtOrDefault(1)??"",arg.ElementAtOrDefault(2)??"",e.Args.Contains("--solve"));
                    Shutdown(0);
                }else if(e.Args is ["--cta-check",var ctaRoot,..]&&module.Key=="image"){
                    ShutdownMode=ShutdownMode.OnExplicitShutdown;
                    var viewer=new SuiteWindow(module);
                    viewer.Show();
                    await viewer.CheckCta(Path.GetFullPath(ctaRoot),e.Args is [_,_,"dual" or "blind"],e.Args is [_,_,"blind"]);
                    viewer.Close();
                    Shutdown(0);
                }else if(e.Args is ["--suite-check",var root,..]){
                    ShutdownMode=ShutdownMode.OnExplicitShutdown;
                    var page=new SuiteWindow(module,e.Args.Length==3?e.Args[2]:null);
                    page.Show();
                    await page.CheckWorkspace(Path.GetFullPath(root));
                    page.Close();
                    Shutdown(0);
                }else SuiteModule.Open(module.Key,e.Args.Length==1?Path.GetFullPath(e.Args[0]):null);
                return;
            }
            if(e.Args is ["--smoke-mesh", var meshPath])
            {
                ShutdownMode=ShutdownMode.OnExplicitShutdown;
                await new MeshWindow().Smoke(meshPath);
                Shutdown(0);
                return;
            }
            if(e.Args is ["--liang"] or ["--smoke-liang",_])
            {
                bool testing=e.Args.Length==2;
                var dialog=new ModuleDialog(liangOnly:true) {
                    ShowInTaskbar=!testing, ShowActivated=!testing,
                    WindowStartupLocation=testing?WindowStartupLocation.Manual:WindowStartupLocation.CenterScreen
                };
                if(testing) { dialog.Left=-30000; dialog.Top=-30000; }
                dialog.Show();
                if(testing)
                {
                    var evidence=Directory.CreateDirectory(Path.GetFullPath(e.Args[1]));
                    await dialog.Smoke(Path.Combine(evidence.FullName,"jobs"),evidence.FullName);
                    Shutdown(0);
                }
                return;
            }
            var window = new MainWindow();
            if(e.Args is ["--closed-loop-check",var circulation]){
                window.Show();
                await window.CheckClosedLoop(Path.GetFullPath(circulation));
                Shutdown(0);
                return;
            }
            if(e.Args is ["--regulation-check",var controls]){
                window.Show();
                await window.CheckRegulation(Path.GetFullPath(controls));
                Shutdown(0);
                return;
            }
            if(e.Args is ["--workflow-check",var workflow]){
                window.Show();
                await window.CheckWorkflow(Path.GetFullPath(workflow));
                Shutdown(0);
                return;
            }
            if(e.Args is ["--native-check" or "--figure-check",var snapshots]){
                window.Show();
                await window.CheckNative(Path.GetFullPath(snapshots),e.Args[0]=="--figure-check");
                Shutdown(0);
                return;
            }
            if(e.Args is ["--native-joint",var sample]&&sample is "series" or "pairedMultiWK" or "pairedTree" or
                "loop" or "jointLoop" or "avWK" or "avTree" or "avFork" or
                "heartRegulated" or "heartControl" or "heartSlow" or "heartEvery")window.LoadJoint(sample);
            else if(e.Args is ["--native-tree",var preset]&&(TreeModel.Trees[preset]!=null||preset=="RegulatedOutlets"))window.LoadTreeSample(preset);
            else if(e.Args is ["--native-boundaries"])window.LoadBoundaryExample();
            else if(e.Args.Length==0||e.Args is ["--native"] or ["--workspace","cardio"])window.LoadNativeExample();
            window.Show();
            if (e.Args.Length == 2 && e.Args[0]=="--smoke")
            {
                await window.Smoke(new Tools("python.exe",e.Args[1],""));
                Shutdown(0);
            }
            else if (e.Args.Length==2 && e.Args[0]=="--smoke-bundle")
            {
                var tools=Tools.Load();
                if (tools!=RuntimeFiles.Bundled) throw new InvalidDataException("Unexpected external tool settings");
                await window.Smoke(tools);
                await window.SmokeBundle(tools,Path.GetFullPath(e.Args[1]));
                Shutdown(0);
            }
            else window.OfferRecovery();
        }
        catch (Exception ex)
        {
            if (e.Args.Any(arg=>arg is "--closed-loop-check" or "--regulation-check" or "--aorta-check" or "--axial-check" or "--cta-check" or "--render-check" or "--home-check" or "--suite-check" or "--workflow-check" or "--native-check" or "--figure-check" or "--smoke-liang" or "--smoke" or "--smoke-bundle" or "--smoke-mesh")) File.WriteAllText("smoke-error.txt",ex.ToString());
            else MessageBox.Show(ex.Message,"EON Studio");
            Shutdown(1);
        }
    }
}
