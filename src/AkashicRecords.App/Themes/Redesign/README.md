# Redesign tokens (style Nouveau)

Every colour, font, radius and size of the redesigned screens is a named resource (a token, `Rd.*`).
Views and styles read them with `DynamicResource`, never a literal value, so switching light/dark or
section is only a matter of swapping dictionaries.

## Files

| File | Holds |
| --- | --- |
| `Base.xaml` | Shared values, identical everywhere: Inter, radii, sizes, spacing (8 grid). |
| `Styles.xaml` | Shared styles (buttons, chips, cards, fields, tick box, tabs, menus, combo box, date picker) and the app's classic keys they replace (`DarkComboBoxStyle`, `DarkDatePickerStyle`, card and button styles), built on tokens only. |
| `Styles.Forms.xaml` | More shared styles (toggle chip, segmented switch, outlined button, overline) and one more classic key redefined (`SubTabStyle`). Merges `Base.xaml` + `Styles.xaml`: a section merges it alone. |
| `Archives.Layout.xaml` | The Archives frame shared by its two personalities (`Photos`, `Documents`). |
| `<Section>.xaml` | The section's layout styles and its tokens that do not change with the theme (display font, converters, sizes). Merges `Base.xaml` and `Styles.xaml`. |
| `<Section>.Light.xaml` | The section's colour tokens in light. |
| `<Section>.Dark.xaml` | The same keys, in dark. |

`RedesignTheme.Create(section, dark)` merges `<Section>.xaml` + the light or dark set; the view puts the
result on its root. The theme comes from the « Thème » setting (`AppConfig.AppTheme`: Système / Clair / Sombre;
Système follows Windows' app mode and switches live).

## Translucent pages

As the classic look, the redesigned screens let the desktop show through a little: `Base.xaml` holds `Rd.PageOpacity`
(0.88) and `Rd.SurfaceOpacity` (0.96); `RedesignTheme.Create` applies them to the page brushes (`Rd.Page`, `Rd.PageAlt` and
the full-area backgrounds listed in `PageKeys`) and to the surfaces (`SurfaceKeys`). A view that paints its own page says
so with `IStyledSection.OwnsPage`; MainWindow then drops its dark section backdrop.

## Adding a section

1. Write `<Section>.xaml` (layout) and `<Section>.Light.xaml` + `<Section>.Dark.xaml` (colours) in this folder.
   Start from `Recettes.*`: the two colour sets must define the same keys, including the shared ones the
   styles read (`Rd.Page`, `Rd.PageAlt`, `Rd.Surface`, `Rd.Field`, `Rd.FieldLine`, `Rd.Line`, `Rd.Ink`,
   `Rd.InkSoft`, `Rd.InkMuted`, `Rd.InkFaint`, `Rd.Accent`, `Rd.OnAccent`, `Rd.AccentText`, `Rd.ChipSelectedBg`,
   `Rd.Tint`, `Rd.TintStrong`, `Rd.TintInk`, `Rd.Shadow.Card`, `Rd.CardLine`) plus any of the section's own.
2. Add one member, named like the files, to `RedesignTheme.Section`.
3. Give the view an inner style root (a `Border` inside the UserControl: the UserControl's own Resources hold the
   classic values of the keys and would win over a dictionary merged there) and a `Themes.SectionStyler` on it;
   implement `Themes.IStyledSection` (`ApplyAppStyle` calls `SectionStyler.Apply()` and rebuilds what code draws;
   `OwnsPage` returns `IsNew`). MainWindow calls it when « Style de l'app » or « Thème » changes. A screen whose tabs
   have different personalities switches `SectionStyler.Section` (see `ArchivesView`; `JournauxView` sets it to null on a
   tab without a redesign). This is the only mechanism: every redesigned screen (Recettes, Journal, Notes, Poésie, Archive
   artistique, Références, Organisation, Calendrier, Collections, Archives, Budget) and the music player go through it.
4. Elements reach the keys with `DynamicResource`; code-built elements use `SetResourceReference` or
   `StyleRoot.FindResource` (not the view's own `FindResource`, which starts above the style root). Blocks that move in
   Nouveau can be placed by style (`Grid.Row` / `Grid.Column` setters, see `BudgetView`), so Classique keeps its order.

## Desktop widgets (« Style des widgets »)

Film du jour, Plats de la semaine, Rappels, the music ⤓ pill and the calendar card follow their own setting
(`AppConfig.WidgetStyle`, independent of « Style de l'app », like the phone) and « Thème ». Each window declares its classic
colours, faces and sizes as `W.*` keys in its Window.Resources (Classique = exactly those); `Themes/WidgetStyler` puts the
section's dictionary on the card (`WidgetCard`) in Nouveau and points the `W.*` keys at its tokens (card at 0.94 opacity,
text 12 px or more). Sections: Collections (film), Recettes (plats), Calendrier (rappels, carte), Musique (⤓).
Captures: `--screenshot Widget:Film|Recipes|Reminders|Toast` (fixed sample content), `SaveWidget:None`; `--style` forces the
widget style too.

## Poésie « Encre de nuit »

Designed dark first (`Poesie.Dark.xaml`); the light set is the pale « vélin » of the board. Fonts: `Rd.Font.Verse`
(Cormorant Garamond, `Fonts/cormorant_garamond_{regular,italic,semibold,semibold_italic}.ttf`) for verse and titles,
`Rd.Font.Hand` (Caveat, `Fonts/caveat_{regular,semibold}.ttf`) for everything written in the margin; Georgia and
Segoe Print stand in if a file is missing. The layout moves done in code (book header folded, plumier under the sheet,
tags and Image… / Supprimer in the margin, observations written there) are in `Views/JournauxView.Poesie.cs`.
Captures: `--screenshot Art:Poetry` (shelf), `Art:Poetry:Editor` (poem open), `Art:Poetry:Menu` (recueil fly-out).

## Dark rule (unless the section's brief says otherwise)

- Background: the section's own hue at about 8–12 % lightness, slightly saturated; never pure black, never
  the same grey as another section.
- Surfaces / cards: same hue, a few % lighter. Cards get `Rd.CardLine` + `Rd.Card.BorderThickness` = 1 instead
  of a shadow (`Rd.Shadow.Card` at opacity 0).
- Text: the light set's paper colour; muted text about 60–65 % of it.
- Accent: the light accent, lifted until text in it reaches 4.5:1 on the background.
- Photos unchanged; ruled lines and dividers toned down.

Captures: `AkashicRecords.App.exe --screenshot Journaux:Recipes out.png --style new --theme dark`.
