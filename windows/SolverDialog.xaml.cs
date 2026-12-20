using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace EONStudio;

public partial class SolverDialog : Window
{
    readonly JsonObject original;
    readonly Dictionary<string, Control> inputs = [];
    readonly Dictionary<string, TextBlock> hints = [];
    readonly List<Action<JsonObject>> changes = [];
    internal JsonObject Edited { get; private set; } = new();

    internal SolverDialog(JsonObject settings)
    {
        InitializeComponent();
        original = settings;
        Field("hr", "心率 (bpm)", "75");
        Field("duration_s", "瞬态时长 (s)", "0.02");
        Field("macro_dt_s", "耦合时间步 (s)", "0.0004");
        Field("max_0d_dt_s", "0D 最大时间步 (s)", "0.0002");
        Field("integrator", "0D 积分器", "backward_euler", choices: ["backward_euler","rk4"]);
        Field("rho", "密度 (kg/m³)", "1060");
        Field("mu", "动力黏度 (Pa·s)", "0.004");
        Field("cfl", "CFL 数 (0, 1]", "0.5");
        Field("initial_pressure_pa", "初始压力 (Pa)", "10000");
        Field("field_stride", "瞬态输出间隔 (步)", "10", true);

        Field("periodic.phases", "每拍相位数 (2–512)", "40", true);
        Field("periodic.max_cycles", "最大拍数 (1–200)", "60", true);
        Field("periodic.consecutive", "连续稳定拍数 (1–20)", "2", true);
        Field("periodic.relative", "相对容差 [0, 0.1]", "1e-3");
        Field("periodic.pressure_abs_pa", "压力绝对容差 (Pa)", "1");
        Field("periodic.flow_abs_m3_s", "流量绝对容差 (m³/s)", "1e-9");
        Field("periodic.volume_abs_m3", "体积绝对容差 (m³)", "5e-9");
        Field("periodic.area_abs_m2", "面积绝对容差 (m²)", "1e-9");

        Field("coupling.linear_solver", "线性求解器", "dense", choices: ["dense","sparse_gmres"]);
        Field("coupling.abs_flow_tol_m3_s", "流量绝对容差 (m³/s)", "");
        Field("coupling.rel_flow_tol", "流量相对容差 [0, 0.01]", "");
        Field("coupling.max_iterations", "最大迭代数 (1–100)", "24", true);
        Field("coupling.max_backtracks", "最大回溯次数 (1–32)", "16", true);
        Field("coupling.gmres_restart", "GMRES 重启长度 (1–128)", "30", true);
        Field("coupling.gmres_max_iterations", "GMRES 迭代上限 (1–2000)", "300", true);
        Field("coupling.gmres_relative_tol", "GMRES 相对容差", "1e-10");

        EnableAdaptive.IsChecked=original["adaptive"]!=null;
        Field("adaptive.pressure_abs_pa","压力绝对容差 (Pa)","1");
        Field("adaptive.volume_abs_m3","交换体积绝对容差 (m³)","1e-11");
        Field("adaptive.relative","相对容差 [0, 0.1]","0.001");
        Mode.SelectionChanged += (_,_) => UpdateMode();
        Mode.SelectedIndex = settings.ContainsKey("periodic") ? 1 : 0;
    }

    void UpdateMode()
    {
        bool periodic = Mode.SelectedIndex == 1;
        if (!periodic && PeriodicTab.IsSelected) Tabs.SelectedIndex = 0;
        PeriodicTab.IsEnabled = periodic;
        hints["coupling.abs_flow_tol_m3_s"].Text = periodic ? "1e-13" : "1e-12";
        hints["coupling.rel_flow_tol"].Text = periodic ? "1e-9" : "1e-8";
        Error.Text = "";
    }

