using System.Windows.Input;
using System.Windows.Threading;
using AkashicRecords.App.Sync;
using Microsoft.Win32;

namespace AkashicRecords.App.Views;

// Open documents lock themselves when left alone: after IdleLockAfter with no mouse or keyboard input in Akashic
// (the app's own input: typing in another program counts as away), and at once when Windows itself is locked.
// Leaving the tab already locks them (IsVisibleChanged).
public sealed partial class DocumentsView
{
    internal static readonly TimeSpan IdleLockAfter = TimeSpan.FromMinutes(5);
    private static DateTime _lastInput = DateTime.UtcNow;
    private static bool _inputHooked;
    private readonly DispatcherTimer _idleTimer = new() { Interval = TimeSpan.FromSeconds(15) };

    private void StartIdleLock()
    {
        if (!_inputHooked)
        {
            _inputHooked = true;
            InputManager.Current.PreProcessInput += (_, e) =>
            {
                if (e.StagingItem.Input is MouseEventArgs or KeyboardEventArgs or TouchEventArgs or StylusEventArgs)
                    _lastInput = DateTime.UtcNow;
            };
        }
        _idleTimer.Tick += async (_, _) =>
        {
            if (PapersSession.Store is null || !IsVisible) return;
            if (DateTime.UtcNow - _lastInput >= IdleLockAfter) await LockForAsync("après 5 minutes sans activité");
        };
        // A static event holds whoever subscribes: on while the view is in the window only.
        Loaded += (_, _) => { _idleTimer.Start(); SystemEvents.SessionSwitch -= OnSessionSwitch; SystemEvents.SessionSwitch += OnSessionSwitch; };
        Unloaded += (_, _) => { _idleTimer.Stop(); SystemEvents.SessionSwitch -= OnSessionSwitch; };
    }

    private void OnSessionSwitch(object? sender, SessionSwitchEventArgs e)
    {
        if (e.Reason is SessionSwitchReason.SessionLock or SessionSwitchReason.ConsoleDisconnect or SessionSwitchReason.RemoteDisconnect)
            Dispatcher.InvokeAsync(async () => { if (PapersSession.Store is not null) await LockForAsync("quand Windows a été verrouillé"); });
    }

    private async Task LockForAsync(string why)
    {
        PapersSession.Lock();
        _selected = null;
        _lockedWhy = $"Verrouillé {why}.";
        if (IsVisible) await ShowLockedAsync();
    }

    // Shown once on the locked screen after an automatic lock.
    private string? _lockedWhy;
}
