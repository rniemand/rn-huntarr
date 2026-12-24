<script module lang="ts">
  // Kept while the app is open, so coming back from an album finds the tree and the search as they were.
  // Keys: `search|instance/artist` and `search|instance/artist/album`: each search opens its own matches.
  const open = $state<Record<string, boolean>>({});
  const filters: Record<string, string> = {};
  const sorts = { size: true };
</script>

<script lang="ts">
  import { untrack } from 'svelte';
  import { ApiError, api, message } from '../lib/api';
  import { toast } from '../lib/toast.svelte';
  import { Cached } from '../lib/cache.svelte';
  import { bytes } from '../lib/sabnzbd';
  import { pickPage } from '../lib/pick';
  import { Picker } from '../lib/pick.svelte';
  import { gallerySortKey, matches, savedGallerySort, sortGallery } from '../lib/library';
  import * as icons from '../lib/icons';
  import CacheNotice from './CacheNotice.svelte';
  import IconButton from './IconButton.svelte';
  import LoadError from './LoadError.svelte';
  import Modal from './Modal.svelte';
  import Scrubber from './Scrubber.svelte';
  import Count from './Count.svelte';
  import { formatCount } from '../lib/count';

  // ENC-30: the originals in the backup folder as a file tree (artist, album, file), to tick and delete, or restore (ENC-37).
  let { id, refresh = 0 }: { id: string; refresh?: number } = $props();
  interface Backup { job_id: number; name: string; size: number }
  interface Artist { id: number; name: string; albums: { id: number; title: string; files: Backup[] }[] }

  let artists = $state.raw<Artist[] | null>(null);
  let error = $state('');
  const data = new Cached<Artist[]>(() => `/api/instances/${id}/backups`, (a) => { artists = a; error = ''; });
  export const reloading = () => data.reloading; // for the page's Reload button (UI-65)
  const failed = (e: unknown) => (artists ? toast(message(e), false) : (error = message(e)));
  const opened = untrack(() => refresh); // a Reload before this tab was opened isn't one of it
  $effect(() => {
    data.load(refresh > opened).catch(failed);
  });

  const all = (a: Artist) => a.albums.flatMap((x) => x.files);
  const count = (n: number) => `${formatCount(n)} ${n === 1 ? 'file' : 'files'}`;
  const size = (list: Backup[]) => bytes(sum(list));
  const facts = (list: Backup[]) => `${count(list.length)} · ${size(list)}`;

  // ENC-32: the search (artist, album and file names) and the sort; everything below goes by what they show.
  let filter = $state(untrack(() => filters[id] ?? ''));
  $effect(() => {
    filters[id] = filter;
  });
  let sort = $state(savedGallerySort('lidarr-backups', sorts));
  $effect(() => localStorage.setItem(gallerySortKey('lidarr-backups'), sort));
  const q = $derived(filter.trim().toLowerCase());
  const sum = (list: Backup[]) => list.reduce((n, f) => n + f.size, 0);
  const shown = $derived.by(() => {
    const found = !q ? (artists ?? []) : (artists ?? []).map((a) => ({ ...a, albums: a.albums
      .map((x) => ({ ...x, files: x.files.filter((f) => matches(`${a.name} ${x.title} ${f.name}`, q)) })).filter((x) => x.files.length) })).filter((a) => a.albums.length);
    if (!sort) return found;
    return sortGallery(found.map((a) => ({ ...a, albums: sortGallery(a.albums.map((x) => ({ ...x, files: sortGallery(x.files, (f) => f.size, (f) => f.name) })),
      (x) => sum(x.files), (x) => x.title) })), (a) => sum(all(a)), (a) => a.name);
  });
  const total = $derived(shown.flatMap(all));
  const reveal = $derived(!!q && total.length <= 500); // a search opens what it found, unless that's too much to draw
  const isOpen = (key: string, name: string) => open[key] ?? (reveal && !matches(name, q)); // a match on the name itself needs no opening

  function setAll(on: boolean) {
    for (const a of shown) {
      open[`${q}|${id}/${a.id}`] = on;
      for (const x of a.albums) open[`${q}|${id}/${a.id}/${x.id}`] = on;
    }
  }

  const picker = new Picker();
  const picked = $derived(total.filter((f) => picker.ids.has(f.job_id))); // only what is shown counts, so nothing unseen is deleted
  const unseen = $derived(q ? (artists ?? []).flatMap(all).filter((f) => picker.ids.has(f.job_id)).length - picked.length : 0);
  const toggle = (list: Backup[]) => (picker.ids = pickPage(picker.ids, list.map((f) => f.job_id)));
  let items = $state<HTMLElement>();
  let height = $state(0);
  $effect(() => { // so a jump by letter stops below the bar (Scrubber)
    document.documentElement.style.setProperty('--bulk-height', `${height}px`);
    return () => document.documentElement.style.removeProperty('--bulk-height');
  });

  // `steps` are the ones still to do, so a retry carries on: a file each to delete, an album each to restore, so Lidarr rescans it once.
  interface Step { files: Backup[]; run: () => Promise<unknown> }
  interface Batch { restore: boolean; steps: Step[]; total: number; facts: string }
  let removing = $state.raw<Batch | null>(null);
  let left = $state(0);
  let removeError = $state('');
  let busy = $state(false);
  function ask(restore: boolean) {
    removeError = '';
    left = picked.length;
    const steps = !restore ? picked.map((f): Step => ({ files: [f], run: () => api('DELETE', `/api/encoding/jobs/${f.job_id}/backup`) }))
      : shown.flatMap((a) => a.albums).map((x): Step => {
        const files = x.files.filter((f) => picker.ids.has(f.job_id));
        return { files, run: () => api('POST', `/api/instances/${id}/albums/${x.id}/restore`, { job_ids: files.map((f) => f.job_id) }) };
      }).filter((s) => s.files.length);
    removing = { restore, steps, total: picked.length, facts: facts(picked) };
  }
  async function remove(event: SubmitEvent) {
    event.preventDefault();
    const job = removing;
    if (!job || busy) return;
    busy = true;
    removeError = '';
    let problem = '';
    const before = job.total - left; // done by an earlier try
    const gone = new Set<number>();
    try {
      // one at a time; closing the dialog stops it after the current one
      while (job.steps.length && removing === job) {
        try {
          await job.steps[0].run();
        } catch (err) {
          if (job.restore || !(err instanceof ApiError && err.status === 404)) throw err; // a file that's already gone is fine
        }
        for (const f of job.steps.shift()!.files) gone.add(f.job_id);
        left = job.total - gone.size - before;
      }
    } catch (err) {
      problem = message(err);
      if (job.restore) { // some of the album's files may be back: the list says which
        await data.load().catch(() => {});
        const listed = new Set((artists ?? []).flatMap(all).map((f) => f.job_id));
        const step = job.steps[0];
        for (const f of step.files) if (!listed.has(f.job_id)) gone.add(f.job_id);
        step.files = step.files.filter((f) => listed.has(f.job_id));
        if (!step.files.length) job.steps.shift();
        left = job.total - gone.size - before;
      }
    }
    // out of the tree at once: the reload below can take a while with a big library, or fail
    artists = (artists ?? []).map((a) => ({ ...a, albums: a.albums.map((x) => ({ ...x, files: x.files.filter((f) => !gone.has(f.job_id)) })).filter((x) => x.files.length) }))
      .filter((a) => a.albums.length);
    const some = `${job.restore ? 'Restored' : 'Deleted'} ${formatCount(job.total - left)} of ${count(job.total)}.`;
    if (!job.steps.length) toast(job.restore ? `Restored ${count(job.total)}. Lidarr is rescanning the folders.` : `Deleted ${count(job.total)} from the backup folder.`);
    else if (removing !== job) toast(`${some} ${problem}`.trim(), !problem);
    else removeError = `${some} ${problem}`;
    if (!job.steps.length && removing === job) removing = null;
    if (gone.size && !(job.restore && problem)) await data.load().catch(failed); // else just read, above
    busy = false;
  }
