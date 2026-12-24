<script lang="ts" module>
  // HIST-04: one row per search. Shared by the History page and the History tab of a Home app card (STAT-06).
  export interface HistoryEntry {
    id: number;
    timestamp: string;
    display_name: string;
    entity_key: string;
    instance_id: string;
    instance_name: string;
    app: string;
    operation: 'missing' | 'upgrade';
    how_long_ago: string;
    /** HIST-07: the series, movie or artist page in the *arr app; null when unknown (older rows). */
    link: string | null;
    /** LIB-23: the item's page in the library browser; null for other apps, deleted instances and older episode/album rows. */
    library?: string | null;
    /** HIST-10: what the search led to, and when; null for rows from before results were kept. */
    result: 'imported' | 'failed' | 'grabbed' | 'waiting' | 'none' | null;
    result_at: string | null;
  }
  export interface HistoryPage { entries: HistoryEntry[]; total_entries: number; total_pages: number; current_page: number }
</script>

<script lang="ts">
  import { onDestroy } from 'svelte';
  import { BatchSearch } from '../lib/batchSearch.svelte';
  import { formatCount } from '../lib/count';
  import { pickPage } from '../lib/pick';
  import { Picker } from '../lib/pick.svelte';
  import Count from './Count.svelte';
  import IconButton from './IconButton.svelte';
  import { library, search } from '../lib/icons';
  import { post, message } from '../lib/api';
  import { searchAgain, searchNote, type SearchAnswer } from '../lib/history';
  import { toast } from '../lib/toast.svelte';

  let { entries }: { entries: HistoryEntry[] } = $props();
  const operations: Record<HistoryEntry['operation'], string> = { missing: 'Missing', upgrade: 'Upgrade' };
  const results = {
    imported: ['Imported', 'good', 'Found, downloaded and imported'],
    failed: ['Failed', 'bad', 'A release was grabbed, but its download failed'],
    grabbed: ['Grabbed', 'warn', 'A release was sent to the download client; not imported yet'],
    waiting: ['Waiting', 'muted', 'Searched less than an hour ago; nothing grabbed yet'],
    none: ['Nothing found', 'muted', 'Nothing was grabbed within an hour of the search'],
  } as const;

  // HIST-13: a manual search (as LIB-11): not capped, and not an entry of its own.
  let searching = $state<Record<number, boolean>>({});
  // both links are null once the instance is deleted
  const again = (e: HistoryEntry) => ((e.result === 'failed' || e.result === 'none') && (e.link || e.library) ? searchAgain(e) : null);
  async function run(e: HistoryEntry, url: string) {
    searching[e.id] = true;
    try {
      toast(searchNote(e.display_name, await post<SearchAnswer>(url)));
    } catch (err) {
      toast(message(err), false);
    } finally {
      delete searching[e.id];
    }
  }

  // HIST-16: ticked rows on this page, searched again one after another; an item in several rows once. What fails stays ticked.
  const picker = new Picker();
  const batch = new BatchSearch();
  onDestroy(batch.stop); // leaving the page
  const order = $derived(entries.filter(again).map((e) => e.id));
  const picked = $derived(entries.filter((e) => picker.ids.has(e.id) && again(e)));
  function searchPicked() {
    const rows = picked;
    const urls = [...new Set(rows.map((e) => again(e)!))];
    return batch.run(urls, async (url) => {
      const r = await post<SearchAnswer>(url);
      const gone = new Set(rows.filter((e) => again(e) === url).map((e) => e.id));
      picker.ids = new Set([...picker.ids].filter((k) => !gone.has(k)));
      return r;
    }, (n) => `${formatCount(n)} item${n === 1 ? '' : 's'}`);
  }
</script>

{#if picked.length || batch.progress}
  <div class="bulk" role="toolbar" aria-label="Selected searches">
    {#if batch.progress}
      <span class="spinner" aria-hidden="true"></span>
      <strong class="small" role="status">Searching <Count n={batch.progress.at} /> of <Count n={batch.progress.of} />…</strong>
      <button type="button" class="small" onclick={batch.stop}>Stop after this one</button>
    {:else}
      <strong class="small" role="status"><Count n={picked.length} /> selected</strong>
      <IconButton labelled icon={search} text="Search again" label="Search again for the selected items, one after another" onclick={searchPicked} />
      <button type="button" class="link small" onclick={() => picker.clear()}>Clear selection</button>
    {/if}
  </div>
{/if}
<table class="stack">
  <thead>
    <tr>{#if order.length}<th class="act"><input type="checkbox" checked={order.every((k) => picker.ids.has(k))} disabled={!!batch.progress}
      onclick={() => (picker.ids = pickPage(picker.ids, order))} aria-label="Select what can be searched for again on this page" /></th>{/if}<th>Title</th><th>Operation</th><th>Result</th><th>Instance</th><th>When</th><th aria-label="Actions"></th></tr>
  </thead>
  <tbody>
    {#each entries as entry (entry.id)}
      {@const url = again(entry)}
      <tr>
        {#if order.length}<td class="act lead">{#if url}<input type="checkbox" checked={picker.ids.has(entry.id)} disabled={!!batch.progress}
          onclick={(e) => picker.pick(order, entry.id, e.shiftKey)} aria-label={`Select ${entry.display_name}`} />{/if}</td>{/if}
        <td class="primary">
          {#if entry.link}
            <a href={entry.link} target="_blank" rel="noopener noreferrer" title={`Open in ${entry.instance_name}`}>{entry.display_name}</a>
          {:else}{entry.display_name}{/if}
          {#if entry.library}<IconButton icon={library} label="Show in the library" href={entry.library} sameTab plain />{/if}
        </td>
        <td><span class="badge {entry.operation === 'upgrade' ? 'good' : 'muted'}">{operations[entry.operation] ?? entry.operation}</span></td>
        <td>
          {#if entry.result}
            {@const [label, tone, about] = results[entry.result]}
            <span class="badge {tone}" title={entry.result_at ? `${about} (${new Date(entry.result_at).toLocaleString()})` : about}>{label}</span>
          {:else}<span class="muted" title="Searched before RnHuntarr kept results">—</span>{/if}
        </td>
        <td>{entry.instance_name}</td>
        <td class="muted" title={new Date(entry.timestamp).toLocaleString()}>{entry.how_long_ago}</td>
        <td class="act">{#if url}<IconButton plain icon={search} text="Search again" label={`Search again for ${entry.display_name}`} busy={searching[entry.id]} onclick={() => run(entry, url)} />{/if}</td>
      </tr>
    {/each}
  </tbody>
</table>

<style>
  .act { width: 1%; }
  .act input { margin: 0; vertical-align: middle; }
</style>
