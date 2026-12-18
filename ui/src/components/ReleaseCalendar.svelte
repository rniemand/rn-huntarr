<script module lang="ts">
  import type { Tone } from '../lib/library';

  const months: Record<string, Date> = {}; // per instance, kept while the app is open, so coming back from an item keeps the month

  /** One thing on the calendar: an episode airing, or a movie or album release. `day` is the local day it falls on. */
  export interface CalendarEntry { key: string; day: Date; title: string; sub?: string; meta: string; tone: Tone; href: string; tip: string; monitored: boolean }
</script>

<script lang="ts">
  import LoadError from './LoadError.svelte';
  import { untrack } from 'svelte';
  import { message } from '../lib/api';
  import { instanceName } from '../lib/library';
  import { visible } from '../lib/libraryPrefs.svelte';
  import { tip } from '../lib/tooltip';
  import * as icons from '../lib/icons';
  import IconButton from './IconButton.svelte';
  import UnmonitoredToggle from './UnmonitoredToggle.svelte';

  // LIB-22/23/24: a month of an instance's releases, Monday-first weeks in the browser's time zone; each entry links to its item.
  // load gets the query (start=&end=) for the grid's range, a day wider each side so date-only releases near the edges are not lost.
  let { id, app, load }: { id: string; app: 'Sonarr' | 'Radarr' | 'Lidarr'; load: (query: string) => Promise<CalendarEntry[]> } = $props();
  const firstOf = (d: Date) => new Date(d.getFullYear(), d.getMonth(), 1);
  let month = $state(untrack(() => months[id]) ?? firstOf(new Date()));
  $effect(() => {
    months[id] = month;
  });
  const shift = (n: number) => (month = new Date(month.getFullYear(), month.getMonth() + n, 1));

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
  let entries = $state<CalendarEntry[] | null>(null);
  let error = $state('');
  $effect(() => {
    instanceName(id, app).then((n) => (name = n)).catch(() => {});
  });
  $effect(() => {
    const start = new Date(days[0]);
    start.setDate(start.getDate() - 1);
    const end = new Date(days[days.length - 1]);
    end.setDate(end.getDate() + 2);
    let stale = false; // a later month was asked for before this one came back
    error = '';
    entries = null;
    load(`start=${encodeURIComponent(start.toISOString())}&end=${encodeURIComponent(end.toISOString())}`)
      .then((e) => !stale && (entries = e))
      .catch((e) => !stale && (error = message(e)));
    return () => (stale = true);
  });

  const byDay = $derived.by(() => {
    const map = new Map<string, CalendarEntry[]>();
    for (const e of visible(entries ?? [])) {
      const key = e.day.toDateString();
      map.set(key, [...(map.get(key) ?? []), e]);
    }
    return map;
  });
  const shownCount = $derived(days.reduce((n, d) => n + (byDay.get(d.toDateString())?.length ?? 0), 0));

  const today = new Date().toDateString();
  const weekdays = $derived(days.slice(0, 7).map((d) => d.toLocaleDateString(undefined, { weekday: 'short' })));
</script>

<nav class="crumbs small" aria-label="Breadcrumbs">
  <a href={`/${app.toLowerCase()}/${id}`}>{app} library</a><span class="sep muted" aria-hidden="true">›</span><span aria-current="page">Calendar</span>
</nav>
<div class="page-head">
  <h1>{app} calendar{#if name} <span class="muted">· {name}</span>{/if}</h1>
  <div class="tools">
    <UnmonitoredToggle />
    <div class="nav">
      <IconButton icon={icons.previous} label="Previous month" onclick={() => shift(-1)} />
      <button type="button" onclick={() => (month = firstOf(new Date()))}>Today</button>
      <IconButton icon={icons.next} label="Next month" onclick={() => shift(1)} />
    </div>
  </div>
</div>

<h2 class="month">
  {month.toLocaleDateString(undefined, { month: 'long', year: 'numeric' })}
  {#if entries === null && !error}<span class="muted small">Loading…</span>{/if}
</h2>
{#if error}<LoadError text={error} />{/if}

<div class="grid" role="list" aria-label={`${app} releases in ${month.toLocaleDateString(undefined, { month: 'long', year: 'numeric' })}`}>
  {#each weekdays as w (w)}<div class="weekday muted small" aria-hidden="true">{w}</div>{/each}
  {#each days as d (d.getTime())}
    {@const list = byDay.get(d.toDateString()) ?? []}
    <div class="day" role="listitem" class:out={d.getMonth() !== month.getMonth()} class:today={d.toDateString() === today} class:empty={!list.length}>
      <div class="date small">
        <span class="wd">{d.toLocaleDateString(undefined, { weekday: 'short' })}</span>
        {d.getDate()}
      </div>
      {#each list as e (e.key)}
        <a class="ep {e.tone}" href={e.href} use:tip={e.tip}>
          <span class="show">{e.title}{#if e.sub}<span class="sub muted">{e.sub}</span>{/if}</span>
          <span class="meta muted">{e.meta}</span>
        </a>
      {/each}
    </div>
  {/each}
</div>
{#if entries && !shownCount}<!-- UI-34 -->
  <p class="muted">Nothing this month. <button type="button" class="link" onclick={() => shift(1)}>Next month</button></p>
{/if}

<style>
  .crumbs { margin-bottom: 0.75rem; }
  .sep { margin: 0 0.4rem; }
  .nav { display: flex; align-items: center; gap: 0.4rem; }
  .month { display: flex; align-items: baseline; gap: 0.75rem; margin: 0 0 0.75rem; font-size: 1.15rem; }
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
  .ep.muted .show { color: var(--muted); }
  .show, .meta { overflow: hidden; text-overflow: ellipsis; }
  .meta { font-size: 0.72rem; }
  .sub { display: none; } /* in the tooltip on the month grid; written out in the agenda (MOB-11) */
  @media (max-width: 760px) {
    /* an agenda: only the days that have something, each with its weekday */
    .grid { display: block; background: none; border: none; }
    .weekday, .day.empty, .day.out { display: none; }
    .day { min-height: 0; margin-bottom: 0.5rem; border: 1px solid var(--border); border-radius: var(--radius-sm); }
    .wd { display: inline; }
    .ep { flex-direction: row; justify-content: space-between; align-items: center; gap: 0.75rem; font-size: 0.85rem; padding: 0.3rem 0.5rem; }
    .meta { font-size: inherit; flex: none; }
    .show { min-width: 0; }
    .sub { display: block; font-size: 0.78rem; }
  }
</style>
