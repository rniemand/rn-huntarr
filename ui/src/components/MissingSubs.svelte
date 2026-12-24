<script lang="ts">
  import { untrack } from 'svelte';
  import { getCached, message } from '../lib/api';
  import { bytes } from '../lib/sabnzbd';
  import { gallerySortKey, matches, savedGallerySort, sortGallery } from '../lib/library';
  import { listView } from '../lib/paged.svelte';
  import { pickPage } from '../lib/pick';
  import { Picker } from '../lib/pick.svelte';
  import { fetchSubtitles, job, label, languageKey, languageName, languages, plexNote, savedLanguage, type MissingFile, type MissingReport } from '../lib/subtitles.svelte';
  import { toast } from '../lib/toast.svelte';
  import * as icons from '../lib/icons';
  import IconButton from './IconButton.svelte';
  import LoadError from './LoadError.svelte';
  import Pager from './Pager.svelte';
  import Count from './Count.svelte';
  import { formatCount } from '../lib/count';

  // SUBS-01/02: the downloaded files without subtitles in a language, and fetching them.
  let { id, app }: { id: string; app: 'sonarr' | 'radarr' } = $props();
  const arr = $derived(app === 'sonarr' ? 'Sonarr' : 'Radarr');
  const noun = $derived(app === 'sonarr' ? 'episode file' : 'movie');
  const plural = (n: number, what: string) => `${formatCount(n)} ${what}${n === 1 ? '' : 's'}`;

  let language = $state(savedLanguage());
  let report = $state.raw<MissingReport | null>(null);
  let error = $state('');
  let loading = $state(false);
  const view = untrack(() => listView(`subs ${id}`)); // UI-71; the page is re-created for each id
  let filter = $state(view.query);
  let page = $state(view.page);
  $effect(() => void ([view.query, view.page] = [filter, page]));
  const pageSize = 50;
  let sort = $state(savedGallerySort('missing-subs', { size: true })); // SUBS-15
  $effect(() => localStorage.setItem(gallerySortKey('missing-subs'), sort));

  // SUBS-14: ticked files, on any page, to fetch together
  const picker = new Picker();

  let request = 0; // only the latest answer counts: the language may change while one loads
  export async function load(refresh = false) {
    const mine = ++request;
    loading = true;
    try {
      // SUBS-05: the last list, then checked again
      await getCached<MissingReport>(`/api/instances/${id}/missing-subtitles?language=${language}`, (r) => {
        if (mine === request) [report, error] = [r, ''];
      }, refresh, true);
    } catch (e) {
      if (mine !== request) return;
      if (report) toast(message(e), false);
      else error = message(e);
    } finally {
      if (mine === request) loading = false;
    }
  }
  export const reloading = () => loading;
  let opening = true;
  $effect(() => {
    localStorage.setItem(languageKey, language);
    untrack(() => {
      report = null;
      if (!opening) page = 1;
      opening = false;
      picker.clear();
      load();
    });
  });

  const here = $derived(job.instance === id && job.language === language);
  const got = $derived(new Set(here ? job.outcomes.filter((o) => o.saved).map((o) => o.file.file_id) : [])); // off the list at once
  const files = $derived((report?.files ?? []).filter((f) => !got.has(f.file_id)));
  const shown = $derived(sortGallery(files.filter((f) => matches(`${label(f)} ${f.episode_title ?? ''}`, filter)), sort ? (f) => f.size : undefined, label));
  const pages = $derived(Math.max(1, Math.ceil(shown.length / pageSize)));
  const paged = $derived(shown.slice((Math.min(page, pages) - 1) * pageSize, Math.min(page, pages) * pageSize));
  const picked = $derived(files.filter((f) => picker.ids.has(f.file_id)));
  const pageIds = $derived(paged.map((f) => f.file_id));
  const cantFetch = $derived(job.running || (app === 'radarr' && !report?.open_subtitles));
  const busyWith = $derived(here && job.running ? job.outcomes.length : -1);
  let current = $state(0); // the one file a row's button is fetching

  const list = (codes: string[]) => codes.map((c) => (c ? languageName(c) : 'unlabelled file')).join(', ');
  const has = (f: MissingFile) => (f.embedded === null ? `Not analysed by ${arr}` : list([...new Set([...f.embedded, ...f.local])]) || 'None');
  const fits = { exact: 'made for this file', release: 'same release', title: 'other release: check the timing' };

  async function run(which: MissingFile[]) {
    current = which.length === 1 ? which[0].file_id : 0;
    if (report && got.size) report = { ...report, files }; // a new run forgets the last one's: those fetched stay off the list
    await fetchSubtitles(id, language, which);
    current = 0;
    const tried = new Set(job.outcomes.map((o) => o.file.file_id));
    picker.ids = new Set([...picker.ids].filter((k) => !tried.has(k))); // those not reached when it stopped stay ticked
    const n = job.outcomes.filter((o) => o.saved).length;
    if (which.length > 1) toast(`Fetched ${formatCount(n)} of ${plural(which.length, 'subtitle')}.${job.stopped ? ` ${job.stopped}` : ''}`, !job.stopped);
    else if (n) toast(`Saved ${job.outcomes[0].saved} (${fits[job.outcomes[0].match!]}).${plexNote(job.outcomes[0].plex)}`);
    else toast(`${label(which[0])}: ${job.outcomes[0]?.error}`, false);
  }
