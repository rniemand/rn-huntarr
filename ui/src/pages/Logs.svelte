<script lang="ts">
  import { urlParam, setUrlParam } from '../lib/url';
  import { onDestroy, tick } from 'svelte';
  import { get } from '../lib/api';
  import { refreshSession } from '../lib/session.svelte';
  import { appTitles, type InstanceStatus } from '../lib/settings';

  // LOG-04: live view of GET /api/logs/stream (LOG-03). Lines are plain text, never HTML.
  const sources: [string, string][] = [
    ['all', 'All'], ['sonarr', 'Sonarr'], ['radarr', 'Radarr'], ['lidarr', 'Lidarr'], ['system', 'System'],
  ];
  const levels = ['DEBUG', 'INFO', 'WARNING', 'ERROR', 'CRITICAL'];
  const MAX_LINES = 5000;

  interface Line { id: number; text: string; level: number }

  // UI-27: the filters are in the address
  let source = $state(urlParam('source') ?? 'all');
  let instance = $state(urlParam('instance') ?? '');
  let minLevel = $state(Number(urlParam('level')) || 0);
  let search = $state(urlParam('q') ?? '');
  $effect(() => {
    setUrlParam('source', source === 'all' ? null : source);
    setUrlParam('instance', instance);
    setUrlParam('level', minLevel || null);
    setUrlParam('q', search.trim());
  });
  let autoScroll = $state(true);
  let lines = $state<Line[]>([]);
  let connection = $state<'connecting' | 'live' | 'retrying' | 'closed'>('connecting');
  let instances = $state<InstanceStatus[]>([]);
  let view: HTMLElement | undefined = $state();

  let nextId = 0;
  let lastLevel = 1;
  let stream: EventSource | null = null;
  let retry: ReturnType<typeof setTimeout> | undefined;

  get<InstanceStatus[]>('/api/status').then((s) => (instances = s)).catch(() => {});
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
    lastLevel = 1;
    connection = 'connecting';
    const query = new URLSearchParams({ app: source });
    if (instance) query.set('instance', instance);
    const es = new EventSource(`/api/logs/stream?${query}`);
    stream = es;
    let batch: Line[] = [];
    es.onopen = () => (connection = 'live');
    es.onmessage = (e) => {
      if (batch.length === 0) queueMicrotask(flush);
      batch.push({ id: nextId++, text: e.data, level: levelOf(e.data) });
    };
    const flush = () => {
      const all = lines.concat(batch);
      lines = all.length > MAX_LINES ? all.slice(-MAX_LINES) : all;
      batch = [];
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
    connect();
  }

  connect();
  onDestroy(() => {
    stream?.close();
    clearTimeout(retry);
  });

  const needle = $derived(search.trim().toLowerCase());
  const shown = $derived(lines.filter((l) => l.level >= minLevel && (!needle || l.text.toLowerCase().includes(needle))));

  $effect(() => {
    void shown.length;
    if (autoScroll) tick().then(() => view?.scrollTo({ top: view.scrollHeight }));
  });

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

<div class="log-controls">
  <label>
    <span class="small muted">Source</span>
    <select bind:value={source} onchange={choose}>
      {#each sources as [value, label] (value)}<option {value}>{label}</option>{/each}
    </select>
  </label>
  <label>
    <span class="small muted">Instance</span>
    <select bind:value={instance} onchange={connect} disabled={source === 'system'}>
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
    <span class="small muted">Search {#if needle}({shown.length} matching){/if}</span>
    <span class="search">
      <input type="search" bind:value={search} placeholder="Filter lines" />
      {#if search}<button onclick={() => (search = '')}>Clear search</button>{/if}
    </span>
  </label>
  <label class="check"><input type="checkbox" bind:checked={autoScroll} /> Auto-scroll</label>
  <button onclick={() => (lines = [])}>Clear view</button>
</div>

<pre class="log-view card" bind:this={view} aria-live="off">{#each shown as line (line.id)}<span class="lvl-{line.level}">{line.text}
</span>{:else}<span class="muted">{connection === 'live' ? 'No lines yet.' : 'Waiting for the log stream…'}</span>{/each}</pre>

<style>
  .log-controls { display: flex; flex-wrap: wrap; align-items: flex-end; gap: 0.75rem 1rem; margin-bottom: 1rem; }
  .log-controls .grow { flex: 1; min-width: 14rem; }
  .search { display: flex; gap: 0.5rem; }
  .search input { flex: 1; }
  .log-view {
    margin: 0; padding: 0.75rem; height: calc(100dvh - 14rem); min-height: 20rem; overflow: auto;
    font: 0.8rem/1.4 ui-monospace, SFMono-Regular, Consolas, monospace; white-space: pre-wrap; word-break: break-word;
  }
  /* MOB-16: on a phone the controls take two columns, and the log box is no taller than the screen, so the page
     scrolls to it and then its own scroll takes over instead of the two fighting */
  @media (max-width: 600px) {
    .log-controls { display: grid; grid-template-columns: minmax(0, 1fr) minmax(0, 1fr); gap: 0.5rem 0.75rem; align-items: end; }
    .log-controls label:not(.check) { min-width: 0; }
    .log-controls select { width: 100%; }
    .log-controls .grow { grid-column: 1 / -1; min-width: 0; }
    .log-view { height: calc(100dvh - 5rem); min-height: 15rem; }
  }
  .lvl-0 { color: var(--muted); }
  .lvl-2 { color: var(--warning); }
  .lvl-3, .lvl-4 { color: var(--error); }
</style>
