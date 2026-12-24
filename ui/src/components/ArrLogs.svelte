<script lang="ts">
  import { tick, untrack } from 'svelte';
  import { get, message } from '../lib/api';
  import { appTitles, type AppName, type InstanceStatus } from '../lib/settings';
  import LoadError from './LoadError.svelte';
  import { matches } from '../lib/library';
  import { formatCount } from '../lib/count';

  // ALOG-02: the Logs tab of a Home app card: the instance's own log, polled while the tab is open
  // (the tab mounts this only while it is active). Lines are rendered as text.
  let { app, instances }: { app: AppName; instances: InstanceStatus[] } = $props();

  interface Entry { id: number; time: string; level: string | null; logger: string | null; message: string | null; exception: string | null }
  const POLL_MS = 5000;
  const MAX_ENTRIES = 500;

  let chosen = $state(untrack(() => instances[0]?.instance_id ?? ''));
  let entries = $state<Entry[]>([]);
  let error = $state('');
  let loaded = $state(false);
  let view: HTMLElement | undefined = $state();
  let timer: ReturnType<typeof setTimeout> | undefined;
  let generation = 0; // ignores answers for an instance no longer chosen

  async function poll(gen: number) {
    const after = entries.at(-1)?.id;
    try {
      const fresh = await get<Entry[]>(`/api/instances/${chosen}/arr-logs${after === undefined ? '' : `?after=${after}`}`);
      if (gen !== generation) return;
      // Follow new lines only if the reader is already at the bottom.
      const atBottom = !view || view.scrollHeight - view.scrollTop - view.clientHeight < 24;
      if (fresh.length) entries = entries.concat(fresh).slice(-MAX_ENTRIES);
      error = '';
      loaded = true;
      if (atBottom) tick().then(() => view?.scrollTo({ top: view.scrollHeight }));
    } catch (e) {
      if (gen !== generation) return;
      error = message(e);
      loaded = true;
    }
    const again = () => { timer = setTimeout(() => (document.hidden ? again() : poll(gen)), POLL_MS); }; // not in a hidden browser tab (UI-55)
    again();
  }

  // (Re)starts on mount and whenever another instance is chosen; stops when the tab closes.
  $effect(() => {
    const id = chosen;
    untrack(() => {
      entries = [];
      error = '';
      loaded = false;
      if (id) poll(++generation);
    });
    return () => {
      clearTimeout(timer);
      generation++;
    };
  });

  // ALOG-03: only what is shown is narrowed; the last 500 stay
  let query = $state('');
  let least = $state(0);
  const rank = (level: string | null) => (level === 'fatal' || level === 'error' ? 3 : level === 'warn' ? 2 : level === 'debug' || level === 'trace' ? 0 : 1);
  const shown = $derived(entries.filter((e) => rank(e.level) >= least && matches(`${e.logger ?? ''} ${e.message ?? ''} ${e.exception ?? ''}`, query)));

  const tone = (level: string | null) =>
    level === 'warn' ? 'warn' : level === 'error' || level === 'fatal' ? 'bad' : level === 'debug' || level === 'trace' ? 'quiet' : '';
  const time = (iso: string) => new Date(iso).toLocaleTimeString([], { hour: '2-digit', minute: '2-digit', second: '2-digit' });
</script>

<div class="log-head small">
  {#if instances.length > 1}
    <label class="pick">
      <span class="muted">Instance</span>
      <select bind:value={chosen}>
        {#each instances as i (i.instance_id)}<option value={i.instance_id}>{i.name}</option>{/each}
      </select>
    </label>
  {/if}
  <input type="search" placeholder="Filter lines" aria-label={`Filter the ${appTitles[app]} log`} bind:value={query} />
  <select aria-label="Level" bind:value={least}>
    <option value={0}>All levels</option>
    <option value={1}>Info and above</option>
    <option value={2}>Warnings and errors</option>
    <option value={3}>Errors only</option>
  </select>
  {#if query.trim() || least}<span class="muted" role="status">{formatCount(shown.length)} of {formatCount(entries.length)}</span>{/if}
  <span class="muted">Newest {appTitles[app]} log entries, refreshed every {POLL_MS / 1000} s</span>
  {#if error && entries.length}<span class="error">{error}</span>{/if}
</div>

{#if error && !entries.length}
  <LoadError small text={error} retry={() => { clearTimeout(timer); return poll(++generation); }} />
{:else if !loaded}
  <div class="skeleton small" role="status" aria-label="Loading"></div>
{:else}
  <pre class="arr-log" bind:this={view} aria-label={`${appTitles[app]} log`}>{#each shown as e (e.id)}<span class={tone(e.level)}><span class="muted">{time(e.time)}</span> {(e.level ?? '').toUpperCase().padEnd(5)} <span class="muted">{e.logger}:</span> {e.message}{#if e.exception}
<span class="exception">{e.exception}</span>{/if}
</span>{:else}<span class="muted">{#if entries.length}No lines match. <button type="button" class="link" onclick={() => { query = ''; least = 0; }}>Show all lines</button>{:else}No log entries.{/if}</span>{/each}</pre>
{/if}

<style>
  .log-head { display: flex; flex-wrap: wrap; align-items: center; gap: 0.5rem 1rem; margin-bottom: 0.5rem; }
  .pick { display: flex; flex-direction: row; align-items: center; gap: 0.5rem; }
  .log-head select { width: auto; padding-block: 0.2rem; }
  .log-head input { flex: 0 1 14rem; min-width: 8rem; padding-block: 0.2rem; }
  .arr-log {
    margin: 0; padding: 0.6rem 0.75rem; height: 20rem; overflow: auto; resize: vertical;
    background: var(--bg); border: 1px solid var(--border); border-radius: 6px;
    font: 0.75rem/1.45 ui-monospace, SFMono-Regular, Consolas, monospace; white-space: pre-wrap; word-break: break-word;
  }
  .quiet { color: var(--muted); }
  .warn { color: var(--warning); }
  .bad { color: var(--error); }
  .exception { display: inline-block; padding-left: 2ch; opacity: 0.85; }
</style>
