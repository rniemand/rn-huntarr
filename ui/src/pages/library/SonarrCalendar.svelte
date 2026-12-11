<script module lang="ts">
  const months: Record<string, Date> = {}; // kept while the app is open, so coming back from a season keeps the month
</script>

<script lang="ts">
  import { untrack } from 'svelte';
  import { get, message } from '../../lib/api';
  import { episodeState, instanceName } from '../../lib/library';
  import { visible } from '../../lib/libraryPrefs.svelte';
  import { tip } from '../../lib/tooltip';
  import * as icons from '../../lib/icons';
  import IconButton from '../../components/IconButton.svelte';
  import UnmonitoredToggle from '../../components/UnmonitoredToggle.svelte';

  // LIB-22: a month of a Sonarr instance's airing episodes, Monday-first weeks in the browser's time zone; each links to its season.
  interface Episode {
    id: number; series_id: number; series_title: string | null; season_number: number; episode_number: number; title: string | null;
    air_date_utc: string | null; has_file: boolean; monitored: boolean;
  }

  let { id }: { id: string } = $props();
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
  let episodes = $state<Episode[] | null>(null);
  let error = $state('');
  $effect(() => {
    instanceName(id, 'Sonarr').then((n) => (name = n)).catch(() => {});
  });
  $effect(() => {
    const end = new Date(days[days.length - 1]);
    end.setDate(end.getDate() + 1);
    let stale = false; // a later month was asked for before this one came back
    error = '';
    episodes = null;
    get<Episode[]>(`/api/instances/${id}/calendar?start=${encodeURIComponent(days[0].toISOString())}&end=${encodeURIComponent(end.toISOString())}`)
      .then((e) => !stale && (episodes = e))
      .catch((e) => !stale && (error = message(e)));
    return () => (stale = true);
  });

  const byDay = $derived.by(() => {
    const map = new Map<string, Episode[]>();
    for (const e of visible(episodes ?? [])) {
      if (!e.air_date_utc) continue;
      const key = new Date(e.air_date_utc).toDateString();
      map.set(key, [...(map.get(key) ?? []), e]);
    }
    return map;
  });

  const today = new Date().toDateString();
  const weekdays = $derived(days.slice(0, 7).map((d) => d.toLocaleDateString(undefined, { weekday: 'short' })));
  const code = (e: Episode) => `S${String(e.season_number).padStart(2, '0')}E${String(e.episode_number).padStart(2, '0')}`;
  const time = (iso: string) => new Date(iso).toLocaleTimeString(undefined, { hour: '2-digit', minute: '2-digit' });
</script>

<nav class="crumbs small" aria-label="Breadcrumbs">
  <a href={`/sonarr/${id}`}>Sonarr library</a><span class="sep muted" aria-hidden="true">›</span><span aria-current="page">Calendar</span>
</nav>
<div class="page-head">
  <h1>Sonarr calendar{#if name} <span class="muted">· {name}</span>{/if}</h1>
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
  {#if episodes === null && !error}<span class="muted small">Loading…</span>{/if}
</h2>
{#if error}<p class="error">{error}</p>{/if}

<div class="grid" role="list">
  {#each weekdays as w (w)}<div class="weekday muted small" aria-hidden="true">{w}</div>{/each}
  {#each days as d (d.getTime())}
    {@const list = byDay.get(d.toDateString()) ?? []}
    <div class="day" role="listitem" class:out={d.getMonth() !== month.getMonth()} class:today={d.toDateString() === today} class:empty={!list.length}>
      <div class="date small">
        <span class="wd">{d.toLocaleDateString(undefined, { weekday: 'short' })}</span>
        {d.getDate()}
      </div>
      {#each list as e (e.id)}
        {@const [state, tone] = episodeState(e)}
        <a class="ep {tone}" href={`/sonarr/${id}/${e.series_id}/${e.season_number}`}
          use:tip={`${e.series_title ?? 'Unknown show'} ${code(e)}${e.title ? ` · ${e.title}` : ''} · ${state}`}>
          <span class="show">{e.series_title ?? 'Unknown show'}</span>
          <span class="meta muted">{code(e)} · {time(e.air_date_utc!)}</span>
        </a>
      {/each}
    </div>
  {/each}
</div>
{#if episodes && !byDay.size}<p class="muted">Nothing airs this month.</p>{/if}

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
  .ep:hover { background: var(--hover); }
  .ep.good { border-left-color: var(--good); }
  .ep.bad { border-left-color: var(--error); }
  .ep.muted .show { color: var(--muted); }
  .show, .meta { overflow: hidden; text-overflow: ellipsis; }
  .meta { font-size: 0.72rem; }
  @media (max-width: 760px) {
    /* an agenda: only the days that have something, each with its weekday */
    .grid { display: block; background: none; border: none; }
    .weekday, .day.empty, .day.out { display: none; }
    .day { min-height: 0; margin-bottom: 0.5rem; border: 1px solid var(--border); border-radius: var(--radius-sm); }
    .wd { display: inline; }
    .ep { flex-direction: row; justify-content: space-between; gap: 0.75rem; font-size: 0.85rem; padding: 0.3rem 0.5rem; }
    .meta { font-size: inherit; flex: none; }
  }
</style>
