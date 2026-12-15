using System.IO;
using System.Security.Cryptography;
using System.Text.Json;

namespace EONStudio;

internal static class RuntimeFiles
{
    public static string Root => Project.Asset("engine");
    public static Tools Bundled => FromRoot(Root);
    public static Tools FromRoot(string root) => new(Path.Combine(root,"python","python.exe"),
        Path.Combine(root,"native","multiscale_graph.py"),Path.Combine(root,"native","eon-multiscale.exe"));

    public static void Verify(string root,CancellationToken token)
    {
        var manifest=Path.Combine(root,"files.json");
        if (!File.Exists(manifest))
            throw new FileNotFoundException("未找到随包工具，请完整解压便携包，或在工具设置中指定外部工具");
        var files=JsonSerializer.Deserialize<Dictionary<string,string>>(File.ReadAllBytes(manifest))
            ?? throw new InvalidDataException("随包工具清单为空");
        foreach (var name in new[]{"python/python.exe","native/multiscale_graph.py","native/eon-multiscale.exe"})
            if (!files.ContainsKey(name)) throw new InvalidDataException("随包工具清单缺项 "+name);
        foreach (var (relative,digest) in files)
        {
            token.ThrowIfCancellationRequested();
            if (relative.Contains('\\') || relative.Contains(':') || relative.Split('/').Any(p=>p is "" or "." or ".."))
                throw new InvalidDataException("随包工具清单中的路径无效");
            string path=Path.Combine(root,relative);
            if (!File.Exists(path)) throw new FileNotFoundException("随包工具缺失 "+relative);
            using var stream=File.OpenRead(path);
            if (!Convert.ToHexString(SHA256.HashData(stream)).Equals(digest,StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("随包工具文件已改变，请重新解压。"+relative);
        }
    }
}
