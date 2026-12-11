# Mobile audit

The web UI checked on phones (360–430 px) and tablets (768 and 820 px), and its code read, on 2026-12-11 (after S87).
It was run in the preview at 375 × 812, 768 × 1024 and 820 × 1180, against stand-ins serving `tests/Fixtures`.
**Status: complete.** All 27 items (MOB-01 to MOB-27) are fixed and ticked, the last on 2026-12-11. Line references
below are as found, not as fixed.

**Blocking**: a phone can't do the job, or the whole page scrolls sideways. **Awkward**: it works but is hard to use.
**Polish**: small things. Line numbers are as of S87. "Phone" means 360–430 px unless a width is given.

Several items share a root cause, so the first few fixes clear a lot:
- `.icon-btn` is 2rem (30 px), and `plain` is 1.6rem (24 px) (`app.css:110,116`).
- Tooltips only appear on hover or focus (`lib/tooltip.ts`, `.help`), and they are the only label on icon buttons.
- The root font is 15 px and inputs are 0.95rem (14.25 px), so iOS zooms in on every field (`app.css:25,77`).

## Blocking

- [x] **MOB-01 Home cards: opening a History tab makes the whole page scroll sideways.** `app.css:241` (`.apps`)
  - What's wrong: below about 545 px, opening any app card's History tab (`AppHistory` → `HistoryTable`) widens every
    card to the table's min-content width (515 px at 375 px wide). `.apps` is a grid with an implicit `auto` column, so
    the `.table-wrap` inside cannot shrink.
  - Fix: `.apps { grid-template-columns: minmax(0, 1fr); }`. This was checked in the preview: the page stays 375 px and
    the table scrolls inside its card.
- [x] **MOB-02 Sonarr season page: the episode table has no scroll wrapper, so the phone zooms the page out.** `pages/library/SonarrSeason.svelte:88-115`
  - What's wrong: below about 590 px, the six-column table is about 522 px wide and spills out of its `.card`. The
    layout viewport grows to 538 px, the page renders zoomed out, and the per-episode actions (monitor, search,
    interactive search, delete) are off-screen.
  - Fix: at minimum, wrap the table in `<div class="table-wrap">` with `overflow-x: auto`. Better: give it a stacked
    layout under 600 px (MOB-10).
