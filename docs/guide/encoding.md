# Encoding

[← Back to the README](../../README.md)

Make your files smaller or easier to play. Everything is off until you turn it on under **Settings → Encoding**.
The **Jobs** page in the side panel shows what's being encoded.

| | [Music](#music) | [Video](#video) |
|---|---|---|
| Works on | Lidarr songs | Sonarr episodes, Radarr movies |
| Result | **Replaces** the original, with an optional backup | A **separate copy**; the original isn't touched |
| Uses | ffmpeg | [HandBrake](https://handbrake.fr/) |

Both are included in the Docker image.

While someone watches a video in RnHuntarr or on a connected [Plex](video.md#plex), no new file is started, so that it plays smoothly. Turn that off with **Wait while someone watches**.
To encode only at night, add **Pause encoding** and **Resume encoding** in [Scheduling](hunting.md#scheduling).

## Music

### Before you start

- **Mount the music folder read-write,** at the path Lidarr uses. `PUID`/`PGID` needs write access to it, so set them to the
  folder's owner (usually the same as Lidarr's).
- **For backups, mount a folder at `/backup`.** `/music/Artist/Album/01.flac` is kept as
  `/backup/music/Artist/Album/01.flac`, until you restore or delete it.
- **Use a Lidarr quality profile that accepts the new format.** If a profile wants FLAC and you encode to MP3, Lidarr and
  RnHuntarr's upgrades will download the FLAC again.

### Settings

| Setting | Default | What it does |
|---|---|---|
| Enable encoding | off | Allows encoding music. |
| Format and Quality | MP3 V0 | FLAC, ALAC, MP3, AAC, Opus or Ogg Vorbis, each with several qualities. |
| Highest sample rate, Reduce to 16-bit, Mix surround down to stereo | off | Limits for hi-res and surround originals. |
| Back up originals | off | Keep each original so it can be restored. Without it, the original is deleted. |
| Encode new tracks automatically | off | Queue lossless files (FLAC, ALAC, WAV, AIFF, APE, WavPack) as Lidarr imports them. Your existing library isn't queued. |

### Using it

- Queue a song, an album or an artist with its **Encode** button, or see everything that isn't in your format yet in the
  library's **Encode candidates** tab. Filter that list to encode only what it shows, or click a heading to sort it, such as Size for the largest files first. A green tick marks albums that are done.
- **Lossy files count too.** Encode also re-encodes an MP3 or AAC that isn't in your chosen format and quality, which loses
  some quality again. When its original is in the backup folder, that is used instead. Lossy files are never turned into FLAC or ALAC.
- **Restore** puts an original back, for one song or the album. You can also download it.
- The library's **Backups** tab lists every original kept, by artist and album, with its size. Search it, or sort it by **Largest first**. Tick some to
  restore them, or tick the ones you no longer need and delete them to free the space. After deleting, the encoded files stay, but those originals can't be restored any more.
- A new file is made beside the original first, and only replaces it once that worked. Lidarr then rescans the folder.
- Opus and Ogg files lose embedded cover art. AAC files lose MusicBrainz tags, so Lidarr matches them by name and number.

## Video

### Before you start

- **Mount Sonarr's and Radarr's folders.** Read-only is enough. If the paths differ, see [folders](installation.md#folders).
- **Mount an output folder at `/video`,** writable by `PUID`/`PGID`. Nothing is queued without it.
  `/tv/Show/Season 1/Show - S01E01.mkv` becomes `/video/tv/tv/Show/Season 1/Show - S01E01.mp4`.

Sonarr and Radarr don't see the copies.

### Settings

| Setting | Default | What it does |
|---|---|---|
| Encode Sonarr episodes / Radarr movies | off | Allows encoding that app's files. |
| Preset | Fast 1080p30 | One of HandBrake's presets, for each app. |
| Encode new imports automatically | off | Queue files as Sonarr or Radarr imports them. Your existing library isn't queued. |
| Keep every audio track | on | Not only the first. |
| Keep subtitles | on | Never burned in. MP4 can't hold Blu-ray (PGS) subtitles: use an MKV preset for those. |
| Keep only if smaller | on | Discard a copy that is no smaller than its original. Encoding stops as soon as the copy gets that big. |
| File format | MKV | The format you want your Sonarr and Radarr files in, MKV or MP4. See [converting files](#converting-files). |
| Languages to keep | English | The audio and subtitles in these languages stay when you [remove the others](library.md#non-english-subtitles): `English, French`. |
| Keep the originals (days) | `0` | How long a file is kept as it was before a removal or conversion, so that you can restore it from the Jobs page's History. It takes its space until then, or until you delete it under Jobs → Reporting. |
| Remove audio from new imports | off | Remove the audio you don't keep as Sonarr or Radarr imports a file. Only from a file with audio in a language you keep, and not when only a dub would remain. |
| Also when only a dub would remain | off | Remove it also when the original language isn't one you keep, or isn't known. |
| Remove subtitles from new imports | off | The same for subtitles, in the file and beside it. |

### Using it

- Queue an episode, a season or a movie with its **Encode** button. What has a copy shows an **Encoded** badge, with
  buttons to download or delete it.
- **Encode as** on a movie's page makes extra versions with other presets, for example one for a phone.
- To encode a file again, delete its copy first.
- When Sonarr or Radarr replaces a file, you can encode it again, and the old copy is then deleted.
- **Leftover copies** in Settings finds copies whose original is gone, and deletes them. Copies of a media folder that
  isn't mounted are never counted.

HandBrake runs at low priority, and a file isn't started without at least its own size free in the output folder.

With a [graphics card](installation.md#graphics-card), HandBrake's NVENC or QSV presets appear in the list by themselves. They are
much faster than the others. An NVENC preset also reads the original on the graphics card, which helps most with 4K.

## Jobs at the same time

Settings → Encoding → Shared has a number for each kind of job. The kinds run side by side, so a long encode doesn't hold up a conversion.
More of them start as soon as you save; with fewer, the ones that run are finished first.

| Setting | Default | What it does |
|---|---|---|
| Music encodes | `1` | Files encoded at the same time, 1 to 14. Each uses about one CPU core. |
| Video encodes | `1` | Files encoded at the same time, 1 to 8. HandBrake uses every CPU core for one file, so more mostly helps with a graphics card preset. Each takes 1 to 5 GB of memory (4K the most) and about 10 threads per CPU core. Another one only starts while enough is free, with up to 1.5 GB kept for RnHuntarr itself, and the Encoder page says when one waits for that. If your container has a PIDs limit, raising it lets more run at once. If it has a memory limit, allow 2 GB plus what the encodes take. |
| Conversions | `1` | Files [converted](#converting-files) at the same time, 1 to 4. The disk is the limit: more can be slower on one hard drive. |
| Subtitle removals | `1` | Files that have [subtitles removed](library.md#non-english-subtitles) at the same time, 1 to 4. The disk is the limit here too. |
| Audio removals | `1` | The same for audio. A file that waits for both has them done one after the other. |

## Converting files

The **Non-MKV** tab of the Sonarr and Radarr libraries lists the files that aren't MKV, such as `.avi` and `.mp4`. Tick some, or all, and
choose **Convert to MKV**. They are jobs like any other on the [Jobs page](#the-jobs-page). To use MP4 instead, change **File format** in
Settings → Encoding → Shared; the tab is then called **Non-MP4**.

- Unlike an encode, a conversion **replaces the file in your library**. Set **Keep the originals (days)** first if you want to be able to restore them.
- The picture is copied as it is, so nothing gets worse and it takes minutes, not hours. The new file is checked before the original goes.
- MKV holds anything. MP4 plays on more devices, but sound such as DTS and TrueHD becomes AAC, and styled subtitles become plain. Files with
  picture subtitles (Blu-ray, DVD) or an old kind of video can't become MP4, and are left alone.
- Sonarr or Radarr is told, and keeps the quality it had for the file.
- It needs `/tv` and `/movies` mounted [read-write](installation.md#folders), and as much free space as the file is big.
- New imports aren't converted by themselves: they show up in the tab.

## The Jobs page

It lists encodes, [conversions](#converting-files) and [subtitle and audio removals](library.md#non-english-subtitles).

- **Queue:** progress and time left. Search it, or filter it by type and status; Cancel all then cancels only what matches. Pause, cancel one job or all, hold a file or drag it to another place. Tick several to hold, resume, move or cancel them together. Holding a running job stops
  it; it starts over when resumed. Music, video and removals run side by side.
- **Command:** fold out the exact command under a file's name, to see or copy it. A removal shows it once it has started.
- **History:** every finished job, with its size before and after. **Retry** queues a failed one again; **Retry all failed** does them all. Tick several to retry them, or restore their originals, together.
- **Media scan**, the line below the queue: RnHuntarr slowly reads every Sonarr and Radarr file in the background and remembers
  what is in it, so [media info](library.md#managing) opens at once. The first time takes hours for a big library; after that
  only new and changed files are read. Set the environment variable `MEDIA_SCAN_BACKGROUND=false` to turn it off.
- **Reporting:** what your jobs did, of all time or lately: space saved, tracks removed, sizes per kind of job, the biggest
  savings, and why jobs failed. Clearing History keeps the figures, except for failures. Encoded episodes and movies are copies
  beside the originals, so they don't count as space saved.
- **Background:** what RnHuntarr does by itself, such as checking your apps' health, syncing with Plex and scanning media files:
  when each last ran, whether it went well, and when it runs next. **Run now** starts one at once.
