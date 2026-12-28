using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using AkashicRecords.App.Sync;
using AkashicRecords.Domain;
using AkashicRecords.Infrastructure.Persistence;

namespace AkashicRecords.App.Views;

// The characters out of their frames (docs/base/RULES.md): who can come, who is there, what they say, and meeting them in a room.
// The rules are HomeBase.People.cs and MuseumPeople.cs; the phone's PeopleScreen.kt says the same.
public sealed partial class LadderView
{
    private (string Key, int Room)? _meet; // someone met in a room

    private static string PpTheme(HomeBase home, int room) => home.Themes[room - 1] is { Length: > 0 } theme ? $"Salle {room} · {theme}" : $"Salle {room}";

    // ------------------------------------------------------------------ the page « Personnages »

    private void PpPage(HomeBase home, HomeBase.Shown shown, List<Portrait> portraits, Action<string, string> head, Panel panel)
    {
        head($"Ils vivent ici · {home.People.Count}/{home.Bedrooms}", home.People.Count == 0
            ? "Personne n'est encore sorti de son cadre. Chaque personnage incarné prend une chambre dans la maison."
            : "Ils changent de salle après chaque partie finie. Fais un tour au musée pour les croiser.");
        for (var i = 0; i < home.People.Count; i++) panel.Children.Add(PpSomeone(home, i, shown));

        var themed = Enumerable.Range(1, home.Rooms.Count).Where(r => home.Themes[r - 1].Length > 0).ToList();
        head("Incarner quelqu'un", $"Il faut une image de chaque rang, de D à S, dans {HomeBase.LooksNeeded} salles à thème, une chambre libre et {home.EmbodyPrice} pièces. "
            + "Une image compte pour une salle quand son titre partage un mot avec le thème.");
        if (themed.Count < HomeBase.LooksNeeded) panel.Children.Add(BsNote($"Salles à thème : {themed.Count}/{HomeBase.LooksNeeded}. Le thème d'une salle se choisit au musée."));
        var names = new Dictionary<string, (string Name, int Count)>(StringComparer.Ordinal);
        foreach (var p in portraits)
            foreach (var (key, name) in p.Who) names[key] = (names.TryGetValue(key, out var had) ? had.Name : name, had.Count + 1);
        var waiting = names.Where(n => home.People.All(p => p.Key != n.Key))
            .Select(n => (n.Key, n.Value.Name, n.Value.Count, Filled: themed.Sum(r => shown.Of(n.Key, r).Count(l => l.Count > 0)))).OrderByDescending(n => n.Filled).ThenByDescending(n => n.Count).ToList();
        foreach (var someone in waiting.Take(20)) panel.Children.Add(PpCandidate(home, someone.Key, someone.Name, someone.Count, themed, shown));
        if (waiting.Count == 0) panel.Children.Add(BsNote("Aucun autre personnage dans ta collection."));
        if (portraits.Any(p => p.Who.Count == 0))
            panel.Children.Add(BsNote("Des images ne disent pas qui elles montrent. Dans « Images », rangées par partie, tu peux indiquer leur personnage."));
    }

    // D C B A S, lit when there is one.
    private static WrapPanel PpRanks(IReadOnlyList<bool> have)
    {
        var line = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
        for (var r = 0; r < 5; r++)
        {
            var chip = have[r] ? Chip("DCBAS"[r].ToString(), AuRankColours[r].Bg, AuRankColours[r].Ink, "Tu l'as") : Chip("DCBAS"[r] + " manque", Brushes.Transparent, PaleInk, "Il manque une image de ce rang");
            if (!have[r]) (chip.BorderBrush, chip.BorderThickness, chip.Padding) = (PaleInk, new Thickness(1), new Thickness(7, 1, 7, 2));
            line.Children.Add(chip);
        }
        return line;
    }

    private static DockPanel PpRow(string text, UIElement right)
    {
        var row = new DockPanel { Margin = new Thickness(0, 6, 0, 0), LastChildFill = true };
        DockPanel.SetDock(right, Dock.Right);
        row.Children.Add(right);
        var words = Text(text, 13.5);
        words.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(words);
        return row;
    }

