<script module lang="ts">
  import type { CleanupTab } from '../lib/cleanup';

  // Kept while the app is open, so coming back from a title finds the list as it was.
  let filter = $state('');
  let tab = $state<CleanupTab>('watched');
  let sort = $state<'title' | 'since' | 'size'>('size');
  let desc = $state(true);
  let page = $state(1);
</script>

<script lang="ts">
  import { onDestroy } from 'svelte';
  import { api, put, message } from '../lib/api';
  import { BatchSearch } from '../lib/batchSearch.svelte';
  import { Cached } from '../lib/cache.svelte';
  import { keyOf, oldEnough, tabOf, type CleanupTitle, type CleanupTitles } from '../lib/cleanup';
  import * as icons from '../lib/icons';
  import { date, matches } from '../lib/library';
  import { onDay } from '../lib/media';
  import CleanupRule from '../components/CleanupRule.svelte';
  import { session } from '../lib/session.svelte';
  import { byTitle } from '../lib/titleSort';
  import { pickPage, pickRows } from '../lib/pick';
  import { bytes } from '../lib/sabnzbd';
  import { fullIn, health, loadHealth } from '../lib/health.svelte';
  import { toast } from '../lib/toast.svelte';
  import IconButton from '../components/IconButton.svelte';
  import LoadError from '../components/LoadError.svelte';
  import MediaUnreachable from '../components/media/MediaUnreachable.svelte';
  import Modal from '../components/Modal.svelte';
  import Pager from '../components/Pager.svelte';
  import Tabs from '../components/Tabs.svelte';
  import Count from '../components/Count.svelte';
  import { formatCount } from '../lib/count';

  // CLEAN-01..06: movies and shows to delete when space is short.
  if (!health.list.length) loadHealth().catch(() => {}); // the disks are an extra
  const disks = $derived([...new Map(health.list.filter((h) => h.app === 'sonarr' || h.app === 'radarr').flatMap((h) => h.disks).map((d) => [d.path, d])).values()]);
  const tabs = [['watched', 'Watched'], ['started', 'Stopped partway'], ['unplayed', 'Never played'], ['leaving', 'Leaving soon'], ['kept', 'Kept']] as const;
  const about: Record<CleanupTab, string> = {
    watched: 'Everyone who started these finished them.',
    started: 'Someone began these and hasn\'t finished them.',
    unplayed: 'Nobody has played these in RnHuntarr, or in Plex with an account that is synced. It can\'t see other players.',
    leaving: 'Each is deleted with its files on its day, unless somebody presses Keep, puts it on a list or plays it first. Everyone sees them on My Media\'s Home.',
    kept: 'You or someone else chose to keep these, so they aren\'t suggested.',
  };
  const ages = [[0, 'Any age'], [1, '1 month'], [3, '3 months'], [6, '6 months'], [12, '1 year']] as const;
  const pageSize = 50;

  let data = $state.raw<CleanupTitles | null>(null);
  let error = $state('');
  const read = new Cached<CleanupTitles>(() => '/api/cleanup', (d) => (data = d));
  const failed = (e: unknown) => (data ? toast(message(e), false) : (error = message(e)));
  function load(refresh = false) {
    error = '';
    return read.load(refresh).catch(failed);
  }
  $effect(() => { load(); });

  const kindKey = 'rn-huntarr.cleanup.kind';
  let kind = $state(['movie', 'show'].find((k) => k === localStorage.getItem(kindKey)) ?? '');
  const ageKey = 'rn-huntarr.cleanup.months';
  let months = $state(ages.find(([m]) => String(m) === localStorage.getItem(ageKey))?.[0] ?? 1);
  function clearFilters() {
    [filter, kind, months] = ['', '', 0];
    localStorage.setItem(kindKey, kind);
    localStorage.setItem(ageKey, String(months));
  }

  const all = $derived((data?.titles ?? []).filter((t) => (!kind || t.kind === kind) && (!!t.leaves_on || oldEnough(t.since, months)) && matches(`${t.title} ${t.year}`, filter)));
  const counts = $derived(Object.fromEntries(tabs.map(([id]) => [id, all.filter((t) => tabOf(t) === id).length])));
  const orders = {
    title: (a: CleanupTitle, b: CleanupTitle) => byTitle(a.title, b.title),
    since: (a: CleanupTitle, b: CleanupTitle) => (a.since ? Date.parse(a.since) : 0) - (b.since ? Date.parse(b.since) : 0),
    size: (a: CleanupTitle, b: CleanupTitle) => a.size - b.size,
  };
  const shown = $derived(all.filter((t) => tabOf(t) === tab).sort((a, b) => (desc ? -1 : 1) * orders[sort](a, b) || byTitle(a.title, b.title)));
  const pages = $derived(Math.max(1, Math.ceil(shown.length / pageSize)));
  const paged = $derived(shown.slice((Math.min(page, pages) - 1) * pageSize, Math.min(page, pages) * pageSize));
  const sum = (list: CleanupTitle[]) => bytes(list.reduce((n, t) => n + t.size, 0));
  const titles = (n: number) => `${formatCount(n)} title${n === 1 ? '' : 's'}`;
  const view = () => [tab, kind, filter, months].join('\n');
  let last = view();
  $effect(() => {
    if (view() !== last) page = 1; // not when the page opens again
    last = view();
  });

  function sortBy(column: typeof sort) {
    desc = sort === column ? !desc : column === 'size';
    sort = column;
    page = 1;
  }
  const sinceText = $derived(tab === 'unplayed' ? 'Added' : tab === 'kept' || tab === 'leaving' ? 'Last played or added' : 'Last played');
  const ariaSort = (column: string) => (sort !== column ? 'none' : desc ? 'descending' : 'ascending');

  // Only what the tab and filters show counts as ticked, so nothing out of sight is deleted.
  let picked = $state(new Set<string>());
  let lastPick: string | null = null;
  const pickedRows = $derived(shown.filter((t) => picked.has(keyOf(t))));
  function pick(key: string, e: MouseEvent) {
    [picked, lastPick] = [pickRows(picked, shown.map(keyOf), key, lastPick, e.shiftKey), key];
  }

  let keeping = $state('');
  /** One title, or the ticked ones (CLEAN-07); it stops at one that fails. */
  async function keep(rows: CleanupTitle[], on: boolean) {
    const done: CleanupTitle[] = [];
    try {
      for (const t of rows) {
        const key = keeping = keyOf(t);
        const url = `/api/cleanup/${key}/keep`;
        await (on ? put(url) : api('DELETE', url));
        data = data && { ...data, titles: data.titles.map((x) => (keyOf(x) === key ? { ...x, kept: on, leaves_on: null, kept_by: on ? session.username : null } : x)) };
        picked = new Set([...picked].filter((k) => k !== key));
        done.push(t);
      }
    } catch (e) {
      toast(message(e), false);
    } finally {
      keeping = '';
    }
    const what = done.length === 1 ? done[0].title : titles(done.length);
    if (done.length) toast(on ? `${what} won't be suggested again.` : `${what} can be suggested again.`, true, on ? { label: 'Undo', run: () => keep(done, false) } : undefined);
  }

  // CLEAN-08: a day on which they go, instead of now
  let dating = $state.raw<CleanupTitle[] | null>(null);
  let days = $state(14);
  async function leave(rows: CleanupTitle[], on: boolean) {
    dating = null;
    const [leaves, done, whole] = [new Date(Date.now() + days * 86_400_000).toISOString(), [] as CleanupTitle[], days];
    try {
      for (const t of rows) {
        const key = keeping = keyOf(t);
        const url = `/api/cleanup/${key}/leaving`;
        await (on ? put(url, { days: whole }) : api('DELETE', url));
        data = data && { ...data, titles: data.titles.map((x) => (keyOf(x) === key ? { ...x, leaves_on: on ? leaves : null, kept: !on && x.auto, kept_by: !on && x.auto ? session.username : null, auto: false } : x)) };
        picked = new Set([...picked].filter((k) => k !== key));
        done.push(t);
      }
    } catch (e) {
      toast(message(e), false);
    } finally {
      keeping = '';
    }
    const what = done.length === 1 ? done[0].title : titles(done.length);
    if (done.length) toast(on ? `${what} will be deleted on ${date(leaves)} unless somebody keeps ${done.length === 1 ? 'it' : 'them'}.` : `${what} won't be deleted on a day any more.`, true,
      on ? { label: 'Undo', run: () => leave(done, false) } : undefined);
  }

  let deleting = $state.raw<CleanupTitle[] | null>(null);
  const batch = new BatchSearch();
  onDestroy(batch.stop); // leaving the page
  async function confirmDelete(e: SubmitEvent) {
    e.preventDefault();
    const rows = deleting ?? [];
    deleting = null;
    await batch.run(rows, async (t) => {
      await api('DELETE', `/api/instances/${t.instance_id}/${t.kind === 'movie' ? 'movies' : 'series'}/${t.id}`);
      if (data) data = { ...data, titles: data.titles.filter((x) => keyOf(x) !== keyOf(t)) };
      picked = new Set([...picked].filter((k) => k !== keyOf(t)));
    }, titles, 'deleted');
    await load();
  }
  let ruling = $state(false); // CLEAN-12
  const open = (t: CleanupTitle) => `/${t.kind === 'movie' ? 'radarr' : 'sonarr'}/${t.instance_id}/${t.id}`;
