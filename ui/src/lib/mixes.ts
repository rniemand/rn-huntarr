// MEDIA-69, 70: what the Music pages make of what this account plays, likes and rates.
import { get } from './api';
import type { MediaArtist } from './media';
import { shufflePlay, toItem, type SavedTrack } from './savedTracks';
import { toast } from './toast.svelte';

export interface MixCard { key: string; name: string; about: string; songs: number; covers: string[] }
export interface ArtistMore { played: SavedTrack[]; similar: MediaArtist[]; missing: MissingAlbum[] }
/** REQ-31: wanted: Lidarr looks for it already. */
export interface MissingAlbum { id: number; title: string; type: string | null; release_date: string | null; cover: string | null; mbid: string; wanted: boolean; asked: boolean }

/** A new pick each time. */
export async function playMix(mix: MixCard) {
  const { tracks, errors } = await get<{ tracks: SavedTrack[]; errors: string[] }>(`/api/media/mixes/${encodeURIComponent(mix.key)}`);
  const playable = tracks.filter((t) => t.track_file_id > 0).map(toItem);
  if (!playable.length) return toast(errors[0] ?? 'None of these songs can be played now.', false);
  await shufflePlay(playable);
}
