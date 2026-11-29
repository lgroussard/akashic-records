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

    // In a slot, a catalogue file that is not on disk is on the hub only (SlotObjects): read into memory from there.
    public static Stream OpenRead(string fullPath)
    {
        if (Key is { } key)
        {
            if (SlotFile.HasHeader(fullPath)) return SlotFile.OpenRead(fullPath, key);
            if (!File.Exists(fullPath) && SlotObjects.NameOf(fullPath) is not null)
                return SlotObjects.OpenRemote(fullPath) ?? throw new FileNotFoundException("Fichier indisponible pour l'instant (hub injoignable).", fullPath);
        }
        return File.OpenRead(fullPath);
    }

    public static byte[] ReadAllBytes(string fullPath)
    {
        if (Key is { } key)
        {
            if (SlotFile.HasHeader(fullPath)) return SlotFile.ReadAllBytes(fullPath, key);
            if (!File.Exists(fullPath) && SlotObjects.NameOf(fullPath) is not null)
            {
                using var s = SlotObjects.OpenRemote(fullPath) ?? throw new FileNotFoundException("Fichier indisponible pour l'instant (hub injoignable).", fullPath);
                var bytes = new byte[s.Length];
                s.ReadExactly(bytes);
                return bytes;
            }
        }
        return File.ReadAllBytes(fullPath);
    }

    /// <summary>File.Exists, plus (in a slot) the files kept on the hub only.</summary>
    public static bool Exists(string fullPath) => Key is null ? File.Exists(fullPath) : SlotObjects.Exists(fullPath);

    /// <summary>File.Copy of a stored file; in a slot the source may be on the hub only (the copy waits on disk to be sent).</summary>
    public static void Copy(string fromFull, string toFull, bool overwrite = false)
    {
        if (Key is null) File.Copy(fromFull, toFull, overwrite);
        else SlotObjects.Copy(fromFull, toFull, overwrite);
    }

    /// <summary>File.Delete of a stored file; in a slot the hub's copy goes too (at the next pass).</summary>
    public static void Delete(string fullPath)
    {
        if (Key is null) { if (File.Exists(fullPath)) File.Delete(fullPath); }
        else SlotObjects.Delete(fullPath);
    }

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
        if (Key is null || (!SlotFile.HasHeader(fullPath) && File.Exists(fullPath)))
        {
            File.Copy(fullPath, destinationPath, overwrite);
            return;
        }
        if (!overwrite && File.Exists(destinationPath)) throw new IOException($"The file '{destinationPath}' already exists.");
        using var source = OpenRead(fullPath);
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
