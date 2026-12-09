using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using AkashicRecords.Infrastructure.Configuration;
using AkashicRecords.Sync;

namespace AkashicRecords.App;

// The hub's nightly copy to the external disk (GUIDE-REPRISE.md §7, risk 15): no good copy for more than 2 days, or
// never one, and a card like the calendar toasts says so, once a day. A problem found by the monthly check of that disk
// (backup-check.sh) gets the same card, once per check. Asked of the hub's GET /server/backup a minute
// after start, then every hour until today's check is done (hub unreachable: tried again the next hour). A hub from
// before the route: nothing, quietly. Not from a profile slot (nothing pops up from there on the desktop).
public partial class MainWindow
{
    private DispatcherTimer? _backupTimer;
    private CalendarToast? _backupToast;

    private void BootstrapBackupWatch()
    {
        if (_screenshotMode || AppPaths.InSlot) return;
        _backupTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
        _backupTimer.Tick += async (_, _) =>
        {
            _backupTimer.Interval = TimeSpan.FromHours(1);
            await CheckServerBackupAsync();
        };
        _backupTimer.Start();
    }

    private bool _checkingBackup;

    private async Task CheckServerBackupAsync()
    {
        if (_checkingBackup || AppPaths.InSlot) return;
        if (_config.ServerBackupCheckDate?.Date == DateTime.Today) return;
        var s = Sync.SyncService.Instance.Settings;
        if (!s.IsPaired) return;
        _checkingBackup = true;
        try
        {
            HubBackupStatus? b;
            using (var hub = new HubClient(s.HubUrl, s.Token)) b = await hub.ServerBackupAsync();
            _config.ServerBackupCheckDate = DateTime.Today; // done for today, said or not (an older hub stays quiet)
            _configService.Save(_config);
            if (b is null) return;
            if (BackupAlert.Warning(b) is { } warning) ShowBackupToast(warning);
            // What the monthly disk check found: once per check (it stays on the Serveur screen until the next one).
            else if (BackupAlert.CheckWarning(b) is { } checkWarning && _config.ServerBackupCheckShown != b.CheckAt + checkWarning)
            {
                _config.ServerBackupCheckShown = b.CheckAt + checkWarning;
                _configService.Save(_config);
                ShowBackupToast(checkWarning);
            }
            // The server's own disk (its daily health reading): once per warning (a problem kept a week reads the same).
            else if (BackupAlert.HealthWarning(b) is { } healthWarning && _config.ServerDiskHealthShown != healthWarning)
            {
                _config.ServerDiskHealthShown = healthWarning;
                _configService.Save(_config);
                ShowBackupToast(healthWarning);
            }
        }
        catch (Exception)
        {
            // Hub out of reach: the next hour tries again.
        }
        finally { _checkingBackup = false; }
    }

    private void ShowBackupToast(string warning)
    {
        _backupToast ??= new CalendarToast(_config) { Title = "Serveur" };
        _backupToast.ItemClicked -= OnBackupToastClicked;
        _backupToast.ItemClicked += OnBackupToastClicked;
        _backupToast.SetItems("Serveur", BackupToastLines(warning));
        if (!_backupToast.IsVisible) _backupToast.Show();
        _backupToast.UpdateLayout();
        // Bottom-right like the calendar card, above it when both are up.
        var above = _calendarToast is { IsVisible: true } c ? c.ActualHeight + 12 : 0;
        _backupToast.Left = SystemParameters.PrimaryScreenWidth - _backupToast.ActualWidth - 24;
        _backupToast.Top = SystemParameters.PrimaryScreenHeight - _backupToast.ActualHeight - 360 - above;
    }

    /// <summary>The card's one line (also used by the --screenshot BackupToast capture).</summary>
    internal static CalendarToast.ToastLine[] BackupToastLines(string warning) =>
    [
        new(Color.FromRgb(0xF8, 0x71, 0x71), "", warning, "Clique pour ouvrir l'écran Serveur", "server-backup"),
    ];

    private void OnBackupToastClicked(string _)
    {
        if (!IsVisible) ToggleVisibility();
        ShowServer();
    }
}
