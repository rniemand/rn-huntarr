<script module lang="ts">
  import type { Filter } from '../../lib/media';

  // Kept while the app is open.
  const filters: Record<string, Filter> = {};
</script>

<script lang="ts">
  import { untrack } from 'svelte';
  import { api, message, post, put } from '../../lib/api';
  import { listRulesText, newListRules } from '../../lib/autoList';
  import { lists, loadLists, nextOnList, type Mix } from '../../lib/lists.svelte';
  import * as icons from '../../lib/icons';
  import { decadeOf, isLength, isRated, keep, lengths, type MediaTitle, pictures, ratings, readFilter, seens, sorted, sorts, takes, toWatch, writeFilter } from '../../lib/media';
  import { byName } from '../../lib/spoken';
  import { languageName } from '../../lib/subtitles.svelte';
  import { Picker } from '../../lib/pick.svelte';
  import { filesOf, loadShowCodecs, loadSpoken, spokenOf, titles } from '../../lib/titles.svelte';
  import { navigate } from '../../lib/router.svelte';
  import { toast } from '../../lib/toast.svelte';
  import IconButton from '../../components/IconButton.svelte';
  import LoadError from '../../components/LoadError.svelte';
  import { shareBody, shareOf, shareReady } from '../../lib/sharing';
  import ShareWith from '../../components/ShareWith.svelte';
  import Whose from '../../components/Whose.svelte';
  import ListRulesFields from '../../components/media/ListRulesFields.svelte';
  import Modal from '../../components/Modal.svelte';
  import MediaBulk from '../../components/media/MediaBulk.svelte';
  import MediaHeader from '../../components/media/MediaHeader.svelte';
  import OrderList from '../../components/media/OrderList.svelte';
  import MediaTiles from '../../components/media/MediaTiles.svelte';
  import MediaUnreachable from '../../components/media/MediaUnreachable.svelte';
  import Scrubber from '../../components/Scrubber.svelte';
  import Count from '../../components/Count.svelte';

  // MEDIA-09: every movie or show that can be played, as posters. MEDIA-14: or both, on My List.
  // MEDIA-47: or on another list
  let { kind, list = 0 }: { kind: 'movie' | 'show' | 'list'; list?: number } = $props(); // the page is built again for each
  const grid = untrack(() => (list ? `list-${list}` : kind)); // what the filters and the order are kept for
  const named = $derived(list ? lists.list?.find((l) => l.id === list) : undefined);
  const noun = $derived({ movie: 'movies', show: 'shows', list: 'titles' }[kind]);
  const heading = $derived({ movie: 'Movies', show: 'Shows', list: list ? (named?.name ?? 'List') : 'My List' }[kind]);

  const data = $derived(titles.data);
  let error = $state('');
  const failed = (e: unknown) => (data ? toast(message(e), false) : (error = message(e)));
  $effect(() => {
    titles.read.load().catch(failed);
    if (kind === 'list') loadLists().catch(failed);
  });

  // MEDIA-19: after the titles, and again when they change: a new episode may be another codec
  $effect(() => {
    if (data && kind !== 'movie') loadShowCodecs().catch(() => {}); // the posters just go without
    if (data) loadSpoken().catch(() => {}); // MEDIA-64
  });

  // MEDIA-29: in the address too, so a reload, Back and a link keep them
  const saved = untrack(() => readFilter(new URLSearchParams(location.search)) ?? filters[grid]);
  let genre = $state(saved?.genre ?? '');
  let seen = $state(saved?.seen ?? '');
  let picture = $state(saved?.picture ?? ''); // MEDIA-21
  let codec = $state(saved?.codec ?? '');
  let length = $state(saved?.length ?? ''); // MEDIA-45
  let decade = $state(saved?.decade ?? ''); // MEDIA-56
  let rating = $state(saved?.rating ?? '');
  let sound = $state(saved?.sound ?? ''); // MEDIA-64
  let subtitles = $state(saved?.subtitles ?? '');
  const filter = $derived({ genre, seen, picture, codec, length, decade, rating, sound, subtitles });
  $effect(() => {
    filters[grid] = filter;
    const url = new URL(location.href);
    writeFilter(url.searchParams, filters[grid]);
    if (url.href !== location.href) history.replaceState(history.state, '', url);
  });
  const filtering = $derived(Object.values(filter).filter(Boolean).length);
  const clearFilters = () => { genre = picture = codec = seen = length = decade = rating = sound = subtitles = ''; };
  let unfolded = $state(false);
  const sortKey = `rn-huntarr.media-${grid}.sort`;
  const savedSort = localStorage.getItem(sortKey) ?? '';
  let sort = $state(savedSort in sorts ? savedSort : '');
  $effect(() => localStorage.setItem(sortKey, sort));

  const places = $derived(new Map((named?.items ?? []).map((i, n) => [`${i.instance_id}/${i.item_id}`, n]))); // in its order
  const place = (t: MediaTitle) => places.get(`${t.instance_id}/${t.id}`) ?? -1;
  const all = $derived((data?.titles ?? []).filter((t) => (list ? place(t) >= 0 : kind === 'list' ? t.listed : t.kind === kind && t.here)));
  const genres = $derived([...new Set(all.flatMap((t) => t.genres))].sort());
  // MEDIA-21: only what some title has, so nothing until the shows' files are known
  const uhds = $derived(pictures.filter((p) => all.some((t) => filesOf(t)?.uhd?.includes(p))));
  const codecs = $derived([...new Set(all.flatMap((t) => filesOf(t)?.codecs ?? []))].sort());
  const decades = $derived([...new Set(all.map(decadeOf).filter((d) => d || d === decade))].sort().reverse());
  const rated = $derived(ratings.filter((r) => r === rating || all.some((t) => isRated(t, r))));
  const long = $derived(Object.keys(lengths).filter((l) => l === length || all.some((t) => isLength(t, l))));
  const sounds = $derived(byName(all.flatMap((t) => spokenOf(t)?.audio ?? [])));
  const subbed = $derived(byName(all.flatMap((t) => spokenOf(t)?.subtitles ?? [])));
  const kept = $derived(all.filter((t) => keep(t, filter, filesOf(t), spokenOf(t))));
  const shown = $derived(kind === 'list' && !sort ? [...kept].sort((a, b) => (list ? place(a) - place(b) : a.place - b.place || Date.parse(b.listed ?? '') - Date.parse(a.listed ?? ''))) : sorted(kept, sort));
  const lettered = $derived(kind === 'list' ? sort === 'title' : !sort);
  // MEDIA-28
  const playable = $derived(shown.filter((t) => t.here));
  const fits = $derived(playable.filter((t) => !t.hidden)); // MEDIA-97
  const lucky = $derived(fits.length ? fits : playable);
  const minutes = $derived(toWatch(shown)); // MEDIA-98
  function surprise() {
    const t = lucky[Math.floor(Math.random() * lucky.length)];
    navigate(`/media/${t.kind}/${t.instance_id}/${t.id}`);
  }
  const picker = new Picker<string>(); // MEDIA-30
  // MEDIA-68: a list plays from its first title that isn't watched, and can have an order of its own
  const ordered = $derived(list ? !!named?.ordered : all.some((t) => t.place > 0));
  let ordering = $state(false);
  let starting = $state(false);
  async function playList() {
    starting = true;
    try {
      const next = await nextOnList(list);
      if (next) navigate(`/watch/${next.app}/${next.instance_id}/${next.item_id}?list=${list}`);
      else toast('Nothing on this list is left to watch.', false);
    } catch (e) {
      toast(message(e), false);
    } finally {
      starting = false;
    }
  }
  const inOrder = $derived([...all].sort((a, b) => (list ? place(a) - place(b) : a.place - b.place || Date.parse(b.listed ?? '') - Date.parse(a.listed ?? ''))));

  let act = $state<'new' | 'change' | 'delete' | null>(null);
  let name = $state('');
  let share = $state(shareOf());
  let fills = $state(false); // MEDIA-94
  let rules = $state(newListRules());
  let mix = $state<Mix>('');
  let busy = $state(false);
  const start = (what: 'new' | 'change' | 'delete') => ([mix, fills, rules, act, name, share] = [what === 'new' ? '' : named!.mix, what !== 'new' && !!named!.rules, (what !== 'new' && named!.rules && { ...named!.rules }) || newListRules(), what, what === 'new' ? '' : named!.name, what === 'new' ? shareOf() : shareOf(named!.shared, named!.shared_with)]);
  async function submit(e: SubmitEvent) {
    e.preventDefault();
    busy = true;
    try {
      const made = act === 'new' ? await post<{ id: number }>('/api/media/lists', { name, mix, ...shareBody(share), ...(fills && { rules }) }) : null;
      if (act === 'change') await put(`/api/media/lists/${list}`, { name, mix, ...shareBody(share), ...(fills && { rules }) });
      if (act === 'delete') {
        const [path, was] = [`/api/media/lists/${list}`, named!.name];
        await api('DELETE', path);
        toast(`Deleted ${was}.`, true, { label: 'Undo', run: () => post(`${path}/restore`).then(loadLists).catch((e) => toast(message(e), false)) }); // MEDIA-85
      }
      const to = made ? `/media/list/${made.id}` : act === 'delete' ? '/media/list' : '';
      act = null;
      await loadLists();
      if (to) navigate(to);
    } catch (err) {
      toast(message(err), false);
    } finally {
      busy = false;
    }
  }
  let items = $state<HTMLElement>();
