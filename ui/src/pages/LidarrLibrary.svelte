<script lang="ts">
  import { get, message } from '../lib/api';
  import type { InstanceStatus } from '../lib/settings';

  // LIB-06: a read-only look at one Lidarr instance's artists and albums.
  interface Stats { album_count: number; track_file_count: number; track_count: number; size_on_disk: number }
  interface Artist { id: number; artist_name: string; status: string | null; monitored: boolean; statistics: Stats | null }
  interface Album { id: number; title: string; album_type: string | null; release_date: string | null; monitored: boolean; statistics: Stats | null }

  let { id }: { id: string } = $props();

  let name = $state('');
  let artists = $state<Artist[] | null>(null);
  let error = $state('');
  let filter = $state('');
  let albums = $state<Record<number, Album[] | string>>({}); // a string is the load error

  get<InstanceStatus[]>('/api/status').then((list) => (name = list.find((i) => i.instance_id === id)?.name ?? '')).catch(() => {});
  $effect(() => {
    get<Artist[]>(`/api/instances/${id}/artists`).then((a) => (artists = a)).catch((e) => (error = message(e)));
  });

  // Albums are fetched the first time an artist is opened.
  function open(a: Artist, event: Event) {
    if (!(event.currentTarget as HTMLDetailsElement).open || albums[a.id]) return;
    get<Album[]>(`/api/instances/${id}/artists/${a.id}/albums`)
      .then((list) => (albums[a.id] = list))
      .catch((e) => (albums[a.id] = message(e)));
  }

  function albumState(a: Album): [string, string] {
    const s = a.statistics;
    if (s && s.track_count > 0 && s.track_file_count >= s.track_count) return ['Downloaded', 'good'];
    if (s && s.track_file_count > 0) return ['Partial', 'warn'];
    if (!a.monitored) return ['Unmonitored', 'muted'];
    if (!a.release_date || new Date(a.release_date) > new Date()) return ['Unreleased', 'muted'];
    return ['Missing', 'bad'];
  }

  const shown = $derived((artists ?? []).filter((a) => a.artist_name.toLowerCase().includes(filter.trim().toLowerCase())));
  const pct = (s: Stats | null) => (s && s.track_count > 0 ? Math.round((100 * s.track_file_count) / s.track_count) : 0);
</script>

<div class="page-head">
  <h1>Lidarr library{#if name && name !== 'Lidarr'} <span class="muted">· {name}</span>{/if}</h1>
  {#if artists}<input type="search" placeholder="Filter artists" aria-label="Filter artists" bind:value={filter} />{/if}
</div>

{#if error}
  <p class="error">{error}</p>
{:else if artists === null}
  <p class="muted">Loading…</p>
{:else}
  <p class="muted small">{filter.trim() ? `${shown.length} of ${artists.length}` : artists.length} artists</p>
  {#each shown as a (a.id)}
    <details class="card artist" ontoggle={(e) => open(a, e)}>
      <summary>
        <strong>{a.artist_name}</strong>
        {#if a.statistics}<span class="muted small">{a.statistics.album_count} album{a.statistics.album_count === 1 ? '' : 's'}</span>{/if}
        {#if a.status}<span class="badge muted">{a.status}</span>{/if}
        {#if !a.monitored}<span class="badge warn">unmonitored</span>{/if}
        {#if a.statistics}
          <span class="progress small muted">
            {a.statistics.track_file_count} / {a.statistics.track_count} tracks
            <span class="bar good" role="meter" aria-label={`${a.artist_name} tracks downloaded`} aria-valuemin="0"
              aria-valuemax={a.statistics.track_count} aria-valuenow={a.statistics.track_file_count}><span style:width={`${pct(a.statistics)}%`}></span></span>
          </span>
        {/if}
      </summary>
      {#if typeof albums[a.id] === 'string'}
        <p class="error small">{albums[a.id]}</p>
      {:else if !albums[a.id]}
        <p class="muted small">Loading…</p>
      {:else}
        <table>
          <thead><tr><th>Album</th><th>Type</th><th>Released</th><th>Tracks</th><th>Status</th></tr></thead>
          <tbody>
            {#each albums[a.id] as Album[] as al (al.id)}
              {@const [label, tone] = albumState(al)}
              <tr>
                <td>{al.title}</td>
                <td class="muted">{al.album_type ?? '—'}</td>
                <td class="muted">{al.release_date ? new Date(al.release_date).toLocaleDateString() : '—'}</td>
                <td class="muted">{al.statistics ? `${al.statistics.track_file_count} / ${al.statistics.track_count}` : '—'}</td>
                <td><span class="badge {tone}">{label}</span></td>
              </tr>
            {:else}
              <tr><td colspan="5" class="muted">No albums.</td></tr>
            {/each}
          </tbody>
        </table>
      {/if}
    </details>
  {:else}
    <p class="muted">No artists match.</p>
  {/each}
{/if}

<style>
  .artist { padding: 0.75rem 1rem; margin-bottom: 0.5rem; }
  .artist > summary { display: flex; flex-wrap: wrap; align-items: center; gap: 0.5rem; }
  details.card.artist[open] > summary { margin-bottom: 0.75rem; }
  .progress { margin-left: auto; display: flex; align-items: center; gap: 0.5rem; }
  .progress .bar { width: 8rem; margin: 0; }
</style>
