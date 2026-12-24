<script lang="ts">
  import { orders, type AutoRules } from '../lib/autoPlaylist';
  import { get } from '../lib/api';
  import { loadSources, sources } from '../lib/titles.svelte';

  // QUEUE-24: which songs a playlist fills itself with.
  let { rules = $bindable() }: { rules: AutoRules } = $props();
  let genres = $state<string[]>([]);
  $effect(() => {
    // without them there is still everything else to choose
    loadSources().then(async () => {
      const found = await Promise.all((sources.list ?? []).filter((s) => s.app === 'lidarr')
        .map((s) => get<{ genres: { name: string }[] }>(`/api/instances/${s.instance_id}/song-filters`).then((f) => f.genres.map((g) => g.name))));
      genres = [...new Set(found.flat())].sort((a, b) => a.localeCompare(b));
    }).catch(() => {});
  });
</script>

<div class="rules">
  <label>Genre
    <select bind:value={rules.genre}>
      <option value={null}>Any genre</option>
      {#if rules.genre && !genres.includes(rules.genre)}<option value={rules.genre}>{rules.genre}</option>{/if}
      {#each genres as g (g)}<option value={g}>{g}</option>{/each}
    </select>
  </label>
  <label>Your rating
    <select bind:value={rules.min_rating}>
      <option value={null}>Any, or none</option>
      {#each [1, 2, 3, 4, 5] as n (n)}<option value={n}>{n === 5 ? '5' : `${n} and up`}</option>{/each}
    </select>
  </label>
  <label>From year<input type="number" min="1000" max="9999" placeholder="Any" bind:value={rules.from_year} /></label>
  <label>To year<input type="number" min="1000" max="9999" placeholder="Any" bind:value={rules.to_year} /></label>
  <label>Not played for (days)<input type="number" min="1" max="3650" placeholder="Doesn't matter" bind:value={rules.not_played_days} /></label>
  <label>At most (songs)<input type="number" min="1" max="500" required bind:value={rules.limit} /></label>
  <label>Order<select bind:value={rules.order}>{#each orders as [k, text] (k)}<option value={k}>{text[0].toUpperCase() + text.slice(1)}</option>{/each}</select></label>
  <label class="check"><input type="checkbox" bind:checked={rules.liked} /> Only liked songs</label>
</div>

<style>
  .rules { display: grid; grid-template-columns: repeat(auto-fit, minmax(11rem, 1fr)); gap: 0.6rem 0.75rem; align-items: end; }
  .rules label:not(.check) { display: flex; flex-direction: column; gap: 0.2rem; }
  .rules :is(select, input:not([type='checkbox'])) { width: 100%; min-width: 0; }
</style>
