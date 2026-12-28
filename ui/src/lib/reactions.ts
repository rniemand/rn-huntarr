// WATCH-66: what somebody watching together can send. The server keeps their names.
export const reactions: Record<string, [string, string]> = { heart: ['❤️', 'Love it'], laugh: ['😂', 'Funny'], wow: ['😮', 'Wow'], sad: ['😢', 'Sad'], scared: ['😱', 'Scary'], clap: ['👏', 'Bravo'], fire: ['🔥', 'Great'], sleepy: ['😴', 'Boring'] };
export interface Reaction { id: number; name: string; what: string }
/** Those not shown yet; `last` is the newest that was. */
export const fresh = (list: Reaction[] | undefined, last: number) => (list ?? []).filter((r) => r.id > last && Object.hasOwn(reactions, r.what));