    private Border PpCandidate(HomeBase home, string key, string name, int count, List<int> themed, HomeBase.Shown shown)
    {
        var words = new StackPanel();
        words.Children.Add(Text(name, 16, weight: FontWeights.SemiBold));
        words.Children.Add(BsNote($"{count} {(count > 1 ? "images" : "image")} dans ta collection."));
        foreach (var room in themed.OrderByDescending(r => shown.Of(key, r).Count(l => l.Count > 0)).Take(6))
            words.Children.Add(PpRow(PpTheme(home, room), PpRanks(shown.Of(key, room).Select(l => l.Count > 0).ToList())));
        var full = home.FullRooms(key, shown).Count;
        var why = full < HomeBase.LooksNeeded ? $"Séries complètes : {full}/{HomeBase.LooksNeeded}." : home.People.Count >= home.Bedrooms ? "Il manque une chambre : agrandis la maison." : _repo.Coins() < home.EmbodyPrice ? "Tu n'as pas assez de pièces." : "";
        var button = Action($"Incarner : {home.EmbodyPrice} pièces…", "PrimaryButtonStyle", () => PpEmbody(home, key, name));
        button.Margin = new Thickness(0, 12, 0, 0);
        button.HorizontalAlignment = HorizontalAlignment.Left;
        button.IsEnabled = why.Length == 0;
        words.Children.Add(button);
        if (why.Length > 0) words.Children.Add(BsNote(why));
        var card = Card(words, new Thickness(16));
        card.Margin = new Thickness(0, 0, 0, 12);
        return card;
    }

    private static TextBox PpField(string text)
    {
        var field = Field(true);
        (field.Text, field.MinWidth, field.MaxWidth) = (text, 520, 520);
        return field;
    }

    private void PpEmbody(HomeBase home, string key, string name)
    {
        var body = new StackPanel { MaxWidth = 520 };
        body.Children.Add(Text($"{name} sort de son cadre et s'installe dans ta maison, pour {home.EmbodyPrice} pièces.", 13.5));
        var label = Text("Qui est-ce ? Deux ou trois phrases aident l'IA à lui donner sa voix (facultatif).", 13.5);
        label.Margin = new Thickness(0, 12, 0, 0);
        body.Children.Add(label);
        var about = PpField("");
        about.MaxLength = MuseumPeople.AboutLength;
        body.Children.Add(about);
        if (!ThemedDialog.Show(this, _styler.Applied, $"Incarner {name} ?", body, "Incarner", about)) return;
        BsChange((b, c) => b.Embody(key, name, about.Text, b.ShownIn(BaseLedger.Portraits(_repo, _repo.Collection())), c));
        LadderWorker.Instance.Kick();
    }

    private Border PpSomeone(HomeBase home, int index, HomeBase.Shown shown)
    {
        var who = home.People[index];
        var words = new StackPanel();
        words.Children.Add(Text(who.Name, 18, weight: FontWeights.SemiBold));
        words.Children.Add(Text($"Aperçu dans la salle au thème « {home.Themes[home.WhereIs(index) - 1]} ».", 13.5));
        if (who.Looks.Any(l => !l.Voiced)) words.Children.Add(BsNote("Le PC lui cherche sa voix : ses répliques vont changer."));
        foreach (var look in who.Looks)
        {
            var right = new StackPanel { Orientation = Orientation.Horizontal };
            right.Children.Add(PpRanks(shown.Of(who.Key, look.Room).Select(l => l.Count > 0).ToList()));
            right.Children.Add(Action("Répliques…", "SecondaryButtonStyle", () => PpLines(home, index, look)));
            words.Children.Add(PpRow(PpTheme(home, look.Room), right));
        }
        var buttons = new WrapPanel { Margin = new Thickness(0, 12, 0, 0) };
        void Add(UIElement b) { ((FrameworkElement)b).Margin = new Thickness(0, 0, 8, 8); buttons.Children.Add(b); }
        foreach (var room in home.FullRooms(who.Key, shown).Where(r => who.Looks.All(l => l.Room != r)))
        {
            var price = HomeBase.LookPrice(who);
            var add = (Button)BsBuy($"Lui ouvrir la salle {room} « {home.Themes[room - 1]} » : {price}", price, (b, c) => b.AddLook(index, room, b.ShownIn(BaseLedger.Portraits(_repo, _repo.Collection())), c));
            add.Click += (_, _) => LadderWorker.Instance.Kick();
            Add(add);
        }
        Add(Action("Changer sa description…", "SecondaryButtonStyle", () => PpAbout(index, who)));
        words.Children.Add(buttons);
        var card = Card(words, new Thickness(16));
        card.Margin = new Thickness(0, 0, 0, 12);
        return card;
    }

    private void PpAbout(int index, HomeBase.Companion who)
    {
        var body = new StackPanel { MaxWidth = 520 };
        body.Children.Add(Text("Toutes ses répliques seront réécrites, celles que tu as changées aussi.", 13.5));
        var about = PpField(who.About);
        about.MaxLength = MuseumPeople.AboutLength;
        body.Children.Add(about);
        if (!ThemedDialog.Show(this, _styler.Applied, $"Qui est {who.Name} ?", body, "Réécrire ses répliques", about)) return;
        BsChange((b, _) => b.Rewrite(index, about.Text));
        LadderWorker.Instance.Kick();
    }

