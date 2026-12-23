<script lang="ts">
  import { onDestroy } from 'svelte';
  import { get } from '../lib/api';
  import { poller } from '../lib/poll';
  import { formatCount } from '../lib/count';

  // SCAN-05: the background scan of the Sonarr and Radarr files, in a line.
  interface Scan { enabled: boolean; running: boolean; done: number; total: number; unseen: number; finished_at: string | null; files: number; unreadable: number }
  let scan = $state<Scan | null>(null);
  const poll = poller(async () => { scan = await get<Scan>('/api/media-scan').catch(() => scan); }, 10_000);
  onDestroy(poll.start());

  const count = (n: number, noun: string) => `${formatCount(n)} ${noun}${n === 1 ? '' : 's'}`;
  const parts = $derived(!scan ? '' : 'Media scan: ' + [
    scan.running ? `${formatCount(scan.done)} of ${count(scan.total, 'title')} checked` : scan.finished_at ? '' : 'starting soon',
    `${count(scan.files, 'file')} known`,
    scan.unreadable && `${formatCount(scan.unreadable)} unreadable`,
    scan.unseen && `${formatCount(scan.unseen)} not found`,
    !scan.running && scan.finished_at && `last checked ${new Date(scan.finished_at).toLocaleString([], { dateStyle: 'medium', timeStyle: 'short' })}`,
  ].filter(Boolean).join(' · '));
</script>

{#if scan?.enabled}
  <p class="muted small" title="RnHuntarr reads every Sonarr and Radarr file slowly in the background, so its details are at hand">
    {parts}
  </p>
{/if}
