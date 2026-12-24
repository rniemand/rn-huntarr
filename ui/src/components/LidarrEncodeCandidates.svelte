<script module lang="ts">
  // LIB-89: each instance's filter, order and page, kept while the app is open.
  const views: Record<string, { filter: string; page: number; sort: string | null; desc: boolean }> = {};
</script>

<script lang="ts">
  import { untrack } from 'svelte';
  import { post, message } from '../lib/api';
  import { toast } from '../lib/toast.svelte';
  import { Cached } from '../lib/cache.svelte';
  import CacheNotice from './CacheNotice.svelte';
  import LoadError from './LoadError.svelte';
  import IconButton from './IconButton.svelte';
  import Modal from './Modal.svelte';
  import Pager from './Pager.svelte';
  import { matches } from '../lib/library';
  import { sortName } from '../lib/titleSort';
  import { bytes } from '../lib/sabnzbd';
  import { encoding, loadEncoding, toastQueued } from '../lib/encoding.svelte';
  import * as icons from '../lib/icons';
  import Count from './Count.svelte';
  import { formatCount } from '../lib/count';

  // ENC-18: the library's Encode candidates tab: every file not in the encoding format and quality (files
  // with a copy in the format beside them, queued or skipped ones are left out), to queue one by one, by album or all.
  // ENC-26: Encoded from says what each is made of: its backup, the file itself, or a lossy file with nothing better.
  let { id, refresh = 0 }: { id: string; refresh?: number } = $props();
  interface File { id: number; path: string; size: number; album_id: number; artist_id: number; quality: string | null; artist_name: string | null; folder: string | null; lossy: boolean; from_backup: boolean }

  let files = $state<File[] | null>(null);
  let error = $state('');
  const data = new Cached<File[]>(() => `/api/instances/${id}/encoding/candidates`, (f) => { files = f; error = ''; }, true);
  export const reloading = () => data.reloading; // for the page's Reload button (UI-65)
  const opened = untrack(() => refresh); // a Reload before this tab was opened isn't one of it
  $effect(() => {
    data.load(refresh > opened).catch((e) => (files ? toast(message(e), false) : (error = message(e)))); // a table already shown stays (UI-48)
  });

  const PAGE_SIZE = 25;
  const kept = untrack(() => views[id]); // LIB-89
  let filter = $state(kept?.filter ?? '');
  let page = $state(kept?.page ?? 1);
  const name = (f: File) => f.path.split(/[\\/]/).pop() ?? f.path;
  const from = (f: File) => (f.from_backup ? 'Backup' : f.lossy ? 'Lossy file' : 'This file');

  // ENC-38: a heading sorts by it, a second click reverses; size starts with the largest. Until then, and for ties, it's by artist, then path.
  const columns = {
    file: ['File', name], folder: ['Album folder', (f: File) => sortName(f.folder ?? '')], artist: ['Artist', (f: File) => sortName(f.artist_name ?? '')],
    quality: ['Quality', (f: File) => f.quality ?? ''], from: ['Encoded from', from], size: ['Size', (f: File) => f.size],
  } as const;
  type Column = keyof typeof columns;
  let sort = $state<Column | null>((kept?.sort as Column | null | undefined) ?? null);
  let desc = $state(kept?.desc ?? false);
  $effect(() => void (views[id] = { filter, page, sort, desc }));
  const { compare } = new Intl.Collator(undefined, { numeric: true });
  // Apart from the filter, and each key made once: there can be 100,000 files.
  const sorted = $derived.by(() => {
    if (!files || !sort) return files ?? [];
    const key = columns[sort][1];
    const way = desc ? -1 : 1;
    return files.map((f) => [key(f), f] as const)
      .sort(([a], [b]) => way * (typeof a === 'string' ? compare(a, b as string) : a - (b as number))).map(([, f]) => f);
  });
  function sortBy(column: Column) {
    desc = sort === column ? !desc : column === 'size';
    sort = column;
    page = 1;
  }
  const ariaSort = (column: Column) => (sort !== column ? 'none' : desc ? 'descending' : 'ascending');
  const shown = $derived(sorted.filter((f) => matches(`${f.artist_name ?? ''} ${f.folder ?? ''} ${name(f)}`, filter)));
  const pages = $derived(Math.max(1, Math.ceil(shown.length / PAGE_SIZE)));
  const rows = $derived(shown.slice((Math.min(page, pages) - 1) * PAGE_SIZE, Math.min(page, pages) * PAGE_SIZE));
  const size = $derived(shown.reduce((n, f) => n + f.size, 0));

  let busy = $state<string | null>(null); // 'all', 'album:{id}' or 'file:{id}' while queuing

  async function queue(key: string, url: string, gone: (f: File) => boolean, body?: unknown) {
    busy = key;
    try {
      const r = await post<{ queued: number }>(url, body);
      files = files?.filter((f) => !gone(f)) ?? null;
      toastQueued(r.queued, `Queued ${formatCount(r.queued)} ${r.queued === 1 ? 'file' : 'files'} to encode.`, 'Nothing to queue: already queued or encoded.');
      loadEncoding().catch(() => {});
    } catch (e) {
      toast(message(e), false);
    } finally {
      busy = null;
    }
  }
  // ENC-34: with a filter, only the files it shows. ENC-26: Encode all asks first when it would re-encode lossy files that have no better original.
  let asking = $state(false);
  const lossy = $derived(shown.filter((f) => f.lossy && !f.from_backup).length);
  function encodeAll() {
    asking = false;
    const ids = filter.trim() ? new Set(shown.map((f) => f.id)) : null;
    queue('all', `/api/instances/${id}/encoding/candidates/encode`, (f) => ids?.has(f.id) ?? true, ids ? { file_ids: [...ids] } : undefined);
  }
  const fmt = $derived(encoding.format.toUpperCase());
