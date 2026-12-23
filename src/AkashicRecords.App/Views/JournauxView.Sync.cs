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

// Sync while the screen is open: what is typed is saved before a sync, and the open tab is reloaded after it.
public partial class JournauxView
{
    // A sync just wrote rows coming from another device (see SyncService). The open diary page or recipe is read
    // again from the database, its fields included, even while one of them has the keyboard: it was saved just before
    // the sync (OnBeforeSync), so the reload shows the merged result. Except when something was typed in the focused
    // field while the sync ran (it runs in the background): then only the other fields take the merged values and the
    // one being typed in keeps its text (RefreshEntryFieldsAfterSync / RefreshRecipeFieldsAfterSync, as Poetry does).
    public void OnSyncedDataChanged()
    {
        var focused = Keyboard.FocusedElement as TextBox;
        var caret = focused?.CaretIndex ?? 0;
        try
        {
            if (_activeTab == "Personal")
            {
                if (TypedDuringSync(EntryFields())) RefreshEntryFieldsAfterSync();
                else NavigateToDate(_currentPageDate);
                RefreshCalendarChips();
            }
            else if (_activeTab == "Recipes")
            {
                if (TypedDuringSync(RecipeFields())) RefreshRecipeFieldsAfterSync();
                else ReloadRecipesAfterSync();
            }
            else if (_activeTab == "Poetry" && PoemFieldFocused())
            {
                RefreshPoemFieldsAfterSync();
            }
            else if (focused is null && Keyboard.FocusedElement is not System.Windows.Controls.Primitives.TextBoxBase)
            {
                // Poetry, artistic archive: no "save what is typed" hook there, so they reload only when
                // no text field has the keyboard.
                if (_activeTab == "Poetry") RefreshPoetry();
                else if (_activeTab == "Artistic") ReloadArtAfterSync();
                else if (_activeTab == "References") ReferencesPane.Refresh();
                else if (_activeTab == "Inspirations") InspirationsPane.Refresh();
            }
        }
        finally
        {
            if (focused is not null) focused.CaretIndex = Math.Min(caret, focused.Text.Length);
        }
    }

    // A sync is about to run: what is typed on the open page and not saved yet (the focused field has had no
    // LostFocus) goes to the database first. The engine then sees it as this computer's change and merges it
    // with what the other devices wrote, instead of the page later saving an outdated copy over theirs.
    public void OnBeforeSync()
    {
        _poemSyncSnapshot.Clear();
        _formSyncSnapshot.Clear();
        _syncFocused = null;
        _syncFocusedText = null;
        _boardBeforeSync = _activeTab == "Artistic" && _currentProject is { } project ? BoardStamp(project.Id) : null;
        if (_activeTab == "Personal")
        {
            FlushEntryEdits();
            TakeFormSnapshot(EntryFields());
        }
        else if (_activeTab == "Recipes" && _selectedRecipe is not null)
        {
            SaveRecipeFields();
            TakeFormSnapshot(RecipeFields());
        }
        else if (_activeTab == "Poetry" && _selectedPoem is not null && PoemFieldFocused())
        {
            // Saved only while a poem field has the keyboard: otherwise the page already holds what is saved.
            FlushPoemEdits();
            _poemSyncSnapshot.Take(PoemTitleInput, PoemTagsInput);
            _poemSavedText = _selectedPoem.Text;
        }
    }

    private readonly SyncedFormSnapshot _poemSyncSnapshot = new();
    private string? _poemSavedText;

    // The diary page's or the recipe's fields as saved at OnBeforeSync, and the one that had the keyboard then.
    private readonly SyncedFormSnapshot _formSyncSnapshot = new();
    private TextBox? _syncFocused;
    private string? _syncFocusedText;

    private TextBox[] EntryFields() => [EntryTitleInput, EntryTextInput, EntryTagsInput];

    private TextBox[] RecipeFields() =>
    [
        RecipeTitleInput, RecipeCategoryInput, RecipeIngredientsInput, RecipeInstructionsInput,
        RecipeNotesInput, RecipeTagsInput, RecipeServingsInput, RecipeVersionNameInput,
    ];

    private void TakeFormSnapshot(TextBox[] fields)
    {
        _formSyncSnapshot.Take(fields);
        _syncFocused = fields.FirstOrDefault(f => f.IsKeyboardFocusWithin);
        _syncFocusedText = _syncFocused?.Text;
    }

