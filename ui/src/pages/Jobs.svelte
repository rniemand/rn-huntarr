<script lang="ts">
  import LoadError from '../components/LoadError.svelte';
  import { onDestroy } from 'svelte';
  import { api, get, post, message } from '../lib/api';
  import { loadEncoding, type EncodeJob, type EncodeQueue } from '../lib/encoding.svelte';
  import { poller } from '../lib/poll';
  import { copyText, toast } from '../lib/toast.svelte';
  import { bytes } from '../lib/sabnzbd';
  import * as icons from '../lib/icons';
  import IconButton from '../components/IconButton.svelte';
  import Modal from '../components/Modal.svelte';
  import Pager from '../components/Pager.svelte';
  import Tabs from '../components/Tabs.svelte';

  // ENC-16: Queue (the default), History (the finished files) and Reporting tabs.
  const tabs = [['queue', 'Queue'], ['history', 'History'], ['reporting', 'Reporting']] as const;
  let tab = $state<(typeof tabs)[number][0]>('queue');

  // ENC-16: Music Compression: space saved by encoding music, from the sizes logged for each encoded file. Loaded each time
  // the tab opens.
  let report = $state<{ files: number; size_before: number; size_after: number; saved: number } | null>(null);
  let reportError = $state('');
  $effect(() => {
    if (tab !== 'reporting') return;
    get<NonNullable<typeof report>>('/api/encoding/reports/music-compression').then((r) => ([report, reportError] = [r, '']))
      .catch((e) => (reportError = message(e)));
  });
  const percent = (r: NonNullable<typeof report>) => (r.size_before ? Math.round((r.saved / r.size_before) * 1000) / 10 : 0);

  // ENC-07: the job queue (files to encode, and SUBS-08: to remove subtitles or audio from): what's running and waiting (pause, resume, cancel all), then the latest finished files,
  // where an encoded file with a backup can be restored (ENC-05).
  let queue = $state<EncodeQueue | null>(null);
  let error = $state('');
  let busy = $state(false);
  let cancelling = $state(false);

  // ENC-12: both lists are paged on the server; a page past the end (the queue shrinking) goes back to the last one.
  const queueSizes = [10, 20, 50];
  const queueSizeKey = 'rn-huntarr.encoder.queue-size';
  let queueSize = $state(queueSizes.find((n) => n === Number(localStorage.getItem(queueSizeKey))) ?? 10);
  let activePage = $state(1);
  let recentPage = $state(1);
  const pagesOf = (n: number) => Math.max(1, Math.ceil(n / queueSize));
  const load = () => loadEncoding(queueSize, activePage, recentPage).then((q) => {
    queue = q;
    error = '';
    activePage = Math.min(activePage, pagesOf(q.queued + q.running + q.held));
    recentPage = Math.min(recentPage, pagesOf(q.finished));
  }).catch((e) => (error = message(e)));
  $effect(() => { activePage; recentPage; queueSize; load(); }); // a page change loads at once
  const poll = poller(load, () => (queue?.running ? 1000 : 3000)); // ENC-10: quicker while a file encodes, for its progress bar

  onDestroy(poll.start());

  async function act(fn: () => Promise<unknown>, done?: (r: any) => string) {
    busy = true;
    try {
      const r = await fn();
      if (done) toast(done(r));
    } catch (e) {
      toast(message(e), false);
    } finally {
      busy = false;
      hTick++;
      await load();
    }
  }

  function cancelAll(e: SubmitEvent) {
    e.preventDefault();
    cancelling = false;
    act(() => post<{ cancelled: number }>('/api/encoding/cancel'), (r) => `Cancelled ${r.cancelled} waiting ${r.cancelled === 1 ? 'job' : 'jobs'}.`);
  }

  // ENC-13: "1 h 5 min", "12 min", "40 s"
  const eta = (s: number) => (s >= 3600 ? `${Math.floor(s / 3600)} h ${Math.floor((s % 3600) / 60)} min` : s >= 60 ? `${Math.ceil(s / 60)} min` : `${s} s`);
  const file = (path: string) => path.split(/[\\/]/).pop() ?? path;
  const folder = (path: string) => path.split(/[\\/]/).slice(-2, -1)[0] ?? '';
  const when = (iso: string | null) => (iso ? new Date(iso).toLocaleString([], { dateStyle: 'medium', timeStyle: 'short' }) : '');
  const tone: Record<EncodeJob['status'], string> = { queued: 'muted', running: 'warn', done: 'good', skipped: 'muted', failed: 'bad', cancelled: 'muted', restored: 'muted', held: 'warn' };
  const label: Record<EncodeJob['status'], string> = { queued: 'Queued', running: 'Encoding', done: 'Encoded', skipped: 'Skipped', failed: 'Failed', cancelled: 'Cancelled', restored: 'Restored', held: 'Held' };
  const isRemoval = (j: EncodeJob) => j.format === 'subtitles' || j.format === 'audio';
  const labelOf = (j: EncodeJob) => (!isRemoval(j) ? label[j.status] : j.status === 'running' ? `Removing ${j.format}` : j.status === 'done' ? 'Done' : label[j.status]);
  // The library page a file came from: its Lidarr album, Sonarr season (VENC-02: album_id is the season) or Radarr movie.
  const pageOf = (j: EncodeJob) => j.app === 'radarr' ? `/radarr/${j.instance_id}/${j.artist_id}` : `/${j.app}/${j.instance_id}/${j.artist_id}/${j.album_id}`;
  const jobLabel = (j: EncodeJob) => (isRemoval(j) ? `Remove non-English ${j.format}` : j.app === 'lidarr' ? `Encode to ${j.format.toUpperCase()} ${j.quality}` : `Encode to ${j.quality} (${j.format.toUpperCase()})`);

  // VENC-08: a waiting file's place among all waiting files (the running one is first on page 1), to move it there.
  const total = $derived(queue ? queue.queued + queue.running + queue.held : 0);
  const waitingIndex = (j: EncodeJob) => (activePage - 1) * queueSize + (queue?.active.indexOf(j) ?? 0) - (queue?.running ?? 0);
  const move = (j: EncodeJob, index: number) => act(() => post(`/api/encoding/jobs/${j.id}/move`, { index }));
  let dragging = $state<EncodeJob | null>(null);
  let over = $state<number | null>(null);
  function drop(target: EncodeJob) {
    const from = dragging;
    (dragging = null), (over = null);
    if (from && from.id !== target.id) move(from, waitingIndex(target));
  }

  // ENC-20: the History tab: finished files, filtered, sorted and paged on the server. Loads again when the count of finished
  // files changes (the queue's poll) and after an action.
  type HistoryColumn = 'file' | 'status' | 'before' | 'after' | 'saved' | 'finished';
  const historySizes = [10, 25, 50, 100];
  const historySizeKey = 'rn-huntarr.encoder.history-size';
  let history = $state<{ total: number; items: EncodeJob[] } | null>(null);
  let historyError = $state('');
  let hFilter = $state('');
  let hStatus = $state('');
  let hSort = $state<HistoryColumn>('finished');
  let hDesc = $state(true);
  let hPage = $state(1);
  let hSize = $state(historySizes.includes(Number(localStorage.getItem(historySizeKey))) ? Number(localStorage.getItem(historySizeKey)) : 25);
  let hTick = $state(0);
  let hSeq = 0;
  $effect(() => {
    if (tab !== 'history') return;
    const url = `/api/encoding/history?page=${hPage}&size=${hSize}&sort=${hSort}&desc=${hDesc}&status=${hStatus}&q=${encodeURIComponent(hFilter.trim())}`;
    void queue?.finished, hTick;
    const seq = ++hSeq; // a slow answer to an older filter doesn't overwrite a newer one
    get<{ total: number; items: EncodeJob[] }>(url).then((h) => {
      if (seq !== hSeq) return;
      [history, historyError] = [h, ''];
      hPage = Math.min(hPage, Math.max(1, Math.ceil(h.total / hSize)));
    }).catch((e) => seq === hSeq && (historyError = message(e)));
  });
  function sortHistory(column: HistoryColumn) {
    hDesc = hSort === column ? !hDesc : column !== 'file' && column !== 'status'; // numbers and dates: biggest/newest first
    hSort = column;
    hPage = 1;
  }
  const ariaSort = (column: HistoryColumn) => (hSort !== column ? 'none' : hDesc ? 'descending' : 'ascending');
  const saved = (j: EncodeJob) => {
    if (!j.size_before || j.size_after === null) return '';
    const d = j.size_before - j.size_after;
    const pct = Math.round((Math.abs(d) / j.size_before) * 1000) / 10;
    return d < 0 ? `${bytes(-d)} more (+${pct}%)` : `${bytes(d)} (${pct}%)`;
  };
