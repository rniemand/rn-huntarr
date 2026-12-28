<script lang="ts">
  import { onDestroy } from 'svelte';
  import { api, get, message, put } from '../../lib/api';
  import { BatchSearch } from '../../lib/batchSearch.svelte';
  import { formatCount } from '../../lib/count';
  import type { Followed } from '../../lib/following';
  import * as icons from '../../lib/icons';
  import { keyOf, type MediaTitle } from '../../lib/media';
  import { pickPage } from '../../lib/pick';
  import { isOn, lists, loadLists, type NamedList } from '../../lib/lists.svelte';
  import type { Picker } from '../../lib/pick.svelte';
  import { titles } from '../../lib/titles.svelte';
  import { pushOn, pushState } from '../../lib/push';
  import { toast } from '../../lib/toast.svelte';
  import { loadProgress, restorePlace, restorePlaces, type Progress } from '../../lib/watch';
  import Count from '../Count.svelte';
  import IconButton from '../IconButton.svelte';
  import Modal from '../Modal.svelte';
  import Whose from '../Whose.svelte';
  import NewList from './NewList.svelte';
  import TitleMenu from './TitleMenu.svelte';

  // MEDIA-30: the bar shown while selecting in My Media: marks the ticked titles, or puts them on My List or another one, together. list: the one shown; mine: that is My List.
  let { picker, shown, list: here, mine = false }: { picker: Picker<string>; shown: MediaTitle[]; list?: NamedList; mine?: boolean } = $props(); // shown: only these count as ticked

  const picked = $derived(shown.filter((t) => picker.ids.has(keyOf(t))));
  const count = (n: number) => `${formatCount(n)} title${n === 1 ? '' : 's'}`;
  const batch = new BatchSearch();
  onDestroy(batch.stop);
  let height = $state(0);
  $effect(() => { // so a jump by letter stops below the bar (Scrubber)
    document.documentElement.style.setProperty('--bulk-height', `${picker.on ? height : 0}px`);
    return () => document.documentElement.style.removeProperty('--bulk-height');
  });

  const reread = () => titles.read.load().catch((e) => toast(message(e), false));
  /** Undo, one title after another; says so when one can't be put back. */
  const back = (one: (t: MediaTitle) => Promise<unknown>) => async (rows: MediaTitle[]) => {
    try {
      for (const t of rows) await one(t);
    } catch (e) {
      toast(message(e), false);
    }
    await reread();
  };

  async function list(on: boolean) {
    const set = (t: MediaTitle, to: boolean) => api(to ? 'PUT' : 'DELETE', `/api/media/${t.instance_id}/list/${t.id}`);
    await batch.run(picked.filter((t) => !!t.listed !== on), (t) => set(t, on), count, on ? 'added to My List' : 'taken off My List', back((t) => set(t, !on)));
    await reread();
  }

  // MEDIA-47: the lists with a name, but for those that fill themselves
  let choosing = $state(false);
  const rereadLists = () => loadLists().catch((e) => toast(message(e), false));
  async function onList(l: NamedList, on: boolean) {
    choosing = false;
    const was = l.items;
    const set = (t: MediaTitle, to: boolean) => api(to ? 'PUT' : 'DELETE', `/api/media/${t.instance_id}/lists/${l.id}/${t.id}`);
    const rows = picked.filter((t) => isOn(l, t.instance_id, t.id) !== on);
    if (!rows.length) return toast(`${picked.length === 1 ? 'It is' : 'They are all'} on ${l.name} already.`);
    await batch.run(rows, (t) => set(t, on), count, `${on ? 'put on' : 'taken off'} ${l.name}`, async (done) => {
      try {
        for (const t of [...done].reverse()) await set(t, !on);
        if (!on && l.ordered) await put(`/api/media/lists/${l.id}/order`, { items: was }); // each in its place again
      } catch (e) {
        toast(message(e), false);
      }
      await rereadLists();
    });
    await rereadLists();
  }

  // MEDIA-112: a message when one has a new episode; a movie here has nothing more to wait for
  const followable = $derived(picked.filter((t) => t.kind === 'show'));
  async function follow() {
    const rows = followable;
    // the browser only asks on a click, so before anything that takes a while
    if ((await pushState().catch(() => 'none')) === 'off') await pushOn().catch(() => {});
    const set = (t: MediaTitle, to: boolean) => api(to ? 'PUT' : 'DELETE', `/api/media/${t.instance_id}/follow/${t.id}`);
    let had: Set<string>;
    try {
      had = new Set((await get<{ shows: Followed[] }>('/api/media/following')).shows.map((s) => `${s.instance_id}/${s.id}`));
    } catch (e) {
      return void toast(message(e), false);
    }
    const fresh = rows.filter((t) => !had.has(`${t.instance_id}/${t.id}`));
    if (!fresh.length) return toast(`You follow ${rows.length === 1 ? 'it' : 'them all'} already.`);
    await batch.run(fresh, (t) => set(t, true), (n) => `${formatCount(n)} show${n === 1 ? '' : 's'}`, 'followed', async (done) => {
      try {
        for (const t of done) await set(t, false);
      } catch (e) {
        toast(message(e), false);
      }
    });
  }

  let asking = $state<boolean | null>(null); // what to mark as; asked about shows, as on a show's page (MEDIA-13)
  const shows = $derived(picked.filter((t) => t.kind === 'show').length);
  async function mark(watched: boolean) {
    asking = null;
    const rows = picked;
    type Row = Progress & { series_id: number };
    const places: Record<string, Row[]> = {}; // as they were, for Undo
    try {
      for (const id of new Set(rows.map((t) => t.instance_id))) places[id] = await get<Row[]>(`/api/instances/${id}/watch`);
    } catch (e) {
      return void toast(message(e), false);
    }
    const of = (t: MediaTitle) => (t.kind === 'movie' ? { movie_id: t.id } : { series_id: t.id });
    await batch.run(rows, (t) => put(`/api/media/${t.instance_id}/watched`, { ...of(t), watched }), count, `marked as ${watched ? 'watched' : 'not watched'}`, back(async (t) => {
      const was = places[t.instance_id];
      if (t.kind === 'movie') return restorePlace(t.instance_id, { movie_id: t.id }, was.find((p) => !p.series_id && p.item_id === t.id));
      const old = new Map(was.filter((p) => p.series_id === t.id).map((p) => [p.item_id, p]));
      const now = await loadProgress(t.instance_id, String(t.id)); // every episode the marking touched has a place now
      const ids = new Set([...old.keys(), ...Object.keys(now).map(Number)]);
      return restorePlaces(t.instance_id, { series_id: t.id }, [...ids].map((id) => [id, old.get(id)]));
    }));
    await reread();
  }
  const taking = $derived(mine || (!!here && !here.rules)); // on a list, taking off comes first
  const ask = (watched: boolean) => (shows ? (asking = watched) : void mark(watched));