</script>

<div class="controls">
  <label class="inline small">Language
    <select bind:value={language} disabled={job.running}>
      {#each languages as [code, name] (code)}<option value={code}>{name}</option>{/each}
    </select>
  </label>
  {#if report}
    <input type="search" placeholder={app === 'sonarr' ? 'Filter shows and episodes' : 'Filter movies'} aria-label="Filter the list" bind:value={filter} oninput={() => (page = 1)} />
    <select aria-label="Sort the list" bind:value={sort} onchange={() => (page = 1)}>
      <option value="">A–Z</option>
      <option value="size">Largest first</option>
    </select>
    <span class="actions">
      {#if job.running && job.total > 1}
        <button type="button" onclick={() => (job.cancelled = true)} disabled={job.cancelled}>{job.cancelled ? 'Stopping…' : 'Stop'}</button>
      {:else}
        <button type="button" class="primary" disabled={cantFetch || !shown.length} onclick={() => run(shown)}>
          {filter.trim() ? `Fetch the ${formatCount(shown.length)} shown` : `Fetch all ${formatCount(shown.length)}`}</button>
      {/if}
    </span>
  {/if}
</div>

{#if error}
  <LoadError text={error} />
{:else if !report}
  <div class="skeleton" role="status" aria-label="Checking subtitles"></div>
{:else}
  {#if !report.open_subtitles}
    <p class={app === 'radarr' ? 'warning small' : 'muted small'}>{app === 'radarr' ? 'Movie subtitles come from OpenSubtitles.com, with a free account.' : 'Subtitles come from Gestdown. A free OpenSubtitles.com account finds more.'}
      <a href="/settings#open_subtitles_api_key">Set it up in Settings → Subtitles</a>.</p>
  {/if}
  {#if report.unseen}
    <p class="warning small">RnHuntarr can't see the folders of {plural(report.unseen, noun)}, so only embedded subtitles were checked for {report.unseen === 1 ? 'it' : 'those'}. {report.unseen_help} Saving subtitles there needs it read-write.</p>
  {/if}

  {#if here && job.total > 1}
    <div class="card run">
      {#if job.running}
        <p class="small" role="status">Fetching <Count n={Math.min(busyWith + 1, job.total)} /> of <Count n={job.total} />… This goes on while you use other pages, as long as RnHuntarr stays open here.</p>
        <progress max={job.total} value={busyWith} aria-label="Subtitles fetched"></progress>
      {:else}
        <p class="small" role="status"><Count n={job.outcomes.filter((o) => o.saved).length} /> fetched, <Count n={job.outcomes.filter((o) => o.error).length} /> not, of <Count n={job.total} />.{#if job.stopped} <strong>Stopped: {job.stopped}</strong>{/if}</p>
      {/if}
      {#if job.outcomes.length}
        <details>
          <summary class="small">Results</summary>
          <ul class="small">
            {#each job.outcomes as o (o.file.file_id)}
              <li><strong>{label(o.file)}</strong> <span class={o.saved ? 'muted' : 'error'}>{o.saved ? `${o.source}, ${fits[o.match!]}.${plexNote(o.plex)}` : o.error}</span></li>
            {/each}
          </ul>
        </details>
      {/if}
    </div>
  {/if}

  <p class="muted small" role="status">{filter.trim() ? `${formatCount(shown.length)} of ` : ''}{plural(files.length, noun)} without {languageName(language)} subtitles · <Count n={report.checked} /> checked{loading ? ' · checking again…' : ''}</p>
  {#if picked.length}
    <div class="bulk" role="toolbar" aria-label={`Selected ${noun}s`}>
      <strong class="small" role="status"><Count n={picked.length} /> selected</strong>
      <IconButton labelled icon={icons.subtitles} text="Fetch" label={`Fetch ${languageName(language)} subtitles for the selected ${noun}s`} disabled={cantFetch} onclick={() => run(picked)} />
      <button type="button" class="link small" onclick={() => picker.clear()}>Clear selection</button>
    </div>
  {/if}
  {#if shown.length}
    <div class="table-wrap">
      <table class="small stack">
        <thead><tr><th class="tick"><input type="checkbox" checked={pageIds.every((k) => picker.ids.has(k))}
          onclick={() => (picker.ids = pickPage(picker.ids, pageIds))} aria-label={`Select the ${noun}s on this page`} /></th><th>{app === 'sonarr' ? 'Episode' : 'Movie'}</th><th>Audio</th><th>Subtitles</th><th class="num">Size</th><th class="act" aria-label="Actions"></th></tr></thead>
        <tbody>
          {#each paged as f (f.file_id)}
            <tr aria-busy={current === f.file_id}>
              <td class="tick"><input type="checkbox" checked={picker.ids.has(f.file_id)} onclick={(e) => picker.pick(shown.map((x) => x.file_id), f.file_id, e.shiftKey)} aria-label={`Select ${label(f)}`} /></td>
              <td class="primary"><a href={`/${app}/${id}/${f.media_id}${app === 'sonarr' ? `/${f.season}` : ''}`} title={f.name}>{label(f)}</a>
                {#if f.episode_title}<span class="muted">{f.episode_title}</span>{/if}</td>
              <td data-label="Audio">{list(f.audio) || '—'}</td>
              <td data-label="Subtitles" class="muted">{has(f)}</td>
              <td data-label="Size" class="num">{bytes(f.size)}</td>
              <td class="act"><IconButton icon={icons.subtitles} text="Fetch" label={`Fetch ${languageName(language)} subtitles for ${label(f)}`} busy={current === f.file_id} disabled={cantFetch} onclick={() => run([f])} /></td>
            </tr>
          {/each}
        </tbody>
      </table>
    </div>
    {#if pages > 1}<Pager bind:page {pages} />{/if}
  {:else}
    <p class="muted">{#if files.length}Nothing matches. <button type="button" class="link" onclick={() => (filter = '')}>Clear the filter</button>{:else}{`Every ${noun} has ${languageName(language)} subtitles.`}{/if}</p>
  {/if}
{/if}

<style>
  .controls { display: flex; flex-wrap: wrap; align-items: center; gap: 0.5rem 1rem; margin-bottom: 1rem; }
  .controls input[type='search'] { flex: 1 1 12rem; min-width: 0; max-width: 24rem; }
  .controls .actions { margin: 0 0 0 auto; }
  .run p { margin: 0 0 0.5rem; }
  .run progress { width: 100%; }
  .run summary { cursor: pointer; }
  .run ul { max-height: 16rem; overflow: auto; margin: 0.5rem 0 0; padding-left: 1.1rem; }
  td.primary { overflow-wrap: anywhere; }
  .tick { width: 1%; }
  .num { text-align: right; white-space: nowrap; }
</style>
