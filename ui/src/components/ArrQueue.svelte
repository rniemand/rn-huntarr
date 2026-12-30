<script lang="ts">
  import { untrack } from 'svelte';
  import { api, ApiError, get, message } from '../lib/api';
  import { formatCount } from '../lib/count';
  import { pickPage } from '../lib/pick';
  import { Picker } from '../lib/pick.svelte';
  import { poller } from '../lib/poll';
  import { queueOrders, sortQueue, timeLeft, withProgress, type Progress, type QueueOrder } from '../lib/queueSort';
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
  import Pager from './Pager.svelte';

  // QUEUE-01: the *arr's own download queue on the Home card's Overview tab, refreshed every {app}_queue_refresh seconds (REFRESH-01) while shown, so an
  // item stuck after downloading (import blocked, failed, waiting for a manual import) is visible with its reason.
  // HOME-29: or of several instances in one list. They don't change while it is shown.
  let { instances }: { instances: InstanceStatus[] } = $props();
  const all = untrack(() => instances.length > 1);

  interface Item {
    id: number; title: string; status: string | null; state: string | null; tracked_status: string | null; messages: string[];
    size: number; size_left: number; time_left: string | null; download_client: string | null; protocol: string | null;
    known: boolean; download_id: string | null; // HOME-13
    media_id: number | null; part_id: number | null; // HOME-20
    instance: InstanceStatus; key: string; // added here: a number is only unique in its own app
  }
  let read = $state.raw<Record<string, { total: number; items: Item[] }>>({});
  let live = $state.raw<Record<string, Progress>>({}); // SAB-28: by download id
  const queue = $derived.by(() => {
    const parts = Object.values(read);
    return parts.length ? { total: parts.reduce((n, p) => n + p.total, 0), items: parts.flatMap((p) => p.items).map((i) => withProgress(i, live[i.download_id ?? ''])) } : null;
  });
  let error = $state('');

  const url = (i: InstanceStatus) => `/api/instances/${i.instance_id}/arr-queue`;
  async function load() {
    const failed: string[] = [];
    await Promise.all(instances.map(async (instance) => {
      try {
        const q = await get<{ total: number; items: Item[] }>(url(instance));
        read = { ...read, [instance.instance_id]: { total: q.total, items: q.items.map((i) => ({ ...i, instance, key: `${instance.instance_id}:${i.id}` })) } };
      } catch (e) {
        failed.push(all ? `${instance.name}: ${message(e)}` : message(e)); // the others still show
      }
    }));
    error = failed.join(' ');
  }
  const poll = poller(load, every(...untrack(() => instances.map((i) => `${i.app}_queue_refresh` as const))));
  poll.run();
  $effect(() => poll.start());
  // SAB-28: SABnzbd's own progress in between. What has left its queue keeps the last known, until the *arr has seen it too.
  const progress = poller(async () => {
    if (!queue?.items.some((i) => i.download_id && i.protocol === 'usenet' && i.status !== 'completed')) return;
    const now = await get<(Progress & { id: string })[]>('/api/sabnzbd/progress');
    live = { ...live, ...Object.fromEntries(now.map((p) => [p.id, p])) };
  }, every('sabnzbd_queue_refresh'));
  $effect(() => progress.start());

  // HOME-22: every word in the name, as SABnzbd's queue is searched (SAB-21); kept in this browser
  const searchKey = untrack(() => `rn-huntarr.home.queue-search.${all ? 'all' : instances[0].instance_id}`);
  let search = $state(localStorage.getItem(searchKey) ?? '');
  $effect(() => localStorage.setItem(searchKey, search));
  const plain = (s: string) => s.toLowerCase().replace(/[\s._-]+/g, ' ').trim();
  const wanted = $derived(plain(search).split(' '));
  // HOME-23: one order for every *arr's queue
  const orderKey = 'rn-huntarr.home.queue-order';
  const savedOrder = localStorage.getItem(orderKey) ?? '';
  let order = $state<QueueOrder>(savedOrder in queueOrders ? (savedOrder as QueueOrder) : '');
  $effect(() => localStorage.setItem(orderKey, order));
  const found = $derived(sortQueue(queue?.items.filter((i) => { const name = plain(i.title); return wanted.every((w) => name.includes(w)); }) ?? [], order));
  function searchChanged() {
    picker.clear();
    asked = 1;
  }

  // HOME-21: 50 to a page; the page number stays when the queue shrinks, as far as there are pages
  const pageSize = 50;
  let asked = $state(1);
  let box = $state<HTMLElement>();
  const pages = $derived(Math.max(1, Math.ceil(found.length / pageSize)));
  const at = $derived(Math.min(asked, pages));
  const shown = $derived(found.slice((at - 1) * pageSize, at * pageSize));

  // HOME-20: its season, movie or album in the library
  const page = (i: Item) => `/${i.instance.app}/${i.instance.instance_id}/${i.media_id}${i.part_id === null ? '' : `/${i.part_id}`}`;

  // HOME-19: ticked downloads, to delete together. One that leaves the queue is no longer counted.
  const picker = new Picker<string>();
  const ids = $derived(found.map((i) => i.key));
  const pageIds = $derived(shown.map((i) => i.key));
  const picked = $derived(queue?.items.filter((i) => picker.ids.has(i.key)) ?? []);
  // A season pack has a row for each episode, but is one download: deleting one row deletes them all.
  const downloads = (list: Item[]) => list.filter((i, n) => !i.download_id || list.findIndex((x) => x.download_id === i.download_id && x.instance === i.instance) === n);

  // Delete downloads, from the *arr's queue and its download client, after a confirmation modal. HOME-12: the release can be
  // blocked too, and another searched for.
  const appOf = (i: Item) => appTitles[i.instance.app];
  const named = (list: Item[]) => [...new Set(list.map(appOf))].join(' or ');
  type Then = 'nothing' | 'block' | 'search';
  let then = $state<Then>('nothing');
  // Still waiting in the *arr, so never sent to the download client: blocking one doesn't start a search there.
  const waiting = (i: Item) => i.status === 'delay' || i.status === 'downloadClientUnavailable';
  const searching = (arr: string): Record<string, string> => ({
    yes: `${arr} is searching for another.`,
    unless_picked: `${arr} is searching for another, unless you picked this one by hand (its "Redownload Failed from Interactive Search" setting is off).`,
    no: `${arr} isn't searching for another: its "Redownload Failed" setting is off (Settings → Download Clients).`,
    unknown: `Check in ${arr} that it is searching for another.`,
  });
  let deleting = $state.raw<Item[] | null>(null);
  let gone = $state(0); // of them, while deleting
  const ask = (list: Item[]) => ([deleteError, then, deleting] = ['', 'nothing', downloads(list)]);
  let deleteError = $state('');
  let busy = $state(false);
  async function confirmDelete(event: SubmitEvent) {
    event.preventDefault();
    if (!deleting) return;
    const [list, what] = [deleting, then];
    busy = true;
    deleteError = '';
    gone = 0;
    let left = 0;
    const says = new Set<string>(); // what each app does next
    try {
      for (const i of list) {
        const query = what === 'nothing' ? '' : what === 'block' || waiting(i) ? '?block=true' : '?block=true&search=true';
        try {
          const search = (await api<{ search: string } | undefined>('DELETE', `${url(i.instance)}/${i.id}${query}`))?.search;
          if (search) says.add(searching(appOf(i))[search] ?? '');
        } catch (e) {
          if (list.length === 1 || !(e instanceof ApiError) || e.status !== 409) throw e;
          left++; // of several, one that left the queue by itself doesn't stop the rest
        }
        gone++;
      }
      deleting = null;
      picker.clear();
      const many = list.length > 1 ? ` ${formatCount(list.length - left)} downloads` : '';
      toast(!many && what === 'nothing' ? `Deleted ${list[0].title}.`
        : `Deleted${many}${what === 'nothing' ? '' : `${many ? ',' : ''} and blocked${many ? ' them' : ''}`}. ${left ? `${formatCount(left)} had already left the queue. ` : ''}${[...says].join(' ')}`.trim());
    } catch (e) {
      deleting = list.slice(gone); // trying again goes on where it stopped
      deleteError = `${gone > left ? `${formatCount(gone - left)} deleted, then: ` : ''}${message(e)}`;
    } finally {
      busy = false;
      void load(); // after a failure too: the *arr may have removed it before it failed to block it
    }
  }

  // HOME-13: downloaded, but the *arr couldn't import it
  const stuck = (i: Item) => !!i.download_id && i.status === 'completed' && i.state !== 'importing' && (i.tracked_status === 'warning' || i.tracked_status === 'error');
  let fixing = $state.raw<{ title: string; download_id: string; instance: InstanceStatus } | null>(null);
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
  const partly = (i: Item) => i.status === 'downloading' || i.status === 'paused' || (i.status === 'queued' && done(i) > 0);
