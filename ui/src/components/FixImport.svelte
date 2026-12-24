<script lang="ts">
  import { onDestroy, untrack } from 'svelte';
  import { get, message, post } from '../lib/api';
  import { findTitles } from '../lib/library';
  import { choice, describe, lacks, startTicked, toggleEpisode, type App, type Episode, type ImportFile, type ImportItem } from '../lib/manualImport';
  import { bytes } from '../lib/sabnzbd';
  import { appTitles, type InstanceStatus } from '../lib/settings';
  import { toast } from '../lib/toast.svelte';
  import Count from './Count.svelte';
  import { formatCount } from '../lib/count';
  import LoadError from './LoadError.svelte';

  // HOME-13: the content of the Fix import modal: a stuck download's files, what the *arr takes each for, and importing them anyway.
  let { instance, download, close }: { instance: InstanceStatus; download: { title: string; download_id: string }; close: () => void } = $props();
  const app = untrack(() => instance.app as App);
  const arr = appTitles[app];
  const id = untrack(() => instance.instance_id);
  const base = `/api/instances/${id}`;
  const noun = { sonarr: 'show', radarr: 'movie', lidarr: 'artist' }[app];
  const download_id = untrack(() => download.download_id);

  let files = $state.raw<ImportFile[] | null>(null);
  let qualities = $state.raw<ImportItem[]>([]);
  let ticked = $state.raw(new Set<string>());
  let error = $state('');
  let busy = $state('');
  let open = true;
  onDestroy(() => (open = false)); // closed while importing: the message still comes, but another dialog may be open by then
  const chosen = $derived((files ?? []).filter((f) => ticked.has(f.path)));
  const unready = $derived(chosen.filter((f) => lacks(app, f)));

  async function load() {
    [files, error] = [null, ''];
    try {
      const d = await get<{ files: ImportFile[]; qualities: ImportItem[] }>(`${base}/manual-import?download_id=${encodeURIComponent(download_id)}`);
      ticked = new Set(startTicked(app, d.files));
      [files, qualities] = [d.files, d.qualities];
    } catch (e) {
      error = message(e);
    }
  }
  load();

  const swap = (rows: ImportFile[]) => (files = files?.map((f) => rows.find((r) => r.path === f.path) ?? f) ?? null);
  function tick(path: string) {
    const next = new Set(ticked);
    if (!next.delete(path)) next.add(path);
    ticked = next;
  }
  const setQuality = (q: number) => swap(chosen.map((f) => ({ ...f, quality_id: q, quality: qualities.find((x) => x.id === q)?.title ?? f.quality })));

  // Another show, movie or album for the ticked files, from the library
  let picking = $state(false);
  let titles = $state.raw<ImportItem[] | null>(null); // the shows, movies or artists; once an artist is picked, its albums
  let artist = $state.raw<ImportItem | null>(null);
  let query = $state('');
  const found = $derived(findTitles(titles ?? [], query).slice(0, 30));
  async function list(path: string) {
    [titles, query, error] = [null, '', ''];
    try {
      const all = await get<{ id: number; title?: string; artist_name?: string; year?: number }[]>(path);
      titles = all.map((x) => ({ id: x.id, title: x.title ?? x.artist_name ?? '', year: x.year ?? 0 }));
    } catch (e) {
      [error, picking] = [message(e), false];
    }
  }
  const focus = (el: HTMLElement) => el.focus(); // autofocus leaves the cursor on the button just pressed
  function startPicking() {
    [picking, artist] = [true, null];
    list(`${base}/${{ sonarr: 'series', radarr: 'movies', lidarr: 'artists' }[app]}`);
  }
  async function pick(t: ImportItem) {
    if (app === 'lidarr' && !artist) {
      artist = t;
      return list(`${base}/artists/${t.id}/albums`);
    }
    const [item, album] = artist ? [artist, t] : [t, null];
    picking = false;
    busy = `${arr} is reading the files again…`;
    error = '';
    try {
      swap(await post<ImportFile[]>(`${base}/manual-import/match`, { download_id, files: chosen.map((f) => ({ path: f.path, item_id: item.id, album_id: album?.id ?? null, quality_id: f.quality_id || null })) }));
    } catch (e) {
      error = message(e);
    } finally {
      busy = '';
    }
  }

  // A file's episodes, by hand
  let editing = $state('');
  let season = $state(1);
  let episodes = $state.raw<Record<number, Episode[]>>({}); // by show
  async function edit(f: ImportFile) {
    editing = editing === f.path ? '' : f.path;
    if (!editing || !f.item) return;
    const show = f.item.id;
    try {
      if (!episodes[show]) episodes = { ...episodes, [show]: await get<Episode[]>(`${base}/series/${show}/episodes`) };
      season = f.episodes[0]?.season_number ?? episodes[show].find((e) => e.season_number > 0)?.season_number ?? 0;
    } catch (e) {
      [error, editing] = [message(e), ''];
    }
  }

  async function run(event: SubmitEvent) {
    event.preventDefault();
    busy = `${arr} is importing…`;
    error = '';
    try {
      const r = await post<{ imported: number | null; of: number; running: boolean }>(`${base}/manual-import`, { download_id, files: chosen.map(choice) });
      const count = (n: number) => `${formatCount(n)} ${n === 1 ? 'file' : 'files'}`;
      if (r.running) toast(`${arr} is still importing ${count(r.of)}; the queue shows when it's done.`);
      else if (r.imported === null) toast(`${arr} has finished; the queue shows whether it worked.`);
      else if (r.imported >= r.of) toast(`${arr} imported ${count(r.of)}.`);
      else {
        const short = `${arr} imported ${formatCount(r.imported)} of ${count(r.of)}. Its log says why.`;
        if (!open) return toast(short, false);
        await load();
        error ||= short;
        return;
      }
      if (open) close();
    } catch (e) {
      if (open) error = message(e);
      else toast(message(e), false);
    } finally {
      busy = '';
    }
  }
