import { ApiError, message, post } from './api';
import type { AudioTrack } from './tracks';

// SUBS-01, WATCH-25: the languages to look for, and the one last used.
export const languageKey = 'rn-huntarr.subtitles.language';
const codes = ['ar', 'bg', 'cs', 'da', 'de', 'el', 'en', 'es', 'et', 'fi', 'fr', 'he', 'hi', 'hr', 'hu', 'id', 'it', 'ja', 'ko', 'lt', 'lv', 'nl', 'no', 'pl', 'pt',
  'ro', 'ru', 'sk', 'sl', 'sr', 'sv', 'th', 'tr', 'uk', 'vi', 'zh'];
const display = new Intl.DisplayNames(['en'], { type: 'language', fallback: 'code' });
export const languageName = (code: string) => {
  try {
    return display.of(code) ?? code;
  } catch {
    return code; // an *arr's own words
  }
};
export const languages = codes.map((c) => [c, languageName(c)]).sort((a, b) => a[1].localeCompare(b[1]));
export function savedLanguage() {
  const saved = localStorage.getItem(languageKey) ?? 'en';
  return codes.includes(saved) ? saved : 'en';
}

export interface Fetched { name: string; source: string; match: Outcome['match']; plex: Outcome['plex'] }
export const fetchSubtitle = (instance: string, file: number, language: string) => post<Fetched>(`/api/instances/${instance}/videofiles/${file}/subtitles?language=${language}`);
/** SUBS-23: a file from this device. */
export const sendSubtitle = (instance: string, file: number, language: string, srt: File) =>
  post<{ name: string; plex: Outcome['plex'] }>(`/api/instances/${instance}/videofiles/${file}/subtitles/file?language=${language}`, srt);

// SUBS-01/02: fetching missing subtitles, one file at a time. Kept here, not in the tab, so it goes on while other pages are open.
export interface MissingFile {
  file_id: number; media_id: number; title: string; year: number; season: number; episodes: number[]; episode_title: string | null;
  name: string; size: number; audio: string[]; embedded: string[] | null; local: string[]; remove: string[] | null;
  tracks: AudioTrack[] | null; // SUBS-16
  original: string | null; // SUBS-18
}
export interface MissingReport { checked: number; unseen: number; unseen_help: string | null; open_subtitles: boolean; files: MissingFile[]; keep: string[] | null; keep_days: number }
export interface Outcome { file: MissingFile; saved?: string; source?: string; match?: 'title' | 'release' | 'exact'; error?: string;
  /** SUBS-06: Plex was told; false: it couldn't be; null: not connected, or it doesn't have the video. */
  plex?: boolean | null }

export const job = $state({ instance: '', language: '', running: false, cancelled: false, total: 0, stopped: '', outcomes: [] as Outcome[] });

export const plexNote = (plex?: boolean | null) => (plex ? ' Plex is adding it too.' : plex === false ? " Plex couldn't be told: refresh its metadata there." : '');

/** "Show S01E02-E03", or "Film (2020)". */
export function label(f: Pick<MissingFile, 'title' | 'year' | 'season' | 'episodes'>) {
  const two = (n: number) => String(n).padStart(2, '0');
  return f.episodes.length ? `${f.title} S${two(f.season)}${f.episodes.map((e) => `E${two(e)}`).join('-')}` : f.year ? `${f.title} (${f.year})` : f.title;
}

export async function fetchSubtitles(instance: string, language: string, files: MissingFile[]) {
  if (job.running) return;
  Object.assign(job, { instance, language, running: true, cancelled: false, total: files.length, stopped: '', outcomes: [] });
  try {
    for (const file of files) {
      if (job.cancelled) break;
      try {
        const r = await fetchSubtitle(instance, file.file_id, language);
        job.outcomes.push({ file, saved: r.name, source: r.source, match: r.match, plex: r.plex });
      } catch (e) {
        job.outcomes.push({ file, error: message(e) });
        // the next one would fail the same way: no account, the day's downloads used up, RnHuntarr gone
        if (e instanceof ApiError && (e.data.stop === true || e.status === 0 || e.status === 401)) {
          job.stopped = message(e);
          break;
        }
      }
    }
  } finally {
    job.running = false;
  }
}
