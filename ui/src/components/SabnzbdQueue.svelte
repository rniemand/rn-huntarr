<script lang="ts">
  import HealthBadge from './HealthBadge.svelte';
  import { untrack } from 'svelte';
  import { get, post, put, message } from '../lib/api';
  import { bytes, isBadLabel, limitChoices, speed, type SabInstance, type SabQueueResult, type SabStats, type SabStatsResult, type SabHistoryResult, type DailyLimit, type SabItem } from '../lib/sabnzbd';
  import IconButton from './IconButton.svelte';
  import Modal from './Modal.svelte';
  import LoadError from './LoadError.svelte';
  import Pager from './Pager.svelte';
  import { toast } from '../lib/toast.svelte';
  import Tabs from './Tabs.svelte';
  import SabnzbdHistory from './SabnzbdHistory.svelte';
  import SabnzbdCategories from './SabnzbdCategories.svelte';
  import SabnzbdServers from './SabnzbdServers.svelte';
  import SabnzbdSpeed from './SabnzbdSpeed.svelte';
  import { poller, scrollFade } from '../lib/poll';
  import { every, setRefresh } from '../lib/refresh.svelte';
  import * as icons from '../lib/icons';
  import { pickPage, pickRows } from '../lib/pick';
  import Count from './Count.svelte';
  import { formatCount } from '../lib/count';

  // SAB-02..04, SAB-06: the queue of one saved instance, polled every 3 s while the card is on screen.
  let { instance, onchange }: { instance: SabInstance; onchange: () => unknown } = $props();

  let result = $state<SabQueueResult | null>(null);
  let busy = $state(false);
  let actionError = $state('');

  // SAB-16: the queue is read a page at a time; the page size is kept in this browser.
  const sizes = [10, 20, 50];
  const sizeKey = 'rn-huntarr.home.sab-queue-size';
  let pageSize = $state(sizes.find((n) => n === Number(localStorage.getItem(sizeKey))) ?? 10);
  let page = $state(1);
  let start = $state(0); // the whole-queue position of the first row shown

  // SAB-21: search the whole queue by name; kept in this browser, so it outlasts each queue read, a tab change and a reload.
  const searchKey = 'rn-huntarr.home.sab-queue-search';
  let searchText = $state(localStorage.getItem(searchKey) ?? '');
  let search = untrack(() => searchText.trim()); // what the reads ask for: follows the box once typing stops
  let shownSearch = $state(''); // what the rows shown were searched by
  let typing: ReturnType<typeof setTimeout> | undefined;
  function searchChanged() {
    clearTimeout(typing);
    typing = setTimeout(() => {
      search = searchText.trim();
      localStorage.setItem(searchKey, search);
      page = 1;
      picked = new Set();
      refresh();
    }, 300);
  }

  let latest = 0; // a slow answer for another page must not replace a newer one
  async function refresh(): Promise<void> {
    const mine = ++latest;
    const from = (page - 1) * pageSize;
    const term = search;
    try {
      const r = await get<SabQueueResult>(`/api/sabnzbd/instances/${instance.id}/queue?page=${page}&page_size=${pageSize}${term ? `&search=${encodeURIComponent(term)}` : ''}`);
      if (mine !== latest) return;
      // The queue shrank past this page: show its last page instead.
      if (r.queue && r.queue.items.length === 0 && page > 1) {
        page = Math.max(1, Math.min(page - 1, Math.ceil(r.queue.matching_items / pageSize)));
        return refresh();
      }
      if (!r.queue) return keep(r);
      result = r;
      start = from;
      shownSearch = term;
      // SAB-18: with all of it on this page, what has left the queue is no longer ticked
      const here = r.queue?.items.map((i) => i.id);
      if (here && here.length === r.queue!.matching_items && [...picked].some((id) => !here.includes(id))) picked = new Set(here.filter((id) => picked.has(id)));
    } catch (e) {
      if (mine === latest) keep({ online: false, error: message(e), queue: null, speeds: [] });
    }
  }

  /** UI-48: a read that failed leaves the queue on screen, unless SABnzbd was turned off. */
  const keep = (r: SabQueueResult) => { result = instance.enabled && result?.queue ? { ...result, online: false, error: r.error } : r; };

  // SAB-07: download totals, history count and daily limit, every 15 s while on screen. A failed read keeps the last
  // values (the status line says SABnzbd is offline), so the totals don't vanish on one slow answer.
  let stats = $state<SabStats | null>(null);
  let historyCount = $state(0);
  let historyFailed = $state(false); // turns the History count red
  // SAB-22: what's left to download in the whole queue, paused downloads included; also read again after a delete.
  let remaining = $state<number | null>(null);
  const refreshRemaining = () => get<{ remaining: number | null }>(`/api/sabnzbd/instances/${instance.id}/queue-size`)
    .then((r) => { if (r.remaining !== null) remaining = r.remaining; }).catch(() => {});
  async function refreshStats() {
    // In parallel: one slow call doesn't hold up the others.
    await Promise.all([
      refreshRemaining(),
      get<SabStatsResult>(`/api/sabnzbd/instances/${instance.id}/stats`).then((r) => { if (r.stats) stats = r.stats; }).catch(() => {}),
      // SAB-10: the History tab's count; page 1 is enough, it carries the total.
      get<SabHistoryResult>(`/api/sabnzbd/instances/${instance.id}/history?page=1&page_size=10`)
        .then((h) => { if (h.history) historyCount = h.history.total_entries; }).catch(() => {}),
      get<SabHistoryResult>(`/api/sabnzbd/instances/${instance.id}/history?page=1&page_size=10&failed_only=true`)
        .then((f) => { if (f.history) historyFailed = f.history.total_entries > 0; }).catch(() => {}),
      get<DailyLimit>('/api/sabnzbd/daily-limit').then((l) => (limit = l)).catch(() => {}),
      // HOME-07: the Categories tile
      get<{ categories: string[] | null }>(`/api/sabnzbd/instances/${instance.id}/categories`)
        .then((c) => { if (c.categories) categoryCount = c.categories.length; }).catch(() => {}),
    ]);
  }
  let categoryCount = $state<number | null>(null);

  // LIMIT-03: today's downloads against the daily limit, shown only while a limit is set.
  let limit = $state<DailyLimit | null>(null);
  const limitBytes = $derived(limit ? limit.limit_gb * 1024 ** 3 : 0);
  const limitPct = $derived(limit && limitBytes ? Math.min(100, (100 * (limit.downloaded ?? 0)) / limitBytes) : 0);

  // Poll only while the card is on screen (and the browser tab is visible); coming back refreshes at once if due. Each poll waits
  // for the previous answer, so slow answers can't pile up or land out of order.
  let card: HTMLElement;
  let onScreen = $state(true);
  $effect(() => {
    const io = new IntersectionObserver(([e]) => (onScreen = e.isIntersecting));
    io.observe(card);
    return () => io.disconnect();
  });
  const statsPoll = poller(refreshStats, every('sabnzbd_stats_refresh'));
  $effect(() => {
    if (onScreen) return untrack(() => statsPoll.start());
  });
  // SAB-17: a new speed applies at once, so this effect follows it (going from a minute to a second doesn't wait out the minute).
  const queueEvery = every('sabnzbd_queue_refresh');
  const seconds = $derived(queueEvery() / 1000);
  const queuePoll = poller(refresh, queueEvery);
  $effect(() => {
    if (onScreen && seconds) return untrack(() => queuePoll.start());
  });
  const speeds = [1, 2, 3, 5, 10, 30, 60];
  // The same setting as Queue in the SABnzbd page's Refresh section (REFRESH-01), which may hold a value not listed here.
  const speedOptions = $derived(speeds.includes(seconds) ? speeds : [...speeds, seconds].sort((a, b) => a - b));
  async function setSpeed(e: Event & { currentTarget: HTMLSelectElement }) {
    const select = e.currentTarget;
    actionError = '';
    try {
      setRefresh(await put<Record<string, unknown>>('/api/settings/general', { sabnzbd_queue_refresh: Number(select.value) }));
    } catch (err) {
      select.value = String(seconds);
      actionError = message(err);
    }
  }

  // SAB-26: what SABnzbd has now may not be listed here
  const listed = (now = 0) => [...new Set(limitChoices.concat(now || []))].sort((a, b) => a - b);
  const limitOptions = $derived(listed(result?.queue?.limit_kb));
  const setLimit = (kb: string) => run(() => post(`/api/sabnzbd/instances/${instance.id}/speed-limit?kb=${Math.round(Number(kb))}`));

  // SAB-27
  const setWatching = (kb: string) => run(async () => {
    await put(`/api/sabnzbd/instances/${instance.id}`, { watching_limit_kb: Number(kb) });
    await onchange();
  });

  // SAB-19: the download speed card folds to its heading.
  const speedKey = 'rn-huntarr.home.sab-speed-collapsed';
  let speedCollapsed = $state(localStorage.getItem(speedKey) === 'true');
  function toggleSpeed() {
    speedCollapsed = !speedCollapsed;
    localStorage.setItem(speedKey, String(speedCollapsed));
  }

  // SAB-08: Queue and History tabs, as on the *arr cards (STAT-06); history loads when its tab opens. SAB-11: Categories.
  const tabs = [['queue', 'Queue'], ['history', 'History'], ['categories', 'Categories'], ['servers', 'Servers']] as const;
  const tabKey = 'rn-huntarr.home.sab-tab';
  let tab = $state<(typeof tabs)[number][0]>(tabs.find(([id]) => id === localStorage.getItem(tabKey))?.[0] ?? 'queue');
  $effect(() => localStorage.setItem(tabKey, tab));

  const periods: [Exclude<keyof SabStats, 'servers'>, string, string][] = [['day', 'Today', ''], ['week', 'This week', 'good'],
    ['month', 'This month', 'warn']];

  /** Pause or resume the whole queue, or one item. */
  async function setPaused(paused: boolean, itemId?: string) {
    actionError = '';
    busy = true;
    try {
      const target = itemId ? `queue/${encodeURIComponent(itemId)}/` : '';
      await post(`/api/sabnzbd/instances/${instance.id}/${target}${paused ? 'pause' : 'resume'}`);
      await refresh();
    } catch (e) {
      actionError = message(e);
    } finally {
      busy = false;
    }
  }

  // SAB-14: drag a download to a new place, or use Top/Bottom (keyboard, phones); the list moves at once and the next read
  // confirms it. `position` counts the whole queue, as SABnzbd's do; a place on another page shows at this page's edge until then.
  async function move(item: SabItem, position: number) {
    if (!queue) return;
    // SAB-21: among search results the rows' places in the queue aren't known; the next read shows the outcome.
    const items = queue.items.filter((i) => i.id !== item.id);
    items.splice(Math.max(0, position - start), 0, item);
    if (result?.queue && !shownSearch) result = { ...result, queue: { ...result.queue, items } };
    await run(() => post(`/api/sabnzbd/instances/${instance.id}/queue/${encodeURIComponent(item.id)}/move?position=${position}`));
  }
  let dragging = $state<SabItem | null>(null);
  let over = $state<string | null>(null);
  function drop(target: SabItem) {
    const from = dragging;
    (dragging = null), (over = null);
    if (from && queue && from.id !== target.id) move(from, start + queue.items.findIndex((i) => i.id === target.id));
  }
  const sorts = [['avg_age:asc', 'Oldest first'], ['avg_age:desc', 'Newest first'], ['name:asc', 'Name A–Z'], ['name:desc', 'Name Z–A'],
    ['size:asc', 'Smallest first'], ['size:desc', 'Largest first'], ['remaining:asc', 'Least left first'], ['remaining:desc', 'Most left first']] as const;
  // a one-shot menu: it goes back to "Sort queue…" once picked
  async function sortQueue(e: Event & { currentTarget: HTMLSelectElement }) {
    const [by, dir] = e.currentTarget.value.split(':');
    e.currentTarget.value = '';
    if (by) await run(() => post(`/api/sabnzbd/instances/${instance.id}/queue/sort?by=${by}&dir=${dir}`));
  }
  async function run(action: () => Promise<unknown>) {
    actionError = '';
    busy = true;
    try {
      await action();
    } catch (e) {
      actionError = message(e);
    } finally {
      busy = false;
      await refresh();
    }
  }

  // SAB-12: delete one download, with what it has downloaded so far, after a confirmation modal.
  let deleting = $state<SabItem[] | null>(null); // one row's, or the ticked ones (SAB-18)
  let deleteError = $state('');
  async function confirmDelete(event: SubmitEvent) {
    event.preventDefault();
    if (!deleting) return;
    busy = true;
    try {
      const list = deleting; // the dialog may be closed meanwhile
      const gone = list.map((i) => i.id);
      await post(`/api/sabnzbd/instances/${instance.id}/queue-items/delete`, { ids: gone });
      toast(`Deleted ${list.length === 1 ? list[0].name : `${formatCount(list.length)} downloads`}.`);
      deleting = null;
      picked = new Set([...picked].filter((id) => !gone.includes(id)));
      void refreshRemaining();
      await refresh();
    } catch (e) {
      deleteError = message(e);
    } finally {
      busy = false;
    }
  }
  // SAB-18: tick downloads (shift-click ticks a range) to pause, resume or delete them together. The ticks stay from page to page.
  let picked = $state(new Set<string>());
  let lastPick: string | null = null;
  const ids = $derived((result?.queue?.items ?? []).map((i) => i.id));
  const pagePicked = $derived(ids.length > 0 && ids.every((id) => picked.has(id)));
  /** Whether every ticked download is (not) paused already; only known when they are all on this page. */
  const pickedAre = (paused: boolean) => {
    const here = (result?.queue?.items ?? []).filter((i) => picked.has(i.id));
    return here.length === picked.size && here.every((i) => (i.status === 'Paused') === paused);
  };
  /** The whole queue, or all the search found, not just this page. */
  async function everyItem(): Promise<SabItem[]> {
    const items: SabItem[] = [];
    for (let p = 1; ; p++) {
      const r = await get<SabQueueResult>(`/api/sabnzbd/instances/${instance.id}/queue?page=${p}&page_size=1000${shownSearch ? `&search=${encodeURIComponent(shownSearch)}` : ''}`);
      if (!r.queue) throw new Error(r.error ?? 'SABnzbd is offline.');
      items.push(...r.queue.items);
      if (!r.queue.items.length || items.length >= r.queue.matching_items) return items;
    }
  }
  /** Reads it, unless the search changed meanwhile: then the ticks are for something else. */
  async function withEvery(use: (items: SabItem[]) => void) {
    const term = shownSearch;
    actionError = '';
    busy = true;
    try {
      const items = await everyItem();
      if (term === search && term === shownSearch) use(items);
    } catch (e) {
      actionError = message(e);
    } finally {
      busy = false;
    }
  }
  const pickEvery = () => withEvery((items) => (picked = new Set(items.map((i) => i.id))));
  // read again first, so that the question counts only what is still in the queue
  const askDelete = () => withEvery((items) => {
    const still = items.filter((i) => picked.has(i.id));
    picked = new Set(still.map((i) => i.id));
    deleteError = '';
    if (still.length) deleting = still;
    else actionError = 'The selected downloads have left the queue already.';
  });
  function pick(item: SabItem, e: MouseEvent) {
    [picked, lastPick] = [pickRows(picked, ids, item.id, lastPick, e.shiftKey), item.id];
  }
  const pausePicked = (paused: boolean) => run(() => post(`/api/sabnzbd/instances/${instance.id}/queue-items/${paused ? 'pause' : 'resume'}`, { ids: [...picked] }));
  // SAB-20: every download in the queue, on all pages, each by itself.
  const setAllPaused = (paused: boolean) => run(() => post(`/api/sabnzbd/instances/${instance.id}/queue/${paused ? 'pause' : 'resume'}`));
  /** Whether that would change nothing; only known when the whole queue is on this page. */
  const allAre = (paused: boolean) => !!queue && queue.items.length === queue.total_items && queue.items.every((i) => (i.status === 'Paused') === paused);
  // SAB-12: the labels SABnzbd puts on a job; the ones that stop it (or will fail it) in red.
  const labelTone = (l: string) => (isBadLabel(l) ? 'bad' : 'warn');
  const labelTip: Record<string, string> = {
    ENCRYPTED: 'The download is encrypted (password-protected RAR), so SABnzbd paused it. Delete it, or resume it if you have the password.',
    DUPLICATE: 'SABnzbd has downloaded this before.',
    'TOO LARGE': 'Bigger than SABnzbd\'s size limit.',
    INCOMPLETE: 'Too many articles are missing to complete it.',
  };

  const queue = $derived(result?.queue ?? null);
  const latestSpeed = $derived(queue && result?.online ? result?.speeds.at(-1)?.kb ?? null : null); // SAB-19: in the folded card's heading
  // HOME-07: the Status tile, SABnzbd's own word for the queue (Idle, Downloading…)
  const queueState = $derived(!result ? { text: '—', tone: 'quiet' }
    : !result.online || !queue ? { text: 'Offline', tone: 'bad' }
    : queue.paused ? { text: 'Paused', tone: 'warn' }
    : { text: queue.status, tone: 'good' });
  const statusLine = $derived.by(() => {
    if (!instance.enabled) return 'Disabled.';
    if (!result) return 'Connecting…';
    if (!result.online || !queue) return `Offline: ${result.error ?? 'unknown error'}`;
    const parts = [`Online${queue.version ? ` (v${queue.version})` : ''}`, queue.paused ? 'Paused' : queue.status];
    const active = !queue.paused && queue.kb_per_sec > 0;
    if (active) parts.push(speed(queue.kb_per_sec));
    if (queue.total_items > 0) parts.push(`${formatCount(queue.total_items)} in queue`);
    if (queue.size_left && queue.size_left !== '0 B') parts.push(`${queue.size_left} left`);
    if (active) parts.push(`ETA ${queue.time_left}`);
    return parts.join(' · ');
  });
