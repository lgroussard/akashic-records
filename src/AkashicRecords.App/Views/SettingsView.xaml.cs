using System.Threading.Tasks;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using AkashicRecords.Infrastructure.Configuration;
using AkashicRecords.Infrastructure.Storage;
using AkashicRecords.Infrastructure.Web;

namespace AkashicRecords.App.Views;

public partial class SettingsView : Window
{
    private readonly AppConfig _config;
    private readonly ConfigService _configService;

    // Set only via ForceClose() when the app is genuinely exiting; otherwise closing hides the window.
    private bool _isExiting;

    public event Action<bool>? MusicSaveWidgetToggled;

    /// <summary>A restart on another data root was asked for: the slot's keys, or null for the default root.</summary>
    public event Action<ProfileSlotKey?>? ProfileSlotRequested;

    private readonly ModuleToggleDebounce _toggleDebounce = new();
    private Grid? _keyEntry;
    private ProfileSlotKey? _pendingKey;

    // --- Profile slot key entry (see AppPaths, ProfileSlotKey) --------------------------------

    private void OnModuleToggleBurst()
    {
        if (AppPaths.InSlot)
        {
            ProfileSlotRequested?.Invoke(null);
            return;
        }
        if (_keyEntry is not null) return;

        var box = new PasswordBox { BorderThickness = new Thickness(1), Padding = new Thickness(8, 6, 8, 6) };
        box.SetResourceReference(BackgroundProperty, "SetFieldBg");
        box.SetResourceReference(ForegroundProperty, "SetText");
        box.SetResourceReference(BorderBrushProperty, "SetFieldLine");
        var hint = new TextBlock
        {
            Text = "…",
            Margin = new Thickness(10, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
        };
        hint.SetResourceReference(TextBlock.ForegroundProperty, "SetHint");
        box.PasswordChanged += (_, _) => hint.Visibility = box.Password.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        box.KeyDown += async (_, e) =>
        {
            if (e.Key == System.Windows.Input.Key.Escape) { CloseKeyEntry(); e.Handled = true; }
            else if (e.Key == System.Windows.Input.Key.Enter) { e.Handled = true; await SubmitKeyAsync(box, hint); }
        };
        _keyEntry = new Grid { Width = 220, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 6, 0, 0) };
        _keyEntry.Children.Add(box);
        _keyEntry.Children.Add(hint);
        ModulesPanel.Children.Add(_keyEntry);
        box.Focus();
    }

    private async Task SubmitKeyAsync(PasswordBox box, TextBlock hint)
    {
        var text = box.Password;
        box.Clear();
        if (text.Length == 0)
        {
            CloseKeyEntry();
            return;
        }
        box.IsEnabled = false;
        var key = await Task.Run(() => ProfileSlotKey.Derive(text));
        if (_keyEntry is null) return; // closed meanwhile
        box.IsEnabled = true;

        if (_pendingKey is null)
        {
            if (AppPaths.SlotExists(key))
            {
                CloseKeyEntry();
                ProfileSlotRequested?.Invoke(key);
                return;
            }
            // Unknown: asked once more, the same twice makes a new one.
            _pendingKey = key;
            hint.Text = "↻";
            box.Focus();
            return;
        }

        var same = System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(_pendingKey.Master, key.Master);
        CloseKeyEntry();
        if (same) ProfileSlotRequested?.Invoke(key);
    }

    private void CloseKeyEntry()
    {
        _pendingKey = null;
        if (_keyEntry is null) return;
        ModulesPanel.Children.Remove(_keyEntry);
        _keyEntry = null;
    }

    public SettingsView(AppConfig config, ConfigService configService)
    {
        InitializeComponent();
        _config = config;
        _configService = configService;
        // Nouveau: the panel's keys (Window.Resources, classic values) take the Organisation tokens, light or dark.
        _styler = new Themes.SectionStyler(StyleRoot, Themes.RedesignTheme.Section.Organisation, config,
            ("SetPanelBg", "Rd.Page"), ("SetPanelLine", "Rd.Line"), ("SetHeading", "Rd.Ink"), ("SetSection", "Rd.AccentText"),
            ("SetHelp", "Rd.InkMuted"), ("SetText", "Rd.Ink"), ("SetBody", "Rd.InkSoft"), ("SetFieldBg", "Rd.Field"),
            ("SetFieldLine", "Rd.FieldLine"), ("SetStatus", "Rd.AccentText"), ("SetClose", "Rd.InkMuted"),
            ("SetWarn", "Rd.Org.Danger"), ("SetOk", "Rd.AccentText"), ("SetError", "Rd.Org.Danger"),
            ("SetPending", "Rd.InkSoft"), ("SetHint", "Rd.InkFaint"));
        ApplyAppStyle();
        Themes.RedesignTheme.SystemThemeChanged += ApplyAppStyle;

        // Pre-fill with whatever is already saved, so reopening settings doesn't wipe the fields.
        TmdbKeyInput.Text = _config.TmdbApiKey ?? string.Empty;
        PinterestKeyInput.Text = _config.PinterestToken ?? string.Empty;
        MusicSaveWidgetInput.IsChecked = _config.ShowMusicSaveWidget;
        ArtistFidelityInput.Value = _config.MusicArtistFidelity ?? AkashicRecords.Domain.MusicPicker.DefaultFidelity;
        ArtistFidelityText.Text = FidelityLabel((int)ArtistFidelityInput.Value);
        RenderBlockedArtists();
        _initialising = true;
        // Through RedesignTheme so a capture's forced style/theme shows checked (same as the config otherwise).
        if (!Themes.RedesignTheme.IsNew(_config)) AppStyleClassicInput.IsChecked = true;
        else AppStyleNewInput.IsChecked = true;
        if (Themes.WidgetStyler.IsNewFor(_config)) WidgetStyleNewInput.IsChecked = true;
        else WidgetStyleClassicInput.IsChecked = true;
        ((App.ThemeOverride ?? _config.AppTheme) switch
        {
            AppConfig.LightAppTheme => AppThemeLightInput,
            AppConfig.DarkAppTheme => AppThemeDarkInput,
            _ => AppThemeSystemInput,
        }).IsChecked = true;
        _initialising = false;
        _toggleDebounce.Burst += OnModuleToggleBurst;
        IsVisibleChanged += (_, _) => { if (!IsVisible) CloseKeyEntry(); };
        IsVisibleChanged += (_, _) => { if (IsVisible) RefreshLookBlock(); };
        RefreshLookBlock();
        BuildModulesPanel();

        // A profile slot is not synchronised (yet): no pairing there.
        if (AppPaths.InSlot)
        {
            SyncBlock.Visibility = Visibility.Collapsed;
            SlotBlock.Visibility = Visibility.Visible;
            Sync.SyncService.Instance.StateChanged += RefreshSlotSync;
            RefreshSlotSync();
            return;
        }
        SyncHubInput.Text = Sync.SyncService.Instance.Settings.HubUrl;
        SyncHubInput.TextChanged += (_, _) => RefreshPairLabel();
        SyncCodeInput.TextChanged += (_, _) => RefreshPairLabel();
        Sync.SyncService.Instance.StateChanged += RefreshSyncStatus;
        RefreshSyncStatus();
        _ = LoadTakeListAsync();
    }

