using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace AkashicRecords.Sync;

/// <summary>
/// The styles of a keyed data root, usable by the computer that works blind (ComputeBox). Each style file gets a
/// "box copy": its bytes in the SlotFile format under a key of its own (random, 32 bytes), left in the box under a
/// random name. That key is kept only in the data root's own store, in a record next to the file, so the blind
/// computer cannot open a copy by itself: a device of the data root that sends a job calling the style puts the
/// copy's name and key in the job (locked for that computer), the computer uses the copy for that job only.
/// The copies are made, and removed with their style, by a computer opened on the data root (it reads the files).
/// </summary>
/// <remarks>
/// Wire (identical on the phone, slot/SlotJobs.kt StyleCopies):
/// <code>
/// record (data root's store)  name  = keys.Keyed("style\n" + the file's stored relative path, as in the Style row)
///                             label = "style/"
///                             bytes = UTF-8 of keys.Seal(UTF-8 JSON {"path","box","key": base64, "size"}, aad = "style\n" + name)
/// copy (box)                  name  = 64 random lowercase hex ("box"), label "style"
///                             bytes = SlotFile of the style file with "key"
/// job JSON (ComputeBox)       "styles": [{"box","key": base64,"strength"}], the prompt already rewritten by the
///                             device (each style's name replaced by its trigger, its words added at the end)
/// </code>
/// </remarks>
public static class StyleCopies
{
    public const string LabelPrefix = "style/";
    public const string BoxLabel = "style";

    public sealed record Record(string Path, string Box, byte[] Key, long Size);

    public static bool IsLabel(string? label) => label is not null && label.StartsWith(LabelPrefix, StringComparison.Ordinal);

    public static string NameOf(CacheKeys keys, string path) => keys.Keyed("style\n" + path);

    public static byte[] Seal(CacheKeys keys, Record record)
    {
        var plain = Encoding.UTF8.GetBytes(new JsonObject
        {
            ["path"] = record.Path,
            ["box"] = record.Box,
            ["key"] = Convert.ToBase64String(record.Key),
            ["size"] = record.Size,
        }.ToJsonString());
        try { return Encoding.UTF8.GetBytes(keys.Seal(plain, "style\n" + NameOf(keys, record.Path))); }
        finally { CryptographicOperations.ZeroMemory(plain); }
    }

    /// <summary>The record stored under `name`, or null when it was not sealed with these keys under this name.</summary>
    public static Record? Open(CacheKeys keys, string name, byte[] bytes)
    {
        byte[] plain;
        try { plain = keys.Open(Encoding.UTF8.GetString(bytes), "style\n" + name); }
        catch (Exception ex) when (ex is CryptographicException or FormatException) { return null; }
        try
        {
            if (JsonNode.Parse(Encoding.UTF8.GetString(plain)) is not JsonObject o) return null;
            var path = (string?)o["path"];
            var box = (string?)o["box"];
            var key = (string?)o["key"];
            if (path is null || !ComputeBox.IsName(box) || key is null || NameOf(keys, path) != name) return null;
            var k = Convert.FromBase64String(key);
            return k.Length == 32 ? new Record(path, box!, k, (long?)o["size"] ?? 0) : null;
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or FormatException or InvalidOperationException) { return null; }
        finally { CryptographicOperations.ZeroMemory(plain); }
    }
}
