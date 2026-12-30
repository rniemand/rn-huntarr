# Library

[← Back to the README](../../README.md)

Browse what's in Sonarr, Radarr and Lidarr, and fix gaps without leaving RnHuntarr. Open a library with the icon beside the
app's name in the side panel.

Pages open at once from RnHuntarr's own copy of what each app last said, then check for changes. If an app is down you still
see its last data, with a notice.

## Browsing

- Galleries of posters and covers, with sorting, filters and an A–Z bar. Show or hide what's unmonitored, or show only what
  has missing files.
- **Shows:** seasons and episodes with quality and size.
- **Movies:** filter by age rating and file size, mark favourites, or switch to a table.
- **Artists:** albums and songs with quality and bitrate, your ratings, and the library in numbers.

Each library also has tabs:

| Tab | In | Shows |
|---|---|---|
| Monitored | all | Everything monitored in one table, to search, sort or unmonitor. In Lidarr you can tick several albums and search for them all. |
| Recently added | Lidarr | Newest albums first. |
| Missing | Lidarr | Missing albums. |
| Missing Subs | Sonarr, Radarr | See [missing subtitles](#missing-subtitles). |
| Non-EN Subs | Sonarr, Radarr | See [non-English subtitles](#non-english-subtitles). |
| Non-EN Audio | Sonarr, Radarr | See [non-English audio](#non-english-audio). |
| Non-MKV | Sonarr, Radarr | Files in another format than the one you want, to [convert](encoding.md#converting-files). |
| Encoded | Sonarr, Radarr | Your [encoded copies](encoding.md#video), to download or delete. In Sonarr, search them, sort them by **Largest first**, and tick several to delete at once. |
| Encode candidates | Lidarr | With music encoding on: music that isn't in your chosen [format](encoding.md#music) yet. |
| Backups | Lidarr | The [originals kept](encoding.md#music) of encoded music, to delete. |

## Managing

From a show, season, episode, movie, artist or album you can:

- turn **monitoring** on or off (a show's page has a bookmark under each season, an artist's under each album);
- **search**, and let the app grab the best release (a show or artist has **Search missing**, for every episode or album it lacks);
- **pick a release** yourself from a list you can sort and filter;
- change the **quality profile** of a show, movie or artist;
- **delete** files, or a whole show or movie (with a confirmation);
- **download** a file to your computer;
- see a video file's **media info**: resolution, codecs, HDR, bit rate, and every audio and subtitle track (the ⓘ button, for encoded copies too);
- open it in the app itself.

To change several at once, press **Select** beside the count at the top of a Sonarr, Radarr or Lidarr library. Click the posters you
want (hold Shift to take a whole run, or use **Select all**), then choose **Monitor**, **Unmonitor** or **Change quality**. Filter first
to get, say, only the shows that have ended. Press **Done** to go back to opening them.

On a show's page, click its name at the top to jump to another show: type part of the name and press Enter.

## Clean up

**Clean up** in the side panel helps when a disk fills up. It lists movies and shows you may not need any more, largest first:

| Tab | Shows |
|---|---|
| Watched | Everyone who started it finished it. |
| Stopped partway | Someone began it and never finished. |
| Never played | Nobody has played it in RnHuntarr, or in Plex with an account that is synced. |
| Leaving soon | What is deleted on a day you set. |
| Kept | What you or someone else chose to keep. |

It only knows what's played or marked as watched in RnHuntarr, and in Plex by the [accounts you sync](video.md#plex), not in other players.

**Older than** hides what was played or added recently. Tick what can go and press **Delete**: after you confirm, it's removed from
Sonarr or Radarr with its files. **Keep** stops a title from being suggested. Favourite movies, and anything on someone's My List,
aren't suggested at all.

**Leaving soon…** deletes on a later day instead, from a week to 60 days ahead. Until then the title is in a **Leaving soon** row on My Media's Home, where
anyone can press **Keep it**. Three days before, who is partway through it or follows it gets a message, if they [turned those on](accounts.md). It also stays if somebody plays it, puts it on My List or makes it a favourite. On the day itself nobody is asked again, and the files are gone for good.

**Clean up by itself…** does this by a rule. It picks what everyone finished at least 90 days ago, gives it 14 days under **Leaving soon**, and then deletes it.
Unless you change that, it only does so on disks that are [low on space](settings.md#general), and only as much as makes room. Shows that still get new
episodes are never picked. It's off until you turn it on, and shows first what it would pick. **Don't delete** on one of its titles keeps it for good.

## Release calendars

**Calendar**, under **Apps** in the side panel, shows what's coming out, and what you already have, month by month from Sonarr, Radarr and Lidarr
together. Tick **Shows**, **Movies** or **Music** to choose what you see. Click anything to open its page. With several instances of an app, each entry names its own.

In My Media, people with a user account have a calendar too. **Only mine** there shows just what they follow, asked for or have on My List.

A key above the month says what the colours mean. Each library also has a calendar of its own.

**In your own calendar:** the calendar button at the top makes a private link that Google Calendar, Apple Calendar or Outlook can follow. Anyone with
the link can see the releases, so you can replace it or turn it off there. Google Calendar and Outlook on the web read it from the internet, so
RnHuntarr has to be [reachable from there](installation.md#reverse-proxy). The calendar in My Media has the same button for everyone: that link has only what they follow, asked for or have on My List.

## Discover and add

On **Home**, the Discover tab of each app suggests things you don't have yet:

| App | Suggestions from |
|---|---|
| Radarr | Radarr's own lists, plus what's trending and popular |
| Sonarr | [TMDB](https://www.themoviedb.org), based on the shows you added last. Needs a free API key (Settings → Discover) |
| Lidarr | [ListenBrainz](https://listenbrainz.org), based on the artists you added last. No key |

Add one with a quality profile and folder, or ignore it for good. The **Search** tab beside it finds any show, movie or artist by name
and adds it.

For a show, the **Download** menu says how much to get: all seasons, season 1 only, the pilot only, the latest season and new ones,
new episodes only, or nothing yet. With season 1 or the pilot only, seasons announced later aren't downloaded either.

## Movie collections

The **Collections** tab of a Radarr library shows the film series your movies belong to, and which films you're missing. Add one with the
quality profile and folder chosen at the top, **Ignore** it for good, or use **Add all missing**. Films that aren't out yet don't count as
missing.

Tick **Add new films automatically** and Radarr adds what's missing, and later films once they're out, by itself. It uses the
quality profile and folder that Radarr has for that collection.

## Missing subtitles

The **Missing Subs** tab of Sonarr and Radarr lists files without subtitles in your language, inside the file or beside it.
Fetch them one by one, tick a few, or do all at once. The list comes from the
[media scan](encoding.md#the-jobs-page), so it's quick once that has been through your library; until then the first look can take a while.
Subtitles that another program saved show up within a day, or at once with Reload.

- **TV** subtitles come from [Gestdown](https://www.gestdown.info) (free, no key).
- **Movies**, and TV that Gestdown doesn't have, come from [OpenSubtitles.com](https://www.opensubtitles.com). You need a
  free account and API key (Settings → Subtitles), and downloads per day are limited.

They're saved beside the video as `Name.en.srt`, where Plex, VLC and others find them. So `/tv` and `/movies` must be mounted
[read-write](installation.md#folders).

With [Plex](video.md#plex) connected, RnHuntarr also asks it to refresh that movie or episode, so the subtitle shows up there. Plex must see the same
file, and **Local Media Assets** must be on for the library if it uses an older agent.

## Non-English subtitles

The **Non-EN Subs** tab of Sonarr and Radarr lists files with subtitles in other languages than English. To keep more languages, or others, change **Languages to keep** in Settings → Encoding → Shared; that goes for both tabs. The bin beside a file removes those,
inside the video and beside it, after asking. The English ones and any without a language stay, and the picture and sound aren't touched.

- It can't be undone, unless you set **Keep the originals (days)** in the same settings before. A removed file can then be restored from Jobs → History for
  that long, and frees its space after that. The originals are hidden files beside the video. The new file is checked before it replaces the old one.
- It works for `.mkv` and `.mp4`, needs `/tv` and `/movies` mounted [read-write](installation.md#folders), and as much free space as the file is big.
- A big file takes a few minutes. Tick several to do them at once; they're done one after another, also when you leave the page. **Subtitle removals** and **Audio removals** in Settings → Encoding → Shared let up to 4 of each run together. The
  [Jobs page](encoding.md#the-jobs-page) shows them, and can pause, hold or cancel them.

## Non-English audio

The **Non-EN Audio** tab works the same way for audio tracks. It only lists files that have English audio as well as another language, so
anime that is only in Japanese isn't there. Audio without a language stays, and so do the subtitles.

Every audio track is shown: English with a green ✓, what would be deleted with a red ✕. **English audio** says **In the file** when RnHuntarr found the
English track itself. Until the [media scan](encoding.md#the-jobs-page) has read a file, it says that Sonarr or Radarr says so; RnHuntarr then looks in the file
first, and deletes nothing when there's no English.

**Frees** is about how much space a file gives back; sort by it to start with the largest. Before you tick many files, filter by **Found in the file**: *Select all*
then takes only files whose English was found.

If the English is a dub, the original sound is what goes. The original language is marked, such a file says **Dub only**, and the filter **Original stays** leaves
them out. A file whose only English audio is a commentary is left alone.