    // « Corbeille Akashic »: the deleted items, kept 30 days (the slot's own bin in a slot).
    private void AkashicBinButton_OnClick(object sender, RoutedEventArgs e) => AkashicBinWindow.Open(Window.GetWindow(this));

    // « Espace » (slot only): sizes, deletions, cache; « Détruire » ends the slot, back to the default root.
    private void SlotSpaceButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (!AppPaths.InSlot) return;
        if (SlotSpaceWindow.Open(this)) ProfileSlotRequested?.Invoke(null);
    }

    // « Styles » (slot only): add-on files of the Qwen engine called by a name in the edit sentence.
    private void SlotStylesButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (!AppPaths.InSlot) return;
        StylesWindow.Open(this);
    }

    // --- Synchronisation with the hub (see Sync.SyncService) -----------------------------------

    private void RefreshSyncStatus()
    {
        var sync = Sync.SyncService.Instance;
        SyncStatusText.Text = sync.StatusText;
        SyncStatusText.SetResourceReference(TextBlock.ForegroundProperty, sync.LastError is null ? "SetBody" : "SetWarn");
        var paired = sync.Settings.IsPaired;
        RefreshPairLabel();
        SyncNowButton.Visibility = paired ? Visibility.Visible : Visibility.Collapsed;
        SyncUnpairButton.Visibility = paired ? Visibility.Visible : Visibility.Collapsed;
        SyncResetButton.Visibility = paired ? Visibility.Visible : Visibility.Collapsed;
        SyncNameRow.Visibility = paired ? Visibility.Visible : Visibility.Collapsed;
        if (paired && !SyncNameInput.IsKeyboardFocused) SyncNameInput.Text = sync.Settings.DeviceName;
        RefreshSetAside(SyncAsidePanel);
    }

    // In a profile slot: its own sync's state (errors included: they were shown nowhere) and its cards.
    private void RefreshSlotSync()
    {
        var sync = Sync.SyncService.Instance;
        if (!sync.Settings.IsPaired)
        {
            SlotSyncText.Text = "Ce PC n'est relié à aucun serveur : ce profil reste sur cet ordinateur.";
            SlotAsidePanel.Children.Clear();
            return;
        }
        if (sync.SlotHubGone)
        {
            SlotSyncText.Text = "Le serveur ne garde plus ce profil : il vit sur cet ordinateur seulement.";
            SlotAsidePanel.Children.Clear();
            return;
        }
        var last = sync.LastSuccess is { } at ? $"Dernière synchro de ce profil : {(global::AkashicRecords.Sync.SyncNotices.Relative(at, DateTime.Now))}." : "Ce profil n'a pas encore synchronisé.";
        SlotSyncText.Text = sync.LastError switch
        {
            null => last,
            _ when sync.Offline => $"Hors ligne : le serveur ne répond pas, la synchro de ce profil reprendra seule. {last}",
            var error => $"Synchro de ce profil arrêtée : {error} {last}",
        };
        SlotSyncText.SetResourceReference(TextBlock.ForegroundProperty, sync.LastError is null || sync.Offline ? "SetBody" : "SetWarn");
        RefreshSetAside(SlotAsidePanel);
    }

    /// <summary>The app must start again (settings taken from another PC wait for the next start).</summary>
    public event Action? RestartRequested;

    // « Reprendre les réglages d'un autre PC »: one button per older PC whose settings the server keeps. Hidden when
    // there is none (or the server cannot say). True when there is at least one.
    private async Task<bool> LoadTakeListAsync()
    {
        var others = await Sync.SyncService.Instance.OtherSettingsAsync();
        SyncTakeList.Children.Clear();
        foreach (var other in others)
        {
            var when = DateTime.TryParse(other.SavedAt, System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out var at)
                ? at.ToLocalTime().ToString("d MMMM yyyy", System.Globalization.CultureInfo.GetCultureInfo("fr-FR")) : other.SavedAt;
            var button = Mini($"{other.Name}  ·  {when}", () => _ = TakeSettingsAsync(other, when));
            button.Margin = new Thickness(0, 0, 8, 6);
            button.ToolTip = other.Revoked ? "Ce PC n'est plus relié au serveur ; ses derniers réglages sont gardés." : "Ce PC est encore relié au serveur.";
            SyncTakeList.Children.Add(button);
        }
        SyncTakeRow.Visibility = others.Count > 0 && Sync.SyncService.Instance.Settings.IsPaired ? Visibility.Visible : Visibility.Collapsed;
        return others.Count > 0;
    }

    private async Task TakeSettingsAsync(AkashicRecords.Sync.HubSavedSettings other, string when)
    {
        var sure = MessageBox.Show(Window.GetWindow(this),
            $"Reprendre les réglages de « {other.Name} » (gardés le {when}) ?\n\nCeux de ce PC sont remplacés : modules, apparence, widgets, rappels, téléchargements et clés. Akashic redémarre pour les prendre.",
            "Reprendre les réglages", MessageBoxButton.OKCancel, MessageBoxImage.Question);
        if (sure != MessageBoxResult.OK) return;
        var problem = await Sync.SyncService.Instance.TakeSettingsAsync(other.DeviceId);
        if (problem is not null) { SyncTakeHelp.Text = problem; return; }
        RestartRequested?.Invoke();
    }

    private async void SyncNameButton_OnClick(object sender, RoutedEventArgs e)
    {
        SyncNameButton.IsEnabled = false;
        try
        {
            var problem = await Sync.SyncService.Instance.RenameAsync(SyncNameInput.Text);
            SyncNameHelp.Text = problem ?? "Nom enregistré : les autres appareils l'affichent à côté de ce que celui-ci a écrit.";
        }
        finally { SyncNameButton.IsEnabled = true; }
    }

    private TextBlock Line(string text, string brush, double size = 12)
    {
        var block = new TextBlock { Text = text, FontSize = size, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 4) };
        block.SetResourceReference(TextBlock.ForegroundProperty, brush);
        return block;
    }

    private Button Mini(string text, Action onClick)
    {
        var button = new Button { Content = text, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 8, 0) };
        button.SetResourceReference(StyleProperty, "MiniButtonStyle");
        button.Click += (_, _) => onClick();
        return button;
    }

    private TextBox Version(string? text) => new()
    {
        Text = text ?? string.Empty, IsReadOnly = true, TextWrapping = TextWrapping.Wrap, AcceptsReturn = true,
        MaxHeight = 110, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Margin = new Thickness(0, 2, 0, 4),
        FontSize = 12, Style = (Style)FindResource("SetField"),
    };

    private static StackPanel Buttons(params Button[] buttons)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 0) };
        foreach (var b in buttons) row.Children.Add(b);
        return row;
    }

    // What the sync wants read, in plain words: the « wait before sending » question, the rows this computer refused,
    // then the notices (conflicts side by side, items kept by edit-beats-delete, changes that went with their parent).
    private void RefreshSetAside(StackPanel panel)
    {
        var sync = Sync.SyncService.Instance;
        panel.Children.Clear();
        if (sync.BrakeDeletes > 0)
        {
            // The delete brake: many rows gone at once looks like a replaced database. The way out when they were deleted on purpose.
            var card = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
            // In a profile there is no « Réinitialiser la synchro »: only the way out for deletions made on purpose (« Espace »).
            card.Children.Add(Line(AppPaths.InSlot
                ? $"{sync.BrakeDeletes} éléments de ce profil ont disparu d'un coup de cet ordinateur : rien n'a été envoyé, au cas où ce serait une erreur. " +
                  "Si tu les as supprimés exprès, envoie ces suppressions."
                : $"{sync.BrakeDeletes} éléments ont disparu d'un coup de cet ordinateur : rien n'a été envoyé, au cas où ce serait une erreur. " +
                  "Si tu les as supprimés exprès, envoie ces suppressions ; sinon « Réinitialiser la synchro » les fait revenir du serveur.", "SetWarn"));
            card.Children.Add(Buttons(Mini("C'était voulu : envoyer ces suppressions", () => _ = sync.SendDeletesAnyway())));
            panel.Children.Add(card);
        }
        if (sync.PushHold is { } hold)
        {
            var card = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
            card.Children.Add(Line($"Cet ordinateur n'a pas synchronisé depuis {hold.Days} jours ; {(hold.Changes == 1 ? "1 de ses changements touche" : $"{hold.Changes} de ses changements touchent")} " +
                "des éléments modifiés depuis sur un autre appareil. Ce qui est arrivé est déjà là ; ses changements à lui n'ont pas encore été envoyés.", "SetWarn"));
            card.Children.Add(Buttons(
                Mini("Envoyer quand même", () => _ = sync.SendAnyway()),
                Mini("Voir", () => (panel.Children.Count > 1 ? panel.Children[1] as FrameworkElement : panel)?.BringIntoView())));
            panel.Children.Add(card);
        }
        foreach (var (failure, text) in sync.Failures().Take(20))
        {
            var card = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
            card.Children.Add(Line(text, "SetWarn"));
            var id = failure.Id;
            card.Children.Add(Buttons(Mini("Réessayer", () => _ = sync.RunAsync()), Mini("Ne pas appliquer", () => sync.DropFailure(id))));
            panel.Children.Add(card);
        }
        foreach (var n in sync.Notices().Take(30))
        {
            var card = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
            var what = global::AkashicRecords.Sync.SyncNotices.What(n.EntityType, n.Label);
            var field = global::AkashicRecords.Sync.SyncNotices.FieldName(n.Field);
            var id = n.Id;
            var dismiss = Mini("Lu, effacer", () => sync.DismissNotice(id));
            switch (n.Kind)
            {
                case "revived":
                    card.Children.Add(Line(global::AkashicRecords.Sync.SyncNotices.RevivedLine(n, sync.NameOf), "SetBody"));
                    card.Children.Add(Buttons(dismiss));
                    break;
                case "lost":
                    card.Children.Add(Line($"{what}, {field} : écrit sur {sync.NameOf(n.LostDevice)} avant que l'élément soit supprimé sur un autre appareil. " +
                        $"Le texte est gardé ici pour toi ({n.CreatedAt}).", "SetWarn"));
                    card.Children.Add(Version(global::AkashicRecords.Sync.SyncNotices.Shown(n.LostValue)));
                    card.Children.Add(Buttons(dismiss));
                    break;
                default:
                {
                    card.Children.Add(Line($"{what}, {field} : modifié sur deux appareils ({(global::AkashicRecords.Sync.SyncNotices.When(n.CreatedAt))}).", "SetWarn"));
                    // Both versions side by side: the one the item holds, the one set aside.
                    var grid = new Grid();
                    grid.ColumnDefinitions.Add(new ColumnDefinition());
                    grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
                    grid.ColumnDefinitions.Add(new ColumnDefinition());
                    var kept = new StackPanel();
                    kept.Children.Add(Line($"Gardée — {(n.KeptDevice.Length == 0 ? "l'autre appareil" : sync.NameOf(n.KeptDevice))}", "SetHelp"));
                    kept.Children.Add(Version(global::AkashicRecords.Sync.SyncNotices.Shown(n.KeptValue)));
                    var lost = new StackPanel();
                    lost.Children.Add(Line($"Mise de côté — {sync.NameOf(n.LostDevice)}", "SetHelp"));
                    lost.Children.Add(Version(global::AkashicRecords.Sync.SyncNotices.Shown(n.LostValue)));
                    if (global::AkashicRecords.Sync.SyncNotices.CanUse(n))
                        lost.Children.Add(Mini("Utiliser celle-ci", () =>
                        {
                            if (!sync.UseNotice(n)) MessageBox.Show(this, "Cet élément n'est plus là : rien n'a été changé.", "Synchronisation");
                        }));
                    Grid.SetColumn(lost, 2);
                    grid.Children.Add(kept);
                    grid.Children.Add(lost);
                    card.Children.Add(grid);
                    card.Children.Add(Buttons(dismiss));
                    break;
                }
            }
            panel.Children.Add(card);
        }
        // Versions set aside before this version moved them to the notices (they move at the next sync).
        foreach (var c in sync.SetAside().Take(20))
        {
            var kind = global::AkashicRecords.Sync.AkashicCatalog.FrenchName(c.EntityType);
            var field = c.Field switch
            {
                "Text" => "texte", "Title" => "titre", "Notes" => "notes", "Ingredients" => "ingrédients",
                "Instructions" => "étapes", "Tags" => "étiquettes", "Category" => "catégorie", "Servings" => "portions", "VersionName" => "nom de la version",
                "Name" => "nom", "Description" => "description", "Content" => "contenu",
                _ => c.Field,
            };
            var label = c.Label.Length > 10 && c.Label[4] == '-' && c.Label[7] == '-' ? c.Label[..10] : c.Label; // a journal day
            // A row without a title is labelled by its type (« QuickNote »): the French name alone then.
            var what = string.IsNullOrWhiteSpace(label) || label == c.EntityType ? kind : $"{kind} « {label} »";
            var card = new StackPanel { Margin = new Thickness(0, 0, 0, 8) };
            var heading = new TextBlock
            {
                // lost_device says whose text was not kept: this device's ("cet appareil") or another one's.
                Text = c.LostDevice == "cet appareil"
                    ? $"{what}, {field} : ta version (cet appareil) n'a pas été retenue ({c.CreatedAt})"
                    : $"{what}, {field} : version d'un autre appareil non retenue ({c.CreatedAt})",
                FontSize = 12, TextWrapping = TextWrapping.Wrap,
            };
            heading.SetResourceReference(TextBlock.ForegroundProperty, "SetWarn");
            card.Children.Add(heading);
            card.Children.Add(new TextBox
            {
                Text = global::AkashicRecords.Sync.SyncNotices.Shown(c.LostValue), IsReadOnly = true, TextWrapping = TextWrapping.Wrap, AcceptsReturn = true,
                MaxHeight = 110, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Margin = new Thickness(0, 4, 0, 4),
                FontSize = 12, Style = (Style)FindResource("SetField"),
            });
            var dismiss = new Button { Content = "Lu, effacer", HorizontalAlignment = HorizontalAlignment.Left };
            dismiss.SetResourceReference(StyleProperty, "MiniButtonStyle");
            var id = c.Id;
            dismiss.Click += (_, _) => Sync.SyncService.Instance.Dismiss(id);
            card.Children.Add(dismiss);
            panel.Children.Add(card);
        }
    }

    // Paired, a different address typed and no code: the same server reached another way (home ↔ Tailscale).
    private bool IsAddressChange()
    {
        var settings = Sync.SyncService.Instance.Settings;
        var url = SyncHubInput.Text.Trim();
        return settings.IsPaired && url.Length > 0 && SyncCodeInput.Text.Trim().Length == 0
            && !string.Equals(global::AkashicRecords.Sync.SyncSettings.NormalizeUrl(url), settings.HubUrl, StringComparison.OrdinalIgnoreCase);
    }

    private void RefreshPairLabel() =>
        SyncPairButton.Content = IsAddressChange() ? "Changer d'adresse"
            : Sync.SyncService.Instance.Settings.IsPaired ? "Relier à nouveau" : "Relier";

    private async void SyncPairButton_OnClick(object sender, RoutedEventArgs e)
    {
        var url = SyncHubInput.Text.Trim();
        var code = SyncCodeInput.Text.Trim();
        if (IsAddressChange())
        {
            SyncPairButton.IsEnabled = false;
            SyncStatusText.Text = "Essai de la nouvelle adresse…";
            try
            {
                await Sync.SyncService.Instance.ChangeAddressAsync(url);
                SyncHubInput.Text = Sync.SyncService.Instance.Settings.HubUrl;
            }
            catch (Exception ex)
            {
                SyncStatusText.Text = "Adresse pas changée : " + ex.Message;
            }
            finally
            {
                SyncPairButton.IsEnabled = true;
                RefreshPairLabel();
            }
            return;
        }
        if (url.Length == 0 || code.Length == 0)
        {
            SyncStatusText.Text = "Il faut l'adresse du serveur (par exemple http://192.168.1.200:5199) et le code affiché par le serveur.";
            return;
        }

        SyncPairButton.IsEnabled = false;
        SyncStatusText.Text = "Liaison en cours…";
        try
        {
            await Sync.SyncService.Instance.PairAsync(url, code);
            SyncCodeInput.Text = string.Empty; // used up
            SyncHubInput.Text = Sync.SyncService.Instance.Settings.HubUrl;
            // A fresh install: the settings of an older PC are offered right under the pairing.
            if (await LoadTakeListAsync()) SyncTakeRow.BringIntoView();
        }
        catch (Exception ex)
        {
            SyncStatusText.Text = "Liaison impossible : " + ex.Message;
        }
        finally
        {
            SyncPairButton.IsEnabled = true;
        }
    }

    private async void SyncNowButton_OnClick(object sender, RoutedEventArgs e)
    {
        SyncNowButton.IsEnabled = false;
        SyncStatusText.Text = "Synchronisation…";
        try
        {
            await Sync.SyncService.Instance.RunAsync();
        }
        finally
        {
            SyncNowButton.IsEnabled = true;
            RefreshSyncStatus();
        }
    }

    public void ScrollToSyncForScreenshot()
    {
        SyncExpander.IsExpanded = true;
        Dispatcher.InvokeAsync(() =>
        {
            if (SyncTakeRow.Visibility == Visibility.Visible) SyncTakeRow.BringIntoView();
            else SyncUnpairButton.BringIntoView();
        }, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    /// <summary>From the header's sync line: the synchronisation block (in a slot, the profile's block) at the top.</summary>
    public void ShowSync()
    {
        var target = AppPaths.InSlot ? (FrameworkElement)SlotBlock : SyncBlock;
        Dispatcher.InvokeAsync(() =>
        {
            SyncExpander.IsExpanded = true;
            if (FindScroller(StyleRoot) is { } scroller)
            {
                var top = target.TransformToAncestor(scroller).Transform(new Point(0, 0)).Y;
                scroller.ScrollToVerticalOffset(scroller.VerticalOffset + top);
            }
            else target.BringIntoView();
        }, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private static ScrollViewer? FindScroller(DependencyObject root)
    {
        for (var i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
            if (child is ScrollViewer s) return s;
            if (FindScroller(child) is { } found) return found;
        }
        return null;
    }

    public void ScrollToStyleForScreenshot()
    {
        SyncExpander.IsExpanded = true;
        Dispatcher.InvokeAsync(() => SyncBlock.BringIntoView(), System.Windows.Threading.DispatcherPriority.Loaded);
    }

    public void ScrollToBinForScreenshot()
    {
        DataExpander.IsExpanded = true;
        Dispatcher.InvokeAsync(() => AkashicBinButton.BringIntoView(), System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private void SyncUnpairButton_OnClick(object sender, RoutedEventArgs e) => Sync.SyncService.Instance.Unpair();

    private async void SyncResetButton_OnClick(object sender, RoutedEventArgs e)
    {
        var ok = MessageBox.Show(
            "À faire si le serveur est nouveau, a été remis à zéro ou restauré depuis une ancienne sauvegarde " +
            "(la synchro dit alors « le serveur est en retard »).\n\n" +
            "Cet ordinateur relit tout ce que le serveur contient, puis lui renvoie tout ce qu'il a. " +
            "Rien n'est supprimé, ni ici ni sur le serveur : ce qui a disparu d'ici sans être encore envoyé revient du serveur. " +
            "Si un même texte a changé des deux côtés, la version écartée reste lisible ici.",
            "Réinitialiser la synchro", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes;
        if (!ok) return;
        SyncResetButton.IsEnabled = false;
        SyncStatusText.Text = "Synchronisation…";
        try { await Sync.SyncService.Instance.ResetSyncAsync(); }
        finally
        {
            SyncResetButton.IsEnabled = true;
            RefreshSyncStatus();
        }
    }

    // Raised after a module is switched on/off (already saved), so MainWindow re-lays out the header.
    public event Action? ModulesChanged;

    // One checkbox per section, its sub-tabs indented below it (greyed while the section itself is off).
    private void BuildModulesPanel()
    {
        ModulesPanel.Children.Clear();
        foreach (var section in Modules.Catalog)
        {
            var sectionBox = ModuleCheckBox(section, 0);
            ModulesPanel.Children.Add(sectionBox);
            if (section.Children.Count == 0) continue;

            var children = new WrapPanel { Margin = new Thickness(22, 0, 0, 6) };
            foreach (var child in section.Children) children.Children.Add(ModuleCheckBox(child, 14));
            children.IsEnabled = sectionBox.IsChecked == true;
            sectionBox.Checked += (_, _) => children.IsEnabled = true;
            sectionBox.Unchecked += (_, _) => children.IsEnabled = false;
            ModulesPanel.Children.Add(children);
        }
    }

    private CheckBox ModuleCheckBox(AppModule module, double rightMargin)
    {
        var box = new CheckBox
        {
            Content = module.Label,
            FontSize = 13,
            Margin = new Thickness(0, 3, rightMargin, 3),
            // The box shows this entry's own switch; a section left on with every sub-tab off is hidden all the same.
            IsChecked = !_config.DisabledModules.Contains(module.Key),
        };
        box.SetResourceReference(ForegroundProperty, "SetText");
        box.SetResourceReference(ForegroundProperty, "SetText");
        RoutedEventHandler changed = (_, _) =>
        {
            _config.SetEnabled(module.Key, box.IsChecked == true);
            _configService.Save(_config);
            ModulesChanged?.Invoke();
        };
        box.Checked += changed;
        box.Unchecked += changed;
        if (module.Key == "Jeux.Crosswords") box.Click += (_, _) => _toggleDebounce.Flip();
        return box;
    }

    /// <summary>« Personnalisation › Modifier… »: MainWindow hides the settings and opens edit mode.</summary>
    public event Action? LookEditRequested;

    /// <summary>The « Personnalisation » row: shown with the Nouveau style only, with how many sections are changed.</summary>
    public void RefreshLookBlock()
    {
        LookBlock.Visibility = Themes.RedesignTheme.IsNew(_config) ? Visibility.Visible : Visibility.Collapsed;
        var scopes = Themes.LookTweaks.ChangedScopes;
        var (elements, icons) = Themes.LookTweaks.ChangedCounts();
        var parts = new List<string>();
        if (scopes.Contains(Themes.LookTweaks.AllScope)) parts.Add("toute l'app");
        var sections = scopes.Count(s => s != Themes.LookTweaks.AllScope);
        if (sections > 0) parts.Add(sections == 1 ? "1 section" : $"{sections} sections");
        if (elements > 0) parts.Add(elements == 1 ? "1 élément" : $"{elements} éléments");
        if (icons > 0) parts.Add(icons == 1 ? "1 icône" : $"{icons} icônes");
        LookSummaryText.Text = parts.Count == 0 ? "Rien de changé." : "Changé : " + string.Join(" · ", parts) + ".";
        LookResetButton.IsEnabled = parts.Count > 0;
        _loadingLook = true;
        LookHeaderIconsInput.IsChecked = _config.LookHeaderIcons;
        _loadingLook = false;
    }

    private bool _loadingLook;

    /// <summary>« Icônes des sections dans l'en-tête »: MainWindow redraws its header bar.</summary>
    public event Action? LookHeaderIconsChanged;

    private void LookHeaderIconsInput_OnChanged(object sender, RoutedEventArgs e)
    {
        if (_loadingLook) return;
        var on = LookHeaderIconsInput.IsChecked == true;
        if (_config.LookHeaderIcons == on) return;
        _config.LookHeaderIcons = on;
        _configService.Save(_config);
        LookHeaderIconsChanged?.Invoke();
    }

    private void LookEditButton_OnClick(object sender, RoutedEventArgs e) => LookEditRequested?.Invoke();

    private void LookResetButton_OnClick(object sender, RoutedEventArgs e)
    {
        var ok = MessageBox.Show(this,
            "Toutes les couleurs, écritures, formes et tailles que tu as changées reviennent au style Nouveau d'origine, ici et sur le téléphone.",
            "Tout remettre à l'origine", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes;
        if (!ok) return;
        Themes.LookTweaks.Clear(null);
        RefreshLookBlock();
    }

    /// <summary>« Style de l'app » changed: the open section restyles itself at once (see JournauxView.ApplyAppStyle).</summary>
    public event Action? AppStyleChanged;

    private void AppStyleInput_OnChecked(object sender, RoutedEventArgs e)
    {
        if (_config is null || _initialising) return; // during InitializeComponent / the constructor
        var style = AppStyleClassicInput.IsChecked == true ? AppConfig.ClassicAppStyle : "Nouveau";
        if (_config.AppStyle == style) return;
        _config.AppStyle = style;
        _configService.Save(_config);
        ApplyAppStyle();
        AppStyleChanged?.Invoke();
    }

    /// <summary>« Style des widgets » changed: the desktop widgets and the calendar card restyle at once (MainWindow).</summary>
    public event Action? WidgetStyleChanged;

    private void WidgetStyleInput_OnChecked(object sender, RoutedEventArgs e)
    {
        if (_config is null || _initialising) return; // during InitializeComponent / the constructor
        var style = WidgetStyleClassicInput.IsChecked == true ? AppConfig.ClassicAppStyle : "Nouveau";
        if (_config.WidgetStyle == style) return;
        _config.WidgetStyle = style;
        _configService.Save(_config);
        ApplyAppStyle();
        WidgetStyleChanged?.Invoke();
    }

    private readonly Themes.SectionStyler _styler;
    private bool _initialising;

    // The panel follows « Style de l'app » and « Thème » like the sections; « Thème » is greyed when neither the app nor
    // the widgets use Nouveau.
    private void ApplyAppStyle()
    {
        RefreshLookBlock();
        _styler.Apply();
        var themed = _styler.IsNew || Themes.WidgetStyler.IsNewFor(_config);
        ThemeBlock.IsEnabled = themed;
        ThemeBlock.Opacity = themed ? 1 : 0.5;
    }

    /// <summary>« Thème » changed: same live restyle as the style (the event is shared).</summary>
    private void AppThemeInput_OnChecked(object sender, RoutedEventArgs e)
    {
        if (_config is null || _initialising) return; // during InitializeComponent / the constructor
        var theme = AppThemeLightInput.IsChecked == true ? AppConfig.LightAppTheme
            : AppThemeDarkInput.IsChecked == true ? AppConfig.DarkAppTheme
            : AppConfig.SystemAppTheme;
        if (_config.AppTheme == theme) return;
        _config.AppTheme = theme;
        _configService.Save(_config);
        ApplyAppStyle();
        AppStyleChanged?.Invoke();
    }

    private void ArtistFidelityInput_OnValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (ArtistFidelityText is null) return; // fires while the window is built
        var v = (int)Math.Round(e.NewValue);
        ArtistFidelityText.Text = FidelityLabel(v);
        if (_config.MusicArtistFidelity == v) return;
        _config.MusicArtistFidelity = v;
        _configService.Save(_config);
        MusicPlayerWindow.ArtistFidelity = v; // an open player follows at once
    }

    // The blocked artists (MusicArtistBlock, synced), each with « Débloquer ».
    private void RenderBlockedArtists()
    {
        BlockedArtistsPanel.Children.Clear();
        var repo = new AkashicRecords.Infrastructure.Persistence.MusicArtistBlockRepository(new AkashicRecords.Infrastructure.Persistence.SqliteConnectionFactory());
        var artists = repo.All();
        if (artists.Count == 0)
        {
            var none = new TextBlock { Text = "Aucun.", FontSize = 12 };
            none.SetResourceReference(TextBlock.ForegroundProperty, "SetHelp");
            BlockedArtistsPanel.Children.Add(none);
            return;
        }
        foreach (var artist in artists)
        {
            var row = new Grid { Margin = new Thickness(0, 0, 0, 4) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var name = new TextBlock { Text = artist, FontSize = 13, VerticalAlignment = VerticalAlignment.Center };
            name.SetResourceReference(TextBlock.ForegroundProperty, "SetText");
            row.Children.Add(name);
            var unblock = new Button { Content = "Débloquer", Padding = new Thickness(8, 2, 8, 2) };
            unblock.Click += (_, _) =>
            {
                try { repo.Remove(artist); }
                catch (Exception ex) { MessageBox.Show(this, "Impossible : " + ex.Message, "Musique"); }
                RenderBlockedArtists();
            };
            Grid.SetColumn(unblock, 1);
            row.Children.Add(unblock);
            BlockedArtistsPanel.Children.Add(row);
        }
    }

    // The setting in words: how many other songs go by before the starting artist comes back.
    internal static string FidelityLabel(int v)
    {
        var gap = AkashicRecords.Domain.MusicPicker.SeedArtistGap(v);
        return gap == int.MaxValue ? "Jamais" : gap == 1 ? "Un titre sur deux" : $"Un titre sur {gap + 1}";
    }

    private void MusicSaveWidgetInput_OnChanged(object sender, RoutedEventArgs e)
    {
        var on = MusicSaveWidgetInput.IsChecked == true;
        if (_config.ShowMusicSaveWidget == on) return;
        _config.ShowMusicSaveWidget = on;
        _configService.Save(_config);
        MusicSaveWidgetToggled?.Invoke(on);
    }

    // The TMDB / Pinterest keys save when their field is left, like every other setting of this window applies
    // at once (there used to be one « Enregistrer » that only saved these two). Also on closing, in case the
    // window is shut while a key field still has the focus.
    private void KeyInput_OnLostFocus(object sender, RoutedEventArgs e) => SaveKeys();

    private System.Windows.Threading.DispatcherTimer? _keysSavedTimer;

    private void SaveKeys()
    {
        var tmdb = TmdbKeyInput.Text.Trim();
        var pinterest = PinterestKeyInput.Text.Trim();
        if (tmdb == (_config.TmdbApiKey ?? string.Empty) && pinterest == (_config.PinterestToken ?? string.Empty)) return;
        _config.TmdbApiKey = tmdb;
        _config.PinterestToken = pinterest;
        _configService.Save(_config);
        KeysSavedText.Visibility = Visibility.Visible;
        _keysSavedTimer ??= new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(2.5) };
        _keysSavedTimer.Tick -= HideKeysSaved;
        _keysSavedTimer.Tick += HideKeysSaved;
        _keysSavedTimer.Stop();
        _keysSavedTimer.Start();
    }

    /// <summary>Capture `Settings:Keys`: the key fields, with the « Enregistré » a save shows.</summary>
    public void ShowKeysForScreenshot()
    {
        TestTmdbButton.BringIntoView();
        KeysSavedText.Visibility = Visibility.Visible;
    }

    private void HideKeysSaved(object? sender, EventArgs e)
    {
        _keysSavedTimer?.Stop();
        KeysSavedText.Visibility = Visibility.Collapsed;
    }

    private async void TestTmdbButton_OnClick(object sender, RoutedEventArgs e)
    {
        var key = TmdbKeyInput.Text.Trim();
        if (key.Length == 0)
        {
            TmdbStatusText.Text = "TMDB : entre d'abord une clé.";
            TmdbStatusText.SetResourceReference(TextBlock.ForegroundProperty, "SetError");
            return;
        }

        TestTmdbButton.IsEnabled = false;
        TmdbStatusText.Text = "TMDB : test en cours…";
        TmdbStatusText.SetResourceReference(TextBlock.ForegroundProperty, "SetPending");
        try
        {
            // Tests the TMDB path in isolation (no Wikipedia fallback) with a real download,
            // reading the field, so it verifies what is typed and not only what was saved.
            var status = await new ImageSearchService(key).TestImageLookupAsync("Inception", ImageSearchKind.Film);
            ApplyTestStatus(TmdbStatusText, status, "TMDB");
        }
        finally
        {
            TestTmdbButton.IsEnabled = true;
        }
    }

    private async void TestSpotifyButton_OnClick(object sender, RoutedEventArgs e)
    {
        TestSpotifyButton.IsEnabled = false;
        SpotifyStatusText.Text = "Spotify : test en cours…";
        SpotifyStatusText.SetResourceReference(TextBlock.ForegroundProperty, "SetPending");
        try
        {
            // Tests the keyless recommendation chain (iTunes + MusicBrainz), so a green state
            // proves the sources are reachable and return tracks. No API key needed.
            var status = await new MusicRecommendationService().TestAsync();
            switch (status)
            {
                case "ok":
                    SpotifyStatusText.Text = "Pistes similaires : OK — pistes reçues, les sources répondent.";
                    SpotifyStatusText.SetResourceReference(TextBlock.ForegroundProperty, "SetOk");
                    break;
                case "no-result":
                    SpotifyStatusText.Text = "Pistes similaires : AUCUNE piste trouvée pour le titre d'essai.";
                    SpotifyStatusText.SetResourceReference(TextBlock.ForegroundProperty, "SetError");
                    break;
                default:
                    SpotifyStatusText.Text = $"Pistes similaires : {status}";
                    SpotifyStatusText.SetResourceReference(TextBlock.ForegroundProperty, "SetError");
                    break;
            }
        }
        finally
        {
            TestSpotifyButton.IsEnabled = true;
        }
    }

    private async void TestPinterestButton_OnClick(object sender, RoutedEventArgs e)
    {
        var key = PinterestKeyInput.Text.Trim();
        if (key.Length == 0)
        {
            PinterestStatusText.Text = "Pinterest : entre d'abord un jeton.";
            PinterestStatusText.SetResourceReference(TextBlock.ForegroundProperty, "SetError");
            return;
        }

        TestPinterestButton.IsEnabled = false;
        PinterestStatusText.Text = "Pinterest : test en cours…";
        PinterestStatusText.SetResourceReference(TextBlock.ForegroundProperty, "SetPending");
        try
        {
            // Tests the v5 search chain with the typed token (not only the saved one).
            var status = await new PinterestSearchService(key).TestAsync();
            ApplyTestStatus(PinterestStatusText, status, "Pinterest");
        }
        finally
        {
            TestPinterestButton.IsEnabled = true;
        }
    }

    // Shared rendering for the API test. The service returns "ok" | "no-result" | "error: ...";
    // "ok" already proves a real image was downloaded, so it is the only green state.
    private static void ApplyTestStatus(TextBlock target, string status, string api)
    {
        switch (status)
        {
            case "ok":
                target.Text = $"{api} : OK — une couverture réelle a été téléchargée, la clé fonctionne.";
                target.SetResourceReference(TextBlock.ForegroundProperty, "SetOk");
                break;
            case "no-result":
                target.Text = $"{api} : clé acceptée mais AUCUNE couverture trouvée pour le titre d'essai.";
                target.SetResourceReference(TextBlock.ForegroundProperty, "SetError");
                break;
            default:
                target.Text = $"{api} : {status}";
                target.SetResourceReference(TextBlock.ForegroundProperty, "SetError");
                break;
        }
    }

    // The window has WindowStyle="None" (no OS chrome), so its only close affordance is the pinned
    // top-right x. Matches the hide-on-close behaviour of SettingsView_OnClosing.
    private void CloseButton_OnClick(object sender, RoutedEventArgs e)
    {
        SaveKeys();
        Hide();
    }

    // Lets MainWindow truly close the window on real app exit.
    public void ForceClose()
    {
        _isExiting = true;
        Close();
    }

    // Closing (e.g. clicking the X) hides instead of tearing down, so it can be reopened.
    private void SettingsView_OnClosing(object? sender, CancelEventArgs e)
    {
        SaveKeys();
        if (_isExiting) return;
        e.Cancel = true;
        Hide();
    }
}