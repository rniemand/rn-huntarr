# My Media: specification (`MEDIA`), v1

Status: **in progress** (§8). Branch `feature/my-media`, until every step is done. Kick-off prompt: `docs/MEDIA_PROMPT.md`.
When the last step is done, §3 is folded into `docs/SPEC.md` as §30.

## 1. Goal

A place to watch, in the style of Plex or Jellyfin. The Sonarr and Radarr pages are for managing files; My Media is for picking something
and playing it. It opens from **My Media** in the side panel, just below **My Songs**, and shows only what can be played.

- Home: go on with what you were watching, what's new, your list.
- Posters of all movies and shows, with search, filters and sorting.
- A page per movie and show with large artwork, a big Play button and, for shows, a season picker with its episodes.
- Watched marks everywhere, which you can also set by hand.

Playing itself is the existing player (`WATCH`, `docs/PLAYER.md`).

### Not in v1

| Left out | Why, or what to do instead |
|----------|----------------------------|
| Music | My Songs and the Lidarr library have it. |
| Searching, monitoring, encoding, deleting | The library pages do it: each title links to its own. |
| Cast, trailers, "more like this", collections | Radarr has some of it, Sonarr has none. A good second version. |
| A child account, or hiding titles per user | RnHuntarr has one account. |
| Merging the same title from two instances | Both are shown, each with its instance's name (MEDIA-04). |
| Watched marks shared with Plex, Jellyfin or Trakt | Not asked for. |
| TV remotes and apps, casting | Browser only. |

## 2. What exists

| Piece | Where | Use |
|-------|-------|-----|
| The player, its addresses and Close going back | `/watch/{app}/{instance}/{item}`, `ui/src/pages/Watch.svelte` | Every Play button is a link to it. |
| Progress per user | `watch_progress`, `lib/watch.ts` (`loadProgress`, `loadContinue`) | Resume, marks, Continue watching. |
| Next episode, and where a show goes on | `WatchPlan.Next`, `GET …/watch/continue` | Same rule for a whole list of shows (MEDIA-06). |
| Lists of shows, movies and episodes, cached | `LibraryEndpoints`, `ArrCache`; UI `Cached`, `CacheNotice` | Reuse. New fields need a new `ArrCache.Shape`. |
| Artwork | `…/cover/{path}`, `CoverCache`, `cover()` | Posters at 500 px. **Fanart** (`cover_type: fanart`) works through it too, at full size. |
| Poster tile | `PosterTile.svelte` | Extend it with progress and watched, rather than a second tile. |
| A–Z bar | `Scrubber.svelte` (LIB-41) | Movies and Shows, sorted by title. |
| Heart on a movie | `favorite_movies` (LIB-34) | Not used: movies only, and shared by all users. My List is new. |
| Picture from a video | `Ffmpeg`, `WatchPlan.Filters` (HDR to normal colours) | Episode pictures (MEDIA-15). |
| Side panel, routing, page files loaded when needed | `Layout.svelte` (`links`), `App.svelte` (`lazy`), `router.svelte.ts` | One entry and the routes of §4. |

## 3. Requirements

### Getting around

| ID | Requirement |
|----|-------------|
| MEDIA-01 | The side panel has **My Media** just below My Songs, on computer and phone, once a Sonarr or Radarr instance exists. It is highlighted on every My Media page. |
| MEDIA-02 | A header on each My Media page has **Home, Movies, Shows, My List** and a search box. The side panel and music player stay. Every page has its own address, which works after a reload; Back returns to the same scroll position. |
| MEDIA-03 | It follows the app's light or dark theme. Text over artwork always has a dark shade behind it, so it reads in both. |
| MEDIA-04 | It covers every enabled Sonarr and Radarr instance together, and shows only titles with at least one downloaded file. With more than one instance of an app, its titles carry the instance's name. One that can't be reached doesn't hide the others: its cached titles show, with the usual notice (CACHE-06). |

### Home

