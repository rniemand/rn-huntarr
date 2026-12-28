// MEDIA-95: what a year page tells, and its picture to share.
import { formatCount } from './count';
import { lasts } from './media';

export interface Watched { year: number; years: number[]; seconds: number; movies: number; episodes: number; months: number[]; titles: { kind: 'movie' | 'show'; instance_id: string; id: number; title: string; poster: string | null; seconds: number }[]; genres: { name: string }[]; streak: number }
export interface Heard { year: number; years: number[]; seconds: number; plays: number; songs: number; months: number[]; top: Song[]; artists: Song[]; genres: { name: string }[]; streak: number }
interface Song { instance_id: string; artist_id: number; album_id: number; title: string; artist: string | null; cover: string | null; plays: number }

/** The year to open with: in January the one that just ended. */
export const yearOf = (now: Date) => (now.getMonth() === 0 ? now.getFullYear() - 1 : now.getFullYear());
/** Home tells of it in December and January. */
export const isSeason = (now: Date) => now.getMonth() === 11 || now.getMonth() === 0;
export const count = (n: number, one: string) => `${formatCount(n)} ${one}${n === 1 ? '' : 's'}`;
export const time = (seconds: number) => lasts(Math.round(seconds / 60)) ?? 'under a minute';
/** The month with the most of both together, by number; null: nothing in any. */
export function busiest(watched: number[] = [], heard: number[] = []): number | null {
  const all = Array.from({ length: 12 }, (_, m) => (watched[m] ?? 0) + (heard[m] ?? 0));
  const most = Math.max(...all);
  return most > 0 ? all.indexOf(most) : null;
}
/** The big numbers, in words; only those there are. */
export function facts(w: Watched | null, h: Heard | null): [string, string][] {
  const month = busiest(w?.months, h?.months);
  return ([
    w?.seconds && ['Watched', time(w.seconds)], w?.movies && ['Movies', formatCount(w.movies)], w?.episodes && ['Episodes', formatCount(w.episodes)],
    h?.seconds && ['Listened', time(h.seconds)], h?.songs && ['Different songs', formatCount(h.songs)],
    w && w.streak > 1 && ['Days in a row with a video', formatCount(w.streak)], h && h.streak > 1 && ['Days in a row with music', formatCount(h.streak)],
    month !== null && ['Busiest month', new Date(2000, month, 1).toLocaleDateString(undefined, { month: 'long' })],
  ] as (false | 0 | null | undefined | [string, string])[]).filter((f): f is [string, string] => !!f);
}

const picture = (src: string) => new Promise<HTMLImageElement | null>((done) => {
  const i = new Image();
  i.onload = () => done(i);
  i.onerror = () => done(null); // it goes without
  i.src = src;
});
/** 1080 × 1350, as phones share pictures. */
export async function draw(who: string, year: number, w: Watched | null, h: Heard | null): Promise<Blob> {
  const canvas = Object.assign(document.createElement('canvas'), { width: 1080, height: 1350 });
  const c = canvas.getContext('2d')!;
  const back = c.createLinearGradient(0, 0, 1080, 1350);
  back.addColorStop(0, '#152a4a');
  back.addColorStop(1, '#3b1c4a');
  c.fillStyle = back;
  c.fillRect(0, 0, 1080, 1350);
  const text = (s: string, x: number, y: number, size: number, width: number, colour = '#fff', weight = 600) => {
    c.font = `${weight} ${size}px system-ui, sans-serif`;
    c.fillStyle = colour;
    let cut = s;
    while (cut.length > 1 && c.measureText(cut).width > width) cut = `${cut.replace(/…$/, '').slice(0, -1).trimEnd()}…`;
    c.fillText(cut, x, y);
  };
  text(who, 70, 120, 44, 940, '#b8c7e0');
  text(`My ${year}`, 70, 215, 96, 940, '#fff', 800);
  const shown = await Promise.all((w?.titles ?? []).filter((t) => t.poster).slice(0, 4).map((t) => picture(t.poster!)));
  let y = 270;
  shown.filter((p) => p !== null).forEach((p, n) => c.drawImage(p, 70 + n * 240, y, 220, 330));
  if (shown.some(Boolean)) y += 330;
  y += 75;
  facts(w, h).slice(0, 6).forEach(([name, value], n) => {
    const [x, at] = [70 + (n % 2) * 480, y + Math.floor(n / 2) * 115];
    text(value, x, at, 48, 450, '#fff', 700);
    text(name, x, at + 38, 28, 450, '#b8c7e0', 400);
  });
  y += Math.ceil(Math.min(6, facts(w, h).length) / 2) * 115 + 35;
  const lists = ([['Most watched', w?.titles.map((t) => t.title)], ['Most heard', h?.artists.map((a) => a.title)]] as const).filter(([, l]) => l?.length);
  lists.forEach(([name, list], n) => {
    text(name, 70 + n * 480, y, 32, 450, '#b8c7e0');
    list!.slice(0, 5).forEach((t, i) => text(`${i + 1}. ${t}`, 70 + n * 480, y + 52 + i * 46, 32, 450));
  });
  return new Promise((done, failed) => canvas.toBlob((b) => (b ? done(b) : failed(new Error("Couldn't make the picture."))), 'image/png'));
}