</script>

{#snippet choose(label: string, any: string, options: string[], value: string, set: (v: string) => void, named = (o: string) => o)}
  <select aria-label={label} disabled={!options.length && !value} bind:value={() => value, set}>
    <option value="">{any}</option>
    {#each options as o (o)}<option value={o}>{named(o)}</option>{/each}
    {#if value && !options.includes(value)}<option {value}>{named(value)}</option>{/if}
  </select>
{/snippet}

<MediaHeader>
  <div class="page-head">
    <!-- beside the heading, which is also the browser tab's title -->
    <div class="title"><h1>{heading}</h1>{#if data}<span class="muted"><Count n={shown.length} />{#if kind === 'list' && minutes}{' '}· {takes(minutes)} to watch{/if}</span>{/if}{#if kind === 'show'}<IconButton labelled sameTab icon={icons.follow} href="/media/following" label="The shows you follow" text="Following" />{/if}</div>
    <div class="tools">
      {#if all.length}
        <!-- MEDIA-50: only on a phone; elsewhere they always show -->
        <button type="button" class="fold" class:on={filtering > 0} aria-expanded={unfolded} aria-controls="media-filters" onclick={() => (unfolded = !unfolded)}>Filters{filtering ? ` (${filtering})` : ''}</button>
        <div id="media-filters" class="filters" class:unfolded>
        {@render choose('Genre', 'All genres', genres, genre, (v) => (genre = v))}
        {@render choose('Picture', 'Any picture', uhds, picture, (v) => (picture = v))}
        {@render choose('Codec', 'All codecs', codecs, codec, (v) => (codec = v))}
        {@render choose('Sound', 'Any sound', sounds, sound, (v) => (sound = v), languageName)}
        {@render choose('Subtitles', 'Any subtitles', subbed, subtitles, (v) => (subtitles = v), languageName)}
        <select aria-label={`Sort ${noun}`} bind:value={sort}>
          <option value="">{kind === 'list' ? (named?.rules ? 'By its rules' : ordered ? 'Own order' : 'Newest on the list') : 'A–Z'}</option>
          {#each Object.entries(sorts).filter(([k]) => kind === 'list' || k !== 'title') as [k, [label]] (k)}<option value={k}>{label}</option>{/each}
        </select>
        <select aria-label={kind === 'movie' ? 'Length' : 'Length, of a show an episode\'s'} disabled={!long.length} bind:value={length}>
          <option value="">Any length</option>
          {#each long as l (l)}<option value={l}>{lengths[l][0]}</option>{/each}
        </select>
        <select aria-label="Decade" disabled={!decades.length} bind:value={decade}>
          <option value="">Any year</option>
          {#each decade && !decades.includes(decade) ? [...decades, decade] : decades as d (d)}<option value={d}>{d}s</option>{/each}
        </select>
        <select aria-label="Rating" disabled={!rated.length} bind:value={rating}>
          <option value="">Any rating</option>
          {#each rated as r (r)}<option value={r}>★ {r} or higher</option>{/each}
        </select>
        <select aria-label="Watched or not" bind:value={seen}>
          <option value="">Watched or not</option>
          {#each Object.entries(seens) as [k, [label]] (k)}<option value={k}>{label}</option>{/each}
        </select>
        </div>
        {#if filtering}<button type="button" class="link" onclick={clearFilters}>Clear the filters</button>{/if}<!-- MEDIA-107 -->
        {#if kind === 'list'}
          <IconButton labelled tone="primary" icon={icons.play} text="Play" label={named?.mix ? `Play ${heading} like a channel` : `Play ${heading}: starts with the first title you haven't watched, and goes on with the next`} busy={starting} disabled={!all.some((t) => t.here)} onclick={playList} />
          {#if all.length > 1 && !named?.rules}<button type="button" onclick={() => (ordering = true)}>Order…</button>{/if}
        {/if}
        <IconButton labelled icon={icons.dice} text="Surprise me" label={`Surprise me: open one of these ${noun} at random`} disabled={!playable.length} onclick={surprise} />
        {#if kind !== 'list'}<IconButton labelled sameTab icon={icons.pickTogether} href={`/media/pick?kind=${kind}`} text="Pick together" label={`Pick one of the ${noun} with others, each on their own device`} />{/if}<!-- MEDIA-77 -->
        <button type="button" aria-pressed={picker.on} onclick={() => picker.toggle()}>{picker.on ? 'Done' : 'Select'}</button>
      {/if}
      <IconButton icon={icons.refresh} label="Reload from Sonarr and Radarr" busy={titles.read.reloading} onclick={() => titles.read.load(true).catch(failed)} />
    </div>
  </div>
  {#if kind === 'list' && lists.list}
    <nav class="lists" aria-label="Lists">
      <a href="/media/list" aria-current={list ? undefined : 'page'}>My List</a>
      {#each lists.list as l (l.id)}<a href={`/media/list/${l.id}`} aria-current={l.id === list ? 'page' : undefined}>{l.name}<Whose of={l} /></a>{/each}
      <button type="button" class="link" onclick={() => start('new')}>New list</button>
      {#if named && !named.owner}<button type="button" class="link" onclick={() => start('change')}>Change</button> <button type="button" class="link danger" onclick={() => start('delete')}>Delete</button>{/if}
    </nav>
  {/if}
  {#if named?.rules}<p class="muted small">Fills itself: {listRulesText(named.rules)}</p>{/if}
  {#if named?.mix}<p class="muted small">Plays like a channel: {named.mix === 'order' ? 'mixed, each show in its own order' : 'mixed, any episode'}.</p>{/if}
  <MediaUnreachable list={data?.unreachable} />

  {#if error}
    <LoadError text={error} />
  {:else if !data || (list && !lists.list)}
    <div class="skeleton" role="status" aria-label="Loading"></div>
  {:else if list && !named}
    <p class="muted">This list is gone, or isn't shared any more.</p>
  {:else if list && named?.rules && !all.length}
    <p class="muted">Nothing fits its rules now.</p>
  {:else if list && !all.length}
    <p class="muted">Nothing here yet. Press Lists on a movie's or show's page to add it, or Select under <a href="/media/movies">Movies</a> or <a href="/media/shows">Shows</a> to add several.</p>
  {:else if !all.length && kind === 'list'}
    <p class="muted">Nothing here yet. Press My List on a movie's or show's page to keep it here for later, or Select under <a href="/media/movies">Movies</a> or <a href="/media/shows">Shows</a> to add several.</p>
  {:else if !all.length}
    {#if !data.unreachable.length}<p class="muted">No {noun} to play yet. They show here once {kind === 'movie' ? 'Radarr' : 'Sonarr'} has downloaded one.</p>{/if}
  {:else if !shown.length}
    <p class="muted">No {noun} match. <button type="button" class="link" onclick={clearFilters}>Clear the filters</button></p>
  {:else}
    <MediaBulk {picker} {shown} list={named} mine={kind === 'list' && !list} />
    <Scrubber names={lettered ? shown.map((t) => t.title) : []} {items} label={`Jump to ${noun} by letter`}>
      <MediaTiles titles={shown} kinds={kind === 'list'} bind:items {picker} />
    </Scrubber>
  {/if}
</MediaHeader>

<OrderList bind:open={ordering} {list} titles={inOrder} onsaved={async () => { await (list ? loadLists() : titles.read.load()); sort = ''; }} />

<Modal bind:open={() => act !== null, (v) => { if (!v) act = null; }} title={{ new: 'New list', change: 'Change list', delete: 'Delete list' }[act ?? 'new']}>
  <form onsubmit={submit}>
    {#if act === 'delete'}
      <p>Delete the list <strong>{name}</strong>{share.to === 'me' ? '' : ', also for those it is shared with'}? The movies and shows on it stay in the library.</p>
    {:else}
      <label>Name <input bind:value={name} maxlength="60" required placeholder="Film night" /></label>
      {#if act === 'new'}<label class="check"><input type="checkbox" bind:checked={fills} /> Fill it by itself, by rules</label>{/if}
      {#if fills}<ListRulesFields bind:rules />{/if}
      <label>When it plays <select bind:value={mix}>
        <option value="">One after the other, each show to its end</option>
        <option value="order">Like a channel: mixed, each show in its own order</option>
        <option value="random">Like a channel: mixed, any episode</option>
      </select></label>
      {#if mix}<p class="muted small">After every episode something else from the list plays. {mix === 'order' ? 'Each show goes on where you are in it.' : 'Watched ones come by too.'}</p>{/if}
      <ShareWith bind:share can={fills ? 'see it and play it' : 'add to it and take from it'} />
    {/if}
    <div class="actions"><button type="button" onclick={() => (act = null)}>Cancel</button> <button class={act === 'delete' ? 'danger' : 'primary'} disabled={busy || !name.trim() || !shareReady(share)}>{act === 'delete' ? 'Delete' : act === 'new' ? 'Make' : 'Save'}</button></div>
  </form>
</Modal>

<style>
  .lists { display: flex; flex-wrap: wrap; align-items: center; gap: 0.5rem; margin-bottom: 1rem; }
  .lists a { padding: 0.25rem 0.8rem; border: 1px solid var(--border); border-radius: 999px; color: var(--muted); text-decoration: none; overflow-wrap: anywhere; }
  .lists a[aria-current] { border-color: var(--accent); color: var(--text); }
  .lists .link { margin-left: 0.5rem; }
  @media (max-width: 768px) { .lists a { min-height: 44px; display: flex; align-items: center; gap: 0.3rem; } }
  .fold { display: none; }
  .filters { display: contents; }
  @media (max-width: 600px) {
    .tools { column-gap: 0.5rem; }
    .fold { display: inline-flex; }
    .fold.on { border-color: var(--accent); }
    .filters { order: 1; flex-basis: 100%; display: none; grid-template-columns: repeat(2, minmax(0, 1fr)); gap: 0.5rem; }
    .filters.unfolded { display: grid; }
  }
  .title { display: flex; align-items: baseline; gap: 0.5rem; }
</style>
