# User accounts: specification (`USERS`), v1

Status: **being built** (§8). Branch `feature/users`. The prompt to start or pick up the work is in §9.

## 1. Goal

Let other people watch and listen to your media with an account of their own, without giving them control of anything else.

- Two roles: **admin** (everything, as today) and **user** (play and download music, shows and movies, and manage their own account).
- The account that exists today becomes an admin.
- An admin adds people with a first password, which must be changed at the first sign-in.
- Everyone has their own likes, playlists, ratings and watch progress.

### Decided with the owner

| Question | Answer |
|----------|--------|
| How do users browse music? | New Music pages in My Media, for everyone. The Lidarr pages stay admin-only. |
| Local bypass and No login | Only while there is one account. Adding people needs Login mode. |
| Downloads | Users may download songs, albums, movies and episodes. |
| More admins | Yes: an admin picks the role, and can change it later. The first account always stays admin. |
| Likes, dislikes, playlists | Private to each account. The existing ones stay with the first account. |
| Fetching missing subtitles | Users may, from the player. It uses the shared OpenSubtitles allowance and saves beside the video. |
| What users see | The whole library. |

### Not in v1

| Left out | Why, or what to do instead |
|----------|----------------------------|
| Limiting a user to some libraries or age ratings | Not wanted now. |
| Sharing a playlist | Playlists are private. |
| Asking for a movie or show that isn't there | Not asked for. |
| Signing up, invitations and "forgot password" by email | An admin adds people and resets passwords. |
| Switching an account off for a while | Reset its password and keep the new one to yourself, or remove it. |
| Seeing what others watch, or who is signed in | Not asked for. |
| A limit on conversions or bandwidth per user | All share the three conversions at once (§7). |
| Two-factor required for everyone | Each person can turn it on (AUTH-04). |
| "Recently added" music | The first Music pages are for browsing and playing. |

## 2. What exists

| Piece | Where | What it means here |
|-------|-------|--------------------|
| One account, id 1, never generated | `Data/User.cs` (`SingleId`), `HuntarrDb` | Becomes a table of accounts. Id 1 stays the first account. |
| Session cookie with the user's id and a security stamp, checked on every request | `Auth.cs` (`SignIn`, `ValidateSession`) | The check looks up *the* user. It must look up *this* user. |
| Everything needs a session by default | `Auth.cs` (`SetFallbackPolicy`) | The place to make everything need an admin by default. |
| Bypass requests count as account 1 | `Auth.BypassUser`, `LikeEndpoints.UserId` | Right as long as bypass exists only with one account (USERS-06). |
| Account endpoints and page | `UserEndpoints.cs`, `pages/User.svelte` | Same page for everyone. Each query takes "the" user and must take the signed-in one. |
| Data already kept per user | `track_ratings`, `track_plays`, `watch_progress`, `media_list`, `skipped_artists`, `skipped_albums`, `user_prefs` | Nothing to change. |
| Data shared by everyone | `liked_tracks`, `disliked_tracks`, `saved_queues` | Get a `user_id` (USERS-16). |
| Shared, and staying so | `favorite_movies` (admin page only), `track_lyrics` | See USERS-10 for lyrics. |
| Browser preferences per user | `lib/prefs.ts` | Already clears another user's preferences. Needs USERS-24. |
| Playing and My Media | `Watch/`, `Media/`, `lib/player.svelte.ts`, `pages/media/` | Users get these as they are, except the links into the admin pages. |
| Downloads | `trackfiles/{id}/stream?download=true`, `albums/{id}/download`, `videofiles/{id}/download` | Exist. My Media has no button for the last one yet. |
| Copying SQLite to MariaDB | `SqliteImport.cs` | Copies every table and id: new columns need nothing. |

## 3. Requirements

### Accounts and roles

- **USERS-01** An account has a role, `admin` or `user`. On upgrade the existing account becomes `admin`; setup (AUTH-02) also makes an admin.
- **USERS-02** The **first account** (id 1) is always an admin. Nobody can remove it or change its role, and nobody else can reset its password
  or two-factor: its way back in is `RESET_AUTH`.
