<script lang="ts">
  import { api, get, message, put } from '../../lib/api';
  import * as icons from '../../lib/icons';
  import { byNext, nextOf, type Followed } from '../../lib/following';
  import { matches } from '../../lib/library';
  import type { Unreachable } from '../../lib/media';
  import { toast } from '../../lib/toast.svelte';
  import IconButton from '../../components/IconButton.svelte';
  import LoadError from '../../components/LoadError.svelte';
  import MediaHeader from '../../components/media/MediaHeader.svelte';
  import MediaUnreachable from '../../components/media/MediaUnreachable.svelte';
  import PushToggle from '../../components/media/PushToggle.svelte';

  // NOTIFY-18..20: the shows, movies and artists this account follows, to look over and stop following.
  let data = $state.raw<{ shows: Followed[]; movies: Followed[]; artists: Followed[]; unreachable: Unreachable[] } | null>(null);
  let error = $state('');
  let working = $state('');
  const failed = (e: unknown) => toast(message(e), false);
  const keyOf = (s: Followed) => `${s.instance_id}/${s.id}`;
  const load = () => get<NonNullable<typeof data>>('/api/media/following').then((r) => ([data, error] = [r, ''])).catch((e) => (data ? failed(e) : (error = message(e))));
  load();
  // MEDIA-104, 108
  let find = $state('');
  let sort = $state(localStorage.getItem('rn-huntarr.following.sort') ?? '');
  $effect(() => localStorage.setItem('rn-huntarr.following.sort', sort));
  const total = $derived(data ? data.shows.length + data.movies.length + data.artists.length : 0);
  const pick = (list: Followed[] = []) => {
    const some = list.filter((s) => matches(s.title, total > 10 ? find : ''));
    return sort ? byNext(some) : some;
  };
  const groups = $derived(([['Shows', 'show', pick(data?.shows)], ['Movies you wait for', 'movie', pick(data?.movies)], ['Artists', 'music', pick(data?.artists)]] as const).filter(([, , list]) => list.length));
  async function stop(s: Followed) {
    const path = `/api/media/${s.instance_id}/follow/${s.id}`;
    working = keyOf(s);
    try {
      await api('DELETE', path);
      toast(`You no longer follow ${s.title}.`, true, { label: 'Undo', run: () => put(path).then(load).catch(failed) });
      await load();
    } catch (e) {
      failed(e);
    } finally {
      working = '';
    }
  }
</script>

<MediaHeader>
  <h1>Following</h1>
  <p class="muted">You get a message when a new episode of these shows or a new album by these artists is ready, and once when a movie you wait for is here.</p>
  <PushToggle />
  <MediaUnreachable list={data?.unreachable} />
  {#if error}
    <LoadError text={error} retry={load} />
  {:else if !data}
    <div class="skeleton" role="status" aria-label="Loading"></div>
  {:else if !total}
    {#if !data.unreachable.length}<p class="muted">None yet. Press Follow on a show's or an artist's page, or “Tell me when it's here” on that of a movie that isn't.</p>{/if}
  {:else}
    {#if total > 1}<div class="tools">
      {#if total > 10}<input type="search" aria-label="Search what you follow" placeholder="Search" maxlength="200" bind:value={find} />{/if}
      <select aria-label="Sort what you follow" bind:value={sort}><option value="">A–Z</option><option value="next">What's next first</option></select>
    </div>{/if}
    {#if !groups.length}<p class="muted" role="status">None match. <button type="button" class="link" onclick={() => (find = '')}>Show all</button></p>{/if}
    {#each groups as [name, kind, list] (kind)}
    {#if groups.length > 1}<h2>{name}</h2>{/if}
    <ul>
      {#each list as s (keyOf(s))}
        <li>
          {#if s.poster}<img class:square={kind === 'music'} src={s.poster} alt="" loading="lazy" />{:else}<span class="blank" class:square={kind === 'music'}></span>{/if}
          <div class="what"><a href={`/media/${kind}/${s.instance_id}/${s.id}`}>{s.title}</a><span class="muted small">{[s.year || null, s.instance_name].filter(Boolean).join(' · ')}</span>{#if nextOf(s, kind)}<span class="small">{nextOf(s, kind)}</span>{/if}</div>
          <IconButton plain icon={icons.followOn} busy={working === keyOf(s)} disabled={working !== ''} label={`Stop following ${s.title}`} onclick={() => stop(s)} />
        </li>
      {/each}
    </ul>
    {/each}
  {/if}
</MediaHeader>

<style>
  ul { list-style: none; margin: 0; padding: 0; max-width: 50rem; }
  li { display: flex; align-items: center; gap: 0.75rem; padding: 0.5rem 0; border-bottom: 1px solid var(--border); }
  img, .blank { flex: none; width: 2.75rem; aspect-ratio: 2 / 3; object-fit: cover; border-radius: var(--radius-sm); background: var(--panel-2); }
  .square { aspect-ratio: 1; }
  .what { flex: 1; min-width: 0; display: grid; overflow-wrap: anywhere; }
  .what a { font-weight: 600; color: inherit; }
</style>
