using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using AkashicRecords.Domain;
using AkashicRecords.Infrastructure.Configuration;
using AkashicRecords.Infrastructure.Persistence;

namespace AkashicRecords.App.Views;

public partial class OrganisationView : UserControl, ISearchNavigable, IRemembersViewState, Themes.IStyledSection, ISyncedForm
{
    // --- A sync while a field has the keyboard (see ISyncedForm) ---

    private readonly SyncedFormSnapshot _syncSnapshot = new();

    public void OnBeforeSync()
    {
        _syncSnapshot.Clear();
        if (SyncedFormSnapshot.Focused(this) is not { } box) return;
        if (box.Tag is int id)
        {
            // A task or step line saves only its own text (an emptied one is not saved blank: leaving it removes it).
            if (string.IsNullOrWhiteSpace(box.Text)) { }
            else if (TaskList.IsAncestorOf(box)) _taskRepo.UpdateText(id, box.Text);
            else if (StepList.IsAncestorOf(box)) _stepRepo.UpdateText(id, box.Text);
        }
        else if (_selectedProject is not null && ProjectDetailPanel.IsAncestorOf(box))
        {
            SaveCurrentProject();
            _syncSnapshot.Take(ProjectTitleInput, ProjectDescriptionInput);
        }
        else if (_selectedTransition is not null && TransitionDetailPanel.IsAncestorOf(box))
        {
            SaveCurrentTransition();
            _syncSnapshot.Take(TransitionTitleInput, TransitionDescriptionInput, TransitionCurrentStateInput,
                TransitionDesiredStateInput, TransitionNotesInput, TransitionResourcesInput, ReminderTextInput);
        }
    }

    public void OnSyncedDataChanged()
    {
        var focused = SyncedFormSnapshot.Focused(this);
        var inLine = focused?.Tag is int; // a task/step line: its list is not rebuilt under the cursor

        if (_selectedProject is { } project)
        {
            if (_projectRepo.GetById(project.Id) is { } fresh)
            {
                _isInitializingDetail = true;
                _syncSnapshot.Put(ProjectTitleInput, fresh.Title);
                _syncSnapshot.Put(ProjectDescriptionInput, fresh.Description);
                ProjectStatusInput.SelectedIndex = Math.Max(0, Array.IndexOf(StatusOrder, fresh.Status));
                ProjectDeadlineInput.SelectedDate = fresh.Deadline;
                _isInitializingDetail = false;
                _selectedProject = fresh;
                UpdateDeadlineWatermark();
                if (!inLine) RefreshTasks();
            }
            else
            {
                _selectedProject = null; // deleted on another device
                ProjectDetailPanel.Visibility = Visibility.Collapsed;
            }
        }
        RefreshProjects(_selectedProject?.Id);

        if (_selectedTransition is { } transition)
        {
            if (_transitionRepo.GetById(transition.Id) is { } fresh)
            {
                _isInitializingDetail = true;
                _syncSnapshot.Put(TransitionTitleInput, fresh.Title);
                _syncSnapshot.Put(TransitionDescriptionInput, fresh.Description);
                _syncSnapshot.Put(TransitionCurrentStateInput, fresh.CurrentState);
                _syncSnapshot.Put(TransitionDesiredStateInput, fresh.DesiredState);
                _syncSnapshot.Put(TransitionNotesInput, fresh.Notes);
                _syncSnapshot.Put(TransitionResourcesInput, fresh.Resources);
                _syncSnapshot.Put(ReminderTextInput, fresh.ReminderText);
                ShowOnDesktopInput.IsChecked = fresh.ShowOnDesktop;
                _isInitializingDetail = false;
                _selectedTransition = fresh;
                if (!inLine) RefreshSteps();
            }
            else
            {
                _selectedTransition = null;
                TransitionDetailPanel.Visibility = Visibility.Collapsed;
            }
        }
        RefreshTransitions(_selectedTransition?.Id);
        _syncSnapshot.Clear();
    }

    /// <summary>A step drawn as a stop on the road Depuis → Vers (Nouveau): 2 done, 1 the current one, 0 ahead.</summary>
    private sealed record StepStop(string Text, int State);

    // Display-only wrappers so list items carry their db Id plus pre-computed progress/status text.
    private sealed record ProjectListItem(int Id, string Title, string StatusLabel, string SubText, double ProgressPercent,
        string DeadlineText, bool IsOverdue)
    {
        public Visibility DeadlineVisibility => DeadlineText.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }
    private sealed record TransitionListItem(int Id, string Title, int ProgressPercent, string ProgressText, bool ShowOnDesktop)
    {
        public Visibility ReminderVisibility => ShowOnDesktop ? Visibility.Visible : Visibility.Collapsed;
    }

    // Explicit ComboBox index <-> enum mapping so the Status dropdown never depends on enum declaration order.
    private static readonly ProjectStatus[] StatusOrder = { ProjectStatus.Active, ProjectStatus.Done, ProjectStatus.Archived };

    // The badge of the list, in the words of the status picker (the enum names are English).
    private static string StatusLabelOf(ProjectStatus status) => status switch
    {
        ProjectStatus.Done => "Terminé",
        ProjectStatus.Archived => "Archivé",
        _ => "Actif",
    };

