<script lang="ts">
  import { untrack } from 'svelte';
  import { api, get, message } from '../lib/api';
  import { poller } from '../lib/poll';
  import { every } from '../lib/refresh.svelte';
  import { bytes } from '../lib/sabnzbd';
  import { appTitles, type InstanceStatus } from '../lib/settings';
  import { toast } from '../lib/toast.svelte';
  import IconButton from './IconButton.svelte';
  import FixImport from './FixImport.svelte';
  import Modal from './Modal.svelte';
  import * as icons from '../lib/icons';
  import Count from './Count.svelte';
  import LoadError from './LoadError.svelte';

  // QUEUE-01: the *arr's own download queue on the Home card's Overview tab, refreshed every {app}_queue_refresh seconds (REFRESH-01) while shown, so an
  // item stuck after downloading (import blocked, failed, waiting for a manual import) is visible with its reason.
  let { instance }: { instance: InstanceStatus } = $props();

  interface Item {
    id: number; title: string; status: string | null; state: string | null; tracked_status: string | null; messages: string[];
    size: number; size_left: number; time_left: string | null; download_client: string | null; protocol: string | null;
    known: boolean; download_id: string | null; // HOME-13
  }
  let queue = $state<{ total: number; items: Item[] } | null>(null);
  let error = $state('');

  const url = untrack(() => `/api/instances/${instance.instance_id}/arr-queue`);
  const load = () => get<{ total: number; items: Item[] }>(url).then((q) => { queue = q; error = ''; }).catch((e) => (error = message(e)));
  const poll = poller(load, every(untrack(() => `${instance.app}_queue_refresh` as const)));
  poll.run();
  $effect(() => poll.start());

  // Delete one download, from the *arr's queue and its download client, after a confirmation modal. HOME-12: the release can be
  // blocked too, and another searched for.
  const arr = untrack(() => appTitles[instance.app]);
  type Then = 'nothing' | 'block' | 'search';
  let then = $state<Then>('nothing');
  // Still waiting in the *arr, so never sent to the download client: blocking one doesn't start a search there.
  const waiting = (i: Item | null) => i?.status === 'delay' || i?.status === 'downloadClientUnavailable';
  const searching: Record<string, string> = {
    yes: `${arr} is searching for another.`,
    unless_picked: `${arr} is searching for another, unless you picked this one by hand (its "Redownload Failed from Interactive Search" setting is off).`,
    no: `${arr} isn't searching for another: its "Redownload Failed" setting is off (Settings → Download Clients).`,
    unknown: `Check in ${arr} that it is searching for another.`,
  };
  let deleting = $state<Item | null>(null);
  let deleteError = $state('');
  let busy = $state(false);
  async function confirmDelete(event: SubmitEvent) {
    event.preventDefault();
    if (!deleting) return;
    busy = true;
    deleteError = '';
    try {
      const query = { nothing: '', block: '?block=true', search: '?block=true&search=true' }[then];
      const done = await api<{ search: string } | undefined>('DELETE', `${url}/${deleting.id}${query}`);
      deleting = null;
      if (then !== 'nothing') toast(`Deleted and blocked. ${done ? searching[done.search] ?? '' : ''}`.trim());
    } catch (e) {
      deleteError = message(e);
    } finally {
      busy = false;
      void load(); // after a failure too: the *arr may have removed it before it failed to block it
    }
  }

  // HOME-13: downloaded, but the *arr couldn't import it
  const stuck = (i: Item) => !!i.download_id && i.status === 'completed' && i.state !== 'importing' && (i.tracked_status === 'warning' || i.tracked_status === 'error');
  let fixing = $state<{ title: string; download_id: string } | null>(null);
  function fixed() {
    fixing = null;
    void load();
  }

  // "importBlocked" → "Import blocked"
  const words = (s: string | null) => (s ? s.replace(/([a-z])([A-Z])/g, '$1 $2').replace(/^./, (c) => c.toUpperCase()).replace(/ ([A-Z])/g, (_, c) => ` ${c.toLowerCase()}`) : '');
  const tone = (i: Item) => (i.tracked_status === 'error' ? 'bad' : i.tracked_status === 'warning' ? 'warn' : 'muted');
  // HOME-11: the icon the *arrs' own queue pages show: the shape is the download's stage, the colour whether it needs attention.
  function look(i: Item): { icon: string; tone: string; label: string } {
    const downloaded = i.status === 'completed';
    const failed = i.tracked_status === 'error' || i.status === 'failed' || i.state === 'failedPending' || i.state === 'failed';
    const warned = i.tracked_status === 'warning' || i.status === 'warning' || i.state === 'importBlocked' || i.state === 'importFailed';
    const importing = downloaded && (i.state === 'importPending' || i.state === 'importing');
    const [icon, label] = downloaded ? [icons.saveFile, 'Downloaded']
      : i.status === 'paused' ? [icons.pause, 'Paused']
      : i.status === 'queued' ? [icons.queued, 'Queued']
      : i.status === 'delay' || i.status === 'downloadClientUnavailable' ? [icons.pending, 'Pending']
      : [icons.downloading, failed ? 'Download failed' : 'Downloading'];
    const stage = downloaded && i.state && i.state !== 'downloading' ? `${label}: ${words(i.state).toLowerCase()}` : label;
    return failed ? { icon, tone: 'bad', label: downloaded ? `${stage} (error)` : stage }
      : warned ? { icon, tone: 'warn', label: `${stage} (warning)` }
      : { icon, tone: importing ? 'importing' : '', label: stage };
  }
  const done = (i: Item) => (i.size > 0 ? Math.round(100 * (1 - i.size_left / i.size)) : 0);
