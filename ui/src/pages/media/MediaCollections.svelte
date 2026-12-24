<script lang="ts">
  import { message } from '../../lib/api';
  import { keyOf, type MediaCollection, type MediaTitle } from '../../lib/media';
  import { collections } from '../../lib/titles.svelte';
  import { byTitle } from '../../lib/titleSort';
  import { toast } from '../../lib/toast.svelte';
  import Count from '../../components/Count.svelte';
  import LoadError from '../../components/LoadError.svelte';
  import MediaHeader from '../../components/media/MediaHeader.svelte';
  import MediaRow from '../../components/media/MediaRow.svelte';
  import MissingFilms from '../../components/media/MissingFilms.svelte';
  import MediaUnreachable from '../../components/media/MediaUnreachable.svelte';
  import PosterTile from '../../components/PosterTile.svelte';

  // MEDIA-38: the film series with two or more films here, each a row in the order they came out.
  let error = $state('');
  $effect(() => {
    collections.read.load().catch((e) => (collections.data ? toast(message(e), false) : (error = message(e))));
  });
  const data = $derived(collections.data);
  const list = $derived([...(data?.collections ?? [])].sort((a, b) => byTitle(a.title, b.title)));
  const heading = (c: MediaCollection) => {
    const seen = c.films.filter((f) => f.watched).length;
    return `${c.title} · ${seen === c.films.length ? 'all' : seen} of ${c.films.length} watched`;
  };
</script>

{#snippet film(t: MediaTitle)}
  <PosterTile href={`/media/movie/${t.instance_id}/${t.id}`} src={t.poster} title={t.title} subtitle={[t.year || null, t.instance_name].filter(Boolean).join(' · ')} check={t.watched ? 'Watched' : ''}
    progress={t.position > 0 ? { item_id: t.id, position: t.position, duration: t.duration, watched: false } : undefined} />
{/snippet}

<MediaHeader>
  <div class="page-head"><div class="title"><h1>Collections</h1>{#if data}<span class="muted"><Count n={list.length} /></span>{/if}</div></div>
  <MediaUnreachable list={data?.unreachable} />
  {#if error}
    <LoadError text={error} />
  {:else if !data}
    <div class="skeleton" role="status" aria-label="Loading"></div>
  {:else}
    {#each list as c (`${c.instance_id}/${c.id}`)}
      <MediaRow title={heading(c)} list={c.films} key={keyOf} card={film} />
      <MissingFilms films={c.missing} title={`${c.title}: not here`} />
    {:else}
      {#if !data.unreachable.length}<p class="muted">None yet. A film series appears here once two of its films are downloaded.</p>{/if}
    {/each}
  {/if}
</MediaHeader>

<style>
  .title { display: flex; align-items: baseline; gap: 0.6rem; }
</style>
