using System.Diagnostics;
using EONStudio;

internal static class SessionTests
{
    public static async Task<int> Child(string folder)
    {
        using var draft=RecoveryDraft.Create(folder);
        draft.Write(File.ReadAllBytes(Project.Asset("pulse.eon")));
        Console.WriteLine(draft.FilePath);
        await Task.Delay(30000);
        return 1;
    }

    static void Check(bool ok,string message)
    {
        if (!ok) throw new Exception(message);
    }

    public static async Task Run(string root)
    {
        var h=new EditHistory();
        h.Reset([0]);
        h.Record([1],"aorta.L");
        h.Record([2],"aorta.L");
        Check(h.Move(false) && !h.CanUndo && !h.Dirty,"Field changes were not grouped");
        Check(h.Move(true) && h.Current[0]==2 && h.Dirty,"Redo lost field value");
        h.MarkSaved();
        h.Record([3],"aorta.L");
        h.Record([2],"aorta.L");
        Check(!h.Dirty && h.Move(false) && h.Current[0]==0,"No-op field group or save point");
        h.Record([4]);
        Check(!h.CanRedo && !h.Move(true),"New edit retained the redo branch");
        h.Reset([0],true);
        Check(h.Dirty && !h.CanUndo && !h.CanRedo,"Recovered document must require Save As");
        for (int i=1;i<=100;i++) h.Record([(byte)i]);
        int count=0;
        while (h.Move(false)) count++;
        Check(count==64 && h.Current[0]==36,"Undo count limit");
        h.Reset(new byte[1048576]);
        for (int i=1;i<=20;i++)
        {
            byte[] large=new byte[1048576];
            large[0]=(byte)i;
            h.Record(large);
        }
        count=0;
        while (h.Move(false)) count++;
        Check(count==15,"Undo byte limit");

        string folder=Path.Combine(root,"recovery "+Guid.NewGuid());
        var start=new ProcessStartInfo(Environment.ProcessPath!) {
            UseShellExecute=false, RedirectStandardOutput=true,
            ArgumentList={ "--draft-child", folder }
        };
        using var child=Process.Start(start)!;
        string path;
        try
        {
            path=await child.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(10))
                ?? throw new Exception("Child did not save a draft");
            Check(RecoveryDraft.Candidates(folder).Single()==path,"Draft discovery failed");
            using var busy=RecoveryDraft.TryClaim(path);
            Check(busy==null,"Another process claimed a live draft");
        }
        finally
        {
            if (!child.HasExited) child.Kill(true);
            await child.WaitForExitAsync();
        }
        using (var recovered=RecoveryDraft.TryClaim(path) ?? throw new Exception("Lost draft after kill"))
        {
            Check(Project.Read(path)["nodes"]!.AsArray().Count==5,"Recovered invalid graph");
            var bytes=File.ReadAllBytes(path);
            try { recovered.Write([0]); throw new Exception("Invalid snapshot accepted"); }
            catch (InvalidDataException) {}
            Check(bytes.SequenceEqual(File.ReadAllBytes(path)),"Bad update replaced good draft");
            recovered.Write("""{"version":2,"nodes":[],"edges":[]}"""u8.ToArray());
            Check(Project.Read(path)["nodes"]!.AsArray().Count==0,"Atomic draft update failed");
            recovered.Delete();
        }
        Check(!RecoveryDraft.Candidates(folder).Any(),"Cleared draft reappeared");
        Directory.Delete(folder,true);
        Console.WriteLine("History, save points, live draft exclusion and forced exit recovery passed");
    }
}
