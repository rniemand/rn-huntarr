<script lang="ts">
  import { message } from '../lib/api';
  import * as icons from '../lib/icons';
  import { ago } from '../lib/cache.svelte';
  import { canSave, catchUp, dropList, keptLists, offline, savedSongs, stopSaving } from '../lib/offline.svelte';
  import { songCount } from '../lib/playlists.svelte';
  import { music, qualities, setMusicQuality, type MusicQuality } from '../lib/quality.svelte';
  import { toast } from '../lib/toast.svelte';
  import IconButton from '../components/IconButton.svelte';
  import SavedList from '../components/SavedList.svelte';

  // PLAY-42: My Songs, On this device. PLAY-44: with the playlists that stay up to date here.
  const failed = (e: unknown) => toast(message(e), false);
  const check = () => catchUp(true).then((n) => toast(n ? `Saved ${songCount(n)} more on this device.` : 'Your playlists are up to date on this device.'), failed);
  const drop = (id: number, name: string) => dropList(id).then(() => toast(`Removed “${name}” from this device.`), failed);
</script>

<h2>On this device</h2>
{#if offline.busy}<p role="status">Saving {offline.busy.done + 1} of {offline.busy.of}… Keep RnHuntarr open. <button type="button" class="link" onclick={stopSaving}>Stop</button></p>{/if}
{#if !canSave}
  <p class="muted">Songs can be saved on a device to play without a connection, but only when RnHuntarr is opened at an https address, and in a browser that can keep them.</p>
{:else if savedSongs().length || keptLists().length}
  {#if keptLists().length}
    <h3>Up to date with</h3>
    <ul>
      {#each keptLists() as l (l.id)}
        <li><a href={l.id ? `/queues/${l.id}` : '/liked'}>{l.name}</a> <span class="muted small">{l.at ? `checked ${ago((Date.now() - Date.parse(l.at)) / 1000)} ago` : 'not all saved yet'}</span>
          <IconButton plain icon={icons.clear} label={`Remove “${l.name}” and the songs it brought from this device`} disabled={!!offline.busy || offline.checking} onclick={() => drop(l.id, l.name)} /></li>
      {/each}
    </ul>
    <p class="muted small">Songs added to or removed from these follow when RnHuntarr opens, not by itself on mobile data. <button type="button" class="link" disabled={!!offline.busy || offline.checking} onclick={check}>{offline.checking ? 'Checking…' : 'Check now'}</button></p>
  {/if}
  {@render size()}
  {#if savedSongs().length}<SavedList />{/if}
{:else}
  <p class="muted">Nothing yet. Press Save on this device on an album or playlist, or in a song's menu. Those songs then play without a connection too: open RnHuntarr as always. A playlist stays up to date here.</p>
  {@render size()}
{/if}

{#snippet size()}<!-- PLAY-43 -->
  <p><label>Songs on this device and in the player <select class="small" value={music.quality} onchange={(e) => setMusicQuality(e.currentTarget.value as MusicQuality)}>{#each qualities() as [q, name] (q)}<option value={q}>{name}</option>{/each}</select></label>
    <span class="muted small">{music.quality === 'original' ? 'The files as they are. Smaller takes about a fifth of the room of a FLAC.' : 'New songs are saved smaller; those here already stay as they are.'}</span></p>
{/snippet}

<style>
  h3 { margin: 0 0 0.25rem; font-size: 1rem; }
  ul { list-style: none; margin: 0 0 0.25rem; padding: 0; }
  li { display: flex; flex-wrap: wrap; align-items: center; gap: 0.5rem; min-height: 2.25rem; }
  select { max-width: 20rem; }
</style>
