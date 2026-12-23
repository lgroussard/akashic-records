using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using AkashicRecords.Domain;
using AkashicRecords.Infrastructure.Configuration;
using AkashicRecords.Infrastructure.Persistence;
using Microsoft.Win32;

namespace AkashicRecords.App.Views;

// « Journal de recettes »: the list, the recipe page, and its Nouveau cookbook page.
public partial class JournauxView
{
    // --- Journal de recettes ---
    // A sidebar (search + category chips + title list) and a single recipe "page", like a real
    // recipe book you flip through rather than a flat card grid.

    // « À tester »: only the recipes never cooked (no CookLog row), on top of the category and the search.
    private bool _recipeUntestedOnly;

    private List<Recipe> GetFilteredRecipes()
    {
        var recipes = _recipeRepository.GetAll();
        var search = RecipeSearchInput.Text.Trim();
        var cooked = _recipeUntestedOnly ? new CookLogRepository(new SqliteConnectionFactory()).ByRecipe() : null;

        // The search, as the phone's: title, tags, ingredients, the steps and the personal notes.
        // One line per dish, whichever of its versions matches; the open version stands for it.
        return RecipeVersions.OnePerDish(recipes.Where(recipe =>
            (_selectedRecipeCategoryFilter is null || string.Equals(recipe.Category.Trim(), _selectedRecipeCategoryFilter, StringComparison.OrdinalIgnoreCase)) &&
            // The recipe just logged here stays in « À tester » while it is open, showing « Notée ✓ » (it leaves at the next refresh).
            (cooked is null || !cooked.ContainsKey(recipe.Id) || recipe.Id == _recipeLoggedId) &&
            (search.Length == 0 ||
             TextFold.Contains(recipe.Title, search) ||
             TextFold.Contains(recipe.Tags, search) ||
             TextFold.Contains(recipe.Ingredients, search) ||
             TextFold.Contains(recipe.Instructions, search) ||
             TextFold.Contains(recipe.VersionName, search) ||
             TextFold.Contains(recipe.Notes, search))).ToList(), _selectedRecipe?.Id);
    }

    private void RefreshRecipesList()
    {
        var allRecipes = _recipeRepository.GetAll();

        // Trimmed and grouped without regard to case (the first spelling met is shown), as on the phone.
        var categories = allRecipes
            .Select(recipe => recipe.Category.Trim())
            .Where(category => category.Length > 0)
            .DistinctBy(category => category, StringComparer.OrdinalIgnoreCase)
            .OrderBy(category => category, FrenchOrder.Comparer)
            .ToList();

        RecipeCategoryFilterPanel.Children.Clear();

        // "Toutes" chip (always first, always selected by default) - matches the mockup. In the Nouveau style it is
        // lit only while no category is chosen, like the others.
        var allChip = new Button { Content = "Toutes" };
        allChip.SetResourceReference(StyleProperty,
            !IsNewStyle || _selectedRecipeCategoryFilter is null ? "RecipeFilterChipSelectedStyle" : "RecipeFilterChipStyle");
        allChip.Click += (_, _) =>
        {
            _selectedRecipeCategoryFilter = null;
            RefreshRecipesList();
        };
        RecipeCategoryFilterPanel.Children.Add(allChip);

        // « À tester »: the recipes never cooked yet (a toggle, on top of the category).
        var untestedChip = new Button { Content = "À tester", ToolTip = "Les recettes jamais cuisinées" };
        untestedChip.SetResourceReference(StyleProperty, _recipeUntestedOnly ? "RecipeFilterChipSelectedStyle" : "RecipeFilterChipStyle");
        untestedChip.Click += (_, _) =>
        {
            _recipeUntestedOnly = !_recipeUntestedOnly;
            RefreshRecipesList();
        };
        RecipeCategoryFilterPanel.Children.Add(untestedChip);

        foreach (var category in categories)
        {
            var chip = new Button { Content = category };
            chip.SetResourceReference(StyleProperty,
                string.Equals(category, _selectedRecipeCategoryFilter, StringComparison.OrdinalIgnoreCase) ? "RecipeFilterChipSelectedStyle" : "RecipeFilterChipStyle");
            chip.Click += (_, _) =>
            {
                _selectedRecipeCategoryFilter = string.Equals(_selectedRecipeCategoryFilter, category, StringComparison.OrdinalIgnoreCase) ? null : category;
                RefreshRecipesList();
            };
            RecipeCategoryFilterPanel.Children.Add(chip);
        }

        var filtered = GetFilteredRecipes();
        var cooked = new CookLogRepository(new SqliteConnectionFactory()).ByRecipe();
        foreach (var recipe in filtered)
        {
            recipe.CookedSummary = CookLogRepository.Summary(cooked.GetValueOrDefault(recipe.Id));
            var versions = RecipeVersions.Of(allRecipes, recipe).Count;
            if (versions > 1) recipe.CookedSummary += $"\n{versions} versions"; // a line of its own: beside the date it was cut
        }
        RecipeTitleList.ItemsSource = filtered;

        if (_selectedRecipe is not null && filtered.Any(recipe => recipe.Id == _selectedRecipe.Id))
        {
            RecipeTitleList.SelectedItem = filtered.First(recipe => recipe.Id == _selectedRecipe.Id);
        }
        else if (filtered.Count > 0)
        {
            OpenRecipePage(filtered[0]);
        }
        else
        {
            OpenRecipePage(null);
        }
    }