    private void PpLines(HomeBase home, int index, HomeBase.Look look)
    {
        var body = new StackPanel { MaxWidth = 520 };
        var fields = new List<TextBox>();
        for (var r = 0; r < 5; r++)
        {
            body.Children.Add(Text($"Rang {"DCBAS"[r]}", 13, weight: FontWeights.SemiBold));
            var field = PpField(look.Lines[r]);
            field.MaxLength = MuseumPeople.LineLength;
            fields.Add(field);
            body.Children.Add(field);
        }
        if (!ThemedDialog.Show(this, _styler.Applied, $"{home.People[index].Name}, {PpTheme(home, look.Room).ToLowerInvariant()}", body, "Garder", fields[0])) return;
        BsChange((b, _) =>
        {
            var changed = false;
            for (var r = 0; r < 5; r++) changed |= b.SetLine(index, look.Room, r, fields[r].Text);
            return changed;
        });
    }

    /// <summary>The player says who a game's pictures show.</summary>
    private void PpName(LadderGame game)
    {
        var now = MuseumPeople.WhoIn(game.Subject).Values.FirstOrDefault() ?? "";
        if (ThemedDialog.AskText(this, _styler.Applied, "Qui voit-on dans cette partie ?", "Le personnage de toutes ses images", now) is not { } name || name.Trim() == now) return;
        if (!BaseLedger.Name(_repo, game.Id, name)) return;
        SyncService.Instance.RunSoon();
        ShowTab();
    }

    // ------------------------------------------------------------------ a room and its theme

    private void PpThemeOf(HomeBase home, int room)
    {
        var body = new StackPanel { MaxWidth = 520 };
        body.Children.Add(Text($"Un à {MuseumPeople.ThemeWords} mots, par exemple « plage mer sable ». Une image va avec la salle quand son titre partage un de ces mots. Deux salles ne peuvent pas avoir le même mot."
            + (home.ThemeCost(room) > 0 ? $" En changer coûte {HomeBase.ThemePrice} pièces." : " Le premier thème est gratuit, en changer coûtera " + HomeBase.ThemePrice + " pièces."), 13.5));
        var field = PpField(home.Themes[room - 1]);
        field.MaxLength = 60;
        body.Children.Add(field);
        string? Wrong() => home.ThemeRefusal(room, field.Text) switch
        {
            "empty" => "Écris au moins un mot de trois lettres.", "taken" => "Une autre salle a déjà un de ces mots.", "lived" => "Quelqu'un vit déjà dans cette salle : son thème ne change plus.",
            _ => home.ThemeCost(room) > _repo.Coins() ? $"Il te faut {HomeBase.ThemePrice} pièces." : null,
        };
        if (!ThemedDialog.Show(this, _styler.Applied, $"Le thème de la salle {room}", body, "Choisir", field, Wrong)) return;
        BsChange((b, c) => b.SetTheme(room, field.Text, c));
    }

    /// <summary>Someone is in the room.</summary>
    private Border PpHere(HomeBase home, HomeBase.Companion who, int room, HomeBase.Shown shown)
    {
        var line = new DockPanel { LastChildFill = true };
        var talk = Action("Aller lui parler", "PrimaryButtonStyle", () => { _meet = (who.Key, room); ShowTab(); });
        talk.VerticalAlignment = VerticalAlignment.Center;
        talk.IsEnabled = home.Forms(who, room, shown).Any(f => f is not null);
        DockPanel.SetDock(talk, Dock.Right);
        line.Children.Add(talk);
        var words = Text(talk.IsEnabled ? $"{who.Name} est ici." : $"{who.Name} est ici, mais aucune de ses images de cette salle ne te reste.", 16, weight: FontWeights.SemiBold);
        words.VerticalAlignment = VerticalAlignment.Center;
        line.Children.Add(words);
        var card = Card(line, new Thickness(16));
        card.Margin = new Thickness(0, 0, 0, 12);
        return card;
    }

    // ------------------------------------------------------------------ meeting someone

