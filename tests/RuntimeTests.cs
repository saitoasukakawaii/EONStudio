using EONStudio;
using System.Security.Cryptography;
using System.Text.Json;

internal static class RuntimeTests
{
    public static void Run(string root)
    {
        var folder=Path.Combine(root,"工具 files");
        Directory.CreateDirectory(folder);
        var config=Path.Combine(folder,"tools.json");
        if (Tools.Load(config)!=RuntimeFiles.Bundled) throw new Exception("Bundled defaults not selected");
        var custom=new Tools("custom.exe","compiler.py","solver.exe");
        File.WriteAllText(config,JsonSerializer.Serialize(custom));
        if (Tools.Load(config)!=custom) throw new Exception("External override ignored");
        var names=OperatingSystem.IsMacOS()
            ? new[]{"python/bin/python3","native/multiscale_graph.py","native/eon-multiscale","native/dependency.dylib"}
            : new[]{"python/python.exe","native/multiscale_graph.py","native/eon-multiscale.exe","native/dependency.dll"};
        Dictionary<string,string> files=[];
        foreach (var name in names)
        {
            string path=Path.Combine(folder,name);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path,name);
            files[name]=Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
        }
        string index=Path.Combine(folder,"files.json");
        File.WriteAllText(index,JsonSerializer.Serialize(files));
        RuntimeFiles.Verify(folder,default);
        File.AppendAllText(Path.Combine(folder,names[^1]),"changed");
        try { RuntimeFiles.Verify(folder,default); throw new Exception("Corrupt dependency accepted"); }
        catch (InvalidDataException) {}
        File.Delete(Path.Combine(folder,names[^1]));
        try { RuntimeFiles.Verify(folder,default); throw new Exception("Missing dependency accepted"); }
        catch (FileNotFoundException) {}
        files.Remove(names[0]);
        File.WriteAllText(index,JsonSerializer.Serialize(files));
        try { RuntimeFiles.Verify(folder,default); throw new Exception("Incomplete tool index accepted"); }
        catch (InvalidDataException) {}
        Console.WriteLine("Bundled discovery, external override and dependency integrity checks passed");
    }
}
