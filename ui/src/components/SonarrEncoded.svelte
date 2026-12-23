<script module lang="ts">
  export interface EncodedEpisode { id: number; episode_number: number; title: string | null; episode_file_id: number; name: string; size: number }
  export interface EncodedShow { id: number; title: string; seasons: { season_number: number; episodes: EncodedEpisode[] }[] }
  // Kept while the app is open, so coming back from a show finds the tree as it was. Keys: `instance/show` and `instance/show/season`.
  const open = $state<Record<string, boolean>>({});
</script>

<script lang="ts">
  import { ApiError, api, message } from '../lib/api';
  import { toast } from '../lib/toast.svelte';
  import { bytes } from '../lib/sabnzbd';
  import * as icons from '../lib/icons';
  import IconButton from './IconButton.svelte';
  import Modal from './Modal.svelte';
  import Scrubber from './Scrubber.svelte';
  import Count from './Count.svelte';
  import { formatCount } from '../lib/count';

  // LIB-56: the episodes with an encoded copy as a file tree (show, season, episode), each with download and delete of that copy; a show or season can be deleted whole.
  let { id, shows, reload }: { id: string; shows: EncodedShow[]; reload: () => Promise<unknown> } = $props();
  let items = $state<HTMLElement>();

  const all = (s: EncodedShow) => s.seasons.flatMap((x) => x.episodes);
  // a file can hold several episodes; it counts once
  const size = (list: EncodedEpisode[]) => bytes([...new Map(list.map((e) => [e.episode_file_id, e.size])).values()].reduce((a, b) => a + b, 0));
  const facts = (list: EncodedEpisode[]) => `${formatCount(list.length)} ${list.length === 1 ? 'episode' : 'episodes'} · ${size(list)}`;
  const code = (season: number, e: EncodedEpisode) => `S${String(season).padStart(2, '0')}E${String(e.episode_number).padStart(2, '0')}`;
  const total = $derived(shows.flatMap(all));

  function setAll(on: boolean) {
    for (const s of shows) {
      open[`${id}/${s.id}`] = on;
      for (const x of s.seasons) open[`${id}/${s.id}/${x.season_number}`] = on;
    }
  }

  // LIB-58: one file's copy, or every copy of a season or show. `files` are the ones still to delete, so a retry carries on.
  interface Removal { files: number[]; total: number; what: string; facts: string }
  let removing = $state.raw<Removal | null>(null);
  let left = $state(0);
  let removeError = $state('');
  let busy = $state(false);
  function ask(what: string, list: EncodedEpisode[]) {
    const files = [...new Set(list.map((e) => e.episode_file_id))];
    removeError = '';
    left = files.length;
    removing = { files, total: files.length, what, facts: facts(list) };
  }
  function askEpisode(s: EncodedShow, e: EncodedEpisode) {
    const codes = s.seasons.flatMap((x) => x.episodes.filter((o) => o.episode_file_id === e.episode_file_id).map((o) => code(x.season_number, o)));
    ask(`${s.title} ${codes.join(', ')}`, [e]);
  }
  const seasonName = (n: number) => (n === 0 ? 'Specials' : `Season ${n}`);
  async function remove(event: SubmitEvent) {
    event.preventDefault();
    const job = removing;
    if (!job || busy) return;
    busy = true;
    removeError = '';
    let failed = '';
    try {
      // one at a time; closing the dialog stops it after the current file
      while (job.files.length && removing === job) {
        try {
          await api('DELETE', `/api/instances/${id}/videofiles/${job.files[0]}/encoded`);
        } catch (err) {
          if (!(job.total > 1 && err instanceof ApiError && err.status === 404)) throw err; // among several, one that's already gone is fine
        }
        job.files.shift();
        left = job.files.length;
      }
    } catch (err) {
      failed = message(err);
    }
    const done = job.total - job.files.length;
    const some = `Deleted ${formatCount(done)} of ${formatCount(job.total)} encoded copies of ${job.what}.`;
    if (!job.files.length) toast(job.total > 1 ? `Deleted the ${formatCount(job.total)} encoded copies of ${job.what}.` : `Deleted the encoded copy of ${job.what}.`);
    else if (removing !== job) toast(`${some} ${failed}`.trim(), !failed);
    else removeError = job.total > 1 ? `${some} ${failed}` : failed;
    if (!job.files.length && removing === job) removing = null;
    if (done) await reload().catch((err) => toast(message(err), false));
    busy = false;
  }
</script>

