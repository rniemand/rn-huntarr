// UPD-03: what people can do since a release, in their words, the newest first. Add a line for what someone would notice, not for fixes.
export interface News { version: string; date: string; title: string; text: string; link?: [path: string, text: string]; admin?: true }

export const all: News[] = [
  { version: '0.2.335', date: '2026-12-30', title: 'Backed up before updates', text: 'RnHuntarr saves a backup before an update changes its data, so you can go back.', link: ['/settings', 'Settings'], admin: true },
  { version: '0.2.335', date: '2026-12-30', title: 'Encoding makes way for videos', text: 'New encodes wait while someone watches. You can turn that off under Encoding.', link: ['/settings#encoding_hold_watching', 'Settings'], admin: true },
  { version: '0.2.335', date: '2026-12-30', title: 'Encode at night', text: 'Schedules can pause encoding and resume it.', link: ['/scheduling', 'Scheduling'], admin: true },
  { version: '0.2.335', date: '2026-12-30', title: 'No room, no hunting', text: 'An app stops searching while all its disks are nearly full, and goes on once there is room.', link: ['/settings#disk_space_low_gb', 'Settings'], admin: true },
  { version: '0.2.334', date: '2026-12-30', title: 'Smooth videos while downloading', text: 'Choose While watching on SABnzbd’s Download speed card, and it slows down while anyone watches.', link: ['/', 'Home'], admin: true },
  { version: '0.2.334', date: '2026-12-30', title: 'Full speed at night', text: 'Schedules can limit SABnzbd’s speed, and lift the limit again.', link: ['/scheduling', 'Scheduling'], admin: true },
  { version: '0.2.334', date: '2026-12-30', title: 'Backups in one click', text: 'Home tells you when RnHuntarr isn’t backed up, and can do it every night.', link: ['/', 'Home'], admin: true },
  { version: '0.2.334', date: '2026-12-30', title: 'Restore with MariaDB', text: 'Put a backup back right from the Settings page.', link: ['/settings', 'Settings'], admin: true },
  { version: '0.2.333', date: '2026-12-30', title: 'Your plays on ListenBrainz', text: 'Connect your account, and the songs you play here show up there.', link: ['/user', 'Account'] },
  { version: '0.2.333', date: '2026-12-30', title: 'Never lose your place', text: 'If RnHuntarr goes away while you watch, your place is saved once it is back.' },
  { version: '0.2.333', date: '2026-12-30', title: 'Ask for it in 4K', text: 'With more than one Radarr or Sonarr, choose which one to ask.', link: ['/media/requests', 'Requests'] },
  { version: '0.2.333', date: '2026-12-30', title: 'Pause for a few hours', text: 'Hunting goes on by itself afterwards.', link: ['/', 'Home'], admin: true },
  { version: '0.2.333', date: '2026-12-30', title: 'Slow down SABnzbd', text: 'Set a speed limit on its Download speed card.', link: ['/', 'Home'], admin: true },
  { version: '0.2.332', date: '2026-12-30', title: 'Backups with MariaDB', text: 'Download one, or have them made on a schedule.', link: ['/scheduling', 'Scheduling'], admin: true },
  { version: '0.2.332', date: '2026-12-30', title: 'Run it now', text: 'Start a media scan, Plex sync or another job yourself, on the Background tab of Jobs.', link: ['/jobs', 'Jobs'], admin: true },
  { version: '0.2.330', date: '2026-12-28', title: 'What did I play last week?', text: 'See your songs day by day, and play a day again or keep it as a playlist.', link: ['/media/listening/days', 'What you played'] },
  { version: '0.2.330', date: '2026-12-28', title: 'Wake up to an album', text: 'Pick one in place of a playlist.', link: ['/media/wake-up', 'Wake up to music'] },
  { version: '0.2.330', date: '2026-12-28', title: 'Find it in your history', text: 'Show only movies or shows, or one month. Cleared it by mistake? Press Undo.', link: ['/media/history', 'History'] },
  { version: '0.2.330', date: '2026-12-28', title: 'When did I watch this episode?', text: 'A show’s page says on which day, and how often.' },
  { version: '0.2.330', date: '2026-12-28', title: 'Follow several shows at once', text: 'Press Select on Shows, tick them, and choose Follow under More.', link: ['/media/shows', 'Shows'] },
  { version: '0.2.329', date: '2026-12-28', title: 'What’s next', text: 'Following says when the next episode, album or movie is due, and can sort by it.', link: ['/media/following', 'Following'] },
  { version: '0.2.329', date: '2026-12-28', title: 'Something wrong with a song?', text: 'Report it from its ⋮ menu, or a whole album on its page.' },
  { version: '0.2.329', date: '2026-12-28', title: 'Play a whole film series', text: 'Start with the first one you haven’t seen, or put them all on a list.', link: ['/media/collections', 'Collections'] },
  { version: '0.2.329', date: '2026-12-28', title: 'Sleep in once', text: 'Skip the next wake-up. After that it carries on by itself.', link: ['/media/wake-up', 'Wake up to music'] },
  { version: '0.2.329', date: '2026-12-28', title: 'Wrong day in your history?', text: 'The calendar beside an entry moves it. An episode can be marked as watched on another day, too.', link: ['/media/history', 'History'] },
  { version: '0.2.329', date: '2026-12-28', title: 'Movie nights you’ve had', text: 'See who said they’d come, and plan another with the same people.', link: ['/media/nights', 'Movie nights'] },
  { version: '0.2.328', date: '2026-12-28', title: 'All your albums', text: 'On one page, by name, artist, age or how often you play them.', link: ['/media/albums', 'Albums'] },
  { version: '0.2.328', date: '2026-12-28', title: 'Play your most played', text: 'Your listening can play the songs you played most in a year, or make a playlist of them.', link: ['/media/listening', 'Your listening'] },
  { version: '0.2.328', date: '2026-12-28', title: 'Watched it last week?', text: 'Under More on a movie’s page you can say on which day.' },
  { version: '0.2.328', date: '2026-12-28', title: 'One more for movie night', text: 'Change can invite more people. Picked something together? Plan a night for it right there.', link: ['/media/nights', 'Movie nights'] },
  { version: '0.2.328', date: '2026-12-28', title: 'Find that moment', text: 'Search your saved moments, and change their notes.', link: ['/media/moments', 'Your moments'] },
  { version: '0.2.327', date: '2026-12-28', title: 'Move a movie night', text: 'Change sets another time or note. Everyone you invited hears of it, and who couldn’t come is asked again.', link: ['/media/nights', 'Movie nights'] },
  { version: '0.2.327', date: '2026-12-28', title: 'Radio from anywhere', text: 'Start one from a song’s ⋮ menu, or from an artist’s page.' },
  { version: '0.2.327', date: '2026-12-28', title: 'Albums that aren’t here', text: 'An artist’s page shows them under Not here yet, and you can ask for one.' },
  { version: '0.2.327', date: '2026-12-28', title: 'Fill a list in one go', text: 'Press Select, tick movies or shows, and put them all on one of your lists.', link: ['/media/movies', 'Movies'] },
  { version: '0.2.327', date: '2026-12-28', title: 'Wake up to your liked songs', text: 'Pick them in place of a playlist.', link: ['/media/wake-up', 'Wake up to music'] },
  { version: '0.2.326', date: '2026-12-28', title: 'What after the last episode?', text: 'When you finish a show, the player says when it goes on, asks if you liked it, and has a few like it.' },
  { version: '0.2.326', date: '2026-12-28', title: 'Not found? Ask for it', text: 'When the search at the top finds nothing, you can ask for it right there. It finds your lists by name too.' },
  { version: '0.2.326', date: '2026-12-28', title: 'Changed your mind?', text: 'A request you declined has Approve anyway, for everyone who asked.', link: ['/media/requests', 'Requests'], admin: true },
  { version: '0.2.325', date: '2026-12-28', title: 'Guests add songs', text: 'For a party: under Let guests add songs in the player’s ⋮ menu, guests scan a code and add songs from their phone. No account needed.' },
  { version: '0.2.325', date: '2026-12-28', title: 'Wake up to music', text: 'Pick a playlist, a time and a speaker. It starts quietly and gets louder.', link: ['/media/wake-up', 'Wake up to music'] },
  { version: '0.2.325', date: '2026-12-28', title: 'Your own channel', text: 'Let a list play like a channel: after every episode another show or movie from it.', link: ['/media/list', 'Lists'] },
  { version: '0.2.325', date: '2026-12-28', title: 'A PIN for your account', text: 'On a shared TV or tablet, nobody switches to your account without it.', link: ['/user', 'Account'] },
  { version: '0.2.325', date: '2026-12-28', title: 'Back into the story', text: 'After a day or longer, a video goes back 15 seconds instead of 5.' },
  { version: '0.2.324', date: '2026-12-28', title: 'Plan a movie night', text: 'Under More on a title’s page, pick a day and time and invite others. Everyone gets a reminder, and it plays for all of you in step.', link: ['/media/nights', 'Movie nights'] },
  { version: '0.2.324', date: '2026-12-28', title: 'Carry on here', text: 'Started something on another device? My Media’s Home shows it, and moves it here at the same second. Music too.', link: ['/media', 'My Media'] },
  { version: '0.2.324', date: '2026-12-28', title: 'Not for me', text: 'Under More on a title’s page: it is never suggested to you again. Find them under Your thumbs.', link: ['/media/thumbs', 'Your thumbs'] },
  { version: '0.2.324', date: '2026-12-28', title: 'Without a trace', text: 'A guest on your account? Turn this on, and what plays in this browser stays out of your history and suggestions.', link: ['/user', 'Account'] },
  { version: '0.2.324', date: '2026-12-28', title: 'How long is left', text: 'Shows and lists say how many hours are to go, and a show’s page when you finish at your pace.' },
  { version: '0.2.324', date: '2026-12-28', title: 'Bass and treble', text: 'Set the sound of your music for the device you are on, in the player’s ⋮ menu. Not on iPhones and iPads.' },
  { version: '0.2.324', date: '2026-12-28', title: 'Take your data with you', text: 'Your history, thumbs, lists and playlists in one file, to keep or to read in elsewhere.', link: ['/user', 'Account'] },
  { version: '0.2.323', date: '2026-12-28', title: 'Your year', text: 'What you watched and heard this year, with your favourites, and a picture of it to share.', link: ['/media/year', 'Look back'] },
  { version: '0.2.323', date: '2026-12-28', title: 'Lists that fill themselves', text: 'Say what you like, such as short comedies you haven’t watched, and the list keeps itself up to date.', link: ['/media/list', 'Lists'] },
  { version: '0.2.323', date: '2026-12-28', title: 'React while watching together', text: 'Tap a face above the controls and it floats over everyone’s picture.' },
  { version: '0.2.323', date: '2026-12-28', title: 'Who liked it?', text: 'A title’s page shows who else here liked it. Choose on the Account page whether others see your thumbs.', link: ['/user', 'Account'] },
  { version: '0.2.323', date: '2026-12-28', title: 'Your watchlist comes along', text: 'Import on the History page also puts your Trakt or Letterboxd watchlist on My List, and lets you ask for what isn’t here.', link: ['/media/history', 'History'] },
  { version: '0.2.323', date: '2026-12-28', title: 'Albums without gaps', text: 'Songs of one album now run on into each other. Not on iPhones and iPads.' },
  { version: '0.2.322', date: '2026-12-28', title: 'Listen together', text: 'Hear the same music as others, in step, each on your own device. Everyone can add songs. It is in the player’s ⋮ menu.', link: ['/media/listen', 'Listen together'] },
  { version: '0.2.322', date: '2026-12-28', title: 'Bring your history along', text: 'Import on the History page takes your export from Trakt or Letterboxd and marks what you watched as watched.', link: ['/media/history', 'Watch history'] },
  { version: '0.2.322', date: '2026-12-28', title: 'Save a moment', text: 'Press R in the player, or More on a phone, to keep that place with a note. Find it again on the title’s page or under History.', link: ['/media/moments', 'Your moments'] },
  { version: '0.2.322', date: '2026-12-28', title: 'Share with whom you like', text: 'Lists and playlists can be shared with just the people you choose.', link: ['/media/list', 'Lists'] },
  { version: '0.2.322', date: '2026-12-28', title: 'Pick your colour and picture', text: 'They show beside your name everywhere, so others see at a glance who it is.', link: ['/user', 'Account'] },
  { version: '0.2.322', date: '2026-12-28', title: 'Larger text', text: 'Choose Large or Larger on the Account page, for the device you are on.', link: ['/user', 'Account'] },
  { version: '0.2.322', date: '2026-12-28', title: 'Playlists have covers', text: 'Made from their albums, or pick one yourself with Cover.', link: ['/queues', 'My Songs'] },
  { version: '0.2.322', date: '2026-12-28', title: 'Search again', text: 'My Media’s search box offers what you searched for last.' },
  { version: '0.2.321', date: '2026-12-28', title: 'Watched it together?', text: 'Say who watched with you, at the end of a video or in your history. They get a message and mark it as watched for themselves.', link: ['/media/history', 'Watch history'] },
  { version: '0.2.321', date: '2026-12-28', title: 'Tell them what you thought', text: 'When someone recommends something, answer with I like it or Watched it. And you can recommend artists and albums now.', link: ['/media/messages', 'Messages'] },
  { version: '0.2.321', date: '2026-12-28', title: 'Your calendar on your phone', text: 'The calendar button on My Media’s calendar makes a link of your own for your calendar app, with just what you follow, asked for or have on My List.', link: ['/media/calendar', 'Calendar'] },
  { version: '0.2.321', date: '2026-12-28', title: 'Someone forgot their password?', text: 'Under Reset password, make a link and send it. They choose a new password themselves.', link: ['/users', 'Users'], admin: true },
  { version: '0.2.321', date: '2026-12-28', title: 'New sign-ins', text: 'You get a message when your account is used in a browser for the first time.', link: ['/user?tab=devices', 'Your devices'] },
  { version: '0.2.321', date: '2026-12-28', title: 'What others added', text: 'Once a day, a message says what others put on a list or playlist you share.' },
  { version: '0.2.321', date: '2026-12-28', title: 'Falling asleep to music', text: 'The sleep timer now fades the music out, and offers 15 more minutes before it does.' },
  { version: '0.2.320', date: '2026-12-28', title: 'Sign in on a TV', text: 'Choose Sign in with a phone on the TV, scan its code with your phone, and you are in. No typing with the remote.', link: ['/tv', 'Enter a code'] },
  { version: '0.2.320', date: '2026-12-28', title: 'Weekends are different', text: 'Screen time can have other minutes for Saturday and Sunday, and a later bedtime on Friday and Saturday night.', link: ['/users', 'Users'], admin: true },
  { version: '0.2.320', date: '2026-12-28', title: 'What your child watched', text: 'History beside an account with an age limit or screen time shows what it watched. Its own history page says that you can see it.', link: ['/users', 'Users'], admin: true },
  { version: '0.2.320', date: '2026-12-28', title: 'Finished it elsewhere?', text: 'The tick on a card in Continue watching marks it as watched.', link: ['/media', 'My Media'] },
  { version: '0.2.320', date: '2026-12-28', title: 'Two languages at once', text: 'Also show, in the player’s subtitles menu, adds a second language to your subtitles.' },
  { version: '0.2.320', date: '2026-12-28', title: 'Still waiting?', text: 'If something you asked for isn’t here after a week, a message says whether it is still being looked for.' },
  { version: '0.2.319', date: '2026-12-28', title: 'Invite someone', text: 'Pick together and Watch together now have Invite: whoever you choose gets a message that lets them join in.', link: ['/media/pick', 'Pick together'] },
  { version: '0.2.319', date: '2026-12-28', title: 'What are you in the mood for?', text: 'Pick together can stick to one genre, or to what is short enough for tonight.', link: ['/media/pick', 'Try it'] },
  { version: '0.2.319', date: '2026-12-28', title: 'Give time from the message', text: 'When a child asks for more screen time, give 15 or 30 minutes right from the message on your phone. They can now ask five minutes before the end, too.', admin: true },
  { version: '0.2.319', date: '2026-12-28', title: 'Sing along', text: 'The screen stays on while the lyrics are open.' },
  { version: '0.2.318', date: '2026-12-28', title: 'Pick together, watch together', text: 'When you all like the same title, Watch together starts it on everyone’s own device, in step.', link: ['/media/pick', 'Try it'] },
  { version: '0.2.318', date: '2026-12-28', title: 'Ask for more screen time', text: 'When a child’s time is over, they can ask for more. You get a message, and give 15, 30 or 60 minutes for that day under Users.', link: ['/users', 'Users'], admin: true },
  { version: '0.2.318', date: '2026-12-28', title: 'Your own calendar', text: 'Tick Only mine on My Media’s calendar to see just what you follow, asked for or have on My List.', link: ['/media/calendar', 'Calendar'] },
  { version: '0.2.318', date: '2026-12-28', title: 'On and on without a connection', text: 'The next episode on your device now follows by itself.' },
  { version: '0.2.318', date: '2026-12-28', title: 'Not asleep yet?', text: 'The sleep timer says when a minute is left, and gives you 15 more if you like.' },
  { version: '0.2.317', date: '2026-12-25', title: 'Play after this', text: 'Is the TV busy? Play on a TV now also offers to put your movie or episode after what plays there. Everyone with that TV’s remote can add to the line and change it.' },
  { version: '0.2.317', date: '2026-12-25', title: 'Where was I?', text: 'Come back to a show after two weeks or more, and its page tells what happened in the last episodes you watched.' },
  { version: '0.2.316', date: '2026-12-24', title: 'Subtitle timing stays', text: 'Move subtitles that are early or late once, and they are right from then on, for everyone and on the TV.' },
  { version: '0.2.316', date: '2026-12-24', title: 'Share a moment', text: 'Press L in the player, or More on a phone, for a link that opens the video at that very place.' },
  { version: '0.2.316', date: '2026-12-24', title: 'Leave a TV alone', text: 'Have RnHuntarr always ask before it starts something on a TV, or set hours in which nothing can start there.', link: ['/settings#cast_devices', 'Settings → Video player'], admin: true },
  { version: '0.2.315', date: '2026-12-24', title: 'Find a scene by what was said', text: 'Type a line you remember in My Media’s search, two words or more, and play from right there.', link: ['/media', 'Try it'] },
  { version: '0.2.315', date: '2026-12-24', title: 'A full remote for the TV', text: 'The bar for what plays on a TV has subtitles, sound, Skip intro and a sleep timer, and the next episode starts by itself.' },
  { version: '0.2.315', date: '2026-12-24', title: 'One remote for everyone', text: 'Share a TV’s remote, so everybody at home can pause it.', link: ['/settings#cast_devices', 'Settings → Video player'], admin: true },
];

const parts = (v: string) => v.split('.').map(Number);
export function newer(a: string, b: string) {
  const [x, y] = [parts(a), parts(b)];
  const i = x.findIndex((n, k) => n !== (y[k] ?? 0));
  return i >= 0 && x[i] > (y[i] ?? 0);
}

export const newsFor = (admin: boolean, since = '0') => all.filter((n) => (admin || !n.admin) && newer(n.version, since));

const key = 'rn-huntarr.news-seen'; // the release told last; follows the account (UI-24)

export const toldAll = () => localStorage.setItem(key, all[0].version);
/** What this account hasn't been told; one that never was: nothing from before it was made (created; null: nobody signs in). */
export function untold(admin: boolean, created: string | null): News[] {
  const seen = localStorage.getItem(key);
  return newsFor(admin, seen ?? undefined).filter((n) => seen !== null || !created || n.date >= created.slice(0, 10));
}
