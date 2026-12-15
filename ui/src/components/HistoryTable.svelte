<script lang="ts" module>
  // HIST-04: one row per search. Shared by the History page and the History tab of a Home app card (STAT-06).
  export interface HistoryEntry {
    id: number;
    timestamp: string;
    display_name: string;
    entity_key: string;
    instance_name: string;
    app: string;
    operation: 'missing' | 'upgrade';
    how_long_ago: string;
    /** HIST-07: the series, movie or artist page in the *arr app; null when unknown (older rows). */
    link: string | null;
    /** LIB-23: the item's page in the library browser; null for other apps, deleted instances and older episode/album rows. */
    library?: string | null;
  }
  export interface HistoryPage { entries: HistoryEntry[]; total_entries: number; total_pages: number; current_page: number }
</script>

<script lang="ts">
  import IconButton from './IconButton.svelte';
  import { library } from '../lib/icons';

  let { entries }: { entries: HistoryEntry[] } = $props();
  const operations: Record<HistoryEntry['operation'], string> = { missing: 'Missing', upgrade: 'Upgrade' };
</script>

<table class="stack">
  <thead>
    <tr><th>Processed information</th><th>Operation</th><th>ID</th><th>Instance</th><th>How long ago</th></tr>
  </thead>
  <tbody>
    {#each entries as entry (entry.id)}
      <tr>
        <td class="primary">
          {#if entry.link}
            <a href={entry.link} target="_blank" rel="noopener noreferrer" title={`Open in ${entry.instance_name}`}>{entry.display_name}</a>
          {:else}{entry.display_name}{/if}
          {#if entry.library}<IconButton icon={library} label="Show in the library" href={entry.library} sameTab plain />{/if}
        </td>
        <td><span class="badge {entry.operation === 'upgrade' ? 'good' : 'muted'}">{operations[entry.operation] ?? entry.operation}</span></td>
        <td class="muted small" data-label="ID">{entry.entity_key}</td>
        <td>{entry.instance_name}</td>
        <td class="muted" title={new Date(entry.timestamp).toLocaleString()}>{entry.how_long_ago}</td>
      </tr>
    {/each}
  </tbody>
</table>
