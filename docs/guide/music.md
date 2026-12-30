# Music player

[← Back to the README](../../README.md)

Play your Lidarr music in the browser, on a computer or phone. It needs your [music folder mounted](installation.md#folders) at the path Lidarr
uses; read-only is enough.

![An album playing](../images/music.png)

The player stays with you on every page, and keeps its queue and place across reloads. If RnHuntarr is away for a moment, the music carries on once it's back. It works with media keys, a phone's
lock screen and, in Chrome and Edge, as a small window that floats above other programs.

## Finding something to play

- **Play, shuffle or queue** an album, an artist, a playlist or your liked songs.
- **Shuffle** a number of random songs from the whole library.
- **Pick songs** by genre, artist or maximum length.
- **Continuous play** keeps adding random songs, so the music never runs out. The button beside My Songs starts it.
- **Made for you** on the Music page has mixes from what you play, like and rate. A click plays one, with other songs each time.
- **All albums** on the Music page: sort them by name, artist, age or how often you play them, or pick a genre.
- **Your listening** (from the Music page) shows what you play most by year. **Play** starts those songs, **Save as playlist** keeps them. **Day by day** lists the songs of each day, to play or keep.
- **An artist's page** shows the songs of theirs you play most, and similar artists you have. **Not here yet** has their albums you can ask for.
- **Radio** goes on from the current song with more by the same artist or in the same genre. **Start a radio…** in a song's ⋮ menu begins with that song, and **Radio** on an artist's page with the artist.
- **Skip an artist or album** so shuffle and continuous play leave it out.

## My Songs

- **Liked** and **disliked** songs, **top rated** (one to five stars) and **recently played**.
- **Playlists:** create, rename, reorder by dragging, and add songs by searching. Tick several songs to act on them together.
- **Playlists that fill themselves:** give rules, such as rock you rated 4 and up and haven't played for a month, and the songs are picked each time you open it.
- **Share** a playlist with everyone, or with the people you choose. They can play it and change its songs. Only you can rename or delete it.
- **Cover** gives a playlist the picture of one of its albums. Otherwise it shows the first four.
- Save the current queue as a playlist.
- **Export** a playlist as an M3U file for another music player, or bring one along: **New playlist → Import a file**. It finds the songs you have and lists the ones you don't.

These are your own: every [account](accounts.md) has its own likes, ratings and playlists, apart from those that are shared.

## Without a connection

**Save on this device** on an album, a playlist, your liked songs or in a song's menu keeps the songs in this browser. **My Songs → On this device** lists
them. When RnHuntarr can't be reached, open it as always: you get those songs and the player. This needs an HTTPS address, and
the device's own free space. On an iPhone or iPad, add RnHuntarr to the Home Screen first, or Safari may remove the songs after a week without use.

- A playlist, or your liked songs, stays up to date there: what is added or removed later follows when RnHuntarr opens. Not by itself on mobile data (iPhones don't tell); **Check now** does it at once.
- What you play without a connection is counted once RnHuntarr is back.

## Less data

**Music quality…** in the player's ⋮ menu (also under **On this device**) has **Smaller**: about a fifth of a FLAC, for this device only. It also holds for songs you save there
from then on. On Android you can choose it for mobile data alone. The first time a song is played smaller it takes a few seconds to start; the server keeps up to 2 GB of them in its config folder.

## Lyrics

Lyrics scroll along with the song, and a phone's screen stays on meanwhile (over https). They come from [LRCLIB](https://lrclib.net) (free, no key) and are kept in RnHuntarr. Click a line to jump to
it. Wrong ones? Search for others, or edit them on the album's page.

Songs without lyrics are looked up when you play them, and slowly in the background: one every 30 seconds, to go easy on LRCLIB,
so a large library takes days the first time. **Jobs → Background** shows how far it is. This sends your songs' titles, artists,
albums and lengths to LRCLIB; set the environment variable `LYRICS_BACKGROUND=false` to look them up only when you play them.

## Player extras

- Sleep timer: the music fades out at the end (on iPhones and iPads it just stops), and in the last minute you can add 15 more.
- **Listen together**, from the player's ⋮ menu: others with an account hear your queue on their own devices, in step, and can add songs. Invite them, send the link, or they join from **My Media → Music**. Not on a TV or speaker.
- **Let guests add songs** (in the ⋮ menu), for a party: guests scan a code with their phone, search your music and add songs. They need no account and reach nothing else. Keep the page with the player open. It ends after 12 hours, or when you press **Stop**. Away from your own network it only works with a **Public URL**.
- Playback speed, repeat, and dragging the queue into order.
- **Even volume** (in the ⋮ menu) turns loud songs down, so all sound about as loud. A song you play for the first time may need a moment to be measured. Not on iPhones and iPads.
- **Crossfade** (in the ⋮ menu) lets songs overlap by 3, 6 or 10 seconds, except songs of one album in a row. Not on iPhones and iPads.
- **Songs of one album** run on into each other without a pause. Not on iPhones and iPads.
- **Bass and treble** (in the ⋮ menu): turn up bass, voices or treble, or pick a preset, for the device you are on. Not on iPhones and iPads, nor on a TV or speaker. Some phones may stop the music when locked while this is on.
- **Carry on here:** Music and My Songs show what plays on your other device, and take over its queue from the same second.
- **ListenBrainz:** paste your user token on the Account page, and the songs you play are sent to your ListenBrainz account.
- **Without a trace** (in the ⋮ menu) keeps an evening of music out of your history and suggestions.
- **On another device,** the queue goes on where you left it, also in a page that was open already: pause here, look there.
- **Play on a TV or speaker** (in the ⋮ menu): pick a Chromecast, and the queue plays there, also after you close RnHuntarr. The player is its remote. How to add one that isn't found is under [Playing on a TV](video.md#playing-on-a-tv). In Safari there is AirPlay too; keep RnHuntarr open for that.
- **Wake up to music** (in the ⋮ menu and under My Songs): a playlist, an album or your liked songs starts on a Chromecast at a time you set, quietly, and gets louder. Press **Try it now** once to hear that it works. A day off? **Skip the next one**, and it goes on by itself after that. Don't rely on it alone when you can't be late: it needs RnHuntarr, your network and the speaker.
- Clearing or replacing the queue can be undone.
- Download a song or a whole album.
- On a phone, swipe the player left or right to change songs.

| Key | Does |
|---|---|
| `Space` or `K` | Play / pause |
| `←` `→` | Back / forward 5 seconds |
| `P` `N` | Previous / next song |
| `M` | Mute |
| `L` | Like / unlike |
| `R` | Repeat: off, the queue, this song |
| `S` | Shuffle what's next |
| `?` | All shortcuts |
