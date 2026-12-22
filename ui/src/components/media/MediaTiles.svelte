<script lang="ts">
  import type { MediaTitle } from '../../lib/media';
  import PosterTile from '../PosterTile.svelte';

  // MEDIA-09: posters of movies and shows. A show opens the library's page until My Media has its own (M3).
  let { titles, kinds = false, items = $bindable() }: { titles: MediaTitle[]; kinds?: boolean; items?: HTMLElement } = $props();
  const href = (t: MediaTitle) => `/${t.kind === 'movie' ? 'media/movie' : 'sonarr'}/${t.instance_id}/${t.id}`;
  const line = (t: MediaTitle) => [kinds ? (t.kind === 'movie' ? 'Movie' : 'Show') : null, t.year || null, t.instance_name].filter(Boolean).join(' · ');
</script>

<div class="gallery" bind:this={items}>
  {#each titles as t (`${t.instance_id}/${t.id}`)}
    <PosterTile href={href(t)} src={t.poster} title={t.title} subtitle={line(t)} check={t.watched ? 'Watched' : ''} left={t.unwatched}
      progress={t.position > 0 ? { item_id: t.id, position: t.position, duration: t.duration, watched: false } : undefined} />
  {/each}
</div>

<style>
  @media (max-width: 480px) { .gallery { grid-template-columns: repeat(3, minmax(0, 1fr)); gap: 0.9rem 0.6rem; } }
</style>