</script>

{#if error}
  <LoadError small text={`Download queue: ${error}`} retry={load} />
{:else if queue && queue.items.length}
  <h3 class="small qhead">Download queue</h3>
  <div class="table-wrap aqueue">
    <table class="small stack">
      <thead><tr><th></th><th>Release</th><th>Status</th><th>Progress</th><th>Left</th><th>Client</th><th></th></tr></thead>
      <tbody>
        {#each queue.items as i (i.id)}
          {@const l = look(i)}
          <tr>
            <td class="lead"><span class="icon qicon {l.tone}" role="img" aria-label={l.label} title={l.label} style:mask-image={`url("${l.icon}")`}></span></td>
            <td class="primary qtitle">
              {i.title}
              {#each i.messages as m, n (n)}<span class="qmsg" class:error={i.tracked_status === 'error'} class:warn={i.tracked_status === 'warning'}>{m}</span>{/each}
            </td>
            <td><span class="badge {tone(i)}">{words(i.state ?? i.status) || '—'}</span>{#if !i.known}{' '}<span class="badge muted" title={`${arr} can't match it to anything in its library`}>Not matched</span>{/if}</td>
            <td data-label="Progress" class="muted">{done(i)}% of {bytes(i.size)}</td>
            <td data-label="Left" class="muted">{i.time_left ?? '—'}</td>
            <td data-label="Client" class="muted">{i.download_client ?? '—'}</td>
            <td class="row-action">
              {#if stuck(i)}<IconButton icon={icons.importFolder} text="Fix import" label="Fix import: see the files and import them" onclick={() => (fixing = { title: i.title, download_id: i.download_id! })} />{/if}
              <IconButton icon={icons.trash} tone="danger" label="Delete this download and its files" disabled={busy}
                onclick={() => { deleteError = ''; then = 'nothing'; deleting = i; }} />
            </td>
          </tr>
        {/each}
      </tbody>
    </table>
  </div>
  {#if queue.total > queue.items.length}<p class="muted small">Showing the first <Count n={queue.items.length} /> of <Count n={queue.total} /> items.</p>{/if}
{:else if queue}
  <p class="muted small">Nothing is downloading.</p><!-- UI-34 -->
{/if}

<Modal bind:open={() => deleting !== null, (v) => { if (!v) deleting = null; }} title="Delete download">
  <form onsubmit={confirmDelete}>
    <p>Delete <strong class="qtitle">{deleting?.title}</strong> from {instance.name}'s queue?</p>
    <p class="muted small">It is removed from {deleting?.download_client ?? 'the download client'} too, with its downloaded files. This can't be undone.</p>
    <fieldset class="then">
      <legend class="small">Then</legend>
      <label class="choice"><input type="radio" bind:group={then} value="nothing" /><span>Nothing<span class="muted small">{arr} may download the same release again.</span></span></label>
      <label class="choice"><input type="radio" bind:group={then} value="block" /><span>Block this release<span class="muted small">{arr} won't download it again.</span></span></label>
      {#if !waiting(deleting)}
        <label class="choice"><input type="radio" bind:group={then} value="search" /><span>Block it and find another<span class="muted small">{arr} searches for a different release.</span></span></label>
      {/if}
    </fieldset>
    {#if deleteError}<p class="error small" role="alert">{deleteError}</p>{/if}
    <div class="actions">
      <button type="button" onclick={() => (deleting = null)}>Cancel</button>
      <button class="danger" disabled={busy}>{busy ? 'Deleting…' : then === 'nothing' ? 'Delete' : 'Delete and block'}</button>
    </div>
  </form>
</Modal>

<Modal bind:open={() => fixing !== null, (v) => { if (!v) fixed(); }} title="Fix import" wide>
  {#if fixing}<FixImport {instance} download={fixing} close={fixed} />{/if}
</Modal>

<style>
  .then { gap: 0.5rem; margin-block: 0.75rem; }
  .then legend { padding: 0; margin-bottom: 0.4rem; color: var(--muted); }
  .then label > span > span { display: block; }
  .qhead { margin: 0.75rem 0 0.25rem; }
  .aqueue { max-height: 18rem; overflow: auto; }
  .aqueue td { vertical-align: baseline; } /* every column on the title's line, above a stuck item's messages */
  .qtitle { word-break: break-word; }
  .qicon { vertical-align: middle; }
  .qicon.importing { color: var(--upgrade); }
  .qicon.warn { color: var(--warning); }
  .qicon.bad { color: var(--error); }
  .qmsg { display: block; font-weight: normal; color: var(--muted); }
  .qmsg.warn { color: var(--warning); }
</style>