</script>

<div class="section-head">
  <h1>Clean up</h1>
  <button type="button" onclick={() => (ruling = true)}>Clean up by itself…</button>
  <IconButton icon={icons.refresh} label="Reload from Sonarr and Radarr" busy={read.reloading} onclick={() => load(true)} />
</div>
<p class="muted">Movies and shows you may not need any more. Nothing is deleted until you say so: now, on a day you set, or by a rule you turn on. Favourites and anything on someone's list aren't suggested.</p>
{#if disks.length}
  <!-- DISK-03 -->
  <ul class="disks small" aria-label="Free disk space">
    {#each disks as d (d.path)}<li><span class="muted">{d.path}</span> {bytes(d.free)} free{d.low ? ' (low)' : ''}{d.full_in_days !== null ? `, ${fullIn(d.full_in_days)}` : ''}</li>{/each}
  </ul>
{/if}

{#if error}
  <LoadError text={error} />
{:else if !data}
  <div class="skeleton" role="status" aria-label="Loading"></div>
{:else}
  <MediaUnreachable list={data.unreachable} />
  {#if data.unchecked}
    <p class="warning small" role="status">{data.unchecked === 1 ? "1 show isn't here, because its" : `${formatCount(data.unchecked)} shows aren't here, because their`} episodes couldn't be read from Sonarr. Reload to try again.</p>
  {/if}
  <Tabs {tabs} bind:active={tab} label="Why they are suggested" {counts} />
  <div role="tabpanel" id={`panel-${tab}`} aria-labelledby={`tab-${tab}`}>
    <p class="muted small">{about[tab]}</p>
    <div class="filters">
      <input type="search" placeholder="Filter by title…" aria-label="Filter by title" bind:value={filter} />
      <select aria-label="Movies or shows" bind:value={kind} onchange={() => localStorage.setItem(kindKey, kind)}>
        <option value="">Movies and shows</option>
        <option value="movie">Movies</option>
        <option value="show">Shows</option>
      </select>
      <label class="inline small">Older than
        <select bind:value={months} disabled={tab === 'leaving'} onchange={() => localStorage.setItem(ageKey, String(months))}>
          {#each ages as [m, text] (m)}<option value={m}>{text}</option>{/each}
        </select>
      </label>
      <span class="muted small" role="status">{titles(shown.length)}{shown.length ? ` · ${sum(shown)}` : ''}</span>
    </div>
    {#if pickedRows.length || batch.progress}
      <div class="bulk" role="toolbar" aria-label="Selected titles">
        {#if batch.progress}
          <span class="spinner" aria-hidden="true"></span>
          <strong class="small" role="status">Deleting <Count n={batch.progress.at} /> of <Count n={batch.progress.of} />…</strong>
          <button type="button" class="small" onclick={batch.stop}>Stop after this one</button>
        {:else}
          <strong class="small"><Count n={pickedRows.length} /> selected · {sum(pickedRows)}</strong>
          <IconButton labelled icon={tab === 'kept' ? icons.restore : icons.keep} text={tab === 'kept' ? 'Suggest again' : 'Keep'} busy={!!keeping}
            label={tab === 'kept' ? 'Suggest the selected titles again' : "Keep the selected titles: don't suggest them again"} onclick={() => keep(pickedRows, tab !== 'kept')} />
          {#if tab === 'leaving'}<IconButton labelled icon={icons.clear} text="Don't delete" busy={!!keeping} label="Take the day off the selected titles: they aren't deleted" onclick={() => leave(pickedRows, false)} />
          {:else if tab !== 'kept'}<IconButton labelled icon={icons.leaving} text="Leaving soon…" busy={!!keeping} label="Set a day on which the selected titles are deleted" onclick={() => (dating = pickedRows)} />{/if}
          <IconButton labelled icon={icons.trash} tone="danger" text="Delete" label="Delete the selected titles and their files" disabled={!!keeping} onclick={() => (deleting = pickedRows)} />
          <button type="button" class="link small" onclick={() => (picked = new Set())}>Clear selection</button>
        {/if}
      </div>
    {/if}
    <div class="card table-wrap">
      <table class="small stack headed">
        <thead>
          <tr>
            <th class="tick"><input type="checkbox" checked={paged.length > 0 && paged.every((t) => picked.has(keyOf(t)))} onclick={() => (picked = pickPage(picked, paged.map(keyOf)))}
              aria-label="Select the titles on this page" /></th>
            <th aria-sort={ariaSort('title')}><button type="button" class="link" onclick={() => sortBy('title')}>Title</button></th>
            <th class="num" aria-sort={ariaSort('size')}><button type="button" class="link" onclick={() => sortBy('size')}>Size</button></th>
            <th aria-sort={ariaSort('since')}><button type="button" class="link" onclick={() => sortBy('since')}>{sinceText}</button></th>
            <th aria-label="Actions"></th>
          </tr>
        </thead>
        <tbody>
          {#each paged as t (keyOf(t))}
            <tr>
              <td class="tick"><input type="checkbox" checked={picked.has(keyOf(t))} onclick={(e) => pick(keyOf(t), e)} aria-label={`Select ${t.title}`} /></td>
              <td class="title primary"><a href={open(t)}>{t.title}</a>{t.year ? ` (${t.year})` : ''}
                <span class="muted">{[t.kind === 'movie' ? 'Movie' : `Show, ${formatCount(t.files)} episode${t.files === 1 ? '' : 's'}`, t.instance_name].filter(Boolean).join(' · ')}</span>
                {#if t.continuing}<span class="badge warn">New episodes coming</span>{/if}
                {#if t.leaves_on}<span class="badge warn">Deleted on {onDay(t.leaves_on)}{t.auto ? ", by the rule" : ""}</span>{:else if t.kept_by}<span class="badge">Kept by {t.kept_by}</span>{/if}</td>
              <td class="num">{bytes(t.size)}</td>
              <td class="muted" data-label={sinceText}>{date(t.since)}</td>
              <td class="row-action">
                <IconButton icon={t.kept ? icons.restore : icons.keep} text={t.kept ? 'Suggest again' : 'Keep'} label={t.kept ? `Suggest ${t.title} again` : `Keep ${t.title}: don't suggest it again`}
                  busy={keeping === keyOf(t)} disabled={!!keeping || !!batch.progress} onclick={() => keep([t], !t.kept)} />
                {#if t.leaves_on}<IconButton icon={icons.clear} text="Don't delete" label={`Take the day off ${t.title}: it isn't deleted`} disabled={!!keeping || !!batch.progress} onclick={() => leave([t], false)} />
                {:else if !t.kept}<IconButton icon={icons.leaving} text="Leaving soon…" label={`Set a day on which ${t.title} is deleted`} disabled={!!keeping || !!batch.progress} onclick={() => (dating = [t])} />{/if}
                <IconButton icon={icons.trash} tone="danger" text="Delete" label={`Delete ${t.title} and its files`} disabled={!!batch.progress} onclick={() => (deleting = [t])} />
              </td>
            </tr>
          {:else}
            <tr><td colspan="5" class="muted">{#if data.titles.some((t) => tabOf(t) === tab)}Nothing here matches the filters. <button type="button" class="link" onclick={clearFilters}>Clear the filters</button>{:else}Nothing here.{/if}</td></tr>
          {/each}
        </tbody>
      </table>
    </div>
    {#if pages > 1}<Pager bind:page {pages} />{/if}
  </div>
{/if}

<CleanupRule bind:open={ruling} />

<Modal bind:open={() => dating !== null, (v) => { if (!v) dating = null; }} title="Leaving soon">
  {@const rows = dating ?? []}
  {@const coming = rows.filter((t) => t.continuing).length}
  <form onsubmit={(e) => { e.preventDefault(); void leave(rows, true); }}>
    <label class="days">Delete {rows.length === 1 ? rows[0].title : titles(rows.length)} and {rows.length === 1 ? 'its' : 'their'} files ({sum(rows)}) in
      <select bind:value={days}>{#each [[7, '1 week'], [14, '2 weeks'], [30, '30 days'], [60, '60 days']] as [n, text] (n)}<option value={n}>{text}</option>{/each}</select></label>
    <p>Until then {rows.length === 1 ? 'it is' : 'they are'} under Leaving soon on My Media's Home, where anyone can press Keep. One that somebody keeps, plays or puts on a list stays.</p>
    {#if coming}<p class="warning small">{coming === 1 ? 'One show still gets' : `${formatCount(coming)} shows still get`} new episodes. Sonarr won't download them once the show is deleted.</p>{/if}
    <p class="muted small">On the day nobody is asked again, and it can't be undone here. You can take the day off until then, under the Leaving soon tab.</p>
    <div class="actions"><button type="button" onclick={() => (dating = null)}>Cancel</button> <button class="danger">Delete on {onDay(new Date(Date.now() + days * 86_400_000).toISOString())}</button></div>
  </form>
</Modal>

<Modal bind:open={() => deleting !== null, (v) => { if (!v) deleting = null; }} title={deleting?.length === 1 ? 'Delete title' : `Delete ${formatCount(deleting?.length ?? 0)} titles`}>
  {@const rows = deleting ?? []}
  {@const coming = rows.filter((t) => t.continuing).length}
  <form onsubmit={confirmDelete}>
    <p>Delete {rows.length === 1 ? 'this' : 'these'} from Sonarr and Radarr, and {rows.length === 1 ? 'its' : 'their'} files from disk ({sum(rows)})?</p>
    <ul class="names small">
      {#each rows as t (keyOf(t))}<li>{t.title}{t.year ? ` (${t.year})` : ''} <span class="muted">{bytes(t.size)}</span></li>{/each}
    </ul>
    {#if coming}<p class="warning small">{coming === 1 ? 'One show still gets' : `${formatCount(coming)} shows still get`} new episodes. Sonarr won't download them once the show is deleted.</p>{/if}
    <p class="muted small">Their folders are deleted too, or moved to the recycle bin if Sonarr or Radarr has one set. This can't be undone here.</p>
    <div class="actions">
      <button type="button" onclick={() => (deleting = null)}>Cancel</button>
      <button class="danger">Delete {rows.length === 1 ? 'it' : `all ${formatCount(rows.length)}`} and {rows.length === 1 ? 'its' : 'their'} files</button>
    </div>
  </form>
</Modal>

<style>
  .disks { list-style: none; margin: 0 0 0.5rem; padding: 0; display: flex; flex-wrap: wrap; gap: 0.15rem 1.25rem; overflow-wrap: anywhere; }
  .filters { display: flex; flex-wrap: wrap; align-items: center; gap: 0.5rem 0.75rem; margin: 0.5rem 0; }
  .filters input { flex: 1 1 14rem; min-width: 0; max-width: 24rem; }
  .filters select { width: auto; }
  th button.link { font: inherit; font-weight: 600; color: inherit; padding: 0; min-height: 0; text-transform: inherit; letter-spacing: inherit; text-decoration: none; }
  th[aria-sort='ascending'] button::after { content: ' ▲'; }
  th[aria-sort='descending'] button::after { content: ' ▼'; }
  .days { display: flex; flex-direction: column; gap: 0.3rem; }
  .tick { width: 1%; }
  .title { min-width: 11rem; overflow-wrap: anywhere; }
  .title .muted { display: block; font-weight: 400; }
  .names { margin: 0; padding-left: 1.2rem; max-height: 14rem; overflow-y: auto; overflow-wrap: anywhere; }
</style>
