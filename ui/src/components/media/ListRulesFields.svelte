<script lang="ts">
  import { listOrders, type ListRules } from '../../lib/autoList';
  import { ratings, seens } from '../../lib/media';
  import { titles } from '../../lib/titles.svelte';

  // MEDIA-94: which movies and shows a list fills itself with.
  let { rules = $bindable() }: { rules: ListRules } = $props();
  const genres = $derived([...new Set((titles.data?.titles ?? []).filter((t) => t.here && (!rules.kind || t.kind === rules.kind)).flatMap((t) => t.genres))].sort());
</script>

<div class="rules">
  <label>What<select bind:value={rules.kind}><option value={null}>Movies and shows</option><option value="movie">Movies</option><option value="show">Shows</option></select></label>
  <label>Genre
    <select bind:value={rules.genre}>
      <option value={null}>Any genre</option>
      {#if rules.genre && !genres.includes(rules.genre)}<option value={rules.genre}>{rules.genre}</option>{/if}
      {#each genres as g (g)}<option value={g}>{g}</option>{/each}
    </select>
  </label>
  <label>Watched<select bind:value={rules.seen}><option value={null}>Watched or not</option>{#each Object.entries(seens) as [k, [label]] (k)}<option value={k}>{label}</option>{/each}</select></label>
  <label>Shorter than (minutes)<input type="number" min="1" max="1000" placeholder="Any length" bind:value={rules.under} /></label>
  <label>From year<input type="number" min="1000" max="9999" placeholder="Any" bind:value={rules.from_year} /></label>
  <label>To year<input type="number" min="1000" max="9999" placeholder="Any" bind:value={rules.to_year} /></label>
  <label>Rating<select bind:value={rules.min_rating}><option value={null}>Any rating</option>{#each ratings as r (r)}<option value={Number(r)}>★ {r} or higher</option>{/each}</select></label>
  <label>Order<select bind:value={rules.order}>{#each listOrders as [k, text] (k)}<option value={k}>{text[0].toUpperCase() + text.slice(1)}</option>{/each}</select></label>
  <label>At most (titles)<input type="number" min="1" max="500" required bind:value={rules.limit} /></label>
</div>
<p class="muted small">Of a show, the length is an episode's. Watched counts for whoever looks at the list.</p>

<style>
  .rules { display: grid; grid-template-columns: repeat(auto-fit, minmax(11rem, 1fr)); gap: 0.6rem 0.75rem; align-items: end; }
  .rules label { display: flex; flex-direction: column; gap: 0.2rem; }
  .rules :is(select, input) { width: 100%; min-width: 0; }
</style>
