// LIB-87: what the *arr is downloading for the movie, show, artist, season or album on screen.
import { get } from './api';
import { formatCount } from './count';
import type { Tone } from './library';
import { poller } from './poll';
import { every } from './refresh.svelte';

export interface Download {
  id: number; status: string | null; state: string | null; tracked_status: string | null; messages: string[]; size: number; size_left: number;
  download_id?: string | null; media_id: number | null; part_id: number | null; episode_id: number | null;
}

/** The badge for one movie's or episode's downloads: the one furthest along. */
export function downloadBadge(all: Download[]): { label: string; tone: Tone; title: string } | null {
  const done = (d: Download) => (d.size > 0 ? Math.round(100 * (1 - d.size_left / d.size)) : 0);
  const d = [...all].sort((a, b) => done(b) - done(a))[0];
  if (!d) return null;
  const failed = d.tracked_status === 'error' || d.status === 'failed' || d.state === 'failed' || d.state === 'failedPending';
  const stuck = d.tracked_status === 'warning' || d.state === 'importBlocked' || d.state === 'importFailed';
  const label = d.status === 'completed' ? (failed || stuck ? 'Downloaded, not imported' : 'Importing')
    : failed ? 'Download failed'
    : d.status === 'paused' ? `Download paused at ${done(d)}%`
    : d.status === 'queued' || d.status === 'delay' || d.status === 'downloadClientUnavailable' ? 'Waiting to download'
    : `Downloading ${done(d)}%`;
  return { label, tone: failed ? 'bad' : 'warn', title: d.messages.join('\n') };
}

/** LIB-91: a tile's badge: as above for one download (a season pack has a row per episode), else how many there are. */
export function downloadTile(all: Download[]): [string, Tone] | null {
  const each = [...new Map(all.map((d) => [d.download_id ?? d.id, d])).values()];
  const badges = each.map((d) => downloadBadge([d])!);
  if (badges.length < 2) return badges[0] ? [badges[0].label, badges[0].tone] : null;
  return [`${formatCount(badges.length)} downloads`, badges.some((b) => b.tone === 'bad') ? 'bad' : 'warn'];
}

/** Create while a component is set up. `mine`: the downloads the page is about; `gone` runs when one of them has left the queue, mostly by being imported. */
export class Downloads {
  private all = $state.raw<Download[]>([]);
  constructor(app: 'sonarr' | 'radarr' | 'lidarr', id: () => string, private mine: (d: Download) => boolean, gone: () => unknown) {
    $effect(() => {
      const url = `/api/instances/${id()}/arr-queue`;
      return poller(async () => {
        const { items } = await get<{ items: Download[] }>(url); // a look that fails leaves the badges as they are
        const left = this.all.some((d) => mine(d) && !items.some((x) => x.id === d.id));
        this.all = items;
        if (left) await gone();
      }, every(`${app}_queue_refresh`)).start();
    });
  }
  tile = (of: (d: Download) => boolean) => downloadTile(this.all.filter((d) => this.mine(d) && of(d)));
  badge = (of: (d: Download) => boolean = () => true) => downloadBadge(this.all.filter((d) => this.mine(d) && of(d)));
}
