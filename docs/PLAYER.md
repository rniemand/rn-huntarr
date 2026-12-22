# Media player: specification (`WATCH`), v1

Status: **in progress** (§8). Branch `feature/player`. Kick-off prompt: `docs/PLAYER_PROMPT.md`. When every slice in §8 is done, §3 is
folded into `docs/SPEC.md` as §29.

## 1. Goal

Watch a downloaded Sonarr episode or Radarr movie in the browser, on a computer or phone, without leaving RnHuntarr:

- play and pause, and scrubbing to any point;
- carrying on where you left off, on any device you sign in on;
- the next episode, in a series;
- subtitles, from inside the file or beside it;
- files the browser can't play are converted while they play.

### Not in v1

| Left out | Why, or what to do instead |
|----------|----------------------------|
| Repackaging H.264 MKVs without re-encoding the picture | The best first follow-up: far less CPU. It needs each file's keyframe times, which means reading the whole file or parsing the MKV index. |
| Choosing the audio track or the quality | v1 plays the default audio track in stereo, at up to 1080p. |
| "Continue watching" on Home, a watchlist, marking things watched by hand | v1 carries on from the show and movie pages. |
| Preview pictures while scrubbing, skip intro, picture-in-picture controls, casting | Not asked for. |
| Styled subtitles (ASS colours, positions, karaoke) | Shown as plain text. |
| Fetching missing subtitles from the player | The Missing Subs tab does it (SUBS-02). |

## 2. What exists

| Piece | Where | Use |
|-------|-------|-----|
| File lookup from an *arr id, path translation, "not found" help | `VideoEndpoints.File`, `GeneralSettings.LocalPath` (VENC-16), `VideoEndpoints.NotFound` | Reuse. Paths come from the *arr, never the request. |
| Encoded copies and versions | `EncodePaths.EncodedFor`, `EncodePaths.Versions` (VENC-05/18) | Often playable as they are. |
| ffmpeg and ffprobe | `Ffmpeg` (`Run`, virtual methods for tests); ffmpeg 6.1.1 in the image | Add the probe and the playback run here. |
| Files with ranges | `trackfiles/{id}/stream` (PLAY-01) | Pattern for direct play. |
| Subtitle files beside a video | `SubtitleFiles.In`, `.For`, `.Text`, `.Code` | Reuse; `For` has to return the file as well. |
| Episodes of a show | `LibraryEndpoints.Episodes` (cached) | Next episode. |
| Per-user rows | `TrackPlay`, `LikeEndpoints.UserId` | Pattern for progress, including the no-login modes. |
| Music player | `ui/src/lib/player.svelte.ts`, `PlayerBar.svelte` (seek bar, keys, media session) | Follow its look and keys. Separate state: it is built around a song queue. |
| Page routing | `ui/src/App.svelte`, `router.svelte.ts` | One new route. |
| Content security policy | `Auth.SecurityHeaders` | Needs `media-src 'self' blob:`. |

### Measured while writing this spec

Synthetic clips, in the published image (0.2.154), limited to 4 threads of an i7-14700F. A NAS will be several times slower.

| Playing | Speed (1x = just fast enough) |
|---------|-------|
| 1080p H.264, CPU | 10.5x |
| 1080p 10-bit HEVC, CPU | 5.8x |
| 4K HDR HEVC to 1080p SDR, CPU | 2.2x |
| 1080p 10-bit HEVC, NVIDIA encoder | 10.9x (decoding on the CPU is the limit) |

Starting at a new place in an H.264 file gave the first segment in 1.0 s (all threads). Restarted segments carried timestamps within
0.13 s of an uninterrupted run. **Not yet proven:** that the join plays cleanly in browsers (W1 must), Intel Quick Sync, real films, and
network shares.

## 3. Requirements

### Playing

