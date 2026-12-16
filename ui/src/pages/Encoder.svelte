<script lang="ts">
  import { onDestroy } from 'svelte';
  import { api, post, message } from '../lib/api';
  import { loadEncoding, type EncodeJob, type EncodeQueue } from '../lib/encoding.svelte';
  import { poller } from '../lib/poll';
  import { bytes } from '../lib/sabnzbd';
  import * as icons from '../lib/icons';
  import IconButton from '../components/IconButton.svelte';
  import Modal from '../components/Modal.svelte';

  // ENC-07: the encode queue: what's encoding and waiting (pause, resume, cancel all), then the latest finished files,
  // where an encoded file with a backup can be restored (ENC-05).
  let queue = $state<EncodeQueue | null>(null);
  let error = $state('');
  let note = $state<{ ok: boolean; text: string } | null>(null);
  let busy = $state(false);
  let cancelling = $state(false);

  const load = () => loadEncoding(200).then((q) => { queue = q; error = ''; }).catch((e) => (error = message(e)));
  const poll = poller(load, 3000);
  poll.run();
  onDestroy(poll.start());

  async function act(fn: () => Promise<unknown>, done?: (r: any) => string) {
    busy = true;
    try {
      const r = await fn();
      note = done ? { ok: true, text: done(r) } : null;
    } catch (e) {
      note = { ok: false, text: message(e) };
    } finally {
      busy = false;
      await load();
    }
  }

  function cancelAll(e: SubmitEvent) {
    e.preventDefault();
    cancelling = false;
    act(() => post<{ cancelled: number }>('/api/encoding/cancel'), (r) => `Cancelled ${r.cancelled} queued ${r.cancelled === 1 ? 'file' : 'files'}.`);
  }

  const file = (path: string) => path.split(/[\\/]/).pop() ?? path;
  const folder = (path: string) => path.split(/[\\/]/).slice(-2, -1)[0] ?? '';
  const when = (iso: string | null) => (iso ? new Date(iso).toLocaleString([], { dateStyle: 'medium', timeStyle: 'short' }) : '');
  const tone: Record<EncodeJob['status'], string> = { queued: 'muted', running: 'warn', done: 'good', skipped: 'muted', failed: 'bad', cancelled: 'muted', restored: 'muted' };
  const label: Record<EncodeJob['status'], string> = { queued: 'Queued', running: 'Encoding', done: 'Encoded', skipped: 'Skipped', failed: 'Failed', cancelled: 'Cancelled', restored: 'Restored' };
  const sizes = (j: EncodeJob) => (j.size_before && j.size_after ? `${bytes(j.size_before)} → ${bytes(j.size_after)}` : '');
</script>

<h1>Encoder</h1>

