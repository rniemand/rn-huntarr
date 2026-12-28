/** USERS-39: the token goes behind the #, which a browser doesn't send: it stays out of the logs of the servers on the way. */
export const inviteLink = (address: string, token: string, page = 'invite') => `${address.replace(/\/+$/, '')}/${page}#${token}`; // AUTH-13: page: password
export const inviteToken = (hash: string) => hash.replace(/^#/, '').trim();
