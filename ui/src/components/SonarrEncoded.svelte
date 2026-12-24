<script module lang="ts">
  export interface EncodedEpisode { id: number; episode_number: number; title: string | null; episode_file_id: number; name: string; size: number }
  export interface EncodedShow { id: number; title: string; seasons: { season_number: number; episodes: EncodedEpisode[] }[] }
  // Kept while the app is open, so coming back from a show finds the tree and the search as they were.
  // Keys: `search|instance/show` and `search|instance/show/season`: each search opens its own matches.
  const open = $state<Record<string, boolean>>({});
  const filters: Record<string, string> = {};
  const sorts = { size: true };
</script>

<script lang="ts">
  import { untrack } from 'svelte';
  import { ApiError, api, message } from '../lib/api';
  import { toast } from '../lib/toast.svelte';
  import { bytes } from '../lib/sabnzbd';
  import { gallerySortKey, matches, savedGallerySort, sortGallery } from '../lib/library';
  import { pickPage } from '../lib/pick';
  import { Picker } from '../lib/pick.svelte';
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
  const sum = (list: EncodedEpisode[]) => [...new Map(list.map((e) => [e.episode_file_id, e.size])).values()].reduce((a, b) => a + b, 0);
  const size = (list: EncodedEpisode[]) => bytes(sum(list));
  const facts = (list: EncodedEpisode[]) => `${formatCount(list.length)} ${list.length === 1 ? 'episode' : 'episodes'} · ${size(list)}`;
  const code = (season: number, e: EncodedEpisode) => `S${String(season).padStart(2, '0')}E${String(e.episode_number).padStart(2, '0')}`;
  const seasonName = (n: number) => (n === 0 ? 'Specials' : `Season ${n}`);

  // LIB-80: the search (show, season, episode and file names); everything below goes by what it shows. A file holding several
  // episodes is shown with all of them when one matches, as they are deleted together.
  let filter = $state(untrack(() => filters[id] ?? ''));
  $effect(() => {
    filters[id] = filter;
  });
  const q = $derived(filter.trim().toLowerCase());
  let gone = $state.raw(new Set<number>()); // deleted, until the tree is read again
  function narrow(s: EncodedShow): EncodedShow {
    const hits = new Set(s.seasons.flatMap((x) => x.episodes.filter((e) => !gone.has(e.episode_file_id)
      && matches(`${s.title} ${seasonName(x.season_number)} ${code(x.season_number, e)} ${e.title ?? ''} ${e.name}`, q)).map((e) => e.episode_file_id)));
    return { ...s, seasons: s.seasons.map((x) => ({ ...x, episodes: x.episodes.filter((e) => hits.has(e.episode_file_id)) })).filter((x) => x.episodes.length) };
  }
  // LIB-81: as the Backups tab (ENC-32), shows, seasons and episodes alike
  let sort = $state(savedGallerySort('sonarr-encoded', sorts));
  $effect(() => localStorage.setItem(gallerySortKey('sonarr-encoded'), sort));
  const shown = $derived.by(() => {
    const found = q || gone.size ? shows.map(narrow).filter((s) => s.seasons.length) : shows;
    if (!sort) return found;
    return sortGallery(found.map((s) => ({ ...s, seasons: sortGallery(s.seasons.map((x) => ({ ...x, episodes: sortGallery(x.episodes, (e) => e.size, (e) => code(x.season_number, e)) })),
      (x) => sum(x.episodes), (x) => seasonName(x.season_number)) })), (s) => sum(all(s)), (s) => s.title);
  });
  const total = $derived(shown.flatMap(all));
  const reveal = $derived(!!q && total.length <= 500); // a search opens what it found, unless that's too much to draw
  const isOpen = (key: string, name: string) => open[key] ?? (reveal && !matches(name, q)); // a match on the name itself needs no opening

  function setAll(on: boolean) {
    for (const s of shown) {
      open[`${q}|${id}/${s.id}`] = on;
      for (const x of s.seasons) open[`${q}|${id}/${s.id}/${x.season_number}`] = on;
    }
  }

  // LIB-80: the ticked files, by episode_file_id
  const picker = new Picker();
  const isPicked = (e: EncodedEpisode) => picker.ids.has(e.episode_file_id);
  const fileIds = (list: EncodedEpisode[]) => [...new Set(list.map((e) => e.episode_file_id))];
  const picked = $derived(total.filter(isPicked)); // only what is shown counts, so nothing unseen is deleted
  const unseen = $derived(q ? shows.flatMap(all).filter((e) => isPicked(e) && !gone.has(e.episode_file_id)).length - picked.length : 0);
  const toggle = (list: EncodedEpisode[]) => (picker.ids = pickPage(picker.ids, fileIds(list)));
  let height = $state(0);
  $effect(() => { // so a jump by letter stops below the bar (Scrubber)
    document.documentElement.style.setProperty('--bulk-height', `${height}px`);
    return () => document.documentElement.style.removeProperty('--bulk-height');
  });

  // LIB-58: one file's copy, or every copy of a season or show. `files` are the ones still to delete, so a retry carries on.
  interface Removal { files: number[]; total: number; what: string; facts: string }
  let removing = $state.raw<Removal | null>(null);
  let left = $state(0);
  let removeError = $state('');
  let busy = $state(false);
  function ask(what: string, list: EncodedEpisode[]) {
    const files = fileIds(list);
    removeError = '';
    left = files.length;
    removing = { files, total: files.length, what, facts: facts(list) };
  }
  function askEpisode(s: EncodedShow, e: EncodedEpisode) {
    const codes = s.seasons.flatMap((x) => x.episodes.filter((o) => o.episode_file_id === e.episode_file_id).map((o) => code(x.season_number, o)));
    ask(`${s.title} ${codes.join(', ')}`, [e]);
  }
  function askPicked() {
    const show = shown.find((s) => all(s).some(isPicked));
    if (show && fileIds(picked).length === 1) askEpisode(show, picked[0]);
    else ask('the selected episodes', picked);
  }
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
        const file = job.files.shift()!;
        gone = new Set(gone).add(file); // out of the tree at once: reading it again can take a while
        picker.ids = new Set([...picker.ids].filter((k) => k !== file)); // a new copy of it isn't ticked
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
    gone = new Set();
    busy = false;
  }
