// HOME-13: a stuck download's files, and what each is taken for.
export interface Episode { id: number; season_number: number; episode_number: number; title: string | null }
export interface ImportItem { id: number; title: string; year: number }
export interface ImportFile {
  path: string; name: string; size: number; item: ImportItem | null; episodes: Episode[]; album: ImportItem | null; album_release_id: number;
  tracks: { id: number; number: string | null; title: string | null }[]; quality_id: number; quality: string | null; languages: string[]; reasons: string[];
}
export type App = 'sonarr' | 'radarr' | 'lidarr';

/** What still has to be said about a file before it can be imported; '' when nothing. */
export function lacks(app: App, f: ImportFile): string {
  if (!f.item) return app === 'sonarr' ? 'a show' : app === 'radarr' ? 'a movie' : 'an album';
  if (app === 'sonarr') return f.episodes.length ? '' : 'its episodes';
  if (app === 'lidarr') return !f.album || !f.album_release_id ? 'an album' : f.tracks.length ? '' : 'a track Lidarr recognises';
  return '';
}

const two = (n: number) => String(n).padStart(2, '0');
/** "S01E02-E03" */
export const code = (e: Episode[]) => (e.length ? `S${two(e[0].season_number)}${e.map((x) => `E${two(x.episode_number)}`).join('-')}` : '');

/** "Show S01E02 · Title", "Movie (2020)", "Artist · Album · 3 Song"; '' when it isn't known. */
export function describe(app: App, f: ImportFile): string {
  if (!f.item) return '';
  if (app === 'radarr') return f.item.year ? `${f.item.title} (${f.item.year})` : f.item.title;
  if (app === 'sonarr') return [[f.item.title, code(f.episodes)].filter(Boolean).join(' '), ...(f.episodes.length === 1 && f.episodes[0].title ? [f.episodes[0].title] : [])].join(' · ');
  return [f.item.title, f.album?.title, f.tracks.map((t) => [t.number, t.title].filter(Boolean).join(' ')).join(', ')].filter(Boolean).join(' · ');
}

/** The files ticked to begin with: those the app has nothing against, or the only one there is. */
export const startTicked = (app: App, files: ImportFile[]) =>
  files.filter((f) => files.length === 1 || (!f.reasons.length && !lacks(app, f))).map((f) => f.path);

/** Ticks or unticks an episode: a file holds episodes of one season only. */
export function toggleEpisode(picked: Episode[], e: Episode): Episode[] {
  if (picked.some((p) => p.id === e.id)) return picked.filter((p) => p.id !== e.id);
  return [...picked.filter((p) => p.season_number === e.season_number), e].sort((a, b) => a.episode_number - b.episode_number);
}

/** What the server is sent for a file. */
export const choice = (f: ImportFile) => ({
  path: f.path, item_id: f.item?.id ?? null, episode_ids: f.episodes.map((e) => e.id), album_id: f.album?.id ?? null,
  album_release_id: f.album_release_id || null, track_ids: f.tracks.map((t) => t.id), quality_id: f.quality_id || null,
});
