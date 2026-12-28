<script lang="ts">
  import { api, get, message, put } from '../../lib/api';
  import * as icons from '../../lib/icons';
  import { keyOf, type MediaTitle, type Unreachable } from '../../lib/media';
  import { matches } from '../../lib/library';
  import { toast } from '../../lib/toast.svelte';
  import Count from '../../components/Count.svelte';
  import IconButton from '../../components/IconButton.svelte';
  import LoadError from '../../components/LoadError.svelte';
  import ShowThumbs from '../../components/media/ShowThumbs.svelte';
  import MediaHeader from '../../components/media/MediaHeader.svelte';
  import MediaUnreachable from '../../components/media/MediaUnreachable.svelte';

  // MEDIA-43: what this account gave a thumb up or down, to look over and take back.
  let data = $state.raw<{ up: MediaTitle[]; down: MediaTitle[]; hidden: MediaTitle[]; unreachable: Unreachable[] } | null>(null);
  let error = $state('');
  let working = $state('');
  const load = () => get<NonNullable<typeof data>>('/api/media/ratings').then((r) => ([data, error] = [r, ''])).catch((e) => (data ? toast(message(e), false) : (error = message(e))));
  load();
  // MEDIA-108
  let find = $state('');
  const many = $derived(!!data && data.up.length + data.down.length + data.hidden.length > 10);
  const shown = $derived.by(() => {
    const only = (list: MediaTitle[] = []) => list.filter((t) => matches(t.title, many ? find : ''));
    return { up: only(data?.up), down: only(data?.down), hidden: only(data?.hidden) };
  });
  // MEDIA-97: up null: one that isn't for them
  async function takeBack(t: MediaTitle, up: boolean | null) {
    const path = `/api/media/${t.instance_id}/${up === null ? 'hidden' : 'rating'}/${t.id}`;
    working = keyOf(t);
    try {
      await api('DELETE', path);
      await load();
      toast(up === null ? `${t.title} can be suggested to you again.` : `Took back the thumb ${up ? 'up' : 'down'} for ${t.title}.`, true, { label: 'Undo', run: () => (up === null ? put(path) : put(path, { up })).then(load).catch((e) => toast(message(e), false)) });
    } catch (e) {
      toast(message(e), false);
    } finally {
      working = '';
    }
  }
</script>

{#snippet list(title: string, note: string, titles: MediaTitle[], up: boolean | null)}
  <section>
    <h2>{title} <span class="muted"><Count n={titles.length} /></span></h2>
    <p class="muted small">{note}</p>
    <ul>
      {#each titles as t (keyOf(t))}
        <li>
          {#if t.poster}<img src={t.poster} alt="" loading="lazy" />{:else}<span class="blank"></span>{/if}
          <div class="what"><a href={`/media/${t.kind}/${t.instance_id}/${t.id}`}>{t.title}</a><span class="muted small">{[t.kind === 'movie' ? 'Movie' : 'Show', t.year || null].filter(Boolean).join(' · ')}</span></div>
          <IconButton plain icon={up === null ? icons.ignore : up ? icons.thumbUpOn : icons.dislikeOn} busy={working === keyOf(t)} disabled={working !== ''} label={up === null ? `Suggest ${t.title} to me again` : `Take back the thumb ${up ? 'up' : 'down'} for ${t.title}`} onclick={() => takeBack(t, up)} />
        </li>
      {/each}
    </ul>
  </section>
{/snippet}

<MediaHeader>
  <h1>Your thumbs</h1>
  <ShowThumbs />
  <MediaUnreachable list={data?.unreachable} />
  {#if error}
    <LoadError text={error} retry={load} />
  {:else if !data}
    <div class="skeleton" role="status" aria-label="Loading"></div>
  {:else if !data.up.length && !data.down.length && !data.hidden.length}
    {#if !data.unreachable.length}<p class="muted">None yet. Give a movie or show a thumb up or down on its page, and Home suggests more, or less, like it.</p>{/if}
  {:else}
    {#if many}<input type="search" class="find" aria-label="Search your thumbs" placeholder="Search by title" maxlength="200" bind:value={find} />{/if}
    {#if !shown.up.length && !shown.down.length && !shown.hidden.length}<p class="muted" role="status">None match. <button type="button" class="link" onclick={() => (find = '')}>Show all</button></p>{/if}
    <div class="lists">
      {#if shown.up.length}{@render list('Liked', 'Home suggests more like these.', shown.up, true)}{/if}
      {#if shown.down.length}{@render list('Not liked', "Home doesn't suggest these, or others because of them.", shown.down, false)}{/if}
      {#if shown.hidden.length}{@render list('Not for me', "Never suggested to you. That says nothing about others like them.", shown.hidden, null)}{/if}
    </div>
  {/if}
</MediaHeader>

<style>
  .find { width: 100%; max-width: 25rem; margin-bottom: 1rem; }
  .lists { display: grid; grid-template-columns: repeat(auto-fit, minmax(min(22rem, 100%), 1fr)); gap: 0 2rem; align-items: start; }
  section { min-width: 0; margin-bottom: 1.5rem; }
  h2, p { margin: 0 0 0.25rem; }
  ul { list-style: none; margin: 0; padding: 0; }
  li { display: flex; align-items: center; gap: 0.75rem; padding: 0.5rem 0; border-bottom: 1px solid var(--border); }
  img, .blank { flex: none; width: 2.75rem; aspect-ratio: 2 / 3; object-fit: cover; border-radius: var(--radius-sm); background: var(--panel-2); }
  .what { flex: 1; min-width: 0; display: grid; overflow-wrap: anywhere; }
  .what a { font-weight: 600; color: inherit; }
</style>