| ID | Requirement |
|----|-------------|
| MEDIA-05 | The top is a **hero**: large artwork, title, year or episode, a few lines of story, **Play** or **Resume** and **Details**. It is the newest entry of Continue watching, else the newest added title. It doesn't change by itself. |
| MEDIA-06 | **Continue watching** lists movies with a saved place and, for each show, the episode it goes on with (WATCH-08's rule), latest watched first, at most 20. Cards are wide, with a progress line and the time left; pressing one plays it. Each can be **removed**, and comes back when it is played again. |
| MEDIA-07 | **Recently added movies** and **Recently added episodes** (by download date, newest first, at most 20; a show appears once, saying how many episodes are new) and **My List**. An empty row isn't shown. With nothing at all, the page says what to connect or mount. |
| MEDIA-08 | A row scrolls sideways by touch, trackpad, keyboard and, with a mouse, arrow buttons at its ends. Its heading links to the full page. |

### Movies and Shows

| ID | Requirement |
|----|-------------|
| MEDIA-09 | A grid of posters with title and year; a **Watched** tick or progress line, and for shows the number of episodes not yet watched. Sort by title, recently added, year or rating; filter by genre and **Unwatched**. Sort is remembered, filters are kept while the app is open. The A–Z bar shows when sorted by title. |
| MEDIA-10 | **Search** finds movies and shows by title as you type, accents ignored, from any My Media page. Escape or clearing it goes back to the page. |

### A title's page

| ID | Requirement |
|----|-------------|
| MEDIA-11 | A movie's page has its fanart across the top, poster, title, year, length, age rating, genres, score, quality and story. Actions: **Play**, or **Resume from 41:07** with **Play from the start**; **My List**; **Watched**; and a link to the movie in the Radarr library. |
| MEDIA-12 | A show's page has the same head, with **Play S02E04** (WATCH-08; the first episode if nothing was watched). Below it a **season picker**, opening on that episode's season, specials last, and the season's downloaded episodes: picture, number, title, story, length, progress or tick. Pressing the picture or Play plays it. Episodes that aren't downloaded are only counted, with a link to the season in the Sonarr library. |

### Watched and My List

| ID | Requirement |
|----|-------------|
| MEDIA-13 | An episode, a season, a show or a movie can be marked **watched** or **unwatched**, per user. It works with WATCH-06's marks: the season and movie pages show it as well. Unwatched also forgets the saved place. After marking, a show goes on after the last episode marked. Marking a whole show asks first. |
| MEDIA-14 | **My List** holds movies and shows, per user, newest first, on its own page and as a row on Home. A title that leaves Sonarr or Radarr, or loses its files, isn't shown, and comes back with them. |

### Episode pictures

| ID | Requirement |
|----|-------------|
| MEDIA-15 | An episode's picture is a frame of its file, about a fifth of the way in, made by ffmpeg when first shown and kept. At most 2 are made at once, never while something is being converted for playback. Until it's there, or if it can't be made, the show's fanart is used. The pictures go with the instance's covers (CACHE-08/09), and a replaced file gets a new one. |

### Quality

| ID | Requirement |
|----|-------------|
| MEDIA-16 | Works from 360 px wide, by touch and by keyboard alone, with visible focus and names for screen readers. Nothing depends on hovering. Animations respect "reduce motion". |
| MEDIA-17 | Home opens from the cache without waiting for Sonarr or Radarr. 3,000 posters scroll smoothly; pictures load only near the screen. |
| MEDIA-18 | Everything needs a sign-in. Only ids come from requests, never paths or text for ffmpeg (as WATCH-19). |

## 4. Pages and API

### Pages

| Address | Page |
|---------|------|
| `/media` | Home |
| `/media/movies`, `/media/shows`, `/media/list` | Grids |
| `/media/movie/{instance}/{movie_id}` | Movie |
| `/media/show/{instance}/{series_id}`, `…/{season}` | Show; picking a season replaces the address, so Back leaves the show |

### API

| Call | Does |
|------|------|
| `GET /api/media/home` | `{continue: [], movies: [], episodes: [], list: []}`, each at most 20 cards. The hero is chosen in the browser. |
| `GET /api/media/titles` | All playable movies and shows, for the grids and search. |
| `PUT /api/media/{instance}/watched` `{movie_id \| series_id, season?, episode_id?, watched}` | MEDIA-13. |
| `PUT`, `DELETE /api/media/{instance}/list/{item_id}` | MEDIA-14. The instance says whether it is a movie or a show. |
| `DELETE /api/media/{instance}/continue/{item_id}` | MEDIA-06's remove: a movie's or a show's id. |
| `GET /api/instances/{id}/series/{series_id}/episodes/{episode_id}/picture` | MEDIA-15. JPEG; 404 when there is none. |

A **card**: `{kind: movie|show|episode, instance_id, instance_name, id, series_id, title, year, code, episode_title, added, rating, genres,
poster, fanart, runtime, progress: {position, duration, watched}, unwatched, new}`; what doesn't apply is null. The title pages use the
library's own calls (`…/movies/{id}`, `…/series/{id}`, `…/series/{id}/episodes`) and `…/watch`.

The two lists carry the `X-Cache` headers of their least current part (CACHE-02), so the page's `Cached` asks again when needed.

## 5. Design

### Layouts

Home, on a computer:

```text
┌──────────────┬───────────────────────────────────────────────────────────────────┐
│ RnHuntarr  ⌕ │  Home   Movies   Shows   My List                      [⌕ Search ] │
│ Home         │ ┌───────────────────────────────────────────────────────────────┐ │
│ Apps       ⌄ │ │▒▒▒▒▒▒▒▒                                                       │ │
│   Sonarr     │ │▒ SEVERANCE                          (fanart, fading into the  │ │
│   Radarr     │ │▒ S02E04 · Woe's Hollow               page on the left and     │ │
│   …          │ │▒ The team goes on a …                at the bottom)           │ │
│ My Songs     │ │▒ [▶ Resume · 23 min left] [Details]                           │ │
│▐My Media     │ └───────────────────────────────────────────────────────────────┘ │
│ Encoder      │  Continue watching                                            ‹ › │
│ History      │  ┌─────────┐ ┌─────────┐ ┌─────────┐ ┌─────────┐ ┌─────────┐      │
│ Logs         │  │ 16:9    │ │         │ │         │ │         │ │         │      │
│ Scheduling   │  └▬▬▬▬─────┘ └▬▬───────┘ └─────────┘ └▬▬▬▬▬▬▬──┘ └─────────┘      │
│ Settings     │  Severance   Dune: Part  Andor                                    │
│              │  S02E04      1 h 10 left S01E05 · Next                            │
│              │  Recently added movies  ›                                     ‹ › │
│              │  ┌────┐ ┌────┐ ┌────┐ ┌────┐ ┌────┐ ┌────┐ ┌────┐ ┌────┐          │
│              │  │2:3 │ │ ✓  │ │    │ │    │ │    │ │    │ │    │ │    │          │
│              │  └────┘ └────┘ └────┘ └────┘ └────┘ └────┘ └────┘ └────┘          │
└──────────────┴───────────────────────────────────────────────────────────────────┘
```

A show (a movie is the head alone):

```text
┌───────────────────────────────────────────────────────────────────┐
│ ▒▒▒▒▒▒▒▒▒▒▒▒▒ fanart ▒▒▒▒▒▒▒▒▒▒▒▒▒▒▒▒▒▒▒▒▒▒▒▒▒▒▒▒▒▒▒▒▒▒▒▒▒▒▒▒▒▒▒▒▒▒▒▒ │
│ ┌──────┐  SEVERANCE                                               │
│ │      │  2022 · TV-MA · ★ 8.7 · Drama, Mystery · 19 episodes     │
│ │ 2:3  │  Mark leads a team of office workers whose memories …    │
│ │      │  [▶ Resume S02E04] [+ My List] [✓ Watched] [In Sonarr ↗] │
│ └──────┘                                                          │
├───────────────────────────────────────────────────────────────────┤
│ [Season 2 ⌄]                                [Mark season watched] │
│ ┌────────┐ 3 · Who Is Alive?                             50 min ✓ │
│ │ frame  │ Mark and Helly …                                       │
│ └────────┘                                                        │
│ ┌────────┐ 4 · Woe's Hollow                              47 min ⋮ │
│ │ frame ▶│ The team goes on a …                                   │
│ └▬▬▬▬────┘                                                        │
│ 2 episodes aren't downloaded: see the season in Sonarr            │
└───────────────────────────────────────────────────────────────────┘
```

On a phone: the header's links scroll sideways and search is an icon; the hero is taller than wide, with full-width buttons; rows show two
and a bit cards, so it's clear that they scroll; grids have three columns; a show's poster is dropped, and an episode's story goes below
its picture and title.

Sizes: posters 9–11 rem wide, wide cards 16–18 rem, gaps 1 rem, corners `--radius-sm`. Artwork scales up slightly on hover or focus, with a
play sign over cards that play. Loading shows grey shapes in place of cards, so nothing jumps.

### Front end

- `ui/src/pages/media/`: `MediaHome`, `MediaGrid` (Movies, Shows, My List), `MediaMovie`, `MediaShow`.
- `ui/src/components/media/`: `MediaHeader` (links, search and its results), `Hero` (Home and both title pages), `Row`, `WideCard`.
- `ui/src/lib/media.ts`: calls and types, and the pure parts (sorting, filtering, search, time left), with tests.
- Hero artwork reaches the edges of the content area, cancelling `.content`'s padding.
- **Play from the start** is `/watch/…?start=0`: the player then ignores the saved place. The only change to the player.
- No new dependency.

### Back end: `src/RnHuntarr/Media/`

- `MediaEndpoints.cs`: §4. `MediaPlan.cs`: pure functions, so they can be tested: building and ordering the rows.
- **New fields** kept from Sonarr and Radarr: genres, date added, score, age rating and length, and a movie file's date. They go into the cached
  records, so `ArrCache.Shape` goes up by one.
- **Recently added episodes** come from Sonarr's history of imports (as `HistoryWatcher` reads it), grouped by show, cached like the rest.
- **Continue watching** reads the user's progress first, and then only the episodes of the 20 latest shows, a few at a time, from the cache.
- `WATCH-08`'s rule moves into `WatchPlan`, so the show page and My Media can't disagree. Rows saved at the same moment count as their
  **last** episode in order; now it is the lowest id, which would be wrong after marking a season.
- **Tables** (both migrations, DB-13): `media_list` (`Id`, `UserId`, `InstanceId`, `ItemId`, `CreatedAt`; unique on user, instance, item),
  and `Hidden` on `watch_progress`, set by Remove for a movie or all of a show's rows and cleared when a place is saved.
- **Episode pictures** are kept as `covers/{instance}/episode_{file_id}.jpg`, 480 px wide. The file id makes a replaced file get a new one.

## 6. Testing

- xUnit: rows (order, limits, one card per show, hidden and shown again, titles without files, several instances, one unreachable), going on
  after marks by hand, watched for an episode, season, show and movie, list per user, sign-in on every route, pictures (made once, two at
  a time, failure, path never from the request).
- Vitest: sorting, filters, search with accents, time left.
- In a browser, for each step: computer and phone size, light and dark, keyboard only, empty library, one instance unreachable. Use the
  Docker image from the branch with a throwaway config, made-up clips and a stand-in Sonarr and Radarr with pictures. Never the real dev config.
- M7: a made-up library of 3,000 movies.

## 7. Notes and risks

- **Several *arrs behind one page:** the first visit fills the cache and can be slow; later ones open at once (MEDIA-17).
- **Fanart is full size** (often 1–3 MB, only from the disk cache after the first time). Wide cards must not load it at that size: the *arrs
  also keep a 360 px copy. The cover address needs a size to ask for it, which is part of the cache's file name.
- **Making pictures reads video files,** which can wake sleeping disks. It happens only for the season on screen and the cards in Continue watching.
- **Not checked while writing:** that Sonarr and Radarr give every field above in the versions in use, and that a `fanart-360.jpg` exists
  for every title. M1 checks against the recorded answers, and the original is the fallback.

Add decisions and deviations here as the steps are built.

**M1**
- The header has Movies and Shows; Home and My List join with their pages (M4, M5). Until M4, `/media` is Movies.
- `GET /api/media/titles` answers `{titles, unreachable}`: an instance that doesn't answer is named there, with the age of the titles kept
  from it. The `X-Cache` headers describe the others. Titles are sorted in the browser, so accents fall among their letters.
- A show's unwatched number is counted from its episodes that have a file, read (cached) only for shows with a watched episode. Subtracting
  the number watched would be wrong once a watched episode is deleted.
- "Recently added" is the file's date for a movie, and the date added to Sonarr for a show: the date of its newest episode comes with
  M4's import history.
- The score is IMDb's, else TMDB's; Sonarr has only one.
- The search text is in the address (`?q=`), so a reload and Back from a title keep it.
- The watched line runs along the bottom of the poster, so that titles stay in line.
- Still not checked: the new fields against a real Sonarr and Radarr. The recorded answers don't have them; a missing one only leaves its
  sort or filter without that title's value.

**M2**
- `PUT /api/media/{instance}/watched` takes `movie_id` for now; the show's fields come with M3. Not watched removes the row, so the title
  is as if never opened.
- The page reads the library's own movie call, which now also gives genres and score.
- "Resume from" shows where the player really carries on: 5 s before the saved place, and not within the first 30 s (WATCH-07).
- The poster is left out on a phone for a movie as well as a show, so that the buttons fit on the first screen.
- The artwork block ends in a straight edge in the light theme; in the dark one it fades into the page.

**M3**
- `PUT …/watched` takes `movie_id`, or `series_id` with `episode_id`, `season` or neither. Watched covers the episodes that have a file, not
  ones still to come; an episode takes along the others in its file, as the player does.
- WATCH-08's rule is `WatchPlan.Continue`. Rows saved at one moment count as their last episode, but an unfinished file with two episodes
  still goes on with its first.
- With nothing begun, or nothing left after the last one watched, the big button plays the first episode not watched, else the first.
- Not watched for a whole show asks as well: it forgets every place.
- A season marked by hand moves the show on to after that season, also when a later one was being watched (MEDIA-13 as written).

**M4**
- `GET /api/media/home` answers `{continue, movies, episodes, unreachable}`; the list joins in M5. The rows are made in `MediaPlan`.
- New episodes come from Sonarr's 300 newest imports (`history?eventType=3`), not from a period, so a quiet month still has its row. A
  library that takes in many whole seasons at once can show fewer than 20 shows. "New" are the ones that arrived within a day of the newest.
- A show with one new episode says which; its card opens the show at that season, as the first episode to watch may be another.
- When the hero is a newly added show, it offers only Details, for the same reason: that page knows where to start.
- A movie or show only opened for a moment (under 30 s, WATCH-07) isn't in Continue watching.
- Wide cards ask for the *arr's 360 px fanart with `?size=360`; the original is the fallback.

**M5** (migration `MyList`: table `media_list`, column `watch_progress.hidden`)
- `GET /api/media/{instance}/list/{item_id}` → `{listed}` is new, for the button on a title's page. `/api/media/titles` gives each title
  `listed`, the date it was put on the list, and `/api/media/home` gives the row `list`.
- My List is the grid page with both kinds: newest on it first, with A–Z added to the sorts. Its row on Home shows no count of episodes to watch.
- The My List button shows only on titles with something to play, as the list hides the others.
- Remove keeps the place, so the title's own page still says Resume. Marking episodes as watched by hand doesn't bring a removed show
  back; playing does.
- A title deleted from Sonarr or Radarr and added again gets a new number there, so it isn't on the list any more. Its row stays, unseen.

**M6**
- The picture's address has the show in it, so a kept picture is served from the cached episodes without asking Sonarr. The page adds
  `?file=`, so the browser asks again once the file is replaced. "There is none" is never kept by the browser.
- The show's fanart (its 360 px copy) lies under each picture, so nothing jumps while one is made. Continue watching has them too.
- While something is converted for playback, a request waits 2 s for it to end (leaving the player asks for pictures at that moment) and then
  gets nothing; the next visit asks again. One being made when playback starts is finished: it takes about a second.
- A file that can't be read, has no frame there (some claim to be far longer than they are) or takes over 30 s is left alone for an hour, or
  until a restart. A file that isn't found is looked for each time.
- Leaving the page stops what was waiting or being made for it.
- A replaced file's old picture stays until the instance's covers are cleared.

## 8. Steps

One at a time, in order. Each ends with something you can open and try, all tests passing and a commit on `feature/my-media`.

| Step | Delivers | Requirements | Status |
|------|----------|--------------|--------|
| M1 | **Look around:** the side panel entry, header, and Movies and Shows as poster grids with sort, filters, A–Z and search. Titles open the existing library pages until M2 and M3. | MEDIA-01–04, 09, 10, 18 | done |
| M2 | **Movie page:** artwork head, Play, Resume, Play from the start, Watched | MEDIA-11, 13 (movies) | done |
| M3 | **Show page:** season picker, episodes, where to go on; Watched for an episode, season and show | MEDIA-12, 13 | done |
| M4 | **Home:** hero, Continue watching, recently added | MEDIA-05–08 | done |
| M5 | **My List,** and removing from Continue watching (the database change) | MEDIA-14, 06 | done |
| M6 | **Episode pictures** | MEDIA-15 | done |
| M7 | **Finish:** phone, keyboard and light-theme pass, large library, README with a screenshot, §3 into SPEC.md §30 | MEDIA-16, 17, all | todo |

Then ask whether to merge into `main`.
