// PLAY-47: what a player does with the room's queue, apart from the browser.
export interface RoomSong { key: string; instance_id: string; track_file_id: number; track_id: number; artist_id: number; album_id: number; title: string; artist: string; album: string }
export interface ListenState {
  code: string; version: number; queue_version: number; index: number; paused: boolean; position: number; title: string; artist: string; members: string[];
  songs: RoomSong[] | null; // null: as this player has them
}

/** Two changed the queue at once and the other was first: what this one had added, to put behind the queue there is now. Whatever else it did is dropped. */
export function lateAdditions<T extends { key: string }>(mine: T[], before: string[], now: { key: string }[]): T[] {
  const known = new Set([...before, ...now.map((s) => s.key)]);
  return mine.filter((q) => !known.has(q.key));
}
export const albumCover = (instance: string, album: number) => `/api/instances/${instance}/cover/Albums/${album}/cover.jpg`;