</script>

<div class="numbers">
  <dl class="summary" aria-label="Downloaded">
    <!-- HOME-07: each tile opens the tab with its details -->
    {#each periods as [key, label, tone] (key)}
      <div class={tone}><dt><button type="button" onclick={() => (tab = 'history')}>{label}</button></dt><dd>{stats ? bytes(stats[key]) : '—'}</dd></div>
    {/each}
    <div class="upcoming" title="Left to download in the whole queue, paused downloads included"><dt><button type="button" onclick={() => (tab = 'queue')}>Remaining</button></dt><dd>{remaining === null ? '—' : bytes(remaining)}</dd></div>
    <div class="upgrades" title="Categories set up in SABnzbd"><dt><button type="button" onclick={() => (tab = 'categories')}>Categories</button></dt><dd><Count n={categoryCount} /></dd></div>
    <div class={queueState.tone} title="What SABnzbd's queue is doing"><dt><button type="button" onclick={() => (tab = 'servers')}>Status</button></dt><dd>{queueState.text}</dd></div>
  </dl>
</div>
<section class="card app-card speed-card" class:collapsed={speedCollapsed}>
  <header>
    <h2><button type="button" class="fold" aria-expanded={!speedCollapsed} onclick={toggleSpeed}><span class="chev" aria-hidden="true"></span>Download speed{#if speedCollapsed && latestSpeed !== null}<span class="now">{speed(latestSpeed)}</span>{/if}</button></h2>
    {#if !speedCollapsed}
    {#if queue && result?.online}
      <label class="inline small">Limit
        <select disabled={busy} bind:value={() => String(queue.limit_kb), (kb) => void setLimit(kb)}>
          <option value="0">None</option>
          {#each limitOptions as kb (kb)}<option value={String(kb)}>{speed(kb)}</option>{/each}
        </select>
      </label>
      <label class="inline small" title="Slows SABnzbd down while anyone watches a video in RnHuntarr or on a connected Plex">While watching
        <select disabled={busy} bind:value={() => String(instance.watching_limit_kb ?? 0), (kb) => void setWatching(kb)}>
          <option value="0">No change</option>
          {#each listed(instance.watching_limit_kb) as kb (kb)}<option value={String(kb)}>{speed(kb)}</option>{/each}
        </select>
      </label>
    {/if}
    <label class="inline small">Refresh every
      <select value={String(seconds)} onchange={setSpeed}>
        {#each speedOptions as n (n)}<option value={String(n)}>{n} s</option>{/each}
      </select>
    </label>
    {/if}
  </header>
  {#if !speedCollapsed}
  {#if result && queue}<SabnzbdSpeed samples={result.speeds} />{/if}
  {#if instance.slowed}<p class="muted small">Slowed down while someone is watching. The limit from before comes back about two minutes after.</p>{/if}
  {#if limit && limit.limit_gb > 0 && limit.downloaded !== null}
    <div class="cap small daily-limit">
      <span>
        {bytes(limit.downloaded)} of {limit.limit_gb} GB daily limit{#if limit.reached}: searching paused until
          {limit.resumes_at ? new Date(limit.resumes_at).toLocaleString([], { weekday: 'short', hour: '2-digit', minute: '2-digit' }) : 'tomorrow'}{/if}
      </span>
      <div class="bar {limit.reached ? 'bad' : limitPct >= 80 ? 'warn' : 'good'}" role="meter" aria-label="Downloaded today against the daily limit"
        aria-valuemin="0" aria-valuemax={limitBytes} aria-valuenow={limit.downloaded}>
        <span style:width={`${limitPct}%`}></span>
      </div>
    </div>
  {/if}
  {/if}
</section>
<div class="card app-card tab-card">
  <Tabs {tabs} bind:active={tab} label={`${instance.name} card`} prefix="sab-" counts={{ queue: queue?.total_items, history: historyCount }}
    alerts={historyFailed ? ['history'] : []} />
</div>
<section class="card app-card sab" bind:this={card}>
  <header>
    <h2><a href="/apps/sabnzbd">{instance.name}</a></h2>
    <span class="status small" class:error={result?.online === false && instance.enabled}>{statusLine}</span>
    {#if instance.id}<HealthBadge id={instance.id} />{/if}
    <span class="spacer"></span>
    <div class="icon-row" use:scrollFade>
      {#if queue}
        {#if queue.paused}
          <IconButton icon={icons.play} tone="primary" label="Resume the whole queue" disabled={busy} onclick={() => setPaused(false)} />
        {:else}
          <IconButton icon={icons.pause} label="Pause the whole queue" disabled={busy} onclick={() => setPaused(true)} />
        {/if}
      {/if}
      {#if instance.api_url}<IconButton icon={icons.open} label={`Open ${instance.name} in a new tab`} href={instance.api_url} />{/if}
    </div>
  </header>
  {#if actionError}<p class="error small" role="alert">{actionError}</p>{/if}

  <div role="tabpanel" id="sab-panel-queue" aria-labelledby="sab-tab-queue" hidden={tab !== 'queue'}>
  {#if queue}
    {#if !result?.online}<LoadError small text="Couldn't refresh. Showing the last known queue." retry={refresh} />{/if}
    {#if queue.total_items > 1 || searchText}
      <div class="sort-bar">
        <input type="search" class="small" placeholder="Search names" aria-label="Search the queue" maxlength="200" bind:value={searchText} oninput={searchChanged} />
        {#if shownSearch}<span class="muted small" role="status"><Count n={queue.matching_items} /> of <Count n={queue.total_items} /></span>{/if}
        <span class="spacer"></span>
        <IconButton labelled icon={icons.pause} text="Pause all" label="Pause every download in the queue, on all pages, so you can resume them a few at a time" disabled={busy || allAre(true)} onclick={() => setAllPaused(true)} />
        <IconButton labelled icon={icons.play} text="Resume all" label="Resume every paused download in the queue, on all pages" disabled={busy || allAre(false)} onclick={() => setAllPaused(false)} />
        <select aria-label="Sort the queue" onchange={sortQueue} disabled={busy}>
          <option value="" disabled selected>Sort queue…</option>
          {#each sorts as [value, text] (value)}<option {value}>{text}</option>{/each}
        </select>
      </div>
    {/if}
    {#if queue.items.length === 0}
      <p class="muted small">{#if shownSearch && queue.total_items}No downloads match the search. <button type="button" class="link" onclick={() => { searchText = ''; searchChanged(); }}>Clear the search</button>{:else}The queue is empty.{/if}</p>
    {:else}
      {#if picked.size}
        <div class="bulk" role="toolbar" aria-label="Selected downloads">
          <strong class="small"><Count n={picked.size} /> selected</strong>
          {#if pagePicked && picked.size < queue.matching_items}
            <button type="button" class="link small" disabled={busy} onclick={pickEvery}>Select all <Count n={queue.matching_items} />{shownSearch ? ' matches' : ''}</button>
          {/if}
          <IconButton labelled icon={icons.pause} text="Pause" label="Pause the selected downloads" disabled={busy || pickedAre(true)} onclick={() => pausePicked(true)} />
          <IconButton labelled icon={icons.play} text="Resume" label="Resume the selected downloads" disabled={busy || pickedAre(false)} onclick={() => pausePicked(false)} />
          <IconButton labelled icon={icons.trash} tone="danger" text="Delete" label="Delete the selected downloads and their files" disabled={busy} onclick={askDelete} />
          <button type="button" class="link small" onclick={() => (picked = new Set())}>Clear selection</button>
        </div>
      {/if}
      <div class="table-wrap">
        <table class="small queue stack">
          <thead>
            <tr><th class="act" aria-label="Drag to reorder"></th><th class="act"><input type="checkbox" checked={pagePicked}
              onclick={() => (picked = pickPage(picked, ids))} aria-label="Select the downloads on this page" /></th><th>Name</th><th>Status</th><th>Progress</th><th>Left</th><th>ETA</th><th>Category</th><th></th></tr>
          </thead>
          <tbody>
            {#each queue.items as item, index (item.id)}
              <!-- SAB-14: rows drag to a new place; Top and Bottom do the same from the keyboard and on phones -->
              <tr draggable={!busy && !shownSearch} class:drop-target={over === item.id && dragging?.id !== item.id} class:dragged={dragging?.id === item.id}
                ondragstart={(e) => { dragging = item; e.dataTransfer?.setData('text/plain', item.id); }}
                ondragover={(e) => { if (dragging) { e.preventDefault(); over = item.id; } }}
                ondragleave={() => { if (over === item.id) over = null; }}
                ondrop={(e) => { e.preventDefault(); drop(item); }}
                ondragend={() => { dragging = null; over = null; }}>
                <td class="act grip" aria-hidden="true">{#if !shownSearch}<span class="icon" style:mask-image={`url("${icons.grip}")`}></span>{/if}</td>
                <td class="act lead"><input type="checkbox" checked={picked.has(item.id)} onclick={(e) => pick(item, e)} aria-label={`Select ${item.name}`} /></td>
                <td class="name primary">{item.name}</td>
                <td>
                  {item.status}
                  {#each item.labels as label (label)}
                    <span class="badge {labelTone(label)} label" title={labelTip[label.toUpperCase()] ?? `SABnzbd: ${label}`}>{label}</span>
                  {/each}
                </td>
                <td class="progress full">
                  <div class="bar good" role="progressbar" aria-label="Downloaded" aria-valuemin="0" aria-valuemax="100"
                    aria-valuenow={item.percentage}>
                    <span style:width={`${Math.min(100, Math.max(0, item.percentage))}%`}></span>
                  </div>
                  <span class="muted">{item.percentage}% of {item.size}</span>
                </td>
                <td data-label="Left">{item.size_left}</td>
                <td data-label="ETA">{item.time_left}</td>
                <td data-label="Category">{item.category ?? '—'}</td>
                <td class="row-action">
                  {#if item.status === 'Paused'}
                    <IconButton icon={icons.play} label="Resume this download" disabled={busy} onclick={() => setPaused(false, item.id)} />
                  {:else}
                    <IconButton icon={icons.pause} label="Pause this download" disabled={busy} onclick={() => setPaused(true, item.id)} />
                  {/if}
                  <IconButton icon={icons.moveTop} label="Move this download to the top" disabled={busy || (!shownSearch && start + index === 0)} onclick={() => move(item, 0)} />
                  <IconButton icon={icons.moveBottom} label="Move this download to the bottom" disabled={busy || (!shownSearch && start + index === queue.total_items - 1)}
                    onclick={() => move(item, queue!.total_items - 1)} />
                  <IconButton icon={icons.trash} tone="danger" label="Delete this download and its files" disabled={busy}
                    onclick={() => { deleteError = ''; deleting = [item]; }} />
                </td>
              </tr>
            {/each}
          </tbody>
        </table>
      </div>
      {#if queue.matching_items > sizes[0]}
        <Pager {page} pages={Math.ceil(queue.matching_items / pageSize)} onpage={(p) => { page = p; refresh(); }}>
          <span class="spacer"></span>
          <label class="inline small">Per page
            <select bind:value={pageSize} onchange={() => { page = 1; localStorage.setItem(sizeKey, String(pageSize)); refresh(); }}>
              {#each sizes as n (n)}<option value={n}>{formatCount(n)}</option>{/each}
            </select>
          </label>
        </Pager>
      {/if}
    {/if}
  {/if}
  </div>
  {#if tab === 'history'}
    <div role="tabpanel" id="sab-panel-history" aria-labelledby="sab-tab-history"><SabnzbdHistory {instance} polling={onScreen} ontotal={(n) => (historyCount = n)} /></div>
  {/if}
  {#if tab === 'categories'}
    <div role="tabpanel" id="sab-panel-categories" aria-labelledby="sab-tab-categories"><SabnzbdCategories {instance} /></div>
  {/if}
  {#if tab === 'servers'}
    <div role="tabpanel" id="sab-panel-servers" aria-labelledby="sab-tab-servers"><SabnzbdServers {stats} /></div>
  {/if}
</section>

<Modal bind:open={() => deleting !== null, (v) => { if (!v) deleting = null; }} title={deleting && deleting.length > 1 ? `Delete ${formatCount(deleting.length)} downloads` : 'Delete download'}>
  <form onsubmit={confirmDelete}>
    <p>Delete <strong class="item-name">{deleting?.slice(0, 5).map((i) => i.name).join(', ')}</strong>{deleting && deleting.length > 5 ? ` and ${formatCount(deleting.length - 5)} more` : ''} from {instance.name}'s queue?</p>
    <p class="muted small">What {deleting?.length === 1 ? `it has downloaded so far (${deleting[0].percentage}% of ${deleting[0].size})` : 'they have downloaded so far'} is deleted too. This can't be undone.</p>
    {#if deleteError}<p class="error small" role="alert">{deleteError}</p>{/if}
    <div class="actions">
      <button type="button" onclick={() => (deleting = null)}>Cancel</button>
      <button class="danger" disabled={busy}>{busy ? 'Deleting…' : deleting && deleting.length > 1 ? `Delete ${formatCount(deleting.length)}` : 'Delete'}</button>
    </div>
  </form>
</Modal>

<style>
  .label { margin-left: 0.35rem; }
  .speed-card { margin-bottom: 1rem; }
  .speed-card header { margin-bottom: 0.5rem; }
  .speed-card.collapsed header { margin-bottom: 0; }
  .speed-card h2 { flex: 1; }
  .fold { display: flex; align-items: center; justify-content: flex-start; gap: 0.6rem; width: 100%; padding: 0; border: none; background: none; color: inherit; font: inherit; text-align: left; cursor: pointer; }
  .now { color: var(--muted); font-size: 0.875rem; font-weight: 400; font-variant-numeric: tabular-nums; }
  .fold:hover { background: none; }
  .chev { flex: none; width: 0.5rem; height: 0.5rem; margin-left: 0.15rem; border: solid var(--muted); border-width: 0 1.5px 1.5px 0;
    transform: translateY(-2px) rotate(45deg); transition: transform var(--ease); }
  .fold[aria-expanded='false'] .chev { transform: rotate(-45deg); }
  .row-action { white-space: nowrap; }
  .sort-bar { display: flex; flex-wrap: wrap; align-items: center; justify-content: flex-end; gap: 0.5rem 0.75rem; margin-bottom: 0.5rem; }
  .act { width: 1%; white-space: nowrap; }
  .act input { margin: 0; vertical-align: middle; }
  .grip { cursor: grab; color: var(--muted); }
  tr[draggable='true'] { cursor: grab; }
  tr.dragged { opacity: 0.5; }
  tr.drop-target td { box-shadow: inset 0 2px 0 var(--accent); }
  @media (max-width: 600px) { .grip { display: none; } } /* stacked rows on phones, where dragging doesn't work: Top and Bottom do */
  .item-name { word-break: break-word; }
</style>
