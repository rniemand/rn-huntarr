<script lang="ts">
  import { get, message } from '../lib/api';
  import type { InstanceStatus } from '../lib/settings';

  // LIB-04: a read-only look at one Radarr instance's movies.
  interface Movie {
    id: number; title: string; year: number; status: string | null; studio: string | null;
    monitored: boolean; has_file: boolean; is_available: boolean; size_on_disk: number; quality: string | null;
  }

  let { id }: { id: string } = $props();

  let name = $state('');
  let movies = $state<Movie[] | null>(null);
  let error = $state('');
  let filter = $state('');

  get<InstanceStatus[]>('/api/status').then((list) => (name = list.find((i) => i.instance_id === id)?.name ?? '')).catch(() => {});
  $effect(() => {
    get<Movie[]>(`/api/instances/${id}/movies`).then((m) => (movies = m)).catch((e) => (error = message(e)));
  });

  function movieState(m: Movie): [string, string] {
    if (m.has_file) return ['Downloaded', 'good'];
    if (!m.monitored) return ['Unmonitored', 'muted'];
    if (!m.is_available) return ['Unreleased', 'muted'];
    return ['Missing', 'bad'];
  }

  const size = (bytes: number) => (bytes > 0 ? `${(bytes / 1024 ** 3).toFixed(1)} GB` : '—');
  const shown = $derived((movies ?? []).filter((m) => m.title.toLowerCase().includes(filter.trim().toLowerCase())));
  const have = $derived((movies ?? []).filter((m) => m.has_file).length);
</script>

<div class="page-head">
  <h1>Radarr library{#if name && name !== 'Radarr'} <span class="muted">· {name}</span>{/if}</h1>
  {#if movies}<input type="search" placeholder="Filter movies" aria-label="Filter movies" bind:value={filter} />{/if}
</div>

{#if error}
  <p class="error">{error}</p>
{:else if movies === null}
  <p class="muted">Loading…</p>
{:else}
  <p class="muted small">{filter.trim() ? `${shown.length} of ${movies.length}` : movies.length} movies · {have} downloaded</p>
  <div class="card">
    <table>
      <thead><tr><th>Title</th><th>Year</th><th>Studio</th><th>Quality</th><th>Size</th><th>Status</th></tr></thead>
      <tbody>
        {#each shown as m (m.id)}
          {@const [label, tone] = movieState(m)}
          <tr>
            <td>{m.title}</td>
            <td class="muted">{m.year || '—'}</td>
            <td class="muted">{m.studio ?? '—'}</td>
            <td class="muted">{m.quality ?? '—'}</td>
            <td class="muted">{size(m.size_on_disk)}</td>
            <td><span class="badge {tone}">{label}</span></td>
          </tr>
        {:else}
          <tr><td colspan="6" class="muted">No movies match.</td></tr>
        {/each}
      </tbody>
    </table>
  </div>
{/if}
