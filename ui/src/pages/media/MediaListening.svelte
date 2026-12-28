<script lang="ts">
  import { get, message, post } from '../../lib/api';
  import { formatCount } from '../../lib/count';
  import { lasts } from '../../lib/media';
  import { copyName } from '../../lib/copyName';
  import * as icons from '../../lib/icons';
  import { playNow } from '../../lib/player.svelte';
  import { loadPlaylists, playlists, songCount } from '../../lib/playlists.svelte';
  import { navigate } from '../../lib/router.svelte';
  import { savedOf, toItem, type SavedTrack } from '../../lib/savedTracks';
  import { toast } from '../../lib/toast.svelte';
  import Count from '../../components/Count.svelte';
  import IconButton from '../../components/IconButton.svelte';
  import LoadError from '../../components/LoadError.svelte';
  import GenreShares from '../../components/media/GenreShares.svelte';
  import MediaHeader from '../../components/media/MediaHeader.svelte';
  import Months from '../../components/media/Months.svelte';

  // PLAY-39: how much music this account played in a year, and what.
  interface Heard { instance_id: string; artist_id: number; album_id: number; title: string; artist: string | null; cover: string | null; plays: number; seconds: number }
  interface Listening { year: number; years: number[]; seconds: number; plays: number; songs: number; months: number[]; top: Heard[]; artists: Heard[]; albums: Heard[]; genres: { name: string; seconds: number }[] }
  let data = $state.raw<Listening | null>(null);
  let error = $state('');
  let asked = 0;
  async function load(year?: number) {
    const mine = ++asked; // a slow answer for another year doesn't overwrite a newer one
    try {
      const read = await get<Listening>(`/api/media/listening${year ? `?year=${year}` : ''}`);
      if (mine === asked) [data, error] = [read, ''];
    } catch (e) {
      if (mine !== asked) return;
      if (data) toast(message(e), false);
      else error = message(e);
    }
  }
  load();
  // PLAY-52: the 50 songs played most that year
  let busy = $state('');
  async function songs(what: string, then: (name: string, tracks: SavedTrack[]) => unknown) {
    busy = what;
    try {
      const { name, tracks, errors } = await get<{ name: string; tracks: SavedTrack[]; errors: string[] }>(`/api/media/listening/songs?year=${data!.year}`);
      if (tracks.length) await then(name, tracks);
      else toast(errors[0] ?? 'None of these songs can be played now.', false);
    } catch (e) {
      toast(message(e), false);
    } finally {
      busy = '';
    }
  }
  const play = () => songs('play', (_, tracks) => playNow(tracks.map(toItem)));
  const keep = () => songs('save', async (name, tracks) => {
    await loadPlaylists();
    const taken = (playlists.list ?? []).map((p) => p.name);
    const made = await post<{ id: number; name: string }>('/api/saved-queues', { name: taken.some((t) => t.toLowerCase() === name.toLowerCase()) ? copyName(name, taken) : name, tracks: tracks.map(savedOf) });
    void loadPlaylists();
    toast(`Saved ${songCount(tracks.length)} as “${made.name}”.`, true, { label: 'Open it', run: () => navigate(`/queues/${made.id}`) });
  });
  const time = (seconds: number) => lasts(Math.round(seconds / 60)) ?? (seconds > 0 ? 'under a minute' : 'nothing');
  const lists = $derived(data ? ([['Songs', data.top], ['Artists', data.artists], ['Albums', data.albums]] as const).filter(([, l]) => l.length) : []);
  const page = (h: Heard) => `/media/music/${h.instance_id}/${h.artist_id}${h.album_id ? `/${h.album_id}` : ''}`;
</script>

<MediaHeader>
  <div class="page-head"><h1>Your listening</h1>
    <div class="tools">{#if data?.years.length}<a href={`/media/year?year=${data.year}`}>Your {data.year}</a>{/if}
    {#if data && data.years.length > 1}
      <select aria-label="Year" value={data.year} onchange={(e) => load(Number(e.currentTarget.value))}>{#each data.years as y (y)}<option value={y}>{y}</option>{/each}</select>
    {/if}</div>
  </div>
  {#if error}
    <LoadError text={error} retry={() => load()} />
  {:else if !data}
    <div class="skeleton" role="status" aria-label="Loading"></div>
  {:else if !data.years.length}
    <p class="muted">Nothing played yet. Once you play music here, this shows how much, and what.</p>
  {:else}
    <dl class="summary" aria-label={`${data.year} in numbers`}>
      <div><dt>Played in {data.year}</dt><dd>{data.seconds ? time(data.seconds) : '–'}</dd></div>
      <div><dt>Plays</dt><dd><Count n={data.plays} /></dd></div>
      <div><dt>Songs</dt><dd><Count n={data.songs} /></dd></div>
    </dl>
    {#if data.seconds}<Months months={data.months} />
    {:else}<p class="muted">The hours and names show once RnHuntarr has read the details of your songs, which it does in the background.</p>{/if}
    <div class="lists">
      {#each lists as [name, list] (name)}
        <section class="card">
          <div class="top"><h2>{name}</h2>
            {#if name === 'Songs'}<div class="acts"><IconButton labelled icon={icons.play} text="Play" busy={busy === 'play'} disabled={!!busy} label={`Play the songs you played most in ${data.year}, up to 50`} onclick={play} />
              <IconButton labelled icon={icons.playlistAdd} text="Save as playlist" busy={busy === 'save'} disabled={!!busy} label={`Make a playlist of the songs you played most in ${data.year}, up to 50`} onclick={keep} /></div>{/if}</div>
          <ol>
            {#each list as h, i (i)}
              <li><a href={page(h)}>
                {#if h.cover}<img src={h.cover} alt="" loading="lazy" />{:else}<span class="blank"></span>{/if}
                <span class="what"><strong>{h.title}</strong><span class="muted small">{[h.artist, `${formatCount(h.plays)} ${h.plays === 1 ? 'play' : 'plays'}`, time(h.seconds)].filter(Boolean).join(' · ')}</span></span>
              </a></li>
            {/each}
          </ol>
        </section>
      {/each}
      <GenreShares genres={data.genres} note="A song counts for each of its genres." />
    </div>
    <p class="muted small">Each play counts with the song's full length. What you played before RnHuntarr kept the days counts on the day you last played it.</p>
  {/if}
</MediaHeader>

<style>
  section { margin-top: 1rem; }
  h2 { margin: 0; font-size: 1rem; }
  .top { display: flex; flex-wrap: wrap; align-items: center; justify-content: space-between; gap: 0.5rem; margin-bottom: 0.75rem; }
  .acts { display: flex; flex-wrap: wrap; gap: 0.5rem; }
  .page-head select { width: auto; }
  ol { list-style: none; margin: 0; padding: 0; }
  .lists { display: grid; grid-template-columns: repeat(auto-fit, minmax(min(20rem, 100%), 1fr)); gap: 0 1rem; align-items: start; }
  a { display: flex; align-items: center; gap: 0.75rem; min-height: 44px; padding: 0.35rem 0; color: inherit; text-decoration: none; }
  img, .blank { flex: none; width: 2.5rem; aspect-ratio: 1; object-fit: cover; border-radius: var(--radius-sm); background: var(--panel-2); }
  .what { display: grid; min-width: 0; overflow-wrap: anywhere; }
  @media not ((hover: none) and (pointer: coarse)) { a:hover strong { color: var(--accent); } }
</style>
