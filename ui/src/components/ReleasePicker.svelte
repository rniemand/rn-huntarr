<script module lang="ts">
  interface Release {
    guid: string; indexer_id: number; indexer: string | null; title: string | null; size: number; age_hours: number;
    quality: string | null; protocol: string | null; seeders: number | null; leechers: number | null; approved: boolean;
    rejections: string[]; custom_format_score: number; quality_weight: number;
  }

  // LIB-90: each search, also one still running, for as long as the *arr keeps its releases to grab (30 minutes, less a margin):
  // opening it again shows it at once.
  const KEEP_MS = 25 * 60_000;
  const searches = new Map<string, { at: number; found: Promise<Release[]> }>();
</script>

<script lang="ts">
  import { get, post, message } from '../lib/api';
  import { gb } from '../lib/library';
  import * as icons from '../lib/icons';
  import { tip } from '../lib/tooltip';
  import IconButton from './IconButton.svelte';
  import Modal from './Modal.svelte';
  import Count from './Count.svelte';
  import { formatCount } from '../lib/count';
  import LoadError from './LoadError.svelte';

  // LIB-17/19/21: an interactive search in a modal: the *arr's releases for one episode, movie or album, in its order, and a grab per row.
  export interface ReleaseSearch { url: string; title: string; what: string }

  let { instanceId, app, search = $bindable(null), ongrabbed }: {
    instanceId: string; app: 'Sonarr' | 'Radarr' | 'Lidarr'; search: ReleaseSearch | null; ongrabbed: (text: string) => void;
  } = $props();

  let releases = $state<Release[] | null>(null);
  let searchedAt = $state(0);

  // LIB-20: click a heading to sort; numbers start biggest first, text A–Z; a third click returns to the *arr's order.
  type Column = 'title' | 'indexer' | 'quality' | 'size' | 'age' | 'peers' | 'score';
  const columns: [Column, string][] = [['title', 'Release'], ['indexer', 'Indexer'], ['quality', 'Quality'], ['size', 'Size'],
    ['age', 'Age'], ['peers', 'Peers'], ['score', 'Score']];
  const key: Record<Column, (r: Release) => string | number> = {
    title: (r) => (r.title ?? '').toLowerCase(),
    indexer: (r) => (r.indexer ?? '').toLowerCase(),
    quality: (r) => r.quality_weight,
    size: (r) => r.size,
    age: (r) => r.age_hours,
    peers: (r) => r.seeders ?? -1,
    score: (r) => r.custom_format_score,
  };
  const text = (c: Column) => c === 'title' || c === 'indexer' || c === 'age'; // age: newest first
  let sort = $state<Column | null>(null);
  let desc = $state(false);

  function sortBy(c: Column) {
    if (sort !== c) [sort, desc] = [c, !text(c)];
    else if (desc === text(c)) sort = null; // both directions seen: back to the *arr's order
    else desc = !desc;
  }
  // MOB-03: narrow screens hide the headings, so a select picks the sort (each column's natural direction).
  function sortTo(value: string) {
    const c = value as Column | '';
    [sort, desc] = c ? [c, !text(c)] : [null, false];
  }
  const ariaSort = (c: Column) => (sort !== c ? 'none' : desc ? 'descending' : 'ascending');
  // LIB-52: narrow a long list by words in the name or indexer, by quality, or to the ones the *arr accepts (that choice is remembered)
  const hideKey = 'rn-huntarr.releases.hide-rejected';
  let words = $state('');
  let quality = $state('');
  let hideRejected = $state(localStorage.getItem(hideKey) === 'true');
  $effect(() => localStorage.setItem(hideKey, String(hideRejected)));
  const qualities = $derived([...new Map((releases ?? []).filter((r) => r.quality).map((r) => [r.quality!, r.quality_weight]))].sort((a, b) => b[1] - a[1]).map(([q]) => q));
  const rejected = $derived((releases ?? []).filter((r) => !r.approved).length);
  const kept = $derived.by(() => {
    const w = words.toLowerCase().split(/\s+/).filter(Boolean);
    return releases && releases.filter((r) => (!quality || r.quality === quality) && (!hideRejected || r.approved)
      && w.every((x) => `${r.title} ${r.indexer}`.toLowerCase().includes(x)));
  });
  function showAll() {
    [words, quality, hideRejected] = ['', '', false];
  }
  const shown = $derived.by(() => {
    if (!kept || !sort) return kept;
    const k = key[sort];
    return [...kept].sort((a, b) => (k(a) < k(b) ? -1 : k(a) > k(b) ? 1 : 0) * (desc ? -1 : 1));
  });
  let error = $state('');
  let grabbing = $state<string | null>(null);

  $effect(() => {
    const s = search;
    releases = null;
    error = '';
    sort = null;
    [words, quality] = ['', ''];
    if (s) find(s);
  });
  function find(s: NonNullable<typeof search>, again = false) {
    error = '';
    releases = null;
    for (const [url, f] of searches) if (Date.now() - f.at > KEEP_MS) searches.delete(url);
    if (again || !searches.has(s.url)) searches.set(s.url, { at: Date.now(), found: get<Release[]>(s.url) });
    const mine = searches.get(s.url)!;
    const current = () => search === s && searches.get(s.url) === mine; // not one the user has since closed, replaced or repeated
    mine.found
      .then((found) => { if (current()) [releases, searchedAt] = [found, mine.at]; })
      .catch((err) => {
        if (current()) error = message(err);
        if (searches.get(s.url) === mine) searches.delete(s.url);
      });
  }

  async function grab(r: Release) {
    if (!search) return;
    grabbing = r.guid;
    error = '';
    try {
      await post(`/api/instances/${instanceId}/releases`, { guid: r.guid, indexer_id: r.indexer_id });
      searches.delete(search.url); // what it said about each release has changed
      ongrabbed(`Sent ${r.title ?? 'the release'} to the download client for ${search.what}.`);
      search = null;
    } catch (err) {
      error = message(err);
    } finally {
      grabbing = null;
    }
  }

  const age = (hours: number) => (hours < 24 ? `${Math.max(1, Math.round(hours))} h` : `${Math.round(hours / 24)} d`);
