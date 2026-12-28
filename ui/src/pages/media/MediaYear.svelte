<script lang="ts">
  import { untrack } from 'svelte';
  import { get, message } from '../../lib/api';
  import { session } from '../../lib/session.svelte';
  import { toast } from '../../lib/toast.svelte';
  import { saved } from '../../lib/watch';
  import { count, draw, facts, time, yearOf, type Heard, type Watched } from '../../lib/year';
  import LoadError from '../../components/LoadError.svelte';
  import MediaHeader from '../../components/media/MediaHeader.svelte';

  // MEDIA-95: an account's year: Your viewing (MEDIA-41) and Your listening (PLAY-39) together, with a picture to share.
  let year = $state(Number(new URLSearchParams(location.search).get('year')) || yearOf(new Date()));
  let data = $state.raw<{ year: number; watched: Watched | null; heard: Heard | null } | null>(null);
  let error = $state('');
  let making = $state(false);
  async function load(of: number) {
    year = of;
    await saved();
    const [w, h] = await Promise.allSettled([get<Watched>(`/api/media/viewing?year=${of}`), get<Heard>(`/api/media/listening?year=${of}`)]);
    if (year !== of) return;
    if (w.status === 'rejected' && h.status === 'rejected') return void (data ? toast(message(w.reason), false) : (error = message(w.reason)));
    [data, error] = [{ year: of, watched: w.status === 'fulfilled' ? w.value : null, heard: h.status === 'fulfilled' ? h.value : null }, ''];
  }
  void load(untrack(() => year));
  const years = $derived([...new Set([year, ...(data?.watched?.years ?? []), ...(data?.heard?.years ?? [])])].sort((a, b) => b - a));
  const told = $derived(data ? facts(data.watched, data.heard) : []);
  const best = $derived(data?.watched?.titles[0]);
  const singer = $derived(data?.heard?.artists[0]);
  const song = $derived(data?.heard?.top[0]);
  const genres = $derived([data?.watched?.genres[0]?.name, data?.heard?.genres[0]?.name].filter(Boolean));

  async function share() {
    making = true;
    try {
      const file = new File([await draw(session.username ?? '', data!.year, data!.watched, data!.heard)], `my-${data!.year}.png`, { type: 'image/png' });
      if (navigator.canShare?.({ files: [file] })) return await navigator.share({ files: [file] });
      const a = Object.assign(document.createElement('a'), { href: URL.createObjectURL(file), download: file.name });
      a.click();
      setTimeout(() => URL.revokeObjectURL(a.href), 60_000);
      toast('Saved the picture on this device.');
    } catch (e) {
      if (!(e instanceof DOMException && e.name === 'AbortError')) toast(message(e), false); // else closed without choosing
    } finally {
      making = false;
    }
  }
</script>

<MediaHeader>
  <div class="page-head"><h1>Your {year}</h1>
    <div class="tools">
      {#if years.length > 1}<select aria-label="Year" value={year} onchange={(e) => load(Number(e.currentTarget.value))}>{#each years as y (y)}<option value={y}>{y}</option>{/each}</select>{/if}
      {#if told.length}<button type="button" class="primary" disabled={making} onclick={share}>{making ? 'Making it…' : 'Share as a picture'}</button>{/if}
    </div>
  </div>
  {#if error}
    <LoadError text={error} retry={() => load(year)} />
  {:else if !data}
    <div class="skeleton" role="status" aria-label="Loading"></div>
  {:else if !told.length}
    <p class="muted">Nothing watched or played in {data.year}.</p>
  {:else}
    <dl>{#each told as [name, value] (name)}<div class="card"><dt>{name}</dt><dd>{value}</dd></div>{/each}</dl>
    <div class="best">
      {#if best}<a class="card" href={`/media/${best.kind}/${best.instance_id}/${best.id}`}>{#if best.poster}<img src={best.poster} alt="" />{/if}<span><span class="muted small">Most watched</span><strong>{best.title}</strong><span class="muted small">{time(best.seconds)}</span></span></a>{/if}
      {#if singer}<a class="card" href={`/media/music/${singer.instance_id}/${singer.artist_id}`}>{#if singer.cover}<img src={singer.cover} alt="" />{/if}<span><span class="muted small">Most heard</span><strong>{singer.title}</strong><span class="muted small">{count(singer.plays, 'play')}</span></span></a>{/if}
      {#if song}<a class="card" href={`/media/music/${song.instance_id}/${song.artist_id}/${song.album_id}`}>{#if song.cover}<img src={song.cover} alt="" />{/if}<span><span class="muted small">Song of the year</span><strong>{song.title}</strong><span class="muted small">{[song.artist, count(song.plays, 'play')].filter(Boolean).join(' · ')}</span></span></a>{/if}
    </div>
    {#if genres.length}<p>Mostly {genres.join(' to watch, ')}{genres.length > 1 ? ' to hear' : ''}.</p>{/if}
    <div class="lists">
      {#if data.watched && data.watched.titles.length > 1}<section class="card"><h2>Most watched</h2><ol>{#each data.watched.titles.slice(0, 5) as t (`${t.instance_id}/${t.id}`)}<li><a href={`/media/${t.kind}/${t.instance_id}/${t.id}`}>{t.title}</a></li>{/each}</ol></section>{/if}
      {#if data.heard && data.heard.artists.length > 1}<section class="card"><h2>Most heard</h2><ol>{#each data.heard.artists.slice(0, 5) as a (`${a.instance_id}/${a.artist_id}`)}<li><a href={`/media/music/${a.instance_id}/${a.artist_id}`}>{a.title}</a></li>{/each}</ol></section>{/if}
    </div>
    <p class="muted small">All the numbers: <a href="/media/viewing">Your viewing</a> and <a href="/media/listening">Your listening</a>.</p>
  {/if}
</MediaHeader>

<style>
  dl { display: grid; grid-template-columns: repeat(auto-fit, minmax(min(11rem, 100%), 1fr)); gap: 0.75rem; margin: 0 0 1rem; }
  dl .card { margin: 0; }
  dt { color: var(--muted); font-size: 0.9rem; }
  dd { margin: 0; font-size: 1.6rem; font-weight: 700; overflow-wrap: anywhere; }
  .best, .lists { display: grid; grid-template-columns: repeat(auto-fit, minmax(min(17rem, 100%), 1fr)); gap: 0.75rem; margin-bottom: 1rem; }
  .best .card { display: flex; align-items: center; gap: 1rem; margin: 0; color: inherit; text-decoration: none; }
  .best .card > span { display: grid; min-width: 0; overflow-wrap: anywhere; }
  .best strong { font-size: 1.15rem; }
  img { flex: none; width: 5rem; max-height: 7.5rem; object-fit: cover; border-radius: var(--radius-sm); }
  .lists .card { margin: 0; }
  h2 { margin: 0 0 0.5rem; font-size: 1rem; }
  ol { margin: 0; padding-left: 1.5rem; }
  li { padding: 0.2rem 0; overflow-wrap: anywhere; }
</style>