{#if error && !queue}
  <p class="error">{error}</p>
{:else if !queue}
  <p class="muted">Loading…</p>
{:else}
  {#if !queue.enabled}
    <p class="warning">Encoding is off, so nothing is encoded. Turn it on in <a href="/settings">Settings → Encoding</a>.</p>
  {/if}
  <section class="card">
    <div class="head">
      <h2>Queue</h2>
      <span class="muted small" role="status">
        {queue.queued + queue.running} to encode{queue.paused ? ' · paused' : ''}
      </span>
      <div class="actions">
        {#if queue.paused}
          <button type="button" class="primary" disabled={busy} onclick={() => act(() => post('/api/encoding/resume'))}>Resume</button>
        {:else}
          <button type="button" disabled={busy} onclick={() => act(() => post('/api/encoding/pause'))}>Pause</button>
        {/if}
        <button type="button" class="danger" disabled={busy || queue.queued + queue.running === 0} onclick={() => (cancelling = true)}>Cancel all</button>
      </div>
    </div>
    {#if queue.paused}<p class="muted small">Paused: the file encoding now finishes, the rest wait until you resume.</p>{/if}
    {#if note}<p class="small" class:error={!note.ok} class:ok={note.ok} role="status">{note.text}</p>{/if}
    {#if queue.active.length === 0}
      <p class="muted small">Nothing to encode. Queue an album from its page in the Lidarr library{queue.enabled ? ', or turn on automatic encoding in Settings' : ''}.</p>
    {:else}
      <div class="table-wrap">
        <table class="small stack">
          <thead><tr><th>File</th><th>Album folder</th><th>To</th><th>Status</th></tr></thead>
          <tbody>
            {#each queue.active as j (j.id)}
              <tr>
                <td class="primary">{file(j.source_path)}</td>
                <td data-label="Folder" class="muted">{folder(j.source_path)}</td>
                <td data-label="To">{j.format.toUpperCase()} {j.quality}</td>
                <td>
                  {#if j.status === 'running'}<span class="spinner" aria-hidden="true"></span>{/if}
                  <span class="badge {tone[j.status]}">{label[j.status]}</span>
                </td>
              </tr>
            {/each}
          </tbody>
        </table>
      </div>
      {#if queue.queued + queue.running > queue.active.length}
        <p class="muted small">Showing the first {queue.active.length} of {queue.queued + queue.running}.</p>
      {/if}
    {/if}
  </section>

  <section class="card">
    <div class="head">
      <h2>Finished</h2>
      <span class="muted small">{queue.finished}</span>
      <div class="actions">
        <button type="button" disabled={busy || queue.finished === 0}
          onclick={() => act(() => api<{ deleted: number }>('DELETE', '/api/encoding/finished'), (r) => `Cleared ${r.deleted} from the list. Files with a backup stay, so they can be restored.`)}>Clear</button>
      </div>
    </div>
    {#if queue.recent.length === 0}
      <p class="muted small">No files encoded yet.</p>
    {:else}
      <div class="table-wrap">
        <table class="small stack">
          <thead><tr><th>File</th><th>Result</th><th>Size</th><th>Finished</th><th class="act" aria-label="Restore"></th></tr></thead>
          <tbody>
            {#each queue.recent as j (j.id)}
              <tr>
                <td class="primary">{file(j.output_path ?? j.source_path)}<span class="muted block">{folder(j.source_path)}</span></td>
                <td class="full"><span class="badge {tone[j.status]}">{label[j.status]}</span> {#if j.message}<span class="muted">{j.message}</span>{/if}</td>
                <td data-label="Size">{sizes(j)}</td>
                <td class="muted">{when(j.finished_at)}</td>
                <td class="act">
                  {#if j.status === 'done' && j.backup_path}
                    <IconButton plain icon={icons.restore} text="Restore" label={`Restore the original ${file(j.source_path)}`} disabled={busy}
                      onclick={() => act(() => post(`/api/encoding/jobs/${j.id}/restore`), () => `Restored ${file(j.source_path)}.`)} />
                  {/if}
                </td>
              </tr>
            {/each}
          </tbody>
        </table>
      </div>
    {/if}
  </section>
{/if}

<Modal bind:open={cancelling} title="Cancel encoding">
  <form onsubmit={cancelAll}>
    <p>Cancel every queued file{queue?.running ? ', and stop the one encoding now' : ''}?</p>
    <p class="muted small">Originals are left as they are. You can queue the albums again later.</p>
    <div class="actions">
      <button type="button" onclick={() => (cancelling = false)}>Keep encoding</button>
      <button class="danger">Cancel all</button>
    </div>
  </form>
</Modal>

<style>
  section { margin-bottom: 1rem; }
  .head { display: flex; flex-wrap: wrap; align-items: center; gap: 0.5rem 0.75rem; margin-bottom: 0.5rem; }
  .head h2 { margin: 0; }
  .head .actions { margin-left: auto; }
  .block { display: block; font-weight: 400; }
  .act { width: 1%; white-space: nowrap; }
</style>
