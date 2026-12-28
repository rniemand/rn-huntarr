<script lang="ts">
  import { get, message } from '../../lib/api';
  import { formatCount } from '../../lib/count';
  import * as icons from '../../lib/icons';
  import { keepSongs } from '../../lib/keepSongs';
  import { monthName } from '../../lib/months';
  import { playNow } from '../../lib/player.svelte';
  import { toItem, type SavedTrack } from '../../lib/savedTracks';
  import { toast } from '../../lib/toast.svelte';
  import { urlParam } from '../../lib/url';
  import IconButton from '../../components/IconButton.svelte';
  import LoadError from '../../components/LoadError.svelte';
  import MediaHeader from '../../components/media/MediaHeader.svelte';

  // PLAY-53: which songs this account played on which day, the last day first.
  interface Day { day: string; plays: number; songs: { song: SavedTrack; plays: number }[] }
  interface Days { days: Day[]; more: boolean; months: string[]; errors: string[] }
  let data = $state.raw<Days | null>(null);
  let error = $state('');
  let month = $state(urlParam('month') ?? ''); // shown from its last day on
  let busy = $state('');
  let asked = 0;
  /** The first of the month after it. */
  const after = (m: string) => {
    const [y, n] = m.split('-').map(Number);
    return n === 12 ? `${y + 1}-01-01` : `${y}-${String(n + 1).padStart(2, '0')}-01`;
  };
  async function load(more = false) {
    const mine = ++asked;
    busy = 'load';
    try {
      const before = more ? data!.days.at(-1)!.day : month && after(month);
      const read = await get<Days>(`/api/media/listening/days${before ? `?before=${before}` : ''}`);
      if (mine === asked) [data, error] = [more ? { ...read, days: [...data!.days, ...read.days] } : read, ''];
    } catch (e) {
      if (mine !== asked) return;
      if (data) toast(message(e), false);
      else error = message(e);
    } finally {
      if (mine === asked) busy = '';
    }
  }
  void load();

  const named = (d: Day) => new Date(`${d.day}T00:00`).toLocaleDateString(undefined, { weekday: 'long', day: 'numeric', month: 'long', year: 'numeric' });
  const here = (d: Day) => d.songs.map((s) => s.song).filter((s) => s.track_file_id > 0);
  const play = (d: Day, from?: SavedTrack) => playNow(here(d).map(toItem), from ? here(d).indexOf(from) : 0);
  async function keep(d: Day) {
    busy = d.day;
    try {
      await keepSongs(`Played on ${new Date(`${d.day}T00:00`).toLocaleDateString(undefined, { day: 'numeric', month: 'long', year: 'numeric' })}`, here(d));
    } catch (e) {
      toast(message(e), false);
    } finally {
      busy = '';
    }
  }
  const plays = (n: number) => `${formatCount(n)} ${n === 1 ? 'play' : 'plays'}`;
</script>

<MediaHeader>
  <div class="page-head"><h1>What you played</h1>
    <div class="tools"><a href="/media/listening">Your listening</a>
    {#if data && data.months.length > 1}
      <select aria-label="Month" bind:value={month} onchange={() => load()}><option value="">Latest</option>{#each data.months as m (m)}<option value={m}>{monthName(m)}</option>{/each}
        {#if month && !data.months.includes(month)}<option value={month}>{monthName(month)}</option>{/if}</select>
    {/if}</div>
  </div>
  {#if error}
    <LoadError text={error} retry={() => load()} />
  {:else if !data}
    <div class="skeleton" role="status" aria-label="Loading"></div>
  {:else if !data.days.length}
    <p class="muted">{month && data.months.length ? 'Nothing played by then.' : 'Nothing played yet. Once you play music here, this shows what, day by day.'}</p>
  {:else}
    {#each data.errors as e (e)}<p class="muted" role="status">{e}</p>{/each}
    {#each data.days as d (d.day)}
      <section class="card">
        <div class="top"><h2>{named(d)} <span class="muted small">{plays(d.plays)}</span></h2>
          {#if here(d).length}<div class="acts"><IconButton labelled icon={icons.play} text="Play" label={`Play what you played on ${named(d)}`} onclick={() => play(d)} />
            <IconButton labelled icon={icons.playlistAdd} text="Save as playlist" busy={busy === d.day} disabled={!!busy} label={`Make a playlist of what you played on ${named(d)}`} onclick={() => keep(d)} /></div>{/if}</div>
        {#if d.songs.length}
          <ol>
            {#each d.songs as { song: s, plays: n } (`${s.instance_id}/${s.track_id}`)}
              <li>
                <IconButton plain icon={icons.play} label={`Play ${s.title}`} disabled={!s.track_file_id} onclick={() => play(d, s)} />
                <span class="what"><strong>{s.title}</strong><span class="muted small"><a href={`/media/music/${s.instance_id}/${s.artist_id}`}>{s.artist}</a> · <a href={`/media/music/${s.instance_id}/${s.artist_id}/${s.album_id}`}>{s.album}</a>{s.track_file_id ? '' : ' · not here now'}</span></span>
                {#if n > 1}<span class="muted small count">{plays(n)}</span>{/if}
              </li>
            {/each}
          </ol>
        {:else}<p class="muted small">These songs are gone, or RnHuntarr hasn't read their details yet.</p>{/if}
      </section>
    {/each}
    {#if data.more}<p><button type="button" disabled={!!busy} onclick={() => load(true)}>{busy === 'load' ? 'Loading…' : 'Earlier days'}</button></p>{/if}
    <p class="muted small">Within a day, what you played most comes first. What you played before RnHuntarr kept the days is on the day you last played it.</p>
  {/if}
</MediaHeader>

<style>
  section { margin-top: 1rem; max-width: 60rem; }
  h2 { margin: 0; font-size: 1rem; }
  h2 span { font-weight: 400; margin-left: 0.4rem; }
  .top { display: flex; flex-wrap: wrap; align-items: center; justify-content: space-between; gap: 0.5rem; margin-bottom: 0.5rem; }
  .acts { display: flex; flex-wrap: wrap; gap: 0.5rem; }
  .page-head select { width: auto; }
  ol { list-style: none; margin: 0; padding: 0; }
  li { display: flex; align-items: center; gap: 0.5rem; padding: 0.25rem 0; }
  .what { flex: 1; display: grid; min-width: 0; overflow-wrap: anywhere; }
  .count { white-space: nowrap; }
</style>