</script>

{#snippet onOne()}<IconButton labelled icon={icons.playlist} text="Put on a list…" label="Put the selected titles on a list with a name" disabled={!picked.length} onclick={() => { choosing = true; void rereadLists(); }} />{/snippet}
{#snippet offMine()}<IconButton labelled icon={icons.clear} text="Off My List" label="Take the selected titles off My List" disabled={!picked.some((t) => t.listed)} onclick={() => list(false)} />{/snippet}

{#if picker.on}
  <div class="bulk edit" bind:offsetHeight={height} role="toolbar" aria-label="Selected titles">
    {#if batch.progress}
      <span class="spinner" aria-hidden="true"></span>
      <strong class="small" role="status">Changing <Count n={batch.progress.at} /> of <Count n={batch.progress.of} />…</strong>
      <button type="button" class="small" onclick={batch.stop}>Stop after this one</button>
    {:else}
      <strong class="small" role="status"><Count n={picked.length} /> selected</strong>
      <button type="button" class="link small" disabled={!shown.length} onclick={() => (picker.ids = pickPage(picker.ids, shown.map(keyOf)))}>{shown.length > 0 && picked.length === shown.length ? 'Select none' : 'Select all'}</button>
      <button type="button" class="link small" onclick={() => picker.toggle()}>Done</button>
      <span class="row"></span>
      <IconButton labelled icon={icons.markWatched} text="Watched" label="Mark the selected titles as watched" disabled={!picked.length} onclick={() => ask(true)} />
      {#if taking}{#if here}<IconButton labelled icon={icons.clear} text="Off this list" label={`Take the selected titles off ${here.name}`} disabled={!picked.length} onclick={() => onList(here, false)} />{:else}{@render offMine()}{/if}
      {:else}{@render onOne()}{/if}
      <TitleMenu title="the selected titles">
        {#if taking}{@render onOne()}{/if}
        <IconButton labelled icon={icons.playlistAdd} text="Add to My List" label="Add the selected titles to My List" disabled={!picked.some((t) => !t.listed)} onclick={() => list(true)} />
        {#if !mine}{@render offMine()}{/if}
        <IconButton labelled icon={icons.follow} text="Follow" label="Get a message when a selected show has a new episode" disabled={!followable.length} onclick={follow} />
        <IconButton labelled icon={icons.reset} text="Not watched" label="Mark the selected titles as not watched" disabled={!picked.length} onclick={() => ask(false)} />
      </TitleMenu>
    {/if}
  </div>
{/if}

<Modal bind:open={choosing} title={`Put ${count(picked.length)} on a list`}>
  {#if !lists.list}<p role="status"><span class="spinner"></span> Loading…</p>
  {:else}
    <div class="lists">
      {#each lists.list.filter((l) => !l.rules && l.id !== here?.id) as l (l.id)}<button type="button" onclick={() => onList(l, true)}>{l.name}<Whose of={l} /></button>
      {:else}<p class="muted">{here ? 'There is no other list.' : 'No lists yet.'} Make one here.</p>{/each}
    </div>
    <NewList busy={!!batch.progress} closing="Cancel" close={() => (choosing = false)} add={(l) => onList(l, true)} />
  {/if}
</Modal>

<Modal bind:open={() => asking !== null, (v) => { if (!v) asking = null; }} title={`Mark as ${asking ? 'watched' : 'not watched'}`}>
  <p>Mark {count(picked.length)} as {asking ? 'watched' : 'not watched'}? For {shows === 1 ? 'the show' : `the ${formatCount(shows)} shows`} that is every {asking ? 'downloaded ' : ''}episode. Where you were in each is forgotten.</p>
  <div class="actions">
    <button type="button" onclick={() => (asking = null)}>Cancel</button>
    <button type="button" class="primary" onclick={() => mark(asking!)}>{asking ? 'Mark as watched' : 'Mark as not watched'}</button>
  </div>
</Modal>

<style>
  /* as BulkEdit's: in view while the posters scroll */
  .row { flex-basis: 100%; height: 0; } /* on a phone what to do is a line of its own */
  @media (min-width: 601px) { .row { display: none; } }
  @media (max-width: 600px) { .bulk { column-gap: 0.4rem; } .bulk > :global(.icon-btn.labelled) { padding-inline: 0.55rem; } }
  .edit { position: sticky; top: calc(var(--topbar-height, 0px) + var(--player-height, 0px) + 0.25rem); z-index: 6; margin-bottom: 1rem; }
</style>
