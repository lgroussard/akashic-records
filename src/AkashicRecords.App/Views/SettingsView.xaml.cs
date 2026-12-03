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
        BuildModulesPanel();

        // A profile slot is not synchronised (yet): no pairing there.
        if (AppPaths.InSlot)
        {
            SyncBlock.Visibility = Visibility.Collapsed;
            SlotBlock.Visibility = Visibility.Visible;
            return;
        }
        SyncHubInput.Text = Sync.SyncService.Instance.Settings.HubUrl;
        Sync.SyncService.Instance.StateChanged += RefreshSyncStatus;
        RefreshSyncStatus();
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
        SyncPairButton.Content = paired ? "Relier à nouveau" : "Relier";
        SyncNowButton.Visibility = paired ? Visibility.Visible : Visibility.Collapsed;
        SyncUnpairButton.Visibility = paired ? Visibility.Visible : Visibility.Collapsed;
        SyncResetButton.Visibility = paired ? Visibility.Visible : Visibility.Collapsed;
        RefreshSetAside();
    }

    // One card per version that lost a conflict: which item and field, the text that was not kept (selectable,
    // to copy back by hand), and a button to forget it once read.
    private void RefreshSetAside()
    {
        SyncAsidePanel.Children.Clear();
        foreach (var c in Sync.SyncService.Instance.SetAside().Take(20))
        {
            var kind = global::AkashicRecords.Sync.AkashicCatalog.FrenchName(c.EntityType);
            var field = c.Field switch
            {
                "Text" => "texte", "Title" => "titre", "Notes" => "notes", "Ingredients" => "ingrédients",
                "Instructions" => "étapes", "Tags" => "étiquettes", "Category" => "catégorie", "Servings" => "portions",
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
                Text = c.LostValue ?? string.Empty, IsReadOnly = true, TextWrapping = TextWrapping.Wrap, AcceptsReturn = true,
                MaxHeight = 110, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Margin = new Thickness(0, 4, 0, 4),
                FontSize = 12, Style = (Style)FindResource("SetField"),
            });
            var dismiss = new Button { Content = "Lu, effacer", HorizontalAlignment = HorizontalAlignment.Left };
            dismiss.SetResourceReference(StyleProperty, "MiniButtonStyle");
            var id = c.Id;
            dismiss.Click += (_, _) => Sync.SyncService.Instance.Dismiss(id);
            card.Children.Add(dismiss);
            SyncAsidePanel.Children.Add(card);
        }
    }

    private async void SyncPairButton_OnClick(object sender, RoutedEventArgs e)
    {
        var url = SyncHubInput.Text.Trim();
        var code = SyncCodeInput.Text.Trim();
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

    public void ScrollToSyncForScreenshot() => SyncUnpairButton.BringIntoView();

    public void ScrollToStyleForScreenshot() => SyncBlock.BringIntoView();

    public void ScrollToBinForScreenshot() => AkashicBinButton.BringIntoView();

    private void SyncUnpairButton_OnClick(object sender, RoutedEventArgs e) => Sync.SyncService.Instance.Unpair();

    private async void SyncResetButton_OnClick(object sender, RoutedEventArgs e)
    {
        var ok = MessageBox.Show(
            "À faire si le serveur est nouveau, a été remis à zéro ou restauré depuis une ancienne sauvegarde " +
            "(la synchro dit alors « le serveur est en retard »).\n\n" +
            "Cet ordinateur relit tout ce que le serveur contient, puis lui renvoie tout ce qu'il a. " +
            "Rien n'est supprimé, ni ici ni sur le serveur. Si un même texte a changé des deux côtés, la version écartée reste lisible ici.",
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