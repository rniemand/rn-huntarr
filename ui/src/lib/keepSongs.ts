import { post } from './api';
import { copyName } from './copyName';
import { loadPlaylists, playlists, songCount } from './playlists.svelte';
import { navigate } from './router.svelte';
import { savedOf, type SavedTrack } from './savedTracks';
import { toast } from './toast.svelte';

/** PLAY-52: these songs as a playlist of that name, or one like it when there is one already. */
export async function keepSongs(name: string, tracks: SavedTrack[]) {
  await loadPlaylists();
  const taken = (playlists.list ?? []).map((p) => p.name);
  const made = await post<{ id: number; name: string }>('/api/saved-queues', { name: taken.some((t) => t.toLowerCase() === name.toLowerCase()) ? copyName(name, taken) : name, tracks: tracks.map(savedOf) });
  void loadPlaylists();
  toast(`Saved ${songCount(tracks.length)} as “${made.name}”.`, true, { label: 'Open it', run: () => navigate(`/queues/${made.id}`) });
}
