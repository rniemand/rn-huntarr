<script lang="ts">
  import { get, message } from '../lib/api';
  import { loadProgress, type Progress } from '../lib/watch';

  // WATCH-35: the player's list of a show's downloaded episodes, a season at a time, opened at the one playing.
  let { id, series, item, onpick }: { id: string; series: number; item: string; onpick: (episode: number) => void } = $props();
  interface Episode { id: number; season_number: number; episode_number: number; title: string | null; has_file: boolean }
  let episodes = $state.raw<Episode[] | null>(null);
  let progress = $state.raw<Record<number, Progress | undefined>>({});
  let season = $state(0);
  let error = $state('');
  $effect(() => {
    Promise.all([get<Episode[]>(`/api/instances/${id}/series/${series}/episodes`), loadProgress(id, String(series)).catch(() => ({}))]).then(([all, places]) => {
      progress = places;
      season = all.find((e) => e.id === Number(item))?.season_number ?? 1;
      episodes = all.filter((e) => e.has_file);
    }).catch((e) => (error = message(e)));
  });
  const seasons = $derived([...new Set((episodes ?? []).map((e) => e.season_number))]);
</script>

{#if error}<p role="alert">{error}</p>
{:else if !episodes}<p role="status">Loading…</p>
{:else}
  {#if seasons.length > 1}
    <select aria-label="Season" bind:value={season}>{#each seasons as n (n)}<option value={n}>{n ? `Season ${n}` : 'Specials'}</option>{/each}</select>
  {/if}
  {#each episodes.filter((e) => e.season_number === season) as e (e.id)}
    {@const on = e.id === Number(item)}
    {@const p = progress[e.id]}
    <button type="button" aria-pressed={on} onclick={() => onpick(e.id)} {@attach (b) => { if (on) b.focus(); }}>
      {e.episode_number} · {e.title || 'Untitled'}{#if p?.watched || p?.position}<span class="muted">{p.watched ? 'Watched' : 'Started'}</span>{/if}
    </button>
  {/each}
{/if}

<style>
  p { margin: 0.5rem 0.75rem; }
  select { min-height: 2.75rem; margin-bottom: 0.35rem; }
</style>
