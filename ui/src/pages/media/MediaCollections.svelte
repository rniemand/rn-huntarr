<script module lang="ts">
  const kept = { find: '', unfinished: false }; // while the app is open
</script>

<script lang="ts">
  import { matches } from '../../lib/library';
  import { message } from '../../lib/api';
  import { keyOf, type MediaCollection, type MediaTitle } from '../../lib/media';
  import { collections } from '../../lib/titles.svelte';
  import { byTitle } from '../../lib/titleSort';
  import { toast } from '../../lib/toast.svelte';
  import Count from '../../components/Count.svelte';
  import LoadError from '../../components/LoadError.svelte';
  import MediaHeader from '../../components/media/MediaHeader.svelte';
  import MediaRow from '../../components/media/MediaRow.svelte';
  import * as icons from '../../lib/icons';
  import IconButton from '../../components/IconButton.svelte';
  import PutOnList from '../../components/media/PutOnList.svelte';
  import MissingFilms from '../../components/media/MissingFilms.svelte';
  import MediaUnreachable from '../../components/media/MediaUnreachable.svelte';
  import PosterTile from '../../components/PosterTile.svelte';

  // MEDIA-38: the film series with two or more films here, each a row in the order they came out.
  let error = $state('');
  $effect(() => {
    collections.read.load().catch((e) => (collections.data ? toast(message(e), false) : (error = message(e))));
  });
  const data = $derived(collections.data);
  // MEDIA-58: by the name of the series or of a film in it
  let find = $state(kept.find);
  let unfinished = $state(kept.unfinished);
  $effect(() => { [kept.find, kept.unfinished] = [find, unfinished]; });
  const list = $derived((data?.collections ?? []).filter((c) => [c, ...c.films].some((t) => matches(t.title, find)) && (!unfinished || c.films.some((f) => !f.watched))).sort((a, b) => byTitle(a.title, b.title)));
  const next = $derived(new Set(list.filter((c) => c.films.some((f) => f.watched || f.started)).map((c) => c.films.find((f) => !f.watched)).filter((f) => !!f).map(keyOf)));
  let putting = $state.raw<MediaCollection | null>(null);
  const heading = (c: MediaCollection) => {
    const seen = c.films.filter((f) => f.watched).length;
    return `${c.title} · ${seen === c.films.length ? 'all' : seen} of ${c.films.length} watched`;
  };
</script>

{#snippet film(t: MediaTitle)}
  <PosterTile href={`/media/movie/${t.instance_id}/${t.id}`} src={t.poster} title={t.title} subtitle={[t.year || null, t.instance_name].filter(Boolean).join(' · ')} check={t.watched ? 'Watched' : ''} badge={next.has(keyOf(t)) ? ['Next', 'good'] : null}
    progress={t.position > 0 ? { item_id: t.id, position: t.position, duration: t.duration, watched: false } : undefined} />
{/snippet}

<MediaHeader>
  <div class="page-head"><div class="title"><h1>Collections</h1>{#if data}<span class="muted"><Count n={list.length} /></span>{/if}</div>
    {#if data?.collections.length}<div class="tools">
      <input type="search" aria-label="Search collections" placeholder="Search" maxlength="200" bind:value={find} />
      <label class="check"><input type="checkbox" bind:checked={unfinished} /> Not finished</label>
    </div>{/if}
  </div>
  <MediaUnreachable list={data?.unreachable} />
  {#if error}
    <LoadError text={error} />
  {:else if !data}
    <div class="skeleton" role="status" aria-label="Loading"></div>
  {:else}
    {#each list as c (`${c.instance_id}/${c.id}`)}
      <MediaRow title={heading(c)} list={c.films} key={keyOf} card={film}>
        {#snippet actions()}
          {@const first = c.films.find((f) => !f.watched) ?? c.films[0]}
          <div class="acts"><!-- MEDIA-106 -->
            <IconButton sameTab icon={icons.play} href={`/watch/radarr/${first.instance_id}/${first.id}`} label={`Play ${c.title}: ${first.title}`} />
            <IconButton icon={icons.playlist} label={`Put ${c.title} on a list`} onclick={() => (putting = c)} />
          </div>
        {/snippet}
      </MediaRow>
      <MissingFilms films={c.missing} title={`${c.title}: not here`} />
    {:else}
      {#if data.collections.length}<p class="muted">No collections match. <button type="button" class="link" onclick={() => { find = ''; unfinished = false; }}>Show all</button></p>
      {:else if !data.unreachable.length}<p class="muted">None yet. A film series appears here once two of its films are downloaded.</p>{/if}
    {/each}
  {/if}
</MediaHeader>

<PutOnList bind:of={putting} />

<style>
  .acts { display: flex; gap: 0.4rem; margin-right: auto; }
  .title { display: flex; align-items: baseline; gap: 0.6rem; }
</style>
