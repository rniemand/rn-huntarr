<script module lang="ts">
  import type { CalendarEntry } from '../lib/calendar';

  const months: Record<string, Date> = {}; // per instance, kept while the app is open, so coming back from an item keeps the month
  const seen: Record<string, CalendarEntry[]> = {}; // LIB-86: by source and month: shown at once, until the new answer is there
</script>

<script lang="ts">
  import { untrack } from 'svelte';
  import { get, message } from '../lib/api';
  import { byDay, itemOf, releases, type Source } from '../lib/calendar';
  import { instanceName, matches } from '../lib/library';
  import { listView } from '../lib/paged.svelte';
  import { libraryPrefs, visible } from '../lib/libraryPrefs.svelte';
  import { appTitles, type AppName, type InstanceStatus } from '../lib/settings';
  import { loadRequests, requests } from '../lib/requests.svelte';
  import { session } from '../lib/session.svelte';
  import { toast } from '../lib/toast.svelte';
  import { loadSources, sources as sourcesHere, titles } from '../lib/titles.svelte';
  import { loadNights, nights, timeOf } from '../lib/nights.svelte';
  import { tip } from '../lib/tooltip';
  import { userPath } from '../lib/userPaths';
  import * as icons from '../lib/icons';
  import IconButton from '../components/IconButton.svelte';
  import CalendarLink from '../components/CalendarLink.svelte';
  import LoadError from '../components/LoadError.svelte';
  import UnmonitoredToggle from '../components/UnmonitoredToggle.svelte';

  // LIB-22/23/24: a month of an instance's releases, Monday-first weeks in the browser's time zone; each entry links to its item.
  // LIB-67: without an instance, of every enabled one together.
  // CAL-03: mine: in My Media: what is monitored, linked to its pages there.
  let { id, app, mine = false }: { id?: string; app?: AppName; mine?: boolean } = $props();
  const what = $derived(app ? `${appTitles[app]} releases` : 'Releases');
  const firstOf = (d: Date) => new Date(d.getFullYear(), d.getMonth(), 1);
  let month = $state(untrack(() => months[id ?? 'all']) ?? firstOf(new Date()));
  $effect(() => {
    months[id ?? 'all'] = month;
  });
  const shift = (n: number) => (month = new Date(month.getFullYear(), month.getMonth() + n, 1));

  // LIB-91: straight to a month
  const monthNames = Array.from({ length: 12 }, (_, m) => new Date(2000, m, 1).toLocaleDateString(undefined, { month: 'long' }));
  const years = $derived.by(() => {
    const [now, open] = [new Date().getFullYear(), month.getFullYear()];
    const [from, to] = [Math.min(now - 20, open), Math.max(now + 3, open)];
    return Array.from({ length: to - from + 1 }, (_, i) => to - i);
  });

  // Whole weeks covering the month: from the Monday on or before the 1st to the Sunday on or after the last day.
  const days = $derived.by(() => {
    const day = new Date(month);
    day.setDate(1 - ((day.getDay() + 6) % 7));
    const out: Date[] = [];
    while (out.length % 7 || day.getMonth() === month.getMonth() || day < month) {
      out.push(new Date(day));
      day.setDate(day.getDate() + 1);
    }
    return out;
  });

  let name = $state('');
  let sources = $state.raw<Source[] | null>(null);
  let found = $state.raw<Record<string, CalendarEntry[]>>({}); // by source
  const entries = $derived(Object.values(found).flat());
  let waiting = $state(0); // for so many sources
  let errors = $state<string[]>([]);
  $effect(() => {
    if (id && app) {
      sources = [{ id, app, name: '' }];
      instanceName(id, appTitles[app]).then((n) => (name = n)).catch(() => {});
    } else {
      (mine ? loadSources().then(() => sourcesHere.list!) : get<InstanceStatus[]>('/api/status').then((all) => all.filter((i) => i.enabled))).then((on) => {
        sources = on.map((i) => ({ id: i.instance_id, app: i.app as AppName, name: on.filter((x) => x.app === i.app).length > 1 ? i.name : '' }));
      }).catch((e) => (errors = [message(e)]));
    }
  });
  $effect(() => {
    if (!sources) return;
    // a day wider each side, so date-only releases near the edges are not lost
    const start = new Date(days[0]);
    start.setDate(start.getDate() - 1);
    const end = new Date(days[days.length - 1]);
    end.setDate(end.getDate() + 2);
    let stale = false; // a later month was asked for before this one came back
    const query = `start=${encodeURIComponent(start.toISOString())}&end=${encodeURIComponent(end.toISOString())}`;
    const keyOf = (s: Source) => `${s.id}/${s.name}/${query}`;
    [errors, found, waiting] = [[], Object.fromEntries(sources.map((s) => [s.id, seen[keyOf(s)] ?? []])), sources.length];
    for (const source of sources) {
      releases(source, query)
        .then((e) => {
          seen[keyOf(source)] = e;
          if (!stale) found = { ...found, [source.id]: e };
        })
        .catch((e) => { if (!stale) errors.push(id ? message(e) : `${source.name || appTitles[source.app]}: ${message(e)}`); })
        .finally(() => { if (!stale) waiting--; });
    }
    return () => (stale = true);
  });

  // LIB-67: which apps are shown, kept in this browser; only offered when there is more than one
  const kinds: [AppName, string, string, string][] = [['sonarr', 'Shows', 'Show', icons.tv], ['radarr', 'Movies', 'Movie', icons.film], ['lidarr', 'Music', 'Album', icons.music]];
  const hiddenKey = 'rn-huntarr.calendar.hidden';
  let hidden = $state((localStorage.getItem(hiddenKey) ?? '').split(',').filter(Boolean));
  const offered = $derived(id ? [] : kinds.filter(([a]) => sources?.some((s) => s.app === a)));
  const isHidden = (a: AppName) => offered.length > 1 && hidden.includes(a);
  function show(a: AppName, on: boolean) {
    hidden = on ? hidden.filter((h) => h !== a) : [...hidden, a];
    localStorage.setItem(hiddenKey, hidden.join(','));
  }

  // CAL-04: only what this account follows, asked for or has on My List
  const oursKey = 'rn-huntarr.calendar.mine';
  let onlyOurs = $state(untrack(() => mine) && localStorage.getItem(oursKey) === 'on');
  let ours = $state.raw<Set<string> | null>(null); // null: not known yet
  $effect(() => {
    if (!onlyOurs || untrack(() => ours)) return;
    type Followed = { instance_id: string; id: number }[];
    Promise.all([get<{ shows: Followed; movies: Followed; artists: Followed }>('/api/media/following'), loadRequests(), titles.read.load()]).then(([f]) => {
      ours = new Set([...f.shows, ...f.movies, ...f.artists, ...titles.data!.titles.filter((t) => t.listed),
        ...requests.list!.flatMap((r) => (r.item_id && r.approved !== false && r.username === session.username ? [{ instance_id: r.instance_id, id: r.item_id }] : []))].map((t) => `${t.instance_id}/${t.id}`));
    }).catch((e) => { onlyOurs = false; toast(message(e), false); });
  });
  function showOurs(on: boolean) {
    onlyOurs = on;
    if (on) localStorage.setItem(oursKey, 'on');
    else localStorage.removeItem(oursKey);
  }

  // CAL-06: the movie nights this account goes to, or hasn't answered
  $effect(() => { if (!id) loadNights().catch(() => {}); });
  const evenings = $derived(id ? [] : (nights.list ?? []).filter((n) => (n.mine || n.coming !== false) && matches(n.title, query)));
  const eveningsOn = (d: Date) => evenings.filter((n) => new Date(n.at).toDateString() === d.toDateString());

  // LIB-98: a search, kept while the app is open
  const view = untrack(() => listView(`calendar ${id ?? 'all'}`));
  let query = $state(view.query);
  $effect(() => void (view.query = query));

  const listed = $derived(byDay((mine ? entries.filter((e) => e.monitored && (!onlyOurs || ours?.has(itemOf(e)))) : visible(entries)).filter((e) => !isHidden(e.app) && matches(`${e.title} ${e.sub ?? ''} ${e.meta}`, query))));
  const shownCount = $derived(days.reduce((n, d) => n + (listed.get(d.toDateString())?.length ?? 0), 0));

  // LIB-74: what the edges mean; only albums can be partly there
  const key = $derived([['good', 'Downloaded'], ...(sources?.some((s) => s.app === 'lidarr' && !isHidden('lidarr')) ? [['warn', 'Partly downloaded']] : []),
    ['bad', 'Missing'], ['muted', libraryPrefs.showUnmonitored && !mine ? 'Not out yet or unmonitored' : 'Not out yet']]);

  const today = new Date().toDateString();

  // LIB-84: the narrow screens' agenda opens at today (or the next day with a release, or else the last), once it's all there. Not when
  // it has been scrolled meanwhile, as Back does (UI-36). In the month grid today is in view as it is.
  let grid: HTMLDivElement;
  let toToday = true;
  $effect(() => {
    if (!sources || waiting || !toToday) return;
    toToday = false;
    if (scrollY || !matchMedia('(max-width: 760px)').matches || month.getTime() !== firstOf(new Date()).getTime()) return;
    const filled = days.filter((d) => d.getMonth() === month.getMonth() && listed.has(d.toDateString()));
    const day = filled.find((d) => d.toDateString() === today || d > new Date()) ?? filled.at(-1);
    if (day && day !== filled[0]) grid.children[weekdays.length + days.indexOf(day)].scrollIntoView();
  });
  function goToday() {
    scrollTo(0, 0);
    toToday = true;
    month = firstOf(new Date());
  }
  const weekdays = $derived(days.slice(0, 7).map((d) => d.toLocaleDateString(undefined, { weekday: 'short' })));