- **USERS-03** User names are unique, whatever their capitals, with the rules of today (3 to 64 characters). An id is never used again.
- **USERS-04** The role comes from the database on every request, not from the cookie. A changed role, a reset password or a removed account ends
  that account's sessions at its next request. A download that is already running may finish.
- **USERS-05** `RESET_AUTH=true` (AUTH-06) removes only the first account and sets Login mode. Setup runs again until a first account exists, and
  makes it with id 1, so its likes and progress are kept. Other accounts and their sessions stay.
- **USERS-06** Local bypass and No login work only while there is one account:
  - adding an account in one of these modes is refused, saying to switch to Login first;
  - choosing one of these modes while other accounts exist is refused, saying why. Settings and the setup page don't offer them then.

### What a user may do

- **USERS-07** Every endpoint is **admin-only unless it is listed as open to users**, so a new endpoint is closed until someone decides otherwise.
  Being refused is `403 {error}`, never a redirect to sign in. A test compares all endpoints with the list in §4.
- **USERS-08** A user can: browse, search, play and download music, shows and movies; keep likes, dislikes, ratings, playlists, skipped artists
  and albums, My List and watched marks; fetch a missing subtitle from the player; change their own user name, password and two-factor.
- **USERS-09** A user can't see or do anything else: no settings, logs, history, instances, queues, encoding, health, system load, API
  description, monitoring, searching indexers, deleting media or other accounts.
- **USERS-10** Lyrics are shared by everyone. A user sees them, and playing a song looks up missing ones as today. Editing, removing and
  replacing them is for admins.
- **USERS-11** What a user's browser receives holds no addresses of Sonarr, Radarr or Lidarr, and no folders on the server, also not in error
  messages. Admins keep the full messages. When three videos are being converted already, everyone is asked to try again in a few minutes,
  not to "close one".

### Managing accounts

- **USERS-12** Admins have a **Users** page (`/users`) under Configuration, in Login mode only. It lists each account's name, role, whether
  two-factor is on, whether the first password is still to be changed, and when it was added.
- **USERS-13** **Add user** asks for a name, a role (User unless changed) and a first password (8 characters or more). The password field is
  filled with a random one, which can be shown, copied or replaced. It can't be read again afterwards.
- **USERS-14** For other accounts, except the first: change the role, reset the password (as in USERS-13; it must be changed at the next
  sign-in), turn off two-factor (for a lost phone), and remove. Your own row has none of these. Each asks for confirmation.
- **USERS-15** Removing an account deletes everything kept for it. The confirmation says so.
- **USERS-16** Likes, dislikes and playlists belong to an account. The existing ones go to the first account. Shuffle, continuous play and
  radio leave out only your own dislikes. Someone else's playlist answers 404.
- **USERS-17** Adding, removing, role changes, password resets and turning off two-factor are written to the log with both names, never with a
  password.

### First sign-in

- **USERS-18** With a first or reset password, signing in leads to **Choose a new password**, and nothing else works until that is done: every
  other endpoint (§4) answers `403 {error, must_change_password: true}`, except the sign-in state, signing out and changing the password.
  The page asks for the current password and the new one twice.
- **USERS-19** The new password must differ from the current one, now and at any later change. Afterwards the user goes on without signing in
  again.

### Pages

- **USERS-20** A user's side panel has **My Media**, **My Songs** (with continuous play), **Account** and, below, the theme, their name and Sign
  out. Search, the music player and the video player are as they are for admins, without what a user can't do.
- **USERS-21** For a user, `/` opens My Media, or its Music page when there is no Sonarr or Radarr. Library addresses go to the matching My Media
  page (§4). Any other admin page goes to `/`.
- **USERS-22** Search (LIB-26) gives a user only what can be played, and opens it in My Media, with no link to the apps.
- **USERS-23** Nothing on a user's pages asks for something they are refused: browsing everything as a user gives no 403.
- **USERS-24** Signing in and out loads the page afresh, so nothing of the previous account stays on the screen or in memory. When someone else
  signs in, everything the browser kept for the previous account is cleared, except what belongs to the device (volume and the like). Other
  open tabs reload.

### Music in My Media

- **USERS-25** My Media has **Music** beside Movies and Shows, once an enabled Lidarr exists; My Media itself then shows too (MEDIA-01). It is for
  admins as well. Without a Sonarr or Radarr, Music is the only link there.