- [x] **MOB-03 Release picker: unusable on a phone.** `components/ReleasePicker.svelte:90-122,131-132`
  - What's wrong: at 375 px the eight columns squeeze the Release column to about 4 characters (`word-break:
    break-all`), so each row is about 500 px tall. The Download button is in the last column, off-screen to the right,
    and the table scrolls both ways inside a 60vh box. The list is used from the Upgrades tab (Manual search) and from
    every item page.
  - Fix: under about 640 px, render each release as a card. Put the title on its own line (wrapping with
    `overflow-wrap: anywhere`), then a meta line (indexer · quality · size · age · peers · score), then a full-width or
    44 px Download button. Sorting needs a `<select>` in place of the column headings. Show the rejection reasons as
    text under the title, not only as a tooltip (MOB-06).
- [x] **MOB-04 Global search: can't be opened without a keyboard.** `components/GlobalSearch.svelte:31-37`, `Layout.svelte:45-48`
  - What's wrong: Ctrl+Space is the only way to open it. There is no button anywhere, so phones and tablets cannot use
    LIB-26 at all.
  - Fix: export `show()` (or a small store) and add a search icon button to the mobile topbar (right-aligned) and a
    "Search" entry to the sidebar, which also helps desktop mouse users. Keep Ctrl+Space.
- [x] **MOB-05 Icon-only buttons have no visible label on touch.** `lib/tooltip.ts:6`, `components/IconButton.svelte:19,23`
  - What's wrong: every icon button's only label is a Bootstrap tooltip on `hover focus`. On touch, a tap shows the tip
    at best, often after the action has already run, and it stays until the next tap. Rows of look-alike icons
    therefore can't be told apart before tapping. Examples: Home card header (open, browse, run, import, pause, reset),
    Upgrades row (Automatic search, Manual search, Stop upgrading), item pages (search, interactive search, delete).
    Some of these act straight away: Run now, Pause, and Automatic search.
  - Fix: on `(hover: none)`, skip the tooltip (`matchMedia('(hover: none)').matches`) and give the key actions a text
    label or an overflow menu instead. For the item pages and the Upgrades row, show short labels next to the icons
    under 600 px ("Search", "Pick release", "Delete"). The Home card header can stay icons if MOB-07 makes them bigger,
    because that row repeats on every card.
- [x] **MOB-06 Help "?" popovers: hover-only, and clipped off the left edge.** `components/Help.svelte:6`, `app.css:206-217`
  - What's wrong: the help text is a CSS `::after` shown on `:hover` / `:focus`. iOS Safari does not focus a button on
    tap, so whether it shows at all varies, and it never closes on a second tap. It is centred on an 18 px button with
    `max-width: 18rem`, so near the left edge it runs off-screen. Checked at 375 px on `/apps/sabnzbd`: the "API key"
    help is cut off on the left. Every settings form depends on these (UI-02).
  - Fix: make it a toggle button (`aria-expanded`) that shows the text in a popover clamped to the viewport, or inline
    under the label on narrow screens. Close it on a second tap or on Escape. Make the hit area 44 px (padding or a
    `::before`).

## Awkward

### Tap targets

- [x] **MOB-07 Icon buttons are 24–30 px.** `app.css:110,116,120,168`, `components/ArrUpgrades.svelte:166`
  - `.icon-btn` is 30 × 30. `plain` is 24 × 24 (60 of them on a season page). The Upgrades rows force 24 px, SAB rows
    23 px, and the sidebar Sign out 24 px.
  - Fix: under `@media (pointer: coarse)`, set `.icon-btn` to 2.75rem (about 44 px) and `plain` to 2.5rem with a
    transparent hit area. Add `gap` in `.icon-row.tight`. Keep the compact sizes for fine pointers.
- [x] **MOB-08 Controls are 33–34 px tall, and tabs 24–33 px.** `app.css:21` (`--control-h: 2.25rem`), `app.css:227,263`, `app.css:177` (menu button 32 × 30)
  - Fix: under `(pointer: coarse)`, set `--control-h: 2.75rem`, card-tab padding to `0.55rem 0.9rem`, and make the
    `.menu` button 44 × 44. Text links used as buttons need padding too: "Reset all counters", "Make primary",
    "Browse library", "Delete" and "Clear" on Scheduling, and the sort headings in tables (15–17 px tall).
- [x] **MOB-09 Checkboxes are 15 px.** `app.css:96`; bare ones at `pages/Scheduling.svelte:176`, `label.check` rows at 21 px
  - Fix: on coarse pointers, set `label.check { min-height: 44px }` and make the inputs 1.25rem. Wrap the schedule-row
    checkbox in a label with padding.

### Tables

- [x] **MOB-10 Data tables scroll sideways on phones; give them a stacked layout.** Each one is a separate item:
  - [x] Season episodes, `pages/library/SonarrSeason.svelte:89` (after MOB-02): show the title on one line, then aired ·
    status · file, then the actions row.
  - [x] SAB queue, `components/SabnzbdQueue.svelte:132-161`. The `min-width: 12rem` / `9rem` (`app.css:291-292`) make
    the table 625 px, so at 375 px only Name and Status show, and the per-item pause/resume is off-screen. Show the
    name, a full-width progress bar, then "45% of 2 GB · 1.1 GB left · ETA · category" and the pause button.
  - [x] SAB history, `components/SabnzbdHistory.svelte:66-87` (6 columns, delete in the last one).
  - [x] History, `components/HistoryTable.svelte:23-42`, used on `/history` and in the Home card (483 px; the Instance
    column wraps to one word per line).
  - [x] Schedules and Execution history, `pages/Scheduling.svelte:166,211` (7 and 5 columns; Delete is last).
  - [x] Search-state summary, `pages/Settings.svelte:217` (4 columns; scrolling is acceptable, lowest priority).
  - [x] Album tracks, `pages/library/LidarrAlbum.svelte:93-109`: it fits at 375 px, but it has no wrapper. Add
    `.table-wrap` so long titles can't break the page.
  - The Upgrades table (`components/ArrUpgrades.svelte:102`) is fine at 375 px once MOB-05/07 are done.
  - Suggested approach: one shared rule under 600 px, for example `table.stack` with `display: block` rows and
    `td[data-label]::before { content: attr(data-label) }`, rather than a separate card markup per table.

### Hover-only information

- [x] **MOB-11 Information that is only in `title` or `use:tip`, with no touch equivalent.**
  - `pages/Home.svelte:221`: the split searches bar's per-segment tooltips (missing vs upgrade counts). The meter's
    `aria-valuetext` has the numbers; show them as a small caption under the bar.
  - `pages/Home.svelte:240-243`: the footer stats' `title`s explain what each number means. Acceptable, but the labels
    could carry it ("Upgrades" → see the tab).
  - `components/ReleaseCalendar.svelte:107`: the agenda shows the show title and S01E02 · time. The episode title lives
    only in the tooltip, so add it to `.meta` or a second line in the agenda view.
  - `components/ReleasePicker.svelte:105`: the rejection reasons (covered by MOB-03).
  - `components/SabnzbdHistory.svelte:75`: the fail message is in `title` only. Show it under the name when status is
    Failed.
  - `components/ArrUpgrades.svelte:115`, `components/HistoryTable.svelte:32`: the "Open in …" `title` on links. Fine,
    because the link text says what it is.
- [x] **MOB-12 `:hover` styles stick after a tap.** `app.css:107,111,117,250`, `components/PosterTile.svelte:46`
  - On touch, the tapped card or button stays in its hover state (the app card lights up and lifts a shadow; posters
    lift by 2 px).
  - Fix: wrap the decorative hover rules in `@media (hover: hover)`.

### Dialogs

- [x] **MOB-13 Global search on a phone.** `components/GlobalSearch.svelte:84,109,114-121`
  - The dialog is vertically centred, so it jumps as results arrive, and the on-screen keyboard covers the lower part
    of the 60vh list.
  - The footer hint (arrow keys, Enter, Esc) means nothing on touch, and there is no visible close control (backdrop
    tap only).
  - The "open in the *arr" icon per hit is 24 px.
  - Fix: under 600 px, pin the dialog to the top (`margin-top: 0.5rem`), use `max-height: 70dvh` on the list, and hide
    the hint on `(hover: none)`. Add a Cancel or × button beside the input, and enlarge the hit icon (MOB-07). The
    `onmousemove` selection (line 97) is harmless on touch, so leave it.
- [x] **MOB-14 Modal close button is 24 px, and modals are not full-screen on phones.** `app.css:230-231,239`, `components/Modal.svelte:20`
  - `dialog.modal` is `calc(100vw - 2rem)` with 1.25rem of padding, which leaves about 300 px of content at 375 px.
    The × is 24 × 24 in the corner, and Escape is disabled by design (UI-11), so the × is the only way out.
  - Fix: under 600 px, `dialog.modal { width: 100%; max-width: none; max-height: 100dvh; margin: auto 0 0;
    border-radius: var(--radius) var(--radius) 0 0; padding: 1rem }` (a bottom sheet). Make the × 44 px. The Add
    schedule, Ignore upgrade, Delete and User modals were checked and fit otherwise.

### Forms and inputs

- [x] **MOB-15 Inputs are 14.25 px, so iOS Safari zooms in on focus.** `app.css:77` (`font-size: 0.95rem` on a 15 px root)
  - This affects every text, password, number and search input, every select and every textarea. Seen on Login,
    Setup, Settings, the instance forms, History, Logs and Scheduling. Global search is fine at 16.5 px.
  - Fix: `@media (pointer: coarse) { input, select, textarea { font-size: 16px } }`. The `.small` on the Upgrades
    search (`components/ArrUpgrades.svelte:96`) and the Logs-tab select (`components/ArrLogs.svelte:87`) need it too.
  - Don't disable zoom in the viewport meta.
- [x] **MOB-16 Logs page: the log box sits under 370 px of controls and is a scroll trap.** `pages/Logs.svelte:105-139,150`
  - At 375 px the five controls take 367 px. `.log-view` is then `calc(100vh - 14rem)` = 602 px, so it runs off the
    bottom, and its inner scroll fights the page scroll.
  - Fix: under 600 px, put Source, Instance and Level in one collapsible "Filters" row (or a 2-column grid). Use
    `height: calc(100dvh - <topbar + controls>)`, or let the log grow with the page and make a sticky "Jump to end"
    the auto-scroll.
  - The Home Logs tab (`components/ArrLogs.svelte:89`, 20rem plus `resize: vertical`) is acceptable. The resize handle
    is useless on touch, but harmless.
- [x] **MOB-17 Number inputs don't bring up the numeric keypad on iOS.** `components/SearchFields.svelte:31`
  - `type="number"` with `step="1"` shows the full keyboard with a number row on iOS. Add `inputmode="numeric"`.
    Done for fields whose minimum is 0 or more; Max download queue (min -1) keeps the default keyboard, because the
    numeric keypad has no minus key.

### Shell (Layout)

- [x] **MOB-18 `100vh` on iOS hides the sidebar footer and miscomputes heights.** `app.css:64,149,150`, `pages/Logs.svelte:150`
  - With iOS Safari's toolbars showing, `100vh` is taller than what you can see, so the slide-in menu's footer (theme,
    user, Sign out) can sit under the toolbar.
  - Fix: use `100dvh`, with `100vh` kept as the fallback before it.
    Done with `dvh` alone: Vite 8's default build target (Safari 16.4+, Chrome 111+) supports it, and the minifier
    dropped the `vh` fallbacks anyway.
- [x] **MOB-19 Slide-in menu: no Escape, no focus handling, the page scrolls behind it, and it's tabbable while closed.** `Layout.svelte:46,50,81-83`, `app.css:178-180`
  - Fix: close on Escape; move focus into the menu on open and back to ☰ on close. Use `inert` on the sidebar while it
    is closed (it is only translated off-screen, so keyboard and screen-reader users land in it), and on `main` while
    it is open. Lock body scroll (`overflow: hidden` on `html`) while it is open.

## Polish

- [x] **MOB-20 Safe-area insets (notch, home indicator).** `index.html:5`, `app.css:175,150,277`
  - Nothing uses `env(safe-area-inset-*)`. With today's viewport meta (no `viewport-fit=cover`) iOS letterboxes, so
    nothing is hidden. If MOB-21 (standalone) is done, add `viewport-fit=cover` and pad the topbar (`padding-top`), the
    sidebar, and the Settings sticky save bar (`pages/Settings.svelte:277`, `padding-bottom`).
  - Done ahead of MOB-21: `viewport-fit=cover`, with the insets added to the topbar, sidebar, page content (both
    layouts, so landscape is covered), sign-in screens, phone bottom-sheet modals, global search and the save bar.
- [x] **MOB-21 Add to Home Screen.** `index.html`: there is no `theme-color` and no apple-touch-icon or manifest. That's
  optional, but cheap: `<meta name="theme-color" content="#1a1f25">` for the browser bar alone helps.
- [x] **MOB-22 Scrolling tab strips give no sign that they scroll.** `app.css:226` (`scrollbar-width: none`)
  - At 375 px the Settings tabs are 350 px in a 345 px strip, so "Advanced" is clipped with nothing to show there is
    more. The same will happen with long instance names on `/apps/*`.
  - Fix: add a fade mask at the edges when the strip overflows, or let it wrap below 400 px.
- [x] **MOB-23 Icon buttons get squashed next to long titles.** `components/LibraryHead.svelte:42,48`
  - With a long album or artist name, the Calendar and "Open in Lidarr" buttons shrink to 17–24 px wide: flex items
    need `flex: none`. Checked on a Lidarr album at 375 px.
  - Fix: `.icon-btn { flex: none }` in `app.css:110`.
- [x] **MOB-24 The Home card header wraps untidily.** `pages/Home.svelte:170-195`
  - At 375 px it wraps to name · badge · "·" on one line, then "0 hunted · 0 upgraded", then the icon row; the lone
    "·" separator ends a line.
  - Fix: under 480 px, drop the separator (line 178), put the counts on their own line, and give the icon row the full
    width (`flex-basis: 100%`).
- [x] **MOB-25 Season chips and calendar entries are 26 px tall.** `pages/library/SonarrSeason.svelte:134`, `components/ReleaseCalendar.svelte:147`
  - Fix: `padding-block` to reach about 36–44 px on coarse pointers. The calendar's agenda view itself works well at
    375 px (checked), and long show titles ellipsize correctly.
- [x] **MOB-26 The library page head stacks the filter and the calendar button awkwardly.** `pages/library/SonarrShows.svelte:45-51` (and the Radarr and Lidarr equivalents)
  - At 375 px the "Show unmonitored" toggle takes a line of its own, then the filter (193 px) and the calendar icon.
  - Fix: make the filter `flex: 1` so it fills the row, and keep the toggle on its own line.
- [x] **MOB-27 `confirm()` dialogs** (Home reset counters, Remove instance, Reset state): native and fine on mobile. If the
  modals are redone (MOB-14), consider moving these to `Modal` for consistency (UI-06). Optional.
  - Done: Home reset counters, Remove instance (arr and SABnzbd cards) and Settings Reset all state use `Modal` with
    Cancel and a danger confirm button, same wording.
  - Then the rest too: History Clear, Scheduling Delete, the card Reset state, and the unsaved-changes guard (UI-03),
    which `router.svelte.ts` now holds in `leaving.go` while `App.svelte` shows the Modal. No `confirm()` is left.

## Checked and fine

- `index.html:5`: the viewport meta is `width=device-width, initial-scale=1.0`, with no `user-scalable=no`. Keep it.
- Pages with no horizontal overflow at 375 px: Login, Setup, User, Settings, `/apps/*`, `/apps/sabnzbd`, Scheduling
  (empty list), library galleries, show, movie, artist and album pages, and the calendar.
- Gallery tiles: two columns at 375 px, still two at 360 px with `.small-tiles`.
- At 768 and 820 px, nothing overflows (Home with a History tab open, the season page and the release picker all fit).
  On tablets only the touch items apply: MOB-04/05/06/07/08/12/15.
- Mobile topbar and slide-in menu: opens and closes, the scrim works, and it closes after navigation.
  `ReleaseCalendar.svelte:141-149` switches to the agenda below 760 px as intended.
