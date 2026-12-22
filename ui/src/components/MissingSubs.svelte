<script module lang="ts">
  const filters: Record<string, string> = {}; // kept while the app is open, so coming back from an item keeps the search
  const languageKey = 'rn-huntarr.subtitles.language';
  const codes = ['ar', 'bg', 'cs', 'da', 'de', 'el', 'en', 'es', 'et', 'fi', 'fr', 'he', 'hi', 'hr', 'hu', 'id', 'it', 'ja', 'ko', 'lt', 'lv', 'nl', 'no', 'pl', 'pt',
    'ro', 'ru', 'sk', 'sl', 'sr', 'sv', 'th', 'tr', 'uk', 'vi', 'zh'];
  const display = new Intl.DisplayNames(['en'], { type: 'language', fallback: 'code' });
  const languageName = (code: string) => {
    try {
      return display.of(code) ?? code;
    } catch {
      return code; // an *arr's own words
    }
  };
  const languages = codes.map((c) => [c, languageName(c)]).sort((a, b) => a[1].localeCompare(b[1]));
</script>

<script lang="ts">
  import { untrack } from 'svelte';
  import { get, message } from '../lib/api';
  import { bytes } from '../lib/sabnzbd';
  import { matches } from '../lib/library';
  import { fetchSubtitles, job, label, type MissingFile, type MissingReport } from '../lib/subtitles.svelte';
  import { toast } from '../lib/toast.svelte';
  import * as icons from '../lib/icons';
  import IconButton from './IconButton.svelte';
  import LoadError from './LoadError.svelte';
  import Pager from './Pager.svelte';

  // SUBS-01/02: the downloaded files without subtitles in a language, and fetching them.
  let { id, app }: { id: string; app: 'sonarr' | 'radarr' } = $props();
  const arr = $derived(app === 'sonarr' ? 'Sonarr' : 'Radarr');
  const noun = $derived(app === 'sonarr' ? 'episode file' : 'movie');
  const plural = (n: number, what: string) => `${n} ${what}${n === 1 ? '' : 's'}`;

  const saved = localStorage.getItem(languageKey) ?? 'en';
  let language = $state(codes.includes(saved) ? saved : 'en');
  let report = $state.raw<MissingReport | null>(null);
  let error = $state('');
  let loading = $state(false);
  let filter = $state(untrack(() => filters[id] ?? '')); // the page is re-created for each id
  $effect(() => {
    filters[id] = filter;
  });
  let page = $state(1);
  const pageSize = 50;

  let request = 0; // only the latest answer counts: the language may change while one loads
  export async function load(refresh = false) {
    const mine = ++request;
    loading = true;
    try {
      const r = await get<MissingReport>(`/api/instances/${id}/missing-subtitles?language=${language}${refresh ? '&refresh=true' : ''}`);
      if (mine === request) [report, error] = [r, ''];
    } catch (e) {
      if (mine !== request) return;
      if (report) toast(message(e), false);
      else error = message(e);
    } finally {
      if (mine === request) loading = false;
    }
  }
  export const reloading = () => loading;
  $effect(() => {
    localStorage.setItem(languageKey, language);
    untrack(() => {
      report = null;
      page = 1;
      load();
    });
  });

  const here = $derived(job.instance === id && job.language === language);
  const got = $derived(new Set(here ? job.outcomes.filter((o) => o.saved).map((o) => o.file.file_id) : [])); // off the list at once
  const files = $derived((report?.files ?? []).filter((f) => !got.has(f.file_id)));
  const shown = $derived(files.filter((f) => matches(`${label(f)} ${f.episode_title ?? ''}`, filter)));
  const pages = $derived(Math.max(1, Math.ceil(shown.length / pageSize)));
  const paged = $derived(shown.slice((Math.min(page, pages) - 1) * pageSize, Math.min(page, pages) * pageSize));
  const busyWith = $derived(here && job.running ? job.outcomes.length : -1);
  let current = $state(0); // the one file a row's button is fetching

  const list = (codes: string[]) => codes.map((c) => (c ? languageName(c) : 'unlabelled file')).join(', ');
  const has = (f: MissingFile) => (f.embedded === null ? `Not analysed by ${arr}` : list([...new Set([...f.embedded, ...f.local])]) || 'None');
  const fits = { exact: 'made for this file', release: 'same release', title: 'other release: check the timing' };

  async function run(which: MissingFile[]) {
    current = which.length === 1 ? which[0].file_id : 0;
    await fetchSubtitles(id, language, which);
    current = 0;
    const n = job.outcomes.filter((o) => o.saved).length;
    if (which.length > 1) toast(`Fetched ${n} of ${plural(which.length, 'subtitle')}.${job.stopped ? ` ${job.stopped}` : ''}`, !job.stopped);
    else if (n) toast(`Saved ${job.outcomes[0].saved} (${fits[job.outcomes[0].match!]}).`);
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
    <span class="actions">
      {#if job.running && job.total > 1}
        <button type="button" onclick={() => (job.cancelled = true)} disabled={job.cancelled}>{job.cancelled ? 'Stopping…' : 'Stop'}</button>
      {:else}
        <button type="button" class="primary" disabled={job.running || !shown.length || (app === 'radarr' && !report.open_subtitles)} onclick={() => run(shown)}>
          {filter.trim() ? `Fetch the ${shown.length} shown` : `Fetch all ${shown.length}`}</button>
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
        <p class="small" role="status">Fetching {Math.min(busyWith + 1, job.total)} of {job.total}… This goes on while you use other pages, as long as RnHuntarr stays open here.</p>
        <progress max={job.total} value={busyWith} aria-label="Subtitles fetched"></progress>
      {:else}
        <p class="small" role="status">{job.outcomes.filter((o) => o.saved).length} fetched, {job.outcomes.filter((o) => o.error).length} not, of {job.total}.{#if job.stopped} <strong>Stopped: {job.stopped}</strong>{/if}</p>
      {/if}
      {#if job.outcomes.length}
        <details>
          <summary class="small">Results</summary>
          <ul class="small">
            {#each job.outcomes as o (o.file.file_id)}
              <li><strong>{label(o.file)}</strong> <span class={o.saved ? 'muted' : 'error'}>{o.saved ? `${o.source}, ${fits[o.match!]}` : o.error}</span></li>
            {/each}
          </ul>
        </details>
      {/if}
    </div>
  {/if}

  <p class="muted small" role="status">{filter.trim() ? `${shown.length} of ` : ''}{plural(files.length, noun)} without {languageName(language)} subtitles · {report.checked} checked</p>
  {#if shown.length}
    <div class="table-wrap">
      <table class="small stack">
        <thead><tr><th>{app === 'sonarr' ? 'Episode' : 'Movie'}</th><th>Audio</th><th>Subtitles</th><th class="num">Size</th><th class="act" aria-label="Actions"></th></tr></thead>
        <tbody>
          {#each paged as f (f.file_id)}
            <tr aria-busy={current === f.file_id}>
              <td class="primary"><a href={`/${app}/${id}/${f.media_id}${app === 'sonarr' ? `/${f.season}` : ''}`} title={f.name}>{label(f)}</a>
                {#if f.episode_title}<span class="muted">{f.episode_title}</span>{/if}</td>
              <td data-label="Audio">{list(f.audio) || '—'}</td>
              <td data-label="Subtitles" class="muted">{has(f)}</td>
              <td data-label="Size" class="num">{bytes(f.size)}</td>
              <td class="act"><IconButton icon={icons.subtitles} text="Fetch" label={`Fetch ${languageName(language)} subtitles for ${label(f)}`} busy={current === f.file_id}
                disabled={job.running || (app === 'radarr' && !report.open_subtitles)} onclick={() => run([f])} /></td>
            </tr>
          {/each}
        </tbody>
      </table>
    </div>
    {#if pages > 1}<Pager bind:page {pages} />{/if}
  {:else}
    <p class="muted">{files.length ? 'Nothing matches.' : `Every ${noun} has ${languageName(language)} subtitles.`}</p>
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
  .num { text-align: right; white-space: nowrap; }
</style>
