using System.Globalization;
using System.IO;
using System.Text;

namespace EONStudio;

// Closed sample interval. The signed differences retain the cursor order.
internal sealed record Measurement(double Dt,double Dy,int Count,int Min,int Max,double Mean,double Range)
{
    public static Measurement Read(Trace t,int a,int b)
    {
        int first=Math.Min(a,b),last=Math.Max(a,b);
        if (first<0 || last>=t.X.Length || t.Y.Length!=t.X.Length) throw new InvalidDataException("测量区间无效");
        int min=first,max=first;
        double mean=0;
        for (int i=first;i<=last;i++)
        {
            double y=t.Y[i];
            if (y<t.Y[min]) min=i;
            if (y>t.Y[max]) max=i;
            mean+=(y-mean)/(i-first+1);
        }
        return new(t.X[b]-t.X[a],t.Y[b]-t.Y[a],last-first+1,min,max,mean,t.Y[max]-t.Y[min]);
    }

    public static void Save(string path,Trace t,bool periodic,int a,int b)
    {
        var m=Read(t,a,b);
        var temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            var axis=periodic ? "phase_s" : "time_s";
            var header=$"channel,unit,A_{axis},A_value,B_{axis},B_value,delta_s,delta_value,count,min_{axis},min,max_{axis},max,sample_mean,peak_to_peak";
            double[] values=[t.X[a],t.Y[a],t.X[b],t.Y[b],m.Dt,m.Dy,m.Count,t.X[m.Min],t.Y[m.Min],t.X[m.Max],t.Y[m.Max],m.Mean,m.Range];
            var row=t.Name+","+t.Unit+","+string.Join(",",values.Select(v=>v.ToString("R",CultureInfo.InvariantCulture)));
            File.WriteAllLines(temp,new[]{header,row},new UTF8Encoding(true));
            File.Move(temp,path,true);
        }
        finally { File.Delete(temp); }
    }
}

internal readonly record struct FieldScale(double Low,double High)
{
    public double Fraction(double value) => Low==High ? .5 : Math.Clamp((value-Low)/(High-Low),0,1);
}

internal sealed partial class Profiles
{
    readonly Dictionary<string,FieldScale> scales=[];

    public FieldScale Scale(string unit)
    {
        if (!scales.TryGetValue(unit,out var scale))
        {
            var blocks=data.Where(k=>k.Key.Item2==unit).Select(k=>k.Value).ToArray();
            scales[unit]=scale=new(blocks.Min(block=>block.Min()),blocks.Max(block=>block.Max()));
        }
        return scale;
    }

    public ReadOnlySpan<double> Row(Vessel v,string unit,int frame) =>
        data[(v,unit)].AsSpan(frame*v.Count,v.Count);

    public Trace Probe(Vessel v,string unit,int cell,bool practical)
    {
        if ((uint)cell>=(uint)v.Count) throw new InvalidDataException("单元索引无效");
        var block=data[(v,unit)];
        var values=new double[Times.Length];
        for (int i=0;i<values.Length;i++) values[i]=block[i*v.Count+cell];
        return Analysis.Display(new Trace($"{v.Label} cell {cell}",Times,values,unit),practical);
    }

    // On a nonuniform time axis, the last stride can be much shorter than the others.
    public static int Nearest(double[] grid,double x)
    {
        int j=Array.BinarySearch(grid,x);
        if (j>=0) return j;
        j=~j;
        if (j==0) return 0;
        if (j==grid.Length) return j-1;
        return x-grid[j-1]<=grid[j]-x ? j-1 : j;
    }
}

internal sealed record Branch(Vessel Vessel,int Column,int Lane);

// Use only native node numbers within a single 1D domain. No inferred 0D edges.
internal static class Topology
{
    public static List<Branch> Layout(Vessel[] vessels)
    {
        List<Branch> result=[];
        int offset=0;
        foreach (var domain in vessels.GroupBy(v=>v.Domain))
        {
            var pending=domain.ToList();
            Dictionary<int,int> levels=[];
            Dictionary<int,int> lanes=[];
            while (pending.Count>0)
            {
                var targets=pending.Select(v=>v.End).ToHashSet();
                var ready=pending.Where(v=>!targets.Contains(v.Start)).ToArray();
                // A loop has no topological order. Break ties in manifest order.
                if (ready.Length==0) ready=[pending[0]];
                foreach (var v in ready)
                {
                    int level=levels.GetValueOrDefault(v.Start);
                    int lane=lanes.GetValueOrDefault(level);
                    result.Add(new(v,level,offset+lane));
                    lanes[level]=lane+1;
                    levels[v.End]=Math.Max(levels.GetValueOrDefault(v.End),level+1);
                    pending.Remove(v);
                }
            }
            offset+=lanes.Values.Max()+1;
        }
        return result;
    }
}
