using System.Windows;
using System.Windows.Documents;
using System.Windows.Input;
using AkashicRecords.App.Themes;
using AkashicRecords.App.Views;

namespace AkashicRecords.App;

// « Personnalisation » (edit mode, docs/look-tweaks/SPEC.md §6): opened from Réglages › Personnalisation › Modifier…, the
// panel sits at the right of the open section; clicks on the page don't act, they open the tab that sets what was clicked.
public partial class MainWindow
{
    private LookEditorPanel? _lookEditor;
    private LookHoverAdorner? _lookHover;
    private LookHoverAdorner? _lookSelected;
    private readonly Dictionary<System.Windows.Controls.Primitives.ToggleButton, object> _navLabels = new();

    /// <summary>« Personnalisation » changed (edit mode, or a sync from the phone): the open screen takes it at once.</summary>
    private void HookLookTweaks()
    {
        LookElements.HookLoaded();
        RedesignTheme.PageOwnershipChanged += UpdateSectionBackdrop;
        Action restyle = () =>
        {
            if (SectionContent.Content is IStyledSection styled) styled.ApplyAppStyle();
            _musicPlayer?.ApplyAppStyle();
            ApplyWidgetStyle(); // the desktop widgets too (WidgetStyler rebuilds its cards after a change)
            ApplyNavIcons();
            ApplyHeaderLook();
        };
        Loaded += (_, _) =>
        {
            ApplyNavIcons();
            ApplyHeaderLook();
        };
        LookTweaks.Changed += restyle;
        Closed += (_, _) =>
        {
            LookTweaks.Changed -= restyle;
            RedesignTheme.PageOwnershipChanged -= UpdateSectionBackdrop;
        };
    }

    /// <summary>Capture (App --screenshot LookEdit:Section[:Tab]): edit mode on that section with a sample unsaved change.</summary>
    public void OpenLookEditorForScreenshot(string section, string? tab)
    {
        if (!Enum.TryParse<RedesignTheme.Section>(section, out var s)) s = RedesignTheme.Section.Recettes;
        OpenLookSection(s);
        OpenLookEditor(s);
        if (_lookEditor is null) return;
        var mode = LookTweaks.ModeOf(RedesignTheme.IsDark(_config));
        if (tab is "Element" or "ElementNone")
        {
            // Part 2 (SPEC §7): « Nouvelle recette » on its own (terracotta, rounded, a lemon), the title in Caveat, and a
            // section icon shown in the header (not saved).
            LookTweaks.SetDraft(mode, LookElements.Key(LookElements.Button, "Nouvelle recette", "bg"), "#8C3B2E");
            LookTweaks.SetDraft("", LookElements.Key(LookElements.Button, "Nouvelle recette", "shape"), "round");
            LookTweaks.SetDraft("", LookElements.Key(LookElements.Button, "Nouvelle recette", "icon"), "emoji:🍋");
            LookTweaks.PreviewNavIcons["Journaux"] = "app:cuisine";
            LookTweaks.PreviewNavIcons["Budget"] = "app:courbe";
            ApplyNavIcons();
            if (tab == "Element") _lookEditor.SelectElement(LookElements.Button, "Nouvelle recette");
            else _lookEditor.OpenTab("Cet élément");
            return;
        }
        LookTweaks.SetDraft(mode, "accent", "#5E6B2E");
        LookTweaks.SetDraft("", "titleFont", "Fraunces");
        _lookEditor.OpenTab(tab ?? "Couleurs");
    }

