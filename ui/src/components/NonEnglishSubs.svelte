<script module lang="ts">
  const filters: Record<string, string> = {}; // kept while the app is open, so coming back from an item keeps the search
</script>

<script lang="ts">
  import { onMount, untrack } from 'svelte';
  import { api, get, getCached, message } from '../lib/api';
  import { bytes } from '../lib/sabnzbd';
  import { matches } from '../lib/library';
  import { poller } from '../lib/poll';
  import { label, languageName, type MissingFile, type MissingReport } from '../lib/subtitles.svelte';
  import { toast } from '../lib/toast.svelte';
  import * as icons from '../lib/icons';
  import IconButton from './IconButton.svelte';
  import LoadError from './LoadError.svelte';
  import Modal from './Modal.svelte';
  import Pager from './Pager.svelte';

  // SUBS-07/08: the files with subtitles that aren't English, and removing those.
  let { id, app }: { id: string; app: 'sonarr' | 'radarr' } = $props();
  const noun = $derived(app === 'sonarr' ? 'episode file' : 'movie');
  const plural = (n: number, what: string) => `${n} ${what}${n === 1 ? '' : 's'}`;
  interface Removal { file_id: number; status: 'queued' | 'running' | 'done' | 'failed'; progress: number; error: string | null }

  let report = $state.raw<MissingReport | null>(null);
  let removals = $state.raw<Record<number, Removal>>({});
  let error = $state('');
  let loading = $state(false);
  let filter = $state(untrack(() => filters[id] ?? '')); // the page is re-created for each id
  $effect(() => {
    filters[id] = filter;
  });
  let page = $state(1);
  const pageSize = 50;

  export async function load(refresh = false) {
    loading = true;
    try {
      await getCached<MissingReport>(`/api/instances/${id}/non-english-subtitles`, (r) => ([report, error] = [r, '']), refresh, true); // SUBS-05
    } catch (e) {
      if (report) toast(message(e), false);
      else error = message(e);
    } finally {
      loading = false;
    }
  }
  export const reloading = () => loading;

  const busy = (r?: Removal) => r?.status === 'queued' || r?.status === 'running';
  // the server removes them one file after another, also while this page is closed
  const poll = poller(async () => {
    const before = removals;
    const now = Object.fromEntries((await get<Removal[]>(`/api/instances/${id}/non-english-subtitles/removals`)).map((r) => [r.file_id, r]));
    for (const f of report?.files ?? []) {
      const r = now[f.file_id];
      if (!busy(before[f.file_id]) || busy(r)) continue;
      if (r?.status === 'done') toast(`Removed the non-English subtitles of ${label(f)}.`);
      else toast(`${label(f)}: ${r?.error ?? 'RnHuntarr was restarted before its turn.'}`, false);
    }
    removals = now;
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
  const shown = $derived(files.filter((f) => matches(`${label(f)} ${f.episode_title ?? ''}`, filter)));
  const pages = $derived(Math.max(1, Math.ceil(shown.length / pageSize)));
  const paged = $derived(shown.slice((Math.min(page, pages) - 1) * pageSize, Math.min(page, pages) * pageSize));

  const list = (codes: string[]) => codes.map((c) => (c && c !== 'und' ? languageName(c) : 'unlabelled')).join(', ');
  const kept = (f: MissingFile) => [...new Set([...(f.embedded ?? []), ...f.local])].filter((c) => !f.remove?.includes(c));

  let asking = $state.raw<MissingFile | null>(null);
  let sending = $state(false);
  let askError = $state('');
  async function remove(event: SubmitEvent) {
    event.preventDefault();
    const file = asking;
    if (!file || sending) return;
    sending = true;
    askError = '';
    try {
      await api('DELETE', `/api/instances/${id}/videofiles/${file.file_id}/non-english-subtitles`);
      removals = { ...removals, [file.file_id]: { file_id: file.file_id, status: 'queued', progress: 0, error: null } };
      asking = null;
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
  <div class="skeleton" role="status" aria-label="Checking subtitles"></div>
{:else}
  <input class="filter" type="search" placeholder={app === 'sonarr' ? 'Filter shows and episodes' : 'Filter movies'} aria-label="Filter the list" bind:value={filter} oninput={() => (page = 1)} />
  {#if report.unseen}
    <p class="warning small">RnHuntarr can't see the folders of {plural(report.unseen, noun)}, so it can't remove anything there. {report.unseen_help} Removing subtitles needs it read-write.</p>
  {/if}
  <p class="muted small" role="status">{filter.trim() ? `${shown.length} of ` : ''}{plural(files.length, noun)} with non-English subtitles · {report.checked} checked{loading ? ' · checking again…' : ''}</p>
  {#if shown.length}
    <div class="table-wrap">
      <table class="small stack">
        <thead><tr><th>{app === 'sonarr' ? 'Episode' : 'Movie'}</th><th>Audio</th><th>Non-English</th><th>Stays</th><th class="num">Size</th><th class="act" aria-label="Actions"></th></tr></thead>
        <tbody>
          {#each paged as f (f.file_id)}
            {@const r = removals[f.file_id]}
            <tr aria-busy={busy(r)}>
              <td class="primary"><a href={`/${app}/${id}/${f.media_id}${app === 'sonarr' ? `/${f.season}` : ''}`} title={f.name}>{label(f)}</a>
                {#if f.episode_title}<span class="muted">{f.episode_title}</span>{/if}
                {#if r?.status === 'failed'}<span class="error">{r.error}</span>{/if}</td>
              <td data-label="Audio">{list(f.audio) || '—'}</td>
              <td data-label="Non-English" class="muted" title={list(f.remove ?? [])}>{(f.remove?.length ?? 0) > 6 ? `${list(f.remove!.slice(0, 5))} and ${f.remove!.length - 5} more` : list(f.remove ?? [])}</td>
              <td data-label="Stays">{list(kept(f)) || 'None'}</td>
              <td data-label="Size" class="num">{bytes(f.size)}</td>
              <td class="act">
                {#if r?.status === 'running'}<span class="muted">{Math.round(r.progress * 100)}%</span>{:else if r?.status === 'queued'}<span class="muted">Waiting</span>{/if}
                <IconButton icon={icons.trash} tone="danger" label={`Delete the non-English subtitles of ${label(f)}`} busy={busy(r)} disabled={busy(r)}
                  onclick={() => { askError = ''; asking = f; }} /></td>
            </tr>
          {/each}
        </tbody>
      </table>
    </div>
    {#if pages > 1}<Pager bind:page {pages} />{/if}
  {:else}
    <p class="muted">{files.length ? 'Nothing matches.' : `No ${noun} has non-English subtitles.`}</p>
  {/if}
{/if}

<Modal bind:open={() => asking !== null, (v) => { if (!v) asking = null; }} title="Delete non-English subtitles">
  <form onsubmit={remove}>
    {#if asking}
      <p>Delete these subtitles of <strong>{label(asking)}</strong>: {list(asking.remove ?? [])}?</p>
      {#if kept(asking).length}
        <p class="muted small">What stays: {list(kept(asking))}. The picture and sound aren't touched. This can't be undone.</p>
      {:else}
        <p class="warning small">It has no English subtitles, so none will be left. This can't be undone.</p>
      {/if}
      <p class="muted small">A big file can take a few minutes. It goes on when you leave this page.</p>
    {/if}
    {#if askError}<p class="error small" role="alert">{askError}</p>{/if}
    <div class="actions">
      <button type="button" onclick={() => (asking = null)}>Cancel</button>
      <button class="danger" disabled={sending}>Delete subtitles</button>
    </div>
  </form>
</Modal>

<style>
  .filter { width: 100%; max-width: 24rem; margin-bottom: 1rem; }
  td.primary { overflow-wrap: anywhere; }
  td .error { display: block; }
  .num, .act { white-space: nowrap; }
  .num { text-align: right; }
</style>
