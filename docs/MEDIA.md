# My Media: specification (`MEDIA`), v1

Status: **built** (§8), but not yet tried with a real Sonarr and Radarr or on a real phone. Branch `feature/my-media`. Kick-off prompt:
`docs/MEDIA_PROMPT.md`. The requirements are in `docs/SPEC.md`, §30.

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
| Cast, trailers, "more like this", collections | Radarr has some of it, Sonarr has none. They came later (MEDIA-32), with TMDB for shows. |
| A child account, or hiding titles per user | RnHuntarr has one account. |
| Merging the same title from two instances | Both are shown, each with its instance's name (MEDIA-04). |
| Watched marks shared with Jellyfin or Trakt | Not asked for. Plex is synced (SPEC §33). |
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

In `docs/SPEC.md`, §30.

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
| `GET /api/media/home` | `{continue: [], movies: [], episodes: [], aired: [], soon: [], list: [], leaving: []}`, each at most 20 cards. The hero is chosen in the browser. |
| `GET /api/media/titles` | All playable movies and shows, for the grids and search, and those on a list that aren't here (`here`: false, MEDIA-66). |
| `GET /api/media/languages` | `[{instance_id, id, audio, subtitles}]`, MEDIA-64. |
| `GET /api/media/{instance}/coming/{item_id}` | `{release, progress, seconds_left, wanted}`, MEDIA-66. |
| `PUT /api/media/{instance}/watched` `{movie_id \| series_id, season?, episode_id?, watched, position?, duration?, updated_at?}` | MEDIA-13; the last three are MEDIA-24's Undo. |
| `PUT`, `DELETE /api/media/{instance}/list/{item_id}` | MEDIA-14. The instance says whether it is a movie or a show. |
| `DELETE /api/media/history`, `/api/media/{instance}/history?series_id=\|movie_id=&at=` | MEDIA-35. The second gives `{series_id, at, items: [{item_id, duration}]}`: what of it was before the last time. |
| `PUT /api/media/{instance}/history` | WATCH-56. Takes that back: the same body. |
| `POST /api/media/{instance}/again/{series_id}` | WATCH-56. |
| `GET /api/media/albums` | `{added: [], recent: [], most: []}`, MEDIA-36. |
| `GET /api/media/because` | `[{title, titles: [], liked}]`, MEDIA-37. |
| `GET`, `PUT`, `DELETE /api/media/{instance}/rating/{item_id}` `{up}` | MEDIA-40. |
| `GET /api/media/viewing?year=` | `{year, years, seconds, movies, episodes, months, titles, genres}`, MEDIA-41. |
| `GET /api/media/ratings` | `{up, down, unreachable}`, each a list of titles, MEDIA-43. |
| `GET, PUT /api/media/{id}/age/{item}` | `{age, rating, rated, limits}` / `{age}`; admins only, USERS-37. |
| `GET /api/media/collections` | `{collections: [{id, title, films: []}]}`, MEDIA-38. |
| `/api/media/requests` | REQ-06. |
| `/api/media/problems`, `/api/media/{instance}/problems/{item_id}` | PROB. |
| `GET /api/media/people/{person_id}` | MEDIA-44. |
| `GET /api/media/{instance}/leaving/{item_id}`, `POST …/keep` | CLEAN-10. |
| `GET, PUT, DELETE /api/media/{instance}/follow/{series_id}` | NOTIFY-17. |
| `GET /api/media/following` | `{shows, movies, artists, unreachable}`, NOTIFY-18 to 20. |
| `GET /api/media/people?q=` | `[{id, name, picture, known, titles}]`, MEDIA-60. |
| `GET /api/media/listening?year=` | PLAY-39. |
| `GET /api/media/mixes`, `/api/media/mixes/{key}` | `[{key, name, about, songs, covers}]`; `{name, tracks, errors}`, MEDIA-70. |
| `GET /api/media/{instance}/artists/{artist_id}/more` | `{played, similar}`, MEDIA-69. |
| `PUT /api/media/lists/{list_id}/order`, `GET …/next` | MEDIA-68. |
| `GET /api/media/screen-time` | `{seconds_left, why, asked}`, USERS-38. |
| `POST /api/media/screen-time/ask` | USERS-40. |
| `GET, POST /api/media/invite/{what}/{code}` | `[{id, username}]`; `{users}`, MEDIA-83. |
| `POST /api/media/lists/{list_id}/restore` | MEDIA-85. |
| `GET /api/users/{id}/history` | USERS-43: another account's history, for admins; as `GET /api/media/history`. |
| `GET, POST /api/media/{id}/watched-with/{item}` | MEDIA-87: who can be told that they watched it too, and telling `{users}`. |
| `POST /api/messages/{message}/reply {what}` | MEDIA-89: answers a recommendation, once. |
| `GET, POST /api/media/moments`, `DELETE …/{id}`, `POST …/{id}/restore` | WATCH-65. |
| `PUT, DELETE /api/media/{id}/hidden/{item}` | MEDIA-97. |
| `GET, POST /api/media/nights`, `DELETE …/{night}`, `POST …/{night}/answer`, `…/start` | MEDIA-99. |
| `GET /api/media/data`, `POST /api/media/data?save=` | USERS-45: the account's data as a file; without `save=true` it only says what it would add. |
| `GET /api/players`, `PUT, DELETE …/{player}`, `POST …/{player}/take`, `…/give` | PLAY-49. |
| `GET, POST, DELETE /api/guests`, `POST …/take`; without a session `POST /api/guest`, `…/songs`, `…/add` | PLAY-51. |
| `GET, POST /api/wake-ups`, `PUT, DELETE …/{wake_up}`, `POST …/{wake_up}/try` | CAST-17. |
| `POST /api/media/history/import?name=&save=&list=` | MEDIA-90: the export as body; without `save=true` it only says what it would do; `list=true` also puts its watchlist on My List (MEDIA-96). |
| `GET /api/media/requests/suggestions?kind=` | REQ-21. |
| `/api/media/lists`, `/api/media/{instance}/lists/{list_id}/{item_id}` | MEDIA-47. |
| `PUT, DELETE /api/media/{instance}/continue/{item_id}` | MEDIA-06's remove, and its Undo: a movie's or a show's id. |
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
│ Jobs         │  Continue watching                                            ‹ › │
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
- **Recently aired shows** (MEDIA-22) come from Sonarr's calendar, unmonitored episodes too, over whole UTC days, so the cache entry
  (`calendar/…`) is good for a day and goes with the other calendar entries when a file changes.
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

**M7**
- Measured with 3,024 movies and 299 shows made up, in the Docker image on a desktop computer: Movies opens in 0.4 s, typing in the search
  answers within 50 ms and sorting within 80 ms, scrolling has no stalls, and 37 of the 3,024 posters load on opening. The server gives the
  titles in 0.2 s (1.2 MB) and Home in 0.2 s from the cache.
- Row headings and the episodes' Watched buttons are now 44 px high on a phone. The letters of the A–Z bar are smaller, as in the libraries.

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
| M7 | **Finish:** phone, keyboard and light-theme pass, large library, README with a screenshot, §3 into SPEC.md §30 | MEDIA-16, 17, all | done |

Then ask whether to merge into `main`.
