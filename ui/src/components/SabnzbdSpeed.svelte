<script module lang="ts">
  // SAB-15: the speeds the Home card has read, per instance; kept here so the graph survives switching tabs and pages.
  interface Sample { at: number; kb: number }
  const WINDOW = 5 * 60_000;
  const samples = $state<Record<string, Sample[]>>({});

  export function recordSpeed(id: string, kb: number) {
    const at = Date.now();
    samples[id] = [...(samples[id] ?? []).filter((s) => at - s.at <= WINDOW), { at, kb }];
  }
</script>

<script lang="ts">
  import { speed } from '../lib/sabnzbd';
  import { every } from '../lib/refresh.svelte';

  // SAB-15: download speed over the last five minutes, newest on the right, as in SABnzbd's own page.
  let { id }: { id: string } = $props();

  const interval = every('sabnzbd_queue_refresh');
  const list = $derived(samples[id] ?? []);
  const latest = $derived(list.at(-1));
  const peak = $derived(Math.max(0, ...list.map((s) => s.kb)));
  const top = $derived(Math.max(peak, 1024)); // at least 1 MB/s, so a trickle doesn't fill the graph
  const x = (s: Sample) => 100 - (100 * (latest!.at - s.at)) / WINDOW;
  const y = (s: Sample) => 100 - (100 * s.kb) / top;

  // The card isn't read while it's off screen; the line breaks there rather than inventing speeds.
  const runs = $derived.by(() => {
    const out: Sample[][] = [];
    list.forEach((s, i) => {
      if (i && s.at - list[i - 1].at <= Math.max(15_000, 3 * interval())) out.at(-1)!.push(s);
      else out.push([s]);
    });
    return out;
  });

  let pointer = $state<number | null>(null); // 0–100 across the plot
  const hover = $derived(pointer === null || !latest ? null
    : list.reduce((a, b) => (Math.abs(x(b) - pointer!) < Math.abs(x(a) - pointer!) ? b : a)));
  function move(e: PointerEvent & { currentTarget: HTMLElement }) {
    const box = e.currentTarget.getBoundingClientRect();
    pointer = (100 * (e.clientX - box.left)) / box.width;
  }
  function ago(s: Sample) {
    const sec = Math.round((latest!.at - s.at) / 1000);
    return sec === 0 ? 'now' : sec < 60 ? `${sec} s ago` : `${Math.floor(sec / 60)} min ${sec % 60} s ago`;
  }
</script>

{#if latest}
  <div class="speed" role="img" aria-label={`Download speed over the last 5 minutes: now ${speed(latest.kb)}, peak ${speed(peak)}`}>
    <div class="y" aria-hidden="true"><span>{speed(top)}</span><span>{speed(top / 2)}</span><span>0</span></div>
    <div class="plot" aria-hidden="true" onpointermove={move} onpointerdown={move} onpointerleave={() => (pointer = null)}>
      <svg viewBox="0 0 100 100" preserveAspectRatio="none">
        <line x1="0" y1="50" x2="100" y2="50" />
        {#each runs as run (run[0].at)}
          {@const line = run.map((s) => `${x(s)},${y(s)}`).join(' ')}
          <polygon points={`${x(run[0])},100 ${line} ${x(run.at(-1)!)},100`} />
          <polyline points={line} />
        {/each}
      </svg>
      {#if hover}
        <span class="cross" style:left={`${x(hover)}%`}></span>
        <span class="dot" style:left={`${x(hover)}%`} style:top={`${y(hover)}%`}></span>
        <span class="tip" class:left={x(hover) > 50} style:left={`${x(hover)}%`}><strong>{speed(hover.kb)}</strong> {ago(hover)}</span>
      {/if}
    </div>
    <div class="x" aria-hidden="true"><span>5 min ago</span><span>Peak {speed(peak)}</span><span>now</span></div>
  </div>
{/if}

<style>
  .speed { display: grid; grid-template-columns: auto 1fr; gap: 0.2rem 0.5rem; margin: 0.75rem 0; font-size: 0.72rem; color: var(--muted); font-variant-numeric: tabular-nums; }
  .y { display: flex; flex-direction: column; justify-content: space-between; min-width: 4.2rem; margin: -0.45rem 0; text-align: right; }
  .plot { position: relative; height: 5rem; min-width: 0; border-left: 1px solid var(--border); border-bottom: 1px solid var(--border); touch-action: pan-y; }
  .x { grid-column: 2; display: flex; justify-content: space-between; }
  svg { display: block; width: 100%; height: 100%; overflow: visible; }
  line { stroke: var(--border); vector-effect: non-scaling-stroke; }
  polygon { fill: color-mix(in srgb, var(--accent) 15%, transparent); }
  polyline { fill: none; stroke: var(--accent); stroke-width: 2; vector-effect: non-scaling-stroke; stroke-linejoin: round; }
  .cross, .dot, .tip { position: absolute; pointer-events: none; }
  .cross { top: 0; bottom: 0; width: 1px; background: var(--border-strong); }
  .dot { width: 8px; height: 8px; margin: -4px; border-radius: 50%; background: var(--accent); box-shadow: 0 0 0 2px var(--panel); }
  .tip { top: 0; margin-left: 0.5rem; padding: 0.1rem 0.45rem; white-space: nowrap; border: 1px solid var(--border-strong); border-radius: var(--radius-sm); background: var(--tooltip-bg); }
  .tip.left { margin-left: -0.5rem; transform: translateX(-100%); }
  .tip strong { color: var(--text); }
</style>
