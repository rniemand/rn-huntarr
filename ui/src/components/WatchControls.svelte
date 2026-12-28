<script lang="ts">
  import { untrack } from 'svelte';
  import { MediaQuery } from 'svelte/reactivity';
  import * as icons from '../lib/icons';
  import IconButton from './IconButton.svelte';
  import Shortcuts from './Shortcuts.svelte';
  import { clock, Scrub } from '../lib/scrub.svelte';
  import { canShare, shareLink } from '../lib/share';
  import { message } from '../lib/api';
  import { session } from '../lib/session.svelte';
  import { canTraceless, setTraceless, traceless } from '../lib/traceless.svelte';
  import { languageKey, languageName, languages, savedLanguage } from '../lib/subtitles.svelte';
  import { chapterAt, chapterName, cueLooks, cueSizes, lowerHeight, sleeps, type AudioTrack, type Chapter, type CueLook, type CueSize, type Sleep, type Spoken, type Subtitle } from '../lib/watch';
  import { reactions } from '../lib/reactions';
  import { canNight, nightKey, takeSound } from '../lib/night';
  import EpisodeMenu from './EpisodeMenu.svelte';
  import TogetherMenu from './TogetherMenu.svelte';
  import TvMenu from './TvMenu.svelte';
  import type { Party } from '../lib/party.svelte';

  // WATCH-03/04: the video player's own controls, over the picture. They hide while it plays and nobody touches anything.
  let { video, length, title, detail, poster, converted, failed, next, follows, onnext, auto, onauto, previous, onprevious, onclose, onreport, onkeep, reporting, onfind, subtitles, subtitle, subtitleState, onsubtitle, seconds, second, onsecond, single, oneverywhere, audioTracks, audioTrack, onaudio, heights, height, kept, onheight, onlower, late, onlate, sleep, sleepAt, onsleep, cues, oncues, look, onlook, chapters, episodes, filled, onfilled, pictures, party, onstart, onleave, tv, onTv, ontv, oncast, onsaid }: { video: HTMLVideoElement; length: number; title: string; detail: string | null; poster: string | null;
    converted: boolean; failed: boolean; next: string | null; follows: string; onnext: () => void; auto: boolean; onauto: (on: boolean) => void; previous: string | null; onprevious: () => void; onclose: () => void; onreport: () => void; onkeep: (at: number) => void; reporting: boolean; onfind: ((language: string, own?: File) => Promise<string>) | null;
    subtitles: Subtitle[]; subtitle: string | null; subtitleState: string; onsubtitle: (track: Subtitle | null) => void; seconds: string[]; second: string; onsecond: (language: string) => void; single: Spoken[]; oneverywhere: (what: Spoken) => void;
    audioTracks: AudioTrack[]; audioTrack: number | null; onaudio: (track: AudioTrack) => void; heights: number[]; height: number | null; kept: boolean; onheight: (to: number | null) => void; onlower: (to: number) => void; late: number; onlate: (seconds: number) => void; sleep: Sleep; sleepAt: number; onsleep: (to: Sleep) => void; cues: CueSize; oncues: (size: CueSize) => void; look: CueLook; onlook: (look: CueLook) => void; chapters: Chapter[];
    episodes: { id: string; series: number; item: string; onpick: (episode: number) => void } | null;
    filled: boolean; onfilled: (on: boolean) => void; pictures: string | null; party: Party | null; onstart: () => void; onleave: () => void;
    tv: boolean; onTv: boolean; ontv: (on: boolean) => void; oncast: (device: string, over: boolean) => Promise<void>; onsaid: (() => void) | null } = $props();

  let time = $state(0);
  let duration = $state(0);
  let paused = $state(true);
  let ended = $state(false);
  let ready = $state(false); // something is loaded, so it can seek
  let busy = $state(true); // waiting for picture
  let loaded = $state<[number, number][]>([]);
  const total = $derived(duration || length);
  const scrub = new Scrub(() => video, () => total);
  const at = $derived(scrub.target ?? time);
  const part = (t: number) => `${total ? Math.min(100, (t / total) * 100) : 0}%`;

  function read() {
    time = video.currentTime;
    duration = Number.isFinite(video.duration) ? video.duration : 0;
    [paused, ended, ready] = [video.paused, video.ended, video.readyState > 0];
    busy = video.seeking || video.readyState < 3;
    loaded = Array.from({ length: video.buffered.length }, (_, i) => [video.buffered.start(i), video.buffered.end(i)]);
  }
  // WATCH-52: when it is over at this speed; later the longer it is paused
  let now = $state(Date.now());
  $effect(() => {
    const t = setInterval(() => (now = Date.now()), 10_000);
    return () => clearInterval(t);
  });
  $effect(() => {
    const events = ['timeupdate', 'durationchange', 'play', 'pause', 'ended', 'seeking', 'seeked', 'waiting', 'playing', 'canplay', 'progress', 'emptied', 'loadedmetadata'];
    for (const e of events) video.addEventListener(e, read);
    untrack(read);
    return () => { for (const e of events) video.removeEventListener(e, read); };
  });

  // WATCH-05: nothing new for this long: the server can't keep up. It goes on trying; giving up is the stream's to say.
  let slow = $state(false);
  $effect(() => {
    slow = false;
    if (!busy || !converted || failed) return;
    const t = setTimeout(() => (slow = true), 15_000);
    return () => clearTimeout(t);
  });

  const lower = $derived(lowerHeight(heights, height));

  // Not only once it's ready: an iPhone saving power loads nothing before Play is tapped.
  const toggle = () => { if (!video.paused) video.pause(); else video.play().catch(() => {}); };

  const volumeKey = 'rn-huntarr.volume'; // PLAY-14's: one volume for music and video, remembered in this browser
  const stored = Number(localStorage.getItem(volumeKey) ?? 1);
  let volume = $state(Number.isFinite(stored) ? Math.min(1, Math.max(0, stored)) : 1);
  let muted = $state(false);
  $effect(() => {
    video.volume = volume;
    video.muted = muted;
    localStorage.setItem(volumeKey, String(volume));
  });

  // WATCH-39: takes the sound over only once it's on and playing: before the user did something here a browser keeps it silent
  let night = $state(canNight && localStorage.getItem(nightKey) === '1');
  let sound: ReturnType<typeof takeSound> | undefined;
  $effect(() => {
    if (night && !paused && !tv) sound ??= takeSound(video); // WATCH-58: a TV gets the sound itself
    sound?.set(night);
  });
  $effect(() => () => sound?.close());
  function setNight() {
    night = !night;
    localStorage.setItem(nightKey, night ? '1' : '0');
  }

  function louder(by: number) {
    volume = Math.min(1, Math.max(0, Math.round((volume + by) * 100) / 100));
    if (by > 0) muted = false;
  }

  // WATCH-24: kept from one episode to the next, until the player closes. A new stream starts at the default rate, so that is set too.
  const speeds = [0.5, 0.75, 1, 1.25, 1.5, 1.75, 2];
  let speed = $state(1);
  $effect(() => {
    video.defaultPlaybackRate = video.playbackRate = party ? 1 : speed; // WATCH-45: together, everyone plays at the same speed
  });
  const ends = $derived(total && !ended ? new Date(now + ((total - at) / (party ? 1 : speed)) * 1000).toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' }) : '');
  const mbits: Record<number, number> = { 1080: 8, 720: 4, 480: 1.5 }; // WATCH-27: as WatchPlan.Qualities
  const faster = (by: number) => party || (speed = speeds[Math.min(speeds.length - 1, Math.max(0, speeds.indexOf(speed) + by))]);

  // WATCH-24: Firefox has its own button for it
  const canPip = document.pictureInPictureEnabled;
  function pip() {
    if (document.pictureInPictureElement) void document.exitPictureInPicture();
    else if (ready) video.requestPictureInPicture().catch(() => {});
  }

  // WATCH-25
  let language = $state(savedLanguage());
  let finding = $state(false);
  let found = $state('');
  let own = $state<HTMLInputElement>(); // SUBS-23
  async function find(file?: File) {
    localStorage.setItem(languageKey, language);
    [finding, found] = [true, ''];
    try {
      found = (await onfind?.(language, file)) ?? '';
    } catch (e) {
      found = message(e);
    } finally {
      finding = false;
    }
  }
  const about = $derived(`${title} ${detail}`); // a new stream of the same one isn't another
  $effect(() => {
    void about;
    found = ''; // that was about the last one
  });

  // The page goes full screen, not the video, so our controls and their tooltips come along. iPhones only let the video (WATCH-03).
  type IPhoneVideo = HTMLVideoElement & { webkitEnterFullscreen?: () => void };
  let full = $state(document.fullscreenElement !== null);
  const canFill = $derived(document.fullscreenEnabled || 'webkitEnterFullscreen' in video);
  // WATCH-49: also with the phone's rotation locked; a computer refuses, and leaving full screen undoes it
  const sideways = () => (video.videoWidth >= video.videoHeight ? (screen.orientation as ScreenOrientation & { lock?: (to: 'landscape') => Promise<void> })?.lock?.('landscape') : undefined);
  function fill() {
    if (document.fullscreenElement) void document.exitFullscreen();
    else if (document.fullscreenEnabled) document.documentElement.requestFullscreen().then(sideways).catch(() => {});
    else if (ready) (video as IPhoneVideo).webkitEnterFullscreen?.();
  }
  $effect(() => () => { if (document.fullscreenElement) void document.exitFullscreen(); });

  type Menu = 'tv' | 'subtitles' | 'audio' | 'quality' | 'speed' | 'sleep' | 'episodes' | 'chapters' | 'together' | 'more';
  const phone = new MediaQuery('max-width: 600px'); // WATCH-51: the buttons at the top would leave the title no room
  let menu = $state<'' | Menu>(''); // WATCH-15, WATCH-21, WATCH-27, WATCH-24
  const open = (which: Menu, any: boolean) => (menu = menu === which || !any ? '' : which);
  let showKeys = $state(false);
  // WATCH-33
  const sleepName = $derived(sleep === null ? 'Sleep timer' : sleep === 'end' ? 'Sleep timer: pauses at the end of this one'
    : `Sleep timer: pauses at ${new Date(sleepAt).toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' })}`);
  let controls = $state<HTMLElement>();
  let away = $state(false); // nobody did anything for a while
  let timer: ReturnType<typeof setTimeout> | undefined;
  const shown = $derived(!away || paused || failed || !!menu || showKeys || reporting || scrub.target !== null);
  function wake() {
    away = false;
    clearTimeout(timer);
    timer = setTimeout(() => (controls?.querySelector(':focus-visible') ? wake() : (away = true)), 3000);
  }
  $effect(() => {
    untrack(wake);
    return () => clearTimeout(timer);
  });
  // A mouse plays and pauses by clicking the picture; a finger shows and hides the controls, and tapping again at once skips at the
  // sides (each further tap once more) and goes full screen in the middle.
  let touch = false; // from pointerdown: not every browser says it with the click
  let lastTap = -Infinity;
  function tapped(e: MouseEvent & { currentTarget: HTMLElement }) {
    if (menu) menu = '';
    else if (!touch) toggle();
    else {
      const again = e.timeStamp - lastTap < 350;
      lastTap = e.timeStamp;
      const x = e.clientX / e.currentTarget.clientWidth;
      if (again) {
        wake();
        if (x < 0.35 || x > 0.65) scrub.skip(x < 0.5 ? -10 : 10);
        else { lastTap = -Infinity; fill(); }
      } else if (shown && !paused) away = true;
      else wake();
    }
  }

  // The system's media controls (lock screen, Windows' media flyout, media keys). They play and pause the video by themselves.
  $effect(() => {
    if (!('mediaSession' in navigator)) return;
    const session = navigator.mediaSession;
    session.metadata = title ? new MediaMetadata({ ...(detail ? { title: detail, artist: title } : { title }), artwork: poster ? [{ src: poster }] : [] }) : null;
    session.setPositionState?.(); // the browser reads it from the video, not from the last song
    const handlers: [MediaSessionAction, MediaSessionActionHandler | null][] = [
      ['nexttrack', next ? onnext : null],
      ['previoustrack', previous ? onprevious : null],
      ['stop', onclose],
      ['seekbackward', (d) => scrub.skip(-(d.seekOffset || 10))],
      ['seekforward', (d) => scrub.skip(d.seekOffset || 10)],
      ['seekto', (d) => { if (d.seekTime !== undefined) seek(d.seekTime); }],
    ];
    for (const [action, handler] of handlers) session.setActionHandler(action, handler);
    return () => {
      session.metadata = null;
      for (const [action] of handlers) session.setActionHandler(action, null);
    };
  });
  function seek(to: number) {
    if (!ready) return;
    scrub.drag(to);
    scrub.commit();
  }

  // WATCH-62
  const moment = () => { if (ready) void shareLink(`${location.pathname}?at=${Math.floor(at)}`, `${[title, detail].filter(Boolean).join(' ')} at ${clock(at)}`); };

  // WATCH-31
  const hasKeys = !matchMedia('(pointer: coarse)').matches; // a phone has no use for the button
  const keys: [string, string][] = [
    ['Space or K', 'Play / pause'], ['← / →', 'Back / forward 10 seconds'], ['0 to 9', 'Jump to that tenth of the video'], ['↑ / ↓', 'Louder / quieter'], ['M', 'Mute / unmute'],
    ['P / N', 'Previous / next episode'], ['< / >', 'Slower / faster'], ['C', 'Subtitles'], ['B', 'What did they say? Back 10 seconds, with subtitles'], ['A', 'Audio track'], ['E', 'Episodes'], ['H', 'Chapters'], ['W', 'Watch together'], ['T', 'Sleep timer'], ['L', canShare ? 'Share this moment' : 'Copy a link to this moment'], ['R', 'Save this moment, with a note'], ['F', 'Full screen'], ['Z', 'Fill the screen, or show the whole picture'], ...(canNight ? [['V', 'Night mode: evens out quiet and loud'] as [string, string]] : []),
    ...(canPip ? [['I', 'Picture in picture'] as [string, string]] : []), ['S', 'Stop, and keep your place'], ['?', 'These shortcuts'],
  ];

  function onkey(e: KeyboardEvent) {
    if (showKeys || reporting) return; // the dialog's
    if (e.ctrlKey || e.metaKey || e.altKey || !(e.target instanceof Element)) return;
    wake();
    if (failed) return;
    if (e.key === 'Escape') menu = '';
    const k = e.key.length === 1 ? e.key.toLowerCase() : e.key;
    if (e.target.closest('select')) return; // letters pick a language
    if (k === ' ' && e.target.closest('button, a')) return; // Space presses the focused button
    if (k.startsWith('Arrow') && e.target.closest('.volume input')) return; // and arrows move the volume
    if (/^[0-9]$/.test(k)) return e.repeat ? undefined : seek((total * Number(k)) / 10);
    const run = ({ '?': () => (showKeys = true), ' ': toggle, k: toggle, l: moment, r: () => ready && onkeep(at), ArrowLeft: () => scrub.skip(-10), ArrowRight: () => scrub.skip(10), ArrowUp: () => louder(0.1), ArrowDown: () => louder(-0.1), f: fill, m: () => (muted = !muted), v: () => canNight && setNight(), n: () => next && onnext(), p: () => previous && onprevious(), s: onclose, i: pip, '<': () => faster(-1), '>': () => faster(1), b: () => ready && onsaid?.(), c: () => open('subtitles', subtitles.length > 0 || !!onfind), a: () => open('audio', audioTracks.length > 1), e: () => open('episodes', !!episodes), h: () => open('chapters', chapters.length > 0), t: () => open('sleep', true), w: () => open('together', ready || !!party), z: () => onfilled(!filled) } as Record<string, () => void>)[k];
    if (!run || (e.repeat && !k.startsWith('Arrow'))) return;
    e.preventDefault();
    run();
  }

  // A slider moved by pointer keeps the focus, and can count as the keyboard's, which would keep the controls up.
  // So does a button clicked: Space would press it again instead of playing and pausing. The keyboard's own click has no detail.
  const clicked = (e: MouseEvent) => { if (e.detail && e.target instanceof Element) e.target.closest('button')?.blur(); };
  const letGo = (e: PointerEvent & { currentTarget: HTMLElement }) => e.currentTarget.blur();

  let hover = $state<number | null>(null); // the time under the mouse
  function over(e: PointerEvent & { currentTarget: HTMLElement }) {
    const { left, width } = e.currentTarget.getBoundingClientRect();
    hover = e.pointerType === 'mouse' && width ? Math.max(0, Math.min(1, (e.clientX - left) / width)) * total : null;
  }
  const bubble = $derived(scrub.target ?? hover);
  const chapter = $derived(chapterAt(chapters, at)); // WATCH-40
  function jump(to: number) {
    menu = '';
    seek(to);
  }

  // WATCH-38: the picture there, one for every 10 seconds, once the pointer rests: each is made when it's asked for
  const spot = $derived(pictures && bubble !== null && total ? Math.floor(bubble / 10) * 10 : null);
  let picture = $state<string | null>(null);
  $effect(() => {
    picture = null;
    if (spot === null) return;
    const t = setTimeout(() => (picture = `${pictures}?at=${spot}`), 150);
    return () => clearTimeout(t);
  });
</script>

{#snippet everything(what: Spoken)}<!-- WATCH-53 -->
  {#if single.includes(what)}<button type="button" onclick={() => { oneverywhere(what); menu = ''; }}>Use for everything<span class="muted">This choice is only for this show</span></button>{/if}
{/snippet}

<svelte:window onkeydown={onkey} onpointermove={(e) => { if (e.pointerType === 'mouse') wake(); }} />
<Shortcuts bind:open={showKeys} {keys} about="They work while a video is open in the player." />
<svelte:document onfullscreenchange={() => (full = document.fullscreenElement !== null)} />

<!-- The keyboard has Space and K for this; the button below says it to a screen reader. -->
<!-- svelte-ignore a11y_click_events_have_key_events, a11y_no_static_element_interactions -->
<div class="picture" class:away={!shown} onpointerdown={(e) => (touch = e.pointerType === 'touch')} onclick={tapped} ondblclick={() => { if (!touch) fill(); }}></div>
{#if busy && !failed && !(paused && ready && !video.seeking)}
  <div class="wait" role="status">
    <span class="spinner" aria-label="Loading"></span>
    {#if slow}
      <p>{kept ? "The video isn't arriving fast enough to play it." : "The server can't convert this video fast enough to play it."}{#if !kept && session.role === 'admin'}{' '}Encoding it first makes a copy that plays without converting.{/if}</p>
      {#if lower}<button type="button" class="primary" onclick={() => onlower(lower)}>Play in lower quality ({lower}p)</button>{/if}
    {/if}
  </div>
{/if}

<!-- svelte-ignore a11y_click_events_have_key_events, a11y_no_static_element_interactions -->
<div class="over" class:away={!shown} bind:this={controls} onfocusin={wake} onclickcapture={wake} onclick={clicked}>
  <header>
    <IconButton icon={icons.clear} label="Close the player" onclick={onclose} />
    <h1>{title || 'Player'}{#if detail}<span class="muted">{' '}{detail}</span>{/if}{#if traceless()}<span class="muted">{' '}· without a trace</span>{/if}</h1>
    {#if failed}
      <div class="tools"><IconButton icon={icons.report} label="Report a problem" onclick={onreport} /></div>
    {:else}
      <!-- up here: the row below has no room for them on a phone. There they are behind one button, and what each opens stays where it is. -->
      <div class="tools">
        {#if phone.current}
          <div class="pick">
            <IconButton icon={icons.more} on={!!party || sleep !== null || tv || traceless()} label="More" onclick={() => open('more', true)} />
            {#if menu === 'more'}
              <div class="menu down" role="group" aria-label="More">
                {#if episodes}<button type="button" onclick={() => (menu = 'episodes')} {@attach (b) => b.focus()}>Episodes</button>{/if}
                {#if chapters.length}<button type="button" disabled={!ready} onclick={() => (menu = 'chapters')}>Chapters{#if chapter}<span class="muted">{chapter.name}</span>{/if}</button>{/if}
                <button type="button" aria-pressed={!!party} disabled={(!ready && !party) || tv} onclick={() => (menu = 'together')}>Watch together{#if party}<span class="muted">{party.heard?.state.members.length ?? 1} watching</span>{/if}</button>
                {#if !failed}<button type="button" aria-pressed={tv} disabled={!ready && !tv} onclick={() => (menu = 'tv')}>Play on a TV{#if onTv}<span class="muted">Playing there</span>{/if}</button>{/if}
                {#if canNight}<button type="button" aria-pressed={night} onclick={() => { setNight(); menu = ''; }}>Night mode<span class="muted">Quiet speech louder, loud scenes quieter</span></button>{/if}
                <button type="button" aria-pressed={filled} onclick={() => { onfilled(!filled); menu = ''; }}>Fill the screen<span class="muted">Cuts off the edges</span></button>
                <button type="button" aria-pressed={sleep !== null} onclick={() => (menu = 'sleep')}>Sleep timer{#if sleep !== null}<span class="muted">{sleepName.replace('Sleep timer: p', 'P')}</span>{/if}</button>
                <button type="button" disabled={!ready} onclick={() => { menu = ''; moment(); }}>{canShare ? 'Share this moment' : 'Copy a link to this moment'}<span class="muted">{clock(at)}</span></button>
                <button type="button" disabled={!ready} onclick={() => { menu = ''; onkeep(at); }}>Save this moment<span class="muted">With a note, to find it again</span></button>
                {#if canTraceless()}<button type="button" aria-pressed={traceless()} onclick={() => { setTraceless(!traceless()); menu = ''; }}>Without a trace<span class="muted">Keeps no history and no place</span></button>{/if}
                <button type="button" onclick={() => { menu = ''; onreport(); }}>Report a problem</button>
              </div>
            {/if}
          </div>
        {/if}
        {#if episodes}
          <div class="pick">
            {#if !phone.current}<IconButton icon={icons.episodes} label="Episodes" onclick={() => open('episodes', true)} />{/if}
            {#if menu === 'episodes'}
              <div class="menu down" role="group" aria-label="Episodes">
                <EpisodeMenu {...episodes} onpick={(e) => { menu = ''; if (e !== Number(episodes.item)) episodes.onpick(e); }} />
              </div>
            {/if}
          </div>
        {/if}
        {#if chapters.length}
          <div class="pick"><!-- WATCH-40 -->
            {#if !phone.current}<IconButton icon={icons.chapters} label={chapter ? `Chapters: ${chapter.name}` : 'Chapters'} disabled={!ready} onclick={() => open('chapters', true)} />{/if}
            {#if menu === 'chapters'}
              <div class="menu down" role="group" aria-label="Chapters">
                {#each chapters as c, i (i)}
                  <button type="button" aria-pressed={i === chapter?.index} onclick={() => jump(c.from)} {@attach (b) => { if (untrack(() => i === (chapter?.index ?? 0))) b.focus(); }}>{chapterName(chapters, i)}<span class="muted">{clock(c.from)}</span></button>
                {/each}
              </div>
            {/if}
          </div>
        {/if}
        <div class="pick"><!-- WATCH-45 -->
          {#if !phone.current}<IconButton icon={icons.users} on={!!party} label={party ? `Watching together: ${party.heard?.state.members.length ?? 1}` : 'Watch together'} disabled={(!ready && !party) || tv} onclick={() => open('together', true)} />{/if}
          {#if menu === 'together'}
            <div class="menu down" role="group" aria-label="Watch together">
              <TogetherMenu {party} {onstart} onleave={() => { menu = ''; onleave(); }} />
            </div>
          {/if}
        </div>
        {#if !failed}
          <div class="pick"><!-- WATCH-58 -->
            {#if !phone.current}<IconButton icon={icons.cast} on={tv} label={onTv ? 'Playing on the TV' : 'Play on a TV'} disabled={!ready && !tv} onclick={() => open('tv', true)} />{/if}
            {#if menu === 'tv'}
              <div class="menu down" role="group" aria-label="Play on a TV"><TvMenu {video} {tv} {onTv} {ready} together={!!party} {ontv} {oncast} /></div>
            {/if}
          </div>
        {/if}
        {#if canNight && !phone.current}<IconButton icon={icons.night} on={night} label={night ? 'Night mode is on. Turn off (V)' : 'Night mode: quiet speech louder, loud scenes quieter (V)'} onclick={setNight} />{/if}
        <!-- WATCH-36 -->
        {#if !phone.current}<IconButton icon={icons.fillScreen} on={filled} label={filled ? 'Show the whole picture (Z)' : 'Fill the screen: cuts off the edges (Z)'} onclick={() => onfilled(!filled)} />{/if}
        <div class="pick">
          {#if !phone.current}<IconButton icon={icons.sleep} on={sleep !== null} label={sleepName} onclick={() => open('sleep', true)} />{/if}
          {#if menu === 'sleep'}
            <div class="menu down" role="group" aria-label="Sleep timer">
              {#each sleeps as s (s)}
                <button type="button" aria-pressed={s === sleep} onclick={() => { onsleep(s); menu = ''; }} {@attach (b) => { if (untrack(() => s === sleep)) b.focus(); }}>{s === null ? 'Off' : s === 'end' ? 'At the end of this one' : `In ${s} minutes`}</button>
              {/each}
            </div>
          {/if}
        </div>
        {#if !phone.current}<IconButton icon={icons.share} label={canShare ? 'Share this moment (L)' : 'Copy a link to this moment (L)'} disabled={!ready} onclick={moment} />{/if}
        {#if !phone.current}<IconButton icon={icons.playlistAdd} label="Save this moment (R)" disabled={!ready} onclick={() => onkeep(at)} />{/if}
        {#if !phone.current && canTraceless()}<IconButton icon={icons.traceless} on={traceless()} label={traceless() ? 'Without a trace: nothing you play is kept. Turn off' : 'Without a trace: keep no history and no place of what you play here'} onclick={() => setTraceless(!traceless())} />{/if}
        {#if !phone.current}<IconButton icon={icons.report} label="Report a problem" onclick={onreport} />{/if}
      </div>
    {/if}
  </header>
  {#if !failed}
    <div class="bottom">
      {#if party}<div class="react" role="group" aria-label="Send a reaction to everyone watching"><!-- WATCH-66 -->
        {#each Object.entries(reactions) as [what, [sign, name]] (what)}<button type="button" aria-label={name} title={name} disabled={!party.heard} onclick={() => party.react(what).catch(() => {})}>{sign}</button>{/each}
      </div>{/if}
      <div class="track" role="presentation" onpointermove={over} onpointerleave={() => (hover = null)}>
        <div class="rail" aria-hidden="true">
          {#each loaded as [from, to] (from)}<span class="loaded" style:left={part(from)} style:right={`calc(100% - ${part(to)})`}></span>{/each}
          <span class="played" style:width={part(at)}></span>
          {#each chapters as c, i (i)}{#if c.from > 0 && c.from < total}<span class="mark" style:left={part(c.from)}></span>{/if}{/each}
        </div>
        {#if bubble !== null && total}<span class="bubble" style:--at={part(bubble)} aria-hidden="true">
          {#key picture}{#if picture}<img src={picture} alt="" onerror={(e) => e.currentTarget.remove()} />{/if}{/key}{#if chapters.length}<span class="in">{chapterAt(chapters, bubble)?.name}</span>{/if}{clock(bubble)}</span>{/if}
        <input type="range" min="0" max={total} step="any" value={at} disabled={!ready} aria-label="Seek" aria-valuetext={`${clock(at)} of ${clock(total)}`}
          oninput={(e) => scrub.drag(Number(e.currentTarget.value))} onchange={scrub.commit} onpointerup={(e) => { scrub.commit(); letGo(e); }} />
      </div>
      <div class="buttons">
        <IconButton icon={paused ? icons.play : icons.pause} label={ended ? 'Play again' : paused ? 'Play' : 'Pause'} onclick={toggle} />
        <IconButton icon={icons.stop} label="Stop, and keep your place" onclick={onclose} />
        <IconButton icon={icons.back10} label="Back 10 seconds" disabled={!ready} onclick={() => scrub.skip(-10)} />
        {#if onsaid}<IconButton icon={icons.whatSaid} label="What did they say? Back 10 seconds, with subtitles (B)" disabled={!ready} onclick={onsaid} />{/if}<!-- WATCH-59 -->
        <IconButton icon={icons.forward10} label="Forward 10 seconds" disabled={!ready} onclick={() => scrub.skip(10)} />
        {#if previous}<IconButton icon={icons.skipBack} label={`Previous episode: ${previous}`} onclick={onprevious} />{/if}
        {#if next}<IconButton icon={icons.skipForward} label={`Next ${follows}: ${next}`} onclick={onnext} />
          <IconButton icon={icons.autoNext} on={auto} label={auto ? `The next ${follows} starts by itself. Turn off` : `The next ${follows} waits for you. Start it by itself`} onclick={() => onauto(!auto)} />{/if}
        <div class="volume">
          <IconButton icon={muted || volume === 0 ? icons.volumeMute : icons.volume} label={muted ? 'Unmute' : 'Mute'} onclick={() => (muted = !muted)} />
          <input type="range" min="0" max="1" step="0.05" bind:value={volume} oninput={() => (muted = false)} onpointerup={letGo} aria-label="Volume" style:--p={`${(muted ? 0 : volume) * 100}%`} />
        </div>
        {#if audioTracks.length > 1}
          <div class="pick">
            <IconButton icon={icons.audioTrack} label="Audio track" onclick={() => open('audio', true)} />
            {#if menu === 'audio'}
              <div class="menu" role="group" aria-label="Audio track">
                {#each audioTracks as t (t.key)}
                  {@const on = t.key === audioTrack}
                  <button type="button" aria-pressed={on} onclick={() => { if (!on) onaudio(t); menu = ''; }} {@attach (b) => { if (on) b.focus(); }}>{t.label}</button>
                {/each}
                {@render everything('audio')}
              </div>
            {/if}
          </div>
        {/if}
        <div class="pick">
          <IconButton icon={icons.subtitles} label="Subtitles" disabled={!subtitles.length && !onfind} onclick={() => open('subtitles', true)} />
          {#if menu === 'subtitles'}
            <div class="menu" role="group" aria-label="Subtitles">
              {#each [null, ...subtitles] as t (t?.key)}
                {@const on = (t?.key ?? null) === subtitle}
                <button type="button" aria-pressed={on} onclick={() => { if (!on) onsubtitle(t); menu = ''; }} {@attach (b) => { if (on) b.focus(); }}>
                  {t?.label ?? 'Off'}{#if on && subtitleState}<span class="muted" role="status">{subtitleState}</span>{:else if t?.picture}<span class="muted">Pictures: the video is converted to show them</span>{/if}
                </button>
              {/each}
              {@render everything('subtitles')}
              {#if subtitles.some((t) => t.key === subtitle && !t.picture)}<!-- WATCH-20 -->
                <div class="timing" role="group" aria-label="Subtitle timing">
                  <button type="button" aria-label="Show subtitles earlier" onclick={() => onlate(late - 0.25)}>−</button>
                  <span role="status">{late ? `${Math.abs(late)} s ${late > 0 ? 'later' : 'earlier'}` : 'Timing: as in the file'}</span>
                  <button type="button" aria-label="Show subtitles later" onclick={() => onlate(late + 0.25)}>+</button>
                </div>
                {#if late}<span class="muted small">Kept for this video, for everyone</span>{/if}
                {#if seconds.length && !tv}<label class="timing"><span>Also show</span><!-- WATCH-64 -->
                  <select value={seconds.includes(second) ? second : ''} onchange={(e) => onsecond(e.currentTarget.value)}><option value="">Nothing else</option>{#each seconds as l (l)}<option value={l}>{languageName(l)}</option>{/each}</select>
                </label>{/if}
                <label class="timing"><span>Size</span><!-- WATCH-34 -->
                  <select value={cues} onchange={(e) => oncues(e.currentTarget.value as CueSize)}>{#each cueSizes as [size, name] (size)}<option value={size}>{name}</option>{/each}</select>
                </label>
                {#each Object.entries(cueLooks) as [key, { label, choices }] (key)}<!-- WATCH-41 -->
                  <label class="timing"><span>{label}</span>
                    <select value={look[key as keyof CueLook]} onchange={(e) => onlook({ ...look, [key]: e.currentTarget.value })}>{#each choices as [value, name] (value)}<option {value}>{name}</option>{/each}</select>
                  </label>
                {/each}
              {/if}
              {#if onfind}
                <div class="find" role="group" aria-label="Add subtitles">
                  <select aria-label="Language of the subtitles" bind:value={language} disabled={finding}>
                    {#each languages as [code, name] (code)}<option value={code}>{name}</option>{/each}
                  </select>
                  <button type="button" disabled={finding} onclick={() => find()}>{finding ? 'Working…' : 'Find online'}</button>
                  <button type="button" disabled={finding} title="An SRT file from this device, in the language chosen here. It is saved beside the video, for everyone" onclick={() => own?.click()}>Add a file…</button>
                  <input class="own" type="file" accept=".srt" aria-label="Subtitle file" tabindex="-1" bind:this={own} onchange={(e) => { const file = e.currentTarget.files?.[0]; e.currentTarget.value = ''; if (file) void find(file); }} />
                  {#if found}<p class="muted" role="status">{found}</p>{/if}
                </div>
              {/if}
            </div>
          {/if}
        </div>
        <div class="pick"><!-- WATCH-27 -->
          <IconButton icon={icons.quality} label={height ? `Quality: ${height}p` : 'Quality'} disabled={!heights.length} onclick={() => open('quality', true)} />
          {#if menu === 'quality'}
            <div class="menu" role="group" aria-label="Quality">
              {#each [null, ...heights] as h (h)}
                <button type="button" aria-pressed={h === height} onclick={() => { if (h !== height) onheight(h); menu = ''; }} {@attach (b) => { if (untrack(() => h === height)) b.focus(); }}>
                  {h ? `${h}p` : 'Automatic'}<!-- WATCH-55 --><span class="muted">{h ? `Converted, up to ${mbits[h]} Mbit/s` : height ? 'The file’s own picture if this browser can play it' : kept ? 'Now: the file’s own picture' : 'Now: converted, up to 1080p'}</span>
                </button>
              {/each}
              <p class="muted note">Kept for every video on this device.</p>
            </div>
          {/if}
        </div>
        <div class="pick">
          <IconButton icon={icons.speed} disabled={!!party} label={party ? 'Speed: normal while watching together' : speed === 1 ? 'Speed' : `Speed: ${speed}×`} onclick={() => open('speed', true)} />
          {#if menu === 'speed'}
            <div class="menu" role="group" aria-label="Speed">
              {#each speeds as x (x)}
                <button type="button" aria-pressed={x === speed} onclick={() => { speed = x; menu = ''; }} {@attach (b) => { if (untrack(() => x === speed)) b.focus(); }}>{x === 1 ? 'Normal' : `${x}×`}</button>
              {/each}
            </div>
          {/if}
        </div>
        {#if canPip}<IconButton icon={icons.popOut} label="Picture in picture" disabled={!ready} onclick={pip} />{/if}
        {#if hasKeys}<IconButton icon={icons.keyboard} label="Keyboard shortcuts (?)" onclick={() => (showKeys = true)} />{/if}
        <span class="time">{clock(at)} / {clock(total)}{#if ends}<span class="ends">Ends at {ends}</span>{/if}</span>
        {#if canFill}<span class="end"><IconButton icon={full ? icons.fullScreenExit : icons.fullScreen} label={full ? 'Leave full screen' : 'Full screen'} onclick={fill} /></span>{/if}
      </div>
    </div>
  {/if}
</div>

<style>
  .picture { position: absolute; inset: 0; touch-action: manipulation; }
  :global(body:has(.watch .over.away) > .tooltip) { display: none; } /* a button's tip goes with the controls */
  .picture.away { cursor: none; }
  .wait { position: absolute; inset: 0; display: grid; place-content: center; justify-items: center; gap: 1rem; padding: 1rem; text-align: center; pointer-events: none; }
  .wait .spinner { width: 3rem; height: 3rem; border-width: 4px; }
  .wait p { margin: 0; max-width: 30rem; padding: 0.6rem 0.9rem; border-radius: var(--radius-sm); background: rgb(0 0 0 / 0.75); }
  .wait button { position: relative; z-index: 1; min-height: 2.75rem; pointer-events: auto; }
  .over { position: absolute; inset: 0; display: flex; flex-direction: column; justify-content: space-between; pointer-events: none; transition: opacity 0.2s;
    text-shadow: 0 1px 3px rgb(0 0 0 / 0.8); }
  .over.away { opacity: 0; }
  .over:not(.away) :is(header, .bottom) { pointer-events: auto; }
  header { position: relative; z-index: 1; display: flex; align-items: center; gap: 0.75rem; background: linear-gradient(rgb(0 0 0 / 0.75), transparent);
    padding: calc(0.6rem + env(safe-area-inset-top)) calc(0.9rem + env(safe-area-inset-right)) 2rem calc(0.9rem + env(safe-area-inset-left)); }
  h1 { margin: 0; min-width: 0; font-size: 1.05rem; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
  h1 .muted { font-weight: 400; }
  .bottom { background: linear-gradient(transparent, rgb(0 0 0 / 0.8));
    padding: 2rem calc(0.9rem + env(safe-area-inset-right)) calc(0.6rem + env(safe-area-inset-bottom)) calc(0.9rem + env(safe-area-inset-left)); }
  .react { display: flex; justify-content: center; gap: 0.15rem; }
  .react button { width: 2.75rem; min-height: 2.75rem; padding: 0; border: none; background: none; font-size: 1.5rem; line-height: 1; }
  .react button:hover { background: rgb(255 255 255 / 0.15); }
  .buttons { display: flex; align-items: center; gap: 0.35rem; }
  .over :global(.icon-btn) { width: 2.75rem; height: 2.75rem; border-color: transparent; background: transparent; }
  .over :global(.icon-btn .icon) { width: 1.4rem; height: 1.4rem; }
  .over :global(.icon-btn.on) { color: var(--accent); } /* WATCH-32 */
  .volume { display: flex; align-items: center; }
  .volume input { width: 6rem; }
  .time { padding: 0 0.5rem; font-size: 0.9rem; font-variant-numeric: tabular-nums; white-space: nowrap; }
  .ends { margin-left: 0.75rem; opacity: 0.8; }
  .end { margin-left: auto; }
  @media (max-width: 1000px) { .buttons { flex-wrap: wrap; } .time { order: -1; flex: 1 0 100%; } } /* a line of its own: there is no room beside the buttons */
  .pick { position: relative; }
  .menu { position: absolute; bottom: calc(100% + 0.5rem); left: 50%; translate: -50%; display: grid; width: max-content; max-width: min(22rem, 100vw - 2rem); max-height: 55vh; overflow-y: auto;
    padding: 0.35rem; border-radius: var(--radius); background: rgb(20 24 29 / 0.97); text-shadow: none; }
  .tools { display: flex; margin-left: auto; }
  .menu.down { inset: calc(100% + 0.25rem) 0 auto auto; translate: none; }
  .menu :global(button) { display: block; min-height: 2.5rem; padding: 0.4rem 0.75rem 0.4rem 2rem; border: none; background: none; color: inherit; text-align: left; font-weight: 400; overflow-wrap: anywhere; }
  .menu :global(button[aria-pressed='true']) { color: var(--accent); font-weight: 600; }
  .menu :global(button[aria-pressed='true']::before) { content: '✓'; margin-left: -1.35rem; margin-right: 0.5rem; }
  .note { margin: 0; padding: 0.4rem 0.75rem 0.4rem 2rem; font-size: 0.8rem; }
  .menu :global(button .muted) { display: block; font-size: 0.8rem; font-weight: 400; }
  .timing { display: flex; flex-direction: row; align-items: center; justify-content: space-between; gap: 0.5rem; margin-top: 0.35rem; padding-top: 0.35rem; border-top: 1px solid rgb(255 255 255 / 0.2); }
  .timing span { font-size: 0.85rem; font-variant-numeric: tabular-nums; }
  .timing button { width: 2.75rem; min-height: 2.75rem; padding: 0; text-align: center; font-size: 1.2rem; }
  .find { display: grid; grid-template-columns: 1fr auto; gap: 0.5rem; margin-top: 0.35rem; padding: 0.5rem 0.35rem 0.35rem; border-top: 1px solid rgb(255 255 255 / 0.2); }
  .find button { min-height: 2.75rem; padding: 0.4rem 0.75rem; border: 1px solid rgb(255 255 255 / 0.35); border-radius: var(--radius-sm); }
  .find select { min-height: 2.75rem; }
  .own { display: none; }
  .find button + button { grid-column: 1 / 3; }
  .find p { grid-column: 1 / 3; margin: 0; font-size: 0.85rem; overflow-wrap: anywhere; }
  .track { position: relative; height: 1.75rem; }
  .rail { position: absolute; inset: 50% 0 auto; height: 5px; transform: translateY(-50%); border-radius: 3px; overflow: hidden; background: rgb(255 255 255 / 0.25); }
  .rail span { position: absolute; inset-block: 0; }
  .loaded { background: rgb(255 255 255 / 0.35); }
  .played { left: 0; background: var(--accent); }
  .rail .mark { width: 3px; background: rgb(0 0 0 / 0.85); }
  .bubble .in { display: block; max-width: 14rem; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
  .bubble { position: absolute; left: var(--at); bottom: 100%; transform: translateX(-50%); padding: 0.1rem 0.45rem; border-radius: 5px; background: rgb(0 0 0 / 0.85); font-size: 0.85rem;
    font-variant-numeric: tabular-nums; text-align: center; pointer-events: none; }
  .bubble:has(img) { left: clamp(7.5rem, var(--at), 100% - 7.5rem); padding: 0.25rem; }
  .bubble img { display: block; width: 14rem; height: auto; margin-bottom: 0.15rem; border-radius: 4px; }
  input[type='range'] { display: block; height: 100%; min-height: 0; margin: 0; padding: 0; border: none; background: none; appearance: none; cursor: pointer; }
  .track input { position: absolute; inset: 0; width: 100%; touch-action: none; }
  .volume input { height: 2.75rem; }
  .volume input::-webkit-slider-runnable-track { height: 4px; border-radius: 2px; background: linear-gradient(to right, #fff var(--p), rgb(255 255 255 / 0.3) var(--p)); }
  .volume input::-moz-range-track { height: 4px; border-radius: 2px; background: rgb(255 255 255 / 0.3); }
  .volume input::-moz-range-progress { height: 4px; border-radius: 2px; background: #fff; }
  input[type='range']::-webkit-slider-thumb { appearance: none; width: 14px; height: 14px; border: none; border-radius: 50%; background: #fff; }
  .volume input::-webkit-slider-thumb { margin-top: -5px; }
  input[type='range']::-moz-range-thumb { width: 14px; height: 14px; border: none; border-radius: 50%; background: #fff; }
  input[type='range']:focus-visible { outline: 2px solid var(--accent); outline-offset: 2px; border-radius: 4px; box-shadow: none; }
  @media (max-width: 480px) { .buttons { position: relative; flex-wrap: wrap; column-gap: 0; } .buttons :global(.icon-btn) { width: calc((100vw - 1.8rem) / 7); } /* up to fourteen, in two rows */
    .pick { position: static; } .menu { left: 0; right: 0; bottom: 100%; translate: none; width: auto; max-width: none; } .menu.down { inset: calc(100% - 1.5rem) 0.5rem auto; } }
  @media (max-width: 600px) { .tools .pick { position: static; } .menu.down { inset: calc(100% - 1.5rem) 0.5rem auto auto; min-width: 14rem; } }
  @media (hover: none) and (pointer: coarse) { .volume input { display: none; } } /* phones have buttons for it */
</style>
