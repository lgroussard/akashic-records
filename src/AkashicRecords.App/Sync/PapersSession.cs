using System.IO;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Interop;
using AkashicRecords.Infrastructure.Configuration;
using AkashicRecords.Sync;
using Windows.Security.Credentials.UI;

namespace AkashicRecords.App.Sync;

/// <summary>
/// The « Documents » lock on this computer. The phrase is typed once here; its derived key is then kept in
/// &lt;exe&gt;\papers\device.bin, protected by Windows for this Windows account (DPAPI), and each opening asks
/// Windows Hello (face, fingerprint or PIN). Without Windows Hello, the phrase is asked each time instead.
/// The documents themselves sit sealed in &lt;exe&gt;\papers\&lt;store&gt;\ (PapersStore): outside data\, media\ and
/// config\, so neither the backups nor the export carry them. Locked again when the view is left.
/// </summary>
internal static class PapersSession
{
    private static readonly byte[] Entropy = "akashic papers device"u8.ToArray();
    private static CacheClient? _hub;

    public static string Folder => Path.Combine(AppPaths.Base, "papers");
    private static string KeyFile => Path.Combine(Folder, "device.bin");

    /// <summary>True once the phrase was typed on this computer.</summary>
    public static bool HasDeviceKey => File.Exists(KeyFile);

    /// <summary>The open documents, or null while locked.</summary>
    public static PapersStore? Store { get; private set; }

    public static async Task<bool> HelloAvailableAsync()
    {
        try { return await UserConsentVerifier.CheckAvailabilityAsync() == UserConsentVerifierAvailability.Available; }
        catch (Exception) { return false; }
    }

    /// <summary>Windows Hello, then the key kept on this computer. Null when open, else why not.</summary>
    public static async Task<string?> UnlockWithHelloAsync(Window owner)
    {
        if (!HasDeviceKey) return "La phrase n'a pas encore été donnée sur cet ordinateur.";
        UserConsentVerificationResult result;
        try
        {
            var hwnd = new WindowInteropHelper(owner).Handle;
            result = await UserConsentVerifierInterop.RequestVerificationForWindowAsync(hwnd, "Ouvrir les documents d'Akashic");
        }
        catch (Exception)
        {
            result = await UserConsentVerifier.RequestVerificationAsync("Ouvrir les documents d'Akashic");
        }
        if (result != UserConsentVerificationResult.Verified)
            return result == UserConsentVerificationResult.Canceled ? null : "Windows Hello n'a pas confirmé : réessaie, ou utilise la phrase.";
        byte[] master;
        try { master = ProtectedData.Unprotect(await File.ReadAllBytesAsync(KeyFile), Entropy, DataProtectionScope.CurrentUser); }
        catch (CryptographicException) { return "La clé de cet ordinateur ne s'ouvre plus : redonne la phrase."; }
        Open(master);
        return null;
    }

    /// <summary>
    /// The phrase (derived off the UI thread). The first time on this computer it is kept for Windows Hello; after
    /// that it must be the same phrase. Null when open, else why not.
    /// </summary>
    public static async Task<string?> UnlockWithPhraseAsync(string phrase)
    {
        var master = await Task.Run(() => PapersKey.Derive(phrase));
        if (HasDeviceKey)
        {
            byte[] kept;
            try { kept = ProtectedData.Unprotect(await File.ReadAllBytesAsync(KeyFile), Entropy, DataProtectionScope.CurrentUser); }
            catch (CryptographicException) { kept = Array.Empty<byte>(); }
            if (kept.Length == 32 && !CryptographicOperations.FixedTimeEquals(kept, master))
            {
                CryptographicOperations.ZeroMemory(master);
                return "Ce n'est pas la phrase des documents de cet ordinateur.";
            }
            if (kept.Length != 32) await KeepAsync(master); // an unreadable key file: the phrase replaces it
        }
        else await KeepAsync(master);
        Open(master);
        return null;
    }

    /// <summary>Whether the hub already holds documents for this phrase (asked before keeping a first phrase); it may
    /// not be able to tell (unreachable, device no longer paired).</summary>
    public static async Task<HubPresence> PhraseOnHubAsync(string phrase)
    {
        var master = await Task.Run(() => PapersKey.Derive(phrase));
        var keys = CacheKeys.FromMaster(master);
        CryptographicOperations.ZeroMemory(master);
        using var hub = NewHub(keys);
        if (hub is null) return HubPresence.Absent;
        var store = new PapersStore(Path.Combine(Folder, "probe-" + keys.StoreId), keys, () => hub);
        try { return await store.ExistsOnHubAsync(); }
        finally { try { Directory.Delete(Path.Combine(Folder, "probe-" + keys.StoreId), true); } catch (IOException) { } }
    }

    private static async Task KeepAsync(byte[] master)
    {
        Directory.CreateDirectory(Folder);
        await File.WriteAllBytesAsync(KeyFile, ProtectedData.Protect(master, Entropy, DataProtectionScope.CurrentUser));
    }

    private static void Open(byte[] master)
    {
        var keys = CacheKeys.FromMaster(master);
        CryptographicOperations.ZeroMemory(master);
        _hub?.Dispose();
        _hub = NewHub(keys);
        Store = new PapersStore(Path.Combine(Folder, keys.StoreId), keys, () => _hub);
    }

    private static CacheClient? NewHub(CacheKeys keys)
    {
        var s = SyncService.Instance.Settings;
        return s.IsPaired ? new CacheClient(s.HubUrl, s.Token, keys, s.DeviceName.Length > 0 ? s.DeviceName : Environment.MachineName) : null;
    }

    public static void Lock()
    {
        Store = null;
        _hub?.Dispose();
        _hub = null;
    }

    /// <summary>« Oublier sur cet ordinateur »: the kept key and the sealed copies here go; the hub keeps its copy.</summary>
    public static void Forget()
    {
        Lock();
        try { if (Directory.Exists(Folder)) Directory.Delete(Folder, true); } catch (IOException) { }
    }
}
