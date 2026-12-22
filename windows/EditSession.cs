using System.IO;

namespace EONStudio;

// Snapshots are immutable project exports. The save point is independent of eviction.
internal sealed class EditHistory
{
    const int MaxUndo=64, MaxBytes=16*1024*1024;
    readonly List<(byte[] Bytes,bool Layout)> states=[];
    int index, size;
    string? group;
    byte[]? saved;
    public byte[] Current => states[index].Bytes;
    public bool LayoutStep(bool redo)=>redo?CanRedo&&states[index+1].Layout:CanUndo&&states[index].Layout;
    public bool CanUndo => index>0;
    public bool CanRedo => index+1<states.Count;
    public bool Dirty => saved==null || !Current.AsSpan().SequenceEqual(saved);

    public void Reset(byte[] initial, bool recovered=false)
    {
        states.Clear();
        states.Add((initial,false));
        size=initial.Length;
        index=0;
        group=null;
        saved=recovered ? null : initial;
    }

    public void MarkSaved() { saved=Current; EndGroup(); }
    public void EndGroup() => group=null;

    public bool Record(byte[] next,string? field=null,bool layout=false)
    {
        if (Current.AsSpan().SequenceEqual(next)) return false;
        while (CanRedo) Remove(states.Count-1);
        if (field!=null && field==group && CanUndo)
        {
            Remove(index--);
            if (Current.AsSpan().SequenceEqual(next)) { EndGroup(); return true; }
        }
        states.Add((next,layout));
        size+=next.Length;
        index++;
        group=field;
        while (index>MaxUndo || (size>MaxBytes && index>1))
        {
            Remove(0);
            index--;
        }
        return true;
    }

    void Remove(int at) { size-=states[at].Bytes.Length; states.RemoveAt(at); }

    public bool Move(bool redo)
    {
        if (redo ? !CanRedo : !CanUndo) return false;
        EndGroup();
        index+=redo ? 1 : -1;
        return true;
    }
}

// A separate lock survives atomic replacement of the data file. Only the
// owner can adopt or remove the draft. Closing the handle leaves data intact.
internal sealed class RecoveryDraft : IDisposable
{
    readonly FileStream lease;
    public string FilePath { get; }

    RecoveryDraft(string path)
    {
        FilePath=path;
        lease=new FileStream(path+".lock",FileMode.OpenOrCreate,FileAccess.ReadWrite,
            FileShare.None,1,FileOptions.DeleteOnClose);
    }

    public static RecoveryDraft Create(string folder)
    {
        Directory.CreateDirectory(folder);
        return new(Path.Combine(folder,Guid.NewGuid().ToString("N")+".draft"));
    }

    public static IEnumerable<string> Candidates(string folder)
    {
        if (!Directory.Exists(folder)) return [];
        return Directory.GetFiles(folder,"*.draft")
            .Where(p=>Guid.TryParseExact(Path.GetFileNameWithoutExtension(p),"N",out _))
            .OrderByDescending(File.GetLastWriteTimeUtc);
    }

    public static RecoveryDraft? TryClaim(string path)
    {
        try
        {
            var draft=new RecoveryDraft(path);
            if (File.Exists(path)) return draft;
            draft.Dispose();
        }
        catch (IOException) { } // Another Studio process may still own the draft.
        return null;
    }

    public void Write(byte[] bytes)
    {
        ObjectDisposedException.ThrowIf(!lease.CanWrite,this);
        Project.Save(FilePath,bytes);
    }

    public void Delete()
    {
        ObjectDisposedException.ThrowIf(!lease.CanWrite,this);
        File.Delete(FilePath);
    }

    public void Dispose() => lease.Dispose();
}
