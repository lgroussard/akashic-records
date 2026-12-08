# Personnalisation (edit mode, v1): shared rules for PC and phone

The user changes the Nouveau look of one section or of the whole app: colours, title font, shapes, text size.
Classique never changes. Approved mockup: `D:\tmp\redesign\mockups-3\EditMode-v1.png` (2026-12-06), with one change from
the user: edit mode is entered **from the settings only** (no header button, no long press).

## 1. Storage: table `LookTweak`, synchronised

```sql
CREATE TABLE IF NOT EXISTS LookTweak (
    Id INTEGER PRIMARY KEY AUTOINCREMENT,
    Scope TEXT NOT NULL,      -- "*" (whole app) or a section name (§2)
    Mode TEXT NOT NULL,       -- "light", "dark" (colours) or "" (everything else)
    Key TEXT NOT NULL,        -- §3
    Value TEXT NOT NULL,      -- §3
    CreatedAt TEXT NOT NULL,
    UpdatedAt TEXT NOT NULL
);
```

Catalog entry on both sides: `LookTweak`, MatchColumns `Scope, Mode, Key` (one value per scope/mode/key). French name
« Personnalisation ». Phone: Room entity + migration to the next version. Hub: nothing to deploy (generic rows).
Deleting a row = that value goes back to the origin. « Revenir à l'origine » deletes the scope's rows; « Tout remettre à
l'origine » deletes all rows.

## 2. Scopes (section names, the PC's `RedesignTheme.Section` names)

`Recettes, Journal, Notes, Poesie, ArchiveArt, References, Organisation, Calendrier, Collections, Photos, Documents,
Budget, Musique` and, phone only, `Courses, Tickets, Lecture, MotsCroises`. A device ignores scopes it has no screen for.
Order of application: origin < `*` < the section's own scope.

## 3. Keys

| Key | Mode | Value | Meaning |
|---|---|---|---|
| `page` | light/dark | `#RRGGBB` | page background |
| `accent` | light/dark | `#RRGGBB` | main colour (primary buttons, selected chip) |
| `ink` | light/dark | `#RRGGBB` | text |
| `card` | light/dark | `#RRGGBB` | cards and fields |
| `titleFont` | "" | `YoungSerif` `Fraunces` `Cormorant` `Caveat` `Inter` | the section's display (title) font |
| `buttonShape` | "" | `pill` `round` `square` | buttons and chips: fully round / 10 px corners / 3 px corners |
| `cardRadius` | "" | integer `0`–`24` | card corners (px PC, dp phone) |
| `textScale` | "" | `0.9`–`1.3` (dot decimal) | everything a bit bigger / smaller (PC: zoom of the section; phone: font scale) |
| `pageOpacity` | "" | `0.4`–`1` (dot decimal) | PC only: how opaque the section page is (origin 0.88, the desktop shows through the rest); cards and fields = min(1, value + 0.08). The phone ignores it (its pages are opaque). Edited in Formes. |

Unknown keys or bad values are ignored (a newer device may write keys an older one doesn't know).

## 4. Derived colours (same formulas on both devices)

`mix(a, b, t)` = linear RGB mix in sRGB space, `contrast` = WCAG 2.x ratio.

- When `page` is set: pageAlt = mix(page, inkOrOrigin, 0.05).
- When `ink` or `page` is set: inkSoft = mix(ink, page, 0.15); inkMuted = the first mix(ink, page, t), t from 0 up in
  steps of 0.02, whose contrast against page drops below 5.5, taking the previous step; inkFaint = same with 4.6.
  Tint ink / chip ink = inkSoft.
- When `accent` or `page` is set: onAccent = white if contrast(white, accent) ≥ contrast(#1A1A1A, accent), else #1A1A1A;
  accentText (accentInk on phone) = accent moved toward ink in steps of 0.05 until contrast against page ≥ 4.5;
  tint (accentSoft, chip) = mix(page, accent, 0.14); tintStrong = mix(page, accent, 0.24); chip selected bg = accent.
- When `card` is set: field = card; fieldLine / outline = mix(card, ink, 0.18).
- **Refusal:** the editor never saves an ink/page pair under 7:1, nor an accent whose best onAccent is under 4.5:1. It shows
  « Pas assez lisible : choisis une couleur plus foncée / plus claire » and keeps the previous value.

## 5. « Prendre les couleurs d'une photo »

Pick an image; downscale to ~64 px wide; quantise each pixel to 4 bits per channel; count buckets; keep the 8 most
common. Light mode: page = the lightest bucket with lightness ≥ 0.85 (else the lightest, mixed 80 % toward white); ink =
the darkest bucket mixed 60 % toward black; accent = the most saturated bucket with lightness 0.3–0.65. Dark mode: the
same with light/dark swapped. Then apply §4 (refusal → nudge ink to pure black / white). The result fills the draft; the
user can still change each colour.

## 6. Edit mode

- Entry: Réglages → « Personnalisation » row (only in Nouveau): « N sections changées · Modifier… » and « Tout remettre à
  l'origine ». PC: closes the settings and opens edit mode on the current section (or Recettes). Phone: opens a list of
  sections, then that section with the panel.
- A purple badge « ✎ Mode édition · Échap pour sortir » (phone: « ✎ Édition » + the panel's Annuler).
- Panel: « Tu personnalises » + the section (PC: a picker to change section), tabs **Couleurs** (page, principale, encre,
  cartes, 5 suggested accents + free picker, « Prendre les couleurs d'une photo… »), **Écriture** (5 title fonts shown
  in the section's title, « origine » marked; text size slider), **Formes** (3 button shapes, card corner slider),
  **Taille** (text size slider; on the phone it lives under Écriture). « Appliquer à : <section> seulement / Toute l'app »,
  Annuler / Garder, « Revenir à l'origine pour cette section ». Each colour row has ↺ (back to origin for that key).
- Changes show live on the screen as a draft; Garder writes the rows, Annuler / Échap drops the draft.
- PC only: while editing, clicks on the page don't act; a dashed outline follows the element under the mouse; a click
  opens the tab that controls it (button → Couleurs/principale, title → Écriture, card → Formes, else Couleurs).
- Colours are edited for the theme in use (light or dark); the panel says « en clair » / « en sombre ».

## 7. Not in v1

Changing one single element on its own; own icons; « Signatures » look packs.
