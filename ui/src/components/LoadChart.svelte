<script lang="ts">
  // SYS-02: a 0–100 % line over the last 60 samples, newest on the right (as Task Manager draws it).
  let { values, color = 'var(--accent)', grid = false }: { values: (number | null)[]; color?: string; grid?: boolean } = $props();
  const n = 60;
  const points = $derived(values.slice(-n).map((v, i, a) => `${n - (a.length - 1 - i)},${100 - (v ?? 0)}`).join(' '));
  const first = $derived(points.split(' ')[0]?.split(',')[0]);
</script>

<svg viewBox="0 0 {n} 100" preserveAspectRatio="none" aria-hidden="true" style:--c={color}>
  {#if grid}
    {#each { length: 9 }, i (i)}<line x1="0" x2={n} y1={(i + 1) * 10} y2={(i + 1) * 10} />{/each}
    {#each { length: 11 }, i (i)}<line x1={(i + 1) * 5} x2={(i + 1) * 5} y1="0" y2="100" />{/each}
  {/if}
  {#if points}
    <polygon points="{first},100 {points} {n},100" />
    <polyline {points} />
  {/if}
</svg>

<style>
  svg { display: block; width: 100%; height: 100%; }
  line { stroke: var(--border); stroke-width: 1; vector-effect: non-scaling-stroke; }
  polygon { fill: color-mix(in srgb, var(--c) 18%, transparent); }
  polyline { fill: none; stroke: var(--c); stroke-width: 1.5; vector-effect: non-scaling-stroke; stroke-linejoin: round; }
</style>
