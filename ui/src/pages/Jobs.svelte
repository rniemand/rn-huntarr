<script module lang="ts">
  type HistoryColumn = 'file' | 'status' | 'before' | 'after' | 'saved' | 'finished';
  // ENC-44: both tabs' filters and the History tab's order, kept while the app is open
  const kept = { qText: '', qKind: '', qStatus: '', hFilter: '', hStatus: '', hSort: 'finished' as HistoryColumn, hDesc: true };
</script>

<script lang="ts">
  import LoadError from '../components/LoadError.svelte';
  import { onDestroy, untrack } from 'svelte';
  import { api, get, post, message } from '../lib/api';
  import { fileName as file, isContainer, isRemoval, jobLabel, loadEncoding, pageOf, type EncodeJob, type EncodeQueue } from '../lib/encoding.svelte';
  import { poller } from '../lib/poll';
  import { pickPage } from '../lib/pick';
  import { Picker } from '../lib/pick.svelte';
  import { copyText, toast } from '../lib/toast.svelte';
  import { bytes } from '../lib/sabnzbd';
  import { setUrlParam, urlParam } from '../lib/url';
  import * as icons from '../lib/icons';
  import IconButton from '../components/IconButton.svelte';
  import Modal from '../components/Modal.svelte';
  import BackgroundJobs from '../components/BackgroundJobs.svelte';
  import JobsReport from '../components/JobsReport.svelte';
  import MediaScan from '../components/MediaScan.svelte';
  import Pager from '../components/Pager.svelte';
  import Tabs from '../components/Tabs.svelte';
  import Count from '../components/Count.svelte';
  import { formatCount } from '../lib/count';

  // ENC-16: Queue (the default), History (the finished files) and Reporting tabs; ENC-28: Background.
  const tabs = [['queue', 'Queue'], ['history', 'History'], ['reporting', 'Reporting'], ['background', 'Background']] as const;
  let tab = $state<(typeof tabs)[number][0]>('queue');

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
  // ENC-36: the queue's search and filters, on the server too. `applied` is the one the rows on screen were read with.
  let qText = $state(kept.qText);
  let qKind = $state(kept.qKind);
  let qStatus = $state(kept.qStatus);
  const kinds = [['music', 'Music'], ['episodes', 'Episodes'], ['movies', 'Movies'], ['subtitles', 'Subtitles'], ['audio', 'Audio'], ['container', 'Conversions']] as const;
  const wanted = $derived(qText.trim() || qKind || qStatus ? `&q=${encodeURIComponent(qText.trim())}&kind=${qKind}&status=${qStatus}` : '');
  let applied = $state('');
  const clearFilters = () => { qText = qKind = qStatus = ''; activePage = 1; };
  const picker = new Picker(); // ENC-40: the ticked waiting jobs, on any page
  let seq = 0; // a slow answer to an older filter doesn't overwrite a newer one
  const load = () => {
    const [mine, filter] = [++seq, wanted];
    return loadEncoding(queueSize, activePage, recentPage, filter).then((q) => {
      if (mine !== seq) return;
      if (filter !== applied) picker.clear(); // nothing out of sight stays ticked
      queue = q;
      applied = filter;
      const started = q.active.filter((j) => j.status === 'running' && picker.ids.has(j.id)).map((j) => j.id);
      if (started.length) picker.ids = new Set([...picker.ids].filter((id) => !started.includes(id)));
      error = '';
      activePage = Math.min(activePage, pagesOf(q.matching));
      recentPage = Math.min(recentPage, pagesOf(q.finished));
    }).catch((e) => { if (mine === seq) error = message(e); });
  };
  $effect(() => { activePage; recentPage; queueSize; wanted; load(); }); // a page or filter change loads at once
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

  // ENC-31
  const retry = (ids?: number[]) => act(() => post<{ queued: number; off: number }>('/api/encoding/retry', ids && { job_ids: ids }).then((r) => { hPicker.clear(); return r; }), ({ queued: n, off }) =>
    [n ? `Queued ${formatCount(n)} failed ${n === 1 ? 'job' : 'jobs'} again.` : 'Nothing was queued.',
      off ? `${formatCount(off)} left: encoding is off for ${off === 1 ? 'its' : 'their'} app.` : n ? '' : 'The failed files are queued already, or were done since.'].join(' ').trim());

  function cancelAll(e: SubmitEvent) {
    e.preventDefault();
    cancelling = false;
    const filter = applied;
    act(() => post<{ cancelled: number }>(`/api/encoding/cancel${filter && `?${filter.slice(1)}`}`), (r) => `Cancelled ${formatCount(r.cancelled)} ${filter ? '' : 'waiting '}${r.cancelled === 1 ? 'job' : 'jobs'}.`);
  }

  // ENC-33/35: what is asked before a running job is stopped, an original is restored or the history is cleared.
  let asking = $state.raw<{ title: string; text: string; note: string; button: string; run: () => void } | null>(null);
  function confirmed(e: SubmitEvent) {
    e.preventDefault();
    const run = asking?.run;
    asking = null;
    run?.();
  }
  function cancel(j: EncodeJob) {
    const name = file(j.source_path);
    const run = () => act(() => post(`/api/encoding/jobs/${j.id}/cancel`), () => `Cancelled ${name}.`);
    if (j.status !== 'running') run();
    else asking = { title: 'Cancel job', text: `Stop ${name} and take it off the queue?`, note: 'Its progress is lost. The original is left as it is, and you can queue it again later.', button: 'Cancel job', run };
  }
  const beside = 'What was removed comes back, and the smaller file is deleted.'; // SUBS-20
  const converted = 'The converted file is deleted.'; // VENC-25
  function restore(j: EncodeJob) {
    const name = file(j.source_path);
    asking = { title: 'Restore original file', text: `Put the original of ${name} back${isRemoval(j) ? '' : ' from the backup folder'}?`, note: isContainer(j) ? converted : isRemoval(j) ? beside : 'The encoded file is deleted.', button: 'Restore',
      run: () => act(() => post(`/api/encoding/jobs/${j.id}/restore`), () => `Restored ${name}.`) };
  }
  function clear() {
    const failed = queue?.failed ?? 0;
    asking = { title: 'Clear history', text: 'Clear the finished jobs from the list, whatever the filter shows?',
      note: `${failed ? `This includes ${formatCount(failed)} failed ${failed === 1 ? 'job' : 'jobs'}, which can't be retried from here afterwards. ` : ''}Files with a backup stay, so they can be restored. This can't be undone.`, button: 'Clear',
      run: () => act(() => api<{ deleted: number }>('DELETE', '/api/encoding/finished'), (r) => `Cleared ${formatCount(r.deleted)} from the list. Files with a backup stay, so they can be restored.`) };
  }

  // ENC-13: "1 h 5 min", "12 min", "40 s"
  const eta = (s: number) => (s >= 3600 ? `${Math.floor(s / 3600)} h ${Math.floor((s % 3600) / 60)} min` : s >= 60 ? `${Math.ceil(s / 60)} min` : `${s} s`);
  const folder = (path: string) => path.split(/[\\/]/).slice(-2, -1)[0] ?? '';
  const when = (iso: string | null) => (iso ? new Date(iso).toLocaleString([], { dateStyle: 'medium', timeStyle: 'short' }) : '');
  const tone: Record<EncodeJob['status'], string> = { queued: 'muted', running: 'warn', done: 'good', skipped: 'muted', failed: 'bad', cancelled: 'muted', restored: 'muted', held: 'warn' };
  const label: Record<EncodeJob['status'], string> = { queued: 'Queued', running: 'Encoding', done: 'Encoded', skipped: 'Skipped', failed: 'Failed', cancelled: 'Cancelled', restored: 'Restored', held: 'Held' };
  const labelOf = (j: EncodeJob) => (!isRemoval(j) ? label[j.status] : j.status === 'running' ? (isContainer(j) ? 'Converting' : `Removing ${j.format}`) : j.status === 'done' ? 'Done' : label[j.status]);

  // ENC-29: what kind of job it is, at a glance.
  const typeOf = (j: EncodeJob): [icon: string, name: string] =>
    isContainer(j) ? [icons.again, 'Conversion'] : j.format === 'subtitles' ? [icons.subtitles, 'Subtitles'] : j.format === 'audio' ? [icons.volume, 'Audio']
      : j.app === 'lidarr' ? [icons.music, 'Music'] : j.app === 'sonarr' ? [icons.tv, 'Episode'] : [icons.film, 'Movie'];

  // VENC-08: a waiting file's place among all waiting files (the running one is first on page 1), to move it there.
  const total = $derived(queue ? queue.queued + queue.running + queue.held : 0);
  const waitingIndex = (j: EncodeJob) => (activePage - 1) * queueSize + (queue?.active.indexOf(j) ?? 0) - (queue?.running ?? 0);
  const move = (j: EncodeJob, index: number, done?: string) => act(() => post(`/api/encoding/jobs/${j.id}/move`, { index }), done ? () => done : undefined);
  // while filtered a row's place in the whole queue isn't known, so no dragging; a move to the top or bottom isn't seen, so it's said
  const filtered = $derived(!!(wanted || applied));

  // ENC-40: hold, resume or move the ticked jobs together. They stay ticked, so they can be held and moved.
  const waitingIds = $derived((queue?.active ?? []).filter((j) => j.status !== 'running').map((j) => j.id));
  const elsewhere = $derived(picker.ids.size - waitingIds.filter((id) => picker.ids.has(id)).length);
  function actPicked(what: 'hold' | 'release' | 'move' | 'cancel', done: string, index?: number) {
    const ids = [...picker.ids];
    act(() => post<{ jobs?: number; cancelled?: number }>(`/api/encoding/${what}`, { job_ids: ids, index }), ({ jobs, cancelled }) => {
      const n = jobs ?? cancelled ?? 0;
      if (what === 'cancel') picker.clear();
      const rest = ids.length - n;
      const why = what === 'hold' ? 'held already, or started or finished meanwhile' : what === 'release' ? 'not held' : 'started or finished meanwhile';
      return `${done.replace('#', `${formatCount(n)} ${n === 1 ? 'job' : 'jobs'}`)}${rest ? ` ${formatCount(rest)} left alone: ${why}.` : ''}`;
    });
  }
  // ENC-41
  function cancelPicked() {
    const n = picker.ids.size;
    asking = { title: 'Cancel selected jobs', text: `Take the ${formatCount(n)} selected ${n === 1 ? 'job' : 'jobs'} off the queue?`,
      note: `${elsewhere > 0 ? `${formatCount(elsewhere)} of them ${elsewhere === 1 ? "isn't" : "aren't"} on this page. ` : ''}Any that has started by now goes on. Originals are left as they are, and you can queue them again later.`,
      button: n === 1 ? 'Cancel job' : `Cancel ${formatCount(n)} jobs`, run: () => actPicked('cancel', 'Cancelled #.') };
  }
  let dragging = $state<EncodeJob | null>(null);
  let over = $state<number | null>(null);
  function drop(target: EncodeJob) {
    const from = dragging;
    (dragging = null), (over = null);
    if (from && from.id !== target.id) move(from, waitingIndex(target));
  }

  // ENC-20: the History tab: finished files, filtered, sorted and paged on the server. Loads again when the count of finished
  // files changes (the queue's poll) and after an action.
  const historySizes = [10, 25, 50, 100];
  const historySizeKey = 'rn-huntarr.encoder.history-size';
  let history = $state<{ total: number; items: EncodeJob[] } | null>(null);
  let historyError = $state('');
  if (urlParam('status') === 'failed') Object.assign(kept, { hFilter: '', hStatus: 'failed' }); // HOME-10: Home's failed jobs open here
  let hFilter = $state(kept.hFilter);
  let hStatus = $state(kept.hStatus);
  setUrlParam('status', null); // UI-27: a filter doesn't stay in the address
  let hSort = $state(kept.hSort);
  let hDesc = $state(kept.hDesc);
  $effect(() => void Object.assign(kept, { qText, qKind, qStatus, hFilter, hStatus, hSort, hDesc }));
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
      for (const j of h.items) hSeen.set(j.id, j);
      [history, historyError] = [h, ''];
      hPage = Math.min(hPage, Math.max(1, Math.ceil(h.total / hSize)));
    }).catch((e) => seq === hSeq && (historyError = message(e)));
  });
  // ENC-42: ticked jobs, on any page, to retry or restore together; a changed filter clears them
  const hPicker = new Picker();
  const hSeen = new Map<number, EncodeJob>(); // those ticked may be on another page
  $effect(() => { void hFilter, hStatus; untrack(() => hPicker.clear()); });
  const canRestore = (j: EncodeJob) => j.status === 'done' && !!j.backup_path;
  const hIds = $derived((history?.items ?? []).filter((j) => j.status === 'failed' || canRestore(j)).map((j) => j.id));
  const hPicked = $derived([...hPicker.ids].map((id) => hSeen.get(id)!));
  const toRetry = $derived(hPicked.filter((j) => j.status === 'failed').map((j) => j.id));
  const toRestore = $derived(hPicked.filter(canRestore).map((j) => j.id));
  function restorePicked() {
    const [ids, n] = [toRestore, toRestore.length];
    const removals = hPicked.filter((j) => canRestore(j) && isRemoval(j) && !isContainer(j)).length;
    asking = { title: 'Restore original files', text: `Put the ${n === 1 ? 'original' : `${formatCount(n)} originals`} back?`,
      note: removals === n ? beside : `The ${removals ? 'encoded and smaller' : 'encoded'} ${n === 1 ? 'file is' : 'files are'} deleted.`, button: n === 1 ? 'Restore' : `Restore ${formatCount(n)}`,
      run: () => act(() => post<{ restored: number }>('/api/encoding/restore', { job_ids: ids }).finally(() => hPicker.clear()),
        ({ restored: r }) => `Restored ${formatCount(r)} ${r === 1 ? 'file' : 'files'}.`) };
  }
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
        <Count n={total} /> {total === 1 ? 'job' : 'jobs'}{queue.held ? ` (${formatCount(queue.held)} held)` : ''}{queue.paused ? ' · paused' : ''}
      </span>
      <div class="actions">
        {#if queue.paused}
          <button type="button" class="primary" disabled={busy} onclick={() => act(() => post('/api/encoding/resume'))}>Resume</button>
        {:else}
          <button type="button" disabled={busy} onclick={() => act(() => post('/api/encoding/pause'))}>Pause</button>
        {/if}
        <button type="button" class="danger" disabled={busy || queue.matching === 0} onclick={() => (cancelling = true)}>{applied ? `Cancel the ${formatCount(queue.matching)} matching` : 'Cancel all'}</button>
      </div>
    </div>
    {#if queue.paused}<p class="muted small">Paused: what runs now finishes, the rest wait until you resume.</p>
    {:else if queue.watching}<p class="muted small">Someone is watching a video. New encodes start about two minutes after. Change this in <a href="/settings#encoding_hold_watching">Settings → Encoding</a>.</p>
    {:else if queue.low_memory}<p class="muted small">There isn't enough free memory, or there are too few threads left, to encode another file at the same time. The next one waits.</p>{/if}
    {#if total === 0}
      <p class="muted small">No jobs. Encode an album, episode, season or movie from its page in the library{queue.enabled ? ', or turn on automatic encoding in Settings' : ''}, or remove subtitles or audio on Sonarr's or Radarr's Non-EN tabs.</p>
    {:else}
      <div class="section-head">
        <input type="search" class="filter" placeholder="Filter files or folders" aria-label="Filter the queue" bind:value={qText} oninput={() => (activePage = 1)} />
        <select aria-label="Type" bind:value={qKind} onchange={() => (activePage = 1)}>
          <option value="">All types</option>
          {#each kinds as [k, name] (k)}<option value={k}>{name}</option>{/each}
        </select>
        <select aria-label="Status" bind:value={qStatus} onchange={() => (activePage = 1)}>
          <option value="">Any status</option>
          <option value="running">Running</option>
          <option value="queued">Queued</option>
          <option value="held">Held</option>
        </select>
        {#if applied}<span class="muted small" role="status"><Count n={queue.matching} /> of <Count n={total} /></span>{/if}
      </div>
      {#if error}<LoadError small text={error} retry={load} />{/if}
      {#if picker.ids.size}
        <div class="bulk" role="toolbar" aria-label="Selected jobs">
          <strong class="small" role="status"><Count n={picker.ids.size} /> selected</strong>
          {#if elsewhere > 0}<span class="muted small">{formatCount(elsewhere)} not on this page</span>{/if}
          <IconButton labelled icon={icons.pause} text="Hold" label="Hold the selected jobs" disabled={busy} onclick={() => actPicked('hold', 'Held #.')} />
          <IconButton labelled icon={icons.play} text="Resume" label="Resume the selected jobs that are held" disabled={busy} onclick={() => actPicked('release', 'Resumed #.')} />
          <IconButton labelled icon={icons.moveTop} text="Top" label="Move the selected jobs to the top of the queue" disabled={busy} onclick={() => actPicked('move', 'Moved # to the top of the queue.', 0)} />
          <IconButton labelled icon={icons.moveBottom} text="Bottom" label="Move the selected jobs to the bottom of the queue" disabled={busy} onclick={() => actPicked('move', 'Moved # to the bottom of the queue.', total)} />
          <IconButton labelled icon={icons.clear} tone="danger" text="Cancel" label="Cancel the selected jobs" disabled={busy} onclick={cancelPicked} />
          <button type="button" class="link small" onclick={() => picker.clear()}>Clear selection</button>
        </div>
      {/if}
      <div class="table-wrap">
        <table class="small stack">
          <thead><tr><th class="act"><input type="checkbox" checked={waitingIds.length > 0 && waitingIds.every((id) => picker.ids.has(id))} disabled={!waitingIds.length}
            onclick={() => (picker.ids = pickPage(picker.ids, waitingIds))} aria-label="Select the waiting jobs on this page" /></th><th class="act" aria-label="Drag to reorder"></th><th>Type</th><th>File</th><th>Folder</th><th>Job</th><th class="num">Size</th><th>Status</th><th class="act" aria-label="Actions"></th></tr></thead>
          <tbody>
            {#each queue.active as j (j.id)}
              {@const waiting = j.status !== 'running'}
              {@const index = waiting && !filtered ? waitingIndex(j) : -1}
              {@const [typeIcon, type] = typeOf(j)}
              <!-- VENC-08: waiting rows drag to a new place; the buttons do the same from the keyboard and on phones. -->
              <tr draggable={waiting && !busy && !filtered} class:drop-target={over === j.id && dragging?.id !== j.id} class:dragged={dragging?.id === j.id}
                ondragstart={(e) => { dragging = j; e.dataTransfer?.setData('text/plain', String(j.id)); }}
                ondragover={(e) => { if (dragging && waiting) { e.preventDefault(); over = j.id; } }}
                ondragleave={() => { if (over === j.id) over = null; }}
                ondrop={(e) => { e.preventDefault(); if (waiting) drop(j); }}
                ondragend={() => { dragging = null; over = null; }}>
                <td class="act">{#if waiting}<input type="checkbox" checked={picker.ids.has(j.id)} onclick={(e) => picker.pick(waitingIds, j.id, e.shiftKey)}
                  aria-label={`Select ${file(j.source_path)}`} />{/if}</td>
                <td class="act grip" aria-hidden="true">{#if waiting && !filtered}<span class="icon" style:mask-image={`url("${icons.grip}")`}></span>{/if}</td>
                <td><span class="badge type"><span class="icon" aria-hidden="true" style:mask-image={`url("${typeIcon}")`}></span>{type}</span></td>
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
                      <IconButton plain icon={icons.moveTop} text="Top" label={`Move ${file(j.source_path)} to the top`} disabled={busy || index === 0} onclick={() => move(j, 0, filtered ? `Moved ${file(j.source_path)} to the top of the queue.` : undefined)} />
                      <IconButton plain icon={icons.moveBottom} text="Bottom" label={`Move ${file(j.source_path)} to the bottom`}
                        disabled={busy || index === queue.queued + queue.held - 1} onclick={() => move(j, queue!.queued + queue!.held - 1, filtered ? `Moved ${file(j.source_path)} to the bottom of the queue.` : undefined)} />
                    {/if}
                    <IconButton plain icon={icons.clear} tone="danger" text="Cancel" label={`Cancel ${file(j.source_path)}`} disabled={busy} onclick={() => cancel(j)} />
                  </div>
                </td>
              </tr>
            {:else}
              <tr><td colspan="9" class="muted">No job matches. <button type="button" class="link" onclick={clearFilters}>Clear the filters</button></td></tr>
            {/each}
          </tbody>
        </table>
      </div>
      {#if total > queueSizes[0]}
        <div class="foot">
          <Pager bind:page={activePage} pages={pagesOf(queue.matching)} />
          <label class="inline small">Per page
            <select bind:value={queueSize} onchange={() => { activePage = 1; localStorage.setItem(queueSizeKey, String(queueSize)); }}>
              {#each queueSizes as n (n)}<option value={n}>{formatCount(n)}</option>{/each}
            </select>
          </label>
        </div>
      {/if}
    {/if}
  </section>

  <MediaScan />
  {:else if tab === 'history'}
  <section class="card">
    <div class="head">
      <span class="muted small"><Count n={queue.finished} /> finished</span>
      <div class="actions">
        {#if queue.failed}<button type="button" disabled={busy} onclick={() => retry()}>Retry all failed (<Count n={queue.failed} />)</button>{/if}
        <button type="button" disabled={busy || queue.finished === 0} onclick={clear}>Clear</button>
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
        {#if history && (hFilter.trim() || hStatus)}<span class="muted small" role="status"><Count n={history.total} /> of <Count n={queue.finished} /></span>{/if}
      </div>
      {#if historyError}<LoadError small text={historyError} retry={() => { hTick++; }} />{/if}
      {#if !history}
        <div class="skeleton small" role="status" aria-label="Loading"></div>
      {:else}
        {#if hPicked.length}
          <div class="bulk" role="toolbar" aria-label="Selected finished jobs">
            <strong class="small" role="status"><Count n={hPicked.length} /> selected</strong>
            {#if toRetry.length}<IconButton labelled icon={icons.refresh} text={`Retry ${formatCount(toRetry.length)}`} label="Try the selected failed jobs again" disabled={busy} onclick={() => retry(toRetry)} />{/if}
            {#if toRestore.length}<IconButton labelled icon={icons.restore} text={`Restore ${formatCount(toRestore.length)}`} label="Restore the originals of the selected jobs" disabled={busy} onclick={restorePicked} />{/if}
            <button type="button" class="link small" onclick={() => hPicker.clear()}>Clear selection</button>
          </div>
        {/if}
        <div class="table-wrap">
          <table class="small stack">
            <thead>
              <tr>
                <th class="act"><input type="checkbox" checked={hIds.length > 0 && hIds.every((id) => hPicker.ids.has(id))} disabled={!hIds.length}
                  onclick={() => (hPicker.ids = pickPage(hPicker.ids, hIds))} aria-label="Select the jobs on this page that can be retried or restored" /></th>
                {#each [['file', 'File'], ['status', 'Result'], ['before', 'Original'], ['after', 'New'], ['saved', 'Saved'], ['finished', 'Finished']] as [column, text] (column)}
                  <th aria-sort={ariaSort(column as HistoryColumn)} class:num={column === 'before' || column === 'after' || column === 'saved'}>
                    <button type="button" class="link" onclick={() => sortHistory(column as HistoryColumn)}>{text}</button>
                  </th>
                {/each}
                <th class="act" aria-label="Actions"></th>
              </tr>
            </thead>
            <tbody>
              {#each history.items as j (j.id)}
                <tr>
                  <td class="act">{#if hIds.includes(j.id)}<input type="checkbox" checked={hPicker.ids.has(j.id)} onclick={(e) => hPicker.pick(hIds, j.id, e.shiftKey)}
                    aria-label={`Select ${file(j.source_path)}`} />{/if}</td>
                  <td class="primary"><a href={pageOf(j)} title="Open it in the library">{file(j.output_path ?? j.source_path)}</a><a class="muted block" href={pageOf(j)} title="Open it in the library">{folder(j.source_path)}</a>{@render command(j)}</td>
                  <td class="full"><span class="badge {tone[j.status]}">{labelOf(j)}</span> {#if j.message}<span class="muted">{j.message}</span>{/if}</td>
                  <td data-label="Original" class="num">{j.size_before ? bytes(j.size_before) : ''}</td>
                  <td data-label="New" class="num">{j.size_after ? bytes(j.size_after) : ''}</td>
                  <td data-label="Saved" class="num" class:bigger={!!j.size_before && j.size_after !== null && j.size_after > j.size_before}>{saved(j)}</td>
                  <td class="muted">{when(j.finished_at)}</td>
                  <td class="act">
                    {#if canRestore(j)}
                      <IconButton plain icon={icons.restore} text="Restore" label={`Restore the original ${file(j.source_path)}`} disabled={busy} onclick={() => restore(j)} />
                    {:else if j.status === 'failed'}
                      <IconButton plain icon={icons.refresh} text="Retry" label={`Try ${file(j.source_path)} again`} disabled={busy}
                        onclick={() => act(() => post(`/api/encoding/jobs/${j.id}/retry`), () => `Queued ${file(j.source_path)} again.`)} />
                    {/if}
                  </td>
                </tr>
              {:else}
                <tr><td colspan="8" class="muted">No finished file matches. <button type="button" class="link" onclick={() => ([hFilter, hStatus, hPage] = ['', '', 1])}>Clear the filters</button></td></tr>
              {/each}
            </tbody>
          </table>
        </div>
        <div class="foot">
          <Pager bind:page={hPage} pages={Math.max(1, Math.ceil(history.total / hSize))} />
          <label class="inline small">Per page
            <select bind:value={hSize} onchange={() => { hPage = 1; localStorage.setItem(historySizeKey, String(hSize)); }}>
              {#each historySizes as n (n)}<option value={n}>{formatCount(n)}</option>{/each}
            </select>
          </label>
        </div>
      {/if}
    {/if}
  </section>
  {:else if tab === 'background'}
  <BackgroundJobs />
  {:else}
  <JobsReport onfailed={() => { [hFilter, hStatus, hPage] = ['', 'failed', 1]; tab = 'history'; }} />
  {/if}
  </div>
{/if}

<Modal bind:open={() => asking !== null, (v) => { if (!v) asking = null; }} title={asking?.title ?? ''}>
  <form onsubmit={confirmed}>
    <p>{asking?.text}</p>
    <p class="muted small">{asking?.note}</p>
    <div class="actions">
      <button type="button" onclick={() => (asking = null)}>Keep as it is</button>
      <button class="danger">{asking?.button}</button>
    </div>
  </form>
</Modal>

<Modal bind:open={cancelling} title={applied ? 'Cancel matching jobs' : 'Cancel all jobs'}>
  <form onsubmit={cancelAll}>
    {#if applied}
      <p>Cancel the <Count n={queue?.matching ?? 0} /> {queue?.matching === 1 ? 'job that matches' : 'jobs that match'} the filters? Any of them running now is stopped. The rest of the queue stays.</p>
    {:else}
      <p>Cancel every waiting job{queue?.running ? ', and stop what runs now' : ''}?</p>
    {/if}
    <p class="muted small">Originals are left as they are. You can queue them again later.</p>
    <div class="actions">
      <button type="button" onclick={() => (cancelling = false)}>Keep them</button>
      <button class="danger" disabled={!queue?.matching}>{applied ? `Cancel ${formatCount(queue?.matching ?? 0)}` : 'Cancel all'}</button>
    </div>
  </form>
</Modal>

<style>
  section { margin-bottom: 1rem; }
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
  .type { display: inline-flex; align-items: center; gap: 0.35rem; white-space: nowrap; }
  .type .icon { width: 0.8rem; height: 0.8rem; }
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