</script>

<!-- ENC-09: the command line, folded away under the file name. -->
{#snippet command(j: EncodeJob)}
  {#if j.command}
    {@const tool = j.command.split(' ')[0]}
    <details class="cmd"><summary class="muted">{tool} command</summary><code>{j.command}</code>
      <button type="button" class="small" onclick={() => copyText(j.command!, `Copied the ${tool} command.`)}>Copy</button></details><!-- ENC-24 -->
  {/if}
{/snippet}

<div class="page-head">
  <h1>Jobs</h1>
  <span class="tools"><IconButton plain icon={icons.settings} text="Encoding settings" label="Open the encoding settings" href="/settings#encoding" sameTab /></span><!-- ENC-22 -->
</div>

{#if error && !queue}
  <LoadError text={error} />
{:else if !queue}
  <div class="skeleton" role="status" aria-label="Loading"></div>
{:else}
  {#if !queue.enabled && !queue.sonarr && !queue.radarr}
    <p class="muted small">Encoding is off, so nothing is encoded. Turn it on in <a href="/settings#encoding">Settings → Encoding</a>.</p>
  {/if}
  <Tabs {tabs} bind:active={tab} label="Jobs" prefix="enc-" counts={{ queue: total, history: queue.finished }} />

  <div role="tabpanel" id={`enc-panel-${tab}`} aria-labelledby={`enc-tab-${tab}`}>
  {#if tab === 'queue'}
  <section class="card">
    <div class="head">
      <span class="muted small" role="status">
        {total} {total === 1 ? 'job' : 'jobs'}{queue.held ? ` (${queue.held} held)` : ''}{queue.paused ? ' · paused' : ''}
      </span>
      <div class="actions">
        {#if queue.paused}
          <button type="button" class="primary" disabled={busy} onclick={() => act(() => post('/api/encoding/resume'))}>Resume</button>
        {:else}
          <button type="button" disabled={busy} onclick={() => act(() => post('/api/encoding/pause'))}>Pause</button>
        {/if}
        <button type="button" class="danger" disabled={busy || total === 0} onclick={() => (cancelling = true)}>Cancel all</button>
      </div>
    </div>
    {#if queue.paused}<p class="muted small">Paused: what runs now finishes, the rest wait until you resume.</p>
    {:else if queue.low_memory}<p class="muted small">There isn't enough free memory, or there are too few threads left, to encode another file at the same time. The next one waits.</p>{/if}
    {#if queue.active.length === 0}
      <p class="muted small">No jobs. Encode an album, episode, season or movie from its page in the library{queue.enabled ? ', or turn on automatic encoding in Settings' : ''}, or remove subtitles or audio on Sonarr's or Radarr's Non-EN tabs.</p>
    {:else}
      <div class="table-wrap">
        <table class="small stack">
          <thead><tr><th class="act" aria-label="Drag to reorder"></th><th>File</th><th>Folder</th><th>Job</th><th class="num">Size</th><th>Status</th><th class="act" aria-label="Actions"></th></tr></thead>
          <tbody>
            {#each queue.active as j (j.id)}
              {@const waiting = j.status !== 'running'}
              {@const index = waiting ? waitingIndex(j) : -1}
              <!-- VENC-08: waiting rows drag to a new place; the buttons do the same from the keyboard and on phones. -->
              <tr draggable={waiting && !busy} class:drop-target={over === j.id && dragging?.id !== j.id} class:dragged={dragging?.id === j.id}
                ondragstart={(e) => { dragging = j; e.dataTransfer?.setData('text/plain', String(j.id)); }}
                ondragover={(e) => { if (dragging && waiting) { e.preventDefault(); over = j.id; } }}
                ondragleave={() => { if (over === j.id) over = null; }}
                ondrop={(e) => { e.preventDefault(); if (waiting) drop(j); }}
                ondragend={() => { dragging = null; over = null; }}>
                <td class="act grip" aria-hidden="true">{#if waiting}<span class="icon" style:mask-image={`url("${icons.grip}")`}></span>{/if}</td>
                <td class="primary"><a href={pageOf(j)} title="Open it in the library">{file(j.source_path)}</a>{@render command(j)}</td>
                <td data-label="Folder" class="muted"><a class="muted" href={pageOf(j)}>{folder(j.source_path)}</a></td>
                <td data-label="Job">{jobLabel(j)}</td>
                <td data-label="Size" class="num">{j.size_before === null ? '' : bytes(j.size_before)}</td>
                <td>
                  {#if j.status === 'running' && j.progress !== null}
                    {@const pct = Math.round(j.progress * 100)}
                    <span class="progress">
                      <span class="bar" role="progressbar" aria-label={`${labelOf(j)}: ${file(j.source_path)}`} aria-valuemin="0" aria-valuemax="100"
                        aria-valuenow={pct}><span style:width={`${pct}%`}></span></span>
                      <span class="muted">{pct}%{#if j.eta_seconds !== null} · {eta(j.eta_seconds)} left{/if}</span>
                    </span>
                  {:else}
                    {#if j.status === 'running'}<span class="spinner" aria-hidden="true"></span>{/if}
                    <span class="badge {tone[j.status]}">{labelOf(j)}</span>
                  {/if}
                </td>
                <td class="act">
                  <div class="icon-row tight">
                    {#if j.status === 'held'}
                      <IconButton plain icon={icons.play} text="Resume" label={`Resume ${file(j.source_path)}`} disabled={busy}
                        onclick={() => act(() => post(`/api/encoding/jobs/${j.id}/release`))} />
                    {:else}
                      <IconButton plain icon={icons.pause} text="Hold" label={j.status === 'running' ? `Stop and hold ${file(j.source_path)} (it starts again from the beginning)` : `Hold ${file(j.source_path)}`}
                        disabled={busy} onclick={() => act(() => post(`/api/encoding/jobs/${j.id}/hold`))} />
                    {/if}
                    {#if waiting}
                      <IconButton plain icon={icons.moveTop} text="Top" label={`Move ${file(j.source_path)} to the top`} disabled={busy || index === 0} onclick={() => move(j, 0)} />
                      <IconButton plain icon={icons.moveBottom} text="Bottom" label={`Move ${file(j.source_path)} to the bottom`}
                        disabled={busy || index === queue.queued + queue.held - 1} onclick={() => move(j, queue!.queued + queue!.held - 1)} />
                    {/if}
                  </div>
                </td>
              </tr>
            {/each}
          </tbody>
        </table>
      </div>
      {#if total > queueSizes[0]}
        <div class="foot">
          <Pager bind:page={activePage} pages={pagesOf(total)} />
          <label class="inline small">Per page
            <select bind:value={queueSize} onchange={() => { activePage = 1; localStorage.setItem(queueSizeKey, String(queueSize)); }}>
              {#each queueSizes as n (n)}<option value={n}>{n}</option>{/each}
            </select>
          </label>
        </div>
      {/if}
    {/if}
  </section>

  {:else if tab === 'history'}
  <section class="card">
    <div class="head">
      <span class="muted small">{queue.finished} finished</span>
      <div class="actions">
        <button type="button" disabled={busy || queue.finished === 0}
          onclick={() => act(() => api<{ deleted: number }>('DELETE', '/api/encoding/finished'), (r) => `Cleared ${r.deleted} from the list. Files with a backup stay, so they can be restored.`)}>Clear</button>
      </div>
    </div>
    {#if queue.finished === 0}
      <p class="muted small">No finished jobs yet.</p>
    {:else}
      <div class="section-head">
        <input type="search" class="filter" placeholder="Filter files or folders" aria-label="Filter finished files" bind:value={hFilter} oninput={() => (hPage = 1)} />
        <select aria-label="Result" bind:value={hStatus} onchange={() => (hPage = 1)}>
          <option value="">All results</option>
          {#each ['done', 'failed', 'skipped', 'cancelled', 'restored'] as const as s (s)}<option value={s}>{s === 'done' ? 'Done' : label[s]}</option>{/each}
        </select>
        {#if history && (hFilter.trim() || hStatus)}<span class="muted small" role="status">{history.total.toLocaleString()} of {queue.finished.toLocaleString()}</span>{/if}
      </div>
      {#if historyError}<p class="error small">{historyError}</p>{/if}
      {#if !history}
        <div class="skeleton small" role="status" aria-label="Loading"></div>
      {:else}
        <div class="table-wrap">
          <table class="small stack">
            <thead>
              <tr>
                {#each [['file', 'File'], ['status', 'Result'], ['before', 'Original'], ['after', 'New'], ['saved', 'Saved'], ['finished', 'Finished']] as [column, text] (column)}
                  <th aria-sort={ariaSort(column as HistoryColumn)} class:num={column === 'before' || column === 'after' || column === 'saved'}>
                    <button type="button" class="link" onclick={() => sortHistory(column as HistoryColumn)}>{text}</button>
                  </th>
                {/each}
                <th class="act" aria-label="Restore"></th>
              </tr>
            </thead>
            <tbody>
              {#each history.items as j (j.id)}
                <tr>
                  <td class="primary"><a href={pageOf(j)} title="Open it in the library">{file(j.output_path ?? j.source_path)}</a><a class="muted block" href={pageOf(j)} title="Open it in the library">{folder(j.source_path)}</a>{@render command(j)}</td>
                  <td class="full"><span class="badge {tone[j.status]}">{labelOf(j)}</span> {#if j.message}<span class="muted">{j.message}</span>{/if}</td>
                  <td data-label="Original" class="num">{j.size_before ? bytes(j.size_before) : ''}</td>
                  <td data-label="New" class="num">{j.size_after ? bytes(j.size_after) : ''}</td>
                  <td data-label="Saved" class="num" class:bigger={!!j.size_before && j.size_after !== null && j.size_after > j.size_before}>{saved(j)}</td>
                  <td class="muted">{when(j.finished_at)}</td>
                  <td class="act">
                    {#if j.status === 'done' && j.backup_path}
                      <IconButton plain icon={icons.restore} text="Restore" label={`Restore the original ${file(j.source_path)}`} disabled={busy}
                        onclick={() => act(() => post(`/api/encoding/jobs/${j.id}/restore`), () => `Restored ${file(j.source_path)}.`)} />
                    {/if}
                  </td>
                </tr>
              {:else}
                <tr><td colspan="7" class="muted">No finished file matches.</td></tr>
              {/each}
            </tbody>
          </table>
        </div>
        <div class="foot">
          <Pager bind:page={hPage} pages={Math.max(1, Math.ceil(history.total / hSize))} />
          <label class="inline small">Per page
            <select bind:value={hSize} onchange={() => { hPage = 1; localStorage.setItem(historySizeKey, String(hSize)); }}>
              {#each historySizes as n (n)}<option value={n}>{n}</option>{/each}
            </select>
          </label>
        </div>
      {/if}
    {/if}
  </section>
  {:else}
  <section class="card">
    <h2>Music Compression</h2>
    {#if reportError}
      <p class="error small">{reportError}</p>
    {:else if !report}
      <div class="skeleton small" role="status" aria-label="Loading"></div>
    {:else if report.files === 0}
      <p class="muted small">No music encoded yet.</p>
    {:else}
      <p class="saved"><strong>{report.saved < 0 ? `${bytes(-report.saved)} more` : `${bytes(report.saved)} saved`}</strong>
        <span class="muted">({percent(report)}% {report.saved < 0 ? 'bigger' : 'smaller'})</span></p>
      <p class="small">{report.files} {report.files === 1 ? 'file' : 'files'} encoded: {bytes(report.size_before)} → {bytes(report.size_after)}</p>
      <p class="muted small">From the sizes logged as each file was encoded; restored files don't count. Originals kept as backups still use space until they're removed.</p>
    {/if}
  </section>
  {/if}
  </div>
{/if}

<Modal bind:open={cancelling} title="Cancel all jobs">
  <form onsubmit={cancelAll}>
    <p>Cancel every waiting job{queue?.running ? ', and stop what runs now' : ''}?</p>
    <p class="muted small">Originals are left as they are. You can queue them again later.</p>
    <div class="actions">
      <button type="button" onclick={() => (cancelling = false)}>Keep them</button>
      <button class="danger">Cancel all</button>
    </div>
  </form>
</Modal>

<style>
  section { margin-bottom: 1rem; }
  section > h2 { margin: 0 0 0.5rem; }
  .saved { font-size: 1.5rem; margin: 0 0 0.25rem; }
  .head { display: flex; flex-wrap: wrap; align-items: center; gap: 0.5rem 0.75rem; margin-bottom: 0.5rem; }
  .head .actions { margin-left: auto; }
  .block { display: block; font-weight: 400; }
  .act { width: 1%; white-space: nowrap; }
  .cmd { font-weight: 400; margin-top: 0.2rem; }
  .cmd summary { cursor: pointer; font-size: 0.8rem; }
  .cmd button { margin-top: 0.25rem; }
  .cmd code { display: block; margin-top: 0.25rem; padding: 0.4rem 0.5rem; border-radius: var(--radius-sm); background: var(--panel-2);
    white-space: pre-wrap; word-break: break-all; user-select: all; }
  .progress { display: inline-flex; align-items: center; gap: 0.5rem; min-width: 9rem; }
  .progress .bar { flex: 1; margin: 0; }
  .grip { cursor: grab; color: var(--muted); }
  tr[draggable='true'] { cursor: grab; }
  .filter { flex: 1 1 16rem; min-width: 0; max-width: 32rem; }
  .section-head select { width: auto; }
  th button.link { font: inherit; font-weight: 600; color: inherit; padding: 0; min-height: 0; text-transform: inherit; letter-spacing: inherit; text-decoration: none; }
  th[aria-sort='ascending'] button::after { content: ' ▲'; }
  th[aria-sort='descending'] button::after { content: ' ▼'; }
  .foot { display: flex; flex-wrap: wrap; align-items: center; justify-content: space-between; gap: 0.5rem 1rem; }
  .foot label { margin-top: 0.6rem; }
  .foot select { min-height: 0; padding-block: 0.15rem; }
  .bigger { color: var(--warning); }
  tr.dragged { opacity: 0.5; }
  tr.drop-target td { box-shadow: inset 0 2px 0 var(--accent); }
</style>