</script>

{#if app}
  <nav class="crumbs small" aria-label="Breadcrumbs">
    <a href={`/${app}/${id}`}>{appTitles[app]} library</a><span class="sep muted" aria-hidden="true">›</span><span aria-current="page">Calendar</span>
  </nav>
{/if}
<div class="page-head">
  <h1>{app ? `${appTitles[app]} calendar` : 'Calendar'}{#if name}{' '}<span class="muted">· {name}</span>{/if}</h1>
  <div class="tools">
    <div class="kinds" role="group" aria-label="What to show">
      {#if offered.length > 1}
        {#each offered as [a, label] (a)}
          <label class="check small"><input type="checkbox" checked={!isHidden(a)} onchange={(e) => show(a, e.currentTarget.checked)} /> {label}</label>
        {/each}
      {/if}
      {#if mine}<label class="check small" title="What you follow, asked for or have on My List"><input type="checkbox" checked={onlyOurs} onchange={(e) => showOurs(e.currentTarget.checked)} /> Only mine</label>{:else}<UnmonitoredToggle />{/if}
    </div>
    <input type="search" class="find" bind:value={query} placeholder="Find a title" aria-label="Find a title in the calendar" />
    {#if !id}<CalendarLink {mine} />{/if}
    <button type="button" onclick={goToday}>Today</button>
    <div class="nav">
      <IconButton icon={icons.previous} label="Previous month" onclick={() => shift(-1)} />
      <select aria-label="Month" value={month.getMonth()} onchange={(e) => (month = new Date(month.getFullYear(), Number(e.currentTarget.value), 1))}>
        {#each monthNames as name, m (m)}<option value={m}>{name}</option>{/each}
      </select>
      <select aria-label="Year" value={month.getFullYear()} onchange={(e) => (month = new Date(Number(e.currentTarget.value), month.getMonth(), 1))}>
        {#each years as y (y)}<option value={y}>{y}</option>{/each}
      </select>
      <IconButton icon={icons.next} label="Next month" onclick={() => shift(1)} />
    </div>
  </div>
</div>

<h2 class="month">
  {month.toLocaleDateString(undefined, { month: 'long', year: 'numeric' })}
  {#if waiting || (!sources && !errors.length) || (onlyOurs && !ours)}<span class="muted small">Loading…</span>{/if}
</h2>
{#if sources?.length}
  <ul class="key small muted" aria-label="Colours">
    {#each key as [tone, label] (tone)}<li><span class="edge {tone}" aria-hidden="true"></span>{label}</li>{/each}
  </ul>
{/if}
{#each errors as text (text)}<LoadError {text} />{/each}
{#if sources && !sources.length && !mine}<p class="muted">Connect <a href="/apps/sonarr">Sonarr</a>, <a href="/apps/radarr">Radarr</a> or <a href="/apps/lidarr">Lidarr</a> to see what's coming out.</p>{/if}

<div class="grid" bind:this={grid} role="list" aria-label={`${what} in ${month.toLocaleDateString(undefined, { month: 'long', year: 'numeric' })}`}>
  {#each weekdays as w (w)}<div class="weekday muted small" aria-hidden="true">{w}</div>{/each}
  {#each days as d (d.getTime())}
    {@const list = listed.get(d.toDateString()) ?? []}
    {@const together = eveningsOn(d)}
    <div class="day" role="listitem" class:out={d.getMonth() !== month.getMonth()} class:today={d.toDateString() === today} class:empty={!list.length && !together.length}>
      <div class="date small">
        <span class="wd">{d.toLocaleDateString(undefined, { weekday: 'short' })}</span>
        {d.getDate()}
      </div>
      {#each together as n (n.id)}
        <a class="ep night" href={`/media/nights?night=${n.id}`} use:tip={`${n.title}, together with ${[...(n.mine ? [] : [n.host]), ...n.guests.map((g) => g.name)].join(', ')}`}>
          <span class="show"><span class="kind" role="img" aria-label="Movie night" style:mask-image={`url("${icons.movieNight}")`}></span>{n.title}</span>
          <span class="meta muted">{timeOf(n.at)}{!n.mine && n.coming === null ? ' · answer?' : ''}</span>
        </a>
      {/each}
      {#each list as e (e.key)}
        <!-- an album with nothing downloaded has no page in My Media -->
        {@const href = !mine ? e.href : e.app === 'lidarr' && !['good', 'warn'].includes(e.tone) ? undefined : userPath(e.href)}
        <svelte:element this={href ? 'a' : 'span'} class="ep {e.tone}" {href} use:tip={e.tip}>
          <span class="show">{#if !app}{@const [, , kind, icon] = kinds.find(([a]) => a === e.app)!}<span class="kind" role="img" aria-label={kind} style:mask-image={`url("${icon}")`}></span>{/if}{e.title}{#if e.sub}<span class="sub muted">{e.sub}</span>{/if}{#if e.from}<span class="from muted">{e.from}</span>{/if}</span>
          <span class="meta muted">{e.meta}</span>
        </svelte:element>
      {/each}
    </div>
  {/each}
</div>
{#if sources?.length && !waiting && !errors.length && !shownCount && (!onlyOurs || ours)}<!-- UI-34 -->
  <p class="muted">{#if query.trim()}Nothing matches this month. <button type="button" class="link" onclick={() => (query = '')}>Clear the search</button> ·{:else if onlyOurs}Nothing of what you follow, asked for or have on My List this month. <button type="button" class="link" onclick={() => showOurs(false)}>Show everything</button> ·{:else}Nothing this month.{/if}{' '}<button type="button" class="link" onclick={() => shift(1)}>Next month</button></p>
{/if}

<style>
  .crumbs { margin-bottom: 0.75rem; }
  .sep { margin: 0 0.4rem; }
  .find { width: 12rem; }
  .nav { display: flex; flex-wrap: wrap; align-items: center; gap: 0.4rem; }
  .kinds { display: flex; flex-wrap: wrap; gap: 0.35rem 0.9rem; }
  @media (max-width: 600px) { /* LIB-106: what to show, the search with its buttons, the month: each a line of its own */
    .kinds, .nav { flex-basis: 100%; }
    .kinds { row-gap: 0; }
    .nav { flex-wrap: nowrap; }
    .nav select { flex: 1; min-width: 0; }
  }
  .kind { display: inline-block; width: 0.75rem; height: 0.75rem; margin-right: 0.3rem; vertical-align: -0.08rem; background: var(--muted); mask: no-repeat center / contain; }
  .month { display: flex; align-items: baseline; gap: 0.75rem; margin: 0 0 0.75rem; font-size: 1.15rem; }
  .key { display: flex; flex-wrap: wrap; gap: 0.2rem 1rem; margin: 0 0 0.6rem; padding: 0; list-style: none; }
  .key li { display: flex; align-items: center; gap: 0.4rem; }
  .edge { width: 3px; height: 0.9rem; border-radius: 2px; background: var(--muted); }
  .edge.good { background: var(--good); }
  .edge.bad { background: var(--error); }
  .edge.warn { background: var(--warning); }
  .grid { display: grid; grid-template-columns: repeat(7, minmax(0, 1fr)); border: 1px solid var(--border); border-radius: var(--radius-sm); overflow: hidden; background: var(--border); gap: 1px; }
  .weekday { background: var(--panel-2); padding: 0.3rem 0.5rem; text-align: center; }
  .day { background: var(--panel); min-height: 6.5rem; padding: 0.3rem; display: flex; flex-direction: column; gap: 0.2rem; min-width: 0; }
  .day.out { background: var(--panel-2); }
  .day.out .date { opacity: 0.5; }
  .date { padding: 0 0.2rem; color: var(--muted); }
  .day.today .date { color: var(--accent); font-weight: 600; }
  .wd { display: none; }
  .ep {
    display: flex; flex-direction: column; padding: 0.15rem 0.35rem; border-radius: 4px; font-size: 0.78rem; line-height: 1.3;
    color: var(--text); text-decoration: none; background: var(--panel-2); border-left: 3px solid var(--muted); white-space: nowrap; overflow: hidden;
  }
  @media not ((hover: none) and (pointer: coarse)) { .ep:hover { background: var(--hover); } } /* MOB-12 */
  @media (pointer: coarse) { .ep { min-height: 44px; justify-content: center; } } /* MOB-25: tap size */
  .ep.good { border-left-color: var(--good); }
  .ep.bad { border-left-color: var(--error); }
  .ep.warn { border-left-color: var(--warning); }
  .ep.night { border-left-color: var(--accent); }
  .ep.muted .show { color: var(--muted); }
  .show, .meta { overflow: hidden; text-overflow: ellipsis; }
  .meta { font-size: 0.72rem; }
  .from { display: block; overflow: hidden; text-overflow: ellipsis; font-size: 0.72rem; }
  .sub { display: none; } /* in the tooltip on the month grid; written out in the agenda (MOB-11) */
  @media (max-width: 760px) {
    /* an agenda: only the days that have something, each with its weekday */
    .grid { display: block; background: none; border: none; }
    .weekday, .day.empty, .day.out { display: none; }
    .day { scroll-margin-top: calc(var(--topbar-height, 0px) + var(--player-height, 0px) + 0.5rem); min-height: 0; margin-bottom: 0.5rem; border: 1px solid var(--border); border-radius: var(--radius-sm); }
    .wd { display: inline; }
    .ep { flex-direction: row; justify-content: space-between; align-items: center; gap: 0.75rem; font-size: 0.85rem; padding: 0.3rem 0.5rem; }
    .meta { font-size: inherit; flex: none; }
    .show { min-width: 0; }
    .sub { display: block; font-size: 0.78rem; }
  }
</style>
