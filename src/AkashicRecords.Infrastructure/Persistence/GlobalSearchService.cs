using AkashicRecords.Domain;

namespace AkashicRecords.Infrastructure.Persistence;

/// <summary>
/// Cross-section global search (spec §48/§51). Queries every content repository via its GetAll-style
/// method and filters in memory (case- and accent-insensitive Contains, see TextFold) - fine at personal scale, no indexing needed.
/// Results are ranked title-exact &gt; title-prefix &gt; title-contains &gt; body-contains and capped.
/// </summary>
public sealed class GlobalSearchService
{
    private readonly ArtworkRepository _artworkRepository;
    private readonly ObservationRepository _observationRepository;
    private readonly ArtisticProjectRepository _artisticProjectRepository;
    private readonly JournalEntryRepository _journalEntryRepository;
    private readonly RecipeRepository _recipeRepository;
    private readonly PoemRepository _poemRepository;
    private readonly PhotoRepository _photoRepository;
    private readonly PersonalProjectRepository _personalProjectRepository;
    private readonly TransitionRepository _transitionRepository;
    private readonly MusicTrackRepository _musicTrackRepository;
    private readonly BudgetTransactionRepository _budgetTxRepository;
    private readonly RefImageRepository _refImageRepository;
    private readonly QuickNoteRepository _quickNoteRepository;
    private readonly CalendarEventRepository _calendarEventRepository;
    private readonly BirthdayRepository _birthdayRepository;
    private readonly ContactRepository _contactRepository;
    private readonly WatchlistItemRepository _watchlistRepository;
    private readonly WishItemRepository _wishRepository;
    private readonly InspirationRepository _inspirationRepository;
    private readonly ProjectTaskRepository _projectTaskRepository;
    private readonly CanvasElementRepository _canvasElementRepository;

    public GlobalSearchService(SqliteConnectionFactory connectionFactory)
    {
        _artworkRepository = new ArtworkRepository(connectionFactory);
        _observationRepository = new ObservationRepository(connectionFactory);
        _artisticProjectRepository = new ArtisticProjectRepository(connectionFactory);
        _journalEntryRepository = new JournalEntryRepository(connectionFactory);
        _recipeRepository = new RecipeRepository(connectionFactory);
        _poemRepository = new PoemRepository(connectionFactory);
        _photoRepository = new PhotoRepository(connectionFactory);
        _personalProjectRepository = new PersonalProjectRepository(connectionFactory);
        _transitionRepository = new TransitionRepository(connectionFactory);
        _musicTrackRepository = new MusicTrackRepository(connectionFactory);
        _budgetTxRepository = new BudgetTransactionRepository(connectionFactory);
        _refImageRepository = new RefImageRepository(connectionFactory);
        _quickNoteRepository = new QuickNoteRepository(connectionFactory);
        _calendarEventRepository = new CalendarEventRepository(connectionFactory);
        _birthdayRepository = new BirthdayRepository(connectionFactory);
        _contactRepository = new ContactRepository(connectionFactory);
        _watchlistRepository = new WatchlistItemRepository(connectionFactory);
        _wishRepository = new WishItemRepository(connectionFactory);
        _inspirationRepository = new InspirationRepository(connectionFactory);
        _projectTaskRepository = new ProjectTaskRepository(connectionFactory);
        _canvasElementRepository = new CanvasElementRepository(connectionFactory);
    }

    private static int? Rank(string query, string? title, params string?[] body) => SearchCore.Rank(query, title, body);
    private static string Snippet(string query, string? title, params string?[] body) => SearchCore.Snippet(query, title, body);
    private static string NoteTitle(string text) => SearchCore.NoteTitle(text);

    private static readonly System.Globalization.CultureInfo French = System.Globalization.CultureInfo.GetCultureInfo("fr-FR");

