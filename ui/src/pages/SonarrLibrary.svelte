<script lang="ts">
  import { get, message } from '../lib/api';
  import type { InstanceStatus } from '../lib/settings';

  // LIB-02: a read-only look at one Sonarr instance's shows, seasons and episodes.
  interface Stats { episode_file_count: number; episode_count: number; total_episode_count: number }
  interface Series { id: number; title: string; year: number; status: string | null; network: string | null; monitored: boolean; statistics: Stats | null }
  interface Episode { id: number; season_number: number; episode_number: number; title: string | null; air_date_utc: string | null; has_file: boolean; monitored: boolean }

  let { id }: { id: string } = $props();

  let name = $state('');
  let series = $state<Series[] | null>(null);
  let error = $state('');
  let filter = $state('');
  let episodes = $state<Record<number, Episode[] | string>>({}); // a string is the load error

  get<InstanceStatus[]>('/api/status').then((list) => (name = list.find((i) => i.instance_id === id)?.name ?? '')).catch(() => {});
  $effect(() => {
    get<Series[]>(`/api/instances/${id}/series`).then((s) => (series = s)).catch((e) => (error = message(e)));
  });

  // Episodes are fetched the first time a show is opened.
  function open(s: Series, event: Event) {
    if (!(event.currentTarget as HTMLDetailsElement).open || episodes[s.id]) return;
    get<Episode[]>(`/api/instances/${id}/series/${s.id}/episodes`)
      .then((list) => (episodes[s.id] = list))
      .catch((e) => (episodes[s.id] = message(e)));
  }

  function seasons(list: Episode[]): [number, Episode[]][] {
    const map = new Map<number, Episode[]>();
    for (const e of list) map.set(e.season_number, [...(map.get(e.season_number) ?? []), e]);
    return [...map].sort(([a], [b]) => (a === 0 ? 1 : b === 0 ? -1 : a - b)); // specials last
  }

  function episodeState(e: Episode): [string, string] {
    if (e.has_file) return ['Downloaded', 'good'];
    if (!e.monitored) return ['Unmonitored', 'muted'];
    if (!e.air_date_utc || new Date(e.air_date_utc) > new Date()) return ['Unaired', 'muted'];
    return ['Missing', 'bad'];
  }

  const shown = $derived((series ?? []).filter((s) => s.title.toLowerCase().includes(filter.trim().toLowerCase())));
  const pct = (s: Stats | null) => (s && s.episode_count > 0 ? Math.round((100 * s.episode_file_count) / s.episode_count) : 0);
</script>

<div class="page-head">
  <h1>Sonarr library{#if name && name !== 'Sonarr'} <span class="muted">· {name}</span>{/if}</h1>
  {#if series}<input type="search" placeholder="Filter shows" aria-label="Filter shows" bind:value={filter} />{/if}
</div>

{#if error}
  <p class="error">{error}</p>
{:else if series === null}
  <p class="muted">Loading…</p>
{:else}
  <p class="muted small">{filter.trim() ? `${shown.length} of ${series.length}` : series.length} shows</p>
  {#each shown as s (s.id)}
    <details class="card show" ontoggle={(e) => open(s, e)}>
      <summary>
        <strong>{s.title}</strong> <span class="muted">({s.year})</span>
        {#if s.network}<span class="muted small">{s.network}</span>{/if}
        {#if s.status}<span class="badge muted">{s.status}</span>{/if}
        {#if !s.monitored}<span class="badge warn">unmonitored</span>{/if}
        {#if s.statistics}
          <span class="progress small muted">
            {s.statistics.episode_file_count} / {s.statistics.episode_count} episodes
            <span class="bar good" role="meter" aria-label={`${s.title} episodes downloaded`} aria-valuemin="0"
              aria-valuemax={s.statistics.episode_count} aria-valuenow={s.statistics.episode_file_count}><span style:width={`${pct(s.statistics)}%`}></span></span>
          </span>
        {/if}
      </summary>
      {#if typeof episodes[s.id] === 'string'}
        <p class="error small">{episodes[s.id]}</p>
      {:else if !episodes[s.id]}
        <p class="muted small">Loading…</p>
      {:else}
        {#each seasons(episodes[s.id] as Episode[]) as [season, list] (season)}
          {@const have = list.filter((e) => e.has_file).length}
          <details class="season">
            <summary>{season === 0 ? 'Specials' : `Season ${season}`} <span class="muted small">{have} / {list.length} downloaded</span></summary>
            <table>
              <thead><tr><th>#</th><th>Title</th><th>Aired</th><th>Status</th></tr></thead>
              <tbody>
                {#each list as e (e.id)}
                  {@const [label, tone] = episodeState(e)}
                  <tr>
                    <td>{e.episode_number}</td>
                    <td>{e.title ?? ''}</td>
                    <td class="muted">{e.air_date_utc ? new Date(e.air_date_utc).toLocaleDateString() : '—'}</td>
                    <td><span class="badge {tone}">{label}</span></td>
                  </tr>
                {/each}
              </tbody>
            </table>
          </details>
        {/each}
      {/if}
    </details>
  {:else}
    <p class="muted">No shows match.</p>
  {/each}
{/if}

<style>
  .show { padding: 0.75rem 1rem; margin-bottom: 0.5rem; }
  .show > summary { display: flex; flex-wrap: wrap; align-items: center; gap: 0.5rem; }
  details.card.show[open] > summary { margin-bottom: 0.75rem; }
  .progress { margin-left: auto; display: flex; align-items: center; gap: 0.5rem; }
  .progress .bar { width: 8rem; margin: 0; }
  .season { margin: 0.25rem 0 0.5rem; }
  .season > summary { cursor: pointer; padding: 0.25rem 0; }
  .season table { margin: 0.25rem 0 0.75rem; }
  .season td:first-child { width: 3rem; font-variant-numeric: tabular-nums; }
</style>