    private readonly PersonalProjectRepository _projectRepo = new(new SqliteConnectionFactory());
    private readonly ProjectTaskRepository _taskRepo = new(new SqliteConnectionFactory());
    private readonly TransitionRepository _transitionRepo = new(new SqliteConnectionFactory());
    private readonly TransitionStepRepository _stepRepo = new(new SqliteConnectionFactory());

    private PersonalProject? _selectedProject;
    private Transition? _selectedTransition;

    // Suppresses auto-save/selection handlers while the detail panels are being populated programmatically.
    private bool _isInitializingDetail;
    private bool _isRefreshingList;


    // Deadline label shown next to the deadline picker ("Échéance à définir" or the formatted date).
    public string DeadlineText => _selectedProject?.Deadline is { } d
        ? $"Échéance : {d:dd/MM/yyyy}"
        : "Échéance à définir";

    private SearchResult? _pendingSearchResult;

    private readonly AppConfig _config;

    public OrganisationView(AppConfig config)
    {
        InitializeComponent();
        _config = config;
        _styler = new Themes.SectionStyler(StyleRoot, Themes.RedesignTheme.Section.Organisation, config);
        _classicTransitionBlocks = TransitionDetailStack.Children.Cast<UIElement>().ToList();
        ApplyStyleDictionary();
        // RestoreActiveItem already refreshes the active sub-tab; the inactive one is refreshed
        // lazily on first switch (SubTab_OnClick) so it never auto-selects and clobbers the config.
        Loaded += (_, _) => RestoreActiveItem();
        Loaded += (_, _) => ApplyPendingSearchResult();
        // A capture's sub-tab, asked before the view was loaded: applied after RestoreActiveItem, which would
        // otherwise put the last-used tab back over it (Organisation:Transitions captured Projets).
        Loaded += (_, _) =>
        {
            if (_pendingScreenshotTab is not { } tab) return;
            _pendingScreenshotTab = null;
            ShowTabForScreenshot(tab);
        };
    }

    private string? _pendingScreenshotTab;

    // --- « Style de l'app » (Nouveau / Classique) ---
    // The screen resolves its styles and brushes with DynamicResource. In the Nouveau style Organisation's dictionary
    // (RedesignTheme, through SectionStyler) is merged into StyleRoot and its keys win; in Classique StyleRoot holds nothing and the classic
    // values of UserControl.Resources / the app apply, as before.

    private readonly List<UIElement> _classicTransitionBlocks;
    private readonly Themes.SectionStyler _styler;

    /// <summary>Organisation paints its own translucent page in Nouveau (MainWindow drops its backdrop).</summary>
    public bool OwnsPage => _styler.IsNew;

    /// <summary>« Style de l'app » or « Thème » changed: restyles the open screen at once.</summary>
    public void ApplyAppStyle()
    {
        ApplyStyleDictionary();
        if (_selectedTransition is not null) RefreshSteps();
        UpdateProjectDeadlineLabel();
    }

    private void ApplyStyleDictionary()
    {
        var isNew = _styler.IsNew;
        _styler.Apply();

        // Shapes the styles cannot reach: column widths, and the transition's lower half in two columns.
        ProjectListColumn.Width = TransitionListColumn.Width = new GridLength(isNew ? 260 : 320);
        // Nouveau: the open item stretches up to a comfortable reading width, from the list.
        ProjetsRoot.ColumnDefinitions[1].MaxWidth = TransitionsRoot.ColumnDefinitions[1].MaxWidth = isNew ? 1240 : double.PositiveInfinity;
        ProjectTitleColumn.Width = isNew ? GridLength.Auto : new GridLength(1, GridUnitType.Star);
        FromColumn.Width = ToColumn.Width = isNew ? new GridLength(170) : new GridLength(1, GridUnitType.Star);
        RoadColumn.Width = isNew ? new GridLength(1, GridUnitType.Star) : GridLength.Auto;
        FromToGrid.Margin = isNew ? new Thickness(0) : new Thickness(0, 0, 0, 18);
        ArrangeTransitionDetail(isNew);
    }

    // Nouveau: steps on the left; resources, notes and the desktop reminder on the right (the mockup's two columns).
    // Classique: every block back in TransitionDetailStack, in its original order.
    private void ArrangeTransitionDetail(bool isNew)
    {
        UIElement[] left = { TransitionStepsHead, StepList, AddStepRow };
        UIElement[] right = { TransitionResourcesLabel, TransitionResourcesInput, TransitionNotesLabel, TransitionNotesInput, ReminderCard };
        var inColumns = TransitionColumns.Visibility == Visibility.Visible;
        if (isNew == inColumns) return;

        foreach (var block in left.Concat(right)) Detach(block);
        if (isNew)
        {
            foreach (var block in left) TransitionLeftColumn.Children.Add(block);
            foreach (var block in right) TransitionRightColumn.Children.Add(block);
            TransitionColumns.Visibility = Visibility.Visible;
        }
        else
        {
            TransitionColumns.Visibility = Visibility.Collapsed;
            TransitionDetailStack.Children.Clear();
            foreach (var block in _classicTransitionBlocks) TransitionDetailStack.Children.Add(block);
        }

        static void Detach(UIElement element)
        {
            if (VisualTreeHelper.GetParent(element) is Panel parent) parent.Children.Remove(element);
        }
    }

