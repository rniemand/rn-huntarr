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
  }
  export interface HistoryPage { entries: HistoryEntry[]; total_entries: number; total_pages: number; current_page: number }
</script>

<script lang="ts">
  let { entries }: { entries: HistoryEntry[] } = $props();
  const operations: Record<HistoryEntry['operation'], string> = { missing: 'Missing', upgrade: 'Upgrade' };
</script>

<table>
  <thead>
    <tr><th>Processed information</th><th>Operation</th><th>ID</th><th>Instance</th><th>How long ago</th></tr>
  </thead>
  <tbody>
    {#each entries as entry (entry.id)}
      <tr>
        <td>{entry.display_name}</td>
        <td><span class="badge {entry.operation === 'upgrade' ? 'good' : 'muted'}">{operations[entry.operation] ?? entry.operation}</span></td>
        <td class="muted small">{entry.entity_key}</td>
        <td>{entry.instance_name}</td>
        <td class="muted" title={new Date(entry.timestamp).toLocaleString()}>{entry.how_long_ago}</td>
      </tr>
    {/each}
  </tbody>
</table>
