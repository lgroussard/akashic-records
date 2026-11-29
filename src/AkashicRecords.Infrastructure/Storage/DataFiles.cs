using System.Text;
using AkashicRecords.Infrastructure.Configuration;

namespace AkashicRecords.Infrastructure.Storage;

/// <summary>
/// Reads and writes of data files by full path. Default mode: plain System.IO, exactly as before. In a profile slot
/// every write is in the SlotFile format (decrypted bytes stay in memory), and a read decrypts any file that is in
/// that format (a file picked outside the app, e.g. in a file dialog, is read as it is).
/// </summary>
public static class DataFiles
{
    private static byte[]? Key => AppPaths.Slot?.FileKey;

    public static Stream OpenRead(string fullPath) =>
        Key is { } key && SlotFile.HasHeader(fullPath) ? SlotFile.OpenRead(fullPath, key) : File.OpenRead(fullPath);

    public static byte[] ReadAllBytes(string fullPath) =>
        Key is { } key && SlotFile.HasHeader(fullPath) ? SlotFile.ReadAllBytes(fullPath, key) : File.ReadAllBytes(fullPath);

    public static string ReadAllText(string fullPath) =>
        Key is null ? File.ReadAllText(fullPath) : Decode(ReadAllBytes(fullPath));

    public static void WriteAllBytes(string fullPath, byte[] bytes)
    {
        if (Key is { } key) SlotFile.WriteAllBytes(fullPath, bytes, key);
        else File.WriteAllBytes(fullPath, bytes);
    }

    public static void WriteAllText(string fullPath, string text)
    {
        if (Key is { } key) SlotFile.WriteAllBytes(fullPath, Encoding.UTF8.GetBytes(text), key);
        else File.WriteAllText(fullPath, text);
    }

    /// <summary>A stream to write a new file; in a slot the content is buffered in memory and stored on Dispose.</summary>
    public static Stream Create(string fullPath) => Key is { } key ? new KeyedWriteStream(fullPath, key) : File.Create(fullPath);

    /// <summary>Brings a file from outside (a file the user picked) into the data root.</summary>
    public static void CopyIn(string sourcePath, string destinationFullPath, bool overwrite = false)
    {
        if (Key is not { } key)
        {
            File.Copy(sourcePath, destinationFullPath, overwrite);
            return;
        }
        if (!overwrite && File.Exists(destinationFullPath)) throw new IOException($"The file '{destinationFullPath}' already exists.");
        using var source = File.OpenRead(sourcePath);
        using var destination = new FileStream(destinationFullPath, FileMode.Create, FileAccess.Write);
        SlotFile.Encrypt(source, source.Length, destination, key);
    }

    /// <summary>Writes a readable copy of a data file where the user chose (an explicit "save as").</summary>
    public static void CopyOut(string fullPath, string destinationPath, bool overwrite = true)
    {
        if (Key is not { } key || !SlotFile.HasHeader(fullPath))
        {
            File.Copy(fullPath, destinationPath, overwrite);
            return;
        }
        if (!overwrite && File.Exists(destinationPath)) throw new IOException($"The file '{destinationPath}' already exists.");
        using var source = SlotFile.OpenRead(fullPath, key);
        using var destination = new FileStream(destinationPath, FileMode.Create, FileAccess.Write);
        source.CopyTo(destination);
    }

    // As File.ReadAllText: a byte-order mark, when present, says the encoding.
    private static string Decode(byte[] bytes)
    {
        using var reader = new StreamReader(new MemoryStream(bytes), Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }

    private sealed class KeyedWriteStream(string path, byte[] key) : MemoryStream
    {
        private bool _stored;

        protected override void Dispose(bool disposing)
        {
            if (disposing && !_stored)
            {
                _stored = true;
                SlotFile.WriteAllBytes(path, GetBuffer().AsSpan(0, (int)Length), key);
                System.Security.Cryptography.CryptographicOperations.ZeroMemory(GetBuffer());
            }
            base.Dispose(disposing);
        }
    }
}
