<script lang="ts">
  import { snapshot, takeOver, player, current, savePosition, next, previous, playAt, remove, move, moveTo, upNext, restore, restoreMany, removeMany, upNextMany, clearQueue, finished, topUp, setContinuous, startContinuous, pickedFor, type Picked, type QueueItem, cycleRepeat, shuffleUpcoming, LIKED, undoable } from '../lib/player.svelte';
  import * as icons from '../lib/icons';
  import IconButton from './IconButton.svelte';
  import LikeButton from './LikeButton.svelte';
  import { dislike, toggleLike, isLiked, undislike } from '../lib/likes.svelte';
  import { dismiss, toast } from '../lib/toast.svelte';
  import { isAlbumSkipped, isArtistSkipped, loadSkipped, toggleAlbum, toggleArtist } from '../lib/skipped.svelte';
  import RatingStars from './RatingStars.svelte';
  import { message, post } from '../lib/api';
  import { whyNot } from '../lib/watch';
  import { connection } from '../lib/connection.svelte';
  import Modal from './Modal.svelte';
  import Shortcuts from './Shortcuts.svelte';
  import Toasts from './Toasts.svelte';
  import { tip } from '../lib/tooltip';
  import { MediaQuery } from 'svelte/reactivity';
  import Lyrics from './Lyrics.svelte';
  import { loadPlaying, playingLyrics, replaceLyrics, searchingLyrics } from '../lib/lyrics.svelte';
  import { session } from '../lib/session.svelte';
  import { route, openView } from '../lib/router.svelte';
  import { mySongs } from '../lib/playlists.svelte';
  import { mount, unmount, untrack } from 'svelte';
  import MiniPlayer, { miniHeight, type MiniControls } from './MiniPlayer.svelte';
  import RadioChoices from './RadioChoices.svelte';
  import SongPicker from './SongPicker.svelte';
  import AddToPlaylist from './AddToPlaylist.svelte';
  import { toSaved } from '../lib/savedTracks';
  import { played } from '../lib/recent.svelte';
  import { countPlay } from '../lib/plays.svelte';
  import { canAirPlay, isOnTv, onlyHere, pickTv, watchTv } from '../lib/tv';
  import { cast, castMusic, control, FarAudio, music as musicThere, placeOf, queueChanged, slide } from '../lib/cast.svelte';
  import CastDevices from './CastDevices.svelte';
  import { Picker } from '../lib/pick.svelte';
  import { pickPage } from '../lib/pick';
  import { matches } from '../lib/library';
  import { canTurnDown, even, gain, loudness, measure, setEven } from '../lib/loudness.svelte';
  import { savePrefs } from '../lib/prefs';
  import { swipe, type Swipe } from '../lib/swipe';
  import { streamOf } from '../lib/offline.svelte';
  import { music, qualities, qualityName, setMusicQuality, type MusicQuality } from '../lib/quality.svelte';
  import { blends, crossfades, learnStart, levels, sameAlbum, startCost, savedCrossfade, saveCrossfade, sleepLevel } from '../lib/crossfade';
  import { listening, listenWith } from '../lib/listen.svelte';
  import ListenTogether from './ListenTogether.svelte';
  import Guests from './Guests.svelte';
  import { guests, resumeGuests } from '../lib/guests.svelte';
  import { canTone, isFlat, most, setTone, shaper, tone, toneName, tones, type Tone } from '../lib/tone.svelte';
  import { announce } from '../lib/players.svelte';
  import { canTraceless, setTraceless, traceless } from '../lib/traceless.svelte';
  import Count from './Count.svelte';
  import { formatCount } from '../lib/count';

  // PLAY-02/05: the app-wide player, the first card of every page while the queue has tracks. It sits in the layout,
  // so navigating doesn't stop the music.
  // PLAY-25: one <audio> per queue entry: the current song's, and 30 seconds before it ends, the next song's, which loads
  // ahead so the next song starts without a pause. The element that becomes current is the one that preloaded.
  let elements = $state<Record<string, HTMLAudioElement | null>>({});
  let showQueue = $state(false);
  let savedAt = 0;
  // PLAY-14: the player draws its own controls; the <audio> element only plays.
  let time = $state(0); // read from <audio>, never bound to it: a binding would carry it into the next song's element
  let duration = $state(0);
  // PLAY-42: looked up once: a song that is saved while it plays would start again at its new address
  const addresses = new Map<string, string>();
  const address = (q: QueueItem) => addresses.get(q.key) ?? (addresses.set(q.key, untrack(() => streamOf(q))), addresses.get(q.key)!);
  const lengthOf = (a: HTMLMediaElement) => (Number.isFinite(a.duration) ? a.duration : 0); // Infinity while a stream's length isn't known
  // PLAY-45: on a Chromecast: RnHuntarr plays the queue there, and this is its remote
  const far = $derived(musicThere());
  const farAudio = $derived(cast.follow ? new FarAudio(cast.follow) : null);
  $effect(() => {
    void [player.queue.length, player.index, player.repeat, player.queue.map((q) => q.key)];
    if (far) untrack(queueChanged);
  });
  $effect(() => {
    if (!far || far.song?.key !== track?.key) return;
    [time, duration] = [placeOf(far), far.duration];
    if (Date.now() - untrack(() => savedAt) > 5000) {
      savedAt = Date.now();
      untrack(() => savePosition(time));
    }
  });
  const farLength = $derived(far?.duration ?? 0);
  $effect(() => {
    if (!farLength || !track) return;
    loadPlaying(track, farLength);
    if (track.key !== lastPlayed) untrack(() => { lastPlayed = track!.key; played(track!); });
  });
  async function toSpeaker(device: string, over: boolean) {
    if (speaker) setSpeaker(false);
    listening.leave();
    await castMusic(device, time, over);
    choosing = '';
  }
  async function backHere() {
    if (!far) return;
    choosing = '';
    await control(far.id, 'stop');
    player.paused = false;
  }
  // PLAY-45, AirPlay: on a TV or speaker. That goes with one element, so then a single one plays the whole queue, from addresses it can fetch without signing in.
  let speaker = $state(false); // a song it can fetch is, or is being, opened
  let there = $state(false); // it plays there
  let speakerProblem = $state('');
  let speakerUrls = $state<Record<string, string>>({});
  const source = $derived.by(() => (speaker && track ? speakerUrls[track.key] : undefined));
  let speakerReady = $state(false); // the browser only offers its list for a song that is loading
  const asked = new Set<string>();
  function setSpeaker(on: boolean) {
    listening.leave(); // PLAY-47: it can't keep step there
    player.position = time; // the other element goes on from here
    asked.clear();
    [speaker, there, speakerReady, speakerUrls, speakerProblem, fading] = [on, false, false, {}, '', null];
  }
  async function askSpeaker(q: QueueItem) {
    if (asked.has(q.key)) return;
    asked.add(q.key);
    try {
      const { url } = await post<{ url: string }>(`/api/instances/${q.instanceId}/trackfiles/${q.trackFileId}/speaker`);
      if (speaker) speakerUrls[q.key] = url;
    } catch (e) {
      asked.delete(q.key);
      if (speaker && track?.key === q.key) void failed();
      else if (speaker) speakerProblem = message(e);
    }
  }
  $effect(() => {
    if (!speaker) return;
    for (const q of [track, player.queue[player.index + 1]]) if (q) untrack(() => void askSpeaker(q));
  });
  $effect(() => {
    if (!speaker || !audio || farAudio) return;
    const a = audio as HTMLAudioElement;
    return watchTv(a, () => {
      const was = there;
      there = isOnTv(a);
      if (!was || there || a.readyState === 0) return; // between two songs it may let go for a moment
      setSpeaker(false);
      player.paused = true; // it was stopped there: not out loud here
    });
  });
  $effect(() => {
    if (!track) speaker = there = false;
  });
  $effect(() => {
    if (track?.key) time = 0; // a new song starts at 0 on the seek bar too
  });
  // PLAY-11: in continuous mode, a queue down to its last song gets a random one added.
  $effect(() => {
    if (player.continuous && player.queue.length && player.index >= player.queue.length - 1) topUp();
  });
  // PLAY-09: keyboard media keys and the system's media controls (Windows' media flyout, phone lock screens) drive the player.
  $effect(() => {
    if (!('mediaSession' in navigator)) return;
    const session = navigator.mediaSession;
    session.metadata = track
      ? new MediaMetadata({ title: track.title, artist: track.artist, album: track.album, artwork: track.cover ? [{ src: track.cover }] : [] })
      : null;
  });
  $effect(() => {
    if (!('mediaSession' in navigator)) return;
    const handlers: [MediaSessionAction, MediaSessionActionHandler][] = [
      ['play', () => (player.paused = false)],
      ['pause', () => (player.paused = true)],
      ['previoustrack', back],
      ['nexttrack', () => player.index < player.queue.length - 1 && next()],
      ['seekto', (d) => { if (audio && d.seekTime !== undefined) audio.currentTime = d.seekTime; }],
      // PLAY-27: the system's skip buttons move 10 s (or the offset it asks for)
      ['seekbackward', (d) => { if (audio) audio.currentTime = Math.max(0, audio.currentTime - (d.seekOffset || 10)); }],
      ['seekforward', (d) => { if (audio) audio.currentTime = Math.min(audio.duration || 0, audio.currentTime + (d.seekOffset || 10)); }],
    ];
    for (const [action, handler] of handlers) navigator.mediaSession.setActionHandler(action, handler);
    return () => { for (const [action] of handlers) navigator.mediaSession.setActionHandler(action, null); };
  });
  // PLAY-27: the lock screen and Windows' media flyout show the song's progress.
  $effect(() => {
    if (!('mediaSession' in navigator) || !navigator.mediaSession.setPositionState) return;
    try {
      if (track && duration > 0 && Number.isFinite(duration)) navigator.mediaSession.setPositionState({ duration, position: Math.min(time, duration), playbackRate: rate });
      else navigator.mediaSession.setPositionState();
    } catch { /* a browser that rejects the values just shows no progress */ }
  });
  // LIKE-03: dislike the current song and go straight on to the next one (it leaves the queue, as a finished song does).
  function dislikeCurrent() {
    const item = track;
    if (!item) return;
    savePosition(time); // it is saved only now and then
    const liked = isLiked(item);
    const saved = dislike(item).then(() => true, (e) => { player.error = message(e); return false; });
    // LIKE-07: Undo brings the song back where it was, with the like it had
    undoable(() => {
      player.paused = false;
      finished(false); // never back into the queue, even on repeat all
    }, `Disliked ${item.title}: Shuffle leaves it out.`, async () => {
      if (await saved) await (liked ? toggleLike(item) : undislike(item.instanceId, item.trackId!)).catch((e) => toast(message(e), false));
    });
  }
  const clock = (s: number) => `${Math.floor(s / 60)}:${String(Math.floor(s % 60)).padStart(2, '0')}`;
  const track = $derived(current());
  let noCover = $state<string | null>(); // UI-81: it couldn't load
  const audio = $derived<HTMLAudioElement | FarAudio | undefined>(farAudio ?? (track ? elements[track.key] ?? undefined : undefined));
  const upcoming = $derived(player.repeat !== 'one' && duration > 0 && duration - time < 30 ? player.queue[player.index + 1] ?? null : null);
  // The current element plays or pauses as player.paused says (an element that preloaded starts when it becomes current).
  $effect(() => {
    const a = audio;
    if (!a) return;
    void source; // another song in the same element: it starts paused
    if (player.paused) return void (a.paused || a.pause());
    // PLAY-28: an element that failed (here, or while it preloaded) plays nothing until it loads again: try once more, from the same place
    if (a.error) untrack(() => { player.position ||= time; a.load(); });
    if (a.paused) a.play().catch((e) => { if (e?.name !== 'NotAllowedError') return; if (player.room) listening.leave('Your browser held the music back. Press play once, then join again.', false); player.paused = true; }); // the browser wants a click first
  });
  // A preloaded element already has its metadata when it becomes current.
  $effect(() => {
    const a = audio;
    if (a && a.readyState >= 1) untrack(() => { duration = lengthOf(a as HTMLAudioElement); loaded(); });
  });
  $effect(() => {
    if (!track) showQueue = false; // the queue emptied
  });

  // PLAY-47
  listenWith({ audio: () => (audio instanceof HTMLAudioElement ? audio : null), length: () => duration });
  $effect(() => {
    void [listening.code, player.index, player.paused, player.queue.map((q) => q.key)];
    untrack(() => listening.noticed());
  });
  let listenMenu = $state(false);
  let guestMenu = $state(false); // PLAY-51
  resumeGuests();

  // Back where it was after a reload; later loads start at 0 (go() resets position).
  function loaded() {
    if (player.room) listening.step(true);
    else if (audio && player.position > 0) audio.currentTime = player.position;
    player.position = 0;
    time = audio?.currentTime ?? 0;
    if (audio && track) loadPlaying(track, audio.duration);
  }
  // PLAY-49: another device of this account can go on with it, also some minutes after it was paused
  $effect(() => { if (player.moved) untrack(() => { if (audio && audio.readyState >= 1) loaded(); }); });
  let pausedAt = -Infinity;
  $effect(() => { if (player.paused && untrack(() => time) > 0) pausedAt = Date.now(); });
  $effect(() => untrack(() => announce(() => (!track || far || speaker || player.room || (player.paused && Date.now() - pausedAt > 10 * 60_000) ? null : {
    kind: 'music', title: track.title, detail: track.artist, position: time, duration: duration || 0, paused: player.paused,
    give: () => snapshot(time), stop: () => { player.paused = true; savePosition(time); void savePrefs(); },
  }))));
  // PLAY-29: a play counts once 30 seconds of the song (half of one shorter than a minute) have been heard; a jump isn't listening.
  let heard = { key: '', seconds: 0, counted: false };
  function listened(step: number) {
    if (!track) return;
    if (heard.key !== track.key) heard = { key: track.key, seconds: 0, counted: false };
    if (step > 0 && step < 3) heard.seconds += step;
    if (heard.counted || heard.seconds < Math.min(30, (duration || 60) / 2)) return;
    heard.counted = true;
    countPlay(track);
  }
  function progress() {
    if (audio) {
      listened(audio.currentTime - time);
      time = audio.currentTime;
    }
    fadeOver();
    runOn();
    if (player.room) listening.step();
    if (audio && Date.now() - savedAt > 5000) {
      savedAt = Date.now();
      savePosition(audio.currentTime);
    }
  }
  // <audio> can't read the endpoint's JSON error, so ask for one byte to learn why the file wouldn't play.
  // PLAY-28: a song that won't play is skipped, with a message; after three in a row (or with no song after it) the music pauses.
  const MAX_FAILURES = 3;
  let failures = 0; // in a row; a song that plays resets it
  // PLAY-37: the song an outage stopped, and when; it goes on once RnHuntarr answers, unless that takes long enough for nobody to be there
  let cutOff = $state<{ key: string; at: number } | null>(null);
  $effect(() => {
    if (!cutOff || connection.lost) return;
    const { key, at } = cutOff;
    cutOff = null;
    if (untrack(() => track?.key !== key || !player.paused) || Date.now() - at > 5 * 60_000 || route.path.startsWith('/watch/')) return;
    [player.error, player.paused] = ['', false];
  });
  async function failed() {
    const song = track;
    if (!song) return;
    if (speaker && speakerUrls[song.key]) { // PLAY-45: paused so long that its address ended, or RnHuntarr was started again: a new one, once
      const old = speakerUrls[song.key];
      const answers = await fetch(old, { method: 'HEAD' }).then((r) => r.ok, () => true);
      if (!speaker || track?.key !== song.key) return;
      if (!answers) {
        player.position = time;
        delete speakerUrls[song.key];
        asked.delete(song.key);
        return void askSpeaker(song);
      }
    }
    const { status, error } = await whyNot(`/api/instances/${song.instanceId}/trackfiles/${song.trackFileId}/stream`);
    const reason = status === 200 ? "Your browser can't play this file." : error;
    const reached = status !== 0; // else no other song would play either
    if (track?.key !== song.key) return; // moved on meanwhile
    if (player.room && listening.members.length > 1) return void toast(`${song.title} doesn't play here: ${reason}`, false); // PLAY-47: it does for the others
    const following = player.index + 1 < player.queue.length ? player.index + 1 : player.repeat === 'all' && player.queue.length > 1 ? 0 : -1;
    if (!player.paused && reached && following >= 0 && ++failures < MAX_FAILURES) {
      toast(`Skipped ${song.title}: ${reason}`, false);
      return playAt(following);
    }
    player.error = failures >= MAX_FAILURES ? `Stopped: ${MAX_FAILURES} songs in a row wouldn't play. ${reason}` : reason;
    failures = 0;
    if (!reached && !player.paused) {
      cutOff = { key: song.key, at: Date.now() };
      connection.lost = true; // its banner asks until there's an answer
      player.error = `${reason} The music carries on once it is back.`;
    }
    player.paused = true;
  }

  // PLAY-14: phones get a mini player at the bottom of the screen that opens into a full card.
  const phone = new MediaQuery('max-width: 600px');
  let expanded = $state(false);
  // LIB-50: what sticks or scrolls into view below the sticky desktop player leaves room for it
  let barHeight = $state(0);
  $effect(() => document.documentElement.style.setProperty('--player-height', `${track && !phone.current ? barHeight : 0}px`));
  let sheet = $state<HTMLDialogElement>();
  $effect(() => {
    if (!track || !phone.current) expanded = false;
  });
  $effect(() => {
    void route.path;
    expanded = false; // a link in the card went to another page
  });
  $effect(() => {
    if (expanded && sheet && !sheet.open) sheet.showModal();
    else if (!expanded && sheet?.open) sheet.close();
  });
  // The volume (desktop only; phones use their own buttons) is remembered in this browser.
  const volumeKey = 'rn-huntarr.volume';
  const storedVolume = Number(localStorage.getItem(volumeKey) ?? 1);
  let volume = $state(Number.isFinite(storedVolume) ? Math.min(1, Math.max(0, storedVolume)) : 1);
  let muted = $state(false);
  $effect(() => {
    if (!audio || farAudio) return; // a new element per song: it gets the volume too
    audio.volume = level(track) * (fading?.seconds ? levels(fadeLeft, fading.seconds).into : 1);
    audio.muted = muted;
  });
  $effect(() => localStorage.setItem(volumeKey, String(volume)));
  // the slider is the TV's while the music is there
  const volumeNow = $derived(far ? far.volume ?? 1 : volume);
  const mutedNow = $derived(far ? far.muted : muted);
  const setVolume = (to: number) => { if (far) void slide(far.id, 'volume', to); else [volume, muted] = [to, false]; };
  const setMuted = (to: boolean) => { if (far) void control(far.id, 'mute', to ? 1 : 0); else muted = to; };
  let sleepiness = $state(1); // PLAY-46: under 1: the sleep timer fades it out
  const level = (song: QueueItem | null) => volume * sleepiness * (evens && song ? gain(loudness(song)) : 1);

  // PLAY-41: the song that is ending while the next one, by then the current one, already plays
  let crossfade = $state(savedCrossfade());
  let fading = $state.raw<{ song: QueueItem; to: string; seconds: number } | null>(null);
  let fadeLeft = $state(0); // seconds of it
  function fadeOver() {
    const following = player.queue[player.index + 1];
    if (!evenable || speaker || farAudio || !crossfade || player.room || !track || !audio || player.repeat === 'one' || sleep === 'end' || fading || !blends(track, following, duration, crossfade)) return;
    const left = (duration - audio.currentTime) / rate;
    if (left > crossfade || left < 0.5 || (elements[following.key]?.readyState ?? 0) < 3) return; // the next one isn't here yet: it starts after this one, as without
    [fading, fadeLeft] = [{ song: track, to: following.key, seconds: left }, left];
    heard.key = '';
    finished();
  }
  // PLAY-48: songs of one album run on: starting one takes a moment (about 80 ms, by device), which would be heard as a gap, so the next one is started that much before the end.
  // shortcut: within some 10 ms, as browsers start a file no more exactly; mixing the songs ourselves (Web Audio) would be exact, but needs each song whole in memory and stops on a locked phone.
  let runningOn: ReturnType<typeof setTimeout> | undefined;
  function runOn() {
    const [song, following] = [track, player.queue[player.index + 1]];
    if (runningOn || !evenable || speaker || farAudio || player.room || !song || !audio || player.repeat === 'one' || sleep === 'end' || fading || !sameAlbum(song, following)) return;
    const left = () => (duration - (audio?.currentTime ?? 0)) / rate;
    if (!duration || left() > 0.6) return;
    runningOn = setTimeout(() => {
      runningOn = undefined;
      const coming = elements[following.key];
      if (track?.key !== song.key || player.queue[player.index + 1]?.key !== following.key || player.paused || sleep === 'end' || left() > 0.4 || (coming?.readyState ?? 0) < 3) return; // changed meanwhile: it starts after this one
      [coming!.volume, coming!.muted] = [level(following), muted];
      const end = performance.now() + left() * 1000;
      coming!.play().catch(() => {}); // becoming the current one, it is tried again
      setTimeout(() => { // where it is now says when it was first heard
        if (track?.key === following.key && !coming!.paused) learnStart(performance.now() - (coming!.currentTime / rate) * 1000 - end);
      }, 1000);
      [fading, fadeLeft] = [{ song, to: following.key, seconds: 0 }, 0];
      heard.key = '';
      finished();
    }, Math.max(0, left() * 1000 - startCost()));
  }
  $effect(() => {
    if (!fading) return;
    const old = elements[fading.song.key];
    if (track?.key !== fading.to || !old || sleep === 'end') return void (fading = null); // another song was picked meanwhile
    if (player.paused) return old.pause();
    if (old.paused) old.play().catch(() => (fading = null));
    const [song, seconds] = [fading.song, fading.seconds];
    if (!seconds) { // PLAY-48: to its end, but not longer than the length was wrong
      const t = setTimeout(() => (fading = null), 1000);
      return () => clearTimeout(t);
    }
    const step = () => {
      fadeLeft = old.ended ? 0 : (lengthOf(old) - old.currentTime) / rate;
      old.volume = untrack(() => level(song)) * levels(fadeLeft, seconds).out;
      old.muted = untrack(() => muted);
      if (fadeLeft <= 0.05) fading = null;
    };
    const t = setInterval(step, 50);
    return () => clearInterval(t);
  });
  function setCrossfade(to: number) {
    choosing = '';
    saveCrossfade((crossfade = to));
    toast(to ? `Crossfade: songs overlap by ${to} seconds, but not those of one album.` : 'Crossfade is off.');
  }
  // PLAY-40: this song's loudness and that of the next few, so they are known when they start
  const evenable = canTurnDown();
  const evens = $derived(evenable && even.on && !speaker && !farAudio);
  $effect(() => {
    if (evens && !player.paused) void measure(player.queue.slice(player.index, player.index + 4).map(({ instanceId, trackFileId }) => ({ instanceId, trackFileId })));
  });
  function toggleEven() {
    setEven(!even.on);
    toast(even.on ? 'Even volume: louder songs are turned down.' : 'Even volume is off.');
  }
  // PLAY-50: a browser can't give a sound back, so once taken over it stays so, also when set back to as recorded
  let shape: ReturnType<typeof shaper> | undefined;
  $effect(() => {
    if (!canTone || speaker || farAudio || (!shape && (isFlat(tone) || player.paused))) return;
    shape ??= shaper();
    shape.set(tone);
    shape.take(Object.values(elements).filter((a) => !!a));
  });
  const parts: [keyof Tone, string][] = [['bass', 'Bass'], ['voice', 'Voices'], ['treble', 'Treble']];
  // QUEUE-26: back at this page: what was listened to elsewhere goes on here. Leaving it: what changed here goes to the server at once.
  function looked() {
    if (document.visibilityState === 'hidden') return void savePrefs();
    if (cast.follow) return; // the TV says where it is
    takeOver().then((moved) => { if (moved && audio && audio.readyState >= 1) loaded(); }).catch(() => {}); // out of reach: it stays as it is
  }
  // LYR-02: the expander shows while the song has lyrics; opened, it stays open for the next song that has them.
  const lyrics = $derived(playingLyrics(track));
  let showLyrics = $state(false);
  const percent = $derived(duration ? Math.min(100, (time / duration) * 100) : 0);
  const togglePlay = () => (player.paused = !player.paused);
  // PLAY-19: Previous restarts the song once it's more than 3 seconds in; at the start it goes to the song before.
  const restarts = () => time > 3;
  function back() {
    if (audio && restarts()) audio.currentTime = 0;
    else if (player.index > 0) previous();
  }
  $effect(() => {
    if (!player.paused) player.ended = false; // playing again
  });
  // PLAY-20: after the last song, keep the music going with continuous play.
  async function keepPlaying(source: string, picked: Picked | null = null) {
    try {
      if (!(await startContinuous(source, picked))) toast('No downloaded songs to play.', false);
    } catch (e) {
      toast(message(e), false);
    }
  }

  // PLAY-17: repeat (off / the queue / this song) and shuffle the songs still to come.
  const repeatNames = { off: 'Repeat is off', all: 'Repeating the queue', one: 'Repeating this song' } as const;
  const repeat = () => { const to = cycleRepeat(); toast(player.room ? 'Repeat is off while you listen together.' : repeatNames[to], !player.room); };
  function shuffleRest() {
    const n = shuffleUpcoming();
    toast(n > 1 ? `Shuffled the next ${formatCount(n)} songs.` : 'Nothing to shuffle: no songs after this one.', n > 1);
  }
  // PLAY-22: sleep timer: off, 15, 30 or 60 minutes, or the end of this song; then the music pauses.
  type Sleep = number | 'end' | null;
  const sleepSteps: Sleep[] = [null, 15, 30, 60, 'end'];
  let sleep = $state<Sleep>(null);
  let sleepAt = $state(0);
  const sleepTime = () => new Date(sleepAt).toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' });
  const sleepName = () => (sleep === null ? 'Sleep timer is off' : sleep === 'end' ? 'The music stops after this song' : `The music stops at ${sleepTime()}`);
  // PLAY-35: both are picked from a list
  let choosing = $state<'' | 'sleep' | 'speed' | 'crossfade' | 'quality' | 'speaker' | 'sound'>('');
  function choose(what: 'sleep' | 'speed' | 'crossfade' | 'quality' | 'speaker' | 'sound') {
    more?.hidePopover();
    choosing = what;
  }
  const sleepChoice = (s: Sleep) => (s === null ? 'Off' : s === 'end' ? 'After this song' : `${s} minutes`);
  function setSleep(to: Sleep) {
    choosing = '';
    sleep = to;
    if (sleepSaid !== null) dismiss(sleepSaid);
    [sleepSaid, sleepiness] = [null, 1];
    sleepAt = typeof sleep === 'number' ? Date.now() + sleep * 60_000 : 0;
    toast(typeof sleep === 'number' ? `The music stops in ${sleep} minutes, at ${sleepTime()}.` : `${sleepName()}.`);
  }
  // PLAY-43
  function pickQuality(to: MusicQuality) {
    choosing = '';
    setMusicQuality(to);
    toast(`Music quality: ${qualityName().toLowerCase()}, from the next song on.`);
  }
  function slept() {
    listening.leave('You stopped listening together.'); // the others go on
    sleep = cutOff = sleepSaid = null;
    player.paused = true;
    toast('Sleep timer: the music is paused.');
    setTimeout(() => (sleepiness = 1), 500); // once it is silent, so the end isn't loud
  }
  // PLAY-46: in the last minute it can be put off, and in the last 30 seconds it fades. A timer that only counts to the end would be late in a tab that slept.
  let sleepSaid: number | null = null;
  function sleepOn() {
    sleepAt += 15 * 60_000;
    [sleepSaid, sleepiness] = [null, 1];
    toast(`${sleepName()}.`);
  }
  $effect(() => {
    if (typeof sleep !== 'number') return;
    const t = setInterval(() => {
      const left = sleepAt - Date.now();
      if (left <= 0) return slept();
      if (left <= 60_000 && sleepSaid === null && !player.paused) sleepSaid = toast('The sleep timer stops the music in a minute.', true, { label: '15 more minutes', run: sleepOn }, left / 1000);
      sleepiness = sleepLevel(left);
    }, 250);
    return () => clearInterval(t);
  });
  // PLAY-23: playback speed, remembered in this browser.
  const rateKey = 'rn-huntarr.rate';
  const rates = [0.75, 1, 1.25, 1.5];
  const storedRate = Number(localStorage.getItem(rateKey));
  let rate = $state(rates.includes(storedRate) ? storedRate : 1);
  $effect(() => {
    if (!audio) return; // a new element per song: it gets the speed too (defaultPlaybackRate survives the load)
    audio.defaultPlaybackRate = rate;
    if (!player.room) audio.playbackRate = rate; // PLAY-47: there it is what keeps them in step
  });
  $effect(() => localStorage.setItem(rateKey, String(rate)));
  function setRate(to: number) {
    choosing = '';
    rate = to;
    toast(`Playback speed ${rate}×${player.room ? ', once you listen by yourself again' : ''}.`);
  }
  // PLAY-24: the song's title and album open the album page, its artist the artist page.
  // SKIP-01/02: leave the song's artist or album out of Shuffle and continuous play.
  loadSkipped();
  const artistSkipped = $derived(!!track && isArtistSkipped(track.instanceId, track.artistId));
  const albumSkipped = $derived(!!track && isAlbumSkipped(track.instanceId, track.albumId));
  const skipArtist = () => track?.artistId && toggleArtist(track.instanceId, track.artistId, track.artist);
  const skipAlbum = () => track?.albumId && toggleAlbum(track.instanceId, track.albumId, track.album, track.artistId ?? 0, track.artist);
  const artistUrl = $derived(track?.artistId != null ? `/lidarr/${track.instanceId}/${track.artistId}` : '');

  // QUEUE-10: drag songs in the queue to reorder them.
  let lastPlayed = ''; // UI-40: a song goes into Recently played when it starts, once per queue entry
  let showRadio = $state(false); // PLAY-33
  let picker = $state<SongPicker>(); // PLAY-30
  let saver = $state<AddToPlaylist>(); // QUEUE-11: save the queue as a playlist (or add it to one) from the queue window
  const savable = $derived(player.queue.map(toSaved).filter((t) => t !== null));
  // QUEUE-23: find songs in the queue; ticked ones play next or leave together. Only what's shown counts.
  let find = $state('');
  const ticks = new Picker<string>();
  const listed = $derived(showQueue ? player.queue.filter((q) => matches(`${q.title} ${q.artist} ${q.album}`, find)).map((q) => q.key) : []);
  const ticked = $derived(new Set(listed.filter((k) => ticks.ids.has(k))));
  $effect(() => {
    if (!showQueue) untrack(() => { find = ''; ticks.clear(); });
  });
  function removeTicked() {
    const gone = removeMany(ticked);
    ticks.clear();
    toast(`Removed ${formatCount(gone.length)} ${gone.length === 1 ? 'song' : 'songs'} from the queue.`, true, { label: 'Undo', run: () => restoreMany(gone) });
  }
  let dragFrom = $state<number | null>(null);
  let dragOver = $state<number | null>(null);
  function dropAt(i: number) {
    if (dragFrom !== null) moveTo(dragFrom, i);
    [dragFrom, dragOver] = [null, null];
  }

  function ended() {
    heard.key = ''; // on repeat, the next time round is another play
    if (sleep === 'end') {
      listening.leave('You stopped listening together.');
      finished();
      return slept();
    }
    if (player.repeat !== 'one' || !audio) return finished();
    audio.currentTime = 0;
    audio.play().catch(() => (player.paused = true));
  }

  // PLAY-26: on phones, swipe the mini player or the full card left for the next song, right for the previous; swipe the card down to close it.
  function swiped(d: Swipe) {
    if (d === 'left' && player.index < player.queue.length - 1) next();
    else if (d === 'right') back();
    else if (d === 'down') expanded = false;
  }

  // PLAY-18: keyboard shortcuts, anywhere but in a text field, a tab strip, a slider or a dialog.
  let showKeys = $state(false);
  const admin = session.role === 'admin';
  const shortcuts: [string, string][] = [
    ['Space or K', 'Play / pause'], ['← / →', 'Back / forward 5 seconds'], ['P / N', 'Previous / next song'], ['M', 'Mute / unmute'],
    ['/ or Ctrl+Space', 'Search'], admin ? ['G then H, M, V, C, J, Y, L or S', 'Go to Home, My Songs, My Media, Calendar, Jobs, History, Logs or Settings'] : ['G then H or M', 'Go to My Media or My Songs'], ['L', 'Like / unlike the song'], ['R', 'Repeat: off, the queue, this song'], ['S', 'Shuffle the songs after this one'], ['?', 'These shortcuts'],
  ];
  const goKeys: Record<string, () => string> = { h: () => '/', m: () => mySongs.path,
    ...(admin && { v: () => '/media', c: () => '/calendar', j: () => '/jobs', y: () => '/?app=history', l: () => '/logs', s: () => '/settings' }) };
  let goAt = 0;
  function onkey(e: KeyboardEvent) {
    if (e.defaultPrevented || e.ctrlKey || e.metaKey || e.altKey || !(e.target instanceof Element)) return;
    const t = e.target;
    if ((t instanceof HTMLElement && t.isContentEditable) || t.closest('input, textarea, select, dialog, [role=tab], [role=slider]')) return;
    const k = e.key.length === 1 ? e.key.toLowerCase() : e.key;
    // UI-42: G then a letter goes to a page; the letter after G is not a player shortcut.
    if (Date.now() - goAt < 1500) {
      goAt = 0;
      const to = goKeys[k]?.();
      if (to) return void (e.preventDefault(), openView(to));
    } else if (k === 'g') return void (goAt = Date.now());
    if (k === '?') return void ((showKeys = true), e.preventDefault());
    const song = track;
    if (!song) return;
    if (k === ' ' && t.closest('button, a, summary')) return; // Space presses the focused button
    const seekBy = (s: number) => audio && (audio.currentTime = Math.max(0, Math.min(audio.duration || 0, audio.currentTime + s)));
    const actions: Record<string, () => unknown> = {
      ' ': togglePlay, k: togglePlay, ArrowLeft: () => seekBy(-5), ArrowRight: () => seekBy(5),
      p: back, n: () => player.index < player.queue.length - 1 && next(),
      m: () => setMuted(!mutedNow), r: repeat, s: shuffleRest,
      l: () => song.trackId != null && toggleLike(song).then(
        () => toast(isLiked(song) ? `Liked ${song.title}.` : `Unliked ${song.title}.`), (err) => toast(message(err), false)),
    };
    const run = actions[k];
    if (!run) return;
    e.preventDefault();
    run();
  }

  // PLAY-15: pop the player out into a floating window (Document Picture-in-Picture: Chrome and Edge on desktop). The window
  // gets the page's styles and theme, and a MiniPlayer mounted in it; the <audio> stays here, so this tab keeps playing.
  type PipApi = { requestWindow(o: { width: number; height: number }): Promise<Window>; window: Window | null };
  const pipApi = () => (window as unknown as { documentPictureInPicture?: PipApi }).documentPictureInPicture;
  let popped = $state<Window | null>(null);
  const controls: MiniControls = {
    get time() { return time; },
    get duration() { return duration || 0; },
    seek: (t) => { if (audio) audio.currentTime = t; },
    dislike: dislikeCurrent,
    back,
    get volume() { return volumeNow; },
    set volume(v) { setVolume(v); },
    get muted() { return mutedNow; },
    set muted(m) { setMuted(m); },
  };
  async function popOut() {
    const pip = pipApi();
    if (!pip) return;
    if (popped) return popped.close();
    try {
      const win = await pip.requestWindow({ width: 380, height: miniHeight() });
      for (const node of document.head.querySelectorAll('style, link[rel="stylesheet"]')) win.document.head.append(node.cloneNode(true));
      win.document.title = 'RnHuntarr player';
      const theme = document.documentElement.dataset.theme;
      if (theme) win.document.documentElement.dataset.theme = theme;
      win.document.documentElement.classList.add('mini-player'); // MiniPlayer's page styles apply to this window only
      const app = mount(MiniPlayer, { target: win.document.body, props: { ctl: controls } });
      win.addEventListener('pagehide', () => { unmount(app); popped = null; }, { once: true });
      popped = win;
    } catch (e) {
      player.error = `Couldn't pop out the player: ${message(e)}`;
    }
  }
  $effect(() => {
    if (!track) popped?.close(); // the player closed
  });

  // PLAY-32: the desktop bar's ⋮ menu, a native popover (a click elsewhere or Escape closes it), opened under its button.
  let more = $state<HTMLDivElement>();
  let moreButton = $state<HTMLButtonElement>();
  let moreAt = $state({ top: 0, right: 0 });
  function placeMore(e: ToggleEvent) {
    if (e.newState !== 'open' || !moreButton) return;
    const r = moreButton.getBoundingClientRect();
    moreAt = { top: r.bottom + 6, right: document.documentElement.clientWidth - r.right };
  }
  const closeMore = () => more?.hidePopover();
