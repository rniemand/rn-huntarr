// USERS-21: where a user goes instead of an address that is for admins. Links in the player, playlists and search are library
// addresses for everyone, so they need no change.
const ID = '([0-9a-f-]{36})';
const own = /^\/(media|liked|rated|recent|saved|disliked|skipped-artists|skipped-albums|queues|user|tv|login|setup)(\/|$)/;
const library: [RegExp, string][] = [
  [/^\/calendar$/, '/media/calendar'], // CAL-03
  [new RegExp(`^/lidarr/${ID}$`), '/media/music'],
  [new RegExp(`^/radarr/${ID}$`), '/media/movies'],
  [new RegExp(`^/sonarr/${ID}$`), '/media/shows'],
  [new RegExp(`^/lidarr/${ID}/(\\d+(?:/\\d+)?)$`), '/media/music/$1/$2'],
  [new RegExp(`^/radarr/${ID}/(\\d+)$`), '/media/movie/$1/$2'],
  [new RegExp(`^/sonarr/${ID}/(\\d+(?:/\\d+)?)$`), '/media/show/$1/$2'],
];

/** The page a user gets for this address: the matching My Media page, `/` for an admin's page, or the address itself. */
export function userPath(path: string): string {
  const page = path.split(/[?#]/)[0];
  if (page === '/' || own.test(page) || page.startsWith('/watch/')) return path;
  const to = library.find(([from]) => from.test(page));
  return to ? page.replace(to[0], to[1]) : '/';
}

/** MEDIA-01, USERS-25: what My Media opens with these apps enabled; empty without any. */
export const mediaHome = (apps: string[]) =>
  apps.includes('sonarr') || apps.includes('radarr') ? '/media' : apps.includes('lidarr') ? '/media/music' : '';