</script>

{#if error}
  <LoadError small text={queue ? `Couldn't refresh: ${error} Showing the last known queue.` : `Download queue: ${error}`} retry={load} /><!-- UI-48 -->
{/if}
{#if queue && queue.items.length}
  <h3 class="small qhead">Download queue</h3>
  {#if queue.items.length > 1 || search}
    <div class="find">
      <input type="search" class="small" placeholder="Search names" aria-label="Search the download queue" maxlength="200" bind:value={search} oninput={searchChanged} />
      <select class="small" aria-label="Sort the download queue" bind:value={order} onchange={() => (asked = 1)}>
        {#each Object.entries(queueOrders) as [key, label] (key)}<option value={key}>{label}</option>{/each}
      </select>
      {#if search.trim()}<span class="muted small" role="status"><Count n={found.length} /> of <Count n={queue.items.length} /></span>{/if}
    </div>
  {/if}
  {#if picked.length}
    <div class="bulk" role="toolbar" aria-label="Selected downloads">
      <strong class="small" role="status"><Count n={picked.length} /> selected</strong>
      <IconButton labelled icon={icons.trash} tone="danger" text="Delete" label="Delete the selected downloads and their files" disabled={busy} onclick={() => ask(picked)} />
      <button type="button" class="link small" onclick={() => picker.clear()}>Clear selection</button>
    </div>
  {/if}
  {#if !found.length}
    <p class="muted small">No downloads match the search. <button type="button" class="link" onclick={() => { search = ''; searchChanged(); }}>Clear the search</button></p>
  {:else}
  <div class="table-wrap aqueue" bind:this={box}>
    <table class="small stack">
      <thead><tr><th class="act"><input type="checkbox" checked={pageIds.every((id) => picker.ids.has(id))}
        onclick={() => (picker.ids = pickPage(picker.ids, pageIds))} aria-label="Select the downloads on this page" /></th><th></th><th>Release</th>{#if all}<th>App</th>{/if}<th>Status</th><th>Progress</th><th>Left</th><th>Client</th><th></th></tr></thead>
      <tbody>
        {#each shown as i (i.key)}
          {@const l = look(i)}
          <tr>
            <td class="act"><input type="checkbox" checked={picker.ids.has(i.key)} onclick={(e) => picker.pick(ids, i.key, e.shiftKey)} aria-label={`Select ${i.title}`} /></td>
            <td class="lead"><span class="icon qicon {l.tone}" role="img" aria-label={l.label} title={l.label} style:mask-image={`url("${l.icon}")`}></span></td>
            <td class="primary qtitle">
              {#if i.known}<a href={page(i)} title="Open it in the library">{i.title}</a>{:else}{i.title}{/if}
              {#each i.messages as m, n (n)}<span class="qmsg" class:error={i.tracked_status === 'error'} class:warn={i.tracked_status === 'warning'}>{m}</span>{/each}
            </td>
            {#if all}<td data-label="App" class="muted">{i.instance.name}</td>{/if}
            <td><span class="badge {tone(i)}">{words(i.state ?? i.status) || '—'}</span>{#if !i.known}{' '}<span class="badge muted" title={`${appOf(i)} can't match it to anything in its library`}>Not matched</span>{/if}</td>
            <td data-label="Progress" class="muted progress" class:full={partly(i)}>
              {done(i)}% of {bytes(i.size)}
              {#if partly(i)}<!-- HOME-27 -->
                <div class="bar good" role="progressbar" aria-label={`Downloaded of ${i.title}`} aria-valuemin="0" aria-valuemax="100" aria-valuenow={done(i)}><span style:width={`${done(i)}%`}></span></div>
              {/if}
            </td>
            <td data-label="Left" class="muted">{timeLeft(i.time_left)}</td>
            <td data-label="Client" class="muted">{i.download_client ?? '—'}</td>
            <td class="row-action">
              {#if stuck(i)}<IconButton icon={icons.importFolder} text="Fix import" label="Fix import: see the files and import them" onclick={() => (fixing = { title: i.title, download_id: i.download_id!, instance: i.instance })} />{/if}
              <IconButton icon={icons.trash} tone="danger" label="Delete this download and its files" disabled={busy} onclick={() => ask([i])} />
            </td>
          </tr>
        {/each}
      </tbody>
    </table>
  </div>
  {/if}
  {#if pages > 1}<Pager page={at} {pages} onpage={(p) => { asked = p; box?.scrollTo({ top: 0 }); }} />{/if}
  {#if queue.total > queue.items.length}<p class="muted small">Showing the first <Count n={queue.items.length} /> of <Count n={queue.total} /> items.</p>{/if}
{:else if queue}
  <p class="muted small">Nothing is downloading.</p><!-- UI-34 -->
{/if}

<Modal bind:open={() => deleting !== null, (v) => { if (!v) deleting = null; }} title={deleting && deleting.length > 1 ? 'Delete downloads' : 'Delete download'}>
  <form onsubmit={confirmDelete}>
    {#if deleting && deleting.length > 1}
      <p>Delete <strong>{formatCount(deleting.length)} downloads</strong> from {all ? 'the queues' : `${instances[0].name}'s queue`}?</p>
      <ul class="small which">{#each deleting as i (i.key)}<li class="qtitle">{i.title}</li>{/each}</ul>
      <p class="muted small">They are removed from the download client too, with their downloaded files. This can't be undone.</p>
    {:else}
      <p>Delete <strong class="qtitle">{deleting?.[0]?.title}</strong> from {deleting?.[0]?.instance.name}'s queue?</p>
      <p class="muted small">It is removed from {deleting?.[0]?.download_client ?? 'the download client'} too, with its downloaded files. This can't be undone.</p>
    {/if}
    <fieldset class="then">
      <legend class="small">Then</legend>
      <label class="choice"><input type="radio" bind:group={then} value="nothing" /><span>Nothing<span class="muted small">{named(deleting ?? [])} may download the same release again.</span></span></label>
      <label class="choice"><input type="radio" bind:group={then} value="block" /><span>Block {deleting && deleting.length > 1 ? 'these releases' : 'this release'}<span class="muted small">{named(deleting ?? [])} won't download {deleting && deleting.length > 1 ? 'them' : 'it'} again.</span></span></label>
      {#if deleting?.some((i) => !waiting(i))}
        <label class="choice"><input type="radio" bind:group={then} value="search" /><span>{deleting.length > 1 ? 'Block them and find others' : 'Block it and find another'}<span class="muted small">{named(deleting)} searches for {deleting.length > 1 ? 'different releases' : 'a different release'}{deleting.some(waiting) ? ', except for those not sent to the download client yet' : ''}.</span></span></label>
      {/if}
    </fieldset>
    {#if deleteError}<p class="error small" role="alert">{deleteError}</p>{/if}
    <div class="actions">
      <button type="button" onclick={() => (deleting = null)}>Cancel</button>
      <button class="danger" disabled={busy}>{busy ? (deleting && deleting.length > 1 ? `Deleting ${formatCount(Math.min(gone + 1, deleting.length))} of ${formatCount(deleting.length)}…` : 'Deleting…') : then === 'nothing' ? 'Delete' : 'Delete and block'}</button>
    </div>
  </form>
</Modal>

<Modal bind:open={() => fixing !== null, (v) => { if (!v) fixed(); }} title="Fix import" wide>
  {#if fixing}<FixImport instance={fixing.instance} download={fixing} close={fixed} />{/if}
</Modal>

<style>
  .then { gap: 0.5rem; margin-block: 0.75rem; }
  .then legend { padding: 0; margin-bottom: 0.4rem; color: var(--muted); }
  .then label > span > span { display: block; }
  .which { max-height: 10rem; overflow: auto; margin: 0.5rem 0; padding-left: 1.1rem; }
  .act { width: 1%; }
  .qhead { margin: 0.75rem 0 0.25rem; }
  .find { display: flex; flex-wrap: wrap; align-items: center; gap: 0.5rem 0.75rem; margin-bottom: 0.5rem; }
  .find select { width: auto; }
  .aqueue { max-height: 18rem; overflow: auto; }
  .aqueue td { vertical-align: baseline; } /* every column on the title's line, above a stuck item's messages */
  .progress { min-width: 8rem; }
  .qtitle { word-break: break-word; }
  .qicon { vertical-align: middle; }
  .qicon.importing { color: var(--upgrade); }
  .qicon.warn { color: var(--warning); }
  .qicon.bad { color: var(--error); }
  .qmsg { display: block; font-weight: normal; color: var(--muted); }
  .qmsg.warn { color: var(--warning); }
</style>
