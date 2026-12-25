// MEDIA-76: the next episodes of a show stay on this device: watched ones make room for those after them. It asks the server for a small copy
// (MEDIA-74) and saves it here (MEDIA-75), while the app is open.
import { api, ApiError, get, message } from './api';
import { canSave, who } from './offline.svelte';
import { askPhoneVideo, loadPhoneVideos, phoneVideos } from './phoneVideos.svelte';
import { onMobile } from './quality.svelte';
import { isWhole, removeVideo, savedVideos, saveVideos, videos, type SavedVideo } from './savedVideos.svelte';
import { session } from './session.svelte';
import { loadContinue, loadProgress } from './watch';

/** asked: the copies on the server this asked for; not: files taken off by hand, which stay away; waiting: how many are still being made. */
export interface KeptShow { instance: string; series: string; title: string; count: number; height: number; asked: number[]; not: number[]; waiting: number; problem: string }
interface Episode { id: number; season_number: number; episode_number: number; has_file: boolean; episode_file_id: number }

const key = 'rnh-offline-shows'; // about this device, so not named rn-huntarr.*
type Shows = Record<string, KeptShow[]>;
const read = (): Shows => { try { return JSON.parse(localStorage.getItem(key) ?? '{}') ?? {}; } catch { return {}; } };
export const ahead = $state<{ shows: Shows; busy: boolean }>({ shows: read(), busy: false });
export const keptShows = () => ahead.shows[who()] ?? [];
const same = (instance: string, series: string) => (s: KeptShow) => s.instance === instance && s.series === series;
export const keptShow = (instance: string, series: string) => keptShows().find(same(instance, series));
export const counts = [1, 2, 3, 5, 10];

function change(user: string, run: (list: KeptShow[]) => KeptShow[]) {
  const all = read(); // another tab may have changed it
  all[user] = run(all[user] ?? []);
  if (!all[user].length) delete all[user];
  localStorage.setItem(key, JSON.stringify(all));
  ahead.shows = all;
}

/** The files to have here: from the episode to go on with, the first so many that weren't watched. Specials apart. */
export function nextFiles(episodes: Episode[], watched: (id: number) => boolean, up: number | null, count: number): number[] {
  const list = episodes.filter((e) => e.has_file && e.season_number > 0).sort((a, b) => a.season_number - b.season_number || a.episode_number - b.episode_number);
  const from = Math.max(0, list.findIndex((e) => e.id === up));
  return [...new Set(list.slice(from).filter((e) => !watched(e.id)).map((e) => e.episode_file_id))].slice(0, count);
}

const fileOf = (v: Pick<SavedVideo, 'file'>) => Number(/\/videofiles\/(\d+)\//.exec(v.file)?.[1] ?? 0);
const nameOf = (s: Pick<KeptShow, 'instance' | 'series'>) => `${s.instance}/${s.series}`;

async function keepOne(user: string, show: KeptShow) {
  const set = (to: Partial<KeptShow>) => change(user, (l) => l.map((s) => (same(show.instance, show.series)(s) ? { ...s, ...to } : s)));
  const [episodes, progress, next] = await Promise.all([get<Episode[]>(`/api/instances/${show.instance}/series/${show.series}/episodes`), loadProgress(show.instance, show.series), loadContinue(show.instance, show.series)]);
  const files = nextFiles(episodes, (id) => !!progress[id]?.watched, next?.item_id ?? null, show.count).filter((f) => !show.not.includes(f));
  const here = () => savedVideos().filter((v) => v.instance === show.instance);
  for (const v of here()) if (v.kept === nameOf(show) && !files.includes(fileOf(v)) && v.id !== videos.playing) await removeVideo(v.id);

  await loadPhoneVideos();
  let [asked, waiting, problem] = [show.asked, 0, ''];
  for (const file of files) {
    if (here().some((v) => fileOf(v) === file && isWhole(v))) continue;
    const items = episodes.filter((e) => e.episode_file_id === file).map((e) => e.id);
    let copy = phoneVideos.list?.find((v) => v.instance_id === show.instance && items.includes(v.item_id) && v.height === show.height);
    if (copy?.state === 'failed') { // it wouldn't go better every few minutes
      problem = copy.error ?? 'An episode could not be made smaller.';
      continue;
    }
    if (!copy) {
      copy = await askPhoneVideo(show.instance, file, show.height, nameOf(show), true);
      set({ asked: (asked = [...asked, copy.id]) });
    }
    if (copy.state !== 'ready') waiting++;
    else {
      await saveVideos([copy], nameOf(show));
      if (videos.error) throw new Error(videos.error);
    }
  }
  // the copies on the server have done their work
  for (const id of asked) if (savedVideos().some((v) => v.id === id && isWhole(v))) {
    await api('DELETE', `/api/phone-videos/${id}`).catch(() => {});
    asked = asked.filter((a) => a !== id);
  }
  set({ asked, waiting, problem });
}

let checked = 0;
let again: ReturnType<typeof setTimeout> | undefined;
/** When the app opens or is back, at most every 10 minutes, and after an episode was watched here (`now`). Not by itself on mobile data. */
export async function catchUpShows(now = false) {
  if (!canSave || session.screenTime || !keptShows().length || ahead.busy || (!now && (onMobile() || Date.now() - checked < 600_000))) return;
  const user = who();
  const run = async () => {
    [ahead.busy, checked] = [true, Date.now()];
    clearTimeout(again);
    try {
      for (const show of keptShows()) {
        try {
          await keepOne(user, show);
        } catch (e) {
          if (e instanceof ApiError && (e.status === 0 || e.status === 401)) return; // RnHuntarr is away: later
          if (e instanceof ApiError && e.status === 404) change(user, (l) => l.filter((s) => !same(show.instance, show.series)(s))); // the show is gone; what is here stays
          else change(user, (l) => l.map((s) => (same(show.instance, show.series)(s) ? { ...s, problem: message(e) } : s)));
        }
        if (who() !== user) return;
      }
    } finally {
      ahead.busy = false;
    }
    if (keptShows().some((s) => s.waiting)) again = setTimeout(() => { checked = 0; void catchUpShows(); }, 60_000);
  };
  await (navigator.locks ? navigator.locks.request('rnh-ahead', { ifAvailable: true }, (lock) => (lock ? run() : undefined)) : run()); // one tab
}

export function keepShow(instance: string, series: string, title: string, count: number, height: number) {
  change(who(), (l) => [...l.filter((s) => !same(instance, series)(s)), { instance, series, title, count, height, asked: l.find(same(instance, series))?.asked ?? [], not: [], waiting: 0, problem: '' }]);
  void catchUpShows(true);
}
/** The show and what it brought. */
export async function dropShow(show: KeptShow) {
  change(who(), (l) => l.filter((s) => !same(show.instance, show.series)(s)));
  for (const v of savedVideos()) if (v.kept === nameOf(show)) await removeVideo(v.id);
  for (const id of show.asked) await api('DELETE', `/api/phone-videos/${id}`).catch(() => {});
}
/** One was taken off by hand: it doesn't come back. */
export const leaveOut = (v: SavedVideo) => change(who(), (l) => l.map((s) => (v.kept === nameOf(s) ? { ...s, not: [...s.not, fileOf(v)] } : s)));