| ID | Requirement |
|----|-------------|
| WATCH-01 | A downloaded episode (season page) and movie (movie page) has a **Play** button. It opens the player at `/watch/sonarr/{instance}/{episode_id}` or `/watch/radarr/{instance}/{movie_id}`, filling the window. Closing it goes back to where you were. The address works after a reload. Opening it pauses the music player. |
| WATCH-02 | The server picks how to play, from what the browser says it can decode. **Direct:** the first of the original and its encoded copies which is an MP4, M4V or WebM with a video and audio codec this browser plays. It is sent as it is, with ranges. **Converted:** otherwise the original, as in WATCH-10. If direct play fails in the browser, the player retries once, converted, from the same place. |
| WATCH-03 | Controls: play/pause, back and forward 10 s, seek bar, time and length, volume and mute, subtitles, next episode (series), full screen, close. They hide after 3 s without input while playing, and never while paused, focused by keyboard or with a menu open. Keys: Space or K, ← →, F, M, C (subtitles), N (next). Everything works by touch and keyboard, with labels. On iPhone, full screen is the system player. |
| WATCH-04 | **Scrubbing** reaches the whole length from the start, converted or not. The bar shows what is loaded and, on hover or drag, the time. A drag seeks once, on release. Seeking to an unconverted place shows a spinner until it plays. |
| WATCH-05 | Failures are said in the player, with what to do: file not found (VENC-16's text), ffmpeg missing, the file can't be read, too many streams, the server can't keep up (nothing new for 15 s while ffmpeg runs). **Try again** starts from the same place. |

### Carrying on

| ID | Requirement |
|----|-------------|
| WATCH-06 | The place is saved per user, for each movie and episode, every 10 s while playing and on pause, seek and leaving. It belongs to the movie or episode, not the file, so an upgrade keeps it. At 90% the item is **watched** and its place is cleared. |
| WATCH-07 | Play carries on from the saved place when that is past the first 30 s, less 5 s so you catch up, and offers **Start over** for a few seconds. A watched item starts at the beginning, and stays watched. |
| WATCH-08 | The season and movie pages show a progress line and a Watched mark. The show page has **Continue S02E04**, for the last watched episode if unfinished, else the next one with a file; it isn't shown until something was watched. |
| WATCH-09 | **Next episode:** the next one, by season then number, which has a file. Specials follow only specials. After a file holding several episodes it is the one after the last, and all of its episodes share progress. When an episode ends, the next starts after a 10 s countdown with **Play now** and **Cancel**. The player says when there is none. |

### Converting while playing

| ID | Requirement |
|----|-------------|
| WATCH-10 | Converted video is HLS: H.264 up to 1080p (never enlarged) in 8-bit colour, and stereo AAC. HDR is mapped to normal colours and interlaced video is deinterlaced. The playlist lists the whole film at once, in 4 s segments, so the browser knows the length and can seek anywhere. |
| WATCH-11 | Segments are made on demand. Asking for one that isn't made, or is about to be, restarts ffmpeg there; when requests overlap the newest place wins. ffmpeg stops once it is 2 minutes ahead of the last request and starts again when 30 s remain. |
| WATCH-12 | Disk use is bounded: segments more than 60 s behind are deleted. Files live in the system's temporary folder, which is emptied of them at start-up. |
| WATCH-13 | A stream ends when the player closes, or after 30 minutes without a request. That kills ffmpeg and deletes its files, as does stopping RnHuntarr. A player whose stream has ended (a long pause) gets a new one at the same place, unasked. At most 3 convert at once; direct play doesn't count. |
| WATCH-14 | A working GPU encoder is used when there is one (NVIDIA, then Intel), found by a real test encode the first time it's needed. If it fails during playback, that stream goes on with the CPU. No setting. |

### Subtitles

| ID | Requirement |
|----|-------------|
| WATCH-15 | The subtitles menu lists Off, the text tracks in the file and the subtitle files beside it, by language, with "SDH" and "Forced" where known. They are served as WebVTT, in UTF-8. They come from the original, also while an encoded copy plays. |
| WATCH-16 | Picture subtitles (PGS, VobSub) in the file are listed too, and drawn into the video. Picking one restarts the stream, converted, at the same place. |
| WATCH-17 | The chosen language, or Off, is remembered and used for the next thing played. With none remembered, or no such track, subtitles are off. |
| WATCH-18 | A subtitle inside the file can take a while to read on a slow disk. Playback doesn't wait: the menu says it is loading, and a failure is said there. |

### Safety

| ID | Requirement |
|----|-------------|
| WATCH-19 | Everything needs a sign-in, as the rest of the API. No request holds a path, and ffmpeg arguments never include text from one: only a checked segment number, stream index or subtitle key. Only video files are opened (VENC-05), read-only. Inputs are passed as `file:` so a name can't be read as another protocol. |

## 4. API

| Call | Does |
|------|------|
| `POST /api/instances/{id}/watch/{item_id}` `{video: [], audio: [], convert, burn}` | Starts a stream. `video`/`audio`: codecs the browser plays. `convert`: don't try direct. `burn`: a picture subtitle's key. Returns `{session, mode, url, title, detail, duration, position, watched, subtitles: [{key, language, label, forced, sdh, picture}], next: {item_id, code, title} \| null}`. 404, 409 or 503 with `{error}`. |
| `GET /api/watch/{session}/file` | Direct play, with ranges. |
| `GET /api/watch/{session}/index.m3u8`, `…/{n}.ts` | Converted. A segment waits for ffmpeg, at most 30 s, then 503. |
| `GET /api/watch/{session}/subtitles/{key}` | One subtitle as WebVTT. |
| `DELETE /api/watch/{session}` | Ends the stream. Sent with `fetch(…, { keepalive: true })`, since `sendBeacon` can't carry the CSRF header. |
| `PUT /api/instances/{id}/watch/{item_id}/progress` `{position, duration}` | Saves the place, for every episode in the file. |
| `GET /api/instances/{id}/watch?series_id=` | `[{item_id, series_id, position, duration, watched, updated_at}]` for the library pages. Without `series_id`, all of the instance's. |
| `GET /api/instances/{id}/watch/continue?series_id=` | The episode a show goes on with: `{item_id, code, title}`. 204 when nothing was watched or nothing is left. |

`item_id` is Sonarr's episode id or Radarr's movie id; the instance says which. An unknown or ended session is 404.

## 5. Design

### Backend: `src/RnHuntarr/Watch/`

- `WatchEndpoints.cs`: §4.
- `WatchSessions.cs`: singleton holding the streams in memory, plus the hosted service that ends idle ones. One lock per stream around
  start, stop and restart of its ffmpeg.
- `WatchPlan.cs`: pure functions, so they can be tested without ffmpeg: direct or converted, ffmpeg's arguments, the playlist, whether a
  request restarts ffmpeg, the next episode.
- `Data/WatchProgress.cs` → table `watch_progress`: `Id`, `UserId`, `InstanceId`, `ItemId`, `SeriesId` (0 for a movie), `Position`,
  `Duration` (seconds), `Watched`, `UpdatedAt`; unique on user, instance and item. Two migrations (DB-13).
- `Ffmpeg` gains a probe of duration, streams (codec, pixel format, colour transfer, height, field order, language, default/forced)
  and a long-running start which returns the process.
- `Auth.SecurityHeaders`: `media-src 'self' blob:`.

### ffmpeg

As built in W1 (`WatchPlan.Arguments`), with segment `N` at `T = 4N` seconds:

```text
ffmpeg -ss T -i file:<path> -output_ts_offset T+1 -map 0:v:0 -map 0:<audio>
  -vf <deinterlace, scale, tone map> -c:v libx264 -preset veryfast -crf 23 -maxrate 8M -bufsize 16M -pix_fmt yuv420p
  -g 10000 -sc_threshold 0 -force_key_frames "expr:gte(t,n_forced*4)*lt(n_forced,<segments left>)"
  -c:a aac -ac 2 -b:a 192k
  -f hls -hls_time 3 -hls_list_size 0 -hls_segment_type mpegts -hls_flags temp_file
  -start_number N -hls_segment_filename <folder>/%d.ts <folder>/ffmpeg.m3u8
```

- `temp_file` renames a segment when it is whole, so a segment that exists can be sent.
- The playlist the browser gets is written by RnHuntarr from the duration, not ffmpeg's own.
- HDR (transfer `smpte2084` or `arib-std-b67`):
  the scaling above, then `setparams` (files often lack the other colour tags), `zscale=t=linear:npl=100,format=gbrpf32le,zscale=p=bt709,tonemap=hable:desat=0,zscale=t=bt709:m=bt709:r=tv,format=yuv420p`.
- `T+1`: at offset 0, B-frames push times below zero and ffmpeg shifts that run only (the offset in §2). With the extra second every run agrees.
- Key frames are forced every 4 s and `hls_time` is lower, so a frame that lands a little early still cuts a segment.
- Picture subtitles: `-filter_complex` with `overlay`, after scaling (see W5).
- `Ffmpeg.Run` collects all output and waits for the end, so streams use `Ffmpeg.Start`, which keeps the last error line only.

### UI

- `ui/src/pages/Watch.svelte`, outside `Layout`, as Login is, and `ui/src/lib/watch.svelte.ts` (starting a stream, progress, codec check).
- **New dependency: `hls.js`** (1.7.5, Apache-2.0, no dependencies), light build, 120 KB gzipped, loaded with the player page only. Without it
  Firefox can't play HLS. Set `enableWorker: false`, since the CSP forbids blob workers. Where `Hls.isSupported()` is false (iPhones before
  iOS 17.1), give the playlist to `<video>` directly.
