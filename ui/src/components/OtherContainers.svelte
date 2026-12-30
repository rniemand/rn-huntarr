<script lang="ts">
  import { onMount, untrack } from 'svelte';
  import { getCached, get, message, post } from '../lib/api';
  import { formatCount } from '../lib/count';
  import * as icons from '../lib/icons';
  import { gallerySortKey, matches, savedGallerySort } from '../lib/library';
  import { listView } from '../lib/paged.svelte';
  import { pickPage, pickRows } from '../lib/pick';
  import { poller } from '../lib/poll';
  import { bytes } from '../lib/sabnzbd';
  import { label, type MissingFile } from '../lib/subtitles.svelte';
  import { toast } from '../lib/toast.svelte';
  import Count from './Count.svelte';
  import IconButton from './IconButton.svelte';
  import LoadError from './LoadError.svelte';
  import Modal from './Modal.svelte';
  import Pager from './Pager.svelte';

  // VENC-27: the files in another container than the one set, and converting those.
  let { id, app }: { id: string; app: 'sonarr' | 'radarr' } = $props();
  const base = $derived(`/api/instances/${id}/containers`);
  const noun = $derived(app === 'sonarr' ? 'episode file' : 'movie');
  const plural = (n: number, what: string) => `${formatCount(n)} ${what}${n === 1 ? '' : 's'}`;
  type Item = Pick<MissingFile, 'file_id' | 'media_id' | 'title' | 'year' | 'season' | 'episodes' | 'episode_title' | 'name' | 'size'> & { container: string };
  interface Report { checked: number; target: 'mkv' | 'mp4'; keep_days: number; files: Item[] }
  interface Job { file_id: number; status: 'queued' | 'running' | 'held' | 'done' | 'failed'; progress: number | null; error: string | null }

  let report = $state.raw<Report | null>(null);
  let jobs = $state.raw<Record<number, Job>>({});
  let error = $state('');
  let loading = $state(false);
  const view = untrack(() => listView(`containers ${id}`)); // UI-71; the page is re-created for each id
  let filter = $state(view.query);
  let page = $state(view.page);
  $effect(() => void ([view.query, view.page] = [filter, page]));
  const pageSize = 50;
  // Each column's orders, as its heading switches between them; '' is the server's A–Z. Below 600 px the select has them all.
  const columns = $derived([[app === 'sonarr' ? 'Episode' : 'Movie', '', 'title-desc'], ['Format', 'format', 'format-desc'], ['Size', 'size', 'size-asc']] as const);
  const orders = { '': 'A–Z', 'title-desc': 'Z–A', format: 'Format, A–Z', 'format-desc': 'Format, Z–A', size: 'Largest first', 'size-asc': 'Smallest first' };
  let sort = $state(savedGallerySort('containers', orders));
  const falls = $derived(sort === 'size' || sort.endsWith('-desc'));
  function sortBy(first: string, second: string) {
    sort = sort === first ? second : first;
    page = 1;
  }
  $effect(() => localStorage.setItem(gallerySortKey('containers'), sort));

  export async function load(refresh = false) {
    loading = true;
    try {
      await getCached<Report>(base, (r) => ([report, error] = [r, '']), refresh, true); // SUBS-05
    } catch (e) {
      if (report) toast(message(e), false);
      else error = message(e);
    } finally {
      loading = false;
    }
  }
  export const reloading = () => loading;
  const target = $derived((report?.target ?? 'mkv').toUpperCase());

  const busy = (j?: Job) => j?.status === 'queued' || j?.status === 'running' || j?.status === 'held';
  // One message once all are through, not one per file.
  let through: { done: string[]; failed: number } = { done: [], failed: 0 };
  const poll = poller(async () => {
    const before = jobs;
    const now = Object.fromEntries((await get<Job[]>(`${base}/jobs`)).map((j) => [j.file_id, j]));
    for (const f of report?.files ?? []) {
      const j = now[f.file_id];
      if (!busy(before[f.file_id]) || busy(j)) continue;
      if (j?.status === 'done') through.done.push(label(f));
      else if (j) through.failed++; // else it was cancelled
    }
    jobs = now;
    if (Object.values(now).some(busy)) return;
    const { done, failed } = through;
    through = { done: [], failed: 0 };
    if (done.length) toast(`Converted ${done.length === 1 ? done[0] : plural(done.length, noun)} to ${target}.`);
    if (failed) toast(`${plural(failed, noun)} couldn't be converted. The list says why.`, false);
  }, 1500);
  const working = $derived(Object.values(jobs).some(busy));
  $effect(() => {
    if (working) return poll.start();
  });
  onMount(() => {
    void load();
    void poll.run();
  });

  const files = $derived((report?.files ?? []).filter((f) => jobs[f.file_id]?.status !== 'done')); // off the list at once
  let container = $state('');
  const containers = $derived([...new Set(files.map((f) => f.container))].sort());
  const ordered = $derived.by(() => {
    if (sort === 'title-desc') return [...files].reverse();
    if (!sort) return files;
    const way = falls ? -1 : 1; // ties stay A–Z
    return [...files].sort((a, b) => way * (sort.startsWith('size') ? a.size - b.size : a.container.localeCompare(b.container)));
  });
  const shown = $derived(ordered.filter((f) => matches(`${label(f)} ${f.episode_title ?? ''}`, filter) && (!container || f.container === container)));
  const pages = $derived(Math.max(1, Math.ceil(shown.length / pageSize)));
  const paged = $derived(shown.slice((Math.min(page, pages) - 1) * pageSize, Math.min(page, pages) * pageSize));

  // ticked rows, by file id (shift-click ticks a range)
  let picked = $state.raw(new Set<number>());
  let lastPick: number | null = null;
  const free = (f: Item) => !busy(jobs[f.file_id]);
  const pickedFiles = $derived(shown.filter((f) => picked.has(f.file_id) && free(f)));
  const pageIds = $derived(paged.filter(free).map((f) => f.file_id));
  function pick(key: number, e: MouseEvent) {
    [picked, lastPick] = [pickRows(picked, shown.map((f) => f.file_id), key, lastPick, e.shiftKey), key];
  }

  let asking = $state.raw<Item[] | null>(null);
  let sending = $state(false);
  let askError = $state('');
  const ask = (list: Item[]) => ([asking, askError] = [list, '']);
  async function convert(event: SubmitEvent) {
    event.preventDefault();
    const ids = asking?.map((f) => f.file_id);
    if (!ids || sending) return;
    sending = true;
    askError = '';
    try {
      const { queued } = await post<{ queued: number }>(`${base}/convert`, { file_ids: ids });
      if (queued < ids.length) toast(`${plural(ids.length - queued, noun)} left out: already in the queue, or changed in ${app === 'sonarr' ? 'Sonarr' : 'Radarr'}.`, false);
      picked = new Set([...picked].filter((k) => !ids.includes(k)));
      asking = null;
      // shown as waiting at once; the poll then says what became of them
      jobs = { ...jobs, ...Object.fromEntries(ids.map((k) => [k, { file_id: k, status: 'queued' as const, progress: null, error: null }])) };
      await poll.run();
    } catch (e) {
      askError = message(e);
    } finally {
      sending = false;
    }
  }
