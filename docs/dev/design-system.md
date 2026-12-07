# The app's design system

One palette, type scale, spacing, focus and motion set for everything the app itself draws: the
Home screen and its tiles, the sky's chrome, the Explorer, Memories, Projects, Studio, the readers,
Settings, and the frame around a dashboard. The Android launcher uses the same names
([Android](#android)).

The tokens are CSS custom properties on `:root` in [`app/src/index.css`](../../app/src/index.css).
Use them; do not write a new literal where a token fits. A check keeps the palette honest
([The palette check](#the-palette-check)).

**A dashboard's page is its author's.** What an author wrote inside a dashboard (its data, layout,
type, colours and density) is never restyled by these tokens. The page gets its own
`--rhythm-*` names from `app/src/dashboardFrame.ts`; those are a separate contract with
dashboard authors, with values of their own, and they do not change when these do. The app styles
only what it draws around a dashboard ([The dashboard frame](#the-dashboard-frame)).

## Tokens

### Surfaces, darkest first

| Token | Value | Job |
|---|---|---|
| `--ui-sky` | `#0b1015` | the page and the living sky |
| `--ui-night` | `#101a22` | a full view drawn over the sky (a panel, a reader) |
| `--ui-surface` | `#17252e` | cards, bars and sheets |
| `--ui-raised` | `#20303b` | a control or row lifted off a surface |
| `--ui-card` | `linear-gradient(126deg, #1c3037, #17252e 54%, #14212b)` | a card's fill |

### Lines

| Token | Value | Job |
|---|---|---|
| `--ui-edge` | `#435a64` | a card's own edge, at rest |
| `--ui-edge-strong` | `#8eafa9` | that edge under a pointer |
| `--ui-line` | `#415560` | a rule between regions; the border around a labelled control |
| `--ui-line-strong` | `#678490` | a boundary that alone marks a control (3:1 on every surface) |
| `--ui-divider` | `rgb(89 118 126 / 0.31)` | a quiet rule inside a surface: under a header, between rows |

### Text: three levels

| Token | Value | Job |
|---|---|---|
| `--ui-ink` | `#eef4f3` | the thing itself: names, titles and values |
| `--ui-soft` | `#b8c8cc` | its label, and reading text |
| `--ui-faint` | `#9cafb5` | its metadata: times, counts, sources. Nothing a person must read is fainter |

A screen reads in three levels, not ten: ink for the thing, soft for its label, faint for its
metadata. Hierarchy beyond that comes from size and weight, never from a fourth grey.

### Accents: each has one job

| Token | Value | Job |
|---|---|---|
| `--ui-mint` | `#a4daca` | opens something, or is on: an opening arrow, a link, an active mark |
| `--ui-mint-fill` | `#244039` | behind a chosen control |
| `--ui-mint-edge` | `#6a9589` | the border round a chosen control |
| `--ui-focus` | `#b5e7da` | the keyboard focus ring, and nothing else |
| `--ui-lilac` | `#cbb6ed` | discovery: an insight, something found |
| `--ui-lilac-fill` | `#292737` | behind a discovery |
| `--ui-amber` | `#e6c487` | stale data, always beside the words that say so |
| `--ui-alert` | `#e08a97` | real attention only: a failure, a reading out of range |

Mint is not a decoration colour. A word in mint says "this opens" or "this is on"; a word in
lilac says "this was found". Amber never stands alone: colour is never the only sign that data
is old.

### Measured contrast

Checked by the palette check. Each figure is the lowest over sky, night, surface, raised and both
ends of the card gradient.

| Text | Lowest ratio | Where |
|---|---|---|
| ink | 12.19 : 1 | on raised |
| soft | 7.87 : 1 | on raised |
| faint | 5.95 : 1 | on raised |
| mint, focus, lilac, amber, alert | 5.33 : 1 or more | alert on raised |

On a chosen control (`--ui-mint-fill`) ink, soft, faint and mint all stay above 4.5 : 1, and on a
discovery (`--ui-lilac-fill`) ink, soft, faint and lilac do. The focus ring and `--ui-line-strong`
are at least 3 : 1 against every surface.

### Data colours stay

Colours that mean something in the data are not tokens and do not change: health teal `#75d8b9`,
knowledge blue `#9ccfe0`, memory purple `#b6a6cc`, caution `#c1a66d`, the glucose zones, the
sport and sleep-stage colours and chart series. Replace one only when it is an accidental
near-copy of a token used for a token's job.

### Translucent variants

A token at lower strength is a mix, not a new literal:

```css
background: color-mix(in srgb, var(--ui-mint) 12%, transparent);
border-color: color-mix(in srgb, var(--ui-edge) 60%, transparent);
```

## Type

| Token | Size | Use |
|---|---|---|
| `--ui-text-eyebrow` | 11 px | a short uppercase eyebrow or a column head, never running text |
| `--ui-text-meta` | 12 px | times, counts, sources, freshness: the smallest running text |
| `--ui-text-small` | 13 px | labels, controls, secondary lines |
| `--ui-text-body` | 14 px | reading text in panels and lists |
| `--ui-text-title` | 15 px | a card's or a row's name |
| `--ui-text-lead` | 16 px | a reader's body text, a panel's lead line |
| `--ui-text-section` | 18 px | a section's heading |
| `--ui-text-page` | 21 px | a view's title |

- **Two families.** `--ui-display` (Manrope) for names, titles and key values; `--ui-font`
  (DM Sans) for everything read. A large focal value (a glucose reading, a sleep score) may go
  beyond the scale; it stays Manrope.
- **Nothing below 11 px.** Text a person must read is 12 px or more. 11 px is only for a short
  uppercase eyebrow or a table's column head.
- **Numbers and times** use `font-variant-numeric: tabular-nums`, so a column of times shares
  a right edge and a ticking clock does not jitter.
- **Uppercase eyebrows** keep modest tracking, about `0.08em`, never wide letter spacing.
- **Weights.** Reading text 400; labels 500; names and titles 600 to 650. Light weights (300 to
  350) only for a large value that is at least 28 px.
- **Sentence case** for names and titles as their author wrote them; one line with an ellipsis
  where space is short, never a clipped word with no ellipsis.

## Space and corners

Space is on a 4 px grid: `--ui-space-1` 4, `-2` 8, `-3` 12, `-4` 16, `-6` 24, `-8` 32.

- Related things (a value and its unit, a label and its control): 4 to 8 apart.
- Things in one group (rows in a list, buttons in a row): 12 to 16 apart.
- Regions (a panel's sections, the header and the content): 24 apart.

Corners: `--ui-radius-chip` 6 (a tag, a small badge), `--ui-radius-control` 8 (a button, a field,
a select), `--ui-radius-panel` 10 (a notice, a box inside a panel), `--ui-radius-card` 14 (a card,
a dashboard's frame). A pill (a segmented control's track, a round icon button) is the one
exception, at full rounding.

## Focus

- Every keyboard target shows a ring when it has keyboard focus: `--ui-focus-ring` (2 px, the
  focus colour) at `--ui-focus-offset` (3 px). `index.css` gives it to buttons, links, fields,
  selects, `summary` and anything with a `tabindex`.
- A ring is never removed without a replacement that is at least as visible (the sky's stars draw
  their own outline instead).
- A card that opens takes a 3 px ring inset 4 px (`outline-offset: -4px`), so it is not clipped by
  the card's neighbours.
- The one exception: a dashboard's page in the reader, a panel or full screen. Its sealed frame is
  a tab stop into the author's document, and the frame shows no ring of its own; what shows inside
  is the author's to draw.
- A heading is not a keyboard target, but a view may give it the focus when what it shows changes,
  and a browser can ring it then after a touch. On the phone's sky that ring shows once a key has
  been used there, and not before (`data-keys` on `.explorer`).

## Touch

- A touch target measures 44 × 44 px or more (`--ui-target`), by padding or by a pseudo-element
  around a small glyph. A row in a list counts as a target when the whole row is pressable.
- Controls a person types into are 16 px on phones, so the browser does not zoom the page.
- Phones: the safe-area insets (`env(safe-area-inset-*)`) are kept clear, and nothing scrolls the
  page sideways at 320 px.

## The phone's bar

On a phone a slim bar sits under every dashboard, Memories and the sky, with the ones open to move
between ([screens.md](screens.md#one-place-per-thing-on-a-phone)).

- `--phone-bar` is the room it takes at the foot of the screen: 48 px and the bottom safe area on a
  phone, 0 on a desktop and in the launcher. A view that reaches the foot of a phone's screen ends
  above it: `max(var(--phone-bar), env(safe-area-inset-bottom, 0px))` under its last controls, never
  the two added up. Nothing else measures the bar or repeats its height.
- `--ui-surface` with a `--ui-line` above it. The one shown is in the middle in `--ui-mint`
  (`--ui-text-title`, the display family); the ones beside it are `--ui-soft` (`--ui-text-small`).
  A name is one line and ends in an ellipsis.
- It unfolds in place into a list of 48 px rows over the page: no popup, nothing dimmed behind it.
  The one shown has `--ui-mint-fill` behind it, as a chosen row has elsewhere.
- A slide follows the finger and settles in 240 ms; with reduced motion nothing moves.
- Horizontal swipes on a page stay the page's. Only one that starts on the bar is the bar's.

## Memories on a phone

On a phone (the app's one rule, `phoneRule` in `openPlaces.ts`) Memories shows the memories first. It
is the desktop's view, one tree (`MemoryView.tsx`, `MemoryList.tsx`), with the phone's parts in
`memoryPhone.ts` and the last blocks of `MemoryView.css`. What a desktop has in sight is folded behind
one line, never left out.

- **The list, top to bottom:** the title; one row with the search box and **Filter**; the sections, a
  strip that scrolls across and stays at the top; then the memories. A row is the memory's words,
  three lines at most, and one line with its day and its collection. Its whole width opens it.
- **Three things unfold in place,** each from a button that says so (`aria-expanded`): **Filter** under
  the search box (every filter, **Choose several** and the count), **+ Save a memory** at the bottom
  (the whole form, with Save pages from your browser in it), and **More** on an open memory. None is a
  popup and nothing is dimmed. Filter shows how many filters are in force, with the one tap that
  clears them beside it. In it each pick's name is over its choice, so a choice is read whole.
- **An open memory** is the way back, its words at reading size (`--ui-text-lead`), and two short lines
  of facts whose states stay words (Draft, Held, a ticket's state). Edit, Add a note and More stand at
  the bottom. More has everything else, and its steps open there. What to know before relying on the
  words (held for review, replaced, flagged for a check) stays above them, outside More.
- **The other sections** have the same title, search box and strip, with their own controls below.
  Filter and the save line belong to the list alone. A search from another section goes to the list.
- **The bottom line** ends above the app's bar, the phone's own bottom edge or its keyboard, whichever
  takes most (`--phone-bar`, the safe area, `--memory-keyboard`), and the list scrolls clear of it.
- **Folded is `hidden`,** so typed words and chosen filters stay through a fold, a turn of the phone, a
  refresh and a visit to another open page. Escape folds what is unfolded first.
- **Focus** goes into what unfolds and back to what opened it. The title takes focus only so that a
  screen reader starts there (`tabindex="-1"`): it is no keyboard target, so it shows no ring.
- A new filter goes into Filter, and a new control of an open memory under More.
  `app/tests/memory-phone-controls.test.tsx` reaches every control by its name in the place it has and
  counts them, so one left out or put elsewhere fails there.

## Motion

- A change of colour, border or background takes 120 to 180 ms (`--ui-fast`, `--ui-calm`) with
  `--ui-ease`. Larger motion that exists already (the sky, panels growing out of their tiles, and
  in the launcher a page growing out of its card) stays as it is.
- Everything honours `prefers-reduced-motion: reduce`: `App.css` turns animation and transitions
  off for the whole app when it is set, and the "Pause ambient motion" setting pauses the sky.

## Selection and state

- **Selection is never colour alone.** A chosen option also has a border, a fill or a mark, and
  it still reads with colour removed (greyscale). The shared pattern (`.segmented` in `App.css`):
  `--ui-mint-fill` behind, a 1 px border of `--ui-mint-edge`, the label in ink; an option not chosen has no fill and its label in
  soft. The weight stays the same, so choosing never shifts the row.
- **On and off** settings that are toggle buttons (`aria-pressed`) say "on" or "off" in their
  words and carry a mark when on.
- **Stale** data keeps its existing words; amber goes beside them, never instead of them.
- **Unavailable**: the existing message, its first line in ink, the rest in soft.

## Base elements

`index.css` wires the browser's own elements to the tokens, so a view starts from the system:

- the root's text (`--ui-ink`), background (`--ui-sky`) and family (`--ui-font`);
- the focus ring on every keyboard target;
- `accent-color` (mint) for checkboxes, radios and ranges; placeholders in `--ui-faint`;
- thin scrollbars in `--ui-line` on a clear track;
- the text selection, a mint mix behind ink.

`App.css` holds the shared controls: `.icon-button` (a round 44 px target), `.text-button`,
`.segmented` (a group of choices, the chosen one filled and bordered), `.tag`, `select`,
`.search-field` and `.state-notice`.

## Times

A card says when something was observed in a few words; the whole time waits one step away.
Home's source strip, its glucose, recovery and training tiles, the stale-source note and the
native parts that reuse them all say it through one helper (`timeLabel.ts`, drawn by `When.tsx`),
and a dashboard's card can use the same.

- **Short, on the card.** "Today, 9:05 AM", "Yesterday, 10:41 PM", "Nov 21, 1:48 PM"; the year
  only when it is not this year's. A daily figure the source dates by its own day says that day
  alone ("Today", "Nov 21") when its time is the day's start or falls on another day: such a time
  marks the day, not a measurement. Nothing turns an old reading into a fresh one: a reading from
  three days ago keeps its date.
- **The zone only when it matters.** No IANA name (`Area/City`) and no ISO date on a card. A time
  on the viewer's own clock goes without a zone; a time said in a source's zone that reads
  differently on the viewer's clock adds its abbreviation, worked out from the date (standard or
  daylight time), never a fixed offset.
- **The whole time on demand.** Every short time is a `<time>` with its machine value and a tooltip
  holding the full form: the source day with its zone, the weekday, date, year and time to the
  second with the zone's abbreviation and IANA name, and the viewer's own time when their clock
  differs. A tile opens its panel, whose foot gives the same full form, so a phone reaches it with
  a tap.
- **Each time keeps its subject.** Observed (or started, for an activity), a source day, last
  synced and data read stay separate phrases; a state ("stale") sits beside a time, apart from it,
  never run into it. A recovery signal's state shows only when it is not available.

## The sky on a phone

On an upright phone (`(max-width: 760px) and (min-height: 501px)`) the stars have the screen. A
wider screen, and a phone on its side, keep the dock, the panel and the zoom column as they were.
`Explorer.tsx` decides (`usePhone`) and marks `.explorer` with `.phone`, which the styles follow
instead of a query: in Rhythm OS the page ends where the keyboard begins, and a search being typed
must not turn the layout over. `SkySheet.tsx` draws the two parts only a phone has.

- **At rest** the search field and **View** are over the stars and one line, "Tap a star", is under
  them, standing on the phone's bar (`--phone-bar`, above; 0 where there is none). Nothing else covers the sky.
- **The line belongs to a sheet**, and the whole line is its handle: a tap raises it a step, a pull
  takes it anywhere between one line (52 px) and 90 % of the screen. Raised with nothing chosen it
  lists the places to start. What it holds says how far it opens by itself, and the height a person
  gives it lasts until it holds something else.
- **A chosen star** is its name, one sentence (what it is, how many connections, when it last
  changed) and three buttons. **Open** opens its reader, its dashboard (one of the open places, over
  the web app's bar) or its place at the source. **Connections** unfolds its links in the sheet,
  **More** its other actions and its details. A star's dashboards, its pin and "Show on…" are under
  More.
- **View** unfolds in the sheet's place: Focus, Trace and Discover, then minus, plus, Fit and Names,
  which do with one tap what a pinch, a double tap and a drag do. Folded below them are the filters
  and Add a document. Memories and Back to Home are there too in the launcher's reader; the web
  app's bar has both in its list. View again folds it.
- **Trace, Discover and search** say everything in the sheet. Search lights its stars as it lists
  them, and the keyboard's search key goes to the list.
- **Empty sky folds the sheet to its line**, and lets go of the star. A trace or Discover stays as it
  is under the line. Nothing on the sky leaves for Home, however far the sheet is pulled down:
  leaving is the system's Back, Home in the bar's list or, in the launcher's reader, Back to Home
  under View.
- **The sky is laid out once,** for the room it has with the sheet on its line. The sheet opens over
  it, and `Constellation.tsx` (`under`) pans the camera so the chosen star stays above the sheet, and
  fits a star and its neighbours, a route or the matches into what is left.
- **Focus** goes into what unfolds and back to the button that unfolded it. The sheet's own heading
  takes it when a star is chosen. Nothing opens a window of its own.

## The dashboard frame

What the app draws around a dashboard at Home and in the reader (the launcher's previews are
below):

```text
┌──────────────────────────────────────────────┐  card: --ui-card fill, 1 px --ui-edge, radius 14,
│ ◇ Station departures                      ↗  │  overflow hidden; --ui-edge-strong under a pointer
├──────────────────────────────────────────────┤  header: 54 px tall, 16 px inset (40 px and 12 px
│                                              │  on phones), a --ui-divider under it; a small mint
│          the author's page, untouched        │  glyph, the title in Manrope 650 at 15 px, one line
│                                              │  with an ellipsis; the mint opening arrow at the end
├──────────────────────────────────────────────┤  page: 12 px from the header and footer (8 px in a
│ Recorded 10:06. Data read 10:08              │  corner, 4 px on phones), 16 px from the sides (8 px
└──────────────────────────────────────────────┘  on phones); footer: the freshness text, 12 px,
                                                  soft, tabular digits, 16 px inset (12 px on
                                                  phones), a --ui-divider above it
```

- The whole card is the opening target and takes the focus ring (3 px, inset 4 px); the arrow is
  the cue, not a separate target.
- On a wall display (2200 px and wider, where the tiles and header also scale up) the title takes
  `--ui-text-page` (21 px) and the freshness line `--ui-text-section` (18 px), and the header and
  footer sit 24 px in from the edge; Home's built-in tiles do the same with their names and
  freshness lines. The header keeps its height, and the author's page keeps its inset.
- The title is the author's, as they wrote it: sentence case, not upper-cased.
- The footer gives each time its subject: when the measurements were **recorded** ("Recorded",
  or "Source day" for a daily figure) and when the dashboard's **data was read** ("Data read"). A
  card keeps to one recorded phrase, the newest ("Latest recorded") when its feeds differ; the
  reader's status line names each feed with its time. A date, its time and its zone stay on one
  line. A failed refresh says whether the last data read is still shown.
- Stale data: amber beside the existing words. Unavailable: the existing message, in soft with an
  ink first line.
- **On the launcher** (a tile of about 177 × 156 px) there is no card header around a preview:
  - A preview Rhythm draws from a dashboard's data (its summary, and its loading and unavailable
    states) draws its own one-line header: the title in Manrope 650 at 15 px, 8 px in from the
    tile's sides, and a 14 px mint opening arrow at the end; its mark goes first on a narrow tile or
    with enlarged text. Its footer says when the data was read ("Data read", the time, and the day
    when it is not today), with "partial" kept whole. The built-in glucose preview keeps its own
    small header ("Glucose" beside its mark).
  - Android's text size reaches the tile, so while either kind of drawn preview holds more words
    than its tile, it gives things up in turn (`usePreviewFit.ts`): its chart, a detail's kind (its
    date stays), its footer or coverage line, then a repeated or lesser line. Nothing overlaps or is
    cut.
  - A preview its author drew (`rhythm-launcher-preview`) is the author's whole card: it keeps its
    own rectangle and contents, and Rhythm draws nothing on it.
- **Rhythm owns** the title, the opening target, the boundary, the focus ring and the freshness
  line. **The author owns** everything between the header and the footer: data, layout,
  typography, colours and density. Nothing here restyles, restricts or validates an author's page.

## Old values and their tokens

The CSS used about 450 distinct colours, most of them near-copies. When you touch a rule, move its
literals to the token that does the same job:

| Old literal (and its near-copies) | Token |
|---|---|
| `#0b1015`, `#0a1217`, `#070c11` | `--ui-sky` |
| `#101a22`, `#0e171e`, `#0f1920`, `#111b23`, `#111a21` | `--ui-night` |
| `#17252e`, `#172229`, `#15222b`, `#162931` | `--ui-surface` |
| `#20303b`, `#25313a`, `#27373f`, `#accde41c`, `#93b4c31a` | `--ui-raised` |
| `#e4ecec`, `#e3f3f5`, `#e4eef0`, `#e3eef0`, `#e1ecef`, `#e9f2f2`, `#d7e5e9`, `#d6e6ec`, `#fff` (for text) | `--ui-ink` |
| `#d2dee3`, `#c9dbe1`, `#c4d4da`, `#c2d1da`, `#c0d4db`, `#b6cbd5`, `#b3c8d2`, `#b1c1cd`, `#a9bcc5` | `--ui-soft` |
| `#9fb4bf`, `#9daeb7`, `#91aab7`, `#8fa9b7`, `#8fa5b2`, `#8ca7b4`, `#83949d`, `#7e97a5`, `#718993`, `#6c828e` | `--ui-faint` |
| `#93b4c321`, `#93b4c31f`, `#93b4c31c`, `#93b4c317`, `#93b4c314`, `#91b3c322`, `#96b3c31e`, `#9db4c013` | `--ui-divider` |
| `#93b4c333`, `#7898ac2b`, `#95b8c333`, `#9bbbc255`, `#465b68` | `--ui-line` |
| `#93b4c35c`, `#90b9c555`, `#a7c9dc42` | `--ui-edge` |
| `#a6dccd`, `#a4daca`, `#99b9c8`, `#a8cddc`, `#8fd6c3` (a link or opening cue) | `--ui-mint` |
| `#95d2d9`, `#a6dccd88`, `#bedee8` (a focus ring) | `--ui-focus` |
| `#d6c38f`, `#d7bd83`, `#bdc5aa`, `#a8b897`, `#b3bf9e` (a stale or status word) | `--ui-amber` or `--ui-faint`, by job |
| `#e08a97`, `#e8b48f`, `#eaa3ad` (a failure) | `--ui-alert` |

A literal that is a data colour ([Data colours stay](#data-colours-stay)) keeps its value.

## Android

The native launcher carries the same palette under the same names in one Kotlin token object,
`Ui` in `UiTokens.kt` beside `ObservatoryStyle.kt`: the `--ui-` prefix dropped and the rest in
camelCase (`--ui-sky` is `Ui.sky`, `--ui-edge-strong` is `Ui.edgeStrong`, `--ui-mint-fill` is
`Ui.mintFill`, `--ui-text-eyebrow` is `Ui.textEyebrow`). The card's gradient is the brush
`Ui.card`, and Manrope 650 is `TitleWeight`. It
uses the same two bundled fonts (`ObservatoryBody`, DM Sans; `ObservatoryTitle`, Manrope), the
same type steps in sp with 12 sp the least readable text, the same spacing steps in dp, 48 dp
touch targets (Android's own least) and `ObservatoryEase`, which is `--ui-ease`. Installed apps
keep their own artwork, and the Sky, Glass and Original icon styles stay as shipped.

The bar under a page in the launcher (`ReaderBar.kt`) is the web app's bar on a phone (`PhoneBar.tsx`)
drawn natively: the same height, names, order, list, words and numbers for letting go. Change both
together. While the list has more rows below, its lowest row's height (48 dp) fades into
`Ui.surface`, so that a name is always in it; not while keys are used, so the focus ring stays whole.

While the list is unfolded, a keyboard and TalkBack stay in it and its toggle. The page behind is out of
the focus order and of the accessibility tree (`ReaderWeb.behind`), and the bar's named actions are down
to folding it. The focus goes to the row of the page shown, and back to the bar's middle name when Back,
the toggle or a tap beside the list folds it.

A page's last picture never passes for the page (`PagePicture`). What keeps the page is said at its foot,
above the bar, since the page's own read time is at its top. A screen reader is told those words and
nothing about the picture. The words are `NO_SIGNAL`, `NO_ANSWER` and `REOPENING` in `RestrictedWeb.kt`.
A page that cannot open says what failed in one line and what to do in a second one (`PageFailure`).

A page in the launcher grows out of what was tapped in 320 ms and shrinks back in 280 ms, with
`ObservatoryEase` (`CardMotion.kt`, `HomeMotion.kt`). What has no place on Home fades in 180 ms. Until
its page has drawn, the reader shows the grown card or the page's name on `Ui.night` (`PageCover.kt`),
never a blank surface or words about the household. `keepsStill` is the one place that says whether
there is motion at all. New ways into a page go through `openReader` with the tile that was tapped.
What grows shows a press or a keyboard's focus with a still light (`StillLight`), not Android's ripple:
that would be drawn on for most of a second behind the page.

## The palette check

`app/tests/design-tokens.test.ts` reads the tokens from `index.css` and computes WCAG contrast for
every text and accent token on every surface, for text on the two fills, and for the focus ring
and `--ui-line-strong` against the surfaces. It fails when a pair a person reads falls under
4.5 : 1, or a ring or a control's boundary under 3 : 1. It runs with the app's tests
(`npm --prefix app test`).

## Adding a token

Add one only when the system needs a job no token does. Name it for its job, not its colour or
its place (`--ui-line-strong`, not `--ui-grey-3` or `--ui-settings-border`). Add it to `index.css`
with a one-line comment, to the tables here, to the palette check if it is text or a surface, and
to the launcher's token object.