- **USERS-26** The **Music** page shows every artist with something downloaded, from all enabled Lidarrs, as a grid by name with the A–Z bar and
  its own search box. The box in the header still finds movies and shows only.
- **USERS-27** An **artist** page has the picture, Play all, Shuffle, Skip in shuffle, and the albums with something downloaded, newest first.
- **USERS-28** An **album** page has the cover, Play, Queue, Add to playlist, Download and Skip in shuffle, and its downloaded songs with
  like, rating, play count and the song menu. Songs play in the music player as on the Lidarr page.
- **USERS-29** A movie's page and each episode have **Download**, for the original file. "In Radarr", "In Sonarr" and the link to the missing
  episodes are for admins only.
- **USERS-30** The new pages work from 360 px wide, by touch and by keyboard (MEDIA-16), and Music opens from the cache (CACHE-02).

## 4. API

### Open without signing in (unchanged)

`GET /ping`, `/api/auth/*`, the pages and the UI's own files.

### Any signed-in account

| Endpoint | While the password must be changed |
|----------|------------------------------------|
| `PUT /api/user/password` | yes |
| `GET /api/user`, `PUT /api/user/username`, `POST /api/user/2fa/*` | no |

`GET /api/auth/mode` also gives `role` (null when not signed in; `admin` for a bypass), `must_change_password` and `other_accounts` (true when there
are any; only given to an admin or during setup).

### Open to users

All below `/api`; `{i}` is `instances/{id}`.

| For | Endpoints |
|-----|-----------|
| Preferences | `GET, PUT prefs` |
| What there is | `GET media/sources` (new), `GET {i}/cover/{path}` |
| My Media | `GET media/titles`, `media/codecs`, `media/home`; `GET, PUT, DELETE media/{id}/list/{item}`; `DELETE media/{id}/continue/{item}`; `PUT media/{id}/watched` |
| A movie or show | `GET {i}/movies/{movie}`, `{i}/series/{series}`, `{i}/series/{series}/episodes`, `{i}/series/{series}/episodes/{episode}/picture` |
| Video | `POST {i}/watch/{item}`, `PUT {i}/watch/{item}/progress`, `GET {i}/watch`, `{i}/watch/continue`; all of `watch/{session}/…`; `POST {i}/videofiles/{file}/subtitles`; `GET {i}/videofiles/{file}/download` |
| Music | `GET media/artists`, `media/{id}/artists/{artist}`, `media/{id}/albums/{album}` (new); `GET {i}/trackfiles/{file}/stream`, `{i}/albums/{album}/download`, `{i}/artists/{artist}/tracks`, `{i}/shuffle`, `{i}/song-filters`, `{i}/songs/{track}/genres`; `POST {i}/lyrics/{track}/lookup` (with `replace`: admins only) |
| Songs lists | `GET likes`, `likes/tracks`, `dislikes`, `ratings`, `ratings/tracks`, `plays`, `skipped-artists`, `skipped-albums`; `PUT, DELETE {i}/likes/{track}`, `{i}/dislikes/{track}`, `{i}/ratings/{track}`, `{i}/skipped-artists/{artist}`, `{i}/skipped-albums/{album}`; `POST {i}/plays/{track}`; all of `saved-queues` |
| Search | `GET search`, `songs` |

For a user, `movies/{movie}` and `series/{series}` leave out the link, folder, files, favourite and encoding
details (`movie_file_id` stays, for Download), and `search` its `link`.

### New

| Endpoint | Purpose |
|----------|---------|
| `GET /api/users` | `[{id, username, role, two_factor_enabled, must_change_password, created_at}]`, by name |
| `POST /api/users {username, password, role}` | Adds one. 400 with field errors, 409 when not in Login mode |
| `PUT /api/users/{id}/role {role}` | 204; 409 for the first or your own account |
| `PUT /api/users/{id}/password {password}` | Sets a first password again. Same refusals |
| `DELETE /api/users/{id}/two-factor` | Same refusals |
| `DELETE /api/users/{id}` | Removes it and its data. Same refusals |
| `GET /api/media/sources` | `[{instance_id, app, name, primary}]` of the enabled Sonarr, Radarr and Lidarr instances |
| `GET /api/media/artists` | `{artists: [{instance_id, instance_name, id, name, poster, songs}], unreachable}`, like `media/titles` |
| `GET /api/media/{id}/artists/{artist}` | `{id, name, overview, poster, albums: [{id, title, type, release_date, cover, songs}]}` |
| `GET /api/media/{id}/albums/{album}` | `{id, title, type, release_date, cover, artist_id, artist, songs: [{id, file_id, disc, number, title, duration}]}` |

