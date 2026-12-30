<script lang="ts">
  import { onMount, untrack } from 'svelte';
  import type Hls from 'hls.js';
  import { ApiError, get, message, post, put } from '../lib/api';
  import { navigate } from '../lib/router.svelte';
  import { fetchSubtitle, languageName, sendSubtitle } from '../lib/subtitles.svelte';
  import { player } from '../lib/player.svelte';
  import { clock } from '../lib/scrub.svelte';
  import { Party } from '../lib/party.svelte';
  import Reactions from '../components/Reactions.svelte';
  import { linkTo, names, type RoomState } from '../lib/together';
  import { isOnTv, watchTv } from '../lib/tv';
  import { castVideo } from '../lib/cast.svelte';
  import { nextOnList, type NextOnList } from '../lib/lists.svelte';
  import { toast } from '../lib/toast.svelte';
  import { poller } from '../lib/poll';
  import Recommend from '../components/media/Recommend.svelte';
  import AfterFilm from '../components/media/AfterFilm.svelte';
  import AskTime from '../components/media/AskTime.svelte';
  import SaveMoment from '../components/media/SaveMoment.svelte';
  import ReportProblem from '../components/media/ReportProblem.svelte';
  import Toasts from '../components/Toasts.svelte';
  import { announce, type GivenVideo } from '../lib/players.svelte';
  import { traceless } from '../lib/traceless.svelte';
  import WatchControls from '../components/WatchControls.svelte';
  import { timeLeft, alongside, secondOf, savedSecond, saveSecond, autoNext, saveAutoNext, autoSkip, saveAutoSkip, opening, type Skip, startStream, endStream, saveProgress, type ScreenTime, whyNot, savedHeight, saveHeight, savedCueSize, saveCueSize, savedCueLook, saveCueLook, raisedLine, type Sleep, preferred, languageOf, forMoment, isOwn, useEverywhere, type Spoken, rememberSubtitle, rememberAudio, readSubtitles, skippable, type AudioTrack, type Next, type Stream, type Subtitle } from '../lib/watch';
  import { session } from '../lib/session.svelte';

  // WATCH-01: the video player, filling the window. WATCH-02: plays the file as it is, or converted (HLS, through hls.js where the browser needs it).
  let { app, id, item }: { app: 'sonarr' | 'radarr'; id: string; item: string } = $props();

  let video = $state<HTMLVideoElement>();
  let stream = $state<Stream | null>(null);
  let shown = $state({ mode: null as Stream['mode'] | null, title: '', series_id: 0, detail: null as string | null, poster: null as string | null, duration: 0, next: null as Next | null, next_film: null as Stream['next_film'], subtitles: [] as Subtitle[], audio_tracks: [] as AudioTrack[], audio_track: null as number | null, previous: null as Next | null, file_id: 0, heights: [] as number[], skips: [] as Stream['skips'], pictures: false, chapters: [] as Stream['chapters'] }); // of the last stream, so they stay while a new one starts
  let error = $state('');
  let hls: Hls | null = null;
  // PROB-07: of what plays now, also when the next one starts behind the dialog; the video waits for it, but not everyone watching along
  let reporting = $state(false);
  let report = $state({ item: '', title: '', about: '', first: 'subtitles' });
  let waited = false;
  function openReport() {
    report = { item, title: [shown.title, shown.detail].filter(Boolean).join(' ') || 'this video', about: !error && video && video.currentTime >= 1 ? `At ${clock(video.currentTime)}: ` : '', first: error ? 'broken' : 'subtitles' };
    hold();
    reporting = true;
  }
  function hold() {
    waited = !!video && !video.paused && !party;
    if (waited) video!.pause();
  }
  // WATCH-65
  let noting = $state(false);
  let keep = $state({ item: '', title: '', at: 0 });
  function openKeep(at: number) {
    keep = { item, title: [shown.title, shown.detail].filter(Boolean).join(' '), at };
    hold();
    noting = true;
  }
  $effect(() => {
    if (reporting || noting || !waited) return;
    waited = false;
    video?.play().catch(() => {});
  });
  let convert = false; // direct play failed: converted from now on
  let height = $state(savedHeight()); // WATCH-27: the size picked to convert to, kept on this device (WATCH-55); null: as it plays best
  let place = 0; // seconds; where a new stream carries on
  let saved: number | null = null; // WATCH-06: the place the server has; null before the first stream
  let resumed = $state(0); // WATCH-07: carried on from here: Start over is offered
  let at = $state(0); // `place`, for what shows with it
  const named = (n: Next) => `${n.code}${n.title ? ` · ${n.title}` : ''}`;
  // WATCH-54: played from a list: after a movie, or a show's last episode, its next title takes over
  let list = $state<number | null>(null);
  let upcoming = $state.raw<NextOnList | null>(null);
  const ownNext = $derived(upcoming?.mixed ? null : shown.next); // MEDIA-100: on a channel another title comes first
  const following = $derived(ownNext ? named(ownNext) : upcoming ? `${upcoming.title}${upcoming.detail ? ` · ${upcoming.detail}` : ''}` : null);
  const skip = $derived(skippable(shown.skips, at, shown.duration, !!following)); // WATCH-29/30
  let straight = -Infinity; // WATCH-47: when direct play was last tried again
  let renewals = 0; // new streams since something last played, so a stream that never plays doesn't go round for ever
  let closed = false;
  let playing = ''; // the item this is about: `item` is already the next one while this one is put away
  let playingIn = ''; // and its instance: a list's next title can be in another (WATCH-54)
  let offer: ReturnType<typeof setTimeout> | undefined;
  let left = $state<number | null>(null); // WATCH-09: seconds until the next episode, once this one ended; 0: it doesn't start by itself
  let subtitle = $state<string | null | undefined>(); // WATCH-15: the key of the one shown; undefined: not chosen yet, null: off
  let audio: number | null = null; // WATCH-21: the sound track picked for this one
  let late = $state(0); // WATCH-20: the subtitle shows this many seconds later than its file says, or earlier below 0
  let moved = 0; // how far the lines of the one that's loaded are moved already
  let subtitleState = $state(''); // WATCH-18: loading, or why it isn't there
  // WATCH-58: a Chromecast gets a stream of its own, and this page is done: every page has the remote for it
  async function toTv(device: string, over: boolean) {
    save();
    await castVideo(device, { instance: id, item, show, burn: subtitle ?? null, audio, height, late, position: place, list }, over);
    if (closed) return;
    video?.pause();
    close();
  }
  // AirPlay: tv: the stream is one a TV can fetch; onTv: it plays there
  let tv = $state(false);
  let onTv = $state(false);
  const burned = $derived.by(() => { const t = shown.subtitles.find((t) => t.key === subtitle); return t && (t.picture || tv) ? t.key : null; }); // WATCH-16
  function setTv(on: boolean) {
    still = !!video?.paused;
    tv = on;
    void open();
  }
  $effect(() => {
    if (!video) return;
    const v = video;
    return watchTv(v, () => {
      const was = onTv;
      onTv = isOnTv(v);
      if (!was || onTv || !stream) return; // while the next one opens, the TV may let go
      setTv(false);
      still = true; // the TV was turned off, or it was stopped there: not out loud here
    });
  });
  let shifting: ReturnType<typeof setTimeout> | undefined;
  function shift(seconds: number) {
    late = seconds;
    const track = shown.subtitles.find((t) => t.key === subtitle);
    if (track) track.late = seconds;
    unkept = true;
    clearTimeout(keeping);
    keeping = setTimeout(() => void keepTiming(), 800);
    clearTimeout(shifting);
    if (burned) shifting = setTimeout(() => void open(), 1500); // drawn in: after the last press
    else retime();
  }
  // WATCH-61: for everyone, and the next time
  let keeping: ReturnType<typeof setTimeout> | undefined;
  let unkept = false;
  async function keepTiming() {
    if (!unkept || !stream || !subtitle) return;
    unkept = false;
    clearTimeout(keeping);
    await put(`/api/watch/${stream.session}/subtitles/${subtitle}/late`, { seconds: late }).catch((e) => toast(`The timing isn't kept: ${message(e)}`, false));
  }
  let begin: number | null = null; // MEDIA-11: opened with ?start=0: from the start, whatever place was saved; MEDIA-78: ?at=: from a scene
  let attempt = 0; // the latest open(): an earlier one still on its way is dropped

  function save() {
    if (!stream || saved === null || place === saved || traceless()) return; // WATCH-67
    saved = place;
    void saveProgress(session.username, playingIn, playing, place, shown.duration).then((t) => { if (t && !closed) limited(t); });
  }

  // USERS-38: the video stops once this account's time is over
  let screen = $state<number | null>(null); // seconds left
  function limited(t: ScreenTime) {
    screen = t.seconds_left;
    if (!t.why || error) return;
    [left, resumed] = [null, 0];
    fail(t.why);
    over = t;
    video?.pause(); // a file that plays as it is goes on by itself, also behind the message
  }

  // USERS-40: with more, or once the night is over, it goes on by itself
  let over = $state.raw<ScreenTime | null>(null);
  const waitsForTime = $derived(!!over);
  $effect(() => {
    if (!waitsForTime) return;
    return untrack(() => poller(async () => {
      const t = await get<ScreenTime>('/api/media/screen-time');
      if (!over || closed) return;
      if (t.why) return void (over = t);
      still = !over.asked; // nobody may be there any more
      retry();
    }, 10_000).start());
  });

  function startOver() {
    resumed = place = 0;
    if (!video) return;
    video.currentTime = 0;
    video.play().catch(() => {});
  }

  function skipPart() {
    if (!video || !skip) return;
    if (skip.to !== null) return void (video.currentTime = skip.to);
    place = shown.duration; // WATCH-30: only credits were left, so it is watched
    save();
    goNext();
  }

  // WATCH-42: an intro or recap skips itself, each once in a video: going back to it plays it
  let skips = $state(autoSkip());
  let skipped = $state<Skip | null>(null); // just now, so it can be taken back
  let passed: Skip[] = [];
  let forget: ReturnType<typeof setTimeout> | undefined;
  const part = $derived(opening(shown.skips, at));
  function setSkips(on: boolean) {
    saveAutoSkip((skips = on));
  }
  $effect(() => {
    if (!skips || !part || !stream || !video || untrack(() => passed.includes(part))) return;
    passed.push(part);
    skipped = part;
    video.currentTime = part.to;
    clearTimeout(forget);
    forget = setTimeout(() => (skipped = null), 8000);
  });
  function unskip() {
    if (video && skipped) video.currentTime = skipped.from;
    skipped = null;
  }

  // WATCH-45
  let party = $state.raw<Party | null>(null);
  const waitingFor = $derived.by(() => {
    const room = party?.heard?.state;
    return room && !room.paused && !room.running && !party!.busy ? names(room.members.filter((m) => m.waiting).map((m) => m.name)) : '';
  });
  function join(code: string) {
    party = new Party(code, id, item, video!, () => shown.duration, (to) => navigate(linkTo(to), true), () => {
      apart();
      toast('Nobody is watching together there any more.', false);
    });
    resumed = 0;
  }
  function apart() {
    const alone = party;
    party = null;
    alone?.leave();
    history.replaceState(history.state, '', location.pathname);
  }
  async function together() {
    if (!video || !stream) return;
    try {
      const room = await post<RoomState>('/api/watch-together', { instance_id: id, item_id: Number(playing), position: video.currentTime, paused: video.paused });
      if (closed || party) return;
      history.replaceState(history.state, '', linkTo(room)); // a reload comes back to it
      join(room.code);
    } catch (e) {
      toast(message(e), false);
    }
  }

  // WATCH-09: the next episode takes this one's place in the history, so Close still goes back to the page this was opened from.
  const go = (to: Pick<Next, 'item_id' | 'title'> & { code?: string; app?: string; instance_id?: string } | null) => {
    if (to) navigate(`/watch/${to.app ?? app}/${to.instance_id ?? id}/${to.item_id}${party?.heard ? `?together=${party.heard.state.code}` : list !== null ? `?list=${list}` : ''}`, true);
  };
  $effect(() => {
    upcoming = null;
    if (!stream || list === null || party) return;
    const mine = stream;
    nextOnList(list, { instance: id, item: shown.series_id || Number(item) }).then((n) => { if (stream === mine) upcoming = n; }).catch(() => {}); // without it the list just ends here
  });
  const goNext = () => go(ownNext ?? upcoming);
  let auto = $state(autoNext()); // WATCH-32
  const wait = () => (auto && following ? 10 : 0);
  // WATCH-33
  let sleep = $state<Sleep>(null);
  let sleepAt = $state(0);
  let soon = $state(false); // WATCH-63: the last minute
  function setSleep(to: Sleep) {
    sleep = to;
    sleepAt = typeof to === 'number' ? Date.now() + to * 60_000 : 0;
    soon = false;
  }
  $effect(() => {
    if (!sleepAt) return;
    const t = setInterval(() => {
      soon = sleepAt - Date.now() <= 60_000;
      if (Date.now() < sleepAt) return;
      if (left) left = 0; // counting down to the next one: it waits
      else if (!error && !video?.readyState) return; // the next one is still opening: once it's there
      else {
        if (error) still = true;
        video?.pause();
      }
      setSleep(null);
    }, 1000);
    return () => clearInterval(t);
  });
  let cues = $state(savedCueSize()); // WATCH-34
  let look = $state.raw(savedCueLook()); // WATCH-41
  let filled = $state(false); // WATCH-36: until the player closes
  // WATCH-37: after this many episodes that nobody touched anything during, the next one waits
  const unattended = 3;
  let alone = 0; // episodes started by the countdown since anyone did anything
  let asking = $state(false);
  const here = () => (alone = 0);
  function setAuto(on: boolean) {
    saveAutoNext((auto = on));
    if (left !== null) left = wait();
  }
  $effect(() => {
    if (!left) return;
    const t = setTimeout(() => {
      if (left! > 1) return void left!--;
      alone++;
      goNext();
    }, 1000);
    return () => clearTimeout(t);
  });

  // WATCH-53
  const show = $derived(shown.series_id ? `${id}/${shown.series_id}` : null);
  let own = $state<Spoken[]>([]); // what is this show's only
  const readOwn = () => { own = (['audio', 'subtitles'] as const).filter((what) => isOwn(what, show)); };
  function everywhere(what: Spoken) {
    useEverywhere(what, show!);
    readOwn();
    toast(what === 'audio' ? 'Everything now starts with this sound, where it has it.' : 'Everything now starts with these subtitles, where it has them.');
  }

  function choose(track: Subtitle | null) {
    const was = burned;
    void keepTiming();
    late = track?.late ?? 0; // each has its own timing
    rememberSubtitle(track, show);
    readOwn();
    subtitle = track?.key ?? null;
    if (burned !== was) void open(); // WATCH-16: from the same place
  }

  const from = (got: Awaited<ReturnType<typeof fetchSubtitle>>) => `From ${got.source}${got.match === 'title' ? ', made for another release: the timing may be off' : ''}.`;
  /** WATCH-25: fetches one, or SUBS-23: sends this one, saved beside the video, and shows it; playing goes on. Says how it went. */
  async function find(language: string, own?: File): Promise<string> {
    const mine = playing;
    // the server never writes over one, so looking would only cost a download
    if (!own && shown.subtitles.some((t) => t.key.startsWith('f') && t.language === language && !t.forced && !t.sdh)) return `There is already a subtitle file in ${languageName(language)} beside the video.`;
    const said = own ? `Saved as ${(await sendSubtitle(id, shown.file_id, language, own)).name}.` : from(await fetchSubtitle(id, shown.file_id, language));
    if (closed || mine !== playing) return '';
    const on = stream?.session;
    const all = on ? await readSubtitles(on).catch(() => null) : null;
    if (closed || mine !== playing) return '';
    if (all && stream?.session === on) {
      const fresh = all.find((t) => !shown.subtitles.some((o) => o.key === t.key));
      stream = { ...stream!, subtitles: all };
      shown = { ...shown, subtitles: all };
      if (fresh) choose(fresh);
    } else { // paused so long that the stream ended, or another began meanwhile: a new one lists it
      rememberSubtitle({ language }, show);
      late = 0;
      subtitle = undefined;
      void open();
    }
    return said;
  }

  /** WATCH-21: another sound track, from the same place. */
  function listen(track: AudioTrack) {
    rememberAudio(track, show);
    readOwn();
    audio = track.key;
    void open();
  }

  /** WATCH-27: from the same place. */
  function resize(to: number | null, keep = true) {
    height = to;
    if (keep) saveHeight(to); // WATCH-05: not one taken because this video was too much: the next one may do better
    void open();
  }

  // WATCH-59: "What did they say?": back a little, with subtitles until the place where it was asked
  let said = $state.raw<{ key: string; from: number; to: number } | null>(null);
  const moment = $derived(tv || party ? null : forMoment(shown.subtitles, [languageOf('subtitles', show), shown.audio_tracks.find((t) => t.key === shown.audio_track)?.language]));
  const reads = $derived(shown.subtitles.some((t) => t.key === subtitle && !t.forced)); // they show anyway
  function whatSaid() {
    if (!video || !stream) return;
    const now = video.currentTime;
    const from = Math.max(0, now - 10);
    if (!reads && moment) said = { key: moment.key, from, to: said?.to ?? now + 1 };
    left = null;
    video.currentTime = from;
    video.play().catch(() => {});
  }
  $effect(() => {
    if (said && subtitleState !== LOADING && (at > said.to || at < said.from - 1)) said = null;
  });
  /** The first time the server has to read them out of the file: if that part went by meanwhile, it plays once more. */
  function arrived() {
    if (!said || !video || video.currentTime < said.from + 2) return;
    if (video.currentTime < said.to + 20) return void (video.currentTime = said.from);
    said = null;
    toast('The subtitles are ready now. Ask again to see them.');
  }

  const LOADING = 'Loading…';
  /** WATCH-18: the text of the chosen subtitle: it can take a while, and playing doesn't wait for it. */
  const reading = $derived(said?.key ?? (burned ? null : subtitle));
  const text = $derived(stream && reading && stream.subtitles.some((t) => t.key === reading) ? `/api/watch/${stream.session}/subtitles/${reading}` : null);
  $effect(() => { subtitleState = text ? LOADING : ''; });
  // WATCH-64: another language along with it; the browser puts it where there is room
  let second = $state(savedSecond());
  const other = $derived(said || burned || !text ? null : secondOf(stream!.subtitles, subtitle ?? null, second));
  const otherText = $derived(other ? `/api/watch/${stream!.session}/subtitles/${other.key}` : null);
  function setSecond(language: string) {
    saveSecond((second = language));
  }
  function settleSecond(track: TextTrack) {
    for (const cue of [...(track.cues ?? [])]) {
      cue.startTime += other?.late ?? 0;
      cue.endTime += other?.late ?? 0;
      if (cue instanceof VTTCue) cue.text = `<c.second>${cue.text}</c>`;
    }
    raiseSecond();
  }
  const oursSecond = new WeakSet<TextTrackCue>();
  /** Above the first, which can have two lines, when that was put higher. */
  function raiseSecond() {
    for (const cue of video?.querySelectorAll('track')[1]?.track.cues ?? []) {
      if (!(cue instanceof VTTCue) || (cue.line !== 'auto' && !oursSecond.has(cue))) continue;
      oursSecond.add(cue);
      cue.line = raisedLine(cue.text, Number(look.height) && Number(look.height) + 2);
    }
  }
  async function unreadSecond(url: string) {
    const { error: why } = await whyNot(url);
    if (url === otherText) toast(why, false);
  }
  function showing(el: Element) {
    const { track } = el as HTMLTrackElement;
    track.mode = 'showing';
  }
  const lag = () => (said ? shown.subtitles.find((t) => t.key === said!.key)?.late ?? 0 : late);
  function retime() {
    const cues = video?.querySelector('track')?.track.cues;
    if (!cues) return; // not loaded yet: onload does it
    const late = lag();
    for (const cue of [...cues]) { // a copy: moving one can put it elsewhere in the list
      cue.startTime += late - moved;
      cue.endTime += late - moved;
    }
    moved = late;
  }
  // WATCH-41: one that the file puts somewhere itself stays there
  const ours = new WeakSet<TextTrackCue>();
  function raise() {
    for (const cue of video?.querySelector('track')?.track.cues ?? []) {
      if (!(cue instanceof VTTCue) || (cue.line !== 'auto' && !ours.has(cue))) continue;
      ours.add(cue);
      cue.line = raisedLine(cue.text, Number(look.height));
    }
  }
  async function unread(url: string) {
    const { error: why } = await whyNot(url);
    if (url !== text) return;
    subtitleState = why;
    if (!said) return;
    said = null;
    toast(why, false);
  }

  function drop() {
    save();
    said = null;
    party?.loading();
    // before the video goes: Chrome goes on showing the last line of a track that's taken away after it
    for (const track of video?.textTracks ?? []) track.mode = 'disabled';
    hls?.destroy();
    hls = null;
    const ended = stream?.session;
    void keepTiming().finally(() => { if (ended) endStream(ended); });
    stream = null;
  }

  async function open() {
    const mine = ++attempt;
    drop();
    error = '';
    over = null;
    lost = false;
    try {
      const [started, lib] = await Promise.all([startStream(id, playing, convert, burned, audio, height, tv ? { late } : null), import('hls.js')]);
      if (closed || mine !== attempt || !video) return endStream(started.session);
      stream = started;
      shown = started;
      screen = started.seconds_left;
      readOwn();
      if (subtitle === undefined) {
        const first = preferred(started.subtitles, languageOf('subtitles', show));
        [subtitle, late] = [first?.key ?? null, first?.late ?? 0];
        if (burned) return void open(); // the same again, with it in the picture
      }
      if (party) {
        const there = await party.arrive(playing);
        if (closed || mine !== attempt || !there) return; // `stream` ends with the next one
      }
      if (saved === null) {
        saved = place = begin === null ? started.position : Math.min(begin, Math.max(0, started.duration - 1));
        resumed = begin === null ? place : 0;
        if (begin && Math.abs(started.position - place) > 60 && started.position > 0) { // WATCH-62
          const was = started.position;
          toast(`You were at ${clock(was)} in this.`, true, { label: 'Go there', run: () => { if (stream && video && playing === item) video.currentTime = was; } });
        }
      }
      if (party) [place, resumed] = [Math.min(party.position(), Math.max(0, started.duration - 1)), 0];
      if (started.mode !== 'direct' && !tv && lib.default.isSupported()) {
        const Lib = lib.default;
        hls = new Lib({
          enableWorker: false, // the CSP has no blob: scripts
          startPosition: place, maxBufferLength: 30, backBufferLength: started.mode === 'repackaged' ? 20 : 60, // a film's own picture can be big
          fragLoadPolicy: { default: { maxTimeToFirstByteMs: 40_000, maxLoadTimeMs: 60_000, // the server waits up to 30 s for ffmpeg
            timeoutRetry: { maxNumRetry: 1, retryDelayMs: 0, maxRetryDelayMs: 0 }, errorRetry: { maxNumRetry: 1, retryDelayMs: 1000, maxRetryDelayMs: 1000 } } },
        });
        const current = hls;
        current.on(Lib.Events.ERROR, (_, data) => {
          const refused = data.details === Lib.ErrorDetails.BUFFER_ADD_CODEC_ERROR; // not fatal to hls.js, which would wait 10 s and more
          if ((!data.fatal && !refused) || current !== hls) return;
          if (data.type === Lib.ErrorTypes.NETWORK_ERROR) void failed(data.frag?.url ?? started.url, () => current.trigger(Lib.Events.BUFFER_EOS, { type: null }));
          else if (started.mode === 'repackaged') reopen(); // WATCH-22
          else fail(data.error?.message ?? data.details);
        });
        current.loadSource(started.url);
        current.attachMedia(video);
      } else {
        if (tv) video.disableRemotePlayback = false; // hls.js turns it off in Safari
        video.src = started.url;
        video.currentTime = place;
      }
      if (party) party.opened();
      else if (!still) video.play().catch(() => {}); // a browser may want a click first: the controls are there
      still = false;
    } catch (e) {
      if (mine !== attempt || closed) return;
      if (e instanceof ApiError && e.status === 0) disconnected();
      else {
        fail(message(e));
        if (e instanceof ApiError && e.data.screen_time) over = { seconds_left: 0, why: e.message, asked: false };
      }
    }
  }

  function fail(text: string) {
    drop();
    error = text;
  }

  // WATCH-46: RnHuntarr doesn't answer: once it does, the video goes on by itself from the same place
  let lost = $state(false);
  let still = false; // it was paused, or nobody may be there any more: it opens again without playing
  function disconnected() {
    fail("Can't reach RnHuntarr. The video carries on once it is back.");
    lost = true;
  }
  $effect(() => {
    if (!lost) return;
    const since = Date.now();
    const t = setInterval(async () => {
      const back = await fetch('/api/auth/mode', { credentials: 'same-origin' }).then((r) => r.ok, () => false);
      if (!back || !lost || closed) return;
      if (Date.now() - since > 5 * 60_000) still = true;
      retry();
    }, 3000);
    return () => clearInterval(t);
  });

  /** From the same place, converted. */
  function reopen() {
    convert = true;
    void open();
  }

  /** The browser couldn't go on with `url`: a stream that ended starts again, a file it can't play is converted, the rest is said. */
  async function failed(url: string, ended: () => void) {
    const mine = attempt;
    const mode = stream?.mode;
    const paused = !!video?.paused;
    const unsure = video?.error?.code !== MediaError.MEDIA_ERR_DECODE; // else the file is what it can't play
    const { status, error: why } = await whyNot(url);
    if (closed || mine !== attempt) return;
    if (status === 0) {
      still = paused;
      disconnected();
    } else if (status === 410) ended(); // the file says it is longer than it is
    else if (status === 200 && mode === 'direct' && unsure && performance.now() - straight > 60_000) { // WATCH-47: the connection may have been gone for a moment
      straight = performance.now();
      void open();
    } else if ((status === 200 && mode === 'direct') || (status === 500 && mode === 'repackaged')) reopen();
    else if ((status === 404 || status === 200) && renewals++ < 2) void open(); // WATCH-13; or it was only late
    else fail(status === 200 ? "This browser couldn't play the video." : why);
  }

  function retry() {
    renewals = 0;
    void open();
  }

  function close() {
    if (history.state?.from) history.back(); // WATCH-01: opened from a page of ours: back to it, where it was scrolled
    else navigate(`/${app}/${id}`);
  }

  // Each episode or movie starts afresh.
  $effect(() => {
    void [app, id, item];
    untrack(() => {
      drop();
      if (playing && video) { // the last one stops now, not when this one is there
        video.removeAttribute('src');
        video.load();
      }
      [playing, playingIn] = [item, id];
      convert = false;
      straight = -Infinity;
      subtitle = undefined;
      audio = null;
      late = at = 0;
      clearTimeout(offer);
      clearTimeout(forget);
      clearTimeout(shifting);
      [skipped, passed] = [null, []];
      still = false;
      [place, saved, resumed, renewals, left, asking] = [0, null, 0, 0, null, false];
      const from = new URLSearchParams(location.search).get(new URLSearchParams(location.search).get('start') === '0' ? 'start' : 'at');
      begin = from && Number(from) >= 0 ? Number(from) : null;
      const asked = new URLSearchParams(location.search).get('list');
      list = asked && /^\d+$/.test(asked) ? Number(asked) : null;
      if (begin !== null) history.replaceState(history.state, '', location.pathname + (list === null ? '' : `?list=${list}`)); // once: a reload carries on
      const code = new URLSearchParams(location.search).get('together');
      if (code && !party && video) join(code);
      void open();
    });
  });

  onMount(() => {
    player.paused = true; // WATCH-01: the music stops
    const leave = () => { save(); if (stream) endStream(stream.session); };
    addEventListener('pagehide', leave);
    // PLAY-49
    const quiet = announce(() => (!stream || !video || !shown.title || error || party || onTv ? null : {
      kind: 'video', title: shown.title, detail: shown.detail, position: place, duration: shown.duration, paused: video.paused,
      give: (): GivenVideo => ({ app, instance: id, item, position: place, list }), stop: () => { video?.pause(); close(); },
    }));
    return () => {
      closed = true;
      quiet();
      clearTimeout(shifting);
      party?.leave();
      removeEventListener('pagehide', leave);
      drop();
    };
  });