<!-- beside the row, not in its <summary>, where a button would be nested in another control -->
{#snippet del(what: string, list: EncodedEpisode[])}
  <span class="del"><IconButton plain icon={icons.trash} label={`Delete every encoded copy of ${what}`} tone="danger" onclick={() => ask(what, list)} /></span>
{/snippet}

{#if shows.length}
  <div class="head">
    <p class="muted small"><Count n={shows.length} /> {shows.length === 1 ? 'show' : 'shows'} · {facts(total)}</p>
    <IconButton icon={icons.expand} label="Expand all" onclick={() => setAll(true)} />
    <IconButton icon={icons.collapse} label="Collapse all" onclick={() => setAll(false)} />
  </div>
  <Scrubber names={shows.map((s) => s.title)} {items} label="Jump to shows by letter">
    <div bind:this={items}>
      {#each shows as s (s.id)}
        {@const key = `${id}/${s.id}`}
        <div class="node"><details bind:open={() => open[key] ?? false, (v) => (open[key] = v)}>
          <summary><strong>{s.title}</strong> <span class="muted small">{facts(all(s))}</span></summary>
          {#if open[key]}
            {#each s.seasons as x (x.season_number)}
              {@const seasonKey = `${key}/${x.season_number}`}
              <div class="node"><details bind:open={() => open[seasonKey] ?? false, (v) => (open[seasonKey] = v)}>
                <summary>{seasonName(x.season_number)} <span class="muted small">{facts(x.episodes)}</span></summary>
                {#if open[seasonKey]}
                  <ul>
                    {#each x.episodes as e (e.id)}
                      {@const what = code(x.season_number, e)}
                      <li>
                        <a href={`/sonarr/${id}/${s.id}`} title={e.name}>{what}{e.title ? ` – ${e.title}` : ''}</a>
                        <span class="muted small">{bytes(e.size)}</span>
                        <span class="icon-row tight">
                          <IconButton plain icon={icons.saveFile} label={`Download the encoded copy of ${s.title} ${what}`} href={`/api/instances/${id}/videofiles/${e.episode_file_id}/download?encoded=true`} />
                          <IconButton plain icon={icons.trash} label={`Delete the encoded copy of ${s.title} ${what}`} tone="danger" onclick={() => askEpisode(s, e)} />
                        </span>
                      </li>
                    {/each}
                  </ul>
                {/if}
              </details>
              {@render del(`${s.title} ${seasonName(x.season_number)}`, x.episodes)}</div>
            {/each}
          {/if}
        </details>
        {@render del(s.title, all(s))}</div>
      {/each}
    </div>
  </Scrubber>
{:else}
  <p class="muted">No episode has an encoded copy yet.</p>
{/if}

<Modal bind:open={() => removing !== null, (v) => { if (!v) removing = null; }} title={removing && removing.total > 1 ? 'Delete encoded copies' : 'Delete encoded copy'}>
  <form onsubmit={remove}>
    {#if removing && removing.total > 1}
      <p>Delete all <Count n={removing.total} /> encoded copies of <strong>{removing.what}</strong> ({removing.facts})?</p>
      <p class="muted small">Only the encoded files in the video folder are deleted; the originals stay in Sonarr. This can't be undone.</p>
      {#if busy}<p class="muted small" role="status"><Count n={removing.total - left} /> of <Count n={removing.total} /> deleted. Cancel stops after the current file.</p>{/if}
    {:else}
      <p>Delete the encoded copy of <strong>{removing?.what}</strong>?</p>
      <p class="muted small">Only the encoded file in the video folder is deleted; the original stays in Sonarr. This can't be undone.</p>
    {/if}
    {#if removeError}<p class="error small" role="alert">{removeError}</p>{/if}
    <div class="actions">
      <button type="button" onclick={() => (removing = null)}>Cancel</button>
      <button class="danger" disabled={busy}>{removing && removing.total > 1 ? `Delete ${formatCount(left)} encoded ${left === 1 ? 'copy' : 'copies'}` : 'Delete encoded copy'}</button>
    </div>
  </form>
</Modal>

<style>
  .head { display: flex; align-items: center; gap: 0.35rem; margin-bottom: 0.5rem; }
  .head p { margin: 0 auto 0 0; }
  .node { position: relative; }
  .del { position: absolute; top: 0.2rem; right: 0.25rem; }
  summary { cursor: pointer; padding: 0.35rem 2.25rem 0.35rem 0.25rem; border-radius: var(--radius-sm); overflow-wrap: anywhere; }
  summary > span { margin-left: 0.4rem; }
  /* the tree's guide lines: each level hangs off its parent's arrow */
  details .node, ul { margin: 0 0 0 0.6rem; padding-left: 0.9rem; border-left: 1px solid var(--border); }
  ul { list-style: none; }
  li { display: flex; align-items: center; gap: 0.75rem; padding: 0.1rem 0.25rem; border-radius: var(--radius-sm); }
  li a { flex: 1; min-width: 0; overflow-wrap: anywhere; }
  li > span { flex: none; }
  @media not ((hover: none) and (pointer: coarse)) { summary:hover, li:hover { background: var(--hover); } } /* MOB-12 */
  @media (pointer: coarse) { summary { padding-block: 0.7rem; padding-right: 3.25rem; } } /* MOB-25: tap size */
</style>
