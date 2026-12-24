<script lang="ts">
  import { get, message } from '../../lib/api';
  import { lasts, type Unreachable } from '../../lib/media';
  import { toast } from '../../lib/toast.svelte';
  import { saved } from '../../lib/watch';
  import Count from '../../components/Count.svelte';
  import LoadError from '../../components/LoadError.svelte';
  import MediaHeader from '../../components/media/MediaHeader.svelte';
  import MediaUnreachable from '../../components/media/MediaUnreachable.svelte';

  // MEDIA-41: how much this account watched in a year, and what.
  interface Title { kind: 'movie' | 'show'; instance_id: string; id: number; title: string; poster: string | null; seconds: number; episodes: number }
  interface Viewing { year: number; years: number[]; seconds: number; movies: number; episodes: number; months: number[]; titles: Title[]; genres: { name: string; seconds: number }[]; unreachable: Unreachable[] }
  let data = $state.raw<Viewing | null>(null);
  let error = $state('');
  let asked = 0;
  async function load(year?: number) {
    const mine = ++asked; // a slow answer for another year doesn't overwrite a newer one
    try {
      await saved();
      const read = await get<Viewing>(`/api/media/viewing${year ? `?year=${year}` : ''}`);
      if (mine === asked) [data, error] = [read, ''];
    } catch (e) {
      if (mine !== asked) return;
      if (data) toast(message(e), false);
      else error = message(e);
    }
  }
  load();

  const time = (seconds: number) => lasts(Math.round(seconds / 60)) ?? (seconds > 0 ? 'under a minute' : 'nothing');
  const hours = (seconds: number) => (seconds > 0 && seconds < 1800 ? '<1' : String(Math.round(seconds / 3600)));
  const most = $derived(Math.max(1, ...(data?.months ?? [])));
  const name = (month: number, style: 'short' | 'long') => new Date(2000, month, 1).toLocaleDateString(undefined, { month: style });
  const share = (seconds: number, of: number) => `${(seconds / Math.max(1, of)) * 100}%`;
</script>

<MediaHeader>
  <div class="page-head"><h1>Your viewing</h1>
    {#if data && data.years.length > 1}
      <select aria-label="Year" value={data.year} onchange={(e) => load(Number(e.currentTarget.value))}>{#each data.years as y (y)}<option value={y}>{y}</option>{/each}</select>
    {/if}
  </div>
  <MediaUnreachable list={data?.unreachable} />
  {#if error}
    <LoadError text={error} retry={() => load()} />
  {:else if !data}
    <div class="skeleton" role="status" aria-label="Loading"></div>
  {:else if !data.years.length}
    <p class="muted">Nothing watched yet. Once you play a movie or an episode, this shows how much you watched, and what.</p>
  {:else}
    <dl class="summary" aria-label={`${data.year} in numbers`}>
      <div><dt>Watched in {data.year}</dt><dd>{time(data.seconds)}</dd></div>
      <div><dt>Movies</dt><dd><Count n={data.movies} /></dd></div>
      <div><dt>Episodes</dt><dd><Count n={data.episodes} /></dd></div>
    </dl>
    <section class="card">
      <h2>Hours by month</h2>
      <ol class="months">
        {#each data.months as seconds, m (m)}
          <li title={`${name(m, 'long')}: ${time(seconds)}`}>
            <span class="room" aria-hidden="true"><span class="column" style:height={share(seconds, most)}></span></span>
            <span class="muted">{name(m, 'short')}</span><strong>{hours(seconds)}</strong>
          </li>
        {/each}
      </ol>
    </section>
    <div class="lists">
      {#if data.titles.length}
        <section class="card">
          <h2>Most watched</h2>
          <ol>
            {#each data.titles as t (`${t.instance_id}/${t.id}`)}
              <li><a href={`/media/${t.kind}/${t.instance_id}/${t.id}`}>
                {#if t.poster}<img src={t.poster} alt="" loading="lazy" />{:else}<span class="blank"></span>{/if}
                <span class="what"><strong>{t.title}</strong><span class="muted small">{time(t.seconds)}{#if t.episodes}{' '}· <Count n={t.episodes} /> {t.episodes === 1 ? 'episode' : 'episodes'}{/if}</span></span>
              </a></li>
            {/each}
          </ol>
        </section>
      {/if}
      {#if data.genres.length}
        <section class="card">
          <h2>Genres</h2>
          <ol>
            {#each data.genres as g (g.name)}
              <li class="genre"><span>{g.name}</span><span class="muted small">{time(g.seconds)}</span>
                <span class="line" aria-hidden="true"><span style:width={share(g.seconds, data.genres[0].seconds)}></span></span></li>
            {/each}
          </ol>
          <p class="muted small">A title counts for each of its genres.</p>
        </section>
      {/if}
    </div>
    <p class="muted small">Time spent playing here. What you watched in Plex, or before RnHuntarr kept the time, counts with its full length on the day you last watched it. Marking something as watched adds nothing.</p>
  {/if}
</MediaHeader>

<style>
  section { margin-top: 1rem; }
  h2 { margin: 0 0 0.75rem; font-size: 1rem; }
  .page-head select { width: auto; }
  ol { list-style: none; margin: 0; padding: 0; }
  .months { display: grid; grid-template-columns: repeat(12, minmax(0, 1fr)); gap: 0.25rem; max-width: 50rem; }
  .months li { display: grid; justify-items: center; gap: 0.1rem; font-size: 0.75rem; font-variant-numeric: tabular-nums; }
  .room { display: flex; align-items: flex-end; justify-content: center; width: 100%; height: 8rem; border-bottom: 1px solid var(--border); }
  .column { width: min(1.5rem, 80%); border-radius: 4px 4px 0 0; background: var(--accent); }
  .lists { display: grid; grid-template-columns: repeat(auto-fit, minmax(min(20rem, 100%), 1fr)); gap: 0 1rem; align-items: start; }
  .lists a { display: flex; align-items: center; gap: 0.75rem; padding: 0.35rem 0; color: inherit; text-decoration: none; }
  img, .blank { flex: none; width: 2.25rem; aspect-ratio: 2 / 3; object-fit: cover; border-radius: var(--radius-sm); background: var(--panel-2); }
  .what { display: grid; min-width: 0; overflow-wrap: anywhere; }
  @media not ((hover: none) and (pointer: coarse)) { a:hover strong { color: var(--accent); } }
  .genre { display: flex; flex-wrap: wrap; justify-content: space-between; gap: 0.1rem 0.5rem; padding: 0.35rem 0; }
  .line { flex: 0 0 100%; height: 6px; }
  .line span { display: block; height: 100%; border-radius: 0 4px 4px 0; background: var(--accent); }
  @media (max-width: 480px) { .months li { font-size: 0.65rem; } }
</style>