    public IReadOnlyList<SearchResult> Search(string query, int maxResults = 60)
    {
        // Folded once (lowercase, no accents): "creme" finds "Crème brûlée", "CRÈME" too.
        var q = TextFold.Fold(query?.Trim());
        if (q.Length == 0) return Array.Empty<SearchResult>();

        var scored = new List<(int Rank, SearchResult Result)>();

        void Add(int? rank, Func<SearchResult> factory)
        {
            if (rank is int r) scored.Add((r, factory()));
        }

        // --- Collections: artworks (all categories) + observations ---
        foreach (var category in Enum.GetValues<ArtworkCategory>())
        {
            foreach (var art in _artworkRepository.GetByCategory(category))
            {
                Add(Rank(q, art.Title), () => new SearchResult(
                    SearchResultKind.Artwork, "Collections", art.Title, Snippet(q, art.Title),
                    art.Id, null, (int)art.Category));
            }
        }

        // The "À voir" list (Collections tab of its own, not an ArtworkCategory: Category stays null).
        foreach (var item in _watchlistRepository.GetAll())
        {
            Add(Rank(q, item.Title), () => new SearchResult(
                SearchResultKind.WatchlistItem, "Collections", item.Title, Snippet(q, item.Title),
                item.Id, null, null));
        }

        // The other « Envies » (À lire, À jouer, À acheter): Category = the list's place in WishLists.All, for its tab.
        foreach (var wish in _wishRepository.GetAll())
        {
            Add(Rank(q, wish.Title, wish.Note), () => new SearchResult(
                SearchResultKind.WishItem, "Collections", wish.Title, $"{WishLists.Label(wish.List)} · {WishLists.KindLabel(wish.Kind)}",
                wish.Id, null, Math.Max(0, WishLists.All.ToList().IndexOf(wish.List))));
        }

        // Art › Inspirations (in the « Journaux » view, Art side).
        foreach (var card in _inspirationRepository.GetAll())
        {
            var title = card.Title.Length > 0 ? card.Title : SearchCore.NoteTitle(card.Body);
            Add(Rank(q, card.Title, card.Body, card.Author, card.Tags), () => new SearchResult(
                SearchResultKind.Inspiration, "Journaux", title, Snippet(q, card.Title, card.Body, card.Author, card.Tags),
                card.Id, null, null));
        }

        // Observations on any kind of item; a hit opens the item that owns the observation.
        foreach (var obs in _observationRepository.GetAllWithOwner())
        {
            Add(Rank(q, obs.Subject, obs.Content), () => obs.ToSearchResult(Snippet(q, obs.Subject, obs.Content)));
        }

        // --- Journaux: reference images ---
        foreach (var image in _refImageRepository.GetAll())
        {
            var title = image.Title.Length > 0 ? image.Title : "(image sans titre)";
            Add(Rank(q, image.Title, image.Author, image.Note), () => new SearchResult(
                SearchResultKind.RefImage, "Journaux", title, Snippet(q, image.Title, image.Author, image.Note),
                image.Id, null, null));
        }

        // --- Journaux: artistic projects, journal entries, recipes, poems ---
        foreach (var project in _artisticProjectRepository.GetAll())
        {
            Add(Rank(q, project.Title), () => new SearchResult(
                SearchResultKind.ArtisticProject, "Journaux", project.Title, Snippet(q, project.Title),
                project.Id, null, null));
            // The notes written on its canvas: a hit opens the project.
            foreach (var note in _canvasElementRepository.GetByProject(project.Id))
            {
                if (note.Type != CanvasElementType.TextNote || string.IsNullOrWhiteSpace(note.TextContent)) continue;
                var noteTitle = SearchCore.NoteTitle(note.TextContent);
                Add(Rank(q, noteTitle, note.TextContent), () => new SearchResult(
                    SearchResultKind.ArtisticProject, "Journaux", noteTitle, $"Note du canevas · {project.Title}",
                    project.Id, null, null));
            }
        }

        foreach (var entry in _journalEntryRepository.GetAll())
        {
            // An untitled page is named by its day, the way the journal itself shows it: « 29 mars 2026 ».
            var title = entry.Title.Length > 0 ? entry.Title : entry.EntryDate.ToString("d MMMM yyyy", French);
            Add(Rank(q, entry.Title, entry.Text, entry.Tags), () => new SearchResult(
                SearchResultKind.JournalEntry, "Journaux", title, Snippet(q, entry.Title, entry.Text, entry.Tags),
                entry.Id, null, null));
        }

        foreach (var recipe in _recipeRepository.GetAll())
        {
            Add(Rank(q, recipe.FullTitle, recipe.Ingredients, recipe.Instructions, recipe.Notes, recipe.Tags, recipe.Category), () => new SearchResult(
                SearchResultKind.Recipe, "Journaux", recipe.FullTitle,
                Snippet(q, recipe.Title, recipe.Ingredients, recipe.Instructions, recipe.Notes, recipe.Tags, recipe.Category),
                recipe.Id, null, null));
        }

        foreach (var poem in _poemRepository.GetAll())
        {
            Add(Rank(q, poem.Title, poem.Text, poem.Tags), () => new SearchResult(
                SearchResultKind.Poem, "Journaux", poem.Title, Snippet(q, poem.Title, poem.Text, poem.Tags),
                poem.Id, null, null));
        }

        // --- Journaux: quick notes (named by their first line, checkbox marks left out) ---
        foreach (var note in _quickNoteRepository.GetAll())
        {
            var title = NoteTitle(note.Text);
            Add(Rank(q, title, note.Text), () => new SearchResult(
                SearchResultKind.QuickNote, "Journaux", title.Length > 0 ? title : "(note vide)", Snippet(q, title, note.Text),
                note.Id, null, null));
        }

        // --- Calendrier: events and birthdays ---
        foreach (var calendarEvent in _calendarEventRepository.GetAll())
        {
            Add(Rank(q, calendarEvent.Title, calendarEvent.Location, calendarEvent.Notes), () => new SearchResult(
                SearchResultKind.CalendarEvent, "Calendrier", calendarEvent.Title,
                Snippet(q, calendarEvent.Title, calendarEvent.Location, calendarEvent.Notes),
                calendarEvent.Id, null, null));
        }

        foreach (var birthday in _birthdayRepository.GetAll())
        {
            Add(Rank(q, birthday.Name, birthday.Notes), () => new SearchResult(
                SearchResultKind.Birthday, "Calendrier", CalendarService.BirthdayTitle(birthday.Name),
                Snippet(q, birthday.Name, birthday.Notes), birthday.Id, null, null));
        }

        foreach (var contact in _contactRepository.GetAll())
        {
            Add(Rank(q, contact.Name, contact.Address, contact.Phone, contact.Email, contact.Notes), () => new SearchResult(
                SearchResultKind.Contact, "Calendrier", contact.Name,
                Snippet(q, contact.Name, contact.Address, contact.Phone, contact.Email, contact.Notes), contact.Id, null, null));
        }

        // --- Archives: photos ---
        foreach (var photo in _photoRepository.GetAll())
        {
            var title = photo.Title.Length > 0 ? photo.Title : "(photo sans titre)";
            Add(Rank(q, photo.Title, photo.Description, photo.Tags), () => new SearchResult(
                SearchResultKind.Photo, "Archives", title, Snippet(q, photo.Title, photo.Description, photo.Tags),
                photo.Id, null, null));
        }

        // --- Organisation: projects + transitions ---
        foreach (var project in _personalProjectRepository.GetAll())
        {
            Add(Rank(q, project.Title, project.Description), () => new SearchResult(
                SearchResultKind.PersonalProject, "Organisation", project.Title, Snippet(q, project.Title, project.Description),
                project.Id, null, null));
            // Its tasks: a hit opens the project (« Tâche · project »).
            foreach (var task in _projectTaskRepository.GetByProject(project.Id))
            {
                Add(Rank(q, task.Text), () => new SearchResult(
                    SearchResultKind.PersonalProject, "Organisation", task.Text, $"Tâche · {project.Title}",
                    project.Id, null, null));
            }
        }

        foreach (var transition in _transitionRepository.GetAll())
        {
            Add(Rank(q, transition.Title, transition.Description, transition.CurrentState, transition.DesiredState, transition.Notes, transition.Resources, transition.ReminderText), () => new SearchResult(
                SearchResultKind.Transition, "Organisation", transition.Title,
                Snippet(q, transition.Title, transition.Description, transition.CurrentState, transition.DesiredState, transition.Notes, transition.Resources, transition.ReminderText),
                transition.Id, null, null));
        }

        // --- Musique: tracks ---
        var tracks = _musicTrackRepository.GetAll();
        foreach (var track in tracks)
        {
            var title = track.Artist.Length > 0 ? $"{track.Title} — {track.Artist}" : track.Title;
            Add(Rank(q, track.Title, track.Artist), () => new SearchResult(
                SearchResultKind.MusicTrack, "Musique", title, Snippet(q, track.Title, track.Artist),
                track.Id, null, null));
        }
        // Albums, once each (by name; the artist shown when it is a single one): a hit opens the album's first song.
        foreach (var album in tracks.Where(t => t.Album.Trim().Length > 0).GroupBy(t => TextFold.Fold(t.Album.Trim())))
        {
            var first = album.OrderBy(t => t.Id).First();
            var name = first.Album.Trim();
            var count = album.Count();
            var artists = album.Select(t => TextFold.Fold(t.Artist.Trim())).Distinct().Count();
            Add(Rank(q, name), () => new SearchResult(
                SearchResultKind.MusicTrack, "Musique", artists == 1 && first.Artist.Length > 0 ? $"{name} — {first.Artist}" : name,
                $"Album · {count} morceau{(count > 1 ? "x" : "")}", first.Id, null, null));
        }

        // --- Budget: imported transactions ---
        foreach (var tx in _budgetTxRepository.GetAll())
        {
            Add(Rank(q, tx.Label), () => new SearchResult(
                SearchResultKind.BudgetTransaction, "Budget", tx.Label, Snippet(q, tx.Label),
                tx.Id, null, null));
        }

        return SearchCore.Order(scored.Select(s => (s.Rank, s.Result.Title, s.Result)), maxResults);
    }

