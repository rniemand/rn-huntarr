<script lang="ts">
  import { Cached } from '../../lib/cache.svelte';
  import { message } from '../../lib/api';
  import type { MediaTitle, MissingFilm, Unreachable } from '../../lib/media';
  import { toast } from '../../lib/toast.svelte';
  import Count from '../../components/Count.svelte';
  import LoadError from '../../components/LoadError.svelte';
  import MediaHeader from '../../components/media/MediaHeader.svelte';
  import MediaTiles from '../../components/media/MediaTiles.svelte';
  import MediaUnreachable from '../../components/media/MediaUnreachable.svelte';
  import MissingFilms from '../../components/media/MissingFilms.svelte';

  // MEDIA-44: someone of a cast, and what is here with them.
  let { id }: { id: string } = $props(); // the page is built again for each person
  let person = $state.raw<{ name: string | null; picture: string | null; titles: MediaTitle[]; unreachable: Unreachable[]; missing: MissingFilm[] } | null>(null);
  let error = $state('');
  const read = new Cached<NonNullable<typeof person>>(() => `/api/media/people/${id}`, (p) => (person = p));
  const load = () => read.load().then(() => (error = '')).catch((e) => (person ? toast(message(e), false) : (error = message(e))));
  void load();
</script>

<MediaHeader>
  {#if error}
    <LoadError text={error} retry={load} />
  {:else if !person}
    <div class="skeleton" role="status" aria-label="Loading"></div>
  {:else}
    <div class="who">
      {#if person.picture}<img src={person.picture} alt="" onerror={(e) => (e.currentTarget as HTMLElement).remove()} />{/if}
      <div>
        <h1>{person.name ?? 'Cast'}</h1>
        {#if person.name}<p class="muted"><Count n={person.titles.length} /> {person.titles.length === 1 ? 'title' : 'titles'} here</p>
        {:else}<p class="muted">TMDB, which knows what everyone is in, didn't answer. Try again later.</p>{/if}
      </div>
    </div>
    <MediaUnreachable list={person.unreachable} />
    <MediaTiles titles={person.titles} kinds />
    <div class="missing"><MissingFilms films={person.missing} title="Films that aren't here" /></div>
  {/if}
</MediaHeader>

<style>
  .missing { margin-top: 1.75rem; }
  .who { display: flex; align-items: center; gap: 1rem; margin-bottom: 1.25rem; }
  .who p, h1 { margin: 0; }
  img { width: 6rem; aspect-ratio: 2 / 3; object-fit: cover; border: 1px solid var(--border); border-radius: var(--radius-sm); }
</style>
