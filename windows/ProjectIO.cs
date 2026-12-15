using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;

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
        return Parse(File.ReadAllBytes(path));
    }

    public static JsonObject Parse(byte[] bytes)
    {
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
