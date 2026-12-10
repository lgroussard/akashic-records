using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Windows;
using System.Windows.Threading;
using AkashicRecords.Infrastructure.Configuration;
using AkashicRecords.Infrastructure.Storage;

namespace AkashicRecords.App;

/// <summary>
/// Restarting the app on another data root (AppPaths). The new process gets `--restart [handle]`: with a handle, it
/// reads the slot's 32-byte master key from that inherited anonymous pipe (never on the command line, never on disk);
/// without one it starts on the default root. Either way it waits for the previous process to let go of the
/// single-instance mutex.
/// </summary>
internal static class ProfileSlotSession
{
    public const string RestartArg = "--restart";

    private static readonly TimeSpan IdleLimit = TimeSpan.FromMinutes(5);
    private static DispatcherTimer? _idleTimer;
    private static DateTime _lastActive = DateTime.UtcNow;

    /// <summary>True when this process was started by <see cref="Launch"/>.</summary>
    public static bool IsRestart(string[] args) => Array.IndexOf(args, RestartArg) >= 0;

    /// <summary>The slot handed over by the previous process, or null.</summary>
    public static ProfileSlotKey? ReadHandoff(string[] args)
    {
        var at = Array.IndexOf(args, RestartArg);
        if (at < 0 || at + 1 >= args.Length || args[at + 1].StartsWith('-')) return null;
        try
        {
            using var pipe = new AnonymousPipeClientStream(PipeDirection.In, args[at + 1]);
            var master = new byte[ProfileSlotKey.KeySize];
            pipe.ReadExactly(master);
            var key = ProfileSlotKey.FromMaster(master);
            System.Security.Cryptography.CryptographicOperations.ZeroMemory(master);
            return key;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException or EndOfStreamException)
        {
            return null;
        }
    }

    /// <summary>Selects the slot's data root and keyed engines. Called first thing in OnStartup.</summary>
    public static void Enter(ProfileSlotKey key)
    {
        AppPaths.EnterSlot(key);
        KeyedSqlite.UseKeyedProvider();
        AkashicRecords.Sync.SyncDatabase.RawKeyHex = key.DbKeyHex;
    }

    /// <summary>True when, at this entry, the slot's store was found removed from another device and this copy went
    /// (SlotSpace.CheckStoreAsync): the main window says so once, inside the slot.</summary>
    public static bool StartedAfresh { get; private set; }

    /// <summary>With <see cref="StartedAfresh"/>: there was no copy here before (a new entry), so the passphrase is one
    /// whose profile was destroyed earlier; the server will not take it again.</summary>
    public static bool PassphraseUsedBefore { get; private set; }

    /// <summary>
    /// In a slot, once the previous process is gone and before any data is opened: a store removed on the hub (the other
    /// device's « Détruire ») takes this copy with it. A few seconds at most; the hub unreachable, nothing happens.
    /// </summary>
    public static void CheckStore()
    {
        if (AppPaths.Slot is not { } slot) return;
        var settings = AkashicRecords.Sync.SyncSettings.Load(Path.Combine(AppPaths.Base, "config", "sync.json"));
        if (!settings.IsPaired) return;
        try
        {
            using var client = new AkashicRecords.Sync.CacheClient(settings.HubUrl, settings.Token, slot.CacheKeys, Environment.MachineName);
            var hadCopy = AppPaths.SlotExists(slot);
            StartedAfresh = Task.Run(() => SlotSpace.CheckStoreAsync(client)).GetAwaiter().GetResult();
            PassphraseUsedBefore = StartedAfresh && !hadCopy;
        }
        catch (Exception ex) when (ex is IOException or Microsoft.Data.Sqlite.SqliteException or UnauthorizedAccessException)
        {
            // Left as it is: the next entry asks again.
        }
    }

    /// <summary>A slot folder that « Détruire » could not delete entirely while this process had it open: tried again
    /// as the process ends.</summary>
    public static string? WipeOnExit { get; set; }

    /// <summary>Starts the next process (on the slot, or on the default root when null). The caller then exits.</summary>
    public static void Launch(ProfileSlotKey? key)
    {
        var exe = Environment.ProcessPath ?? throw new InvalidOperationException("no process path");
        var start = new ProcessStartInfo(exe) { UseShellExecute = false, WorkingDirectory = AppPaths.Base };
        start.ArgumentList.Add(RestartArg);
        if (key is null)
        {
            Process.Start(start)?.Dispose();
            return;
        }

        using var pipe = new AnonymousPipeServerStream(PipeDirection.Out, HandleInheritability.Inheritable);
        start.ArgumentList.Add(pipe.GetClientHandleAsString());
        using (Process.Start(start)) { }
        pipe.DisposeLocalCopyOfClientHandle();
        pipe.Write(key.Master);
        pipe.WaitForPipeDrain();
    }

    /// <summary>Waits (up to 30 s) for the previous process to release the single-instance mutex; true once held.</summary>
    public static bool WaitForMutex(Mutex mutex)
    {
        try { return mutex.WaitOne(TimeSpan.FromSeconds(30)); }
        catch (AbandonedMutexException) { return true; } // the previous process ended while holding it: now ours
    }

    /// <summary>In a slot: back to the default root once no window of the app has been active for 5 minutes.</summary>
    public static void StartIdleLock(Action lockNow)
    {
        if (!AppPaths.InSlot || _idleTimer is not null) return;
        _lastActive = DateTime.UtcNow;
        _idleTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(15) };
        _idleTimer.Tick += (_, _) =>
        {
            var active = Application.Current.Windows.Cast<Window>().Any(w => w.IsActive && w.WindowState != WindowState.Minimized);
            if (active) { _lastActive = DateTime.UtcNow; return; }
            if (DateTime.UtcNow - _lastActive < IdleLimit) return;
            _idleTimer.Stop();
            lockNow();
        };
        _idleTimer.Start();
    }
}