    /// <summary>Each click is a heart; enough of them, and the next shape comes with its line, from D to S. Nothing to win or to lose.</summary>
    private UIElement? BuildMeeting(HomeBase home, HomeBase.Shown shown)
    {
        if (_meet is not { } meet || meet.Room > home.Rooms.Count || home.People.FirstOrDefault(p => p.Key == meet.Key) is not { } who || who.Looks.FirstOrDefault(l => l.Room == meet.Room) is not { } look) return null;
        var forms = home.Forms(who, meet.Room, shown);
        var ranks = Enumerable.Range(0, 5).Where(r => forms[r] is not null).ToList();
        if (ranks.Count == 0) return null;
        var (at, hearts, seenAll) = (0, 0, false);

        var picture = new Image { Stretch = Stretch.Uniform };
        var sky = new Canvas { IsHitTestVisible = false, ClipToBounds = true };
        var stage = new Grid { Background = Brushes.Transparent, Cursor = Cursors.Hand, ClipToBounds = true, Children = { picture, sky } };
        var words = new StackPanel();
        words.Children.Add(Text(who.Name, 22, weight: FontWeights.SemiBold));
        words.Children.Add(BsNote(PpTheme(home, meet.Room)));
        var chips = new WrapPanel { Margin = new Thickness(0, 12, 0, 0) };
        words.Children.Add(chips);
        var says = Text("", 18);
        says.Margin = new Thickness(0, 14, 0, 18);
        words.Children.Add(says);
        var bar = new Bar(14, new SolidColorBrush(Rgb2(0xD6336C)));
        words.Children.Add(bar.Track);
        var note = BsNote("");
        words.Children.Add(note);
        var after = new WrapPanel { Margin = new Thickness(0, 12, 0, 0) };
        words.Children.Add(after);

        void Draw()
        {
            var rank = ranks[at];
            picture.Source = Picture(forms[rank]!.Shot.ImagePath);
            says.Text = $"« {look.Lines[rank]} »";
            chips.Children.Clear();
            for (var i = 0; i < ranks.Count; i++)
            {
                var chip = i <= at || seenAll ? Chip("DCBAS"[ranks[i]].ToString(), AuRankColours[ranks[i]].Bg, AuRankColours[ranks[i]].Ink) : Chip("?", PaleFill, PaleInk);
                if (i == at) { chip.BorderThickness = new Thickness(2); chip.BorderBrush = AuRankColours[ranks[i]].Ink; }
                chips.Children.Add(chip);
            }
            Hearts();
            after.Children.Clear();
            if (seenAll)
            {
                foreach (var (label, by) in new[] { ("‹ Forme d'avant", -1), ("Forme suivante ›", 1) })
                {
                    var step = Action(label, "SecondaryButtonStyle", () => { at += by; Draw(); });
                    step.Margin = new Thickness(0, 0, 8, 8);
                    step.IsEnabled = at + by >= 0 && at + by < ranks.Count;
                    after.Children.Add(step);
                }
                var large = Action("Voir en grand", "SecondaryButtonStyle", () =>
                {
                    (_bsPicked, _bsList) = (forms[ranks[at]]!.Shot.ImagePath, ranks.Select(r => forms[r]!.Shot.ImagePath).ToList());
                    _meet = null;
                    ShowTab();
                });
                large.Margin = new Thickness(0, 0, 8, 8);
                after.Children.Add(large);
            }
        }
        void Hearts()
        {
            var need = HomeBase.Hearts(ranks[at]);
            bar.Set(seenAll ? 1 : hearts / (double)need);
            note.Text = seenAll ? "Tu as vu toutes ses formes de cette salle." + (ranks.Count < 5 ? " Il en manque : retrouve une image de ces rangs." : "")
                : $"♥ {hearts}/{need} · clique sur l'image pour lui envoyer des cœurs.";
        }
        stage.MouseLeftButtonDown += (_, e) =>
        {
            Heart(sky, e.GetPosition(sky));
            if (seenAll) return;
            if (++hearts < HomeBase.Hearts(ranks[at])) { Hearts(); return; }
            hearts = 0;
            if (at + 1 < ranks.Count) at++; else seenAll = true;
            Draw();
            picture.BeginAnimation(OpacityProperty, new DoubleAnimation(0.2, 1, TimeSpan.FromMilliseconds(350)));
        };
        Draw();
        var back = Action("Revenir au musée", "SecondaryButtonStyle", () => { _meet = null; ShowTab(); });
        back.Margin = new Thickness(0, 14, 0, 0);
        words.Children.Add(back);
        return AuPage(stage, AuWords(words));
    }

    private static Color Rgb2(int rgb) => Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);

    // A heart flies up from the click and fades.
    private static void Heart(Canvas sky, Point from)
    {
        var size = 26 + Random.Shared.Next(18);
        var heart = new TextBlock { Text = "♥", FontSize = size, Foreground = new SolidColorBrush(Rgb2(0xE64980)) };
        Canvas.SetLeft(heart, from.X - size / 2.0 + Random.Shared.Next(-10, 11));
        Canvas.SetTop(heart, from.Y - size);
        sky.Children.Add(heart);
        var time = TimeSpan.FromMilliseconds(900);
        var fade = new DoubleAnimation(1, 0, time);
        fade.Completed += (_, _) => sky.Children.Remove(heart);
        heart.BeginAnimation(Canvas.TopProperty, new DoubleAnimation(from.Y - size - 120, time) { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut } });
        heart.BeginAnimation(OpacityProperty, fade);
    }

    internal void ShowRoomForCheck(int room) { ShowBaseForCheck(); _muRoom = room; ShowTab(); }

    internal void ShowMeetingForCheck(string key, int room) { _meet = (key, room); ShowTab(); }
}
