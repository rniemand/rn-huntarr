<script lang="ts">
  import { message } from '../lib/api';
  import { health, healthOf, checkHealth, setHidden, toneOf, type HealthIssue } from '../lib/health.svelte';
  import Modal from './Modal.svelte';
  import IconButton from './IconButton.svelte';
  import * as icons from '../lib/icons';
  import Count from './Count.svelte';

  // HEALTH-04: one instance's issues, worst first, each with the app's own help page. One dialog for the whole app,
  // opened by any HealthBadge.
  const titles: Record<string, string> = { sonarr: 'Sonarr', radarr: 'Radarr', lidarr: 'Lidarr', prowlarr: 'Prowlarr', sabnzbd: 'SABnzbd' };
  let open = $state(false);
  $effect(() => { open = health.open !== null; });
  $effect(() => { if (!open) { health.open = null; showHidden = false; } });
  let showHidden = $state(false);
  const h = $derived(health.open ? healthOf(health.open) : null);
  let busy = $state(false);
  let error = $state('');

  async function run(action: () => Promise<unknown>) {
    busy = true;
    error = '';
    try { await action(); } catch (e) { error = message(e); } finally { busy = false; }
  }
  const check = () => run(checkHealth);
  const hide = (issue: HealthIssue, on: boolean) => run(() => setHidden(h!, issue, on));
  const when = (iso: string) => new Date(iso).toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' });
</script>

{#snippet list(issues: HealthIssue[], hidden: boolean)}
  <ul class="issues">
    {#each issues as issue (issue.source + issue.message)}
      <li>
        <span class="badge {toneOf[issue.level]}">{issue.level}</span>
        <span class="message">{issue.message}</span>
        <span class="muted small">{issue.source}</span>
        {#if issue.link}<a class="small" href={issue.link} target="_blank" rel="noopener noreferrer">Help</a>{/if}
        <button type="button" class="link small" disabled={busy} onclick={() => hide(issue, !hidden)}>{hidden ? 'Show again' : 'Hide this issue'}</button>
      </li>
    {/each}
  </ul>
{/snippet}

<Modal bind:open title={h ? `${h.name} health` : 'Health'} wide>
  {#if h}
    {#if !h.online}
      <p class="error small">{titles[h.app] ?? h.app} is unreachable: {h.error}</p>
    {:else}
      {#if h.issues.length === 0}<p class="muted">No issues.</p>{:else}{@render list(h.issues, false)}{/if}
      {#if h.hidden > 0}
        <button type="button" class="link small" aria-expanded={showHidden} onclick={() => (showHidden = !showHidden)}>
          {showHidden ? 'Hide' : 'Show'} <Count n={h.hidden} /> hidden {h.hidden === 1 ? 'issue' : 'issues'}</button>
        {#if showHidden}<div class="hidden-list">{@render list(h.hidden_issues, true)}</div>{/if}
      {/if}
    {/if}
    <p class="muted small">Checked at {when(h.checked_at)}. {titles[h.app] ?? h.app} keeps this list itself; fix an issue there and it clears at the next check.{[...h.issues, ...h.hidden_issues].some((i) => i.source === 'Disk space')
      ? " Low disk space is RnHuntarr's own warning, read every few minutes; its limit is in Settings → General." : ''}</p>
    {#if error}<p class="error small">{error}</p>{/if}
    <div class="actions">
      <button type="button" disabled={busy} onclick={check}>{busy ? 'Checking…' : 'Check now'}</button>
      {#if h.url}<IconButton icon={icons.open} text={`Open ${titles[h.app] ?? h.app}`} label={`Open ${h.name} in a new tab`} href={h.url} />{/if}
    </div>
  {/if}
</Modal>

<style>
  .issues { list-style: none; padding: 0; margin: 0 0 1rem; display: grid; gap: 0.6rem; }
  .issues li { display: flex; flex-wrap: wrap; gap: 0.25rem 0.6rem; align-items: baseline; }
  .message { flex: 1 1 20rem; }
  .hidden-list { margin-top: 0.6rem; opacity: 0.75; }
</style>
