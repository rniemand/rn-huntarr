// UI-38: whether RnHuntarr itself answers. A request that gets no answer at all (not an error from it) marks the
// connection lost; any answer marks it back. The banner in the layout checks every 5 seconds while it's lost.
export const connection = $state({ lost: false });

/** UI-38: a reverse proxy (or Cloudflare) says that nobody answers behind it. RnHuntarr's own 502 and 503 are JSON; a 504 may be one slow answer. */
export const unanswered = (res: Response) => [502, 503, 521, 522, 523, 530].includes(res.status) && !res.headers.get('Content-Type')?.includes('json');
