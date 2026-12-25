// AUTH-09: passkeys, by the browser's own WebAuthn. Everything goes to the server in base64url.
import { post } from './api';

export const encode = (data: ArrayBuffer) => btoa(String.fromCharCode(...new Uint8Array(data))).replace(/\+/g, '-').replace(/\//g, '_').replace(/=+$/, '');
export const decode = (text: string) => Uint8Array.from(atob(text.replace(/-/g, '+').replace(/_/g, '/')), (c) => c.charCodeAt(0));

/** Why this page can't use them, or empty. A browser needs https (or this very computer) and a name, not an IP address. */
export function whyNot(host = location.hostname, secure = isSecureContext, known = 'PublicKeyCredential' in globalThis): string {
  if (!secure) return 'Passkeys need https. Open RnHuntarr at an address that starts with https://, then add one there.';
  if (/^[\d.]+$/.test(host) || host.includes(':')) return 'Passkeys need a name, not an IP address. Open RnHuntarr by its name over https, then add one there.';
  return known ? '' : "This browser doesn't know passkeys.";
}

/** Null: the person closed the browser's window. */
async function ask<T>(run: () => Promise<Credential | null>): Promise<T | null> {
  try {
    return (await run()) as T | null;
  } catch (e) {
    if (e instanceof DOMException && (e.name === 'NotAllowedError' || e.name === 'AbortError')) return null;
    if (e instanceof DOMException && e.name === 'InvalidStateError') throw new Error('This device has a passkey for your account already.');
    throw e;
  }
}

/** False: it was cancelled. */
export async function addPasskey(username: string, password: string, name: string): Promise<boolean> {
  const start = await post<{ challenge: string; user_handle: string; known: string[] }>('/api/user/passkeys/challenge', { password });
  const made = await ask<PublicKeyCredential>(() => navigator.credentials.create({
    publicKey: {
      challenge: decode(start.challenge),
      rp: { id: location.hostname, name: 'RnHuntarr' },
      user: { id: decode(start.user_handle), name: username, displayName: username },
      pubKeyCredParams: [{ type: 'public-key', alg: -7 }, { type: 'public-key', alg: -257 }], // ES256, RS256
      authenticatorSelection: { residentKey: 'required', userVerification: 'required' }, // so no name or password is asked for
      excludeCredentials: start.known.map((id) => ({ type: 'public-key', id: decode(id) })),
      timeout: 300_000,
    },
  }));
  if (!made) return false;
  const answer = made.response as AuthenticatorAttestationResponse;
  const key = answer.getPublicKey();
  if (!key) throw new Error("This device's kind of passkey isn't supported.");
  await post('/api/user/passkeys', { id: encode(made.rawId), client_data: encode(answer.clientDataJSON), authenticator_data: encode(answer.getAuthenticatorData()), public_key: encode(key), name });
  return true;
}

/** False: it was cancelled. */
export async function signInWithPasskey(keep = false): Promise<boolean> {
  const { challenge } = await post<{ challenge: string }>('/api/auth/passkey/challenge');
  const got = await ask<PublicKeyCredential>(() => navigator.credentials.get({ publicKey: { challenge: decode(challenge), rpId: location.hostname, userVerification: 'required', timeout: 300_000 } }));
  if (!got) return false;
  const answer = got.response as AuthenticatorAssertionResponse;
  await post(`/api/auth/passkey${keep ? '?keep=true' : ''}`, { id: encode(got.rawId), client_data: encode(answer.clientDataJSON), authenticator_data: encode(answer.authenticatorData), signature: encode(answer.signature) });
  return true;
}
