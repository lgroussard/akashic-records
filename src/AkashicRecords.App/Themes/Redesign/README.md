# Redesign tokens (style Nouveau)

Every colour, font, radius and size of the redesigned screens is a named resource (a token, `Rd.*`).
Views and styles read them with `DynamicResource`, never a literal value, so switching light/dark or
section is only a matter of swapping dictionaries.

## Files

| File | Holds |
| --- | --- |
| `Base.xaml` | Shared values, identical everywhere: Inter, radii, sizes, spacing (8 grid). |
| `Styles.xaml` | Shared styles (buttons, chips, cards, fields, tick box, tabs, menus) built on tokens only. |
| `<Section>.xaml` | The section's layout styles and its tokens that do not change with the theme (display font, converters, sizes). Merges `Base.xaml` and `Styles.xaml`. |
| `<Section>.Light.xaml` | The section's colour tokens in light. |
| `<Section>.Dark.xaml` | The same keys, in dark. |

`RedesignTheme.Create(section, dark)` merges `<Section>.xaml` + the light or dark set; the view puts the
result on its root. The theme comes from the « Thème » setting (`AppConfig.AppTheme`: Système / Clair / Sombre;
Système follows Windows' app mode and switches live).

## Adding a section

1. Write `<Section>.xaml` (layout) and `<Section>.Light.xaml` + `<Section>.Dark.xaml` (colours) in this folder.
   Start from `Recettes.*`: the two colour sets must define the same keys, including the shared ones the
   styles read (`Rd.Page`, `Rd.PageAlt`, `Rd.Surface`, `Rd.Field`, `Rd.FieldLine`, `Rd.Line`, `Rd.Ink`,
   `Rd.InkSoft`, `Rd.InkMuted`, `Rd.InkFaint`, `Rd.Accent`, `Rd.OnAccent`, `Rd.AccentText`, `Rd.ChipSelectedBg`,
   `Rd.Tint`, `Rd.TintStrong`, `Rd.TintInk`, `Rd.Shadow.Card`, `Rd.CardLine`) plus any of the section's own.
2. Add one member, named like the files, to `RedesignTheme.Section`.
3. Have the section's view merge `RedesignTheme.Create(section, RedesignTheme.IsDark(config))` into its root
   when `RedesignTheme.IsNew(config)` (see `JournauxView.ApplyStyleDictionary`), and re-apply it when the
   style or theme changes.

## Dark rule (unless the section's brief says otherwise)

- Background: the section's own hue at about 8–12 % lightness, slightly saturated; never pure black, never
  the same grey as another section.
- Surfaces / cards: same hue, a few % lighter. Cards get `Rd.CardLine` + `Rd.Card.BorderThickness` = 1 instead
  of a shadow (`Rd.Shadow.Card` at opacity 0).
- Text: the light set's paper colour; muted text about 60–65 % of it.
- Accent: the light accent, lifted until text in it reaches 4.5:1 on the background.
- Photos unchanged; ruled lines and dividers toned down.

Captures: `AkashicRecords.App.exe --screenshot Journaux:Recipes out.png --style new --theme dark`.
