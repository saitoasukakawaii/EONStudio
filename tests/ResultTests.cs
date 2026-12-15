using EONStudio;
using System.Globalization;

internal static class ResultTests
{
    static void Reject(Action action)
    {
        try { action(); throw new Exception("Invalid result accepted"); }
        catch (InvalidDataException) { }
    }

    public static void Export(string root)
    {
        var p=new Trace("P1",[0.01,0.02],[1.2345678901234567,-1e-17],"Pa");
        var q=new Trace("Q1",p.X,[3,4],"m³/s");
        var shifted=new Trace("P2",[0.011,0.02],[5,6],"Pa");
        string path=Path.Combine(root,"selection.csv");
        File.WriteAllText(path,"previous");
        Reject(()=>Waveforms.Export(path,false,[p,q],default));
        Reject(()=>Waveforms.Export(path,false,[p,shifted],default));
        Reject(()=>Waveforms.Export(path,false,[p,p],default));
        Reject(()=>Waveforms.Export(path,false,[],default));
        Reject(()=>Waveforms.Export(path,false,Enumerable.Range(1,5).Select(i=>p with { Name="P"+i }).ToArray(),default));
        try { Waveforms.Export(path,false,[p],new CancellationToken(true)); throw new Exception("Cancel ignored"); }
        catch (OperationCanceledException) {}
        if (File.ReadAllText(path)!="previous" || Directory.GetFiles(root,"selection.csv.*.tmp").Length!=0)
            throw new Exception("Failed export modified destination");
        var culture=CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture=CultureInfo.GetCultureInfo("fr-FR");
            Waveforms.Export(path,true,[p],default);
            var lines=File.ReadAllLines(path);
            if (lines[0]!="phase_s,P1 [Pa]" || lines.Length!=3 || !lines[1].StartsWith("0.01,") ||
                !lines.Skip(1).Select(s=>double.Parse(s.Split(',')[1],CultureInfo.InvariantCulture)).SequenceEqual(p.Y))
                throw new Exception("CSV precision or locale changed");
        }
        finally { CultureInfo.CurrentCulture=culture; }
        Console.WriteLine("Grid, unit, selection, locale, precision and cancelled export tests passed");
    }

    public static void Replay(string root,string folder,Result original)
    {
        var dir=Path.Combine(root,folder);
        var entry=RunArchive.List(root,default).Single(r=>r.Folder==dir);
        var replay=RunArchive.Open(entry.Folder,default);
        if (replay.Status!=original.Status || replay.Periodic!=original.Periodic ||
            replay.Traces.Count!=original.Traces.Count) throw new Exception("Replay status or shape changed");
        foreach (var (left,right) in original.Traces.Zip(replay.Traces))
            if (left.Label!=right.Label || !left.X.SequenceEqual(right.X) || !left.Y.SequenceEqual(right.Y))
                throw new Exception("Replay changed samples");
        var pressure=replay.Traces.Where(t=>t.Unit=="Pa").Take(2).ToArray();
        if (pressure.Length!=2) throw new Exception("Missing pressure comparison");
        Waveforms.Export(Path.Combine(dir,"comparison.csv"),replay.Periodic,pressure,default);

        // Damage a separate copy and keep the native evidence unmodified.
        string scratch=Path.Combine(root,"corrupt-"+folder);
        Directory.CreateDirectory(Path.Combine(scratch,"output"));
        foreach (string name in new[] { "input.eon","manifest.json","studio-result.json" })
            File.Copy(Path.Combine(dir,name),Path.Combine(scratch,name),true);
        foreach (string name in new[] { "complete.json","periodic.json","periodic_channels.csv","periodic_last.csv","interfaces.csv" })
        {
            var source=Path.Combine(dir,"output",name);
            if (File.Exists(source)) File.Copy(source,Path.Combine(scratch,"output",name),true);
        }
        File.AppendAllText(Path.Combine(scratch,"output",replay.Periodic ? "periodic_last.csv" : "interfaces.csv")," ");
        Reject(()=>RunArchive.Open(scratch,default));
        File.WriteAllText(Path.Combine(scratch,"studio-result.json"),"{}");
        Reject(()=>RunArchive.Open(scratch,default));
        if (RunArchive.List(root,default).Single(r=>r.Folder==dir).Status!=original.Status)
            throw new Exception("Damaged index blocked healthy history");
        Console.WriteLine($"Replayed {folder}, compared all {replay.Traces.Count} channels and rejected changed evidence");
    }
}
