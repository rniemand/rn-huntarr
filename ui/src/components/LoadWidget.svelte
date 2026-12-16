<script lang="ts">
  // SYS-01: a small Rainmeter-style meter in the sidebar; it links to the Performance page (SYS-02).
  import { route } from '../lib/router.svelte';
  import { poller } from '../lib/poll';
  import { bytes } from '../lib/sabnzbd';
  import { load, loadLoad, pct, level } from '../lib/load.svelte';

  const poll = poller(loadLoad, () => (route.path === '/performance' ? 1000 : 3000));
  poll.run();
  $effect(() => poll.start());

  const s = $derived(load.samples.at(-1));
  const mem = $derived(s?.memory_total ? (100 * s.memory_used!) / s.memory_total : null);
  const rows = $derived(s ? [
    ...(s.cpu != null ? [['CPU', pct(s.cpu), s.cpu]] : []),
    ...(mem != null ? [['RAM', `${bytes(s.memory_used!)} / ${bytes(s.memory_total!)}`, mem]] : []),
    ['App', `${pct(s.app_cpu)} · ${bytes(s.app_memory)}`, s.app_cpu],
    ...(s.encoder_processes > 0 ? [['Encoder', pct(s.encoder_cpu), s.encoder_cpu]] : []),
  ] as [string, string, number][] : []);
</script>

<a class="load" href="/performance" class:active={route.path === '/performance'} aria-label="System load: open Performance">
  <span class="head">System load</span>
  {#each rows as [label, value, n] (label)}
    <span class="row"><span>{label}</span><span class="value">{value}</span></span>
    <span class="bar"><span style:width="{n}%" style:background={level(n)}></span></span>
  {:else}
    <span class="row muted">Measuring…</span>
  {/each}
</a>

<style>
  .load { display: flex; flex-direction: column; gap: 0.2rem; margin: 0 -0.6rem 0.4rem; padding: 0.5rem 0.6rem 0.6rem; border: 1px solid var(--border); border-radius: var(--radius-sm); background: color-mix(in srgb, var(--bg) 70%, transparent); font-size: 0.72rem; letter-spacing: 0.04em; }
  .load.active { border-color: var(--accent); }
  .head { text-transform: uppercase; color: var(--muted); font-size: 0.65rem; letter-spacing: 0.12em; border-bottom: 1px solid var(--border); padding-bottom: 0.25rem; margin-bottom: 0.1rem; }
  .row { display: flex; justify-content: space-between; gap: 0.5rem; text-transform: uppercase; color: var(--text); }
  .value { font-variant-numeric: tabular-nums; color: var(--muted); text-transform: none; }
  .bar { height: 3px; background: var(--border); border-radius: 2px; overflow: hidden; margin-bottom: 0.15rem; }
  .bar span { display: block; height: 100%; transition: width 0.4s ease; }
</style>
