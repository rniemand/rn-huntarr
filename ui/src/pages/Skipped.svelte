<script lang="ts">
  import { untrack } from 'svelte';
  import LoadError from '../components/LoadError.svelte';
  import IconButton from '../components/IconButton.svelte';
  import * as icons from '../lib/icons';
  import { formatCount } from '../lib/count';
  import { date, matches } from '../lib/library';
  import { listView } from '../lib/paged.svelte';
  import { skippedArtists, skippedAlbums, loadSkipped, toggleAlbum, toggleArtist } from '../lib/skipped.svelte';

  // SKIP-01/02: the artists or the albums skipped, each a list of its own in My Songs; each can be let back in.
  let { kind }: { kind: 'artists' | 'albums' } = $props(); // the page is built again for each
  const albums = $derived(kind === 'albums');
  interface Row { key: string; name: string; artist: string; href: string; artistHref: string; at: string; remove: () => unknown }
  const rows = $derived<Row[]>(albums
    ? Object.entries(skippedAlbums).map(([key, a]) => ({ key, name: a.album, artist: a.artist, href: `/lidarr/${a.instance_id}/${a.artist_id}/${a.album_id}`,
      artistHref: `/lidarr/${a.instance_id}/${a.artist_id}`, at: a.skipped_at, remove: () => toggleAlbum(a.instance_id, a.album_id, a.album, a.artist_id, a.artist) }))
    : Object.entries(skippedArtists).map(([key, a]) => ({ key, name: a.artist, artist: a.artist, href: `/lidarr/${a.instance_id}/${a.artist_id}`,
      artistHref: '', at: a.skipped_at, remove: () => toggleArtist(a.instance_id, a.artist_id, a.artist) })));

  // SKIP-03: search and sort
  const view = untrack(() => listView(`skipped ${kind}`));
  let query = $state(view.query);
  $effect(() => void (view.query = query));
  type Column = 'name' | 'artist' | 'at';
  const columns = $derived<[Column, string][]>(albums ? [['name', 'Album'], ['artist', 'Artist'], ['at', 'Skipped']] : [['name', 'Artist'], ['at', 'Skipped']]);
  let sort = $state<Column>(untrack(() => albums) ? 'artist' : 'name');
  let desc = $state(false);
  function sortBy(c: Column) {
    desc = sort === c ? !desc : c === 'at'; // the last skipped first
    sort = c;
  }
  const shown = $derived(rows.filter((r) => matches(`${r.artist} ${r.name}`, query))
    .sort((a, b) => a[sort].localeCompare(b[sort]) * (desc ? -1 : 1) || a.name.localeCompare(b.name)));
</script>

{#await loadSkipped()}
  <div class="skeleton" role="status" aria-label="Loading"></div>
{:then error}
  {#if error}
    <LoadError text={error} />
  {:else if rows.length}
    <p class="muted small">Never picked by Shuffle or continuous play. You can still play and queue them yourself.</p>
    <div class="library-filters">
      <input type="search" bind:value={query} placeholder={albums ? 'Search albums or artists' : 'Search artists'} aria-label={`Search skipped ${kind}`} />
      <span class="muted small" role="status">{query.trim() ? `${formatCount(shown.length)} of ` : ''}{formatCount(rows.length)} {rows.length === 1 ? kind.slice(0, -1) : kind}</span>
    </div>
    <div class="card table-wrap">
      <table class="stack headed">
        <thead><tr>
          {#each columns as [c, label] (c)}
            <th aria-sort={sort !== c ? 'none' : desc ? 'descending' : 'ascending'}><button type="button" class="link" onclick={() => sortBy(c)}>{label}</button></th>
          {/each}
          <th aria-label="Actions"></th></tr></thead>
        <tbody>
          {#each shown as r (r.key)}
            <tr>
              <td class="primary"><a href={r.href}>{r.name || (albums ? 'Album' : 'Artist')}</a></td>
              {#if albums}<td><a href={r.artistHref}>{r.artist}</a></td>{/if}
              <td class="muted" data-label="Skipped">{date(r.at)}</td>
              <td class="row-actions">
                <IconButton plain icon={icons.clear} text="Remove" label={`Stop skipping ${r.name}`} onclick={r.remove} />
              </td>
            </tr>
          {:else}
            <tr><td colspan={columns.length + 1} class="muted">Nothing matches. <button type="button" class="link" onclick={() => (query = '')}>Clear the search</button></td></tr>
          {/each}
        </tbody>
      </table>
    </div>
  {:else if albums}
    <p class="muted">No skipped albums. Use “Skip this album in shuffle” in the player's ⋮ menu, or the button on an album's page.</p>
  {:else}
    <p class="muted">No skipped artists. Use “Skip this artist in shuffle” in the player's ⋮ menu, or the button on an artist's page.</p>
  {/if}
{/await}

<style>
  th button.link { font: inherit; font-weight: 600; color: inherit; padding: 0; min-height: 0; text-transform: inherit; letter-spacing: inherit; text-decoration: none; }
  th[aria-sort='ascending'] button::after { content: ' ▲'; }
  th[aria-sort='descending'] button::after { content: ' ▼'; }
  .row-actions { white-space: nowrap; text-align: right; width: 1%; }
</style>