</script>

<!-- beside the row, not in its <summary>, where a button would be nested in another control -->
{#snippet del(what: string, list: EncodedEpisode[])}
  <span class="del"><IconButton plain icon={icons.trash} label={`Delete every encoded copy of ${what}`} tone="danger" onclick={() => ask(what, list)} /></span>
{/snippet}

{#snippet tick(what: string, list: EncodedEpisode[])}
  {@const n = list.filter(isPicked).length}
  <input type="checkbox" checked={n === list.length} indeterminate={n > 0 && n < list.length} onchange={() => toggle(list)} aria-label={`Select every encoded copy of ${what}`} />
{/snippet}

{#if shows.length}
  <div class="library-filters">
    <input type="search" placeholder="Search shows, episodes or files" aria-label="Search encoded episodes" bind:value={filter} />
    <select aria-label="Sort encoded episodes" bind:value={sort}>
      <option value="">A–Z</option>
      <option value="size">Largest first</option>
    </select>
  </div>
  <div class="head">
    <p class="muted small" role="status"><Count n={shown.length} /> {shown.length === 1 ? 'show' : 'shows'} · {facts(total)}</p>
    <IconButton icon={icons.expand} label="Expand all" onclick={() => setAll(true)} />
    <IconButton icon={icons.collapse} label="Collapse all" onclick={() => setAll(false)} />
  </div>
  <div class="bulk pick" bind:offsetHeight={height} role="toolbar" aria-label="Selected episodes">
    <strong class="small" role="status"><Count n={picked.length} /> selected{picked.length ? ` · ${size(picked)}` : ''}</strong>
    {#if unseen > 0}<span class="muted small">{formatCount(unseen)} more outside the search, left alone</span>{/if}
    <button type="button" class="link small" disabled={busy || !total.length} onclick={() => toggle(total)}>{total.length && picked.length === total.length ? 'Select none' : 'Select all'}</button>
    <IconButton labelled icon={icons.trash} text="Delete" label="Delete the encoded copies of the selected episodes" tone="danger" disabled={busy || !picked.length} onclick={askPicked} />
  </div>
  <Scrubber names={sort ? [] : shown.map((s) => s.title)} {items} label="Jump to shows by letter">
    <div bind:this={items}>
      {#each shown as s (s.id)}
        {@const key = `${q}|${id}/${s.id}`}
        <div class="node">{@render tick(s.title, all(s))}<details bind:open={() => isOpen(key, s.title), (v) => (open[key] = v)}>
          <summary><strong>{s.title}</strong> <span class="muted small">{facts(all(s))}</span></summary>
          {#if isOpen(key, s.title)}
            {#each s.seasons as x (x.season_number)}
              {@const seasonKey = `${key}/${x.season_number}`}
              {@const season = `${s.title} ${seasonName(x.season_number)}`}
              <div class="node">{@render tick(season, x.episodes)}<details bind:open={() => isOpen(seasonKey, season), (v) => (open[seasonKey] = v)}>
                <summary>{seasonName(x.season_number)} <span class="muted small">{facts(x.episodes)}</span></summary>
                {#if isOpen(seasonKey, season)}
                  <ul>
                    {#each x.episodes as e (e.id)}
                      {@const what = code(x.season_number, e)}
                      <li>
                        <input type="checkbox" checked={isPicked(e)} onclick={(ev) => picker.pick(fileIds(x.episodes), e.episode_file_id, ev.shiftKey)} aria-label={`Select ${s.title} ${what}`} />
                        <a href={`/sonarr/${id}/${s.id}/${x.season_number}`} title={e.name}>{what}{e.title ? ` – ${e.title}` : ''}</a>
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
              {@render del(q ? `${season} that match the search` : season, x.episodes)}</div>
            {/each}
          {/if}
        </details>
        {@render del(q ? `${s.title} that match the search` : s.title, all(s))}</div>
      {:else}
        <p class="muted">No encoded episode matches.{#if q} <button type="button" class="link" onclick={() => (filter = '')}>Clear the search</button>{/if}</p>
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
  .head { display: flex; align-items: center; gap: 0.35rem; }
  .head p { margin: 0 auto 0 0; }
  /* in view while the tree scrolls: under the player, over the rows and the letter bar */
  .pick { position: sticky; top: calc(var(--topbar-height, 0px) + var(--player-height, 0px) + 0.25rem); z-index: 6; }
  .node { position: relative; display: flex; align-items: flex-start; gap: 0.4rem; }
  .node > input { margin-top: 0.6rem; }
  input:indeterminate { background: var(--accent); border-color: var(--accent); } /* some ticked: a dash */
  input:indeterminate::before { transform: none; clip-path: inset(40% 5%); }
  details { flex: 1; min-width: 0; }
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
  @media (pointer: coarse) { summary { padding-block: 0.7rem; padding-right: 3.25rem; } .node > input { margin-top: 0.95rem; } } /* MOB-25: tap size */
  /* on a phone the size and buttons go below the title, which would be a letter wide beside them */
  @media (max-width: 600px) { li { flex-wrap: wrap; row-gap: 0; } li > a { flex-basis: calc(100% - 3.5rem); } li > .muted { margin-left: auto; } }
</style>
