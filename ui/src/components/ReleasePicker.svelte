<script lang="ts">
  import { get, post, message } from '../lib/api';
  import { gb } from '../lib/library';
  import * as icons from '../lib/icons';
  import { tip } from '../lib/tooltip';
  import IconButton from './IconButton.svelte';
  import Modal from './Modal.svelte';

  // LIB-17/19/21: an interactive search in a modal: the *arr's releases for one episode, movie or album, in its order, and a grab per row.
  interface Release {
    guid: string; indexer_id: number; indexer: string | null; title: string | null; size: number; age_hours: number;
    quality: string | null; protocol: string | null; seeders: number | null; leechers: number | null; approved: boolean;
    rejections: string[]; custom_format_score: number; quality_weight: number;
  }
  export interface ReleaseSearch { url: string; title: string; what: string }

  let { instanceId, app, search = $bindable(null), ongrabbed }: {
    instanceId: string; app: 'Sonarr' | 'Radarr' | 'Lidarr'; search: ReleaseSearch | null; ongrabbed: (text: string) => void;
  } = $props();

  let releases = $state<Release[] | null>(null);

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
  const ariaSort = (c: Column) => (sort !== c ? 'none' : desc ? 'descending' : 'ascending');
  const shown = $derived.by(() => {
    if (!releases || !sort) return releases;
    const k = key[sort];
    return [...releases].sort((a, b) => (k(a) < k(b) ? -1 : k(a) > k(b) ? 1 : 0) * (desc ? -1 : 1));
  });
  let error = $state('');
  let grabbing = $state<string | null>(null);

  $effect(() => {
    const s = search;
    releases = null;
    error = '';
    sort = null;
    if (!s) return;
    get<Release[]>(s.url)
      .then((found) => { if (search === s) releases = found; }) // ignore a search the user has since closed or replaced
      .catch((err) => { if (search === s) error = message(err); });
  });

  async function grab(r: Release) {
    if (!search) return;
    grabbing = r.guid;
    error = '';
    try {
      await post(`/api/instances/${instanceId}/releases`, { guid: r.guid, indexer_id: r.indexer_id });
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
  {#if error}<p class="error small" role="alert">{error}</p>{/if}
  {#if releases === null}
    {#if !error}<p class="muted" role="status">Searching {app}'s indexers… this can take a minute.</p>{/if}
  {:else if shown === null || shown.length === 0}
    <p class="muted">No releases found.</p>
  {:else}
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
          {#each shown as r (r.indexer_id + r.guid)}
            <tr>
              <td class="title">
                {r.title ?? ''}
                {#if !r.approved}<span class="badge bad" use:tip={r.rejections.join('; ') || `Rejected by ${app}`}>Rejected</span>{/if}
              </td>
              <td class="muted">{r.indexer ?? ''}</td>
              <td>{r.quality ?? ''}</td>
              <td class="muted">{gb(r.size)}</td>
              <td class="muted">{age(r.age_hours)}</td>
              <td class="muted">{r.protocol === 'torrent' ? `${r.seeders ?? 0} / ${r.leechers ?? 0}` : ''}</td>
              <td class="muted">{r.custom_format_score}</td>
              <td>
                <IconButton plain icon={icons.download} disabled={grabbing !== null}
                  label={r.approved ? `Download ${r.title ?? 'this release'}` : `Download anyway (${app} rejected it: ${r.rejections.join('; ')})`}
                  onclick={() => grab(r)} />
              </td>
            </tr>
          {/each}
        </tbody>
      </table>
    </div>
  {/if}
  <p class="muted small">
    {sort ? 'Click a heading again to reverse, then to return to' : 'In'} {app}'s order{sort ? '' : ': best first; click a heading to sort'}.
    Rejected releases can still be downloaded.
  </p>
</Modal>

<style>
  .releases { max-height: 60vh; overflow: auto; }
  .releases .title { word-break: break-all; }
  .releases .badge { margin-left: 0.35rem; }
  .releases thead th { position: sticky; top: 0; background: var(--panel); }
  th button.link { font: inherit; font-weight: 600; color: inherit; padding: 0; min-height: 0; white-space: nowrap; }
  th[aria-sort='ascending'] button::after { content: ' ▲'; }
  th[aria-sort='descending'] button::after { content: ' ▼'; }
</style>