The `/api/users` endpoints need an admin with a real session, not a bypass (as AUTH-04), and share the sign-in rate limit where they take a password.

### Pages

| Address | Page |
|---------|------|
| `/users` | Users (admin) |
| `/media/music` | Artists |
| `/media/music/{instance}/{artist}`, `…/{album}` | Artist, album |

A user who opens a library address is sent on, replacing the address: `/lidarr/{i}[/{artist}[/{album}]]` to `/media/music[/{i}/…]`,
`/radarr/{i}/{movie}` to `/media/movie/{i}/{movie}`, `/sonarr/{i}/{series}[/{season}]` to `/media/show/{i}/{series}[/{season}]`, and
`/radarr/{i}` and `/sonarr/{i}` to their grids. So the links in the player, playlists and search need no change.

## 5. Design

- **`user` table:** new `role` and `must_change_password`; a unique index on `username`, which needs a length on MariaDB (`KeyLengths`). The id becomes
  generated: AUTOINCREMENT on SQLite, AUTO_INCREMENT on MariaDB, so none is used twice; setup still gives 1. The migration sets `role = 'admin'`
  on the existing row, and new rows default to `user`. The index tells capitals apart, so the endpoint also compares names without regard to
  capitals.
- **`liked_tracks`, `disliked_tracks`, `saved_queues`:** new `user_id`, 1 for existing rows. The unique indexes of the first two start with it. A
  playlist's name is unique per account.
- **Migrations:** one per context, as in PLAN.md "Conventions". Table and column `user` is a reserved word on MariaDB.
- **Every lookup by id:** the places that take "the" account (`Auth.cs`: session check, mode, sign-in and its `TotpLastStep` update; all of
  `UserEndpoints.cs`) take the signed-in or named one. `SingleAsync` on `Users` must not remain, and no `ExecuteUpdate` or `ExecuteDelete` on it without a filter.
- **Who may:** `ValidateSession` reads the account and adds its role, and whether the password must change, to the request's identity. The fallback
  policy needs an admin whose password is settled; the endpoints listed in `UserAccess.cs` let any settled account in; `PUT /api/user/password`
  alone also lets the others in. A bypass counts as admin. The page fallback is open to every session: the pages hold no data.
- **Removing an account** deletes the rows of every entity with a `UserId`, in one transaction. A test finds these entities in the model, so a new
  table can't be forgotten.
- **Answers for users:** the same endpoints, with fields left out by role. Messages that name a folder go through one helper that takes the request.
- **Search:** a hit gets `playable`, from what the index already reads (a movie's or episode's file, and the file counts of shows, artists and albums). Users get only those.
- **Layout:** for a user, `GET /api/media/sources` replaces `GET /api/status` for finding the libraries; admins keep the latter, which has disabled
  instances too. For a user, the pollers of the encoder, health, downloads
  and load don't start, nor do the keyboard shortcuts to admin pages work.
- **Reuse:** the artist grid takes `PosterTile` and `Scrubber`; the album takes `RatingStars`, `LikeButton`, `PlayCount`, `AddToPlaylist`, `SongMenu` and
  `player.svelte.ts` as `LidarrAlbum.svelte` does. No new dependencies.

## 6. Testing

- **Endpoints:** list every route the app has. As a user, each one not in §4 answers 403, and each one in §4 doesn't. As someone who must change
  the password, only those of USERS-18 answer.
- **Two users:** each sees only their own likes, dislikes, playlists, ratings, plays, progress, list and preferences; none can change the other's.
- **Accounts:** the refusals of USERS-02, 06 and 14; same name in other capitals; sessions ending after each change; a removed account's data gone; a new
  account not getting an old id; two-factor codes of one account not touching another's; `RESET_AUTH` with several accounts.
