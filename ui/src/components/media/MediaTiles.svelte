<script lang="ts">
  import type { MediaTitle } from '../../lib/media';
  import { showCodecs } from '../../lib/titles.svelte';
  import PosterTile from '../PosterTile.svelte';

  // MEDIA-09: posters of movies and shows.
  let { titles, kinds = false, items = $bindable() }: { titles: MediaTitle[]; kinds?: boolean; items?: HTMLElement } = $props();
  const href = (t: MediaTitle) => `/media/${t.kind}/${t.instance_id}/${t.id}`;
  const line = (t: MediaTitle) => [kinds ? (t.kind === 'movie' ? 'Movie' : 'Show') : null, t.year || null, t.instance_name].filter(Boolean).join(' · ');
  // MEDIA-19/20
  const about = (t: MediaTitle) => (t.kind === 'show' ? showCodecs.of[`${t.instance_id}/${t.id}`] : { codecs: t.codec ? [t.codec] : [], uhd: t.uhd });
</script>

<div class="gallery" bind:this={items}>
  {#each titles as t (`${t.instance_id}/${t.id}`)}
    {@const files = about(t)?.codecs ?? []}
    <PosterTile corner={files.length > 1 ? `${files[0]} +${files.length - 1}` : files[0]} cornerTitle={files.join(', ')} size={about(t)?.uhd ?? ''} href={href(t)} src={t.poster} title={t.title} subtitle={line(t)} check={t.watched ? 'Watched' : ''} left={t.unwatched}
      progress={t.position > 0 ? { item_id: t.id, position: t.position, duration: t.duration, watched: false } : undefined} />
  {/each}
</div>

<style>
  @media (max-width: 480px) { .gallery { grid-template-columns: repeat(3, minmax(0, 1fr)); gap: 0.9rem 0.6rem; }
    .gallery :global(.corner) { font-size: 0.65rem; padding: 0.1rem 0.35rem; white-space: nowrap; } } /* MEDIA-19: on one line */
  .gallery :global(.art) { container-type: inline-size; }
  @container (max-width: 170px) { .gallery :global(.corner.left) { bottom: 2rem; } } /* MEDIA-20: no room beside it, so above */
</style>
