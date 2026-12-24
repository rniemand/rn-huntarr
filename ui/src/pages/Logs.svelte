<script module lang="ts">
  const kept = { source: 'all', instance: '', minLevel: 0, search: '' }; // LOG-10: kept while the app is open, as the library galleries' filters are
</script>

<script lang="ts">
  import { onDestroy, tick } from 'svelte';
  import { get } from '../lib/api';
  import { refreshSession } from '../lib/session.svelte';
  import { appTitles, type InstanceStatus } from '../lib/settings';
  import { copyText } from '../lib/toast.svelte';
  import Count from '../components/Count.svelte';
  import IconButton from '../components/IconButton.svelte';
  import * as icons from '../lib/icons';
  import { formatCount } from '../lib/count';
  import { urlParam } from '../lib/url';

  // LOG-04: live view of GET /api/logs/stream (LOG-03). Lines are plain text, never HTML.
  const sources: [string, string][] = [
    ['all', 'All'], ['sonarr', 'Sonarr'], ['radarr', 'Radarr'], ['lidarr', 'Lidarr'], ['plex', 'Plex'], ['system', 'System'],
  ];
  const levels = ['DEBUG', 'INFO', 'WARNING', 'ERROR', 'CRITICAL'];
  const MAX_LINES = 12000; // more than the largest backlog has
  const BACKLOGS = [5, 50, 300, 1024].map((kb) => kb * 1024); // LOG-12: what is asked for at first and by each Load earlier

  interface Line { id: number; text: string; level: number }

  const asked = urlParam('source'); // PLEX-13: a link to one source's lines
  if (sources.some(([value]) => value === asked)) Object.assign(kept, { source: asked, instance: '', minLevel: 0, search: '' });
  let source = $state(kept.source);
  let instance = $state(kept.instance);
  let minLevel = $state(kept.minLevel);
  let search = $state(kept.search);
  $effect(() => void Object.assign(kept, { source, instance, minLevel, search }));
  let autoScroll = $state(true);
  // LOG-07: Pause holds new lines back (still capped) until Resume, so the view stays still to read
  let paused = $state(false);
  let held: Line[] = [];
  let heldCount = $state(0);
  function resume() {
    const all = lines.concat(held);
    lines = all.length > MAX_LINES ? all.slice(-MAX_LINES) : all;
    held = [];
    heldCount = 0;
    paused = false;
  }
  let lines = $state<Line[]>([]);
  let connection = $state<'connecting' | 'live' | 'retrying' | 'closed'>('connecting');
  let instances = $state<InstanceStatus[]>([]);
  let view: HTMLElement | undefined = $state();

  let backlog = $state(0); // of BACKLOGS
  let shownBefore = $state<number | null>(null); // lines there were when more was asked for
  let everything = $state(false); // and no more came
  let fromEnd = 0;
  /** LOG-12: starts the stream again from further back; the line being read stays where it is. */
  function earlier() {
    if (view) fromEnd = view.scrollHeight - view.scrollTop;
    const had = lines.length;
    [paused, following] = [false, false];
    backlog++;
    connect();
    shownBefore = had;
  }
  const isMore = $derived(!everything && backlog < BACKLOGS.length - 1);

  let nextId = 0;
  let lastLevel = 1;
  let stream: EventSource | null = null;
  let retry: ReturnType<typeof setTimeout> | undefined;
  let settle: ReturnType<typeof setTimeout> | undefined;

  get<InstanceStatus[]>('/api/status').then((s) => {
    instances = s;
    if (instance && !choices.some((i) => i.instance_id === instance)) choose(); // the kept one was removed
  }).catch(() => {});
  const choices = $derived(instances.filter((i) => source === 'all' || i.app === source));

  function levelOf(text: string): number {
    const m = text.match(/ - (DEBUG|INFO|WARNING|ERROR|CRITICAL) - /);
    if (m) lastLevel = levels.indexOf(m[1]);
    return lastLevel; // continuation lines (stack traces) take their entry's level
  }

  function connect() {
    stream?.close();
    clearTimeout(retry);
    lines = [];
    held = [];
    heldCount = 0;
    lastLevel = 1;
    shownBefore = null;
    connection = 'connecting';
    const query = new URLSearchParams({ app: source, backlog: String(BACKLOGS[backlog]) });
    if (instance) query.set('instance', instance);
    const es = new EventSource(`/api/logs/stream?${query}`);
    stream = es;
    let batch: Line[] = [];
    es.onopen = () => {
      if (!paused) lines = []; // after a lost connection the backlog comes again
      connection = 'live';
    };
    es.onmessage = (e) => {
      if (batch.length === 0) queueMicrotask(flush);
      batch.push({ id: nextId++, text: e.data, level: levelOf(e.data) });
    };
    const flush = () => {
      if (paused) {
        held = held.concat(batch).slice(-MAX_LINES);
        heldCount = held.length;
        batch = [];
        return;
      }
      const all = lines.concat(batch);
      lines = all.length > MAX_LINES ? all.slice(-MAX_LINES) : all;
      batch = [];
      if (shownBefore !== null) {
        clearTimeout(settle); // the backlog comes in parts
        settle = setTimeout(() => {
          everything = lines.length <= shownBefore!;
          shownBefore = null;
          if (view && !following) view.scrollTop = view.scrollHeight - fromEnd;
        }, 200);
      }
    };
    es.onerror = () => {
      if (es.readyState !== EventSource.CLOSED) {
        connection = 'retrying'; // the browser reconnects by itself
        return;
      }
      // Refused (signed out, too many streams, server down): check the session, then try again shortly.
      connection = 'closed';
      refreshSession().catch(() => {});
      retry = setTimeout(connect, 5000);
    };
  }

  function choose() {
    if (instance && !choices.some((i) => i.instance_id === instance)) instance = '';
    [backlog, everything, following] = [0, false, true];
    connect();
  }

  connect();
  onDestroy(() => {
    stream?.close();
    clearTimeout(retry);
  });

  let unfolded = $state(false);
  const needle = $derived(search.trim().toLowerCase());
  const filtering = $derived([source !== 'all', instance, minLevel, needle].filter(Boolean).length);
  const shown = $derived(lines.filter((l) => l.level >= minLevel && (!needle || l.text.toLowerCase().includes(needle))));

  // LOG-08: scrolling up stops the view from following new lines; reaching the end again, or Jump to latest, follows them
  let following = $state(true);
  let lastTop = 0;
  function scrolled() {
    if (!view) return;
    if (view.scrollHeight - view.scrollTop - view.clientHeight < 24) following = true;
    else if (view.scrollTop < lastTop) following = false; // only a scroll up: lines added since the last scroll also leave the end
    lastTop = view.scrollTop;
  }
  $effect(() => {
    void shown.at(-1)?.id; // not the length, which stays the same once the view is full
    if (autoScroll && following) tick().then(() => view?.scrollTo({ top: view.scrollHeight }));
  });

  // LOG-07: the lines shown, to copy or save
  const shownText = () => shown.map((l) => l.text).join('\n');
  const copyLines = () => copyText(shownText(), `Copied ${formatCount(shown.length)} ${shown.length === 1 ? 'line' : 'lines'}.`);
  function saveLines() {
    const url = URL.createObjectURL(new Blob([shownText() + '\n'], { type: 'text/plain' }));
    const a = Object.assign(document.createElement('a'), { href: url, download: `rn-huntarr-logs-${new Date().toISOString().slice(0, 19).replace(/[T:]/g, '-')}.txt` });
    a.click();
    URL.revokeObjectURL(url);
  }
  /** The line split around the search's matches (case ignored), each part flagged when it matches. */
  function parts(text: string): [string, boolean][] {
    if (!needle) return [[text, false]];
    const out: [string, boolean][] = [];
    const lower = text.toLowerCase();
    let from = 0;
    for (let at = lower.indexOf(needle); at >= 0; at = lower.indexOf(needle, from)) {
      if (at > from) out.push([text.slice(from, at), false]);
      out.push([text.slice(at, at + needle.length), true]);
      from = at + needle.length;
    }
    if (from < text.length) out.push([text.slice(from), false]);
    return out;
  }

  const status: Record<typeof connection, [string, string]> = {
    connecting: ['Connecting…', 'muted'],
    live: ['Live', 'good'],
    retrying: ['Reconnecting…', 'warn'],
    closed: ['Disconnected, retrying in 5 s', 'bad'],
  };