- **Upgrade:** a database of 0.2.173 with likes, playlists and two-factor, on SQLite and MariaDB: the account is admin and signs in, everything is still
  there. Also the copy from SQLite to MariaDB with several accounts.
- **Answers:** no `http://` address or folder of the fake apps in anything a user receives, errors included.
- **In the browser,** as a user made on the Users page: first sign-in, every page and button, both players, downloads, search, a phone-sized screen, the
  network log free of 403s; then signing in as the admin in the same browser, with a second tab open.

## 7. Risks and notes

| Risk | What to do |
|------|------------|
| An endpoint a user shouldn't reach is open | Closed by default, and the test of every route. |
| The id column changes on SQLite, which rebuilds the table | Test the upgrade with a real old database first (U1). Advise a backup of the config folder in the release note. |
| Three conversions at once are shared by everyone | The message asks to try again (USERS-11). Direct play has no limit. Raise it only if it turns out too few. |
| Users from outside need HTTPS, and enough upload speed | README: put a reverse proxy with HTTPS in front, and name it under trusted proxies, or all visitors share one sign-in limit. |
| Someone with a stream's address could use it | The address holds a random id and still needs a signed-in account. Accepted. |
| Users' subtitle downloads use up the OpenSubtitles allowance | Chosen by the owner. The player already shows the reason when it is used up. |
| The version before this one knows one account only | Going back needs the backup. Say so in the release note. |

Notes made while building go here.

- **U1:** what is open to users is one list, `UserAccess.OpenToUsers`, instead of a mark on each endpoint: it can be read beside §4, and a renamed or new
  route is closed. The endpoints marked "new" in §4 join it when they are made. Until U4 a user can still replace lyrics and gets the full answers.
- **U1:** the account is read once per request and kept with the request (`Auth.Account`), not added to the cookie's claims.
- **U1:** `dotnet ef … --context HuntarrDb` made a MariaDB migration, because the tools took the MariaDB factory for both. There is now one for each.
- **U1:** after `RESET_AUTH`, someone who opens the site signed out gets the setup page until the first account is made again, as before. Others who are
  signed in go on.
- **U2:** a changed role also ends that account's sessions, so its open pages start afresh. Turning off two-factor doesn't.
- **U2:** the rows to delete with an account are found in the model (every table with a `UserId`), so U3's new columns need nothing more here.
- **U2:** hiding the bypass modes in Settings and setup (USERS-06) was still missing from U1, and is done here.
- **U2:** a new person who signs in and mistypes a few times meets the limit of five a minute for each address (SEC-08), which also counts adding
  accounts and resetting passwords.
- **U3:** the server keeps the lists apart. The browser still holds the previous account's likes in memory until the page is loaded afresh, which is
  USERS-24 (U6).
- **U4:** messages go through `UserAccess.Message(ctx, full, plain)`: a missing file, a folder that can't be written to, and what ffmpeg or ffprobe says,
  which can repeat the file's path. Errors of Sonarr, Radarr and Lidarr never held an address (`ArrErrors`), so they are the same for everyone.
- **U4:** lyrics an admin removed stay removed for users, also when a user's request says `force`: only an admin's lookup brings them back.
- **U4:** a user's search leaves out disabled instances, as My Media does. In the browser it also leaves out settings, admin pages and "Look up in …".
  Its hits still have the library address (`/radarr/…`); opening those in My Media is the redirect of USERS-21 (U6), and music has its pages from U5.
- **U5:** an album is found by the artist its files name, so its page reads what the artist's page already keeps, and changes in Lidarr refresh both.
  An album with nothing downloaded answers 404.
- **U5:** Play all on an artist page plays in the page's order, newest album first. The Lidarr page keeps the oldest first.
- **U5:** songs played from the new pages keep the album address `/lidarr/…`, as saved songs do. So for an admin "Go to album" opens the Lidarr library;
  users are sent on by USERS-21 (U6).
- **U5:** without a Sonarr or Radarr, the header's box for movies and shows isn't there, and My Media in the side panel opens Music. For users the side
  panel still asks `/api/status`, so My Media isn't in it until U6.
