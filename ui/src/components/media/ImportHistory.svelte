<script lang="ts">
  import { api, message } from '../../lib/api';
  import { formatCount } from '../../lib/count';
  import { askFor } from '../../lib/requests.svelte';
  import { session } from '../../lib/session.svelte';
  import { loadSources, sources } from '../../lib/titles.svelte';
  import { toast } from '../../lib/toast.svelte';
  import Modal from '../Modal.svelte';

  // MEDIA-90: what was watched before RnHuntarr, from Trakt's or Letterboxd's export: first what it would do, then doing it.
  let { onimported }: { onimported: () => void } = $props();
  interface Imported { movies: number; episodes: number; new: number; missing_count: number; missing: string[]; watchlist: { here: number; new: number; missing_count: number; missing: Wanted[] } }
  // MEDIA-96
  interface Wanted { kind: 'movie' | 'show'; title: string; year: number; key: number | null }
  let list = $state(true);
  let asked = $state<Record<string, true>>({});
  let asking = $state('');
  loadSources().catch(() => {}); // without them each is looked up on Requests
  const nameOf = (w: Wanted) => (w.year ? `${w.title} (${w.year})` : w.title);
  const at = (w: Wanted) => sources.list?.find((s) => s.app === (w.kind === 'movie' ? 'radarr' : 'sonarr') && s.primary)?.instance_id;
  const adds = (r: Imported) => list && r.watchlist.new > 0;
  async function ask(w: Wanted) {
    asking = nameOf(w);
    try {
      toast(await askFor(at(w)!, w.key!, nameOf(w)));
      asked[nameOf(w)] = true;
    } catch (e) {
      toast(message(e), false);
    } finally {
      asking = '';
    }
  }
  let open = $state(false);
  let file = $state.raw<File | null>(null);
  let found = $state.raw<Imported | null>(null);
  let error = $state('');
  let busy = $state(false);
  const start = () => ([open, file, found, error, list, asked] = [true, null, null, '', true, {}]);
  const count = (n: number, one: string) => `${formatCount(n)} ${one}${n === 1 ? '' : 's'}`;
  const things = (r: Imported) => [r.movies && count(r.movies, 'movie'), r.episodes && count(r.episodes, 'episode')].filter(Boolean).join(' and ');
  async function send(save: boolean) {
    const of = file!;
    [busy, error] = [true, ''];
    try {
      const r = await api<Imported>('POST', `/api/media/history/import?name=${encodeURIComponent(of.name)}&save=${save}&list=${list}`, of);
      if (of !== file) return;
      found = r;
      if (!save) return;
      open = false;
      const listed = adds(r) && `${count(r.watchlist.new, 'title')} to My List`;
      toast(`Added ${[things(r) && `${things(r)} to your history`, listed].filter(Boolean).join(' and ')}.`);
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
  <p>Marks what you watched before as watched, on the day you watched it, and puts your watchlist on My List. Pick the file you exported from Trakt or Letterboxd, zipped as it came, or one JSON or CSV file out of it.</p>
  <input type="file" accept=".zip,.json,.csv" aria-label="The exported file" disabled={busy} onchange={pick} />
  {#if error}<p class="error" role="alert">{error}</p>{/if}
  {#if busy && !found}<p role="status">Looking up what is in it…</p>{/if}
  {#if found}
    {#if things(found) || found.missing_count || !(found.watchlist.here || found.watchlist.missing_count)}<p role="status">{#if things(found)}<strong>{things(found)}</strong> of it {found.movies + found.episodes === 1 ? 'is' : 'are'} here{found.new ? `, ${formatCount(found.new)} not marked as watched yet` : ', all marked as watched already'}.{:else}Nothing watched in it is in the library here.{/if}</p>{/if}
    {#if found.missing_count}
      <details><summary>{count(found.missing_count, 'title')} not found here</summary>
        <ul>{#each found.missing as m (m)}<li>{m}</li>{/each}</ul>{#if found.missing_count > found.missing.length}<p class="muted small">And {formatCount(found.missing_count - found.missing.length)} more.</p>{/if}</details>
    {/if}
    {#if found.watchlist.here}
      {#if found.watchlist.new}<label class="check"><input type="checkbox" bind:checked={list} /> Put the {count(found.watchlist.new, 'title')} of your watchlist on My List</label>
      {:else}<p>What is here of your watchlist is on My List already.</p>{/if}
    {/if}
    {#if found.watchlist.missing_count}
      <details><summary>{count(found.watchlist.missing_count, 'title')} of your watchlist {found.watchlist.missing_count === 1 ? "isn't" : "aren't"} here</summary>
        <ul class="wanted">{#each found.watchlist.missing as w (`${w.kind}/${nameOf(w)}/${w.key}`)}<li><span>{nameOf(w)}</span>
          {#if asked[nameOf(w)]}<span class="muted small">Asked for</span>
          {:else if session.role === 'user' && w.key && at(w)}<button type="button" class="small" disabled={asking !== ''} aria-label={`Ask for ${nameOf(w)}`} onclick={() => ask(w)}>Ask for it</button>
          {:else}<a class="small" target="_blank" href={`/media/requests?term=${encodeURIComponent(w.title)}`} aria-label={`Look for ${nameOf(w)}, in a new tab`}>Look for it</a>{/if}</li>{/each}</ul>
        {#if found.watchlist.missing_count > found.watchlist.missing.length}<p class="muted small">And {formatCount(found.watchlist.missing_count - found.watchlist.missing.length)} more.</p>{/if}</details>
    {/if}
  {/if}
  <div class="actions"><button type="button" onclick={() => (open = false)}>Cancel</button>
    <button type="button" class="primary" disabled={busy || !found || (!things(found) && !adds(found))} onclick={() => send(true)}>{busy && found ? 'Adding…' : 'Add'}</button></div>
</Modal>

<style>
  ul { max-height: 30vh; overflow-y: auto; }
  .wanted { list-style: none; margin: 0; padding: 0; }
  .wanted li { display: flex; align-items: center; justify-content: space-between; gap: 0.75rem; min-height: 2.75rem; overflow-wrap: anywhere; }
  .actions { display: flex; justify-content: flex-end; gap: 0.5rem; margin-top: 1rem; }
</style>