    void Field(string path, string title, string fallback, bool integer=false, string[]? choices=null)
    {
        var parts = path.Split('.');
        string group = parts.Length == 2 ? parts[0] : "";
        string key = parts[^1];
        var panel = group switch { "periodic" => Periodic, "coupling" => Coupling, "adaptive" => AdaptiveFields, _ => General };
        var source = group == "" ? original : original[group];
        string initial = source?[key]?.ToString() ?? "";
        var row = new DockPanel { Margin = new Thickness(4,4,4,4) };
        var label = new StackPanel { Width = 228 };
        label.Children.Add(new TextBlock { Text=title });
        label.Children.Add(new TextBlock { Text=key, FontSize=11, Foreground=Brushes.SlateGray });
        row.Children.Add(label);
        var hint = new TextBlock { Text=fallback, Width=117, Foreground=Brushes.SlateGray,
            VerticalAlignment=VerticalAlignment.Center, Margin=new Thickness(12,0,0,0) };
        hints[path] = hint;
        DockPanel.SetDock(hint,Dock.Right);
        row.Children.Add(hint);
        Control input = choices == null
            ? new TextBox { Text=initial, VerticalContentAlignment=VerticalAlignment.Center }
            : new ComboBox { ItemsSource=new[]{"默认"}.Concat(choices), SelectedItem=initial=="" ? "默认" : initial };
        input.ToolTip = path;
        System.Windows.Automation.AutomationProperties.SetName(input,title);
        inputs[path] = input;
        row.Children.Add(input);
        panel.Children.Add(row);

        changes.Add(settings =>
        {
            if (group=="periodic" && Mode.SelectedIndex!=1||group=="adaptive"&&EnableAdaptive.IsChecked!=true) return;
            string raw = input is TextBox box ? box.Text.Trim()
                : ((ComboBox)input).SelectedItem as string ?? "";
            if (raw=="默认" && choices!=null) raw="";
            if (raw==initial) return;
            JsonObject target = settings;
            if (group!="") target = (settings[group] ??= new JsonObject()).AsObject();
            if (raw.Length==0) target.Remove(key);
            else if (choices!=null) target[key]=raw;
            else if (integer && int.TryParse(raw,NumberStyles.Integer,CultureInfo.InvariantCulture,out int n))
                target[key]=n;
            else if (!integer && double.TryParse(raw,NumberStyles.Float,CultureInfo.InvariantCulture,out double x)
                     && double.IsFinite(x)) target[key]=x;
            else throw new InvalidDataException(path + (integer ? " 需要整数" : " 需要有限数值"));
        });
    }

    // Stage changes on a copy. An empty periodic object enables upstream defaults.
    internal JsonObject BuildSettings()
    {
        var candidate = original.DeepClone().AsObject();
        if (Mode.SelectedIndex==1) candidate["periodic"] ??= new JsonObject();
        else candidate.Remove("periodic");
        if(EnableAdaptive.IsChecked==true){
            candidate.Remove("study_substeps");
            candidate["adaptive"]??=VariableStep.Defaults();
        }
        else candidate.Remove("adaptive");
        foreach (var change in changes) change(candidate);
        if(candidate["adaptive"] is JsonObject adaptive)
            foreach(var (key,value) in VariableStep.Defaults())adaptive[key]??=value!.DeepClone();
        if (candidate["coupling"] is JsonObject { Count: 0 } && original["coupling"] is not JsonObject { Count: 0 })
            candidate.Remove("coupling");
        Project.Check(JsonSerializer.SerializeToUtf8Bytes(new {
            version=2, settings=candidate, nodes=Array.Empty<object>(), edges=Array.Empty<object>()
        }),false);
        return candidate;
    }

    void Apply(object sender,RoutedEventArgs e)
    {
        try
        {
            Edited=BuildSettings();
            DialogResult=true;
        }
        catch (Exception ex)
        {
            Error.Text=ex.Message;
            var path=ex.Message.Split(':').Last().Trim().Split(' ')[0];
            if (!inputs.TryGetValue(path,out var input)) return;
            Tabs.SelectedIndex=path.StartsWith("periodic.") ? 1 : path.StartsWith("coupling.") ? 3 : path.StartsWith("adaptive.") ? 2 : 0;
            input.Focus();
            input.BringIntoView();
        }
    }

    internal JsonObject TestAdaptive(){
        AdaptiveTab.IsSelected=true;EnableAdaptive.IsChecked=true;
        return BuildSettings();
    }

    internal void SmokeEdit()
    {
        Mode.SelectedIndex=1;
        ((TextBox)inputs["periodic.phases"]).Text="2.5";
        try { BuildSettings(); throw new Exception("Fractional phase count accepted"); }
        catch (InvalidDataException) {}
        ((TextBox)inputs["periodic.phases"]).Text="16";
        ((TextBox)inputs["periodic.max_cycles"]).Text="2";
        ((ComboBox)inputs["coupling.linear_solver"]).SelectedItem="sparse_gmres";
        ((TextBox)inputs["coupling.gmres_restart"]).Text="12";
        ((TextBox)inputs["coupling.rel_flow_tol"]).Text="0";
        var periodic=BuildSettings();
        Mode.SelectedIndex=0;
        if (BuildSettings().ContainsKey("periodic")) throw new Exception("Transient switch failed");
        Mode.SelectedIndex=1;
        Edited=BuildSettings();
        if (!JsonNode.DeepEquals(periodic,Edited)) throw new Exception("Mode switch lost edits");
    }
}