    private void RecipeSearchInput_OnTextChanged(object sender, TextChangedEventArgs e) => RefreshRecipesList();

    private void RecipeTitleList_OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (RecipeTitleList.SelectedItem is Recipe recipe) OpenRecipePage(recipe);
    }

    // Creates a recipe straight into the on-page editor (no separate popup window), the way the
    // recipe book should feel: click -> a blank "Nouvelle recette" page opens in the detail card and
    // the title is focused so you can start typing. Added to the db immediately so it can be flipped
    // away to and returned to; edits persist in place via RecipeField_OnLostFocus.
    private void NewRecipeButton_OnClick(object sender, RoutedEventArgs e)
    {
        // Drop any active search/category filter first so the freshly added recipe is guaranteed
        // to be present in the list the selection branch below looks in.
        RecipeSearchInput.Text = string.Empty;
        _selectedRecipeCategoryFilter = null;

        DropFreshRecipeIfUntouched(refresh: false); // an earlier blank one, before this one is added
        var recipe = new Recipe { Title = "Nouvelle recette", CreatedAt = DateTime.Now };
        recipe.Id = _recipeRepository.Add(recipe);
        _freshRecipeId = recipe.Id;

        // Set the selection BEFORE refreshing: RefreshRecipesList re-fetches fresh instances from
        // the db (so reference equality won't hold) and matches by Id to (re)open this recipe as the
        // current page via OpenRecipePage.
        _selectedRecipe = recipe;
        RefreshRecipesList();
        _recipeEditing = true; // Nouveau: a new recipe opens on its form, not on an empty cookbook page
        UpdateRecipeMode();

        // Land the caret in the title, pre-selected, so typing replaces the "Nouvelle recette" seed.
        RecipeTitleInput.Focus();
        RecipeTitleInput.SelectAll();
    }

    // The recipe « Nouvelle recette » just created here: removed if it is left as it came (as the phone does).
    private int? _freshRecipeId;

    /// <summary>Removes the recipe « Nouvelle recette » created here if it was left as it came: default title, every
    /// field empty, no cover, no observation. It used to stay behind, then triggered the duplicate-title question and
    /// could be drawn as a dish of the week. Same rule as the phone (RecipesNew.kt, dropRecipeIfUntouched).</summary>
    private void DropFreshRecipeIfUntouched(bool refresh)
    {
        if (_freshRecipeId is not { } id) return;
        _freshRecipeId = null;
        if (_recipeRepository.GetById(id) is not { } r) return;
        var untouched = r.Title == "Nouvelle recette" && r.Ingredients.Trim() == "" && r.Instructions.Trim() == ""
            && r.Notes.Trim() == "" && r.Tags.Trim() == "" && r.CoverImagePath is null && r.Servings == 0
            && _observationRepository.GetByOwner(Observation.RecipeOwner, id).Count == 0;
        if (!untouched) return;
        _recipeRepository.Delete(id);
        // Not from inside the list's own selection change: the list is rebuilt just after.
        if (refresh) Dispatcher.BeginInvoke(() => RefreshRecipesList(), System.Windows.Threading.DispatcherPriority.Background);
    }

    private void OpenRecipePage(Recipe? recipe)
    {
        if (_freshRecipeId is { } fresh && recipe?.Id != fresh) DropFreshRecipeIfUntouched(refresh: true);
        // Another recipe opens on its page; the same one (the list reloads it after every field edit) keeps its form.
        if (recipe?.Id != _selectedRecipe?.Id)
        {
            _recipeEditing = false;
            _recipeLoggedId = null; // « Je l'ai faite » again for the next recipe (and this one, opened again later)
        }
        _selectedRecipe = recipe;
        SaveActiveItem();

        RecipePageTitleText.Text = recipe?.Title ?? "Aucune recette";
        RefreshObservationButtons();
        RecipeTitleInput.Text = recipe?.Title ?? string.Empty;
        RecipeIngredientsInput.Text = recipe?.Ingredients ?? string.Empty;
        RecipeInstructionsInput.Text = recipe?.Instructions ?? string.Empty;
        RecipeNotesInput.Text = recipe?.Notes ?? string.Empty;
        RecipeTagsInput.Text = recipe?.Tags ?? string.Empty;
        RecipeCategoryInput.Text = recipe?.Category ?? string.Empty;
        RecipeServingsInput.Text = recipe is { Servings: > 0 } ? recipe.Servings.ToString() : string.Empty;
        RecipeVersionNameInput.Text = recipe?.VersionName ?? string.Empty;
        RenderRecipeVersions(recipe);
        RefreshRecipeCoverImage();

        var isEnabled = recipe is not null;
        foreach (var input in new Control[]
                 {
                     RecipeTitleInput, RecipeCategoryInput, RecipeIngredientsInput,
                     RecipeInstructionsInput, RecipeNotesInput, RecipeTagsInput, RecipeServingsInput, RecipeVersionNameInput, DeleteRecipeButton
                 })
        {
            input.IsEnabled = isEnabled;
        }

        RenderRecipeReadPage(recipe);
        UpdateRecipeCookedButtons();
        UpdateRecipeMode();
    }

    // --- Versions of a dish (RecipeVersions): « Vegan », « Classique »… ---

    // On the cookbook page and on the form: a button per version when there are several, then « + Version ».
    private void RenderRecipeVersions(Recipe? recipe)
    {
        var versions = recipe is null ? new List<Recipe>() : RecipeVersions.Of(_recipeRepository.GetAll(), recipe);
        RecipeVersionNamePanel.Visibility = versions.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var panel in new[] { RecipeVersionsPanel, RecipeFormVersionsPanel })
        {
            panel.Children.Clear();
            if (recipe is null) continue;
            for (var i = 0; versions.Count > 1 && i < versions.Count; i++)
            {
                var version = versions[i];
                var chip = new Button { Content = RecipeVersions.Label(version.VersionName, i) };
                chip.SetResourceReference(StyleProperty, version.Id == recipe.Id ? "RecipeFilterChipSelectedStyle" : "RecipeFilterChipStyle");
                chip.Click += (_, _) => OpenRecipeVersion(version.Id);
                panel.Children.Add(chip);
            }
            var add = new Button { Content = "+ Version", ToolTip = "Une autre version de ce plat (vegan, sans gluten…) : part d'une copie de celle-ci" };
            add.SetResourceReference(StyleProperty, "RecipeFilterChipStyle");
            add.Click += (_, _) => AddRecipeVersion();
            panel.Children.Add(add);
        }
    }

    private void OpenRecipeVersion(int id)
    {
        if (id == _selectedRecipe?.Id || _recipeRepository.GetById(id) is not { } version) return;
        _recipeLoggedId = null; // « Je l'ai faite » counts for one version
        _selectedRecipe = version; // before the list is built again: it then stands for its dish there
        if (GetFilteredRecipes().All(r => r.Id != id))
        {
            _recipeUntestedOnly = false;
            _selectedRecipeCategoryFilter = null;
            RecipeSearchInput.Text = string.Empty;
        }
        RefreshRecipesList();
    }

    // A copy of the open recipe as another version of its dish, opened on its form to be named and changed.
    private void AddRecipeVersion()
    {
        if (_selectedRecipe is null) return;
        SaveRecipeFields();
        var from = _selectedRecipe;
        var id = _recipeRepository.Add(new Recipe
        {
            Title = from.Title, Category = from.Category, Ingredients = from.Ingredients, Instructions = from.Instructions,
            Notes = from.Notes, Tags = from.Tags, CoverImagePath = from.CoverImagePath, Servings = from.Servings,
            CreatedAt = DateTime.Now, VersionOfId = RecipeVersions.GroupOf(from),
        });
        OpenRecipeVersion(id);
        _recipeEditing = true;
        UpdateRecipeMode();
        RecipeVersionNameInput.Focus();
    }

    // --- Recettes, Nouveau style: the cookbook page in front of the form ---

    // True while the form is open behind « Modifier » (Nouveau only; Classique always shows the form).
    private bool _recipeEditing;

    private void UpdateRecipeMode()
    {
        var reading = IsNewStyle && !_recipeEditing;
        RecipeReadPage.Visibility = reading ? Visibility.Visible : Visibility.Collapsed;
        RecipePageCard.Visibility = reading ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>Headless capture (App --screenshot Journaux:Recipes:Edit): the form, as « Modifier » opens it.</summary>
    public void ShowRecipeFormForScreenshot()
    {
        _recipeEditing = true;
        UpdateRecipeMode();
    }

    /// <summary>Capture `Journaux:Recipes:Scaled`: a recipe that says its portions, the stepper two people up.</summary>
    public void ShowScaledRecipeForScreenshot()
    {
        void Apply()
        {
            var all = _recipeRepository.GetAll();
            _selectedRecipe = all.FirstOrDefault(r => r.Servings == 0 && RecipeReadModel.ServingsOf(r) is not null)
                              ?? all.FirstOrDefault(r => RecipeReadModel.ServingsOf(r) is not null);
            RefreshRecipesList();
            StepRecipePeople(+2);
        }
        if (IsLoaded) Apply();
        else Loaded += (_, _) => Dispatcher.BeginInvoke(Apply, System.Windows.Threading.DispatcherPriority.Background);
    }

    private void RecipeEditButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (_selectedRecipe is null) return;
        _recipeEditing = true;
        UpdateRecipeMode();
        RecipeTitleInput.Focus();
    }

    private void RecipeDoneButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (_selectedRecipe is not null) SaveRecipeFields();
        _recipeEditing = false;
        RefreshRecipesList(); // reopens the page from the database, read page included
        UpdateRecipeMode();
    }

    // The portions the read page shows the ingredients for (the − N pers. + stepper), and the recipe they were
    // set for. Display only: never saved, the recipe keeps its text and its « Portions ».
    private int _recipePeople;
    private (int? Id, int? Servings) _recipePeopleFor;

    private void RenderRecipeIngredients(Recipe? recipe)
    {
        var servings = RecipeReadModel.ServingsOf(recipe);
        var factor = servings is { } b && _recipePeople > 0 ? (double)_recipePeople / b : 1.0;
        var ingredients = RecipeReadModel.Ingredients(recipe?.Ingredients, factor);
        RecipeIngredientList.ItemsSource = ingredients;
        RecipeIngredientsEmpty.Visibility = recipe is not null && ingredients.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        RecipeServingsText.Text = servings is not null ? $"{_recipePeople} pers." : string.Empty;
        RecipePeopleMinus.IsEnabled = _recipePeople > 1;
        RecipePeoplePlus.IsEnabled = _recipePeople < 99;
        RecipePeopleMinus.Opacity = RecipePeopleMinus.IsEnabled ? 1 : 0.4;
        RecipePeoplePlus.Opacity = RecipePeoplePlus.IsEnabled ? 1 : 0.4;
    }

    private void RecipePeopleMinus_OnClick(object sender, RoutedEventArgs e) => StepRecipePeople(-1);
    private void RecipePeoplePlus_OnClick(object sender, RoutedEventArgs e) => StepRecipePeople(+1);

    private void StepRecipePeople(int delta)
    {
        _recipePeople = Math.Clamp(_recipePeople + delta, 1, 99);
        RenderRecipeIngredients(_selectedRecipe);
    }

    private void RenderRecipeReadPage(Recipe? recipe)
    {
        RecipeHeroTitle.Text = recipe is null ? "Aucune recette" : recipe.Title.Length > 0 ? recipe.Title : "Sans titre";
        var kicker = new List<string>();
        if (recipe is not null) kicker.Add(recipe.Category.Length > 0 ? recipe.Category : "Sans catégorie");
        // The portions as the phone says them, « pers. », from the field or a « Pour 6 … » line.
        var servings = RecipeReadModel.ServingsOf(recipe);
        if (servings is { } baseServings) kicker.Add($"{baseServings} pers.");
        RecipeHeroKicker.Text = string.Join("  ·  ", kicker).ToUpper(CultureInfo.CurrentCulture);

        // Another recipe (or its portions changed): the stepper starts again on what the recipe gives.
        if (_recipePeopleFor != (recipe?.Id, servings))
        {
            _recipePeopleFor = (recipe?.Id, servings);
            _recipePeople = servings ?? 0;
        }
        RecipeServingsPill.Visibility = servings is not null ? Visibility.Visible : Visibility.Collapsed;
        RenderRecipeIngredients(recipe);

        var steps = RecipeReadModel.Steps(recipe?.Instructions);
        RecipeStepList.ItemsSource = steps;
        RecipeStepsEmpty.Visibility = recipe is not null && steps.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        var notes = recipe?.Notes.Trim() ?? string.Empty;
        RecipeReadNotesPanel.Visibility = notes.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        RecipeReadNotesText.Text = notes;

        RecipeReadTagsPanel.Children.Clear();
        foreach (var tag in (recipe?.Tags ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var label = new TextBlock { Text = tag };
            label.SetResourceReference(TextBlock.FontFamilyProperty, "Rd.Font.Sans");
            label.SetResourceReference(TextBlock.FontSizeProperty, "Rd.Chip.FontSize");
            label.SetResourceReference(TextBlock.ForegroundProperty, "Rd.TintInk");
            var pill = new Border { Child = label, Padding = new Thickness(12, 5, 12, 5), Margin = new Thickness(0, 0, 6, 6) };
            pill.SetResourceReference(Border.BackgroundProperty, "Rd.Tint");
            pill.SetResourceReference(Border.CornerRadiusProperty, "Rd.Radius.Pill");
            RecipeReadTagsPanel.Children.Add(pill);
        }

        RecipeEditButton.IsEnabled = recipe is not null;
    }

    private void RecipeCategoryInput_OnClick(object sender, RoutedEventArgs e)
    {
        if (_selectedRecipe is null) return;

        var current = _selectedRecipe.Category.Trim();
        var input = new Window
        {
            Title = "Catégorie",
            Width = 340,
            Height = 160,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ResizeMode = ResizeMode.NoResize,
            Background = (Brush)FindResource("Surface1Brush")
        };

        var textBox = new TextBox
        {
            Text = current,
            Style = (Style)FindResource("DarkTextBoxStyle"),
            Margin = new Thickness(8)
        };
        var okButton = new Button
        {
            Content = "Enregistrer",
            Style = (Style)FindResource("PrimaryButtonStyle"),
            Width = 90,
            Margin = new Thickness(8, 8, 8, 0)
        };
        okButton.Click += (_, _) =>
        {
            _selectedRecipe.Category = textBox.Text.Trim();
            RecipeCategoryInput.Text = _selectedRecipe.Category;
            RecipeField_OnLostFocus(null, null);
            input.Close();
        };
        var cancelButton = new Button
        {
            Content = "Annuler",
            Style = (Style)FindResource("SecondaryButtonStyle"),
            Width = 90,
            Margin = new Thickness(8, 8, 8, 0)
        };
        cancelButton.Click += (_, _) => input.Close();

        var stack = new StackPanel { Margin = new Thickness(8) };
        stack.Children.Add(new Emoji.Wpf.TextBlock { Text = "Catégorie", Foreground = (Brush)FindResource("TextBrush"), Margin = new Thickness(0, 0, 0, 4) });
        stack.Children.Add(textBox);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
        buttons.Children.Add(okButton);
        buttons.Children.Add(cancelButton);
        stack.Children.Add(buttons);

        input.Content = stack;
        input.ShowDialog();
    }

    private void PreviousRecipeButton_OnClick(object sender, RoutedEventArgs e)
    {
        var filtered = GetFilteredRecipes();
        var index = _selectedRecipe is null ? -1 : filtered.FindIndex(r => r.Id == _selectedRecipe.Id);
        if (index > 0) RecipeTitleList.SelectedItem = filtered[index - 1];
    }

    private void NextRecipeButton_OnClick(object sender, RoutedEventArgs e)
    {
        var filtered = GetFilteredRecipes();
        var index = _selectedRecipe is null ? -1 : filtered.FindIndex(r => r.Id == _selectedRecipe.Id);
        if (index >= 0 && index < filtered.Count - 1) RecipeTitleList.SelectedItem = filtered[index + 1];
    }

    private void RecipeField_OnLostFocus(object sender, RoutedEventArgs e)
    {
        if (_selectedRecipe is null) return;

        // A title another recipe already carries: asked once, when the title is left. « Non » puts the old title back.
        var title = RecipeTitleInput.Text.Trim();
        if (ReferenceEquals(sender, RecipeTitleInput) && !ConfirmDuplicate.SameName(title, _selectedRecipe.Title)
            && !ConfirmDuplicate.Allows(_recipeRepository.GetAll().Where(r => RecipeVersions.GroupOf(r) != RecipeVersions.GroupOf(_selectedRecipe)).Select(r => r.Title), title,
                $"Une recette « {title} » existe déjà. La garder sous ce titre quand même ?"))
        {
            RecipeTitleInput.Text = _selectedRecipe.Title;
        }

        SaveRecipeFields();
        RefreshRecipesList();
    }

    // Writes the recipe page's fields to the open recipe. Also called when the section goes away, where
    // the list must not be rebuilt.
    private void SaveRecipeFields()
    {
        if (_selectedRecipe is null) return;

        _selectedRecipe.Title = RecipeTitleInput.Text.Trim();
        _selectedRecipe.Category = RecipeCategoryInput.Text.Trim();
        _selectedRecipe.Ingredients = RecipeIngredientsInput.Text;
        _selectedRecipe.Instructions = RecipeInstructionsInput.Text;
        _selectedRecipe.Notes = RecipeNotesInput.Text;
        _selectedRecipe.Tags = RecipeTagsInput.Text.Trim();
        RecipePageTitleText.Text = _selectedRecipe.Title;

        _recipeRepository.Update(_selectedRecipe.Id, _selectedRecipe.Title, _selectedRecipe.Category,
            _selectedRecipe.Ingredients, _selectedRecipe.Instructions, _selectedRecipe.Notes, _selectedRecipe.Tags);

        // Anything that is not a positive whole number means "not said" and empties the box.
        var servings = int.TryParse(RecipeServingsInput.Text.Trim(), out var parsed) && parsed > 0 ? parsed : 0;
        if (servings != _selectedRecipe.Servings)
        {
            _selectedRecipe.Servings = servings;
            _recipeRepository.UpdateServings(_selectedRecipe.Id, servings);
        }
        RecipeServingsInput.Text = servings > 0 ? servings.ToString() : string.Empty;

        var version = RecipeVersionNameInput.Text.Trim();
        if (version != _selectedRecipe.VersionName)
        {
            _selectedRecipe.VersionName = version;
            _recipeRepository.UpdateVersionName(_selectedRecipe.Id, version);
        }
    }

    // The cover large, to zoom into.
    private void RecipeCoverImage_OnMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_selectedRecipe?.CoverImagePath is not { } path) return;
        PhotoViewerWindow.OpenSingle(this, MediaStorage.ResolveFullPath(path));
    }

    private void PoemImage_OnMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_selectedPoem?.ImagePath is not { } path) return;
        PhotoViewerWindow.OpenSingle(this, MediaStorage.ResolveFullPath(path));
    }

    private void RefreshRecipeCoverImage()
    {
        if (_selectedRecipe?.CoverImagePath is { } path)
        {
            RecipeCoverImage.Source = LoadImage(MediaStorage.ResolveFullPath(path));
            RecipeCoverImage.Visibility = Visibility.Visible;
            RemoveRecipeCoverButton.Visibility = Visibility.Visible;
            RecipeHeroImage.Source = RecipeCoverImage.Source; // Nouveau: the same photo, large
            RecipeHeroImage.Visibility = Visibility.Visible;
        }
        else
        {
            RecipeHeroImage.Source = null;
            RecipeHeroImage.Visibility = Visibility.Collapsed;
            RecipeCoverImage.Visibility = Visibility.Collapsed;
            RemoveRecipeCoverButton.Visibility = Visibility.Collapsed;
        }
    }

    private void SetRecipeCoverButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (_selectedRecipe is null) return;

        var dialog = new OpenFileDialog { Filter = "Image files|*.png;*.jpg;*.jpeg;*.bmp;*.gif" };
        ProfileDialogs.Quiet(dialog);
        if (dialog.ShowDialog() != true) return;

        var relativePath = _mediaStorage.ImportRecipePhoto(dialog.FileName);
        _recipeRepository.UpdateCoverImage(_selectedRecipe.Id, relativePath);
        _selectedRecipe.CoverImagePath = relativePath;
        RefreshRecipeCoverImage();
    }

    private void RemoveRecipeCoverButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (_selectedRecipe?.CoverImagePath is null) return;

        // The picture's file is kept (as when a cover is replaced): the Akashic bin holds rows, not loose files, so
        // deleting it here could not be taken back.
        _recipeRepository.UpdateCoverImage(_selectedRecipe.Id, null);
        _selectedRecipe.CoverImagePath = null;
        RefreshRecipeCoverImage();
    }

    private void DeleteRecipeButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (_selectedRecipe is null) return;
        if (!ConfirmDelete.ToBin($"Supprimer la recette « {_selectedRecipe.FullTitle} » ?", "Recipe", _selectedRecipe.Id)) return;

        _selectedRecipe = null;
        RefreshRecipesList();
    }

    // « Je l'ai faite »: one time cooked, now, without the phone's cooking mode (also for a recipe with no step). Once per
    // opening of the recipe: the button then says « Notée ✓ » until another recipe opens.
    private int? _recipeLoggedId;

    private void RecipeCookedButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (_selectedRecipe is null || _recipeLoggedId == _selectedRecipe.Id) return;
        new CookLogRepository(new SqliteConnectionFactory()).Add(_selectedRecipe.Id, DateTime.Now);
        _recipeLoggedId = _selectedRecipe.Id;
        RefreshRecipesList(); // « Cuisinée N× » in the list, « À tester » follows
        UpdateRecipeCookedButtons();
    }

    private void UpdateRecipeCookedButtons()
    {
        // Another recipe on the page (also when set before a list refresh, as « Nouvelle recette » does): the mark is over.
        if (_recipeLoggedId != _selectedRecipe?.Id) _recipeLoggedId = null;
        var logged = _selectedRecipe is not null && _recipeLoggedId == _selectedRecipe.Id;
        foreach (var button in new[] { RecipeCookedButton, RecipeCookedFormButton })
        {
            button.Content = logged ? "Notée ✓" : "Je l'ai faite";
            button.IsEnabled = _selectedRecipe is not null && !logged;
        }
    }

    // « Coller une recette »: the text of a recipe (from the clipboard, editable here) becomes a new recipe, its title,
    // ingredients, steps and notes sorted out by RecipePaste; the form then opens on it to check and complete.
    private void PasteRecipeButton_OnClick(object sender, RoutedEventArgs e) =>
        PasteRecipe(Clipboard.ContainsText() ? Clipboard.GetText() : string.Empty, "Coller une recette",
            "Le texte de la recette (la première ligne devient le titre ; « Ingrédients », « Préparation », « Notes » séparent les parties).");

    // « Lire des captures »: screenshots of a recipe (up to 8, in order) read by Qwen3-VL on this PC (ScreenshotReader);
    // the text it read opens in the « Coller une recette » box, to check before the recipe is made.
    private async void ReadScreenshotsButton_OnClick(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFileDialog
        {
            Title = "Captures de la recette (dans l'ordre)", Multiselect = true,
            Filter = "Images|*.png;*.jpg;*.jpeg;*.webp;*.bmp|Tous les fichiers|*.*",
        };
        if (picker.ShowDialog(Window.GetWindow(this)) != true || picker.FileNames.Length == 0) return;
        if (picker.FileNames.Length > ScreenshotReading.MaxPictures)
        {
            MessageBox.Show(Window.GetWindow(this), $"{ScreenshotReading.MaxPictures} captures au plus.", "Lire des captures");
            return;
        }
        var files = picker.FileNames.OrderBy(f => f, StringComparer.CurrentCultureIgnoreCase).ToList();
        var button = (Button)sender;
        var label = button.Content;
        button.IsEnabled = false;
        button.Content = "Lecture des captures…";
        string text;
        byte[]? photo;
        try
        {
            var pictures = new List<byte[]>();
            foreach (var f in files) pictures.Add(await System.IO.File.ReadAllBytesAsync(f));
            (text, photo) = await Sync.ScreenshotReader.ReadAsync(ScreenshotReading.Recipe, pictures);
        }
        catch (Exception ex)
        {
            MessageBox.Show(Window.GetWindow(this), "Les captures n'ont pas pu être lues : " + ex.Message, "Lire des captures");
            return;
        }
        finally
        {
            button.Content = label;
            button.IsEnabled = true;
        }
        if (text.Trim().Length == 0)
        {
            MessageBox.Show(Window.GetWindow(this), "Aucune recette trouvée sur ces captures.", "Lire des captures");
            return;
        }
        PasteRecipe(text, "Lire des captures",
            "Ce que le modèle a lu sur les captures : vérifie et corrige avant de créer la recette (il peut se tromper sur une quantité).", photo);
    }

    private static System.Windows.Media.Imaging.BitmapSource? CoverPreview(byte[] photo)
    {
        try
        {
            using var stream = new System.IO.MemoryStream(photo);
            var image = new System.Windows.Media.Imaging.BitmapImage();
            image.BeginInit();
            image.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
            image.StreamSource = stream;
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception ex) when (ex is NotSupportedException or System.IO.IOException) { return null; }
    }

    private void PasteRecipe(string initial, string title, string hintText, byte[]? photo = null)
    {
        var box = new TextBox
        {
            Text = initial,
            AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalContentAlignment = VerticalAlignment.Top, Height = 320, Margin = new Thickness(0, 6, 0, 0),
        };
        box.SetResourceReference(StyleProperty, "DarkTextBoxStyle");
        var dialog = new Window
        {
            Title = title, Width = 560, SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ResizeMode = ResizeMode.NoResize,
            Owner = Window.GetWindow(this),
        };
        dialog.SetResourceReference(BackgroundProperty, "Surface1Brush");
        var hint = new TextBlock
        {
            Text = hintText,
            TextWrapping = TextWrapping.Wrap,
        };
        hint.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        var create = new Button { Content = "Créer la recette", IsDefault = false, Margin = new Thickness(0, 10, 8, 0) };
        create.SetResourceReference(StyleProperty, "PrimaryButtonStyle");
        create.Click += (_, _) => { dialog.DialogResult = true; };
        var cancel = new Button { Content = "Annuler", IsCancel = true, Margin = new Thickness(0, 10, 0, 0) };
        cancel.SetResourceReference(StyleProperty, "SecondaryButtonStyle");
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        buttons.Children.Add(create);
        buttons.Children.Add(cancel);
        var stack = new StackPanel { Margin = new Thickness(16) };
        stack.Children.Add(hint);
        stack.Children.Add(box);
        // The photograph of the dish found on the screenshots: the cover, unless unticked.
        CheckBox? useCover = null;
        if (photo is not null && CoverPreview(photo) is { } preview)
        {
            useCover = new CheckBox { Content = "Mettre cette photo en couverture", IsChecked = true, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
            useCover.SetResourceReference(ForegroundProperty, "TextBrush");
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
            row.Children.Add(new Image { Source = preview, MaxHeight = 110, MaxWidth = 200 });
            row.Children.Add(useCover);
            stack.Children.Add(row);
        }
        stack.Children.Add(buttons);
        dialog.Content = stack;
        box.Loaded += (_, _) => { box.Focus(); box.CaretIndex = box.Text.Length; };
        if (dialog.ShowDialog() != true || box.Text.Trim().Length == 0) return;

        var pasted = RecipePaste.Parse(box.Text);
        RecipeSearchInput.Text = string.Empty;
        _selectedRecipeCategoryFilter = null;
        _recipeUntestedOnly = false;
        DropFreshRecipeIfUntouched(refresh: false);
        var recipe = new Recipe
        {
            Title = pasted.Title, Ingredients = pasted.Ingredients, Instructions = pasted.Instructions, Notes = pasted.Notes,
            CoverImagePath = useCover?.IsChecked == true ? _mediaStorage.ImportRecipePhotoFromBytes(photo!, ".jpg") : null,
            CreatedAt = DateTime.Now,
        };
        recipe.Id = _recipeRepository.Add(recipe);
        _selectedRecipe = recipe;
        RefreshRecipesList();
        _recipeEditing = true; // the form, to check what was sorted out and add the category, portions, photo
        UpdateRecipeMode();
        RecipeTitleInput.Focus();
    }
}