</script>

<!-- beside the row, not in its <summary>, where a tick box would be nested in another control -->
{#snippet tick(what: string, list: Backup[])}
  {@const n = list.filter((f) => picker.ids.has(f.job_id)).length}
  <input type="checkbox" checked={n === list.length} indeterminate={n > 0 && n < list.length} onchange={() => toggle(list)} aria-label={`Select every backup of ${what}`} />
{/snippet}

<CacheNotice meta={data.meta} app="Lidarr" />
{#if error}
  <LoadError text={error} />
{:else if artists === null}
  <div class="skeleton" role="status" aria-label="Loading"></div>
{:else if artists.length}
  <div class="library-filters">
    <input type="search" placeholder="Search artists, albums or files" aria-label="Search backups" bind:value={filter} />
    <select aria-label="Sort backups" bind:value={sort}>
      <option value="">A–Z</option>
      <option value="size">Largest first</option>
    </select>
  </div>
  <div class="head">
    <p class="muted small" role="status"><Count n={shown.length} /> {shown.length === 1 ? 'artist' : 'artists'} · {facts(total)}</p>
    <IconButton icon={icons.expand} label="Expand all" onclick={() => setAll(true)} />
    <IconButton icon={icons.collapse} label="Collapse all" onclick={() => setAll(false)} />
  </div>
  <div class="bulk pick" bind:offsetHeight={height} role="toolbar" aria-label="Selected backups">
    <strong class="small" role="status"><Count n={picked.length} /> selected{picked.length ? ` · ${size(picked)}` : ''}</strong>
    {#if unseen > 0}<span class="muted small">{formatCount(unseen)} more outside the search, left alone</span>{/if}
    <button type="button" class="link small" disabled={busy || !total.length} onclick={() => toggle(total)}>{total.length && picked.length === total.length ? 'Select none' : 'Select all'}</button>
    <IconButton labelled icon={icons.restore} text="Restore" label="Restore the selected originals to the library" disabled={busy || !picked.length} onclick={() => ask(true)} />
    <IconButton labelled icon={icons.trash} text="Delete" label="Delete the selected backups" tone="danger" disabled={busy || !picked.length} onclick={() => ask(false)} />
  </div>
  <Scrubber names={sort ? [] : shown.map((a) => a.name)} {items} label="Jump to artists by letter">
    <div bind:this={items}>
      {#each shown as a (a.id)}
        {@const key = `${q}|${id}/${a.id}`}
        <div class="node">{@render tick(a.name, all(a))}<details bind:open={() => isOpen(key, a.name), (v) => (open[key] = v)}>
          <summary><strong>{a.name}</strong> <span class="muted small">{facts(all(a))}</span></summary>
          {#if isOpen(key, a.name)}
            {#each a.albums as x (x.id)}
              {@const albumKey = `${key}/${x.id}`}
              {@const albumName = `${a.name} ${x.title}`}
              <div class="node">{@render tick(`${a.name} – ${x.title}`, x.files)}<details bind:open={() => isOpen(albumKey, albumName), (v) => (open[albumKey] = v)}>
                <summary>{x.title} <span class="muted small">{facts(x.files)}</span></summary>
                {#if isOpen(albumKey, albumName)}
                  <ul>
                    {#each x.files as f (f.job_id)}
                      <li>
                        <input type="checkbox" checked={picker.ids.has(f.job_id)} onclick={(e) => picker.pick(x.files.map((o) => o.job_id), f.job_id, e.shiftKey)} aria-label={`Select ${f.name}`} />
                        <a href={`/lidarr/${id}/${a.id}/${x.id}`}>{f.name}</a>
                        <span class="muted small">{bytes(f.size)}</span>
                      </li>
                    {/each}
                  </ul>
                {/if}
              </details></div>
            {/each}
          {/if}
        </details></div>
      {:else}
        <p class="muted">No backup matches. <button type="button" class="link" onclick={() => (filter = '')}>Clear the search</button></p>
      {/each}
    </div>
  </Scrubber>
{:else}
  <p class="muted">No backed up music. Originals are kept here when “Back up originals” is on in <a href="/settings#encoding">Settings → Encoding</a>.</p>
{/if}

<Modal bind:open={() => removing !== null, (v) => { if (!v) removing = null; }} title={removing?.restore ? 'Restore original files' : 'Delete backed up files'}>
  <form onsubmit={remove}>
    {#if removing?.restore}
      <p>Put <strong>{removing.facts}</strong> back in the library from the backup folder?</p>
      <p class="muted small">The encoded files made from them are deleted, and Lidarr rescans their folders.</p>
    {:else}
      <p>Delete <strong>{removing?.facts}</strong> from the backup folder?</p>
      <p class="muted small">These are the original source files. The encoded files in your library stay, but can't be restored to the originals any more. This can't be undone.</p>
    {/if}
    {#if busy && removing}<p class="muted small" role="status"><Count n={removing.total - left} /> of <Count n={removing.total} /> {removing.restore ? 'restored. Cancel stops after the current album' : 'deleted. Cancel stops after the current file'}.</p>{/if}
    {#if removeError}<p class="error small" role="alert">{removeError}</p>{/if}
    <div class="actions">
      <button type="button" onclick={() => (removing = null)}>Cancel</button>
      <button class="danger" disabled={busy}>{removing?.restore ? 'Restore' : 'Delete'} {count(left)}</button>
    </div>
  </form>
</Modal>

<style>
  .head { display: flex; align-items: center; gap: 0.35rem; }
  .head p { margin: 0 auto 0 0; }
  /* in view while the tree scrolls: under the player, over the rows and the letter bar */
  .pick { position: sticky; top: calc(var(--topbar-height, 0px) + var(--player-height, 0px) + 0.25rem); z-index: 6; }
  .node { display: flex; align-items: flex-start; gap: 0.4rem; }
  .node > input { margin-top: 0.6rem; }
  input:indeterminate { background: var(--accent); border-color: var(--accent); } /* some ticked: a dash */
  input:indeterminate::before { transform: none; clip-path: inset(40% 5%); }
  details { flex: 1; min-width: 0; }
  summary { cursor: pointer; padding: 0.35rem 0.25rem; border-radius: var(--radius-sm); overflow-wrap: anywhere; }
  summary > span { margin-left: 0.4rem; }
  /* the tree's guide lines: each level hangs off its parent's arrow */
  details .node, ul { margin: 0 0 0 0.6rem; padding-left: 0.9rem; border-left: 1px solid var(--border); }
  ul { list-style: none; }
  li { display: flex; align-items: center; gap: 0.75rem; padding: 0.2rem 0.25rem; border-radius: var(--radius-sm); }
  li a { flex: 1; min-width: 0; overflow-wrap: anywhere; }
  li > span { flex: none; }
  @media not ((hover: none) and (pointer: coarse)) { summary:hover, li:hover { background: var(--hover); } } /* MOB-12 */
  @media (pointer: coarse) { summary { padding-block: 0.7rem; } .node > input { margin-top: 0.95rem; } li { padding-block: 0.6rem; } } /* MOB-25: tap size */
</style>
