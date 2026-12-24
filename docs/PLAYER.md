# Media player: specification (`WATCH`), v1

Status: **built** (§8), but not yet tried on a real phone (§7, W7). Branch `feature/player`. Kick-off prompt: `docs/PLAYER_PROMPT.md`.
The requirements are in `docs/SPEC.md`, §29.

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
| Repackaging H.264 MKVs without re-encoding the picture | The best first follow-up: far less CPU. It needs each file's keyframe times, which means reading the whole file or parsing the MKV index. It came later (WATCH-22). |
| Choosing the audio track or the quality | v1 plays the default audio track in stereo, at up to 1080p. The audio track came later (WATCH-21), and so did 4K, HDR and a quality menu (WATCH-26, 27). |
| "Continue watching" on Home, a watchlist, marking things watched by hand | v1 carries on from the show and movie pages. |
| Preview pictures while scrubbing, casting | Not asked for. Skipping intros, recaps and credits came later, from the file's chapters (WATCH-29, 30). |
| Styled subtitles (ASS colours, positions, karaoke) | Shown as plain text. |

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

WATCH-01..19 are in `docs/SPEC.md`, §29.

## 4. API

| Call | Does |
|------|------|
| `POST /api/instances/{id}/watch/{item_id}` `{video: [], audio: [], convert, burn}` | Starts a stream. `video`/`audio`: codecs the browser plays. `convert`: don't try direct. `burn`: a picture subtitle's key. Returns `{session, mode, url, title, detail, duration, position, watched, subtitles: [{key, language, label, forced, sdh, picture}], next: {item_id, code, title} \| null, next_film: {item_id, title, year} \| null}`. 404, 409 or 503 with `{error}`. |
| `GET /api/watch/{session}/file` | Direct play, with ranges. |
| `GET /api/watch/{session}/index.m3u8`, `…/{n}.ts` | Converted. A segment waits for ffmpeg, at most 30 s, then 503. |
| `GET /api/watch/{session}/subtitles/{key}` | One subtitle as WebVTT. |
| `GET /api/watch/{session}/picture?at=` | The picture at that second, for the seek bar (WATCH-38). |
| `GET /api/watch-together` | The rooms with somebody in them (WATCH-45): `[{code, version, app, instance_id, item_id, title, paused, running, position, members: [{name, waiting}]}]`. Empty with an age limit. |
| `POST /api/watch-together` `{instance_id, item_id, position, paused}` | Starts a room with what this account plays; 409 when it doesn't. |
| `GET /api/watch-together/{code}/events` | Joins, for as long as it is open. Server-Sent Events: `{member, state}`, a room as above, at each change and every 15 s. |
| `POST /api/watch-together/{code}` `{member, instance_id, item_id, paused, position, waiting, move}` | What this player did; answers the room. About another title than the room's it is ignored, unless `move`: then everyone goes there. |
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
- **New dependency: `hls.js`** (1.7.5, Apache-2.0, no dependencies), light build, 120 KB gzipped (since WATCH-23 the full build, some 180 KB: only that one reads HEVC), loaded with the player page only. Without it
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
- A server restart while watching shows "Can't reach RnHuntarr" when it is asked for something meanwhile. The player asks every 3 seconds and carries on from the same place (WATCH-46).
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

### W7, as built

- **Checked in Chrome as an emulated phone** (390×844 and on its side, real touch events): Play from the season page, showing and hiding the
  controls, dragging the seek bar, next episode, subtitles, and Close back to the season page. Also the volume slider with a mouse.
- **Play can always be pressed**, not only once something is loaded: an iPhone saving power may load nothing before a tap.
- **To check by hand**, as nothing here can:
  - iPhone: Play, seeking, a text subtitle, full screen (its own player) and the next episode after it. Its volume follows the phone's
    buttons, not ours.
  - Android: full screen, and staying in it when the next episode starts. The same on a computer, with a double click too: Chrome without
    a window refuses full screen for every page.
  - Firefox and Safari; a real film from a network share; an Intel GPU.

### 4K and HDR (WATCH-26, 27), as built

- **Checked in Chrome** with made clips: 4K H.264 at 30 Mbit/s and 4K HDR HEVC at 76 Mbit/s, with seeking both ways: no dropped frames. The
  browser holds about 16 s of the second one, all it has room for; hls.js sees to that by itself. The server's temporary folder held 590 MB of it.
- **HDR is asked of the screen** (`dynamic-range: high`) when a stream starts. Moving the window to another screen changes nothing until then.
- **Files played directly** (MP4, WebM) go to the browser as they are, HDR or not, as before.
- **An HDR screen** shows real HDR films right, says the user. **Not checked:** Firefox and Safari.

### Dolby Vision (WATCH-28), as built

- **ffprobe's `dv_bl_signal_compatibility_id`** says what the picture is without Dolby Vision: 1 or 6 HDR10, 2 ordinary, 4 HLG, else nothing usable.
- **ffmpeg 6.1** drops its data with `filter_units` (NAL types 62 and 63, the second one being profile 7's second picture). A file that
  gives no colours is taken for HDR on that number alone, when it is converted too.
- **Checked** with made clips that carry the marks and stand-in data, as there was no real Dolby Vision film at hand.

Add decisions and deviations here.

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
| W7 | Phone check, README and compose notes, fold §3 into SPEC.md §29 | all | done, except a real phone |
