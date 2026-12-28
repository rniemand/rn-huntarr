<script lang="ts">
  import { api, message } from '../../lib/api';
  import { formatCount } from '../../lib/count';
  import { toast } from '../../lib/toast.svelte';
  import Modal from '../Modal.svelte';

  // MEDIA-90: what was watched before RnHuntarr, from Trakt's or Letterboxd's export: first what it would do, then doing it.
  let { onimported }: { onimported: () => void } = $props();
  interface Imported { movies: number; episodes: number; new: number; missing_count: number; missing: string[] }
  let open = $state(false);
  let file = $state.raw<File | null>(null);
  let found = $state.raw<Imported | null>(null);
  let error = $state('');
  let busy = $state(false);
  const start = () => ([open, file, found, error] = [true, null, null, '']);
  const count = (n: number, one: string) => `${formatCount(n)} ${one}${n === 1 ? '' : 's'}`;
  const things = (r: Imported) => [r.movies && count(r.movies, 'movie'), r.episodes && count(r.episodes, 'episode')].filter(Boolean).join(' and ');
  async function send(save: boolean) {
    const of = file!;
    [busy, error] = [true, ''];
    try {
      const r = await api<Imported>('POST', `/api/media/history/import?name=${encodeURIComponent(of.name)}&save=${save}`, of);
      if (of !== file) return;
      found = r;
      if (!save) return;
      open = false;
      toast(`Added ${things(r)} to your history.`);
      onimported();
    } catch (e) {
      if (of === file) error = message(e);
    } finally {
      if (of === file) busy = false;
    }
  }
  function pick(e: Event & { currentTarget: HTMLInputElement }) {
    [file, found] = [e.currentTarget.files?.[0] ?? null, null];
    if (file) void send(false);
  }
</script>

<button type="button" onclick={start}>Import</button>
<Modal bind:open title="Bring your history along">
  <p>Marks what you watched before as watched, on the day you watched it. Pick the file you exported from Trakt or Letterboxd, zipped as it came, or one JSON or CSV file out of it.</p>
  <input type="file" accept=".zip,.json,.csv" aria-label="The exported file" disabled={busy} onchange={pick} />
  {#if error}<p class="error" role="alert">{error}</p>{/if}
  {#if busy && !found}<p role="status">Looking up what is in it…</p>{/if}
  {#if found}
    <p role="status">{#if things(found)}<strong>{things(found)}</strong> of it {found.movies + found.episodes === 1 ? 'is' : 'are'} here{found.new ? `, ${formatCount(found.new)} not marked as watched yet` : ', all marked as watched already'}.{:else}Nothing in it is in the library here.{/if}</p>
    {#if found.missing_count}
      <details><summary>{count(found.missing_count, 'title')} not found here</summary>
        <ul>{#each found.missing as m (m)}<li>{m}</li>{/each}</ul>{#if found.missing_count > found.missing.length}<p class="muted small">And {formatCount(found.missing_count - found.missing.length)} more.</p>{/if}</details>
    {/if}
  {/if}
  <div class="actions"><button type="button" onclick={() => (open = false)}>Cancel</button>
    <button type="button" class="primary" disabled={busy || !found || !things(found)} onclick={() => send(true)}>{busy && found ? 'Adding…' : 'Add to my history'}</button></div>
</Modal>

<style>
  ul { max-height: 30vh; overflow-y: auto; }
  .actions { display: flex; justify-content: flex-end; gap: 0.5rem; margin-top: 1rem; }
</style>