    public void OpenLookEditor(RedesignTheme.Section? forced = null)
    {
        if (_lookEditor is not null || !RedesignTheme.IsNew(_config)) return;
        LookTweaks.Reload();
        RedesignTheme.Section section;
        if (forced is { } f) section = f;
        else if (SectionStyler.FindLookScope(SectionContent) is not { } scope || !Enum.TryParse(scope, out section))
        {
            section = RedesignTheme.Section.Recettes;
            OpenLookSection(section);
        }
        _lookEditor = new LookEditorPanel(section, RedesignTheme.IsDark(_config), OpenLookSection);
        _lookEditor.Finished += _ => CloseLookEditor();
        LookEditorHost.Child = _lookEditor;
        LookEditorHost.Visibility = Visibility.Visible;
        LookEditBadge.Visibility = Visibility.Visible;
        SectionContent.Margin = new Thickness(16, 16, 16 + _lookEditor.Width, 16);
        SectionContent.PreviewMouseLeftButtonDown += LookEdit_OnMouseDown;
        SectionContent.PreviewMouseLeftButtonUp += LookEdit_OnMouseUp;
        SectionContent.PreviewMouseRightButtonDown += LookEdit_OnMouseDown;
        SectionContent.PreviewMouseMove += LookEdit_OnMouseMove;
        SectionContent.MouseLeave += LookEdit_OnMouseLeave;
    }

    /// <summary>Ends edit mode; an unsaved draft is dropped (« Annuler », Échap).</summary>
    private void CloseLookEditor()
    {
        if (_lookEditor is null) return;
        _lookEditor = null;
        LookTweaks.CancelDraft();
        SectionContent.PreviewMouseLeftButtonDown -= LookEdit_OnMouseDown;
        SectionContent.PreviewMouseLeftButtonUp -= LookEdit_OnMouseUp;
        SectionContent.PreviewMouseRightButtonDown -= LookEdit_OnMouseDown;
        SectionContent.PreviewMouseMove -= LookEdit_OnMouseMove;
        SectionContent.MouseLeave -= LookEdit_OnMouseLeave;
        ClearLookHover();
        ClearLookSelection();
        LookEditorHost.Child = null;
        LookEditorHost.Visibility = Visibility.Collapsed;
        LookEditBadge.Visibility = Visibility.Collapsed;
        SectionContent.Margin = new Thickness(16);
        // Rows a sync brought while the editor was open.
        LookTweaks.Reload();
    }

    /// <summary>Shows the section being personalised (the panel's section picker).</summary>
    private void OpenLookSection(RedesignTheme.Section section)
    {
        (string Nav, string? Tab)? target = section switch
        {
            RedesignTheme.Section.Recettes => ("Journaux", "Recipes"),
            RedesignTheme.Section.Journal => ("Journaux", "Personal"),
            RedesignTheme.Section.Notes => ("Journaux", "Notes"),
            RedesignTheme.Section.Poesie => ("Journaux", "Poetry"),
            RedesignTheme.Section.ArchiveArt => ("Journaux", "Artistic"),
            RedesignTheme.Section.References => ("Journaux", "References"),
            RedesignTheme.Section.Organisation => ("Organisation", null),
            RedesignTheme.Section.Calendrier => ("Calendrier", null),
            RedesignTheme.Section.Collections => ("Collections", null),
            RedesignTheme.Section.Photos => ("Archives", null),
            RedesignTheme.Section.Documents => ("Archives", "Documents"),
            RedesignTheme.Section.Budget => ("Budget", null),
            _ => null, // the music player is its own window
        };
        if (target is { } t) OpenSectionForScreenshot(t.Nav, t.Tab);
    }

    /// <summary>Edit mode open and another section asked for (header bar, shortcut, search): unsaved changes are lost, so
    /// asked first, as the panel's section picker does. False = stay where we are.</summary>
    private bool MayLeaveLookSection() => _lookEditor?.ConfirmLeave() ?? true;

    /// <summary>After another section was opened in edit mode: the panel follows the section now on screen, or closes
    /// when that one has nothing to personalise. Once the new view has styled itself (its look scope is set then).</summary>
    private void FollowLookSection()
    {
        if (_lookEditor is null) return;
        Dispatcher.InvokeAsync(() =>
        {
            if (_lookEditor is null) return;
            if (SectionStyler.FindLookScope(SectionContent) is { } scope && Enum.TryParse<RedesignTheme.Section>(scope, out var section))
            {
                ClearLookSelection();
                _lookEditor.Retarget(section);
            }
            else CloseLookEditor();
        }, System.Windows.Threading.DispatcherPriority.ContextIdle);
    }

