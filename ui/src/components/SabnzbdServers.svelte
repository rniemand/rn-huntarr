<script lang="ts">
  // SAB-13: each news server's downloads per day over a chosen range, its totals and how many requested articles it had.
  import { bytes, type SabStats, type SabServer } from '../lib/sabnzbd';

  let { stats }: { stats: SabStats | null } = $props();

  const ranges = [[7, '7 days'], [30, '30 days'], [90, '90 days'], [365, '1 year']] as const;
  const rangeKey = 'rn-huntarr.home.sab-servers-days';
  let days = $state<number>(ranges.find(([n]) => n === Number(localStorage.getItem(rangeKey)))?.[0] ?? 30);
  $effect(() => localStorage.setItem(rangeKey, String(days)));

  const iso = (d: Date) => `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, '0')}-${String(d.getDate()).padStart(2, '0')}`;
  // the range's days, oldest first, ending today (SABnzbd keys its days by its own local date; ours is close enough)
  const dates = $derived.by(() => {
    const t = new Date();
    return Array.from({ length: days }, (_, i) => new Date(t.getFullYear(), t.getMonth(), t.getDate() - (days - 1 - i)));
  });
  const step = $derived(Math.ceil(days / 10)); // about ten date labels
  const label = (d: Date) => (days > 62 ? d.toLocaleDateString(undefined, { month: 'short', day: 'numeric' }) : String(d.getDate()));
  const compact = new Intl.NumberFormat(undefined, { notation: 'compact', maximumFractionDigits: 1 });

  function view(s: SabServer) {
    const by = new Map(s.daily.map((d) => [d.date, d]));
    const picked = dates.map((d) => by.get(iso(d)));
    const values = picked.map((d) => d?.bytes ?? 0);
    const max = Math.max(...values);
    const tried = picked.reduce((n, d) => n + (d?.articles_tried ?? 0), 0);
    const success = picked.reduce((n, d) => n + (d?.articles_success ?? 0), 0);
    const x = (i: number) => (values.length > 1 ? (100 * i) / (values.length - 1) : 50);
    const line = values.map((v, i) => `${x(i)},${max ? 100 - (100 * v) / max : 100}`).join(' ');
    return { values, max, line, sum: values.reduce((a, b) => a + b, 0), tried, success };
  }
</script>

{#if !stats}
  <p class="muted small">Reading SABnzbd's server stats…</p>
{:else if !stats.servers?.length}
  <p class="muted small">SABnzbd reports no news servers.</p>
{:else}
  <div class="range">
    <label class="inline small">Range
      <select bind:value={days}>{#each ranges as [n, text] (n)}<option value={n}>{text}</option>{/each}</select>
    </label>
  </div>
  {#each stats.servers as s (s.name)}
    {@const v = view(s)}
    <div class="server">
      <div class="info">
        <h3>{s.name}</h3>
        <dl>
          <div><dt>Total</dt><dd>{bytes(s.total)}</dd></div>
          <div><dt>Today</dt><dd>{bytes(s.day)}</dd></div>
          <div><dt>This week</dt><dd>{bytes(s.week)}</dd></div>
          <div><dt>This month</dt><dd>{bytes(s.month)}</dd></div>
          <div><dt>Last {days} days</dt><dd>{bytes(v.sum)}</dd></div>
        </dl>
        {#if v.tried}
          <p class="small muted">Articles: {(Math.floor((1000 * v.success) / v.tried) / 10).toLocaleString()}% available of {compact.format(v.tried)} requested</p>
        {/if}
      </div>
      <div class="chart" role="img" aria-label={`${s.name}: ${bytes(v.sum)} downloaded over the last ${days} days, most in a day ${bytes(v.max)}`}>
        <div class="y" aria-hidden="true"><span>{bytes(v.max)}</span><span>{bytes(v.max / 2)}</span><span>0 B</span></div>
        <div class="plot">
          <svg viewBox="0 0 100 100" preserveAspectRatio="none" aria-hidden="true">
            <line x1="0" y1="50" x2="100" y2="50" />
            <polygon points={`0,100 ${v.line} 100,100`} />
            <polyline points={v.line} />
          </svg>
          <div class="x" aria-hidden="true">
            {#each dates as d, i (i)}
              {#if (dates.length - 1 - i) % step === 0}<span style:left={`${dates.length > 1 ? (100 * i) / (dates.length - 1) : 50}%`}>{label(d)}</span>{/if}
            {/each}
          </div>
        </div>
      </div>
    </div>
  {/each}
{/if}

<style>
  .range { display: flex; justify-content: flex-end; margin-bottom: 0.5rem; }
  .server { display: grid; grid-template-columns: minmax(12rem, 16rem) 1fr; gap: 1.25rem; padding: 1rem 0; border-top: 1px solid var(--border); }
  h3 { margin: 0 0 0.5rem; font-size: 1rem; word-break: break-all; }
  dl { display: grid; grid-template-columns: auto 1fr; gap: 0.15rem 0.75rem; margin: 0 0 0.5rem; font-size: 0.85rem; }
  dl div { display: contents; }
  dt { color: var(--muted); }
  dd { margin: 0; font-variant-numeric: tabular-nums; }
  .chart { display: grid; grid-template-columns: auto 1fr; gap: 0.5rem; min-width: 0; align-self: start; }
  .y { display: flex; flex-direction: column; justify-content: space-between; text-align: right; font-size: 0.72rem; color: var(--muted);
    font-variant-numeric: tabular-nums; height: 9rem; margin: -0.45rem 0; }
  .plot { position: relative; min-width: 0; padding-bottom: 1.25rem; }
  svg { display: block; width: 100%; height: 8.1rem; border-left: 1px solid var(--border); border-bottom: 1px solid var(--border); overflow: visible; }
  line { stroke: var(--border); stroke-dasharray: 3 3; vector-effect: non-scaling-stroke; }
  polygon { fill: color-mix(in srgb, var(--accent) 15%, transparent); }
  polyline { fill: none; stroke: var(--accent); stroke-width: 2; vector-effect: non-scaling-stroke; stroke-linejoin: round; }
  .x { position: absolute; left: 0; right: 0; bottom: 0; height: 1.1rem; font-size: 0.72rem; color: var(--muted); }
  .x span { position: absolute; transform: translateX(-50%); white-space: nowrap; }
  @media (max-width: 700px) { .server { grid-template-columns: 1fr; } }
</style>
