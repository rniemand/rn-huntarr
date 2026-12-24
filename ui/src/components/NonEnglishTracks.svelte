<script lang="ts">
  import { onMount, untrack } from 'svelte';
  import { get, getCached, message, post } from '../lib/api';
  import { bytes } from '../lib/sabnzbd';
  import { gallerySortKey, matches, savedGallerySort, sortGallery } from '../lib/library';
  import { listView } from '../lib/paged.svelte';
  import { pickPage, pickRows } from '../lib/pick';
  import { poller } from '../lib/poll';
  import { label, languageName, type MissingFile, type MissingReport } from '../lib/subtitles.svelte';
  import { audioTracks } from '../lib/tracks';
  import { toast } from '../lib/toast.svelte';
  import * as icons from '../lib/icons';
  import IconButton from './IconButton.svelte';
  import LoadError from './LoadError.svelte';
  import Modal from './Modal.svelte';
  import Pager from './Pager.svelte';
  import Count from './Count.svelte';
  import { formatCount } from '../lib/count';

  // SUBS-07/08: the files with subtitles that aren't English, and removing those. SUBS-11: or with other audio beside the English.
  let { id, app, kind }: { id: string; app: 'sonarr' | 'radarr'; kind: 'subtitles' | 'audio' } = $props();
  const audio = $derived(kind === 'audio');
  const base = $derived(`/api/instances/${id}/non-english-${kind}`);
  const noun = $derived(app === 'sonarr' ? 'episode file' : 'movie');
  const plural = (n: number, what: string) => `${formatCount(n)} ${what}${n === 1 ? '' : 's'}`;
  interface Removal { file_id: number; status: 'queued' | 'running' | 'held' | 'done' | 'failed'; progress: number | null; error: string | null }

  let report = $state.raw<MissingReport | null>(null);
  let removals = $state.raw<Record<number, Removal>>({});
  let error = $state('');
  let loading = $state(false);
  const view = untrack(() => listView(`non-english ${kind} ${id}`)); // UI-71; the page is re-created for each id
  let filter = $state(view.query);
  let page = $state(view.page);
  $effect(() => void ([view.query, view.page] = [filter, page]));
  const pageSize = 50;
  let sort = $state(savedGallerySort('non-english', { size: true })); // SUBS-15
  $effect(() => localStorage.setItem(gallerySortKey('non-english'), sort));

  export async function load(refresh = false) {
    loading = true;
    try {
      await getCached<MissingReport>(base, (r) => ([report, error] = [r, '']), refresh, true); // SUBS-05
    } catch (e) {
      if (report) toast(message(e), false);
      else error = message(e);
    } finally {
      loading = false;
    }
  }
  export const reloading = () => loading;

  const busy = (r?: Removal) => r?.status === 'queued' || r?.status === 'running' || r?.status === 'held';
  // They're jobs of the server's queue (ENC-07), also while this page is closed. One message once all are through, not one per file.
  let through: { done: string[]; failed: number } = { done: [], failed: 0 };
  const poll = poller(async () => {
    const before = removals;
    const now = Object.fromEntries((await get<Removal[]>(`${base}/removals`)).map((r) => [r.file_id, r]));
    for (const f of report?.files ?? []) {
      const r = now[f.file_id];
      if (!busy(before[f.file_id]) || busy(r)) continue;
      if (r?.status === 'done') through.done.push(label(f));
      else if (r) through.failed++; // else it was cancelled
    }
    removals = now;
    if (Object.values(now).some(busy)) return;
    const { done, failed } = through;
    through = { done: [], failed: 0 };
    if (done.length) toast(`Removed the non-English ${kind} of ${done.length === 1 ? done[0] : plural(done.length, noun)}.`);
    if (failed) toast(`${plural(failed, noun)} couldn't be done. The list says why.`, false);
  }, 1500);
  const working = $derived(Object.values(removals).some(busy));
  $effect(() => {
    if (working) return poll.start();
  });
  onMount(() => {
    void load();
    void poll.run();
  });

  const files = $derived((report?.files ?? []).filter((f) => removals[f.file_id]?.status !== 'done')); // off the list at once
  const shown = $derived(sortGallery(files.filter((f) => matches(`${label(f)} ${f.episode_title ?? ''}`, filter)), sort ? (f) => f.size : undefined, label));
  const pages = $derived(Math.max(1, Math.ceil(shown.length / pageSize)));
  const paged = $derived(shown.slice((Math.min(page, pages) - 1) * pageSize, Math.min(page, pages) * pageSize));

  const list = (codes: string[]) => codes.map((c) => (c && c !== 'und' ? languageName(c) : 'unlabelled')).join(', ');
  const kept = (f: MissingFile) => [...new Set(audio ? f.audio : [...(f.embedded ?? []), ...f.local])].filter((c) => !f.remove?.includes(c));

  // SUBS-16: read in the file itself, not only what the *arr says
  const sure = (f: MissingFile) => !!f.tracks && audioTracks(f).some((t) => t.fate === 'english');
  const arr = $derived(app === 'sonarr' ? 'Sonarr' : 'Radarr');

  // ticked rows, by file id (shift-click ticks a range)
  let picked = $state.raw(new Set<number>());
  let lastPick: number | null = null;
  const free = (f: MissingFile) => !busy(removals[f.file_id]);
  const pickedFiles = $derived(files.filter((f) => picked.has(f.file_id) && free(f)));
  const pageIds = $derived(paged.filter(free).map((f) => f.file_id));
  function pick(key: number, e: MouseEvent) {
    [picked, lastPick] = [pickRows(picked, shown.map((f) => f.file_id), key, lastPick, e.shiftKey), key];
  }

  let asking = $state.raw<MissingFile[] | null>(null);
  const ask = (list: MissingFile[]) => ([asking, askError] = [list, '']);
  let sending = $state(false);
  let askError = $state('');
  async function remove(event: SubmitEvent) {
    event.preventDefault();
    const ids = asking?.map((f) => f.file_id);
    if (!ids || sending) return;
    sending = true;
    askError = '';
    try {
      const { queued } = await post<{ queued: number }>(`${base}/remove`, { file_ids: ids });
      if (queued < ids.length) toast(`${plural(ids.length - queued, noun)} left out: already in the queue, or gone from ${arr}.`, false);
      picked = new Set([...picked].filter((k) => !ids.includes(k)));
      asking = null;
      // shown as waiting at once; the poll then says what became of them, however quick that was
      removals = { ...removals, ...Object.fromEntries(ids.map((k) => [k, { file_id: k, status: 'queued' as const, progress: null, error: null }])) };
      await poll.run();
    } catch (e) {
      askError = message(e);
    } finally {
      sending = false;
    }
  }