</script>

{#if error}
  <LoadError text={error} />
{:else if !report}
  <div class="skeleton" role="status" aria-label="Checking containers"></div>
{:else}
  <div class="library-filters">
    <input type="search" placeholder={app === 'sonarr' ? 'Filter shows and episodes' : 'Filter movies'} aria-label="Filter the list" bind:value={filter} oninput={() => (page = 1)} />
    <select aria-label="Sort the list" bind:value={sort} onchange={() => (page = 1)}>
      {#each Object.entries(orders) as [key, text] (key)}<option value={key}>{text}</option>{/each}
    </select>
    {#if containers.length > 1 || container}
      <select aria-label="Format of the file" bind:value={container} onchange={() => (page = 1)}>
        <option value="">Any format</option>
        {#each containers as c (c)}<option value={c}>{c.toUpperCase()}</option>{/each}
      </select>
    {/if}
  </div>
  <p class="muted small" role="status">{filter.trim() || container ? `${formatCount(shown.length)} of ` : ''}{plural(files.length, noun)} not in {target} · <Count n={report.checked} /> checked{loading ? ' · checking again…' : ''}
    · <a href="/settings#video_container">Change the format</a></p>
  {#if pickedFiles.length}
    <div class="bulk" role="toolbar" aria-label={`Selected ${noun}s`}>
      <strong class="small" role="status"><Count n={pickedFiles.length} /> selected, {bytes(pickedFiles.reduce((n, f) => n + f.size, 0))}</strong>
      <IconButton labelled icon={icons.again} text={`Convert to ${target}`} label={`Convert the selected ${noun}s to ${target}`} onclick={() => ask(pickedFiles)} />
      {#if shown.some((f) => free(f) && !picked.has(f.file_id))}
        <button type="button" class="link small" onclick={() => (picked = new Set([...picked, ...shown.map((f) => f.file_id)]))}>Select all <Count n={shown.length} /></button>
      {/if}
      <button type="button" class="link small" onclick={() => (picked = new Set())}>Clear selection</button>
    </div>
  {/if}
  {#if shown.length}
    <div class="table-wrap">
      <table class="small stack">
        <thead><tr><th class="tick"><input type="checkbox" checked={pageIds.length > 0 && pageIds.every((k) => picked.has(k))} disabled={!pageIds.length}
          onclick={() => (picked = pickPage(picked, pageIds))} aria-label={`Select the ${noun}s on this page`} /></th>
          {#each columns as [title, first, second] (title)}
            <th class:num={title === 'Size'} aria-sort={sort !== first && sort !== second ? 'none' : falls ? 'descending' : 'ascending'}><button type="button" class="link" onclick={() => sortBy(first, second)}>{title}</button></th>
          {/each}
          <th class="act" aria-label="Actions"></th></tr></thead>
        <tbody>
          {#each paged as f (f.file_id)}
            {@const j = jobs[f.file_id]}
            <tr aria-busy={busy(j)}>
              <td class="tick"><input type="checkbox" checked={picked.has(f.file_id) && !busy(j)} disabled={busy(j)} onclick={(e) => pick(f.file_id, e)} aria-label={`Select ${label(f)}`} /></td>
              <td class="primary"><a href={`/${app}/${id}/${f.media_id}${app === 'sonarr' ? `/${f.season}` : ''}`} title={f.name}>{label(f)}</a>
                {#if f.episode_title}<span class="muted">{f.episode_title}</span>{/if}
                {#if j?.status === 'failed'}<span class="error">{j.error}</span>{/if}</td>
              <td data-label="Format"><span class="badge">{f.container.toUpperCase() || 'Unknown'}</span></td>
              <td data-label="Size" class="num">{bytes(f.size)}</td>
              <td class="act">
                {#if j?.status === 'running'}<span class="muted">{Math.round((j.progress ?? 0) * 100)}%</span>{:else if j?.status === 'queued'}<span class="muted">Waiting</span>{:else if j?.status === 'held'}<span class="muted">Held</span>{/if}
                {#if busy(j)}<IconButton icon={icons.pause} busy={j?.status !== 'held'} label={`Open the jobs, to pause or cancel ${label(f)}`} href="/jobs" sameTab />
                {:else}<IconButton icon={icons.again} label={`Convert ${label(f)} to ${target}`} onclick={() => ask([f])} />{/if}</td>
            </tr>
          {/each}
        </tbody>
      </table>
    </div>
    {#if pages > 1}<Pager bind:page {pages} />{/if}
  {:else}
    <p class="muted">{#if files.length}Nothing matches. <button type="button" class="link" onclick={() => ([filter, container] = ['', ''])}>Clear the filters</button>{:else}Every {noun} is in {target}.{/if}</p>
  {/if}
{/if}

<Modal bind:open={() => asking !== null, (v) => { if (!v) asking = null; }} title={`Convert to ${target}`}>
  <form onsubmit={convert}>
    {#if asking}
      <p>Convert <strong>{asking.length === 1 ? label(asking[0]) : plural(asking.length, noun)}</strong> to {target}? The new file takes the original's place.</p>
      <p class="muted small">The picture is copied as it is, without loss.
        {#if target === 'MP4'}Sound that MP4 can't hold (DTS, TrueHD) becomes AAC, and styled subtitles become plain. A file with picture subtitles or a video MP4 can't hold is left alone.{:else}So are the sound and the subtitles.{/if}
        {report?.keep_days ? `The original is kept for ${plural(report.keep_days, 'day')}: Jobs → History can restore it. Until then both use space.` : "The original is deleted once the new file is checked, so this can't be undone."}</p>
    {/if}
    {#if askError}<p class="error small" role="alert">{askError}</p>{/if}
    <div class="actions">
      <button type="button" onclick={() => (asking = null)}>Cancel</button>
      <button class="primary" disabled={sending}>Convert</button>
    </div>
  </form>
</Modal>

<style>
  td.primary { overflow-wrap: anywhere; }
  td .error { display: block; }
  th button.link { font: inherit; font-weight: 600; color: inherit; padding: 0; min-height: 0; text-transform: inherit; letter-spacing: inherit; text-decoration: none; }
  th[aria-sort='ascending'] button::after { content: ' ▲'; }
  th[aria-sort='descending'] button::after { content: ' ▼'; }
  .num, .act { white-space: nowrap; text-align: right; }
  .tick { width: 1%; }
  td > .badge { display: inline-block; white-space: nowrap; }
</style>
