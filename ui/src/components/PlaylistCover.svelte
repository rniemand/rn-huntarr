<script lang="ts">
  import { SvelteSet } from 'svelte/reactivity';

  // QUEUE-28: four albums' pictures, or one; without any, its icon. An album Lidarr has no picture of is left out.
  let { covers = [], icon, large = false }: { covers?: string[]; icon: string; large?: boolean } = $props();
  const gone = new SvelteSet<string>();
  const there = $derived(covers.filter((c) => !gone.has(c)));
  const shown = $derived(there.length >= 4 ? there.slice(0, 4) : there.slice(0, 1));
</script>

<span class="cover" class:large class:four={shown.length === 4} aria-hidden="true">
  {#each shown as c (c)}<img src={c} alt="" loading="lazy" onerror={() => gone.add(c)} />{:else}<span class="icon" style:mask-image={`url("${icon}")`}></span>{/each}
</span>

<style>
  .cover { flex: none; display: grid; place-items: center; width: 2rem; height: 2rem; overflow: hidden; border-radius: var(--radius-sm); background: var(--panel-2); }
  .cover.large { width: 5.5rem; height: 5.5rem; }
  .four { grid-template: 1fr 1fr / 1fr 1fr; }
  img { display: block; width: 100%; height: 100%; min-width: 0; min-height: 0; object-fit: cover; }
  .icon { width: 1rem; height: 1rem; background: currentColor; mask: no-repeat center / contain; }
  .large .icon { width: 2rem; height: 2rem; }
</style>
