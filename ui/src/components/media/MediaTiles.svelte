<script lang="ts">
  import type { MediaTitle } from '../../lib/media';
  import { filesOf } from '../../lib/titles.svelte';
  import { keyOf } from '../../lib/media';
  import type { Picker } from '../../lib/pick.svelte';
  import PosterTile from '../PosterTile.svelte';
  import { formatCount } from '../../lib/count';

  // MEDIA-09: posters of movies and shows.
  let { titles, kinds = false, items = $bindable(), picker }: { titles: MediaTitle[]; kinds?: boolean; items?: HTMLElement; picker?: Picker<string> } = $props(); // picker: MEDIA-30
  const href = (t: MediaTitle) => `/media/${t.kind}/${t.instance_id}/${t.id}`;
  const line = (t: MediaTitle) => [kinds ? (t.kind === 'movie' ? 'Movie' : 'Show') : null, t.year || null, t.instance_name].filter(Boolean).join(' · ');
</script>

<div class="gallery" bind:this={items}>
  {#each titles as t (keyOf(t))}
    {@const files = filesOf(t)?.codecs ?? []}
    <PosterTile badge={t.here ? null : ['Not here yet', 'muted']} corner={files.length > 1 ? `${files[0]} +${formatCount(files.length - 1)}` : files[0]} cornerTitle={files.join(', ')} size={filesOf(t)?.uhd ?? ''} href={href(t)} src={t.poster} title={t.title} subtitle={line(t)} check={t.watched ? 'Watched' : ''} left={t.unwatched}
      onpick={picker?.on ? (e) => picker.pick(titles.map(keyOf), keyOf(t), e.shiftKey) : undefined} picked={picker?.on && picker.ids.has(keyOf(t))}
      progress={t.position > 0 ? { item_id: t.id, position: t.position, duration: t.duration, watched: false } : undefined} />
  {/each}
</div>

<style>
  @media (max-width: 480px) { .gallery { grid-template-columns: repeat(3, minmax(0, 1fr)); gap: 0.9rem 0.6rem; }
    .gallery :global(.corner) { font-size: 0.65rem; padding: 0.1rem 0.35rem; white-space: nowrap; } } /* MEDIA-19: on one line */
  .gallery :global(.art) { container-type: inline-size; }
  @container (max-width: 170px) { .gallery :global(.corner.left) { bottom: 2rem; } } /* MEDIA-20: no room beside it, so above */
</style>