- Text subtitles are `<track>` elements, so the iPhone's own player shows them too.
- Codecs: `MediaSource.isTypeSupported` / `canPlayType` for H.264, HEVC, AV1, VP9, AAC, MP3, Opus, FLAC, AC-3 and E-AC-3.

## 6. Testing

- xUnit, with `Ffmpeg` stood in for, as the encoder tests do: direct or converted (10-bit H.264 isn't direct; an encoded copy wins over an
  MKV original), arguments, playlist length and last segment, restart or wait, stop when ahead, idle end, stream limit, next episode (gaps,
  specials, several episodes in a file, last one), progress (90%, 30 s, per user, no-login mode), WebVTT from a non-UTF-8 SRT, sign-in
  needed on every route, unknown keys and segment numbers refused.
- The development PC has no ffmpeg. Check playback in the Docker image built from the branch, with a throwaway config folder, made-up
  clips and a stand-in Sonarr or Radarr. Never the real dev config.
- In a browser, for each slice that shows: play, seek forward and back across a restart, pause, reload, close. Check that ffmpeg is
  gone after closing and that the temporary folder is empty.

## 7. Notes and risks

- **CPU is the main risk.** Every MKV is re-encoded in v1, and most Sonarr and Radarr files are MKVs. 4K HDR on a small NAS without a GPU
  will not keep up; WATCH-05 says so. Encoding the title first (VENC) gives a copy that plays directly.
