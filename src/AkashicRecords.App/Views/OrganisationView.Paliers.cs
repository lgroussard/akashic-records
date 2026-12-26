using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using AkashicRecords.Domain;
using AkashicRecords.Infrastructure.Persistence;

namespace AkashicRecords.App.Views;

// Organisation, the frame it gives: a project cut into stages (the whole on top, below it only the stage being worked on,
// the next task marked) and a transition's levels (held since when, the current one, those ahead). The rules are in
// Domain/ProjectStages and Domain/Paliers, the same as the phone's.
public partial class OrganisationView
{
    // ---- Colours: one set of keys for both looks ----

    private static readonly (string Key, string Nouveau, string Classique)[] OrgBrushes =
    [
        ("Org.Ink", "Rd.Ink", "TextBrush"), ("Org.Muted", "Rd.InkMuted", "TextMutedBrush"),
        ("Org.Surface", "Rd.Surface", "Surface2Brush"), ("Org.Line", "Rd.Line", "AppBorderBrush"),
        ("Org.Fill", "Rd.Accent", "AccentBrush"), ("Org.OnFill", "Rd.OnAccent", "TextBrush"),
        ("Org.Tint", "Rd.Org.ReminderBg", "AccentSoftBrush"), ("Org.TintLine", "Rd.Org.ReminderLine", "AccentBrush"),
        ("Org.TintInk", "Rd.Org.ReminderInk", "TextBrush"), ("Org.Track", "Rd.Org.Track", "Surface3Brush"),
        ("Org.Ring", "Rd.InkFaint", "TextFaintBrush"),
    ];

    private void SetOrgBrushes(bool isNew)
    {
        foreach (var (key, nouveau, classique) in OrgBrushes)
            StyleRoot.Resources[key] = StyleRoot.TryFindResource(isNew ? nouveau : classique) ?? Brushes.Gray;
        StyleRoot.Resources["Org.Mono"] = isNew ? StyleRoot.TryFindResource("Rd.Font.Mono") ?? FontFamily : FontFamily;
        StyleRoot.Resources["Org.Sans"] = isNew ? StyleRoot.TryFindResource("Rd.Font.Sans") ?? FontFamily : FontFamily;
    }

    private static T Styled<T>(T element, DependencyProperty property, string key) where T : FrameworkElement
    {
        element.SetResourceReference(property, key);
        return element;
    }

    private static TextBlock Label(string text, string ink = "Org.Muted", double size = 13, bool bold = false)
    {
        var label = Styled(new TextBlock { Text = text, FontSize = size, TextWrapping = TextWrapping.Wrap }, TextBlock.ForegroundProperty, ink);
        if (bold) label.FontWeight = FontWeights.SemiBold;
        return label;
    }

    private Button Pill(string text, Action click, bool on = false)
    {
        var pill = new Button { Content = text, Style = (Style)Resources["OrgPillStyle"], Tag = on ? "on" : null };
        pill.Click += (_, _) => click();
        return pill;
    }

    private Button Quiet(string text, string tip, Action click)
    {
        var link = new Button { Content = text, Style = (Style)Resources["OrgQuietStyle"], ToolTip = tip };
        link.Click += (_, _) => click();
        return link;
    }