</script>

<svelte:window onkeydown={here} onpointerdown={here} />
<main class="watch" class:filled data-cues={cues} data-cue-color={look.color} data-cue-back={look.back}>
  <!-- svelte-ignore a11y_media_has_caption : when it has subtitles, the chosen one is there -->
  <video bind:this={video} playsinline preload="auto" hidden={!!error}
    ontimeupdate={(e) => { if (stream && e.currentTarget.currentTime > 0 && !e.currentTarget.seeking) { place = e.currentTarget.currentTime; at = place; if (!e.currentTarget.paused) renewals = 0; if (Math.abs(place - (saved ?? 0)) >= 10) save(); } }}
    onseeking={(e) => { left = null; if (stream && e.currentTarget.currentTime > 0) at = place = e.currentTarget.currentTime; }}
    onpause={save} onseeked={save} onended={() => { if (!stream) return; place = shown.duration; save(); asking = auto && !!following && alone >= unattended; left = asking || sleep === 'end' ? 0 : wait(); if (sleep === 'end') setSleep(null); }}
    onplaying={() => { left = null; if (resumed) { clearTimeout(offer); offer = setTimeout(() => (resumed = 0), 8000); } }}
    onerror={() => { if (stream?.mode === 'repackaged') reopen(); /* hls.js only logs it */ else if (stream && !hls) void failed(stream.url, () => {}); }}>
    {#key text}
      {#if text}
        <track kind="subtitles" src={text} default label="Subtitles" onload={() => { subtitleState = ''; moved = 0; retime(); raise(); arrived(); }} onerror={() => void unread(text)}
          {@attach showing} />
      {/if}
    {/key}
    {#key otherText}
      {#if otherText}<track kind="subtitles" src={otherText} label="Second subtitles" onload={(e) => settleSecond((e.currentTarget as HTMLTrackElement).track)} onerror={() => void unreadSecond(otherText)} {@attach showing} />{/if}
    {/key}
  </video>
  {#if onTv && !error}<p class="on-tv" role="status">Playing on the TV</p>{/if}
  {#if party && !error}<Reactions {party} />{/if}<!-- WATCH-66 -->
  <div class="offers">
    {#if party && !error && (party.blocked || waitingFor)}
      <div class="resumed" role="status">{#if party.blocked}You are in. <button type="button" onclick={() => void video?.play().catch(() => {})}>Play along</button>{:else}<span class="pad">Waiting for {waitingFor}…</span>{/if}</div>
    {/if}
    {#if screen !== null && screen <= 300 && !error}
      <div class="resumed" role="status"><span class="pad">{timeLeft(screen)}</span> <AskTime asked={false} early /></div><!-- USERS-38, 41 -->
    {/if}
    {#if soon && !error}
      <div class="resumed" role="status">The sleep timer stops this in a minute <button type="button" onclick={() => { sleepAt += 15 * 60_000; soon = false; }}>15 more minutes</button></div>
    {/if}
    {#if resumed && !error}
      <div class="resumed" role="status">Carrying on from {clock(resumed)} <button type="button" onclick={startOver}>Start over</button></div>
    {/if}
    {#if skipped && !error}
      <div class="resumed" role="status">Skipped the {skipped.kind} <button type="button" onclick={unskip}>Watch it</button> <button type="button" onclick={() => { setSkips(false); unskip(); }}>Stop skipping</button></div>
    {/if}
    {#if skip && left === null && !error}
      <span class="skip-part">
        {#if part && !skips}<button type="button" title="Intros and recaps, on this device" onclick={() => setSkips(true)}>Always skip</button>{/if}
        <button type="button" onclick={skipPart}>{skip.to === null && !ownNext ? 'Next on the list' : skip.label}</button>
      </span>
    {/if}
  </div>
  {#if video}
    <WatchControls {video} length={shown.duration} title={shown.title} detail={shown.detail} poster={shown.poster} converted={!!stream && stream.mode !== 'direct'} failed={!!error}
      next={following} follows={ownNext ? 'episode' : 'title on the list'} onnext={goNext} {auto} onauto={setAuto} previous={shown.previous && named(shown.previous)} onprevious={() => go(shown.previous)} onclose={close} onreport={openReport} onkeep={openKeep} reporting={reporting || noting} onfind={shown.file_id ? find : null}
      subtitles={shown.subtitles} subtitle={subtitle ?? null} {subtitleState} onsubtitle={choose} seconds={alongside(shown.subtitles, subtitle ?? null)} {second} onsecond={setSecond} single={own} oneverywhere={everywhere}
      audioTracks={shown.audio_tracks} audioTrack={shown.audio_track} onaudio={listen}
      heights={shown.heights} height={height && shown.heights.includes(height) ? height : null} kept={shown.mode !== 'converted'} onheight={resize} onlower={(to) => resize(to, false)}
      {filled} onfilled={(on) => (filled = on)} pictures={stream && shown.pictures ? `/api/watch/${stream.session}/picture` : null}
      {party} onstart={together} onleave={apart}
      {sleep} {sleepAt} onsleep={setSleep} {cues} oncues={(size) => saveCueSize((cues = size))} {look} onlook={(to) => { saveCueLook((look = to)); raise(); raiseSecond(); }} chapters={shown.chapters}
      episodes={shown.series_id ? { id, series: shown.series_id, item, onpick: (item_id) => go({ item_id, code: '', title: null }) } : null}
      onsaid={reads || moment ? whatSaid : null} {late} onlate={shift} {tv} {onTv} ontv={setTv} oncast={toTv} />
  {/if}
  <SaveMoment bind:open={noting} {id} itemId={keep.item} title={keep.title} at={keep.at} />
  <ReportProblem bare bind:open={reporting} {id} itemId={report.item} title={report.title} about={report.about} first={report.first} />
  {#if left !== null && !error}
    <div class="problem next">
      {#if following}
        {#if asking}<p role="alert">Still watching? {unattended + 1} videos have played with nobody touching anything.</p>{/if}
        <p role="status">{ownNext ? 'Next' : 'Next on the list'}: <strong>{following}</strong></p>
        {#if left}<p class="muted">Starts in {left} s</p>{/if}
        <label class="check"><input type="checkbox" checked={auto} onchange={(e) => setAuto(e.currentTarget.checked)} /> Play the next {ownNext ? 'episode' : 'one'} by itself</label>
        <button type="button" class="primary" onclick={goNext} {@attach (b) => b.focus()}>Play now</button> <button type="button" onclick={() => (left ? (left = null) : close())}>{left ? 'Cancel' : 'Close'}</button>
      {:else}
        <p role="status">{#if app === 'sonarr'}There is no next episode to play.{:else}<strong>{shown.title}</strong> has ended.{/if}</p>
        {#if app === 'radarr'}<AfterFilm {id} itemId={item} title={shown.title} similar={!shown.next_film} />
        {:else if shown.series_id}<AfterFilm show {id} itemId={String(shown.series_id)} title={shown.title} similar />{/if}
        {#if shown.next_film}<!-- WATCH-48 -->
          {@const film = shown.next_film}
          <p>Next in the series: <strong>{film.title}{film.year ? ` (${film.year})` : ''}</strong></p>
          <button type="button" class="primary" onclick={() => go(film)} {@attach (b) => b.focus()}>Play it</button> <button type="button" onclick={close}>Close</button>
        {:else}
          <button type="button" class="primary" onclick={close} {@attach (b) => b.focus()}>Close</button>
        {/if}
        <button type="button" onclick={startOver}>Play again</button>
      {/if}
      <div class="with"><Recommend together {id} itemId={item} title={[shown.title, shown.detail].filter(Boolean).join(' ')} onopen={() => (left = 0)} /></div><!-- MEDIA-87 -->
    </div>
  {/if}
  {#if error}
    <div class="problem" role="alert"><p>{error}</p>{#if over}<AskTime asked={over.asked} primary />{:else}<button type="button" class="primary" onclick={() => { still = false; retry(); }}>Try again</button>{/if}</div>
  {/if}
  <Toasts />
</main>

<style>
  .on-tv { position: absolute; inset: 0; display: grid; place-content: center; margin: 0; font-size: 1.2rem; color: #fff; pointer-events: none; }
  /* Always dark, whatever the theme: it's a cinema. */
  .watch { position: fixed; inset: 0; overflow: hidden; color-scheme: dark; background: #000; color: var(--text);
    --text: #fff; --muted: #b6bec8; --accent: #4f9cf9; --accent-text: #0b1220; --panel: #1a1f25; --panel-2: #222830; --border: #2e3640; --hover: #29303a; }
  video { position: absolute; inset: 0; width: 100%; height: 100%; }
  .filled video { object-fit: cover; } /* WATCH-36 */
  video[hidden] { display: none; }
  video::cue { background: rgb(0 0 0 / 0.6); }
  /* WATCH-34: of the browser's own size, which follows the video's */
  .watch[data-cues='small'] video::cue { font-size: 75%; }
  .watch[data-cues='large'] video::cue { font-size: 135%; }
  .watch[data-cues='larger'] video::cue { font-size: 175%; }
  /* WATCH-41 */
  .watch[data-cue-color='yellow'] video::cue { color: #ffe14d; }
  .watch[data-cue-color='blue'] video::cue { color: #9fdcff; }
  .watch[data-cue-color='grey'] video::cue { color: #c4c9cf; }
  video::cue(.second) { color: #ffd98a; }
  .watch[data-cue-color='yellow'] video::cue(.second) { color: #fff; }
  .watch[data-cue-back='solid'] video::cue { background: #000; }
  .watch[data-cue-back='none'] video::cue { background: transparent; text-shadow: 0 0 2px #000, 0 0 2px #000, 1px 1px 3px #000, -1px -1px 3px #000, 1px -1px 3px #000, -1px 1px 3px #000; }
  /* above the controls while they show (Firefox has no such part: there they cover it) */
  .watch:has(:global(.over:not(.away))) video::-webkit-media-text-track-container { transform: translateY(-6.5rem); }
  @media (max-width: 480px) { .watch:has(:global(.over:not(.away))) video::-webkit-media-text-track-container { transform: translateY(-9.25rem); } } /* two rows of buttons */
  .watch:has(:global(.menu)) .offers { display: none; }
  .offers { position: absolute; z-index: 1; inset: auto calc(1rem + env(safe-area-inset-right)) calc(8rem + env(safe-area-inset-bottom)) calc(1rem + env(safe-area-inset-left));
    display: flex; flex-wrap: wrap; align-items: center; gap: 0.75rem; pointer-events: none; }
  .offers > * { pointer-events: auto; }
  .pad { padding: 0.35rem 0.4rem 0.35rem 0; }
  .skip-part { margin-left: auto; display: flex; gap: 0.5rem; }
  .skip-part button { background: rgb(0 0 0 / 0.8); }
  .with { display: flex; justify-content: center; margin-top: 0.75rem; }
  .resumed { display: flex; align-items: center; gap: 0.75rem;
    padding: 0.5rem 0.5rem 0.5rem 0.9rem; border-radius: var(--radius-sm); background: rgb(0 0 0 / 0.8); }
  @media (max-width: 480px) { .offers { bottom: calc(10.75rem + env(safe-area-inset-bottom)); } }
  .problem { position: absolute; inset: 50% auto auto 50%; transform: translate(-50%, -50%); width: min(40rem, 100% - 2rem); text-align: center; overflow-wrap: anywhere; }
  .next { max-width: 24rem; max-height: calc(100% - 1rem); overflow-y: auto; padding: 1rem; border-radius: var(--radius); background: rgb(0 0 0 / 0.85); }
  .next:has(:global(ul)) { max-width: 28rem; }
  .watch > :global(.toasts) { top: calc(4.5rem + env(safe-area-inset-top)); bottom: auto; } /* clear of the controls */
  .next p { margin: 0 0 0.75rem; }
  .next .check { justify-content: center; margin-bottom: 0.75rem; }
</style>
