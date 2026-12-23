<script lang="ts">
  // SYS-01: a small Rainmeter-style meter in the sidebar; it links to the Performance page (SYS-02).
  import { route } from '../lib/router.svelte';
  import { poller } from '../lib/poll';
  import { bytes } from '../lib/sabnzbd';
  import { load, loadLoad, pct, level } from '../lib/load.svelte';
  import { formatCount } from '../lib/count';

  const poll = poller(loadLoad, () => (route.path === '/performance' ? 1000 : 3000));
  poll.run();
  $effect(() => poll.start());

  const s = $derived(load.samples.at(-1));
  const mem = $derived(s?.memory_total ? (100 * s.memory_used!) / s.memory_total : null);
  // ENC-27: the average of the files encoding now
  const known = $derived(load.encodes.filter((p) => p !== null));
  const encoded = $derived(known.length ? (100 * known.reduce((a, b) => a + b, 0)) / known.length : null);
  const rows = $derived(s ? [
    ...(s.cpu != null ? [['CPU', pct(s.cpu), s.cpu]] : []),
    ...(mem != null ? [['RAM', `${bytes(s.memory_used!)} / ${bytes(s.memory_total!)}`, mem]] : []),
    ['App', `${pct(s.app_cpu)} · ${bytes(s.app_memory)}`, s.app_cpu],
    ...(s.encoder_processes > 0 ? [['Encoder', pct(s.encoder_cpu), s.encoder_cpu]] : []),
  ] as [string, string, number][] : []);
</script>

<a class="load" href="/performance" class:active={route.path === '/performance'} aria-label="System load: open Performance">
  {#each rows as [label, value, n] (label)}
    <span class="row"><span>{label}</span><span class="value">{value}</span></span>
    <span class="bar"><span style:width="{n}%" style:background={level(n)}></span></span>
  {:else}
    <span class="row muted">Measuring…</span>
  {/each}
  {#if load.encodes.length}
    <span class="row"><span>Jobs</span><span class="value">{load.encodes.length > 1 ? `${formatCount(load.encodes.length)} files · ` : ''}{pct(encoded)}</span></span>
    <span class="bar"><span style:width="{encoded ?? 0}%" style:background="var(--good)"></span></span>
  {/if}
</a>

<style>
  .load { display: flex; flex-direction: column; gap: 0.1rem; margin: 0 -0.6rem 0.4rem; padding: 0.35rem 0.5rem 0.4rem; line-height: 1.25; border: 1px solid var(--border); border-radius: var(--radius-sm); background: color-mix(in srgb, var(--bg) 70%, transparent); font-size: 0.72rem; letter-spacing: 0.04em; }
  .load.active { border-color: var(--accent); }
  .row { display: flex; justify-content: space-between; gap: 0.5rem; text-transform: uppercase; color: var(--text); }
  .value { font-variant-numeric: tabular-nums; color: var(--muted); text-transform: none; }
  .bar { height: 3px; border: none; background: var(--border); border-radius: 1px; overflow: hidden; margin-bottom: 0.1rem; }
  .bar span { display: block; min-width: 0; height: 100%; transition: width 0.4s ease; }
</style>