    private static FrameworkElement Bar(double share)
    {
        var bar = new Grid { Height = 5, Margin = new Thickness(0, 6, 0, 0) };
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(share, GridUnitType.Star) });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1 - share, GridUnitType.Star) });
        var track = Styled(new Border { CornerRadius = new CornerRadius(2.5) }, Border.BackgroundProperty, "Org.Track");
        Grid.SetColumnSpan(track, 2);
        bar.Children.Add(track);
        bar.Children.Add(Styled(new Border { CornerRadius = new CornerRadius(2.5) }, Border.BackgroundProperty, "Org.Fill"));
        return bar;
    }

    // ---- A project: its stages, and the tasks of the one on show ----

    /// <summary>A task as its row shows it (settable: the row's box and field bind both ways).</summary>
    private sealed class TaskLine
    {
        public int Id { get; init; }
        public string Text { get; set; } = "";
        public bool IsDone { get; set; }
        public bool IsNext { get; init; }
        public string Note { get; init; } = "";
    }

    private int? _shownStageId; // the stage whose tasks are listed; null: a project without stages
    private bool _stagePicked;  // picked by hand: it stays on show; otherwise the current one is
    private bool? _projectDetailsOpen; // null: not folded or unfolded by hand yet

    private List<int> ShownTaskIds() => TaskList.Items.OfType<TaskLine>().Select(t => t.Id).ToList();

    private void RefreshTasks()
    {
        if (_selectedProject is null) return;
        var lines = _taskRepo.GetByProject(_selectedProject.Id);
        var stages = ProjectStages.Of(lines);
        var current = ProjectStages.Current(stages);

        if (_shownStageId is null || stages.All(s => s.Head.Id != _shownStageId)) _stagePicked = false;
        var shown = stages.Count == 0 ? -1
            : _stagePicked ? stages.FindIndex(s => s.Head.Id == _shownStageId)
            : current < 0 ? stages.Count - 1 : current;
        _shownStageId = shown < 0 ? null : stages[shown].Head.Id;

        BuildStageCards(stages, current, shown);
        StageHead.Visibility = shown < 0 ? Visibility.Collapsed : Visibility.Visible;
        TasksHeader.Visibility = shown < 0 ? Visibility.Visible : Visibility.Collapsed;
        if (shown >= 0)
        {
            StageNumber.Text = $"ÉTAPE {shown + 1}";
            if (!StageTitleInput.IsKeyboardFocusWithin) StageTitleInput.Text = stages[shown].Head.Text;
            StageSoonerButton.Visibility = shown > 0 ? Visibility.Visible : Visibility.Collapsed;
            StageLaterButton.Visibility = shown < stages.Count - 1 ? Visibility.Visible : Visibility.Collapsed;
        }

        // What is left first, then what is done with its day.
        var tasks = shown < 0 ? ProjectStages.Tasks(lines) : stages[shown].Tasks.ToList();
        var next = ProjectStages.Next(lines)?.Id;
        TaskList.ItemsSource = tasks.Where(t => !t.IsDone).Concat(tasks.Where(t => t.IsDone)).Select(t => new TaskLine
        {
            Id = t.Id, Text = t.Text, IsDone = t.IsDone, IsNext = t.Id == next,
            Note = t.Id == next ? "LA PROCHAINE" : t.IsDone && t.DoneAt is { } d ? ShortDays.ShortDay(d) : "",
        }).ToList();
        UncutHint.Visibility = shown >= 0 && tasks.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        var all = ProjectStages.Tasks(lines);
        var finished = stages.Count > 0 ? current < 0 : all.Count > 0 && all.All(t => t.IsDone);
        FinishRow.Visibility = finished && _selectedProject.Status == ProjectStatus.Active ? Visibility.Visible : Visibility.Collapsed;
        RefreshProjectFold(all.Count > 0 || stages.Count > 0);
    }

    private void BuildStageCards(List<ProjectStage> stages, int current, int shown)
    {
        StageCards.Children.Clear();
        StageCards.Visibility = stages.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        StageCards.Columns = Math.Clamp(stages.Count, 2, 4);
        for (var i = 0; i < stages.Count; i++)
        {
            var stage = stages[i];
            var content = new StackPanel();
            var number = Label($"ÉTAPE {i + 1}" + (stage.IsFinished ? " · FINIE" : i == current ? " · TU ES LÀ" : ""), i == current || stage.IsFinished ? "Org.TintInk" : "Org.Muted", 12);
            Styled(number, TextBlock.FontFamilyProperty, "Org.Mono");
            content.Children.Add(number);
            content.Children.Add(Label(stage.Head.Text, i == current || stage.IsFinished ? "Org.Ink" : "Org.Muted", 15, bold: true));
            var progress = Label(stage.IsUncut ? "pas découpé" : $"{stage.Done} sur {stage.Tasks.Count}");
            progress.Margin = new Thickness(0, 10, 0, 0);
            content.Children.Add(progress);
            if (!stage.IsUncut) content.Children.Add(Bar((double)stage.Done / stage.Tasks.Count));

            var card = new Border
            {
                Child = content, CornerRadius = new CornerRadius(12), Padding = new Thickness(14, 12, 14, 14), Margin = new Thickness(6),
                BorderThickness = new Thickness(i == shown ? 2 : 1), MinHeight = 104, Cursor = Cursors.Hand, Focusable = true,
                Opacity = stage.IsUncut && i != shown ? 0.85 : 1, ToolTip = "Voir les tâches de cette étape",
            };
            Styled(card, Border.BackgroundProperty, "Org.Surface");
            Styled(card, Border.BorderBrushProperty, i == shown ? "Org.Fill" : "Org.Line");
            var id = stage.Head.Id;
            void Show() { _shownStageId = id; _stagePicked = true; RefreshTasks(); }
            card.MouseLeftButtonUp += (_, _) => Show();
            card.KeyDown += (_, e) => { if (e.Key is Key.Enter or Key.Space) { Show(); e.Handled = true; } };
            System.Windows.Automation.AutomationProperties.SetName(card, $"Étape {i + 1} : {stage.Head.Text}, {stage.Progress}");
            StageCards.Children.Add(card);
        }
    }

    // « ＋ Étape »: a new last stage, its name ready to be typed. The first one takes in the tasks already there.
    private void AddStageButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (_selectedProject is null) return;
        var lines = _taskRepo.GetByProject(_selectedProject.Id);
        _shownStageId = _taskRepo.Add(new ProjectTask
        {
            ProjectId = _selectedProject.Id, Text = "Nouvelle étape", IsStage = true,
            SortOrder = lines.Count == 0 ? 0 : lines.Max(t => t.SortOrder) + 1,
        });
        _stagePicked = true;
        RefreshTasks();
        RefreshProjects(_selectedProject.Id);
        StageTitleInput.Focus();
        StageTitleInput.SelectAll();
    }

    private void SaveStageTitle()
    {
        if (_shownStageId is not { } id || string.IsNullOrWhiteSpace(StageTitleInput.Text)) return;
        _taskRepo.UpdateText(id, StageTitleInput.Text.Trim());
    }

    private void StageTitleInput_OnLostFocus(object sender, RoutedEventArgs e)
    {
        SaveStageTitle();
        // Deferred: a click on another card must land before the cards are built again.
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, RefreshTasks);
    }

    private void StageTitleInput_OnKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        NewTaskInput.Focus();
    }

    private void StageSoonerButton_OnClick(object sender, RoutedEventArgs e) => MoveStage(-1);
    private void StageLaterButton_OnClick(object sender, RoutedEventArgs e) => MoveStage(1);

    private void MoveStage(int delta)
    {
        if (_selectedProject is null || _shownStageId is not { } id) return;
        var stages = ProjectStages.Of(_taskRepo.GetByProject(_selectedProject.Id));
        // The tasks that have no stage of their own live in the first one: settled there before another takes its place.
        foreach (var task in stages.SelectMany(s => s.Tasks.Where(t => t.StageId != s.Head.Id).Select(t => (Task: t, Stage: s.Head.Id))))
            _taskRepo.SetStage(task.Task.Id, task.Stage);
        if (LineOrder.Move(stages.Select(s => s.Head.Id).ToList(), id, delta) is not { } order) return;
        _taskRepo.SetOrder(order);
        _stagePicked = true;
        RefreshTasks();
        RefreshProjects(_selectedProject.Id);
    }

    private void DeleteStageButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (_selectedProject is null || _shownStageId is not { } id) return;
        var stages = ProjectStages.Of(_taskRepo.GetByProject(_selectedProject.Id));
        if (stages.FirstOrDefault(s => s.Head.Id == id) is not { } stage) return;
        // The last stage left: only the cutting goes, its tasks stay as the project's plain list.
        if (stages.Count == 1) foreach (var task in stage.Tasks) _taskRepo.SetStage(task.Id, null);
        else foreach (var task in stage.Tasks.Where(t => t.StageId != id)) _taskRepo.SetStage(task.Id, id);
        var what = stage.IsUncut ? "" : stages.Count == 1 ? " Ses tâches restent dans le projet." : " Ses tâches partent avec elle.";
        if (!ConfirmDelete.ToBin($"Supprimer l'étape « {stage.Head.Text} » ?{what}", "ProjectTask", id)) { RefreshTasks(); return; }
        _shownStageId = null;
        RefreshTasks();
        RefreshProjects(_selectedProject.Id);
    }

    private void FinishProjectButton_OnClick(object sender, RoutedEventArgs e)
    {
        ProjectStatusInput.SelectedIndex = Array.IndexOf(StatusOrder, ProjectStatus.Done); // saved by its handler
        RefreshTasks();
    }

    // The fold: open at first only when the details are all there is to see (a project kept as a note).
    private void RefreshProjectFold(bool hasTasks)
    {
        if (_selectedProject is null) return;
        var holds = new List<string>();
        if (!string.IsNullOrWhiteSpace(ProjectDescriptionInput.Text)) holds.Add("description");
        if (ProjectDeadlineInput.SelectedDate is not null) holds.Add("échéance");
        var open = _projectDetailsOpen ?? (!hasTasks && holds.Contains("description"));
        ProjectDetails.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        ProjectDetailsFold.Content = FoldText(open, holds);
    }

    private static string FoldText(bool open, List<string> holds) =>
        (open ? "▾  Détails" : "▸  Détails") + (!open && holds.Count > 0 ? " : " + string.Join(", ", holds) : "");

    private void ProjectDetailsFold_OnClick(object sender, RoutedEventArgs e)
    {
        _projectDetailsOpen = ProjectDetails.Visibility != Visibility.Visible;
        RefreshTasks();
    }

    // ---- A transition: its levels ----

    private bool? _transitionDetailsOpen;

    /// <summary>« Au travail, depuis 3 semaines », under the transition's title in the list.</summary>
    private static string WhereOf(IReadOnlyList<TransitionStep> steps)
    {
        if (steps.Count == 0) return "Aucun palier";
        if (Paliers.Current(steps) is not { } current) return "Tous les paliers sont tenus";
        var since = Paliers.ForHowLong(Paliers.StartedAt(steps, current), DateTime.Now);
        return since.Length > 0 ? $"{current.Text}, {since}" : current.Text;
    }

    private void RefreshSteps()
    {
        if (_selectedTransition is null) return;
        var steps = _stepRepo.GetByTransition(_selectedTransition.Id);
        var current = Paliers.Current(steps);
        PalierList.Children.Clear();
        for (var i = 0; i < steps.Count; i++) PalierList.Children.Add(BuildPalier(steps, steps[i], steps[i].Id == current?.Id, i == steps.Count - 1));
        RefreshTransitionFold(steps.Count > 0);
    }

    private UIElement BuildPalier(IReadOnlyList<TransitionStep> steps, TransitionStep step, bool isCurrent, bool isLast)
    {
        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(36) });
        row.ColumnDefinitions.Add(new ColumnDefinition());

        // The line down to the next level, then the stop on it.
        if (!isLast)
            row.Children.Add(Styled(new Rectangle { Width = 2, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(10, 24, 0, -2) }, Shape.FillProperty, "Org.Track"));
        if (isCurrent && steps[0].Id != step.Id) // its stop sits lower, on the card: the line reaches it
            row.Children.Add(Styled(new Rectangle { Width = 2, Height = 14, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(10, -2, 0, 0) }, Shape.FillProperty, "Org.Track"));
        var dot = new Border
        {
            Width = 22, Height = 22, CornerRadius = new CornerRadius(11), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
            BorderThickness = new Thickness(isCurrent ? 6 : 2), Margin = new Thickness(0, isCurrent ? 12 : 2, 0, 0), Cursor = Cursors.Hand,
            ToolTip = step.IsDone ? "Revenir à ce palier" : "Ce palier est tenu",
        };
        Styled(dot, Border.BackgroundProperty, step.IsDone ? "Org.Fill" : "Org.Surface");
        Styled(dot, Border.BorderBrushProperty, step.IsDone || isCurrent ? "Org.Fill" : "Org.Ring");
        if (step.IsDone)
        {
            var tick = Label("✓", "Org.OnFill", 12, bold: true);
            tick.HorizontalAlignment = HorizontalAlignment.Center;
            tick.VerticalAlignment = VerticalAlignment.Center;
            dot.Child = tick;
        }
        dot.MouseLeftButtonUp += (_, _) => HoldStep(step.Id, !step.IsDone);
        row.Children.Add(dot);

        // The name, edited in place; × on its right.
        var name = new TextBox
        {
            Text = step.Text, Tag = step.Id, FontSize = 15, FontWeight = isCurrent ? FontWeights.SemiBold : FontWeights.Normal, TextWrapping = TextWrapping.Wrap,
            ToolTip = "Alt+↑ / Alt+↓ : déplacer le palier",
        };
        name.SetResourceReference(StyleProperty, "OrgRowTextStyle");
        name.SetResourceReference(ForegroundProperty, step.IsDone || isCurrent ? "Org.Ink" : "Org.Muted");
        name.LostFocus += StepText_OnLostFocus;
        name.PreviewKeyDown += StepText_OnPreviewKeyDown;
        var remove = new Button { Content = "×", ToolTip = "Retirer le palier", VerticalAlignment = VerticalAlignment.Top };
        remove.SetResourceReference(StyleProperty, "OrgRowDeleteStyle");
        remove.Click += (_, _) => DeleteStep(step.Id);
        var head = new DockPanel();
        DockPanel.SetDock(remove, Dock.Right);
        head.Children.Add(remove);
        head.Children.Add(name);
        var content = new StackPanel();
        content.Children.Add(head);

        var now = DateTime.Now;
        if (step.IsDone)
        {
            if (Paliers.HeldSince(step.DoneAt, now) is { Length: > 0 } held)
            {
                var since = Label(held);
                since.HorizontalAlignment = HorizontalAlignment.Left;
                since.Cursor = Cursors.Hand;
                since.ToolTip = "Cliquer pour changer la date";
                since.MouseLeftButtonUp += (_, e) => { PickHeldDay(since, step); e.Handled = true; };
                content.Children.Add(since);
            }
        }
        else if (isCurrent) AddCurrentPalier(content, steps, step, now);
        else if (step.IsFact) content.Children.Add(Label("fait à cocher quand il est arrivé"));

        FrameworkElement body = content;
        if (isCurrent)
        {
            var card = new Border { Child = content, CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(1), Padding = new Thickness(14, 11, 12, 12) };
            Styled(card, Border.BackgroundProperty, "Org.Tint");
            body = Styled(card, Border.BorderBrushProperty, "Org.TintLine");
        }
        body.Margin = new Thickness(0, 0, 0, isLast ? 8 : 20);
        Grid.SetColumn(body, 1);
        row.Children.Add(body);
        return row;
    }

    private void AddCurrentPalier(StackPanel content, IReadOnlyList<TransitionStep> steps, TransitionStep step, DateTime now)
    {
        var since = Paliers.ForHowLong(Paliers.StartedAt(steps, step), now);
        content.Children.Add(Label("en ce moment" + (since.Length > 0 ? ", " + since : ""), "Org.TintInk"));

        var effort = Paliers.EffortLabel(step.Effort);
        var kind = new WrapPanel { Margin = new Thickness(-6, 4, 0, 0) };
        kind.Children.Add(Quiet(step.IsFact ? "Fait ⇄" : "Habitude ⇄",
            step.IsFact ? "Un fait : coché une fois arrivé, jamais demandé. Cliquer pour en faire une habitude."
                        : "Une habitude : l'appli demande de temps en temps si tu dois encore y penser. Cliquer pour en faire un fait.",
            () => { _stepRepo.SetFact(step.Id, !step.IsFact); RefreshSteps(); }));
        if (!step.IsFact && effort.Length > 0)
        {
            var label = Label(effort, "Org.TintInk");
            label.VerticalAlignment = VerticalAlignment.Center;
            kind.Children.Add(label);
        }
        content.Children.Add(kind);

        var isLast = steps.LastOrDefault(s => !s.IsDone)?.Id == step.Id;
        var next = isLast ? null : steps.SkipWhile(s => s.Id != step.Id).Skip(1).FirstOrDefault(s => !s.IsDone);
        var actions = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
        void Add(Button pill) { pill.Margin = new Thickness(0, 0, 8, 6); actions.Children.Add(pill); }
        switch (Paliers.Offer(step, now))
        {
            case PalierOffer.Next:
                content.Children.Add(Label(next is null ? "Deux fois de suite que tu n'y penses plus. Il est tenu ?" : $"Deux fois de suite que tu n'y penses plus. On passe à « {next.Text} » ?", "Org.TintInk", bold: true));
                Add(Pill("Oui", () => HoldStep(step.Id, true)));
                Add(Pill("Pas encore", () => Decline(step)));
                break;
            case PalierOffer.Split:
                content.Children.Add(Label("Il te demande un effort depuis deux mois. Le couper en plus petit ?", "Org.TintInk", bold: true));
                Add(Pill("Ajouter un palier avant", () => SplitStep(step)));
                Add(Pill("Le garder comme ça", () => Decline(step)));
                break;
            default:
                if (step.IsFact) Add(Pill("C'est fait", () => HoldStep(step.Id, true)));
                else
                {
                    for (var i = 0; i < Paliers.Answers.Length; i++)
                    {
                        var answer = i;
                        Add(Pill(Paliers.Answers[i], () => AnswerStep(step, answer), on: step.Effort == i));
                    }
                    Add(Pill(next is null ? "C'est naturel" : "C'est naturel, je passe au suivant", () => HoldStep(step.Id, true)));
                }
                break;
        }
        content.Children.Add(actions);
    }

    // Held, or back to it: neither is a failure, the dates just follow.
    private void HoldStep(int id, bool held)
    {
        _stepRepo.SetDone(id, held);
        _stepRepo.ClearMisses();
        AfterStepChange();
    }

    private void AnswerStep(TransitionStep step, int effort)
    {
        Paliers.Answer(step, effort, DateTime.Now);
        _stepRepo.SaveAsk(step);
        _stepRepo.ClearMisses();
        AfterStepChange();
    }

    private void Decline(TransitionStep step)
    {
        Paliers.Decline(step, DateTime.Now);
        _stepRepo.SaveAsk(step);
        AfterStepChange();
    }

    /// <summary>A level was answered or moved from the desktop card: the page on screen follows.</summary>
    public void RefreshPaliers()
    {
        if (_selectedTransition is null || SyncedFormSnapshot.Focused(this)?.Tag is int) return; // not under a name being typed
        RefreshSteps();
        RefreshTransitions(_selectedTransition.Id);
    }

    private void AfterStepChange()
    {
        RefreshSteps();
        if (_selectedTransition is not null) RefreshTransitions(_selectedTransition.Id);
        (Application.Current.MainWindow as MainWindow)?.OnPaliersChanged();
    }

    // « Couper en plus petit »: an easier level put just before the current one, its name ready to be typed.
    private void SplitStep(TransitionStep step)
    {
        if (_selectedTransition is null) return;
        Paliers.Decline(step, DateTime.Now);
        _stepRepo.SaveAsk(step);
        var ids = _stepRepo.GetByTransition(_selectedTransition.Id).Select(s => s.Id).ToList();
        var id = _stepRepo.Add(new TransitionStep { TransitionId = _selectedTransition.Id, Text = "Plus petit palier", SortOrder = ids.Count });
        ids.Insert(Math.Max(0, ids.IndexOf(step.Id)), id);
        _stepRepo.SetOrder(ids);
        AfterStepChange();
        FocusLine(PalierList, id, 0);
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, () => FindLineBox(PalierList, id)?.SelectAll());
    }

    // A calendar under « depuis septembre »; the day picked replaces the recorded one.
    private void PickHeldDay(FrameworkElement label, TransitionStep step)
    {
        if (step.DoneAt is not { } doneAt) return;
        var calendar = new System.Windows.Controls.Calendar
        {
            SelectedDate = doneAt.Date, DisplayDate = doneAt.Date, DisplayDateEnd = doneAt.Date > DateTime.Today ? doneAt.Date : DateTime.Today,
            Language = System.Windows.Markup.XmlLanguage.GetLanguage("fr-FR"),
        };
        var popup = new Popup { Child = calendar, PlacementTarget = label, Placement = PlacementMode.Bottom, StaysOpen = false, AllowsTransparency = true };
        calendar.SelectedDatesChanged += (_, _) =>
        {
            if (calendar.SelectedDate is not { } picked) return;
            popup.IsOpen = false;
            if (picked.Date == doneAt.Date) return;
            _stepRepo.SetDoneAt(step.Id, picked);
            AfterStepChange();
        };
        popup.IsOpen = true;
    }

    private void RefreshTransitionFold(bool hasSteps)
    {
        var holds = new List<string>();
        void Holds(TextBox box, string what) { if (!string.IsNullOrWhiteSpace(box.Text)) holds.Add(what); }
        Holds(TransitionDescriptionInput, "description");
        Holds(TransitionCurrentStateInput, "depuis");
        Holds(TransitionDesiredStateInput, "vers");
        Holds(TransitionNotesInput, "notes");
        Holds(TransitionResourcesInput, "ressources");
        if (ShowOnDesktopInput.IsChecked == true) holds.Add("rappel sur le bureau");
        var open = _transitionDetailsOpen ?? (!hasSteps && holds.Count > 0);
        TransitionDetails.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        TransitionDetailsFold.Content = FoldText(open, holds);
    }

    private void TransitionDetailsFold_OnClick(object sender, RoutedEventArgs e)
    {
        _transitionDetailsOpen = TransitionDetails.Visibility != Visibility.Visible;
        RefreshSteps();
    }
}
