using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Input;

namespace EONStudio;

internal static class Project
{
    public static string Asset(string name) => Path.Combine(AppContext.BaseDirectory, name);
    static readonly string CatalogText = File.ReadAllText(Asset("catalog.json"));
    public static readonly JsonObject Catalog = JsonNode.Parse(CatalogText)!.AsObject();

    [DllImport("eon_studio", CallingConvention = CallingConvention.Cdecl)]
    static extern IntPtr eon_validate_v2(byte[] data, nuint size,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string catalog, int strict);

    public static void Check(byte[] bytes, bool strict)
    {
        var error = eon_validate_v2(bytes, (nuint)bytes.Length, CatalogText, strict ? 1 : 0);
        if (error != IntPtr.Zero) throw new InvalidDataException(Marshal.PtrToStringUTF8(error));
    }

    public static JsonObject Read(string path)
    {
        if (new FileInfo(path).Length > 1048576) throw new InvalidDataException("工程超过 1 MiB");
        byte[] bytes = File.ReadAllBytes(path);
        Check(bytes, false);
        return JsonNode.Parse(bytes)!.AsObject();
    }

    public static void Save(string path, byte[] bytes)
    {
        Check(bytes, false);
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temp, bytes);
            File.Move(temp, path, true);
        }
        finally { File.Delete(temp); }
    }
}

public sealed class Port(string id, string name) : INotifyPropertyChanged
{
    public string Id => id;
    public string Name => name;
    public string Label => $"{id}.{name}";
    public JsonObject Endpoint() => new() { ["node"] = id, ["port"] = name };
    Point anchor;
    public Point Anchor
    {
        get => anchor;
        set { anchor = value; PropertyChanged?.Invoke(this, new(nameof(Anchor))); }
    }
    public event PropertyChangedEventHandler? PropertyChanged;
}

public sealed record Link(Port A, Port B)
{
    public string Label => $"{A.Label}  —  {B.Label}";
}

public sealed class Block
{
    public string Id { get; }
    public string Kind { get; }
    public string Label => $"{Id}   ·   {Kind}";
    public string Accent => Kind.EndsWith("1D") ? "#007C78" : Kind=="Junction" ? "#8551A0" : "#315EAE";
    public Point Location { get; set; }
    public JsonObject Parameters { get; set; }
    public Port Left { get; }
    public Port? Right { get; }
    public Visibility HasRight => Right == null ? Visibility.Collapsed : Visibility.Visible;

    public Block(string id, string kind, Point position, JsonObject? values = null)
    {
        Id = id;
        Kind = kind;
        Location = position;
        var entry = Project.Catalog[kind]!;
        var ports = entry["ports"]!.AsArray();
        Left = new(id, ports[0]!.ToString());
        if (ports.Count == 2) Right = new(id, ports[1]!.ToString());
        Parameters = entry["defaults"]!.DeepClone().AsObject();
        if (values != null)
            foreach (var (k,v) in values) Parameters[k] = v?.DeepClone();
    }

    public JsonObject Export() => new()
    {
        ["id"] = Id, ["type"] = Kind, ["params"] = Parameters.DeepClone(),
        ["x"] = Location.X, ["y"] = Location.Y
    };
}

internal sealed class ActionCommand(Action<object?> action) : ICommand
{
    public event EventHandler? CanExecuteChanged { add {} remove {} }
    public bool CanExecute(object? parameter) => true;
    public void Execute(object? parameter) => action(parameter);
}

public sealed class Graph
{
    public ObservableCollection<Block> Nodes { get; } = [];
    public ObservableCollection<Link> Edges { get; } = [];
    public JsonObject Settings { get; set; } = new();
    public ICommand Connect { get; }
    public ICommand Disconnect { get; }

    public Graph()
    {
        Connect = new ActionCommand(arg =>
        {
            if (arg is not ValueTuple<object,object> pair ||
                pair.Item1 is not Port a || pair.Item2 is not Port b || a.Id==b.Id ||
                Edges.Count>=1024 || Edges.Contains(new(a,b)) || Edges.Contains(new(b,a))) return;
            Edges.Add(new(a,b));
        });
        Disconnect = new ActionCommand(arg => { if (arg is Link line) Edges.Remove(line); });
    }

    public static Graph Load(string path)
    {
        var doc = Project.Read(path);
        Graph graph = new() { Settings = doc["settings"]?.AsObject() ?? new() };
        Dictionary<string,Port> ports = [];
        foreach (var n in doc["nodes"]!.AsArray())
        {
            var i = graph.Nodes.Count;
            Point position = new(n!["x"]?.GetValue<double>() ?? 180*(i%5),
                                 n["y"]?.GetValue<double>() ?? 115*(i/5));
            Block item = new(n["id"]!.ToString(), n["type"]!.ToString(), position, n["params"]?.AsObject());
            graph.Nodes.Add(item);
            ports.Add(item.Left.Label, item.Left);
            if (item.Right is Port p) ports.Add(p.Label, p);
        }
        Port Find(JsonNode p) => ports[p["node"]!.ToString() + "." + p["port"]!.ToString()];
        foreach (var e in doc["edges"]!.AsArray())
            graph.Edges.Add(new(Find(e!["a"]!), Find(e["b"]!)));
        return graph;
    }

    public void Delete(Block node)
    {
        foreach (var line in Edges.Where(l => l.A.Id==node.Id || l.B.Id==node.Id).ToArray())
            Edges.Remove(line);
        Nodes.Remove(node);
    }

    public byte[] Export(bool strict = false)
    {
        JsonObject doc = new()
        {
            ["version"] = 2, ["settings"] = Settings.DeepClone(),
            ["nodes"] = new JsonArray(Nodes.Select(n => (JsonNode)n.Export()).ToArray()),
            ["edges"] = new JsonArray(Edges.Select(l => (JsonNode)new JsonObject
                { ["a"] = l.A.Endpoint(), ["b"] = l.B.Endpoint() }).ToArray())
        };
        var bytes = JsonSerializer.SerializeToUtf8Bytes(doc, new JsonSerializerOptions { WriteIndented = true });
        Project.Check(bytes, strict);
        return bytes;
    }
}