    /// <summary>
    /// What a hit actually looks like: the item's own image (cover, photo, artwork image…) when it
    /// has one, and a body excerpt for text items. Feeds the link picker's thumbnails and the link
    /// chips' preview popups. Null when the target no longer exists — the caller greys the preview
    /// out. Poems carry their reader style so the popup can render verses the way they are read.
    /// </summary>
    public sealed record SearchPreview(string? ImagePath, string? Body, PoemView? Poem = null);

    public sealed record PoemView(string FontFamily, double FontSize, bool Italic, bool Bold, string Alignment);

    public SearchPreview? GetPreview(SearchResultKind kind, int primaryId, int? secondaryId)
    {
        return kind switch
        {
            SearchResultKind.Artwork => Pick(_artworkRepository.GetById(primaryId), a => (a.CoverImagePath, null)),
            SearchResultKind.Observation => _observationRepository.GetById(secondaryId ?? -1) is { } obs
                ? new SearchPreview(Existing(_artworkRepository.GetById(obs.ArtworkId)?.CoverImagePath), obs.Content)
                : null,
            SearchResultKind.JournalEntry => Pick(_journalEntryRepository.GetById(primaryId), e => (null, e.Text)),
            SearchResultKind.Recipe => Pick(_recipeRepository.GetById(primaryId), r => (r.CoverImagePath, FirstText(r.Ingredients, r.Instructions, r.Notes))),
            SearchResultKind.Poem => _poemRepository.GetById(primaryId) is { } poemView
                ? new SearchPreview(Existing(poemView.ImagePath), poemView.Text,
                    new PoemView(poemView.FontFamily, poemView.FontSize, poemView.Italic, poemView.Bold, poemView.TextAlignment))
                : null,
            SearchResultKind.Photo => Pick(_photoRepository.GetById(primaryId), p => (p.ImagePath, p.Description)),
            SearchResultKind.PersonalProject => Pick(_personalProjectRepository.GetById(primaryId), p => (null, p.Description)),
            SearchResultKind.Transition => Pick(_transitionRepository.GetById(primaryId), t => (null, FirstText(t.Description, t.Notes))),
            SearchResultKind.MusicTrack => Pick(_musicTrackRepository.GetById(primaryId), t => (t.CoverImagePath, FirstText(t.Artist, t.Album))),
            SearchResultKind.BudgetTransaction => Pick(_budgetTxRepository.GetAll().FirstOrDefault(t => t.Id == primaryId),
                t => (null, $"{t.Label} · {t.Date:dd/MM/yyyy} · {t.Amount:0.00}")),
            SearchResultKind.RefImage => Pick(_refImageRepository.GetAll().FirstOrDefault(i => i.Id == primaryId),
                i => (i.ImagePath, FirstText(i.Note, i.Author))),
            SearchResultKind.QuickNote => Pick(_quickNoteRepository.GetAll().FirstOrDefault(n => n.Id == primaryId), n => (null, n.Text)),
            SearchResultKind.CalendarEvent => Pick(_calendarEventRepository.GetById(primaryId),
                e => (null, FirstText(string.Join(" · ", new[] { e.Date.ToString("d MMMM yyyy", French), e.Location }.Where(s => s.Length > 0)), e.Notes))),
            SearchResultKind.Birthday => Pick(_birthdayRepository.GetAll().FirstOrDefault(b => b.Id == primaryId),
                b => (null, FirstText(BirthdayDateText(b), b.Notes))),
            SearchResultKind.Contact => Pick(_contactRepository.GetById(primaryId), c => (null, FirstText(c.Address, c.Notes))),
            SearchResultKind.WatchlistItem => Pick(_watchlistRepository.GetAll().FirstOrDefault(w => w.Id == primaryId), w => (w.CoverImagePath, null)),
            SearchResultKind.WishItem => Pick(_wishRepository.GetById(primaryId), w => (w.CoverImagePath, w.Note.Length > 0 ? w.Note : null)),
            SearchResultKind.Inspiration => Pick(_inspirationRepository.GetById(primaryId), i => (null, i.Author is { Length: > 0 } a ? $"{i.Body}\n— {a}" : i.Body)),
            _ => null, // ArtisticProject carries nothing but a title — the chip shows the title alone.
        };
    }

    // « 8 décembre 1995 », or « 8 décembre » without a birth year (2000 is a leap year: 29 February fits).
    private static string BirthdayDateText(Birthday birthday)
    {
        var month = Math.Clamp(birthday.Month, 1, 12);
        var day = Math.Clamp(birthday.Day, 1, DateTime.DaysInMonth(2000, month));
        var text = new DateTime(2000, month, day).ToString("d MMMM", French);
        return birthday.BirthYear is int year ? $"{text} {year}" : text;
    }


    private static SearchPreview? Pick<T>(T? item, Func<T, (string? Image, string? Body)> project) where T : class
    {
        if (item is null) return null;
        var (image, body) = project(item);
        return new SearchPreview(Existing(image), body);
    }

    // A relative media path pointing at a missing file becomes null, so the UI skips the thumbnail
    // instead of showing a broken image.
    private static string? Existing(string? relativePath)
        => relativePath is { Length: > 0 } && AkashicRecords.Infrastructure.Storage.DataFiles.Exists(MediaStorage.ResolveFullPath(relativePath))
            ? relativePath : null;

    private static string? FirstText(params string?[] fields)
        => fields.FirstOrDefault(f => !string.IsNullOrWhiteSpace(f));
}
