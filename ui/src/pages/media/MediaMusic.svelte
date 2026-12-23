<script module lang="ts">
  let kept = ''; // while the app is open
</script>

<script lang="ts">
  import { message } from '../../lib/api';
  import * as icons from '../../lib/icons';
  import { plain } from '../../lib/media';
  import { songCount } from '../../lib/playlists.svelte';
  import { artists } from '../../lib/titles.svelte';
  import { byTitle } from '../../lib/titleSort';
  import { toast } from '../../lib/toast.svelte';
  import IconButton from '../../components/IconButton.svelte';
  import LoadError from '../../components/LoadError.svelte';
  import MediaHeader from '../../components/media/MediaHeader.svelte';
  import MediaUnreachable from '../../components/media/MediaUnreachable.svelte';
  import PosterTile from '../../components/PosterTile.svelte';
  import Scrubber from '../../components/Scrubber.svelte';
  import Count from '../../components/Count.svelte';

  // USERS-26: every artist with something downloaded, from all enabled Lidarrs.
  const data = $derived(artists.data);
  let error = $state('');
  const failed = (e: unknown) => (data ? toast(message(e), false) : (error = message(e)));
  $effect(() => {
    artists.read.load().catch(failed);
  });

  let filter = $state(kept);
  $effect(() => void (kept = filter));
  const all = $derived([...(data?.artists ?? [])].sort((a, b) => byTitle(a.name, b.name)));
  const shown = $derived(all.filter((a) => plain(a.name).includes(plain(filter.trim()))));
  let items = $state<HTMLElement>();
</script>

<MediaHeader>
  <div class="page-head">
    <div class="title"><h1>Music</h1>{#if data}<span class="muted" role="status"><Count n={shown.length} /></span>{/if}</div>
    <div class="tools">
      {#if all.length}
        <input type="search" placeholder="Search artists" aria-label="Search artists" bind:value={filter} onkeydown={(e) => { if (e.key === 'Escape') filter = ''; }} />
      {/if}
      <IconButton icon={icons.refresh} label="Reload from Lidarr" busy={artists.read.reloading} onclick={() => artists.read.load(true).catch(failed)} />
    </div>
  </div>
  <MediaUnreachable list={data?.unreachable} />

  {#if error}
    <LoadError text={error} />
  {:else if !data}
    <div class="skeleton" role="status" aria-label="Loading"></div>
  {:else if !all.length}
    {#if !data.unreachable.length}<p class="muted">No music to play yet. Artists show here once Lidarr has downloaded something of theirs.</p>{/if}
  {:else if !shown.length}
    <p class="muted">No artist has “{filter.trim()}” in their name. <button type="button" class="link" onclick={() => (filter = '')}>Show all</button></p>
  {:else}
    <Scrubber names={shown.map((a) => a.name)} {items} label="Jump to artists by letter">
      <div class="gallery small-tiles" bind:this={items}>
        {#each shown as a (`${a.instance_id}/${a.id}`)}
          <PosterTile square href={`/media/music/${a.instance_id}/${a.id}`} src={a.poster} title={a.name} subtitle={[songCount(a.songs), a.instance_name].filter(Boolean).join(' · ')} />
        {/each}
      </div>
    </Scrubber>
  {/if}
</MediaHeader>

<style>
  .title { display: flex; align-items: baseline; gap: 0.5rem; }
  @media (max-width: 480px) { .gallery { grid-template-columns: repeat(2, minmax(0, 1fr)); } }
</style>
