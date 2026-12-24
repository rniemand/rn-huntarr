<script lang="ts">
  import { get, getSearch, message } from '../../lib/api';
  import * as icons from '../../lib/icons';
  import { entry, playNow } from '../../lib/player.svelte';
  import { openSongMenu } from '../../lib/songMenu.svelte';
  import { userPath } from '../../lib/userPaths';
  import IconButton from '../IconButton.svelte';
  import PosterTile from '../PosterTile.svelte';

  // MEDIA-39: the albums and songs with the text in their name, from the server's search index: a library has too many to keep here.
  // LIB-107: albums named almost like the text only show when nothing else has it (guess); guessed says there are some.
  let { text, guess, found = $bindable(''), busy = $bindable(false), guessed = $bindable(false) }: { text: string; guess: boolean; found?: string; busy?: boolean; guessed?: boolean } = $props();
  interface Album { instance_id: string; title: string; subtitle: string | null; path: string; image: string | null }
  interface Song { instance_id: string; track_id: number; track_file_id: number; artist_id: number; album_id: number; title: string; artist: string; album: string; image: string | null; has_file: boolean }
  let read = $state.raw<Album[]>([]);
  let close = $state(false);
  const albums = $derived(close && !guess ? [] : read);
  let songs = $state.raw<Song[]>([]);
  let error = $state('');

  $effect(() => {
    const q = encodeURIComponent(text.trim());
    if (text.trim().length < 2) return void ([read, songs, busy] = [[], [], false]);
    let stale = false;
    busy = true;
    const timer = setTimeout(async () => {
      try {
        const [a, s] = await Promise.all([getSearch<Album>(`/api/search?library=lidarr&deep=false&kind=Album&playable=true&q=${q}`), get<{ songs: Song[] }>(`/api/songs?q=${q}`)]);
        if (stale) return;
        [read, close, songs, error] = [a.hits, a.close, s.songs.filter((x) => x.has_file).slice(0, 20), ''];
      } catch (e) {
        if (!stale) error = message(e);
      } finally {
        if (!stale) busy = false;
      }
    }, 250);
    return () => { stale = true; clearTimeout(timer); };
  });
  $effect(() => {
    guessed = close && read.length > 0;
    found = [!close && albums.length && `${albums.length} ${albums.length === 1 ? 'album' : 'albums'}`, songs.length && `${songs.length} ${songs.length === 1 ? 'song' : 'songs'}`].filter(Boolean).join(' · ');
  });
  const albumPage = (s: Song) => `/lidarr/${s.instance_id}/${s.artist_id}/${s.album_id}`;
  const item = (s: Song) => entry({ instanceId: s.instance_id, trackFileId: s.track_file_id, trackId: s.track_id, artistId: s.artist_id, albumId: s.album_id,
    title: s.title, artist: s.artist, album: s.album, albumUrl: albumPage(s), cover: s.image });
</script>

{#if error}<p class="error small" role="alert">{error}</p>{/if}
{#if albums.length}
  <h2>Albums</h2>
  <div class="gallery small-tiles">
    {#each albums as a (a.path)}<PosterTile square href={userPath(a.path)} src={a.image} title={a.title} subtitle={a.subtitle ?? ''} />{/each}
  </div>
{/if}
{#if songs.length}
  <h2>Songs</h2>
  <ul>
    {#each songs as s (`${s.instance_id}/${s.track_id}`)}
      <li>
        <IconButton plain icon={icons.play} label={`Play ${s.title} by ${s.artist}`} onclick={() => playNow([item(s)])} />
        <div class="what"><span class="name">{s.title}</span><a class="muted small" href={userPath(albumPage(s))}>{s.artist} · {s.album}</a></div>
        <IconButton plain icon={icons.more} label={`More for ${s.title}`} onclick={(e) => openSongMenu(e, item(s))} />
      </li>
    {/each}
  </ul>
{/if}

<style>
  ul { list-style: none; margin: 0 0 1.5rem; padding: 0; max-width: 50rem; }
  li { display: flex; align-items: center; gap: 0.5rem; padding: 0.25rem 0; border-bottom: 1px solid var(--border); }
  .what { flex: 1; min-width: 0; display: flex; flex-direction: column; }
  .what > * { overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
</style>