    // The sub-tabs heading the list in Nouveau act as the classic segmented ones.
    private void SideProjetsTab_OnClick(object sender, RoutedEventArgs e)
    {
        // Each list keeps its own tab ticked: undo the toggle the click made.
        if (sender is ToggleButton own) own.IsChecked = !own.IsChecked;
        SubTab_OnClick(ProjetsTab, e);
    }

    private void SideTransitionsTab_OnClick(object sender, RoutedEventArgs e)
    {
        // Each list keeps its own tab ticked: undo the toggle the click made.
        if (sender is ToggleButton own) own.IsChecked = !own.IsChecked;
        SubTab_OnClick(TransitionsTab, e);
    }

    // « échéance 1er mars » after the project's title (Nouveau).
    private void UpdateProjectDeadlineLabel()
    {
        var culture = System.Globalization.CultureInfo.GetCultureInfo("fr-FR");
        ProjectDeadlineLabel.Text = ProjectDeadlineInput.SelectedDate is { } d
            ? "échéance " + (d.Day == 1 ? "1er" : d.Day.ToString()) + " " + d.ToString("MMMM", culture) + (d.Year != DateTime.Today.Year ? " " + d.Year : "")
            : "";
    }

    // --- Global search deep-link (ISearchNavigable) ---

    public void NavigateToSearchResult(SearchResult result)
    {
        if (IsLoaded) ApplySearchResult(result);
        else _pendingSearchResult = result;
    }

    private void ApplyPendingSearchResult()
    {
        if (_pendingSearchResult is { } result)
        {
            _pendingSearchResult = null;
            ApplySearchResult(result);
        }
    }

    private void ApplySearchResult(SearchResult result)
    {
        if (result.Kind == SearchResultKind.PersonalProject)
        {
            ShowProjetsTab(true);
            RefreshProjects(result.PrimaryId);
            OpenProjectDetail(result.PrimaryId);
        }
        else if (result.Kind == SearchResultKind.Transition)
        {
            ShowProjetsTab(false);
            RefreshTransitions(result.PrimaryId);
            OpenTransitionDetail(result.PrimaryId);
        }
    }

    private void ShowProjetsTab(bool projets)
    {
        ProjetsTab.IsChecked = projets;
        TransitionsTab.IsChecked = !projets;
        ProjetsRoot.Visibility = projets ? Visibility.Visible : Visibility.Collapsed;
        TransitionsRoot.Visibility = projets ? Visibility.Collapsed : Visibility.Visible;
    }

    private void SubTab_OnClick(object sender, RoutedEventArgs e)
    {
        if (sender is not ToggleButton clicked) return;

        ProjetsTab.IsChecked = clicked == ProjetsTab;
        TransitionsTab.IsChecked = clicked == TransitionsTab;

        var showProjets = clicked == ProjetsTab;
        ProjetsRoot.Visibility = showProjets ? Visibility.Visible : Visibility.Collapsed;
        TransitionsRoot.Visibility = showProjets ? Visibility.Collapsed : Visibility.Visible;

        // Persists the tab now shown and whatever item is currently displayed in it (possibly
        // none), without touching the other tab's saved id - it wasn't cleared, so it must not
        // be clobbered here (previously reset both ids to null on every switch, losing the exact
        // item to resume on if the app closed after switching back without reselecting).
        SaveActiveItem();

        // Guarantees the newly shown sub-tab isn't a dead zone even if nothing was auto-selected yet.
        if (showProjets && _selectedProject is null) RefreshProjects();
        else if (!showProjets && _selectedTransition is null) RefreshTransitions();
    }

    // Switches to an Organisation sub-tab through the real path, for headless capture (see App --screenshot).
    // Also selects the first item so the detail panel is verifiable, not just the shelf.
    public void ShowTabForScreenshot(string tab)
    {
        if (!IsLoaded)
        {
            _pendingScreenshotTab = tab;
            return;
        }
        var isProjets = tab != "Transitions";
        ShowProjetsTab(isProjets);

        if (isProjets)
        {
            RefreshProjects();
            if (_selectedProject is null && ProjectList.Items.Count > 0
                && ProjectList.Items[0] is ProjectListItem first) OpenProjectDetail(first.Id);
        }
        else
        {
            RefreshTransitions();
            if (_selectedTransition is null && TransitionListBox.Items.Count > 0
                && TransitionListBox.Items[0] is TransitionListItem first) OpenTransitionDetail(first.Id);
        }
    }

    // Records the exact project/transition the user is viewing so reopening Organisation
    // returns them to the same detail, not just the right sub-tab. Reads the currently DISPLAYED
    // sub-tab (not just whichever field is non-null - both can be non-null at once since neither
    // is cleared on tab switch) so it never persists the wrong tab or clobbers the inactive one.
    private void SaveActiveItem()
    {
        if (ProjetsRoot.Visibility == Visibility.Visible)
        {
            _config.OrganisationActiveTab = "Projets";
            _config.OrganisationActiveProjectId = _selectedProject?.Id;
        }
        else
        {
            _config.OrganisationActiveTab = "Transitions";
            _config.OrganisationActiveTransitionId = _selectedTransition?.Id;
        }
    }

