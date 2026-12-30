# My Media and the video player

[← Back to the README](../../README.md)

**My Media** is a Plex-style place to pick something and play it in the browser, on a computer or phone. It needs `/tv` and
`/movies` [mounted](installation.md#folders); read-only is enough.

![My Media](../images/media.jpg)

## My Media

- **Home:** carry on where you left off, what aired in the last two weeks, what's coming in the next two, what's new, your list, and titles like those you watched.
- **Finished it elsewhere?** The tick on a card in Continue watching marks it as watched; a show moves on to its next episode.
- **Movies and Shows:** everything you've downloaded as posters, with search, sorting and filters for genre, watched or in progress, 4K, HDR, length, video format, and the language of the sound or subtitles.
- **Select** several movies or shows to mark them as watched, put them on My List or another list, or follow the shows, in one go.
- **Music:** every artist with something downloaded, and the albums you played last, play most, and got last.
- **Collections:** film series you have two or more films of, in order, and the films you don't have, to ask for. **Play** starts with the first one you haven't seen; **Put on a list** plays them one after the other.
- **Search** at the top finds movies, shows, artists, albums and songs.
- **Lists:** make your own beside My List, from **More** on a title's page. Share it with everyone, or with the people you choose; they can add to it too. A movie that isn't here yet can be on a list too.
- **Pick together**, on Movies and Shows: everybody says yes or no to the same titles on their own phone, and the first one you all like wins. Pick a genre or a length first if you like. **Invite** sends someone a message; others press **Join in** on My Media's Home, or use your link. **Watch together** then plays it on everybody's own device, in step.
- **My List** for later, and **History** for what you watched and when. Each time you watched something is there. Removing the only time also marks it as not watched. Saw it last week? **Watched on another day**, under **More** on a movie's page or beside an episode, puts it there. The calendar beside an entry changes its day.
- **Bring your history along:** **Import** on the History page takes the export of Trakt or Letterboxd (the zip as it came). It first shows what it found, then marks it as watched on the days you watched it.
  Your watchlist in it goes on My List, and you can ask for what isn't here.
- **Your moments:** press R while something plays (**More → Save this moment** on a phone) to keep that place with a note you can change later. They are on the title's page, and under History.
- **Search** offers what you searched for last. **Clear recent searches** forgets it.
- **Watch again** on a show's page starts it over from the first episode; the dates stay in your history. A movie just plays again.
- **Carry on here:** Home shows what your account plays on another device. Press it, and it goes on on this one from the same second. Music does the same.
- **Share**, under **More** on a title's page, sends its link; whoever opens it needs an account here.
- **Plan a night**, under **More** on a title's page: pick a day and time and invite others. They say whether they come, everyone gets a reminder ten minutes before, and **Watch together** plays it for all of you in step. **Change** moves it, tells everyone, and can invite more people. It is in the calendar too.
- **History** can show only movies or shows, or one month. **Clear history** can be undone right after.
- **Your viewing** (from History) adds up your hours, titles and genres by year. Click a month to see what you watched in it. Figures from before v0.2.291 are rough.
- **Your year** (from Your viewing, or Home in December and January) looks back at what you watched and heard, and makes a picture of it to share.
- **Play through a list:** **Play** on a list goes from one title to the next. **Order…** sets which comes first.
- **Shared lists and playlists:** once a day, in the evening, you get a message with what others added to yours. Turn it off with **Choose messages**.
- **Recommend** a title to someone else with an account, from **More** on its page, with a note.
  They can answer with **I like it** or **Watched it**. Artists and albums have **Recommend** too.
- **Watched together:** did someone watch with you on the same screen? Say so at the end of the video, in the history, or from **More** on the movie's page. They get a message and mark it as watched for themselves.
- **The bell** keeps the messages of the last 90 days, also when no device gets them. On the installed app's icon you see how many you haven't read (iPhone, iPad, Windows and Mac; Android shows a dot).
- **Thumbs** up or down on a movie or show steer the suggestions on Home.
  Tick **Show the others here what I gave a thumb up** under **Your thumbs** or on the Account page, and they see on a title's page that you liked it.
- **Lists that fill themselves:** **New list** → **Fill it by itself, by rules**, for example comedies under 100 minutes you haven't watched. Shared, everyone sees what fits for them.
- **Your own channel:** make a list of shows and movies, and under **Change** let it play **like a channel**: after every episode something else from it comes. Each show goes on where you are, or any episode comes by. **Play** on the list starts it, also on a TV.
- **Not for me**, under **More** on a title's page, keeps it out of your suggestions, Surprise me and Pick together. It stays in the library. **Your thumbs** lists them.
- **How long is left:** a show's page and Continue watching say how many episodes are to go and how long they take, and the show's page when you finish at your pace. Lists say how long all of it takes.
- **Requests:** people with a [user account](accounts.md) ask for a movie or show, the missing episodes of one, or with Lidarr an artist or album; you approve or decline. The page also suggests what is popular. They can add a note, and see a number beside My Media once it's ready or declined.
  The search also takes a link from IMDb or TMDB. With RnHuntarr added to an Android Home Screen, share the title from those apps straight to it (needs an HTTPS address).
  If something you asked for isn't here after a week, one message says whether it is still being looked for.
- **On a title's page:** the languages it has, who made it, the cast, a link to the trailer, and similar titles you have. For shows, the cast and trailer need a free
  [TMDB](https://www.themoviedb.org) API key (Settings → Discover). Click someone in the cast to see everything here with them.
- **A show's page** says when the next episode airs, and which ones aren't out yet. **Follow** sends a message to your device when a new episode is ready; that needs an https address.
- **Following**, on Movies and Shows, lists what you follow and when the next episode, album or movie is due.
- **A movie that isn't here yet** says when it comes out or how far its download is. **Tell me when it's here** sends one message once it is.
- Mark a movie, episode, season or whole show as watched.
- Download any movie, episode, album or song. Movies and episodes also [smaller, for a phone](#the-player).

## Plex

Already watching in Plex? **Plex**, under **Apps** in the side panel, copies what was watched there to RnHuntarr every 5 minutes, with the place in
what isn't finished.

1. Enter the server's URL and the token of the server's **owner**. In Plex Web, open a movie's **Get Info**, then **View XML**: the token is at the
   end of the address, after `X-Plex-Token=`. Treat it like a password.
2. Under **Accounts**, choose which RnHuntarr account gets each Plex account's plays: yours, and those of the friends and family you share with.
   Give them an [account](accounts.md) here first.

It can work both ways: tick **Also send plays to Plex** under an account, and what is watched here from then on is marked in Plex too. Earlier plays
aren't sent, and marking something as unwatched is never copied, in either direction.

While Plex is connected, its posters, artwork, episode pictures and descriptions are also used in the Sonarr and Radarr libraries, My Media and
search, for everyone. A change in Plex shows within about an hour. What Plex doesn't have, or can't give at the moment, comes from Sonarr and Radarr as
before, so a slow Plex doesn't hold up the pages.

After subtitles or audio were removed from files, Plex is asked to look at them again once the removals have been quiet for a minute, or each hour while
they go on. If it can't be reached, that's tried again for a day.

While someone plays something on Plex, Home shows who, what and on which device, for admins; it's also on the **Playing now** tab of the Plex page.
Click its heading on Home to fold it to small pictures and progress bars.
A title opens its page in the library, and the stop button ends what someone plays, with a message to them if you like. Plex may ask for Plex Pass for that.

If the sync fails, **Show details** under the error on the Accounts tab says which request failed and what was answered, and links to the Plex logs.
Every failure is written there. The token is left out, but the text has your server's address, so look it over before you share it.

Titles are matched by their TMDB and TVDB numbers, so libraries on Plex's old agents don't match. What isn't in Sonarr or Radarr is skipped and
named in the logs.

## Coming back to a show

When you go on with a show after two weeks or more, its page has **Where was I?**: the stories of the last episodes you watched, and nothing of what is ahead.

## Playing on a TV

Press **On a TV** on a movie's or show's page, the TV button on a card in Continue watching, or **Play on a TV** in the player, and pick your Chromecast, or a TV with Google Cast.
RnHuntarr tells the TV what to play, so it works from every browser and goes on when you close it. The TV you used last comes first.

A bar on every page is the remote: pause, seek, skip the intro, next episode, **Play here** to go on on your own screen, and Stop. Its subtitles button also has the sound and a
**sleep timer**, which stops the TV and keeps your place. With a screen time, the bar says when 5 minutes are left and has **Ask for more**. Another subtitle or sound makes the TV load the video again, from the same place.

The next episode, or the next title on the list you started, plays by itself, also with RnHuntarr closed. After three that nobody touched anything during, the TV asks
**Still watching?** and waits. Press play, on the TV's remote or in RnHuntarr, to go on. Turn off the next episode by itself in the player before you start, or choose "At the end of this one" in the sleep timer, if you want only one.

**The TV is playing something already?** The same menu also offers to play yours **after** it. The bar then says what comes next; press that to change the order or take something off. With a shared remote (below)
everybody can add to the line, and each title plays for whoever added it, from where they were. Next goes to what waits first. Stopping the TV forgets the line.

- **Your TV isn't in the list:** RnHuntarr in Docker usually can't see it by itself. An admin presses **Find devices** in the same menu, or under **Settings → General**, ticks
  the ones to use, and presses **Use these**. When none is found, enter the address of any device on your home network there. RnHuntarr follows a TV that gets another address later.
- **Speaker groups** aren't found this way. Enter their address and port under **Chromecast addresses**, or run RnHuntarr's container on the host's network.
- **"Nothing answered at …":** the TV is off, or RnHuntarr's computer can't reach it, such as from another network or behind a firewall.
- **"Can't reach RnHuntarr":** the TV gets the address you have RnHuntarr open at. If that only works on your computer, enter one your TV can use, such as
  `http://192.168.1.10:9705`, under **Address for TVs**. A Chromecast also refuses `https` with a certificate it doesn't know.
- **One remote for everyone:** an admin can choose **Who may use each TV** under **Settings → General → Video player** and tick **Share its remote**. Everybody then sees what plays on that TV
  and can pause, change or stop it. A title above someone's age limit isn't shown to them.
- **Not to disturb anyone:** in the same place, **Always ask first** makes RnHuntarr ask before anything starts on that TV. It can't see everything that is on, such as live TV or a game.
  **Leave it alone at set hours** keeps everyone, admins too, from starting anything there between two times. What plays already goes on.
- **AirPlay** is in the same menu in Safari. Get the video ready, then choose the TV, and keep the page open.

## Finding a scene

Type a line you remember in My Media's search, two words or more. **Said in** lists the movies and episodes where it is said; pick one to play it from there, here or on a TV.

An admin turns this on first: **Find scenes by what is said**, under **Settings → General → Video player**. RnHuntarr then reads the subtitles of every file once, in the background. A subtitle file
beside the video takes no time, but for one inside it the whole video is read, so a big library takes days. **Jobs** shows how far it is. It uses the languages you keep, and
can't search subtitles that are pictures, or videos without any.

## With a TV remote

Open RnHuntarr in the TV's browser. The arrows move between posters and buttons, OK picks, Back goes back. In the player, left and right seek, and up or down goes to
the buttons. It's on by itself on most TVs; elsewhere turn on **TV remote** on your Account page (or in Settings if nobody signs in).

## The player

- **Resumes** where you stopped, on any device you sign in on. The next episode starts by itself, and asks whether you're
  still watching when nobody has touched anything for a few episodes. After a film in a series it offers the next one you have;
  after any other, a few you haven't watched that are like it. You can give the film a thumb there too.
  After the last episode you have of a show, it says when a new one airs, and has **Follow**, a thumb and shows like it.
- **Skip intro**, **Skip recap** and **Next episode** at the credits, when the file has chapters with such names.
  **Always skip** does it by itself from then on, on this device.
- **Find intros and credits by their sound** (Settings → General → Video player, off by default) also finds them in episodes without such chapters, by comparing the episodes of a season.
  It reads the first minutes of each episode once, in the background; a big library takes hours or days.
- **Download** on a movie, episode or season can make a smaller MP4 for a phone or tablet, to watch without a connection. The server converts it first, which can take a while; you get a message when it's ready,
  and find it under **Downloads** in My Media for 3 days. There, **Save in RnHuntarr** keeps it on your device: it then plays in RnHuntarr without a connection, and where you stopped is passed on later. The next episode follows by itself if you saved it too.
  Keep RnHuntarr open while it saves. This needs an https address. **The original** saves the file as it is; a season's come as one zip file.
- **Keep the next ones here**, under **More** on a show's page, keeps the next few episodes on your phone. Watched ones make room for new ones. RnHuntarr has to be open to save them, at an https address.
- **Your thumbs**, from History, lists what you liked and what wasn't for you.
- **Audio track and subtitles,** from inside the file or beside it. Your languages are remembered, and a show's own if you pick another there.
- **Subtitles too early or too late?** Move them in the subtitles menu. RnHuntarr keeps the timing for that video, for everyone and on a TV too.
- **Share this moment** (or **Copy a link to this moment**, key `L`; under **More** on a phone) gives a link that opens the video right there, for someone with an account here.
- **No subtitles?** Choose **Find online** in the subtitles menu. It works like [missing subtitles](library.md#missing-subtitles), so it needs the same
  account and folder access. **Add a file** saves an SRT file of your own beside the video, for everyone.
- **Subtitles out of step?** Shift them at the bottom of the same menu. You can change their size, colour, background and height there too, for this device.
- **Two languages at once?** With a text subtitle on, **Also show** in the same menu adds a second one. Not for subtitles that are pictures, and not on a TV.
- **Chapters:** marks on the seek bar, and a list to jump from, when the file has them.
- **What did they say?** The speech bubble (or B) goes back 10 seconds and shows subtitles for just that bit.
- **Episodes** lists the whole show, so you can jump to any episode.
- **Sleep timer:** pauses in 15, 30 or 60 minutes, or at the end of the episode. In the last minute you can add 15 more.
- **Night mode:** quiet speech louder, loud scenes quieter. Not on iPhones and iPads.
- **Without a trace** (the hat and glasses at the top, or **More** on a phone): what plays in this browser stays out of your history and suggestions, for when a guest uses your account. A line on every page shows it is on; it goes off after 12 hours.
- **Fill the screen** with a wide film, by cutting off its edges.
- **Pictures on the seek bar** show where you're going. Turn them on in [Settings](settings.md) → General: they give the server a little work.
  **Make them for every video beforehand** has them ready at once. It reads each file whole, once, in the background: a big library takes days, and about 3 MB a film.
- **Watch together:** press the button at the top, then **Invite** someone, send the link, or let the others press **Watch along** on My Media's Home. Everyone needs an account here.
  The faces above the controls send a reaction that floats over everyone's picture.
  Pausing, seeking and the next episode then go for everyone, and players wait for one that has to load. Subtitles, sound and quality stay your own.
- **Play on a TV**, from the buttons at the top, or **More** on a phone: see [below](#playing-on-a-tv).
  If a video can't be sent, Chrome's own menu (**Cast**) can send the whole tab. Subtitles are drawn into the picture, which means converting; Chinese, Japanese, Korean and Thai ones don't show there.
- **Quality:** automatic, or converted to 1080p, 720p or 480p for a slow connection. Kept on this device.
  When the server can't keep up, **Play in lower quality** goes a size down for now.

| Key | Does |
|---|---|
| `Space` or `K` | Play / pause |
| `←` `→` | Back / forward 10 seconds (on a phone, double-tap the sides) |
| `↑` `↓` | Volume |
| `0`–`9` | Jump to that tenth of the video |
| `F` / `Z` | Full screen / fill the screen |
| `M` / `V` | Mute / night mode |
| `A` / `C` | Audio track / subtitles |
| `P` / `N` | Previous / next episode |
| `E` / `H` | Episodes / chapters |
| `T` / `W` | Sleep timer / watch together |
| `<` `>` | Speed |
| `I` | Picture in picture (Firefox has its own button) |
| `S` | Stop |

## Good to know

You don't need to set anything up for this. It explains why some files are heavier on your server than others.

**What gets converted**

| File | What happens |
|---|---|
| MP4, M4V or WebM the browser can play | Sent as it is |
| MKV with H.264 video, up to 4K | Picture kept, only the sound is converted. Light work |
| MKV with HEVC video | The same, in a browser that plays HEVC |
| HDR | Kept on a screen that shows it, else converted |
| Dolby Vision | Plays as the HDR10 picture most such files also have, or is converted |
| Everything else | Converted to H.264, up to 1080p in stereo |

If RnHuntarr has an [encoded copy](encoding.md#video) that plays as it is, it uses that when the original can't.

**Also converted:** choosing an audio track other than the file's default, a lower quality, or Blu-ray and DVD subtitles,
which are pictures and are drawn into the video.

**What it costs**

- **CPU:** converting is heavy, and 4K HDR the heaviest; a small NAS may not keep up. Encode such titles first with an MP4
  preset. At most 3 videos are converted at once.
- **CPU limits:** with a Docker limit (`cpus:`), a converted video can stutter while files are encoded. Pause them on the Jobs page, or raise the limit.
- **Graphics card:** one [passed to the container](installation.md#graphics-card) is used by itself. It does part of the work, so it helps less
  with 4K HDR.
- **Connection:** a 4K film in its original quality can need 80 Mbit/s.
- **Disk:** a converted video keeps about 3 minutes in the container's `/tmp`, some 200 MB, or up to about 1 GB for a
  Blu-ray copy whose picture is kept. It's deleted as you go.
- **Episode pictures** are made from a little of each file the first time you see them, which can wake a sleeping disk.
  They're kept in the config folder, some 30 KB each.