    private void LookEdit_OnMouseDown(object sender, MouseButtonEventArgs e) => e.Handled = true;

    private void LookEdit_OnMouseUp(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        ClearLookSelection();
        // A button, title, tab or chip: « Cet élément » (SPEC §7.3); anything else: the tab that sets it.
        if (LookHoverAdorner.FindElement(e.OriginalSource as DependencyObject, SectionContent) is { } element)
        {
            _lookEditor?.SelectElement(element.Kind, element.Label);
            if (AdornerLayer.GetAdornerLayer(element.Element) is { } selectedLayer)
            {
                _lookSelected = new LookHoverAdorner(element.Element, selected: true);
                selectedLayer.Add(_lookSelected);
            }
            return;
        }
        var hit = LookHoverAdorner.Classify(e.OriginalSource as DependencyObject, SectionContent);
        _lookEditor?.OpenTab(hit?.Tab ?? "Couleurs");
    }

    private void ClearLookSelection()
    {
        if (_lookSelected is null) return;
        AdornerLayer.GetAdornerLayer(_lookSelected.AdornedElement)?.Remove(_lookSelected);
        _lookSelected = null;
    }

    /// <summary>The header bar: the section icons the user chose (« nav|…|icon », SPEC §7.2) before the names, when
    /// « Icônes des sections dans l'en-tête » is on (Nouveau only). The calendar button shows the icon alone.</summary>
    private void ApplyNavIcons()
    {
        var on = RedesignTheme.IsNew(_config) && _config.LookHeaderIcons;
        foreach (var nav in new[] { OrganisationNav, JournauxNav, ArtNav, CollectionsNav, ArchivesNav, BudgetNav, JeuxNav, CalendarNav })
        {
            if (!_navLabels.TryGetValue(nav, out var original)) _navLabels[nav] = original = nav.Content;
            var icon = on && nav.Tag is string tag ? LookTweaks.NavIcon(tag) : null;
            if (icon is null || LookIcons.Build(icon, null, nav == CalendarNav ? 17 : 15) is not { } glyph)
            {
                if (!ReferenceEquals(nav.Content, original)) nav.Content = original;
                continue;
            }
            glyph.VerticalAlignment = VerticalAlignment.Center;
            if (nav == CalendarNav)
            {
                nav.Content = glyph;
                continue;
            }
            glyph.Margin = new Thickness(0, 0, 6, 0);
            var panel = new System.Windows.Controls.StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal };
            panel.Children.Add(glyph);
            panel.Children.Add(new System.Windows.Controls.TextBlock { Text = original as string ?? "", VerticalAlignment = VerticalAlignment.Center });
            nav.Content = panel;
        }
    }

    private void LookEdit_OnMouseMove(object sender, MouseEventArgs e)
    {
        FrameworkElement? target = LookHoverAdorner.FindElement(e.OriginalSource as DependencyObject, SectionContent)?.Element
            ?? LookHoverAdorner.Classify(e.OriginalSource as DependencyObject, SectionContent)?.Element;
        if (target == _lookHover?.AdornedElement) return;
        ClearLookHover();
        if (target is null || target == _lookSelected?.AdornedElement || AdornerLayer.GetAdornerLayer(target) is not { } layer) return;
        _lookHover = new LookHoverAdorner(target);
        layer.Add(_lookHover);
    }

    private void LookEdit_OnMouseLeave(object sender, MouseEventArgs e) => ClearLookHover();

    private void ClearLookHover()
    {
        if (_lookHover is null) return;
        AdornerLayer.GetAdornerLayer(_lookHover.AdornedElement)?.Remove(_lookHover);
        _lookHover = null;
    }
}