</script>

{#snippet likes()}
  {#if track?.trackId != null}
    <IconButton plain icon={icons.dislike} label={`Dislike ${track.title}: skip it and leave it out of Shuffle`} onclick={dislikeCurrent} />
  {/if}
  <LikeButton item={track!} onerror={(text) => toast(text, false)} />
{/snippet}

{#snippet playButton(big: boolean)}
  <button type="button" class="play" class:big aria-label={player.paused ? 'Play' : 'Pause'} use:tip={player.paused ? 'Play' : 'Pause'} onclick={togglePlay}>
    <span class="icon" aria-hidden="true" style:mask-image={`url("${player.paused ? icons.play : icons.pause}")`}></span>
  </button>
{/snippet}

{#snippet transport(big: boolean)}
  <div class="transport" class:big>
    {#if !big}<span>{@render shuffleButton()}</span>{/if}
    <IconButton plain icon={icons.skipBack} label={restarts() ? 'Restart the song' : 'Previous track'} disabled={player.index === 0 && !restarts()} onclick={back} />
    {@render playButton(big)}
    <IconButton plain icon={icons.skipForward} label="Next track" disabled={player.index >= player.queue.length - 1} onclick={next} />
    {#if !big}{@render repeatButton()}{/if}
  </div>
{/snippet}

{#snippet endPrompt()}
  {#if player.ended}
    <p class="ended small" role="status">End of the queue. Keep playing:
      {#if pickedFor(track!.instanceId)}<button type="button" class="link" onclick={() => keepPlaying(track!.instanceId, player.picked)}>random {player.picked!.what}</button> ·{/if}
      <button type="button" class="link" onclick={() => keepPlaying(LIKED)}>random liked songs</button> ·
      <button type="button" class="link" onclick={() => keepPlaying(track!.instanceId)}>random from the library</button>
    </p>
  {/if}
{/snippet}

{#snippet seek()}
  <div class="seek">
    <span class="time">{clock(time)}</span>
    <input type="range" min="0" max={duration || 0} step="any" value={time} disabled={!duration} aria-label="Seek"
      aria-valuetext={`${clock(time)} of ${clock(duration || 0)}`} style:--p={`${percent}%`}
      oninput={(e) => audio && (audio.currentTime = Number(e.currentTarget.value))} />
    <span class="time">{clock(duration || 0)}</span>
  </div>
{/snippet}

{#snippet queueButton()}
  <IconButton plain icon={icons.queue} label="Show the queue" onclick={() => (showQueue = true)} />
{/snippet}
{#snippet shuffleButton()}
  <IconButton plain icon={icons.shuffle} label="Shuffle the songs after this one (S)" disabled={player.queue.length - player.index < 3} onclick={shuffleRest} />
{/snippet}
{#snippet repeatButton()}
  <span class:on={player.repeat !== 'off'}>
    <IconButton plain icon={player.repeat === 'one' ? icons.repeatOne : icons.repeat} label={`${repeatNames[player.repeat]}. Change (R)`} onclick={repeat} />
  </span>
{/snippet}
{#snippet continuousButton()}
  <span class:on={player.continuous}>
    <IconButton plain icon={icons.continuous}
      label={player.continuous ? `Continuous play is on: random ${player.continuous === LIKED ? 'liked songs' : pickedFor(player.continuous)?.what ?? 'songs'} keep playing. Turn it off`
        : `Continuous play: keep playing random ${pickedFor(track!.instanceId)?.what ?? 'songs'} when the queue runs out`}
      onclick={() => setContinuous(player.continuous ? null : track!.instanceId)} />
  </span>
{/snippet}
{#snippet roomButton()}
  <span class="on"><IconButton plain icon={icons.users} label={`Listening together: ${listening.members.join(', ')}`} onclick={() => (listenMenu = true)} /></span>
{/snippet}
{#snippet sleepButton()}
  <span class:on={sleep !== null}>
    <IconButton plain icon={icons.sleep} label={`${sleepName()}. Change`} onclick={() => choose('sleep')} />
  </span>
{/snippet}
{#snippet rateButton()}
  <span class:on={rate !== 1}>
    <IconButton plain icon={icons.speed} text={rate === 1 ? '' : `${rate}×`} label={`Playback speed ${rate}×. Change`} onclick={() => choose('speed')} />
  </span>
{/snippet}

{#snippet lyricsButton()}
  {#if lyrics.length}
    <span class:on={showLyrics}>
      <IconButton plain icon={icons.lyrics} label={showLyrics ? 'Hide the lyrics' : 'Show the lyrics'} onclick={() => (showLyrics = !showLyrics)} />
    </span>
    {#if showLyrics}
      {#if session.role === 'admin'}<IconButton plain icon={icons.refresh} label="Wrong lyrics? Search for others" busy={searchingLyrics()} onclick={() => replaceLyrics(track!, duration)} />{/if}
    {/if}
  {/if}
{/snippet}

{#snippet moreItem(icon: string, text: string, onclick: () => void, value = '', on = false)}
  <button type="button" class:on {onclick}>
    <span class="icon" aria-hidden="true" style:mask-image={`url("${icon}")`}></span>{text}{#if value}<span class="value">{value}</span>{/if}
  </button>
{/snippet}

{#snippet moreLink(icon: string, text: string, href: string, newTab = false)}
  <a {href} target={newTab ? '_blank' : undefined} rel={newTab ? 'noopener noreferrer' : undefined} onclick={closeMore}>
    <span class="icon" aria-hidden="true" style:mask-image={`url("${icon}")`}></span>{text}
  </a>
{/snippet}

<!-- PLAY-32, 36: everything but the everyday controls, by name -->
{#snippet moreMenuButton()}
  <button type="button" class="icon-btn plain" class:tint={player.continuous || sleep !== null || rate !== 1 || speaker || far || player.room} popovertarget="player-more" bind:this={moreButton} aria-label="More player controls" use:tip={'More'}>
    <span class="icon" aria-hidden="true" style:mask-image={`url("${icons.more}")`}></span>
  </button>
{/snippet}
{#snippet moreMenu(style = '')}
  <div class="more" id="player-more" popover="auto" role="group" aria-label="More player controls" bind:this={more} onbeforetoggle={placeMore} {style}>
    {#if !phone.current && track!.trackId != null}
      <div class="rate">Rating <RatingStars item={track} onerror={(text) => toast(text, false)} /></div><!-- RATE-01 -->
      <hr />
    {/if}
    {@render moreItem(icons.radio, 'Start a radio…', () => { closeMore(); showRadio = true; })}
    {@render moreItem(icons.users, 'Listen together…', () => { closeMore(); listenMenu = true; }, player.room ? `${listening.members.length} here` : 'Off', player.room)}
    {@render moreItem(icons.guests, 'Let guests add songs…', () => { closeMore(); guestMenu = true; }, guests.on ? 'On' : 'Off', guests.on)}
    {@render moreItem(icons.pickSongs, 'Pick songs to play…', () => { closeMore(); picker?.show(); })}
    {@render moreItem(icons.continuous, 'Continuous play', () => setContinuous(player.continuous ? null : track!.instanceId), player.continuous ? 'On' : 'Off', !!player.continuous)}
    {#if track!.artistId}{@render moreItem(icons.skipArtist, 'Skip this artist in shuffle', skipArtist, artistSkipped ? 'On' : 'Off', artistSkipped)}{/if}
    {#if track!.albumId}{@render moreItem(icons.skipAlbum, 'Skip this album in shuffle', skipAlbum, albumSkipped ? 'On' : 'Off', albumSkipped)}{/if}
    {@render moreItem(icons.sleep, 'Sleep timer…', () => choose('sleep'), sleep === null ? 'Off' : sleep === 'end' ? 'After this song' : sleepTime(), sleep !== null)}
    {@render moreLink(icons.wakeUp, 'Wake up to music', '/media/wake-up')}
    {@render moreItem(icons.speed, 'Playback speed…', () => choose('speed'), `${rate}×`, rate !== 1)}
    {@render moreItem(icons.cast, 'Play on a TV or speaker…', () => choose('speaker'), far ? far.device : there ? 'Playing there' : speaker ? 'Ready' : 'Off', speaker || !!far)}
    {@render moreItem(icons.quality, 'Music quality…', () => choose('quality'), qualityName(), music.quality !== 'original')}
    {#if canTone && !speaker && !far}{@render moreItem(icons.equalizer, 'Bass and treble…', () => choose('sound'), toneName(tone), !isFlat(tone))}{/if}
    {#if evenable}{@render moreItem(icons.even, 'Even volume', toggleEven, even.on ? 'On' : 'Off', even.on)}
      {@render moreItem(icons.crossfade, 'Crossfade…', () => choose('crossfade'), crossfade ? `${crossfade} s` : 'Off', crossfade > 0)}{/if}
    {#if canTraceless()}{@render moreItem(icons.traceless, 'Without a trace', () => setTraceless(!traceless()), traceless() ? 'On' : 'Off', traceless())}{/if}
    <hr />
    {@render moreLink(icons.saveFile, 'Download this song', `/api/instances/${track!.instanceId}/trackfiles/${track!.trackFileId}/stream?download=true`, true)}
    {@render moreLink(icons.library, admin ? 'Lidarr library' : 'Music', `/lidarr/${track!.instanceId}`)}
    {@render moreLink(icons.playlist, 'My songs', '/liked')}
    {#if !phone.current}{@render moreItem(icons.keyboard, 'Keyboard shortcuts', () => { closeMore(); showKeys = true; }, '?')}{/if}
  </div>
{/snippet}

{#snippet byline()}
  {#if artistUrl}<a href={artistUrl}>{track!.artist}</a>{:else}{track!.artist}{/if} – <a href={track!.albumUrl}>{track!.album}</a>
{/snippet}

{#snippet cover(cls: string)}<!-- UI-81 -->
  {#if track?.cover && track.cover !== noCover}<img class={cls} src={track.cover} alt="" onerror={() => (noCover = track.cover)} />{:else}<span class="{cls} blank" aria-hidden="true"><span class="icon" style:mask-image={`url("${icons.music}")`}></span></span>{/if}
{/snippet}

{#if track && !phone.current}
  <!-- PLAY-14: desktop, three zones: the song, the transport over the seek bar, then the tools. -->
  <div class="card player" role="region" aria-label="Player" bind:offsetHeight={barHeight}>
    <div class="song">
      {@render cover('cover')}
      <div class="what">
        <strong title={track.title}><a href={track.albumUrl}>{track.title}</a></strong>
        <span class="muted small">{@render byline()}</span>
      </div>
      <div class="likes">{@render likes()}</div>
    </div>
    <div class="centre">
      {@render transport(false)}
      {@render seek()}
    </div>
    <div class="tools">
      <div class="volume">
        <IconButton plain icon={mutedNow || volumeNow === 0 ? icons.volumeMute : icons.volume} label={mutedNow ? 'Unmute' : 'Mute'} onclick={() => setMuted(!mutedNow)} />
        <input type="range" min="0" max="1" step="0.01" value={volumeNow} disabled={!!far && far.volume === null} oninput={(e) => setVolume(Number(e.currentTarget.value))} aria-label="Volume"
          style:--p={`${(mutedNow ? 0 : volumeNow) * 100}%`} />
      </div>
      {@render lyricsButton()}
      <!-- PLAY-32: these three are set in the ⋮ menu, and shown here only while on -->
      <span class="active">
        {#if far}<span class="on"><IconButton plain icon={icons.cast} label={`Playing on ${far.device}`} onclick={() => choose('speaker')} /></span>{/if}
        {#if player.room}{@render roomButton()}{/if}
        {#if guests.on}<span class="on"><IconButton plain icon={icons.guests} label="Guests can add songs" onclick={() => (guestMenu = true)} /></span>{/if}
        {#if player.continuous}{@render continuousButton()}{/if}
        {#if sleep !== null}{@render sleepButton()}{/if}
        {#if rate !== 1}{@render rateButton()}{/if}
      </span>
      {@render queueButton()}
      {#if pipApi()}<!-- PLAY-15 -->
        <span class:on={!!popped}><IconButton plain icon={icons.popOut} label={popped ? 'Close the pop-out player' : 'Pop out the player'} onclick={popOut} /></span>
      {/if}
      {@render moreMenuButton()}
      <!-- PLAY-13: stops the music and empties the queue, which hides the player until a song is played again -->
      <IconButton plain icon={icons.clear} label="Close the player" onclick={clearQueue} />
    </div>
    {@render moreMenu(`top: ${moreAt.top}px; right: ${moreAt.right}px`)}
    {#if player.error}<p class="error small" role="alert">{player.error}</p>{/if}
    {@render endPrompt()}
    {#if showLyrics && lyrics.length}<div class="lyrics-pane"><Lyrics lines={lyrics} {time} seek={controls.seek} /></div>{/if}
  </div>
{:else if track}
  <!-- PLAY-14: phones, a mini player docked at the bottom; tapping the song opens the full card. -->
  <div class="mini" role="region" aria-label="Player" use:swipe={swiped}>
    <div class="line" style:--p={`${percent}%`} aria-hidden="true"></div>
    <button type="button" class="open" onclick={() => (expanded = true)} aria-label={`Open the player: ${track.title}, ${track.artist}`}>
      {@render cover('thumb')}
      <span class="what">
        <strong>{track.title}</strong>
        <span class="muted small">{track.artist} – {track.album}</span>
      </span>
    </button>
    {@render playButton(false)}
    <IconButton plain icon={icons.skipForward} label="Next track" disabled={player.index >= player.queue.length - 1} onclick={next} />
    {#if player.error}<p class="error small" role="alert">{player.error}</p>{/if}
    {@render endPrompt()}
  </div>

  <dialog class="sheet" bind:this={sheet} aria-label="Player" onclose={() => (expanded = false)} use:swipe={swiped}>
    {#if expanded}
      <header>
        <IconButton plain icon={icons.minimise} label="Minimise the player" onclick={() => (expanded = false)} />
        <span class="small muted">Now playing · <Count n={player.index + 1} /> of <Count n={player.queue.length} /></span>
        <IconButton plain icon={icons.clear} label="Close the player" onclick={clearQueue} />
      </header>
      {#if showLyrics && lyrics.length}<div class="lyrics-pane"><Lyrics lines={lyrics} {time} seek={controls.seek} /></div>{:else}{@render cover('art')}{/if}
      <div class="title-row">
        <div class="what">
          <strong><a href={track.albumUrl}>{track.title}</a></strong>
          <span class="muted">{@render byline()}</span>
        </div>
        <div class="likes">{@render likes()}{#if track.trackId != null}<RatingStars item={track} onerror={(text) => toast(text, false)} />{/if}<!-- RATE-01 --></div>
      </div>
      {@render seek()}
      {@render transport(true)}
      <div class="tools">
        {#if far}<span class="on"><IconButton plain icon={icons.cast} label={`Playing on ${far.device}`} onclick={() => choose('speaker')} /></span>{/if}
        {#if player.room}{@render roomButton()}{/if}
        {@render lyricsButton()}
        {@render queueButton()}
        {@render shuffleButton()}
        {@render repeatButton()}
        {@render moreMenuButton()}
      </div>
      {@render moreMenu()}
      {#if player.error}<p class="error small" role="alert">{player.error}</p>{/if}
      {@render endPrompt()}
      <Toasts />
    {/if}
  </dialog>
{/if}

{#if track && !farAudio}
  {#each (speaker ? [track] : [fading?.song, track, upcoming]).filter((q) => !!q) as q (speaker ? 'speaker' : q.key)}<!-- in this order: one that moves in the page stops -->
    {@const live = q.key === track.key}
    <audio bind:this={elements[q.key]} preload={live ? 'metadata' : 'auto'}
      src={speaker ? speakerUrls[q.key] : address(q)}
      onemptied={() => (speakerReady = false)} onloadedmetadata={(e) => { speakerReady = true; if (live) { duration = lengthOf(e.currentTarget); loaded(); } }}
      ondurationchange={(e) => { if (live) duration = lengthOf(e.currentTarget); }}
      ontimeupdate={() => live && progress()}
      onplay={() => { if (live) player.paused = false; }}
      onplaying={() => { if (live) failures = 0; if (live && track && track.key !== lastPlayed) { lastPlayed = track.key; played(track); } }}
      onpause={(e) => { if (live && !e.currentTarget.error) { /* Chrome also pauses one that failed: failed() decides that */ player.paused = true; savePosition(e.currentTarget.currentTime); } }}
      onseeking={() => live && player.room && listening.sought()} onseeked={() => live && listening.arrived()}
      onended={() => live && ended()} onerror={() => live && failed()}></audio>
  {/each}
{/if}

<svelte:window onkeydown={onkey} onscroll={closeMore} onresize={closeMore} />
<svelte:document onvisibilitychange={looked} />

<Shortcuts bind:open={showKeys} keys={shortcuts} about="They work anywhere in RnHuntarr, except while typing or in a dialog; the player's need a song loaded." />

<Modal bind:open={() => choosing !== '', (v) => { if (!v) choosing = ''; }} title={choosing === 'sound' ? 'Bass and treble' : choosing === 'speaker' ? 'Play on a TV or speaker' : choosing === 'quality' ? 'Music quality' : choosing === 'speed' ? 'Playback speed' : choosing === 'crossfade' ? 'Crossfade' : 'Sleep timer'}>
  {#if choosing === 'crossfade'}<p class="muted small">How long the end of a song and the start of the next one overlap. Songs of one album after another don't.</p>{/if}
  {#if choosing === 'quality'}<p class="muted small">Original plays the file as it is. Smaller uses about a fifth of the data of a FLAC; the first time, a song takes a few seconds to start. For this device only.</p>{/if}
  {#if choosing === 'speaker'}
    {#if far}<p>Playing on {far.device}.</p>
    {:else}<p class="muted small">The queue plays on there when you close RnHuntarr. Crossfade, even volume, playback speed and your bass and treble are off meanwhile.</p>{/if}
    {#if speakerProblem}<p class="error" role="alert">{speakerProblem}</p>{/if}
  {/if}
  {#if choosing === 'sound'}
    <p class="muted small">For all music on this device.</p>
    <div class="tone">
      {#each parts as [part, name] (part)}
        <label><span>{name}</span> <input type="range" min={-most} max={most} step="1" value={tone[part]} aria-valuetext={`${tone[part]} decibels`} oninput={(e) => setTone({ [part]: Number(e.currentTarget.value) })} style:--p={`${((tone[part] + most) / (2 * most)) * 100}%`} />
          <span class="muted small" aria-hidden="true">{tone[part] > 0 ? '+' : ''}{tone[part]} dB</span></label>
      {/each}
    </div>
  {/if}
  <div class="choices">
    {#if choosing === 'sound'}
      {#each tones as [name, t] (name)}<button type="button" class:primary={toneName(tone) === name} aria-pressed={toneName(tone) === name} onclick={() => setTone(t)}>{name}</button>{/each}
    {:else if choosing === 'speaker'}
      {#if far}<button type="button" class="primary" onclick={backHere}>Play it here again</button>{/if}
      {#if !speaker}<CastDevices what="TV or speaker" onpick={toSpeaker} />{/if}
      {#if !canAirPlay || far}<!-- a Chromecast only -->
      {:else if onlyHere(location.hostname)}<p>AirPlay can't reach “{location.hostname}”. Open RnHuntarr by its address on your network first.</p>
      {:else if !speaker}<button type="button" onclick={() => setSpeaker(true)}>AirPlay: get the music ready</button>
      {:else}
        <button type="button" class="primary" disabled={!speakerReady} onclick={() => audio && pickTv(audio as HTMLAudioElement)}>{!speakerReady ? 'Getting it ready…' : there ? 'Choose another one, or stop' : 'Choose a TV or speaker'}</button>
        {#if !there}<button type="button" onclick={() => setSpeaker(false)}>Play it here after all</button>{/if}
      {/if}
    {:else if choosing === 'quality'}
      {#each qualities() as [q, name] (q)}<button type="button" class:primary={q === music.quality} aria-pressed={q === music.quality} onclick={() => pickQuality(q)}>{name}</button>{/each}
    {:else if choosing === 'speed'}
      {#each rates as r (r)}<button type="button" class:primary={r === rate} aria-pressed={r === rate} onclick={() => setRate(r)}>{r}×</button>{/each}
    {:else if choosing === 'crossfade'}
      {#each crossfades as s (s)}<button type="button" class:primary={s === crossfade} aria-pressed={s === crossfade} onclick={() => setCrossfade(s)}>{s ? `${s} seconds` : 'Off'}</button>{/each}
    {:else}
      {#each sleepSteps as s (s)}<button type="button" class:primary={s === sleep} aria-pressed={s === sleep} onclick={() => setSleep(s)}>{sleepChoice(s)}</button>{/each}
    {/if}
  </div>
</Modal>

<Modal bind:open={listenMenu} title="Listen together"><ListenTogether onjoined={() => (listenMenu = false)} /></Modal>
<Modal bind:open={guestMenu} title="Let guests add songs"><Guests /></Modal>

<Modal bind:open={showRadio} title="Start a radio">
  {#if track}
    <p class="muted small">Random songs, one after another, starting after “{track.title}”. They replace the rest of the queue.</p>
    <RadioChoices {track} onstart={() => (showRadio = false)} />
  {/if}
</Modal>

{#if track}<SongPicker bind:this={picker} id={track.instanceId} button={false} playing={track.artistId ? { id: track.artistId, name: track.artist } : null} />{/if}
<AddToPlaylist bind:this={saver} button={false} songs={() => savable} />

<!-- The queue, in a modal. -->
<Modal bind:open={showQueue} title={`Queue · ${formatCount(player.queue.length)} ${player.queue.length === 1 ? 'song' : 'songs'}`} wide>
  <div class="queue-head">
    <span class="muted small">Click a song to play it, or drag it to move it. A song leaves the queue once it has played.{#if player.continuous} Continuous play is on: when the queue runs out, a random song is added.{/if}</span>
    <span class="head-actions">
      <button type="button" class="small" disabled={!savable.length} onclick={() => saver?.show()}>Save as playlist…</button>
      <a class="small" href="/queues" onclick={() => (showQueue = false)}>Playlists</a>
      <button type="button" class="small" onclick={() => { clearQueue(); showQueue = false; }}>Clear queue</button>
    </span>
  </div>
  <div class="queue-find">
    <input type="search" placeholder="Find a song" aria-label="Find a song in the queue" bind:value={find} />
    <button type="button" class="link small" disabled={!listed.length} onclick={() => (ticks.ids = pickPage(ticks.ids, listed))}>{listed.length && ticked.size === listed.length ? 'Select none' : 'Select all'}</button>
  </div>
  {#if ticked.size}
    <div class="bulk" role="toolbar" aria-label="Selected songs">
      <strong class="small" role="status"><Count n={ticked.size} /> selected</strong>
      <IconButton labelled icon={icons.playNext} text="Play next" label="Play the selected songs next" onclick={() => { upNextMany(ticked); ticks.clear(); }} />
      <IconButton labelled icon={icons.clear} tone="danger" text="Remove" label="Remove the selected songs from the queue" onclick={removeTicked} />
      <button type="button" class="link small" onclick={() => ticks.clear()}>Clear selection</button>
    </div>
  {/if}
  {#if !listed.length}<p class="muted">No song in the queue matches. <button type="button" class="link" onclick={() => (find = '')}>Clear the search</button></p>{/if}
  {@const found = new Set(listed)}
  <ol class="queue">
    {#each player.queue as q, i (q.key)}
      {#if found.has(q.key)}
      <li value={i + 1} class:current={i === player.index} class:drop-target={dragOver === i && dragFrom !== i} class:dragged={dragFrom === i}
        draggable="true" ondragstart={(e) => { dragFrom = i; e.dataTransfer?.setData('text/plain', q.title); }}
        ondragover={(e) => { if (dragFrom !== null) { e.preventDefault(); dragOver = i; } }}
        ondragleave={() => { if (dragOver === i) dragOver = null; }}
        ondrop={(e) => { e.preventDefault(); dropAt(i); }} ondragend={() => { [dragFrom, dragOver] = [null, null]; }}>
        <input type="checkbox" checked={ticked.has(q.key)} aria-label={`Select ${q.title}`} onclick={(e) => ticks.pick(listed, q.key, e.shiftKey)} />
        <button type="button" class="link" onclick={() => playAt(i)} aria-current={i === player.index || undefined}>
          {q.title} <span class="muted">· {q.artist} – {q.album}{#if q.asked !== undefined}{' '}· added by {q.asked || 'a guest'}{/if}</span>
        </button>
        <span class="row-actions">
          <IconButton plain icon={icons.playNext} label={`Play ${q.title} next`} disabled={i === player.index || i === player.index + 1} onclick={() => upNext(i)} />
          <IconButton plain icon={icons.moveUp} label={`Move ${q.title} up`} disabled={i === 0} onclick={() => move(i, -1)} />
          <IconButton plain icon={icons.moveDown} label={`Move ${q.title} down`} disabled={i === player.queue.length - 1} onclick={() => move(i, 1)} />
          <IconButton plain icon={icons.clear} label={`Remove ${q.title} from the queue`} onclick={() => { remove(i); toast(`Removed ${q.title} from the queue.`, true, { label: 'Undo', run: () => restore(i, q) }); }} />
        </span>
      </li>
      {/if}
    {/each}
  </ol>
</Modal>

<style>
  .tone { display: grid; gap: 0.25rem; margin-bottom: 1rem; }
  .tone label { display: grid; grid-template-columns: 4rem minmax(0, 1fr) 3.5rem; align-items: center; gap: 0.75rem; min-height: 2.75rem; }
  .tone label span:last-child { text-align: right; }
  /* PLAY-14 desktop: it sticks to the top while the page scrolls (PLAY-07). */
  .player { position: sticky; top: var(--topbar-height, 0px); z-index: 1; margin: 0 0 1rem; padding: 0.75rem 1rem;
    display: grid; grid-template-columns: minmax(0, 1fr) minmax(16rem, 1.4fr) minmax(max-content, 1fr); align-items: center; gap: 0.5rem 1.25rem;
    background: linear-gradient(120deg, color-mix(in srgb, var(--accent) 9%, var(--panel)), var(--panel) 55%);
    box-shadow: 0 6px 18px rgb(0 0 0 / 0.18); }
  .player > .error, .player > .ended { grid-column: 1 / -1; margin: 0; }
  .mini > .ended { flex-basis: 100%; margin: 0; }
  .sheet > .ended { margin: 0; }
  .ended .link { padding: 0; min-height: 0; border: none; background: none; color: var(--accent); font: inherit; cursor: pointer; }
  .lyrics-pane { display: grid; grid-template-rows: minmax(0, 1fr); }
  .player > .lyrics-pane { grid-column: 1 / -1; height: min(20rem, 40vh); text-align: center; }
  .sheet > .lyrics-pane { flex: 1; min-height: 0; }
  .song { display: flex; align-items: center; gap: 0.75rem; min-width: 0; }
  .cover, .thumb, .art { flex: none; object-fit: cover; border-radius: var(--radius-sm); background: var(--panel-2);
    box-shadow: 0 2px 8px rgb(0 0 0 / 0.25); }
  .cover { width: 3.25rem; height: 3.25rem; }
  .blank { display: grid; place-items: center; color: var(--muted); }
  .blank .icon { width: 40%; height: 40%; }
  .what { display: grid; min-width: 0; line-height: 1.3; }
  .what > * { overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
  .what a { color: var(--muted); text-decoration: none; }
  .what strong a { color: inherit; }
  .what a:hover { color: var(--accent); }
  .likes { display: flex; flex: none; align-items: center; }
  .likes :global(.icon-btn) { width: 2rem; height: 2rem; }
  .centre { display: grid; gap: 0.15rem; }
  .transport { display: flex; justify-content: center; align-items: center; gap: 0.5rem; }
  .transport :global(.icon-btn) { width: 2.1rem; height: 2.1rem; color: var(--text); }
  .transport :global(.icon-btn .icon) { width: 1.2rem; height: 1.2rem; }
  .transport.big { gap: 1.5rem; }
  .transport.big :global(.icon-btn) { width: 3rem; height: 3rem; border-radius: 50%; }
  .transport.big :global(.icon-btn .icon) { width: 1.6rem; height: 1.6rem; }
  .play { display: grid; place-items: center; width: 2.5rem; height: 2.5rem; min-height: 0; padding: 0; border-radius: 50%; border: none;
    background: var(--accent); color: var(--accent-text); box-shadow: 0 3px 10px color-mix(in srgb, var(--accent) 40%, transparent); }
  .play .icon { width: 1.25rem; height: 1.25rem; }
  .play.big { width: 4.25rem; height: 4.25rem; }
  .play.big .icon { width: 2rem; height: 2rem; }
  @media not ((hover: none) and (pointer: coarse)) { .play:hover:not(:disabled) { background: var(--accent); filter: brightness(1.1); border: none; } }
  .seek { display: flex; align-items: center; gap: 0.6rem; font-size: 0.75rem; color: var(--muted); font-variant-numeric: tabular-nums; }
  .time { min-width: 2.5rem; text-align: center; }
  /* Our own slider: a rounded track filled to --p, with a thumb that shows on hover (always on touch screens). */
  input[type='range'] { flex: 1; min-width: 0; height: 1rem; min-height: 0; margin: 0; padding: 0; border: none; background: none;
    appearance: none; cursor: pointer; --fill: var(--accent); --rail: color-mix(in srgb, var(--muted) 30%, transparent); }
  input[type='range']:disabled { cursor: default; --fill: var(--muted); }
  input[type='range']::-webkit-slider-runnable-track { height: 4px; border-radius: 2px;
    background: linear-gradient(to right, var(--fill) var(--p, 0%), var(--rail) var(--p, 0%)); }
  input[type='range']::-moz-range-track { height: 4px; border-radius: 2px; background: var(--rail); }
  input[type='range']::-moz-range-progress { height: 4px; border-radius: 2px; background: var(--fill); }
  input[type='range']::-webkit-slider-thumb { appearance: none; width: 12px; height: 12px; margin-top: -4px; border-radius: 50%;
    background: var(--text); border: none; opacity: 0; transition: opacity var(--ease); }
  input[type='range']::-moz-range-thumb { width: 12px; height: 12px; border-radius: 50%; background: var(--text); border: none; opacity: 0; transition: opacity var(--ease); }
  input[type='range']:is(:hover, :focus-visible)::-webkit-slider-thumb { opacity: 1; }
  input[type='range']:is(:hover, :focus-visible)::-moz-range-thumb { opacity: 1; }
  input[type='range']:focus-visible { outline: none; box-shadow: none; }
  input[type='range']:focus-visible::-webkit-slider-runnable-track { box-shadow: var(--ring); }
  @media (pointer: coarse) {
    input[type='range']::-webkit-slider-thumb { opacity: 1; width: 16px; height: 16px; margin-top: -6px; }
    input[type='range']::-moz-range-thumb { opacity: 1; width: 16px; height: 16px; }
  }
  .tools { display: flex; align-items: center; justify-content: flex-end; gap: 0.1rem; }
  .tools :global(.icon-btn) { width: 2rem; height: 2rem; }
  .on :global(.icon-btn) { color: var(--accent); }
  .transport > span:not(.on) :global(.icon-btn) { color: var(--muted); }
  .transport > span :global(.icon-btn .icon) { width: 1rem; height: 1rem; }
  .active { display: contents; }
  .choices { display: flex; flex-wrap: wrap; gap: 0.5rem; }
  /* PLAY-32: the ⋮ menu */
  .more { position: fixed; inset: auto; margin: 0; min-width: 16rem; max-height: calc(100dvh - 6rem); overflow-y: auto; padding: 0.3rem; color: var(--text);
    border: 1px solid var(--border); border-radius: var(--radius-sm); background: var(--panel); box-shadow: 0 10px 28px rgb(0 0 0 / 0.35); }
  .more:popover-open { display: grid; }
  .more > :is(button, a) { display: flex; align-items: center; justify-content: flex-start; gap: 0.6rem; min-height: 0; padding: 0.45rem 0.6rem; border: none;
    border-radius: var(--radius-sm); background: none; color: inherit; font: inherit; text-align: left; text-decoration: none; }
  .more > :is(button, a):is(:hover, :focus-visible) { background: var(--panel-2); }
  .more .icon { color: var(--muted); }
  .more .value { margin-left: auto; padding-left: 1rem; color: var(--muted); font-size: 0.85rem; }
  .more .on :is(.icon, .value) { color: var(--accent); }
  .rate { display: flex; align-items: center; justify-content: space-between; padding: 0.35rem 0.6rem; }
  .more hr { width: 100%; margin: 0.25rem 0; border: none; border-top: 1px solid var(--border); }
  .volume { display: flex; align-items: center; margin-right: 0.35rem; }
  .volume input { width: 5.5rem; flex: none; }
  .sheet .more { inset: auto 0.75rem calc(0.75rem + env(safe-area-inset-bottom)); width: auto; }
  .sheet .more > :is(button, a) { min-height: 44px; }
  /* Narrow desktops (and tablets): the "on" icons, then the volume slider, give way to the song and the seek bar; the ⋮ is tinted instead. */
  @media (max-width: 1300px) {
    .active { display: none; }
    .tools .tint { color: var(--accent); }
  }
  @media (max-width: 1100px) {
    .player { grid-template-columns: minmax(0, 1fr) minmax(14rem, 1.3fr) auto; gap: 0.5rem 0.75rem; }
    .volume input { display: none; }
  }
  @media (max-width: 1000px) { /* no room for three side by side: the transport and seek bar get a row of their own */
    .player { grid-template-columns: minmax(0, 1fr) auto; }
    .centre { grid-area: 2 / 1 / auto / -1; }
  }

  /* PLAY-14 phones: the mini player, docked above the bottom edge with a progress hairline. */
  :global(.content:has(> .mini)) { padding-bottom: calc(5.25rem + env(safe-area-inset-bottom)); }
  .mini { position: fixed; z-index: 2; left: calc(0.5rem + env(safe-area-inset-left)); right: calc(0.5rem + env(safe-area-inset-right));
    bottom: calc(0.5rem + env(safe-area-inset-bottom)); display: flex; flex-wrap: wrap; align-items: center; gap: 0.25rem 0.5rem;
    padding: 0.5rem 0.6rem 0.5rem 0.5rem; overflow: hidden; border: 1px solid var(--border); border-radius: var(--radius);
    background: color-mix(in srgb, var(--panel) 88%, transparent); backdrop-filter: blur(14px);
    box-shadow: 0 8px 24px rgb(0 0 0 / 0.35); }
  .mini .line { position: absolute; left: 0; right: 0; top: 0; height: 2px;
    background: linear-gradient(to right, var(--accent) var(--p), transparent var(--p)); }
  .mini .open { flex: 1; min-width: 0; display: flex; align-items: center; gap: 0.6rem; padding: 0; min-height: 0; border: none;
    background: none; color: inherit; text-align: left; font: inherit; }
  .mini .open:hover { background: none; }
  .thumb { width: 2.75rem; height: 2.75rem; }
  .mini .play { width: 2.4rem; height: 2.4rem; box-shadow: none; }
  .mini :global(.icon-btn) { width: 2.4rem; height: 2.4rem; color: var(--text); }
  .mini :global(.icon-btn .icon) { width: 1.25rem; height: 1.25rem; }
  .mini > .error { flex-basis: 100%; margin: 0; }

  /* The full card: a sheet over the page, the cover large. */
  .sheet { width: 100%; max-width: 100%; height: 100%; max-height: 100%; margin: 0; padding: calc(0.75rem + env(safe-area-inset-top)) 1.25rem calc(1.25rem + env(safe-area-inset-bottom));
    border: none; border-radius: 0; color: var(--text);
    background: linear-gradient(180deg, color-mix(in srgb, var(--accent) 22%, var(--panel)), var(--bg) 70%); }
  .sheet[open] { display: flex; flex-direction: column; gap: 1rem; animation: rise 0.22s ease-out; }
  .sheet::backdrop { background: rgb(0 0 0 / 0.5); }
  @keyframes rise { from { transform: translateY(12%); opacity: 0; } }
  @media (prefers-reduced-motion: reduce) { .sheet[open] { animation: none; } }
  .sheet header { display: flex; align-items: center; justify-content: space-between; }
  .sheet header :global(.icon-btn) { width: 2.5rem; height: 2.5rem; color: var(--text); }
  .sheet header :global(.icon-btn .icon) { width: 1.25rem; height: 1.25rem; }
  .art { width: min(100%, 22rem, 42vh); aspect-ratio: 1; height: auto; margin: auto auto 0; border-radius: var(--radius); box-shadow: 0 14px 40px rgb(0 0 0 / 0.45); }
  .art.blank .icon { width: 30%; height: 30%; }
  .title-row { display: flex; align-items: center; gap: 0.5rem; margin-top: 0.5rem; }
  .title-row .what { flex: 1; }
  .title-row strong { font-size: 1.2rem; }
  .title-row .likes :global(.icon-btn) { width: 2.5rem; height: 2.5rem; }
  .title-row .likes :global(.icon-btn .icon) { width: 1.3rem; height: 1.3rem; }
  .sheet .seek input { height: 1.5rem; }
  .sheet .tools { flex-wrap: wrap; justify-content: space-around; margin-bottom: auto; }
  .sheet .tools :global(.icon-btn) { width: 2.75rem; height: 2.75rem; }
  .sheet .tools :global(.icon-btn .icon) { width: 1.25rem; height: 1.25rem; }
  .sheet > .error { margin: 0; }
  audio { display: none; }
  .queue { max-height: 60vh; overflow-y: auto; margin: 0; padding-left: 1.75rem; }
  .queue-head { display: flex; flex-wrap: wrap; justify-content: space-between; align-items: center; gap: 0.5rem; margin-bottom: 0.5rem; }
  .queue-find { display: flex; align-items: center; gap: 0.75rem; margin-bottom: 0.5rem; }
  .queue-find input { flex: 1; min-width: 0; max-width: 20rem; }
  .queue li { display: flex; align-items: center; gap: 0.5rem; }
  .queue li.current { font-weight: 600; }
  .queue li[draggable='true'] { cursor: grab; }
  .queue li.dragged { opacity: 0.5; }
  .queue li.drop-target { box-shadow: inset 0 2px 0 var(--accent); }
  .queue .link { flex: 1; text-align: left; background: none; border: none; padding: 0.2rem 0; color: inherit; font: inherit; cursor: pointer; }
  .row-actions { display: flex; white-space: nowrap; }
  .head-actions { display: flex; align-items: center; gap: 0.75rem; }
</style>