- **Playing while the encoder runs** shares the CPU. HandBrake runs at low priority (`nice -n 10`), which is enough on 4 real cores (7.0x while
  encoding, 10.2x alone, 1080p H.264). With a Docker CPU *quota* (`cpus: 4`) on a bigger machine it isn't: 1.2x. The quota is
  shared whatever the priority. Say so in the README (W7).
- **Reading a subtitle out of a file** reads the whole file: about 40 s for 4 GB at 100 MB/s. It is kept for the stream's life.
- **A reverse proxy** may time out a segment that waits 30 s; the player retries.
- **An upgrade while watching** replaces the file. The next restart fails, and Try again plays the new one from the same place.

### W1, as built

- **The joins work.** Picture and sound stay within 5 ms of their place over restarts, for 23.976, 24, 25 fps, interlaced and
  variable-rate clips. In the desktop app's browser (Chromium), playing across a join between two runs, and a hold and restart, had no stall. A seek to an
  unconverted place took 0.7–1.0 s (4K HDR segments: 2 s). Firefox and Safari are not checked yet, nor are real films.
- **A file longer than its picture** (a late subtitle does this) makes ffmpeg write an empty last segment. The server answers 410 past the end,
  and the player ends the film there.
- **The limit of 3 (WATCH-13)** makes room by ending the longest unused stream, if nobody asked anything of it for a minute. Otherwise a
  phone that went away without saying so would hold a place for 30 minutes.
- **The temporary folder** is `rn-huntarr-watch/<hash of the config folder>` in the system's, so two RnHuntarrs don't empty each other's.
- **A last segment under a second** joins the one before it.
- A server restart while watching shows "Can't reach RnHuntarr" with Try again (from the same place) when it is asked for something meanwhile.
- `POST …/watch/{item_id}` doesn't return `position`, `watched`, `subtitles` or `next`, nor take `burn`, until the slices that use them.

### W2, as built

- `WatchControls.svelte` draws the controls and `lib/scrub.svelte.ts` does the seeking; `Watch.svelte` keeps the stream and its errors.
- **Keys and buttons for subtitles (C) and the next episode (N)** come with W5 and W4: a menu that opens must also keep the controls up.
- **Skipping with a held or repeated key** seeks at once where the video is loaded. Elsewhere it seeks once, 0.35 s after the last press, so
  ffmpeg isn't restarted for each.
- **"The server can't keep up"** shows over the picture after 15 s of waiting, and goes when it plays again. It doesn't stop the stream, so a
  brief slowdown needs no click. The stream fails, with Try again, when segments keep missing the server's 30 s limit.
- The whole page goes full screen, not the video, so the controls and tooltips come along. A click on the picture plays or pauses with a
  mouse, and shows or hides the controls with a finger; a double click goes full screen.
- The volume is the music player's, remembered in the browser. Phones have no slider.
- **Not checked:** full screen (the test browser refuses it), a real phone, iPhone's system player, Firefox and Safari. W7 has the phones.

### W3, as built

- **Watching something again** saves its place too, so it carries on like anything else; it keeps its Watched mark. WATCH-07's "a watched item
  starts at the beginning" holds because reaching 90% clears the place.
- **Seeking past 90%** counts as watched, also if you go back. There is no way to undo it in v1 (§1); going back only saves the place.
- `POST …/watch/{item_id}` returns `position` as the place to start from: the 30 s and 5 s rules are the server's (`WatchPlan.StartAt`).
  `watched` isn't returned, as the player has no use for it.