</script>

<div class="page-head">
  <h1>Logs</h1>
  <span class="badge {status[connection][1]}" role="status">{status[connection][0]}</span>
</div>

<!-- LOG-13: only on a phone; elsewhere they always show -->
<button type="button" class="fold" class:on={filtering > 0 || paused} aria-expanded={unfolded} aria-controls="log-controls" onclick={() => (unfolded = !unfolded)}>Filters and actions{filtering ? ` (${filtering})` : ''}{paused ? ' · paused' : ''}</button>
<div class="log-controls" id="log-controls" class:unfolded>
  <label>
    <span class="small muted">Source</span>
    <select bind:value={source} onchange={choose}>
      {#each sources as [value, label] (value)}<option {value}>{label}</option>{/each}
    </select>
  </label>
  <label>
    <span class="small muted">Instance</span>
    <select bind:value={instance} onchange={connect} disabled={source === 'system' || source === 'plex'}>
      <option value="">All instances</option>
      {#each choices as i (i.instance_id)}
        <option value={i.instance_id}>{source === 'all' ? `${appTitles[i.app]} · ${i.name}` : i.name}</option>
      {/each}
    </select>
  </label>
  <label>
    <span class="small muted">Level</span>
    <select bind:value={minLevel}>
      <option value={0}>All levels</option>
      <option value={1}>Info and above</option>
      <option value={2}>Warnings and errors</option>
      <option value={3}>Errors only</option>
    </select>
  </label>
  <label class="grow">
    <span class="small muted">Search {#if needle}(<Count n={shown.length} /> matching){/if}</span>
    <span class="search">
      <input type="search" bind:value={search} placeholder="Filter lines" />
      {#if search}<button onclick={() => (search = '')}>Clear search</button>{/if}
    </span>
  </label>
  <label class="check"><input type="checkbox" bind:checked={autoScroll} /> Auto-scroll</label>
  {#if paused}
    <button class="primary" onclick={resume}>Resume{#if heldCount} (<Count n={heldCount} /> new){/if}</button>
  {:else}
    <button onclick={() => (paused = true)}>Pause</button>
  {/if}
  <button onclick={copyLines} disabled={!shown.length}>Copy</button>
  <button onclick={saveLines} disabled={!shown.length}>Save these lines</button>
  <IconButton labelled icon={icons.saveFile} href={`/api/logs/download?app=${source}`} label="Download every line that is kept, not only those shown here, as a zip" text="Download full log" />
  <button onclick={() => (lines = [])}>Clear view</button>
</div>

<div class="log-box">
{#if isMore}<p class="earlier"><button type="button" class="small" disabled={connection !== 'live' || shownBefore !== null} onclick={earlier}>{shownBefore === null ? 'Load earlier' : 'Loading…'}</button></p>
{:else}<p class="earlier muted small">{everything ? 'These are all the lines there are.' : 'Earlier lines are in the full log: use Download full log.'}</p>{/if}
<pre class="log-view card" bind:this={view} onscroll={scrolled} aria-live="off">{#each shown as line (line.id)}<span class="lvl-{line.level}">{#each parts(line.text) as [text, hit], i (i)}{#if hit}<mark>{text}</mark>{:else}{text}{/if}{/each}
</span>{:else}<span class="muted">{#if lines.length}No lines match the {needle ? 'search' : 'level'}. <button type="button" class="link" onclick={() => { search = ''; minLevel = 0; }}>Show all lines</button>{:else}{connection === 'live' ? 'No lines yet.' : 'Waiting for the log stream…'}{/if}</span>{/each}</pre>
{#if autoScroll && !following}<button type="button" class="primary small latest" onclick={() => (following = true)}>Jump to latest</button>{/if}
</div>

<style>
  .log-controls { display: flex; flex-wrap: wrap; align-items: flex-end; gap: 0.75rem 1rem; margin-bottom: 1rem; }
  .log-controls .grow { flex: 1; min-width: 14rem; }
  .search { display: flex; gap: 0.5rem; }
  .search input { flex: 1; }
  .log-box { position: relative; }
  .earlier { margin: 0 0 0.5rem; }
  .latest { position: absolute; right: 1.5rem; bottom: 1rem; box-shadow: 0 2px 10px rgb(0 0 0 / 0.35); }
  .log-view {
    margin: 0; padding: 0.75rem; height: calc(100dvh - 14rem - var(--player-height, 0px)); min-height: 20rem; overflow: auto;
    font: 0.8rem/1.4 ui-monospace, SFMono-Regular, Consolas, monospace; white-space: pre-wrap; word-break: break-word;
  }
  /* MOB-16: on a phone the controls take two columns, and the log box is no taller than the screen, so the page
     scrolls to it and then its own scroll takes over instead of the two fighting */
  .fold { display: none; }
  @media (max-width: 600px) {
    .fold { display: block; width: 100%; margin-bottom: 0.75rem; }
    .fold.on { border-color: var(--accent); }
    .log-controls:not(.unfolded) { display: none; }
    .log-controls.unfolded { display: grid; grid-template-columns: minmax(0, 1fr) minmax(0, 1fr); gap: 0.5rem 0.75rem; align-items: end; }
    .log-controls label:not(.check) { min-width: 0; }
    .log-controls select { width: 100%; }
    .log-controls .grow { grid-column: 1 / -1; min-width: 0; }
    .log-view { height: calc(100dvh - 5rem); min-height: 15rem; }
  }
  .lvl-0 { color: var(--muted); }
  mark { background: color-mix(in srgb, var(--accent) 35%, transparent); color: inherit; border-radius: 2px; }
  .lvl-2 { color: var(--warning); }
  .lvl-3, .lvl-4 { color: var(--error); }
</style>
