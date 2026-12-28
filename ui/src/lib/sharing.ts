// MEDIA-91: whom a list or a playlist is shared with, as the server has it (shared_with: nobody named is everyone) and as it is picked.
export interface Share { to: 'me' | 'all' | 'some'; users: number[] }
export const shareOf = (shared = false, users: number[] | null | undefined = []): Share => ({ to: !shared ? 'me' : users?.length ? 'some' : 'all', users: [...(users ?? [])] });
/** What to send. Not shared: nobody is named, so sharing it again starts from everyone. */
export const shareBody = (s: Share) => ({ shared: s.to !== 'me', shared_with: s.to === 'some' ? [...s.users] : [] });
/** Chosen people, but nobody chosen: that must not go, as it would mean everyone. */
export const shareReady = (s: Share) => s.to !== 'some' || s.users.length > 0;
/** Beside its name: "Kim's", "Shared", "Shared with 2" or nothing. */
export const sharingText = (p: { shared?: boolean; owner?: string | null; shared_with?: number[] | null }) =>
  (p.owner ? `${p.owner}'s` : !p.shared ? '' : p.shared_with?.length ? `Shared with ${p.shared_with.length}` : 'Shared');