- **The episodes sharing a file** are asked of Sonarr when playing starts and remembered in memory, so saving every 10 s asks it nothing. After a
  restart of RnHuntarr the next save asks once.
- Closing the player waits for the last save before the page reads the places, so it never shows the old one.
- A save that fails says nothing: the next one, 10 s later, makes up for it.
- Checked in Chromium: carrying on, Start over, seek, pause, the browser's Back, leaving by address, the end, direct and converted, and saving after
  a restart. The new tests also ran on MariaDB. **Not checked:** two browsers on one account in practice, and a phone closing the browser
  outright (at most 10 s are lost).

### W4, as built

- **What is next** is worked out on the server when an episode starts (`WatchPlan.Next`), and for the show page by `GET …/watch/continue`. A file
  that arrives while you watch isn't seen until the next start. Both use the cached list of episodes only while it is fresh and knows
  the file being played; this also replaces W3's own call for the episodes sharing a file.
- **The next episode plays in the same `<video>`**, so full screen, mute and the browser's permission to play stay. It takes the last one's
  place in the browser's history: Close and Back go to the page the first one was opened from.
- The countdown stops if you seek or play again. Movies have no next button and no message at the end.
- On narrow screens the time has a line of its own, as the buttons no longer leave room for it.
- **Not checked:** staying in full screen over the change (the test browser refuses full screen), and whether an iPhone's own player stays open. W7.

### W5, as built

- **Picture subtitles go on after scaling and HDR's conversion**, not before: they keep their own colours. They are made as wide as the video
  and placed from the bottom, so they fit films stored without their black bars. A Blu-ray subtitle whose size ffmpeg doesn't know yet is
  taken to be 1920×1080.
- **Subtitles are read once per stream**, in memory, and reading stops with the stream. Failed reads are tried again when picked again.
- **A file beside the video** is decoded as the Missing Subs tab does it, then converted by ffmpeg. `.sup` and `.sub` files aren't listed:
  only pictures inside the video can be drawn.
- **The language is remembered with the user's other preferences**, so it holds on every device. Of its tracks the full text one goes first,
  then SDH, pictures, and forced last. A track without a known language can be picked but isn't remembered.
- A remembered language that only has pictures converts the video from the start, by starting the stream twice.
- Subtitles move up while the controls show in Chrome and Safari's engine; in Firefox the controls cover them.
- **Not checked:** real films and discs (made-up PGS and VobSub clips were used), styled ASS, a slow disk, Firefox, Safari and iPhone. W7.

### W6, as built

- **The GPU only encodes.** Decoding, scaling and HDR's conversion stay on the CPU, so 4K HDR gains little: 10 s of it took 2.6 s with an
  RTX 5070 Ti and 3.0 s without (1080p: 40 s in 2.3 s and 3.0 s). A GPU doesn't lift the warning above for a small NAS. Doing the
  rest on the GPU needs a chain of filters per maker: only if CPUs turn out too slow.
- **The test encode** runs once, when the first segment is asked for; the log says which encoder is used. A GPU passed to the container later
  needs a restart, which Docker does anyway.
- **When the GPU fails** in a stream, the last segment is made again, as ffmpeg cuts it short, and the CPU goes on in the same place. A
  broken film is therefore tried twice before the error shows. The next stream tries the GPU again.
- NVIDIA goes by quality (`-cq 23`) and makes bigger segments than the CPU, within the same 8 Mbit/s limit; Intel goes by bit rate (5 Mbit/s).
- **Checked** with an NVIDIA card: key frames on the 4 s grid, and ffmpeg killed in mid-film, before and after its first segments. **Not
  checked: Intel.** There is none here; its arguments have never run on one.

Add decisions and deviations here as the slices are built.

## 8. Slices

Each leaves the branch working. Status: `todo`, `doing`, `done`.

| Slice | Delivers | IDs | Status |
|-------|----------|-----|--------|
| W1 | Streams: probe, direct or converted, segments on demand, limits and clean-up; Play buttons and a bare player page with the browser's own controls. Proves the joins. | WATCH-01, 02, 10–13, 19 | done |
| W2 | The player's own controls, scrubbing, keys, touch, errors | WATCH-03, 04, 05 | done |
| W3 | Carrying on: table, saving, Start over, marks on the library pages | WATCH-06, 07, 08 (without Continue) | done |
| W4 | Next episode, countdown, Continue on the show page | WATCH-08, 09 | done |
| W5 | Subtitles | WATCH-15–18 | done |
| W6 | GPU encoding | WATCH-14 | done |
| W7 | Phone check, README and compose notes, fold §3 into SPEC.md §29 | all | todo |
