<script lang="ts">
  import { get } from '../../lib/api';
  import { keyOf, type MediaMore, type MediaTitle } from '../../lib/media';
  import PosterTile from '../PosterTile.svelte';
  import MediaRow from './MediaRow.svelte';

  // MEDIA-32: under a title: its cast, its film series and titles like it. An extra: when it can't be read the page just goes without.
  let { id, itemId, trailer = $bindable(), makers = $bindable([]) }: { id: string; itemId: string; trailer: string | null; makers?: MediaMore['makers'] } = $props(); // the page is built again for each title
  let more = $state.raw<MediaMore | null>(null);
  let faceless = $state(new Set<string>()); // pictures that didn't load
  $effect(() => {
    get<MediaMore>(`/api/media/${id}/more/${itemId}`).then((m) => ([more, trailer, makers] = [m, m.trailer, m.makers])).catch(() => {});
  });
</script>

{#snippet poster(t: MediaTitle)}
  <PosterTile href={`/media/${t.kind}/${t.instance_id}/${t.id}`} src={t.poster} title={t.title} subtitle={t.year ? String(t.year) : ''} check={t.watched ? 'Watched' : ''} left={t.unwatched}
    progress={t.position > 0 ? { item_id: t.id, position: t.position, duration: t.duration, watched: false } : undefined} />
{/snippet}

{#if more}
  <div class="more">
    <MediaRow title={more.collection ?? 'In the same series'} list={more.together} key={keyOf} card={poster} />
    <MediaRow title="More like this" list={more.similar} key={keyOf} card={poster} />
    <MediaRow title="Cast" list={more.cast} key={(p) => `${p.name}/${p.role}`}>
      {#snippet card(p)}
        <svelte:element this={p.id ? 'a' : 'div'} class="person" href={p.id ? `/media/person/${p.id}` : undefined} title={p.id ? `What is here with ${p.name}` : undefined}><!-- MEDIA-44 -->
          {#if p.picture && !faceless.has(p.picture)}<img src={p.picture} alt="" loading="lazy" onerror={() => (faceless = new Set(faceless).add(p.picture!))} />
          {:else}<span class="blank" aria-hidden="true">{p.name.split(/\s+/).map((w) => w[0]).slice(0, 2).join('')}</span>{/if}
          <span class="name">{p.name}</span>
          {#if p.role}<span class="muted small">{p.role}</span>{/if}
        </svelte:element>
      {/snippet}
    </MediaRow>
  </div>
{/if}

<style>
  .more { margin-top: 1.75rem; }
  .person { display: flex; flex-direction: column; gap: 0.15rem; overflow-wrap: anywhere; color: inherit; text-decoration: none; }
  a.person:hover .name, a.person:focus-visible .name { text-decoration: underline; }
  img, .blank { width: 100%; aspect-ratio: 2 / 3; margin-bottom: 0.2rem; border: 1px solid var(--border); border-radius: var(--radius-sm); background: var(--panel-2); object-fit: cover; }
  .blank { display: grid; place-items: center; font-size: 1.6rem; color: var(--muted); }
  .name { font-weight: 600; }
</style>
