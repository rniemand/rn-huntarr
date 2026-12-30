// UI-38: whether RnHuntarr itself answers. A request that gets no answer at all (not an error from it) marks the
// connection lost; any answer marks it back. The banner in the layout checks every 5 seconds while it's lost.
// DB-14: `database`: it does answer, but can't reach its own database, so nothing works either.
export const connection = $state({ lost: false, database: false });

/** DB-14 */
export const databaseDown = (res: Response) => res.headers.has('X-Database-Down');
export const lostMessage = (database: boolean) => (database ? "RnHuntarr can't reach its database." : "Can't reach RnHuntarr.");

/** UI-38: a reverse proxy (or Cloudflare) says that nobody answers behind it. RnHuntarr's own 502 and 503 are JSON; a 504 may be one slow answer. */
export const unanswered = (res: Response) => databaseDown(res) || [502, 503, 521, 522, 523, 530].includes(res.status) && !res.headers.get('Content-Type')?.includes('json');