    /// <summary>One of [fields] has the keyboard and holds text typed since OnBeforeSync (another field than the one
    /// focused then, or the same one with other text): a reload would replace it under the cursor.</summary>
    private bool TypedDuringSync(TextBox[] fields)
    {
        var box = fields.FirstOrDefault(f => f.IsKeyboardFocusWithin);
        if (box is null) return false;
        return !ReferenceEquals(box, _syncFocused) || box.Text != _syncFocusedText;
    }

    // The diary page while its focused field was typed in during the sync: the other fields take the merged values,
    // and the page's entry is the fresh one, so leaving the field saves on top of it (not of the old copy).
    private void RefreshEntryFieldsAfterSync()
    {
        if (_selectedEntry is null || _journalEntryRepository.GetById(_selectedEntry.Id) is not { } fresh) return;
        _formSyncSnapshot.Put(EntryTitleInput, fresh.Title);
        _formSyncSnapshot.Put(EntryTextInput, fresh.Text);
        _formSyncSnapshot.Put(EntryTagsInput, fresh.Tags);
        _selectedEntry = fresh;
        RenderEntryTags();
        _formSyncSnapshot.Clear();
    }

    // Same for the open recipe (its cover too). Gone or in the bin: the usual reload.
    private void RefreshRecipeFieldsAfterSync()
    {
        if (_selectedRecipe is null) return;
        if (_recipeRepository.GetById(_selectedRecipe.Id) is not { } fresh)
        {
            ReloadRecipesAfterSync();
            return;
        }
        _formSyncSnapshot.Put(RecipeTitleInput, fresh.Title);
        _formSyncSnapshot.Put(RecipeCategoryInput, fresh.Category);
        _formSyncSnapshot.Put(RecipeIngredientsInput, fresh.Ingredients);
        _formSyncSnapshot.Put(RecipeInstructionsInput, fresh.Instructions);
        _formSyncSnapshot.Put(RecipeNotesInput, fresh.Notes);
        _formSyncSnapshot.Put(RecipeTagsInput, fresh.Tags);
        _formSyncSnapshot.Put(RecipeServingsInput, fresh.Servings > 0 ? fresh.Servings.ToString() : string.Empty);
        _formSyncSnapshot.Put(RecipeVersionNameInput, fresh.VersionName);
        _selectedRecipe = fresh;
        RenderRecipeVersions(fresh);
        RecipePageTitleText.Text = fresh.Title;
        RefreshRecipeCoverImage();
        _formSyncSnapshot.Clear();
    }

    private bool PoemFieldFocused() =>
        PoemTitleInput.IsKeyboardFocusWithin || PoemTagsInput.IsKeyboardFocusWithin || PoemTextInput.IsKeyboardFocusWithin;

    // A sync while a poem field has the keyboard (see ISyncedForm): the poem's title and tags take the merged values
    // (the field being typed in only when the sync changed it); its words are reloaded only when the cursor is not
    // in them and the sync changed them. Leaving a field then saves on top of the fresh poem, not the old one.
    private void RefreshPoemFieldsAfterSync()
    {
        if (_selectedPoem is null || _poemRepository.GetById(_selectedPoem.Id) is not { } fresh) return;
        _poemSyncSnapshot.Put(PoemTitleInput, fresh.Title);
        _poemSyncSnapshot.Put(PoemTagsInput, fresh.Tags);
        var reloadText = !PoemTextInput.IsKeyboardFocusWithin && _poemSavedText is not null && fresh.Text != _poemSavedText;
        if (!reloadText)
        {
            // The words on screen stay the ones being worked on.
            fresh.Text = _selectedPoem.Text;
            fresh.RichContent = _selectedPoem.RichContent;
        }
        _selectedPoem = fresh;
        if (reloadText)
        {
            LoadPoemContent(fresh);
            ApplyPoemFormatting(fresh);
        }
        _poemSyncSnapshot.Clear();
        _poemSavedText = null;
    }

    private void ReloadRecipesAfterSync()
    {
        var openId = _selectedRecipe?.Id;
        _selectedRecipe = null; // so the refresh below reopens the page with the fresh content
        RefreshRecipesList();
        // Another version than the one the list shows for its dish.
        if (openId is int id && RecipeTitleList.Items.OfType<Recipe>().All(r => r.Id != id)
            && _recipeRepository.GetById(id) is { VersionOfId: not null })
        {
            OpenRecipeVersion(id);
            return;
        }
        if (openId is not null && RecipeTitleList.Items.OfType<Recipe>().FirstOrDefault(r => r.Id == openId) is { } same)
        {
            RecipeTitleList.SelectedItem = same;
            OpenRecipePage(same);
        }
    }
}