    public void CaptureViewState() => SaveActiveItem();

    // Reopens the exact project/transition the user last viewed (after the sub-tab).
    private void RestoreActiveItem()
    {
        _config.OrganisationActiveTab = ModuleTabs.Apply(_config, "Organisation", _config.OrganisationActiveTab, "Projets",
            ProjetsTab, TransitionsTab);
        switch (_config.OrganisationActiveTab)
        {
            case "Projets":
                ShowProjetsTab(true);
                if (_config.OrganisationActiveProjectId is { } projectId)
                {
                    RefreshProjects(projectId);
                    OpenProjectDetail(projectId);
                }
                else
                {
                    RefreshProjects();
                }
                break;
            case "Transitions":
                ShowProjetsTab(false);
                if (_config.OrganisationActiveTransitionId is { } transitionId)
                {
                    RefreshTransitions(transitionId);
                    OpenTransitionDetail(transitionId);
                }
                else
                {
                    RefreshTransitions();
                }
                break;
            default:
                // First launch / unrecognized value: default to Projets (matches the XAML's default-checked state).
                ShowProjetsTab(true);
                RefreshProjects();
                break;
        }
    }

    // ----- Projets -----

    private void RefreshProjects(int? selectId = null)
    {
        _isRefreshingList = true;

        // Finished and archived projects stay folded under the active ones, unless asked for (or the one to select is one).
        var all = _projectRepo.GetAll();
        var finished = all.Count(p => p.Status != ProjectStatus.Active);
        if (selectId is { } wanted && all.Any(p => p.Id == wanted && p.Status != ProjectStatus.Active)) _showFinished = true;
        FinishedFoldButton.Visibility = finished > 0 ? Visibility.Visible : Visibility.Collapsed;
        FinishedFoldButton.Content = _showFinished ? $"▾  Masquer les terminés et archivés ({finished})" : $"▸  Terminés et archivés ({finished})";

        var items = all.Where(p => _showFinished || p.Status == ProjectStatus.Active).Select(project =>
        {
            var tasks = _taskRepo.GetByProject(project.Id);
            var done = tasks.Count(t => t.IsDone);
            var progress = tasks.Count == 0 ? "Aucune tâche" : $"{done}/{tasks.Count} tâches";
            var percent = tasks.Count == 0 ? 0 : 100.0 * done / tasks.Count;
            // As the phone: the deadline as a long French date, in the warning colour once passed on an active project.
            var deadlineText = project.Deadline is { } deadline
                ? "Échéance : " + deadline.ToString("d MMMM yyyy", System.Globalization.CultureInfo.GetCultureInfo("fr-FR"))
                : string.Empty;
            var overdue = project.Deadline is { } due && due.Date < DateTime.Today && project.Status == ProjectStatus.Active;
            var subText = deadlineText.Length > 0 ? $"{deadlineText} · {progress}" : progress;
            return new ProjectListItem(project.Id, project.Title, StatusLabelOf(project.Status), subText, percent, deadlineText, overdue);
        }).ToList();

        ProjectList.ItemsSource = items;

        if (selectId is { } id)
        {
            ProjectList.SelectedItem = items.FirstOrDefault(i => i.Id == id);
        }

        // Auto-select the first item when nothing is selected/persisted, so the detail panel
        // fills the column instead of leaving ~80% of the screen empty (Doctrine §1). Done while
        // still guarded to avoid a redundant double-fire through SelectionChanged.
        var autoSelectFirst = selectId is null && _selectedProject is null && items.Count > 0 && NextTasksPanel.Visibility != Visibility.Visible;
        if (autoSelectFirst)
        {
            ProjectList.SelectedItem = items[0];
        }

        _isRefreshingList = false;

        if (autoSelectFirst)
        {
            OpenProjectDetail(items[0].Id);
        }
        else if (NextTasksPanel.Visibility == Visibility.Visible)
        {
            RefreshNextTasks(all);
        }
        else if (items.Count == 0)
        {
            _selectedProject = null;
            ProjectDetailPanel.Visibility = Visibility.Collapsed;
            ShowProjectEmptyState(finished > 0 ? "Aucun projet actif — les terminés sont en bas de la liste" : "Aucun projet — clique sur ＋ Nouveau");
        }
        else if (_selectedProject is null)
        {
            ShowProjectEmptyState("Sélectionne un projet…");
        }
    }

    private bool _showFinished;

    private void FinishedFoldButton_OnClick(object sender, RoutedEventArgs e)
    {
        _showFinished = !_showFinished;
        // Folding away the open finished project leaves its page open; the list just no longer shows it.
        RefreshProjects(_showFinished ? _selectedProject?.Id : _selectedProject is { Status: ProjectStatus.Active } p ? p.Id : null);
    }

    // ----- Prochaines tâches: one open task per active project, ticked from here -----

    private sealed record NextTaskItem(int TaskId, int ProjectId, string ProjectTitle, string TaskText);

