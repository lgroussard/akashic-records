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
    // A sync just wrote recipes coming from another device (see SyncService). Reload the list and the
    // open page from the database. While a recipe field has the keyboard, nothing is touched: what is
    // being typed must not be replaced under the cursor, and leaving the field saves and reloads anyway.
    public void OnSyncedDataChanged()
    {
        // The page was saved just before the sync (OnBeforeSync), so the database holds everything typed:
        // reloading shows the merged result and loses nothing. The caret stays where it was.
        var focused = Keyboard.FocusedElement as TextBox;
        var caret = focused?.CaretIndex ?? 0;
        try
        {
            if (_activeTab == "Personal")
            {
                NavigateToDate(_currentPageDate);
                RefreshCalendarChips();
            }
            else if (_activeTab == "Recipes")
            {
                ReloadRecipesAfterSync();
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
        _boardBeforeSync = _activeTab == "Artistic" && _currentProject is { } project ? BoardStamp(project.Id) : null;
        if (_activeTab == "Personal") FlushEntryEdits();
        else if (_activeTab == "Recipes" && _selectedRecipe is not null) SaveRecipeFields();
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
        if (openId is not null && RecipeTitleList.Items.OfType<Recipe>().FirstOrDefault(r => r.Id == openId) is { } same)
        {
            RecipeTitleList.SelectedItem = same;
            OpenRecipePage(same);
        }
    }
}
