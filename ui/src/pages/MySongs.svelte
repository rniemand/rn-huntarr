<script lang="ts">
  import { navigate } from '../lib/router.svelte';
  import Tabs from '../components/Tabs.svelte';
  import LikedSongs from './LikedSongs.svelte';
  import DislikedSongs from './DislikedSongs.svelte';
  import SavedQueues from './SavedQueues.svelte';

  // LIKE-04: My Songs: liked songs, disliked songs and playlists (saved queues), a tab each. The tab is the path, so the
  // old /liked and /queues links still land on their tab.
  const tabs = [['/liked', 'Liked Songs'], ['/disliked', 'Disliked Songs'], ['/queues', 'Playlists']] as const;
  let { path }: { path: (typeof tabs)[number][0] } = $props();
  let tab = $derived(path); // follows a link to another tab (the menu, the player); a tab click sets it, then the path
  $effect(() => navigate(tab, true));
</script>

<div class="page-head">
  <h1>My Songs</h1>
</div>

<Tabs {tabs} bind:active={tab} label="My Songs" prefix="songs-" />

<div role="tabpanel" id={`songs-panel-${tab}`} aria-labelledby={`songs-tab-${tab}`}>
  {#if tab === '/liked'}<LikedSongs />{:else if tab === '/disliked'}<DislikedSongs />{:else}<SavedQueues />{/if}
</div>