</script>

<form onsubmit={run}>
  <p class="muted small title">{download.title}</p>
  {#if error && !files}<LoadError small text={error} retry={load} />{:else if error}<p class="error small" role="alert">{error}</p>{/if}
  {#if !files}
    {#if !error}<p class="muted small" role="status"><span class="spinner" aria-hidden="true"></span> {arr} is reading the files. A large download can take a minute.</p>{/if}
  {:else if !files.length}
    <p>{arr} finds no files for this download. It may have been imported or moved already, or {arr} can't see the folder it was downloaded to.</p>
  {:else}
    <div class="bulk">
      <strong class="small"><Count n={chosen.length} /> of <Count n={files.length} /> ticked</strong>
      <button type="button" disabled={!chosen.length || !!busy} onclick={startPicking}>{app === 'lidarr' ? 'Set album' : `Set ${noun}`}</button>
      <label class="small">Quality
        <select disabled={!chosen.length || !!busy} value={chosen.length && chosen.every((f) => f.quality_id === chosen[0].quality_id) ? chosen[0].quality_id : -1}
          onchange={(e) => setQuality(Number(e.currentTarget.value))}>
          <option value={-1} disabled>Various</option>
          {#each qualities as q (q.id)}<option value={q.id}>{q.title}</option>{/each}
        </select>
      </label>
    </div>
    {#if picking}
      <div class="picker">
        <label>{artist ? `Album by ${artist.title}` : `Find the ${noun} in your library`}
          {#key artist}<input type="search" bind:value={query} use:focus onkeydown={(e) => { if (e.key === 'Enter') { e.preventDefault(); if (found[0] && query.trim()) pick(found[0]); } }} />{/key}
        </label>
        {#if !titles}<p class="muted small" role="status">Loading…</p>
        {:else}
          <ul>
            {#each found as t (t.id)}<li><button type="button" class="link" onclick={() => pick(t)}>{t.title}{t.year ? ` (${t.year})` : ''}</button></li>
            {:else}<li class="muted small">Not in your library. Add it first, from the Search tab.</li>{/each}
          </ul>
        {/if}
        <button type="button" onclick={() => (picking = false)}>Back</button>
      </div>
    {/if}
    <ul class="files">
      {#each files as f (f.path)}
        {@const what = describe(app, f)}
        {@const need = lacks(app, f)}
        <li>
          <input type="checkbox" checked={ticked.has(f.path)} disabled={!!busy} onchange={() => tick(f.path)} aria-label={`Import ${f.name}`} />
          <div class="file">
            <span class="name" title={f.path}>{f.name}</span>
            <span class="small">{#if what}{what}{/if}{#if need}{#if what}{' · '}{/if}<span class="need">needs {need}</span>{/if}
              {#if app === 'sonarr' && f.item}<button type="button" class="link small" disabled={!!busy} aria-expanded={editing === f.path} onclick={() => edit(f)}>{editing === f.path ? 'Done' : 'Choose episodes'}</button>{/if}</span>
            <span class="muted small">{[bytes(f.size), f.quality, f.languages.join(', ')].filter(Boolean).join(' · ')}</span>
            {#each f.reasons as r (r)}<span class="small reason">{r}</span>{/each}
            {#if editing === f.path && f.item && episodes[f.item.id]}
              {@const all = episodes[f.item.id]}
              <div class="episodes">
                <select aria-label="Season" bind:value={season}>
                  {#each [...new Set(all.map((e) => e.season_number))] as s (s)}<option value={s}>{s ? `Season ${s}` : 'Specials'}</option>{/each}
                </select>
                <div class="list">
                  {#each all.filter((e) => e.season_number === season) as e (e.id)}
                    <label class="check small"><input type="checkbox" checked={f.episodes.some((x) => x.id === e.id)}
                      onchange={() => swap([{ ...f, episodes: toggleEpisode(f.episodes, e) }])} /> {e.episode_number}. {e.title ?? ''}</label>
                  {/each}
                </div>
              </div>
            {/if}
          </div>
        </li>
      {/each}
    </ul>
    <p class="muted small">The ticked files are imported even if {arr} gives a reason against it. {unready.length ? `${unready.length === 1 ? 'One ticked file isn’t' : `${formatCount(unready.length)} ticked files aren’t`} ready yet: set what's missing, or untick.` : ''}</p>
  {/if}
  <div class="actions">
    {#if busy}<span class="muted small" role="status"><span class="spinner" aria-hidden="true"></span> {busy}</span>{/if}
    <button type="button" onclick={close}>{busy ? 'Close' : 'Cancel'}</button>
    <button class="primary" disabled={!chosen.length || !!unready.length || !!busy || picking}>Import{chosen.length ? ` ${formatCount(chosen.length)} ${chosen.length === 1 ? 'file' : 'files'}` : ''}</button>
  </div>
</form>

<style>
  .title, .name { overflow-wrap: anywhere; }
  .bulk label { display: flex; flex-direction: row; align-items: center; gap: 0.4rem; }
  .picker { border: 1px solid var(--border); border-radius: var(--radius-sm); padding: 0.75rem; margin-bottom: 0.75rem; }
  .picker ul { list-style: none; margin: 0.5rem 0; padding: 0; max-height: 14rem; overflow: auto; }
  .picker li { padding: 0.25rem 0; }
  .files { list-style: none; margin: 0; padding: 0; max-height: 50vh; overflow: auto; }
  .files > li { display: flex; gap: 0.75rem; padding: 0.6rem 0.25rem; border-bottom: 1px solid var(--border); }
  .files > li > input { flex: none; margin-top: 0.2rem; }
  .file { display: flex; flex-direction: column; gap: 0.15rem; min-width: 0; flex: 1; }
  .name { font-weight: 600; }
  .need, .reason { color: var(--warning); }
  .episodes { display: flex; flex-direction: column; align-items: flex-start; gap: 0.4rem; margin-top: 0.35rem; }
  .list { display: grid; grid-template-columns: repeat(auto-fill, minmax(14rem, 1fr)); gap: 0.2rem 0.75rem; width: 100%; max-height: 14rem; overflow: auto; }
</style>
