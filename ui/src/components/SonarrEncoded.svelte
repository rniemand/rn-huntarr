<script module lang="ts">
  export interface EncodedEpisode { id: number; episode_number: number; title: string | null; episode_file_id: number; name: string; size: number }
  export interface EncodedShow { id: number; title: string; seasons: { season_number: number; episodes: EncodedEpisode[] }[] }
  // Kept while the app is open, so coming back from a show finds the tree as it was. Keys: `instance/show` and `instance/show/season`.
  const open = $state<Record<string, boolean>>({});
</script>

<script lang="ts">
  import { api, message } from '../lib/api';
  import { toast } from '../lib/toast.svelte';
  import { bytes } from '../lib/sabnzbd';
  import * as icons from '../lib/icons';
  import IconButton from './IconButton.svelte';
  import Modal from './Modal.svelte';
  import Scrubber from './Scrubber.svelte';

  // LIB-56: the episodes with an encoded copy as a file tree (show, season, episode), each with download and delete of that copy.
  let { id, shows, reload }: { id: string; shows: EncodedShow[]; reload: () => Promise<unknown> } = $props();
  let items = $state<HTMLElement>();

  const all = (s: EncodedShow) => s.seasons.flatMap((x) => x.episodes);
  // a file can hold several episodes; it counts once
  const size = (list: EncodedEpisode[]) => bytes([...new Map(list.map((e) => [e.episode_file_id, e.size])).values()].reduce((a, b) => a + b, 0));
  const facts = (list: EncodedEpisode[]) => `${list.length} ${list.length === 1 ? 'episode' : 'episodes'} · ${size(list)}`;
  const code = (season: number, e: EncodedEpisode) => `S${String(season).padStart(2, '0')}E${String(e.episode_number).padStart(2, '0')}`;
  const total = $derived(shows.flatMap(all));

  function setAll(on: boolean) {
    for (const s of shows) {
      open[`${id}/${s.id}`] = on;
      for (const x of s.seasons) open[`${id}/${s.id}/${x.season_number}`] = on;
    }
  }

  let removing = $state<{ file: number; what: string } | null>(null);
  let removeError = $state('');
  let busy = $state(false);
  function ask(s: EncodedShow, e: EncodedEpisode) {
    const codes = s.seasons.flatMap((x) => x.episodes.filter((o) => o.episode_file_id === e.episode_file_id).map((o) => code(x.season_number, o)));
    removeError = '';
    removing = { file: e.episode_file_id, what: `${s.title} ${codes.join(', ')}` };
  }
  async function remove(event: SubmitEvent) {
    event.preventDefault();
    if (!removing) return;
    busy = true;
    try {
      await api('DELETE', `/api/instances/${id}/videofiles/${removing.file}/encoded`);
      toast(`Deleted the encoded copy of ${removing.what}.`);
      removing = null;
      await reload();
    } catch (err) {
      removeError = message(err);
    } finally {
      busy = false;
    }
  }
</script>

{#if shows.length}
  <div class="head">
    <p class="muted small">{shows.length} {shows.length === 1 ? 'show' : 'shows'} · {facts(total)}</p>
    <IconButton icon={icons.expand} label="Expand all" onclick={() => setAll(true)} />
    <IconButton icon={icons.collapse} label="Collapse all" onclick={() => setAll(false)} />
  </div>
  <Scrubber names={shows.map((s) => s.title)} {items} label="Jump to shows by letter">
    <div bind:this={items}>
      {#each shows as s (s.id)}
        {@const key = `${id}/${s.id}`}
        <details bind:open={() => open[key] ?? false, (v) => (open[key] = v)}>
          <summary><strong>{s.title}</strong> <span class="muted small">{facts(all(s))}</span></summary>
          {#if open[key]}
            {#each s.seasons as x (x.season_number)}
              {@const seasonKey = `${key}/${x.season_number}`}
              <details bind:open={() => open[seasonKey] ?? false, (v) => (open[seasonKey] = v)}>
                <summary>{x.season_number === 0 ? 'Specials' : `Season ${x.season_number}`} <span class="muted small">{facts(x.episodes)}</span></summary>
                {#if open[seasonKey]}
                  <ul>
                    {#each x.episodes as e (e.id)}
                      {@const what = code(x.season_number, e)}
                      <li>
                        <a href={`/sonarr/${id}/${s.id}`} title={e.name}>{what}{e.title ? ` – ${e.title}` : ''}</a>
                        <span class="muted small">{bytes(e.size)}</span>
                        <span class="icon-row tight">
                          <IconButton plain icon={icons.saveFile} label={`Download the encoded copy of ${s.title} ${what}`} href={`/api/instances/${id}/videofiles/${e.episode_file_id}/download?encoded=true`} />
                          <IconButton plain icon={icons.trash} label={`Delete the encoded copy of ${s.title} ${what}`} tone="danger" onclick={() => ask(s, e)} />
                        </span>
                      </li>
                    {/each}
                  </ul>
                {/if}
              </details>
            {/each}
          {/if}
        </details>
      {/each}
    </div>
  </Scrubber>
{:else}
  <p class="muted">No episode has an encoded copy yet.</p>
{/if}

<Modal bind:open={() => removing !== null, (v) => { if (!v) removing = null; }} title="Delete encoded copy">
  <form onsubmit={remove}>
    <p>Delete the encoded copy of <strong>{removing?.what}</strong>?</p>
    <p class="muted small">Only the encoded file in the video folder is deleted; the original stays in Sonarr. This can't be undone.</p>
    {#if removeError}<p class="error small" role="alert">{removeError}</p>{/if}
    <div class="actions">
      <button type="button" onclick={() => (removing = null)}>Cancel</button>
      <button class="danger" disabled={busy}>Delete encoded copy</button>
    </div>
  </form>
</Modal>

<style>
  .head { display: flex; align-items: center; gap: 0.35rem; margin-bottom: 0.5rem; }
  .head p { margin: 0 auto 0 0; }
  summary { cursor: pointer; padding: 0.35rem 0.25rem; border-radius: var(--radius-sm); overflow-wrap: anywhere; }
  summary > span { margin-left: 0.4rem; }
  /* the tree's guide lines: each level hangs off its parent's arrow */
  details details, ul { margin: 0 0 0 0.6rem; padding-left: 0.9rem; border-left: 1px solid var(--border); }
  ul { list-style: none; }
  li { display: flex; align-items: center; gap: 0.75rem; padding: 0.1rem 0.25rem; border-radius: var(--radius-sm); }
  li a { flex: 1; min-width: 0; overflow-wrap: anywhere; }
  li > span { flex: none; }
  @media not ((hover: none) and (pointer: coarse)) { summary:hover, li:hover { background: var(--hover); } } /* MOB-12 */
  @media (pointer: coarse) { summary { padding-block: 0.7rem; } } /* MOB-25: tap size */
</style>