</script>

<!-- SUBS-16 -->
{#snippet tracks(f: MissingFile)}
  <ul class="tracks">
    {#each audioTracks(f) as t, i (i)}
      <li class="badge" class:good={t.fate === 'english'} class:bad={t.fate === 'goes'} class:muted={t.fate === 'stays'} title={t.fate === 'goes' ? 'Will be deleted' : 'Stays'}>
        <span aria-hidden="true">{t.fate === 'english' ? '✓ ' : t.fate === 'goes' ? '✕ ' : ''}</span><strong>{t.name}</strong>{#if t.about}{' '}{t.about}{/if}<span class="unseen">{t.fate === 'goes' ? ', will be deleted' : ', stays'}</span>
      </li>
    {/each}
  </ul>
{/snippet}

{#if error}
  <LoadError text={error} />
{:else if !report}
  <div class="skeleton" role="status" aria-label={`Checking ${kind}`}></div>
{:else}
  <div class="library-filters">
    <input type="search" placeholder={app === 'sonarr' ? 'Filter shows and episodes' : 'Filter movies'} aria-label="Filter the list" bind:value={filter} oninput={() => (page = 1)} />
    <select aria-label="Sort the list" bind:value={sort} onchange={() => (page = 1)}>
      <option value="">A–Z</option>
      <option value="size">Largest first</option>
    </select>
  </div>
  {#if report.unseen}
    <p class="warning small">RnHuntarr can't see the folders of {plural(report.unseen, noun)}, so it can't remove anything there. {report.unseen_help} Removing {kind} needs it read-write.</p>
  {/if}
  <p class="muted small" role="status">{filter.trim() ? `${formatCount(shown.length)} of ` : ''}{plural(files.length, noun)} with {audio ? 'English and other audio' : 'non-English subtitles'} · <Count n={report.checked} /> checked{loading ? ' · checking again…' : ''}</p>
  {#if audio && shown.length}
    <p class="small legend"><span class="badge good">✓ English</span> stays <span class="badge bad">✕ Other language</span> is deleted <span class="badge muted">No language</span> stays</p>
  {/if}
  {#if pickedFiles.length}
    <div class="bulk" role="toolbar" aria-label={`Selected ${noun}s`}>
      <strong class="small" role="status"><Count n={pickedFiles.length} /> selected</strong>
      <IconButton labelled icon={icons.trash} tone="danger" text={`Delete ${kind}`} label={`Delete the non-English ${kind} of the selected ${noun}s`} onclick={() => ask(pickedFiles)} />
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
          onclick={() => (picked = pickPage(picked, pageIds))} aria-label={`Select the ${noun}s on this page`} /></th><th>{app === 'sonarr' ? 'Episode' : 'Movie'}</th>{#if audio}<th>Audio tracks</th><th>English audio</th>{:else}<th>Audio</th><th>Non-English</th><th>Stays</th>{/if}<th class="num">Size</th><th class="act" aria-label="Actions"></th></tr></thead>
        <tbody>
          {#each paged as f (f.file_id)}
            {@const r = removals[f.file_id]}
            <tr aria-busy={busy(r)}>
              <td class="tick"><input type="checkbox" checked={picked.has(f.file_id) && !busy(r)} disabled={busy(r)} onclick={(e) => pick(f.file_id, e)} aria-label={`Select ${label(f)}`} /></td>
              <td class="primary"><a href={`/${app}/${id}/${f.media_id}${app === 'sonarr' ? `/${f.season}` : ''}`} title={f.name}>{label(f)}</a>
                {#if f.episode_title}<span class="muted">{f.episode_title}</span>{/if}
                {#if r?.status === 'failed'}<span class="error">{r.error}</span>{/if}</td>
              {#if audio}
                <td data-label="Audio tracks" class="wide">{@render tracks(f)}</td>
                <td data-label="English audio">{#if sure(f)}<span class="badge good" title="RnHuntarr found an English track in the file itself">✓ In the file</span>
                  {:else}<span class="badge warn" title={`RnHuntarr hasn't read this file yet. It looks in the file before deleting, and leaves it alone when there is no English audio`}>{arr} says so</span>{/if}</td>
              {:else}
              <td data-label="Audio">{list(f.audio) || '—'}</td>
              <td data-label="Non-English" class="muted" title={list(f.remove ?? [])}>{(f.remove?.length ?? 0) > 6 ? `${list(f.remove!.slice(0, 5))} and ${formatCount(f.remove!.length - 5)} more` : list(f.remove ?? [])}</td>
              <td data-label="Stays">{list(kept(f)) || 'None'}</td>
              {/if}
              <td data-label="Size" class="num">{bytes(f.size)}</td>
              <td class="act">
                {#if r?.status === 'running'}<span class="muted">{Math.round((r.progress ?? 0) * 100)}%</span>{:else if r?.status === 'queued'}<span class="muted">Waiting</span>{:else if r?.status === 'held'}<span class="muted">Held</span>{/if}
                {#if busy(r)}<IconButton icon={icons.pause} busy={r?.status !== 'held'} label={`Open the jobs, to pause or cancel ${label(f)}`} href="/jobs" sameTab />
                {:else}<IconButton icon={icons.trash} tone="danger" label={`Delete the non-English ${kind} of ${label(f)}`} onclick={() => ask([f])} />{/if}</td>
            </tr>
          {/each}
        </tbody>
      </table>
    </div>
    {#if pages > 1}<Pager bind:page {pages} />{/if}
  {:else}
    <p class="muted">{#if files.length}Nothing matches. <button type="button" class="link" onclick={() => (filter = '')}>Clear the filter</button>{:else}{audio ? `No ${noun} has both English and other audio.` : `No ${noun} has non-English subtitles.`}{/if}</p>
  {/if}
{/if}

<Modal bind:open={() => asking !== null, (v) => { if (!v) asking = null; }} title={`Delete non-English ${kind}`}>
  <form onsubmit={remove}>
    {#if asking}
      {@const unread = audio ? asking.filter((f) => !sure(f)).length : 0}
      {@const bare = asking.filter((f) => !kept(f).length).length}
      {#if asking.length === 1}
        <p>Delete {audio ? 'this audio' : 'these subtitles'} of <strong>{label(asking[0])}</strong>: {list(asking[0].remove ?? [])}?</p>
        {#if audio}{@render tracks(asking[0])}{/if}
      {:else}
        <p>Delete the non-English {kind} of <strong>{plural(asking.length, noun)}</strong>: {list([...new Set(asking.flatMap((f) => f.remove ?? []))])}?</p>
      {/if}
      {#if bare}
        <p class="warning small">{asking.length === 1 ? 'It has' : `${formatCount(bare)} of them ${bare === 1 ? 'has' : 'have'}`} no English subtitles, so none will be left there. This can't be undone.</p>
      {:else}
        <p class="muted small">{asking.length === 1 ? `What stays: ${list(kept(asking[0]))}.` : `English ${kind} and any without a language stay.`} {audio ? "The picture and subtitles aren't touched. If the English is a dub, the original sound goes." : "The picture and sound aren't touched."} This can't be undone.</p>
      {/if}
      {#if audio}
        <p class="small">{#if !unread}✓ {asking.length === 1 ? 'English audio was found in the file.' : `English audio was found in all ${formatCount(asking.length)} files.`}
          {:else}{asking.length === 1 ? `Only ${arr} says that it has English audio.` : `Of ${formatCount(unread)} of them, only ${arr} says that there is English audio.`} RnHuntarr looks in the file first, and deletes nothing when there is none.{/if}</p>
      {/if}
      <p class="muted small">A big file can take a few minutes. It goes on when you leave this page; Jobs shows how far it is.</p>
    {/if}
    {#if askError}<p class="error small" role="alert">{askError}</p>{/if}
    <div class="actions">
      <button type="button" onclick={() => (asking = null)}>Cancel</button>
      <button class="danger" disabled={sending}>Delete {kind}</button>
    </div>
  </form>
</Modal>

<style>
  td.primary { overflow-wrap: anywhere; }
  td .error { display: block; }
  .num, .act { white-space: nowrap; }
  .num, .act { text-align: right; }
  .tick { width: 1%; }
  .tracks { display: flex; flex-wrap: wrap; gap: 0.25rem 0.35rem; list-style: none; margin: 0; padding: 0; }
  form .tracks { margin-bottom: 0.75rem; }
  .legend { display: flex; flex-wrap: wrap; align-items: center; gap: 0.25rem 0.4rem; }
  .legend .badge:not(:first-child) { margin-left: 0.5rem; }
  .unseen { position: absolute; width: 1px; height: 1px; overflow: hidden; clip-path: inset(50%); }
  @media (max-width: 600px) { td.wide { flex-basis: 100%; } }
</style>
