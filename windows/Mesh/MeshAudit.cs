using System.Globalization;
using System.IO;
using EonMesh.Interop;

namespace EONStudio;

internal sealed record MeshAudit(string FileName, int Nodes, int Cells, int Materials,
    long ExteriorFaces, long Interfaces, double Volume, double MinMeanRatio, long WorstElement)
{
    // EONMesh exports a single Gmsh 2.2 ASCII node/element block in metres.
    internal static MeshAudit Read(string file)
    {
        using var reader = File.OpenText(file);
        int line = 0;
        InvalidDataException Invalid(string why) => new($"第 {line} 行，{why}");
        string Next()
        {
            ++line;
            return reader.ReadLine()?.Trim() ?? throw Invalid("文件提前结束");
        }
        void Expect(string token)
        {
            if (Next() != token) throw Invalid($"需要 {token}");
        }
        long Integer(string text) => long.TryParse(text, NumberStyles.Integer,
            CultureInfo.InvariantCulture, out var v) ? v : throw Invalid("整数格式错误");
        int Count(int max)
        {
            long n = Integer(Next());
            if (n < 0 || n > max) throw Invalid($"记录数超出范围 0–{max}");
            return (int)n;
        }
        string[] Row() => Next().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        Expect("$MeshFormat");
        Expect("2.2 0 8");
        Expect("$EndMeshFormat");
        var block = Next();
        if (block == "$PhysicalNames")
        {
            int names = Count(100000);
            for (int i = 0; i < names; i++) Next();
            Expect("$EndPhysicalNames");
            block = Next();
        }
        if (block != "$Nodes") throw Invalid("缺少节点表");
        int n = Count(2000000);
        var xyz = new double[3*n];
        var index = new Dictionary<long,int>();
        for (int i = 0; i < n; ++i)
        {
            var row = Row();
            if (row.Length != 4 || Integer(row[0]) <= 0 || !index.TryAdd(Integer(row[0]),i))
                throw Invalid("节点编号重复或格式错误");
            for (int j = 0; j < 3; ++j)
                if (!double.TryParse(row[1+j],NumberStyles.Float,CultureInfo.InvariantCulture,out xyz[3*i+j])
                    || !double.IsFinite(xyz[3*i+j])) throw Invalid("坐标无效");
        }
        Expect("$EndNodes");
        Expect("$Elements");
        int elements = Count(5000000);
        var ids = new HashSet<long>();
        var cells = new List<long>();
        var labels = new List<long>();
        var source = new List<long>();
        for (int i = 0; i < elements; i++)
        {
            var row = Row();
            if (row.Length < 4) throw Invalid("单元记录不完整");
            long id = Integer(row[0]), kind = Integer(row[1]), tags = Integer(row[2]);
            if (id <= 0 || !ids.Add(id)) throw Invalid("单元编号无效或重复");
            int width = kind switch { 2 => 3, 4 => 4, _ => throw Invalid("只支持 Tri3 和 Tet4") };
            if (tags < 1 || tags != row.Length-3-width || Integer(row[3]) <= 0)
                throw Invalid("需要正的物理标签和完整连通表");
            for (int j = 4; j < row.Length-width; ++j) Integer(row[j]);
            for (int j = row.Length-width; j < row.Length; ++j)
            {
                if (!index.TryGetValue(Integer(row[j]),out int node)) throw Invalid("节点不存在");
                if (kind == 4) cells.Add(node);
            }
            if (kind == 4) { labels.Add(Integer(row[3])); source.Add(id); }
        }
        Expect("$EndElements");
        while (reader.ReadLine() is string tail)
            if (!string.IsNullOrWhiteSpace(tail)) throw Invalid("存在额外数据段");
        if (source.Count == 0) throw Invalid("没有四面体");
        var q = Tet4Audit.Analyze(xyz,cells.ToArray(),labels.ToArray());
        return new(Path.GetFileName(file),n,source.Count,labels.Distinct().Count(),
            q.ExteriorFaces,q.InterfaceFaces,q.Volume,q.MinMeanRatio,source[checked((int)q.WorstCell)]);
    }
}