</script>

<CacheNotice meta={data.meta} app="Lidarr" />
{#if error}
  <LoadError text={error} />
{:else if files === null}
  <p class="muted">Finding files to encode…</p>
{:else if files.length === 0}
  <p class="muted">Nothing to encode: every file matches the encoding settings, has a {fmt} copy, or is queued already.</p>
{:else}
  <div class="section-head">
    <input type="search" class="filter" placeholder="Filter files, albums or artists" aria-label="Filter encode candidates" bind:value={filter} oninput={() => (page = 1)} />
    <span class="row">
      <span class="muted small" role="status">{filter.trim() ? `${formatCount(shown.length)} of ${formatCount(files.length)}` : formatCount(files.length)} files · {bytes(size)}</span>
      <button type="button" class="primary" disabled={busy !== null || !shown.length} onclick={() => (lossy ? (asking = true) : encodeAll())}>
        {busy === 'all' ? 'Queuing…' : filter.trim() ? `Encode the ${formatCount(shown.length)} shown to ${fmt}` : `Encode all to ${fmt}`}
      </button>
    </span>
  </div>
  <div class="card table-wrap">
    <table class="small">
      <thead><tr>
        {#each Object.keys(columns) as Column[] as c (c)}
          <th aria-sort={ariaSort(c)} class:num={c === 'size'}><button type="button" class="link" onclick={() => sortBy(c)}>{columns[c][0]}</button></th>
        {/each}
        <th></th></tr></thead>
      <tbody>
        {#each rows as f (f.id)}
          <tr>
            <td class="name" title={f.path}>{name(f)}</td>
            <td><a href={`/lidarr/${id}/${f.artist_id}/${f.album_id}`}>{f.folder ?? ''}</a></td>
            <td><a href={`/lidarr/${id}/${f.artist_id}`}>{f.artist_name ?? ''}</a></td>
            <td class="muted">{f.quality ?? '—'}</td>
            <td>{#if f.from_backup}<span class="badge good">{from(f)}</span>{:else if f.lossy}<span class="badge warn" title="No better original in the backup folder: re-encoding loses a little quality">{from(f)}</span>{:else}<span class="muted">{from(f)}</span>{/if}</td>
            <td class="muted num">{bytes(f.size)}</td>
            <td class="row-action">
              <IconButton icon={icons.encode} tone="primary" text="Encode" label={`Encode ${name(f)} to ${fmt}`} busy={busy === `file:${f.id}`}
                disabled={busy !== null} onclick={() => queue(`file:${f.id}`, `/api/instances/${id}/trackfiles/${f.id}/encode`, (x) => x.id === f.id)} />
              <IconButton icon={icons.music} text="Album" label={`Encode the whole album ${f.folder ?? ''} to ${fmt}`} busy={busy === `album:${f.album_id}`}
                disabled={busy !== null} onclick={() => queue(`album:${f.album_id}`, `/api/instances/${id}/albums/${f.album_id}/encode`, (x) => x.album_id === f.album_id)} />
            </td>
          </tr>
        {:else}
          <tr><td colspan="7" class="muted">No file matches. <button type="button" class="link" onclick={() => (filter = '')}>Clear the filter</button></td></tr>
        {/each}
      </tbody>
    </table>
  </div>
  <Pager bind:page pages={pages} />
{/if}

<Modal bind:open={asking} title="Encode lossy files too?">
  <p><Count n={lossy} /> of the <Count n={shown.length} /> files {lossy === 1 ? 'is' : 'are'} lossy with no better original in the backup folder. Re-encoding {lossy === 1 ? 'it' : 'them'} loses a little quality, whatever the new setting.</p>
  <p class="muted small">The files as they are now are backed up first only if <a href="/settings#encoding">Back up originals</a> is on; otherwise they are replaced. To leave them out, encode the other files one by one or by album.</p>
  <div class="actions">
    <button type="button" onclick={() => (asking = false)}>Cancel</button>
    <button type="button" class="primary" onclick={encodeAll}>Encode {filter.trim() ? 'the' : 'all'} <Count n={shown.length} /></button>
  </div>
</Modal>

<style>
  .filter { width: min(20rem, 100%); }
  .row { display: inline-flex; align-items: center; gap: 0.75rem; }
  th button.link { font: inherit; font-weight: 600; color: inherit; padding: 0; min-height: 0; text-transform: inherit; letter-spacing: inherit; text-decoration: none; }
  th[aria-sort='ascending'] button::after { content: ' ▲'; }
  th[aria-sort='descending'] button::after { content: ' ▼'; }
  .name { overflow-wrap: anywhere; }
</style>
