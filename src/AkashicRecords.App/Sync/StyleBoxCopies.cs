using System.IO;
using System.Security.Cryptography;
using AkashicRecords.Infrastructure.Configuration;
using AkashicRecords.Infrastructure.Persistence;
using AkashicRecords.Infrastructure.Storage;
using AkashicRecords.Sync;

namespace AkashicRecords.App.Sync;

/// <summary>
/// While this computer is opened on a profile slot: every style file gets its box copy (AkashicRecords.Sync.StyleCopies),
/// so that a device of the slot can send jobs calling the style to the computer working blind (BlindCompute); the
/// copies of files no style uses any more go, with their records. Runs after each pass of the slot's sync, one at a
/// time; a copy is made in memory (the file read decrypted, written encrypted with its own key) and sent at once.
/// </summary>
public static class StyleBoxCopies
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    // Records already checked in this run (name + hash): not read again at every pass.
    private static readonly HashSet<string> Checked = new(StringComparer.Ordinal);
    // Files that could not be copied in this run (unreadable here): not tried again at every pass.
    private static readonly HashSet<string> Failed = new(StringComparer.Ordinal);

    /// <summary>Brings the box copies in line with the slot's styles. Never throws.</summary>
    public static async Task EnsureAsync(CacheClient hub)
    {
        if (!AppPaths.InSlot || !await Gate.WaitAsync(0)) return;
        try
        {
            var settings = SyncService.Instance.Settings;
            if (!settings.IsPaired) return;
            var paths = new StyleRepository(new SqliteConnectionFactory()).GetAll()
                .SelectMany(s => s.Layers).Select(l => l.Path).Where(p => p.Length > 0).ToHashSet(StringComparer.Ordinal);
            using var box = new CacheClient(settings.HubUrl, settings.Token, ComputeBox.Keys,
                settings.DeviceName.Length > 0 ? settings.DeviceName : Environment.MachineName);

            var have = new HashSet<string>(StringComparer.Ordinal);
            foreach (var o in (await hub.ListAsync()).Where(o => StyleCopies.IsLabel(o.Label)))
            {
                var bytes = await hub.GetAsync(o.Name);
                var record = bytes is null ? null : StyleCopies.Open(hub.Keys, o.Name, bytes);
                if (record is null) continue; // not sealed with these keys under this name: not ours to judge
                CryptographicOperations.ZeroMemory(record.Key);
                if (paths.Contains(record.Path))
                {
                    if (Checked.Contains(o.Name + o.Hash) || await box.HeadAsync(record.Box) is not null)
                    {
                        Checked.Add(o.Name + o.Hash);
                        have.Add(record.Path);
                        continue;
                    }
                }
                // Its style is gone (or its copy was lost): the copy and the record go; a lost copy is made again below.
                await box.DeleteAsync(record.Box);
                await hub.DeleteAsync(o.Name);
            }

            foreach (var path in paths.Where(p => !have.Contains(p) && !Failed.Contains(p)))
            {
                try { await CopyAsync(hub, box, path); }
                catch (HubException) { throw; }
                catch (Exception) { Failed.Add(path); }
            }
        }
        catch (HubException) { /* hub away: the next pass */ }
        catch (Exception) { /* never let this break the slot's sync */ }
        finally { Gate.Release(); }
    }

    // The box copy of one stored style file, then its record in the slot's store (the copy first: a record never
    // names a copy that is not there).
    private static async Task CopyAsync(CacheClient hub, CacheClient box, string path)
    {
        var key = RandomNumberGenerator.GetBytes(32);
        try
        {
            byte[] sealedBytes;
            long size;
            await using (var plain = MediaStorage.OpenRead(path))
            {
                size = plain.Length;
                using var output = new MemoryStream((int)Math.Min(int.MaxValue, size + SlotFile.HeaderSize + SlotFile.TagSize * (size / SlotFile.DefaultChunkSize + 1)));
                await Task.Run(() => SlotFile.Encrypt(plain, size, output, key));
                sealedBytes = output.ToArray();
            }
            var name = ComputeBox.NewJobName();
            using (var content = new MemoryStream(sealedBytes, writable: false))
                await box.PutAsync(name, content, sealedBytes.Length, CacheClient.Sha256(sealedBytes), StyleCopies.BoxLabel);
            await hub.PutAsync(StyleCopies.NameOf(hub.Keys, path), StyleCopies.Seal(hub.Keys, new StyleCopies.Record(path, name, key, size)), StyleCopies.LabelPrefix);
        }
        finally { CryptographicOperations.ZeroMemory(key); }
    }
}