</script>

<Modal wide bind:open={() => search !== null, (v) => { if (!v) search = null; }} title={`Releases for ${search?.title ?? ''}`}>
  {#if error && search && !releases}<LoadError small text={error} retry={() => search && find(search)} />{:else if error}<p class="error small" role="alert">{error}</p>{/if}
  {#if releases === null}
    {#if !error}<p class="muted searching" role="status"><span class="spinner" aria-hidden="true"></span>Searching {app}'s indexers… this can take a minute.</p>{/if}
  {:else}
    <p class="muted small" role="status">{releases.length ? 'Searched' : 'No releases found'} at {new Date(searchedAt).toLocaleTimeString(undefined, { timeStyle: 'short' })}.
      <button type="button" class="link" disabled={grabbing !== null} onclick={() => search && find(search, true)}>Search again</button></p>
  {/if}
  {#if releases?.length}
    <div class="filters small">
      <input type="search" bind:value={words} placeholder="Filter by name or indexer" aria-label="Filter releases by name or indexer" />
      <select bind:value={quality} aria-label="Quality"><option value="">Every quality</option>{#each qualities as q (q)}<option value={q}>{q}</option>{/each}</select>
      <label class="check"><input type="checkbox" bind:checked={hideRejected} /> Hide rejected (<Count n={rejected} />)</label>
      <span class="muted" role="status">{shown!.length === releases.length ? formatCount(releases.length) : `${formatCount(shown!.length)} of ${formatCount(releases.length)}`} {releases.length === 1 ? 'release' : 'releases'}</span>
    </div>
    <label class="sort-select inline small">Sort
      <select value={sort ?? ''} onchange={(e) => sortTo(e.currentTarget.value)}>
        <option value="">{app}'s order</option>
        {#each columns as [c, label] (c)}<option value={c}>{label}</option>{/each}
      </select>
    </label>
    <div class="releases">
      <table class="small">
        <thead>
          <tr>
            {#each columns as [c, label] (c)}
              <th aria-sort={ariaSort(c)}><button type="button" class="link" onclick={() => sortBy(c)}>{label}</button></th>
            {/each}
            <th></th>
          </tr>
        </thead>
        <tbody>
          {#each shown ?? [] as r (r.indexer_id + r.guid)}
            <tr>
              <td class="title">
                {r.title ?? ''}
                {#if !r.approved}<span class="badge bad" use:tip={r.rejections.join('; ') || `Rejected by ${app}`}>Rejected</span>
                  <span class="reasons muted">{r.rejections.join('; ') || `Rejected by ${app}`}</span>{/if}
              </td>
              <td class="muted">{r.indexer ?? ''}</td>
              <td>{r.quality ?? ''}</td>
              <td class="muted">{gb(r.size)}</td>
              <td class="muted">{age(r.age_hours)}</td>
              <td class="muted" data-label="Peers">{r.protocol === 'torrent' ? `${formatCount(r.seeders ?? 0)} / ${formatCount(r.leechers ?? 0)}` : ''}</td>
              <td class="muted" data-label="Score">{r.custom_format_score}</td>
              <td class="grab">
                <IconButton plain icon={icons.download} disabled={grabbing !== null}
                  label={r.approved ? `Download ${r.title ?? 'this release'}` : `Download anyway (${app} rejected it: ${r.rejections.join('; ')})`}
                  onclick={() => grab(r)} />
              </td>
            </tr>
          {:else}
            <tr><td colspan="8" class="muted">No release matches. <button type="button" class="link" onclick={showAll}>Show all <Count n={releases.length} /></button></td></tr>
          {/each}
        </tbody>
      </table>
    </div>
  {/if}
  <p class="muted small">
    <span class="headings-hint">{sort ? 'Click a heading again to reverse, then to return to' : 'In'} {app}'s order{sort ? '' : ': best first; click a heading to sort'}.</span>
    Rejected releases can still be downloaded.
  </p>
</Modal>

<style>
  .filters { display: flex; flex-wrap: wrap; align-items: center; gap: 0.5rem 0.75rem; margin-bottom: 0.5rem; }
  .filters input[type='search'] { flex: 1 1 12rem; min-width: 0; }
  .filters select { width: auto; }
  .releases { max-height: 60dvh; overflow: auto; }
  .releases .title { word-break: break-all; }
  .releases .badge { margin-left: 0.35rem; }
  .releases thead th { position: sticky; top: 0; background: var(--panel); }
  th button.link { font: inherit; font-weight: 600; color: inherit; padding: 0; min-height: 0; white-space: nowrap; }
  th[aria-sort='ascending'] button::after { content: ' ▲'; }
  th[aria-sort='descending'] button::after { content: ' ▼'; }
  .sort-select, .reasons { display: none; }

  /* MOB-03: under 640 px each release is a card: title, then a meta line, then a full-width download button. */
  @media (max-width: 640px) {
    .sort-select { display: flex; margin-bottom: 0.5rem; }
    .sort-select select { flex: 1; }
    .releases thead { display: none; }
    .releases table, .releases tbody { display: block; }
    .releases tr { display: flex; flex-wrap: wrap; align-items: baseline; gap: 0.15rem 0.75rem; padding: 0.65rem 0; border-bottom: 1px solid var(--border); }
    .releases td { display: block; padding: 0; border: none; }
    .releases td:empty { display: none; }
    .releases td[data-label]::before { content: attr(data-label) ' '; }
    .releases .title { flex-basis: 100%; word-break: normal; overflow-wrap: anywhere; font-weight: 600; }
    .headings-hint { display: none; }
    .reasons { display: block; font-weight: normal; margin-top: 0.15rem; }
    .releases .grab { flex-basis: 100%; margin-top: 0.4rem; }
    .releases .grab :global(.icon-btn) { width: 100%; height: 44px; border: 1px solid var(--border); }
  }
  .searching { display: flex; align-items: center; gap: 0.5rem; }
</style>