    private void NextTasksButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (_selectedProject is not null) SaveCurrentProject();
        _selectedProject = null;
        SaveActiveItem();
        ProjectDetailPanel.Visibility = Visibility.Collapsed;
        ProjectEmptyState.Visibility = Visibility.Collapsed;
        NextTasksPanel.Visibility = Visibility.Visible;
        _isRefreshingList = true;
        ProjectList.SelectedItem = null;
        _isRefreshingList = false;
        RefreshNextTasks(_projectRepo.GetAll());
    }

    private void RefreshNextTasks(IReadOnlyList<PersonalProject> projects)
    {
        var items = projects.Where(p => p.Status == ProjectStatus.Active)
            .Select(p => (Project: p, Task: _taskRepo.GetByProject(p.Id).FirstOrDefault(t => !t.IsDone)))
            .Where(x => x.Task is not null)
            .Select(x => new NextTaskItem(x.Task!.Id, x.Project.Id,
                x.Project.Title + (x.Project.Deadline is { } d ? " · échéance " + d.ToString("d MMM", System.Globalization.CultureInfo.GetCultureInfo("fr-FR")) : ""),
                x.Task.Text))
            .ToList();
        NextTasksList.ItemsSource = items;
        NextTasksTitle.Text = items.Count switch { 0 => "Tes projets", 1 => "1 chose à faire", _ => $"{items.Count} choses à faire" };
        NextTasksEmpty.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    // A double click ticks one task: the list is drawn again after the first click, the project's next task takes the
    // place under the pointer, and the second click would tick it too. A click that soon after a tick is ignored.
    private const long NextTaskTickGuardMs = 600;
    private long _lastNextTaskTick;

    private void NextTaskCheck_OnClick(object sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox { Tag: int id } box) return;
        var now = Environment.TickCount64;
        if (now - _lastNextTaskTick < NextTaskTickGuardMs) { box.IsChecked = false; return; }
        _lastNextTaskTick = now;
        _taskRepo.SetDone(id, true);
        RefreshProjects(); // the progress in the list, and this page (the project's next task takes the place)
    }

    private void NextTaskOpen_OnClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: int id }) return;
        RefreshProjects(id);
        OpenProjectDetail(id);
    }

    private void ShowProjectEmptyState(string text)
    {
        ProjectEmptyStateText.Text = text;
        ProjectEmptyState.Visibility = Visibility.Visible;
    }

    // The shared "＋ Nouveau" CTA dispatches to project or transition creation based on the active sub-tab.
    private void NewItemButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (TransitionsTab.IsChecked == true) NewTransitionButton_OnClick(sender, e);
        else NewProjectButton_OnClick(sender, e);
    }

    // Creates a blank project and focuses its title (no permanent input field - Doctrine §2).
    private void NewProjectButton_OnClick(object sender, RoutedEventArgs e)
    {
        var id = _projectRepo.Add(new PersonalProject
        {
            Title = "Nouveau projet",
            Status = ProjectStatus.Active,
            CreatedAt = DateTime.Now
        });

        RefreshProjects(id);
        OpenProjectDetail(id);
        ProjectTitleInput.Focus();
        ProjectTitleInput.SelectAll();
    }

    private void ProjectList_OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isRefreshingList) return;

        if (ProjectList.SelectedItem is ProjectListItem item)
        {
            OpenProjectDetail(item.Id);
        }
        else
        {
            _selectedProject = null;
            ProjectDetailPanel.Visibility = Visibility.Collapsed;
            ShowProjectEmptyState(ProjectList.Items.Count > 0 ? "Sélectionne un projet…" : "Aucun projet — clique sur ＋ Nouveau");
        }
    }

    private void OpenProjectDetail(int id)
    {
        var project = _projectRepo.GetById(id);
        if (project is null) return;

        _selectedProject = project;
        SaveActiveItem();
        _isInitializingDetail = true;

        ProjectTitleInput.Text = project.Title;
        ProjectDescriptionInput.Text = project.Description;
        ProjectStatusInput.SelectedIndex = Math.Max(0, Array.IndexOf(StatusOrder, project.Status));
        ProjectDeadlineInput.SelectedDate = project.Deadline;
        UpdateDeadlineWatermark();

        _isInitializingDetail = false;

        RefreshTasks();
        ProjectEmptyState.Visibility = Visibility.Collapsed;
        NextTasksPanel.Visibility = Visibility.Collapsed;
        ProjectDetailPanel.Visibility = Visibility.Visible;
    }

    private void SaveCurrentProject()
    {
        if (_isInitializingDetail || _selectedProject is null) return;

        var title = ProjectTitleInput.Text.Trim();
        if (title.Length == 0) title = _selectedProject.Title;

        var index = ProjectStatusInput.SelectedIndex;
        var status = index >= 0 && index < StatusOrder.Length ? StatusOrder[index] : ProjectStatus.Active;
        var deadline = ProjectDeadlineInput.SelectedDate;

        _projectRepo.Update(_selectedProject.Id, title, ProjectDescriptionInput.Text, status, deadline);
        _selectedProject.Title = title;
        _selectedProject.Description = ProjectDescriptionInput.Text;
        _selectedProject.Status = status;
        _selectedProject.Deadline = deadline;

        RefreshProjects(_selectedProject.Id);
    }

    private void ProjectField_OnLostFocus(object sender, RoutedEventArgs e) => SaveCurrentProject();

    private void ProjectStatusInput_OnSelectionChanged(object sender, SelectionChangedEventArgs e) => SaveCurrentProject();

    // Clears the placeholder text as soon as the user starts typing a new task.
    private void NewTaskInput_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (sender is TextBox { Text: "" } tb) tb.Clear();
    }

    private void ProjectDeadlineInput_OnSelectedDateChanged(object sender, SelectionChangedEventArgs e) {
        UpdateDeadlineWatermark();
        SaveCurrentProject();
    }

    private void ClearProjectDeadlineButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (_selectedProject is null) return;
        ProjectDeadlineInput.SelectedDate = null;
        UpdateDeadlineWatermark();
        SaveCurrentProject();
    }

    // The free "Echeance a definir" watermark element was dropped: the DatePicker carries its own
    // "Selectionner une date" placeholder, so keeping a second label produced an overprinted jumble. With the
    // control gone it only refreshes the Nouveau « échéance … » after the title, at its call sites (load,
    // date-change, clear).
    private void UpdateDeadlineWatermark() => UpdateProjectDeadlineLabel();

    private void DeleteProjectButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (_selectedProject is null) return;
        if (!ConfirmDelete.ToBin($"Supprimer le projet « {_selectedProject.Title} » et ses tâches ?", "PersonalProject", _selectedProject.Id)) return;

        _selectedProject = null;
        ProjectDetailPanel.Visibility = Visibility.Collapsed;
        RefreshProjects();
    }

    private void RefreshTasks()
    {
        if (_selectedProject is null) return;
        TaskList.ItemsSource = _taskRepo.GetByProject(_selectedProject.Id);
    }

    // Enter in the field adds, like the button next to it: a list is typed one line after the other.
    private void NewTaskInput_OnKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key != System.Windows.Input.Key.Enter) return;
        AddTaskButton_OnClick(sender, e);
        e.Handled = true;
    }

    private void NewStepInput_OnKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key != System.Windows.Input.Key.Enter) return;
        AddStepButton_OnClick(sender, e);
        e.Handled = true;
    }

    private void AddTaskButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (_selectedProject is null) return;

        var text = NewTaskInput.Text.Trim();
        if (text.Length == 0) return;

        // After the highest one, not at the count: once a task is deleted the count is an order already taken.
        var existing = _taskRepo.GetByProject(_selectedProject.Id);
        var nextOrder = existing.Count == 0 ? 0 : existing.Max(t => t.SortOrder) + 1;
        _taskRepo.Add(new ProjectTask { ProjectId = _selectedProject.Id, Text = text, SortOrder = nextOrder });

        NewTaskInput.Clear();
        RefreshTasks();
        RefreshProjects(_selectedProject.Id);
    }

    private void TaskCheck_OnClick(object sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox { Tag: int id } checkBox) return;

        _taskRepo.SetDone(id, checkBox.IsChecked == true);
        if (_selectedProject is not null) RefreshProjects(_selectedProject.Id);
        RefreshTasks();
    }

    private void TaskText_OnLostFocus(object sender, RoutedEventArgs e)
    {
        if (sender is not TextBox { Tag: int id } textBox) return;
        if (string.IsNullOrWhiteSpace(textBox.Text))
        {
            // An emptied line is removed (to the bin, as with ×), not kept as a blank task. Deferred: the list is
            // rebuilt under the box that is losing the focus.
            Dispatcher.BeginInvoke(() => DeleteTaskButton_OnClick(new Button { Tag = id }, e));
            return;
        }
        _taskRepo.UpdateText(id, textBox.Text);
    }

    // Alt+↑ / Alt+↓ in a task's line moves it up or down; the focus stays in it.
    private void TaskText_OnPreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (sender is not TextBox { Tag: int id } textBox || _selectedProject is null || MoveDelta(e) is not { } delta) return;
        e.Handled = true;
        if (!string.IsNullOrWhiteSpace(textBox.Text)) _taskRepo.UpdateText(id, textBox.Text);
        var order = LineOrder.Move(_taskRepo.GetByProject(_selectedProject.Id).Select(t => t.Id).ToList(), id, delta);
        if (order is null) return;
        _taskRepo.SetOrder(order);
        RefreshTasks();
        FocusLine(TaskList, id, textBox.CaretIndex);
    }

    // Alt+↑ → -1, Alt+↓ → +1 (Alt makes WPF report the arrow as a system key); null for any other key.
    private static int? MoveDelta(System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key != System.Windows.Input.Key.System) return null;
        return e.SystemKey switch
        {
            System.Windows.Input.Key.Up => -1,
            System.Windows.Input.Key.Down => 1,
            _ => null,
        };
    }

    // Once the list is drawn again: the focus back in the moved line, the caret where it was.
    private void FocusLine(ItemsControl list, int id, int caret) =>
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, () =>
        {
            if (FindLineBox(list, id) is not { } box) return;
            box.Focus();
            box.CaretIndex = Math.Min(caret, box.Text.Length);
        });

    private static TextBox? FindLineBox(DependencyObject root, int id)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is TextBox { Tag: int tag } box && tag == id) return box;
            if (FindLineBox(child, id) is { } found) return found;
        }
        return null;
    }

    private void DeleteTaskButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: int id }) return;

        new AkashicBin(new SqliteConnectionFactory()).Put("ProjectTask", id); // to the bin, without a question (one line)
        RefreshTasks();
        if (_selectedProject is not null) RefreshProjects(_selectedProject.Id);
    }

    // ----- Transitions -----

    private void RefreshTransitions(int? selectId = null)
    {
        _isRefreshingList = true;

        var items = _transitionRepo.GetAll().Select(transition =>
        {
            var steps = _stepRepo.GetByTransition(transition.Id);
            var done = steps.Count(s => s.IsDone);
            var percent = steps.Count == 0 ? 0 : (int)Math.Round(100.0 * done / steps.Count);
            var progressText = steps.Count == 0 ? "Aucune étape" : $"{done}/{steps.Count} étapes";
            return new TransitionListItem(transition.Id, transition.Title, percent, progressText, transition.ShowOnDesktop);
        }).ToList();

        TransitionListBox.ItemsSource = items;

        if (selectId is { } id)
        {
            TransitionListBox.SelectedItem = items.FirstOrDefault(i => i.Id == id);
        }

        // Auto-select the first item when nothing is selected/persisted, so the detail panel
        // fills the column instead of leaving ~80% of the screen empty (Doctrine §1). Done while
        // still guarded to avoid a redundant double-fire through SelectionChanged.
        var autoSelectFirst = selectId is null && _selectedTransition is null && items.Count > 0;
        if (autoSelectFirst)
        {
            TransitionListBox.SelectedItem = items[0];
        }

        _isRefreshingList = false;

        if (autoSelectFirst)
        {
            OpenTransitionDetail(items[0].Id);
        }
        else if (items.Count == 0)
        {
            _selectedTransition = null;
            TransitionDetailPanel.Visibility = Visibility.Collapsed;
            ShowTransitionEmptyState("Aucune transition — clique sur ＋ Nouveau");
        }
        else if (_selectedTransition is null)
        {
            ShowTransitionEmptyState("Sélectionne une transition…");
        }
    }

    private void ShowTransitionEmptyState(string text)
    {
        TransitionEmptyStateText.Text = text;
        TransitionEmptyState.Visibility = Visibility.Visible;
    }

    private void NewTransitionButton_OnClick(object sender, RoutedEventArgs e)
    {
        var id = _transitionRepo.Add(new Transition { Title = "Nouvelle transition", CreatedAt = DateTime.Now });

        RefreshTransitions(id);
        OpenTransitionDetail(id);
        TransitionTitleInput.Focus();
        TransitionTitleInput.SelectAll();
    }

    private void TransitionListBox_OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isRefreshingList) return;

        if (TransitionListBox.SelectedItem is TransitionListItem item)
        {
            OpenTransitionDetail(item.Id);
        }
        else
        {
            _selectedTransition = null;
            SaveActiveItem();
            TransitionDetailPanel.Visibility = Visibility.Collapsed;
            ShowTransitionEmptyState(TransitionListBox.Items.Count > 0 ? "Sélectionne une transition…" : "Aucune transition — clique sur ＋ Nouveau");
        }
    }

    private void OpenTransitionDetail(int id)
    {
        var transition = _transitionRepo.GetById(id);
        if (transition is null) return;

        _selectedTransition = transition;
        SaveActiveItem();
        _isInitializingDetail = true;

        TransitionTitleInput.Text = transition.Title;
        TransitionDescriptionInput.Text = transition.Description;
        TransitionCurrentStateInput.Text = transition.CurrentState;
        TransitionDesiredStateInput.Text = transition.DesiredState;
        TransitionNotesInput.Text = transition.Notes;
        TransitionResourcesInput.Text = transition.Resources;
        ShowOnDesktopInput.IsChecked = transition.ShowOnDesktop;
        ReminderTextInput.Text = transition.ReminderText;

        _isInitializingDetail = false;

        RefreshSteps();
        TransitionEmptyState.Visibility = Visibility.Collapsed;
        TransitionDetailPanel.Visibility = Visibility.Visible;
    }

    private void SaveCurrentTransition()
    {
        if (_isInitializingDetail || _selectedTransition is null) return;

        var title = TransitionTitleInput.Text.Trim();
        if (title.Length == 0) title = _selectedTransition.Title;

        _transitionRepo.Update(
            _selectedTransition.Id,
            title,
            TransitionDescriptionInput.Text,
            TransitionCurrentStateInput.Text,
            TransitionDesiredStateInput.Text,
            TransitionNotesInput.Text,
            TransitionResourcesInput.Text,
            ReminderTextInput.Text,
            ShowOnDesktopInput.IsChecked == true);

        _selectedTransition.Title = title;
        RefreshTransitions(_selectedTransition.Id);
    }

    private void TransitionField_OnLostFocus(object sender, RoutedEventArgs e) => SaveCurrentTransition();

    private void ShowOnDesktopInput_OnClick(object sender, RoutedEventArgs e)
    {
        SaveCurrentTransition();
        (Application.Current.MainWindow as MainWindow)?.OnTransitionDesktopChanged(ShowOnDesktopInput.IsChecked == true);
    }

    private void DeleteTransitionButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (_selectedTransition is null) return;
        if (!ConfirmDelete.ToBin($"Supprimer la transition « {_selectedTransition.Title} » et ses étapes ?", "Transition", _selectedTransition.Id)) return;

        _selectedTransition = null;
        TransitionDetailPanel.Visibility = Visibility.Collapsed;
        RefreshTransitions();
    }

    private void RefreshSteps()
    {
        if (_selectedTransition is null) return;

        var steps = _stepRepo.GetByTransition(_selectedTransition.Id);
        StepList.ItemsSource = steps;

        var done = steps.Count(s => s.IsDone);
        TransitionProgressBar.Value = steps.Count == 0 ? 0 : 100.0 * done / steps.Count;
        TransitionProgressText.Text = steps.Count == 0 ? "Aucune étape" : $"{done}/{steps.Count} étapes";
        StepHistoryText.Text = LineOrder.StepHistory(steps);
        StepHistoryText.Visibility = StepHistoryText.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

        // Nouveau: the steps as stops on the road, filled up to the current one (the first not done).
        var current = steps.ToList().FindIndex(s => !s.IsDone);
        StepStops.ItemsSource = steps.Select((s, i) => new StepStop(s.Text, s.IsDone ? 2 : i == current ? 1 : 0)).ToList();
        var reached = steps.Count == 0 ? 0 : current < 0 ? 1.0 : (current + 0.5) / steps.Count;
        RoadDoneColumn.Width = new GridLength(reached, GridUnitType.Star);
        RoadLeftColumn.Width = new GridLength(1 - reached, GridUnitType.Star);
        CurrentStepHeader.Text = steps.Count == 0 ? "ÉTAPES"
            : current < 0 ? "ÉTAPES · TOUTES FAITES"
            : "ÉTAPE EN COURS · " + steps[current].Text.ToUpper(System.Globalization.CultureInfo.GetCultureInfo("fr-FR"));
    }

    private void AddStepButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (_selectedTransition is null) return;

        var text = NewStepInput.Text.Trim();
        if (text.Length == 0) return;

        var existingSteps = _stepRepo.GetByTransition(_selectedTransition.Id);
        var nextOrder = existingSteps.Count == 0 ? 0 : existingSteps.Max(s => s.SortOrder) + 1;
        _stepRepo.Add(new TransitionStep { TransitionId = _selectedTransition.Id, Text = text, SortOrder = nextOrder });

        NewStepInput.Clear();
        RefreshSteps();
        RefreshTransitions(_selectedTransition.Id);
    }

    private void StepCheck_OnClick(object sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox { Tag: int id } checkBox) return;

        _stepRepo.SetDone(id, checkBox.IsChecked == true);
        if (_selectedTransition is not null) RefreshTransitions(_selectedTransition.Id);
        RefreshSteps();
    }

    // A click on « fait le … » opens a calendar under it; the day picked replaces the recorded one.
    private void StepDate_OnClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (sender is not TextBlock { Tag: int id, DataContext: TransitionStep step } label || step.DoneAt is not { } doneAt) return;

        var calendar = new System.Windows.Controls.Calendar
        {
            SelectedDate = doneAt.Date, DisplayDate = doneAt.Date, DisplayDateEnd = doneAt.Date > DateTime.Today ? doneAt.Date : DateTime.Today,
            Language = System.Windows.Markup.XmlLanguage.GetLanguage("fr-FR")
        };
        var popup = new System.Windows.Controls.Primitives.Popup
        {
            Child = calendar, PlacementTarget = label, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom,
            StaysOpen = false, AllowsTransparency = true
        };
        calendar.SelectedDatesChanged += (_, _) =>
        {
            if (calendar.SelectedDate is not { } picked) return;
            popup.IsOpen = false;
            if (picked.Date == doneAt.Date) return;
            _stepRepo.SetDoneAt(id, picked);
            RefreshSteps();
        };
        popup.IsOpen = true;
        e.Handled = true;
    }

    private void StepText_OnLostFocus(object sender, RoutedEventArgs e)
    {
        if (sender is not TextBox { Tag: int id } textBox) return;
        if (string.IsNullOrWhiteSpace(textBox.Text))
        {
            // An emptied step is removed (to the bin, as with ×), not kept blank.
            Dispatcher.BeginInvoke(() => DeleteStepButton_OnClick(new Button { Tag = id }, e));
            return;
        }
        _stepRepo.UpdateText(id, textBox.Text);
    }

    // Alt+↑ / Alt+↓ in a step's line moves it up or down; the focus stays in it.
    private void StepText_OnPreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (sender is not TextBox { Tag: int id } textBox || _selectedTransition is null || MoveDelta(e) is not { } delta) return;
        e.Handled = true;
        if (!string.IsNullOrWhiteSpace(textBox.Text)) _stepRepo.UpdateText(id, textBox.Text);
        var order = LineOrder.Move(_stepRepo.GetByTransition(_selectedTransition.Id).Select(s => s.Id).ToList(), id, delta);
        if (order is null) return;
        _stepRepo.SetOrder(order);
        RefreshSteps();
        FocusLine(StepList, id, textBox.CaretIndex);
    }

    private void DeleteStepButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: int id }) return;

        new AkashicBin(new SqliteConnectionFactory()).Put("TransitionStep", id); // to the bin, without a question (one line)
        RefreshSteps();
        if (_selectedTransition is not null) RefreshTransitions(_selectedTransition.Id);
    }
}
