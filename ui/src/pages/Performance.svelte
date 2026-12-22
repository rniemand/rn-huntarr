<script lang="ts">
  // SYS-02: Task Manager-style view of the server's load over the last minute. The sidebar widget keeps `load` fresh (every second here).
  import { bytes } from '../lib/sabnzbd';
  import { load, pct, type LoadSample } from '../lib/load.svelte';
  import LoadChart from '../components/LoadChart.svelte';

  type Resource = { key: string; label: string; color: string; value: (s: LoadSample) => number | null; summary: (s: LoadSample) => string; stats: (s: LoadSample) => [string, string][] };
  const memPct = (s: LoadSample) => (s.memory_total ? (100 * s.memory_used!) / s.memory_total : null);
  const resources: Resource[] = [
    { key: 'cpu', label: 'CPU', color: 'var(--accent)', value: (s) => s.cpu, summary: (s) => pct(s.cpu),
      stats: (s) => [['Utilization', pct(s.cpu)], ['Cores', String(load.cores)]] },
    { key: 'memory', label: 'Memory', color: 'var(--upgrade)', value: memPct, summary: (s) => `${bytes(s.memory_used ?? 0)} / ${bytes(s.memory_total ?? 0)} (${pct(memPct(s))})`,
      stats: (s) => [['In use', bytes(s.memory_used ?? 0)], ['Available', bytes((s.memory_total ?? 0) - (s.memory_used ?? 0))], ['Total', bytes(s.memory_total ?? 0)]] },
    { key: 'app', label: 'RnHuntarr', color: 'var(--good)', value: (s) => s.app_cpu, summary: (s) => `${pct(s.app_cpu)} · ${bytes(s.app_memory)}`,
      stats: (s) => [['CPU', pct(s.app_cpu)], ['Memory', bytes(s.app_memory)]] },
    { key: 'encoder', label: 'Encoder', color: 'var(--warning)', value: (s) => s.encoder_cpu,
      summary: (s) => (s.encoder_processes ? `${pct(s.encoder_cpu)} · ${bytes(s.encoder_memory)}` : 'Idle'),
      stats: (s) => [['CPU', pct(s.encoder_cpu)], ['Memory', bytes(s.encoder_memory)], ['Processes', String(s.encoder_processes)]] },
  ];

  const latest = $derived(load.samples.at(-1));
  // CPU and Memory need /proc (Linux, as in Docker); elsewhere only RnHuntarr and the encoder are measured.
  const shown = $derived(resources.filter((r) => !latest || r.key === 'app' || r.key === 'encoder' || r.value(latest) != null));
  let selected = $state('cpu');
  const current = $derived(shown.find((r) => r.key === selected) ?? shown[0]);
  // SYS-03: CPU as one combined chart, or one for each core; remembered.
  const coresKey = 'rn-huntarr.performance.all-cpus';
  let allCpus = $state(localStorage.getItem(coresKey) === 'true');
  $effect(() => localStorage.setItem(coresKey, String(allCpus)));
  const cores = $derived((current.key === 'cpu' && latest?.cpu_cores) || []);
  const series = (r: Resource) => load.samples.map(r.value);
</script>

<h1>Performance</h1>
{#if !latest}
  <p class="muted">Measuring…</p>
{:else}
  <div class="perf">
    <div class="list" role="tablist" aria-label="Resources">
      {#each shown as r (r.key)}
        <button type="button" role="tab" aria-selected={r === current} class:selected={r === current} onclick={() => (selected = r.key)}>
          <span class="spark"><LoadChart values={series(r)} color={r.color} /></span>
          <span><strong>{r.label}</strong><br /><span class="muted small">{r.summary(latest)}</span></span>
        </button>
      {/each}
    </div>
    <div class="main" role="tabpanel" aria-label={current.label}>
      <div class="title"><h2>{current.label}</h2><span class="muted">{current.key === 'memory' ? 'Memory usage' : '% Utilization'}</span></div>
      {#if cores.length}<label class="check small"><input type="checkbox" bind:checked={allCpus} /> Show all CPUs</label>{/if}
      {#if allCpus && cores.length}
        <div class="cores">
          {#each cores as use, i (i)}
            <div>
              <div class="axis small"><span class="muted">CPU {i}</span><span>{pct(use)}</span></div>
              <div class="chart" style:border-color={current.color}><LoadChart values={load.samples.map((s) => s.cpu_cores?.[i] ?? null)} color={current.color} /></div>
            </div>
          {/each}
        </div>
      {:else}
        <div class="axis muted small"><span>100%</span></div>
        <div class="chart" style:border-color={current.color}><LoadChart values={series(current)} color={current.color} grid /></div>
        <div class="axis muted small"><span>60 seconds</span><span>0</span></div>
      {/if}
      <dl>
        {#each current.stats(latest) as [k, v] (k)}<div><dt class="muted small">{k}</dt><dd>{v}</dd></div>{/each}
      </dl>
    </div>
  </div>
{/if}

<style>
  .perf { display: grid; grid-template-columns: minmax(12rem, 16rem) 1fr; gap: 1rem; }
  .list { display: flex; flex-direction: column; gap: 0.25rem; }
  .list button { display: flex; align-items: center; justify-content: flex-start; width: 100%; gap: 0.75rem; text-align: left; font-weight: 400; background: none; border: 1px solid transparent; padding: 0.5rem; min-height: 0; color: var(--text); }
  .list button.selected { background: var(--panel-2); border-color: var(--border); }
  .spark { flex: none; width: 4.5rem; height: 2.75rem; border: 1px solid var(--border); background: var(--panel); }
  .main { background: var(--panel); border: 1px solid var(--border); border-radius: var(--radius); padding: 1rem; min-width: 0; }
  .title { display: flex; justify-content: space-between; align-items: baseline; gap: 1rem; }
  h2 { margin: 0 0 0.5rem; font-size: 1.4rem; font-weight: 400; }
  .axis { display: flex; justify-content: space-between; margin: 0.15rem 0; }
  .chart { height: 18rem; border: 1px solid; }
  .cores { display: grid; grid-template-columns: repeat(auto-fill, minmax(8rem, 1fr)); gap: 0.5rem 0.75rem; margin-top: 0.5rem; font-variant-numeric: tabular-nums; }
  .cores .chart { height: 4.5rem; }
  dl { display: flex; flex-wrap: wrap; gap: 1rem 2rem; margin: 1rem 0 0; }
  dd { margin: 0; font-size: 1.25rem; font-variant-numeric: tabular-nums; }
  @media (max-width: 768px) {
    .perf { grid-template-columns: 1fr; }
    .main > .chart { height: 12rem; }
  }
</style>