- **U6:** the redirects are one list, `ui/src/lib/userPaths.ts`. Links inside the app are turned into the My Media address before they open, so Back
  works as usual; an address typed or opened in a new tab is replaced. An address the app doesn't know also goes to `/` for a user.
- **U6:** the links to GitHub and Docker Hub and the version are for admins only, as USERS-20 doesn't name them.
- **U6:** a session that ended elsewhere (role changed, password reset, account removed) also loads the page afresh at the next request, and keeps the
  page to return to. After Sign out, every tab starts at Home at the next sign-in.
- **U6:** changes to preferences are sent before signing out. A page whose browser has since changed accounts sends none, so they can't land with the
  next account.

## 8. Slices

Each ends with working, tested code on the branch. Merge only after U7: before that, users would see pages that refuse them.

| Slice | Delivers | Requirements | Status |
|-------|----------|--------------|--------|
| **U1** Accounts and roles | Migration, lookups by id, admin by default, the list of §4, first account, `RESET_AUTH`, bypass rules, tests of every route and of the upgrade | 01–09, 18 (server) | done |
| **U2** Managing accounts | `/api/users`, Users page, Choose a new password | 12–15, 17–19 | done |
| **U3** Private songs lists | Likes, dislikes and playlists per account | 16 | done |
| **U4** Answers for users | `media/sources`, fields and messages by role, search, lyrics | 10, 11, 22 | done |
| **U5** Music and downloads | Music pages and their endpoints, Download on movies and episodes | 25–30 | done |
| **U6** The user's app | Side panel, redirects, no refused requests, changing accounts | 20, 21, 23, 24 | done |
| **U7** Whole check | The browser check of §6 on SQLite and MariaDB; README; requirements moved to SPEC.md §31, and AUTH-02, 04, 05, 06, MEDIA-01, 02, LIKE and QUEUE updated there | all | todo |

## 9. Kick-off and pick-up prompt

Paste this into a new Claude Code session at the repo root, to start or to go on. It works out where things stand from the branch and §8.

```text
You are adding user accounts with an admin and a user role to rn-huntarr (.NET 10 backend in src/RnHuntarr, Svelte 5 UI in ui/).

Read first:
- docs/USERS.md: the spec: decisions (§1), what exists (§2), requirements USERS-01..30 (§3), API and what users may reach (§4), design (§5),
  testing (§6), risks (§7), slices (§8).
- docs/PLAN.md "Conventions" and docs/SPEC.md §14 (AUTH, SEC): house rules and existing requirements still apply.

Work out where we are:
1. All work happens on the branch feature/users. Check it out; create it from main only if it doesn't exist.
   Run git status, git log --oneline -15 and git diff main...HEAD --stat.
2. Read §8. Resume a slice marked "doing"; otherwise take the first "todo" slice, or the one I name below.
3. Tell me in 2-3 lines which slice it is, what it delivers, and anything in the spec that doesn't fit the code as it is now.
   Ask before coding only if it is genuinely ambiguous; the decisions in §1 are settled.

Do the slice:
- Set it to "doing" in §8. Build only that slice; note anything else you find in §7.
- Reuse what §2 and §5 name. No settings, options or dependencies the spec doesn't name.
- Closed by default: an endpoint is open to users only if §4 lists it. If a page needs one that isn't listed, ask me; don't just open it.
- A database change needs both migrations (SQLite and MariaDB). Test the upgrade on a copy, never on the real dev config.
- Line endings are CRLF.
- Verify: dotnet build (no warnings), dotnet test on SQLite and again with RNH_MARIADB=1 RNH_TEST_DB=mariadb, and in ui/ npm test,
  npx svelte-check --fail-on-warnings and npm run build. Try pages in a browser against a Docker image built from the branch, with a
  throwaway config folder and test accounts, and stop what you started.

Finish:
- Set the slice to "done" in §8 and record decisions and deviations in §7.
- Report what was built, how it was checked, and anything skipped or risky. Commit only when I say so, citing USERS IDs.
  Do not bump the version, push or merge unless I ask.
- Then stop and ask whether to go on. After U7: ask whether to merge into main.

Slice: (optional, e.g. U3; leave empty to go on with the next)
```
