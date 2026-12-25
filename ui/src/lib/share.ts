import { copyText, toast } from './toast.svelte';

// MEDIA-72, WATCH-62: a link to something here: through the phone's own share sheet, else copied. Whoever opens it signs in first.
export const canShare = typeof navigator.share === 'function'; // only over https
export async function shareLink(path: string, title: string) {
  const url = location.origin + path;
  if (!canShare) return void (await copyText(url, `Copied the link to ${title}.`));
  try {
    await navigator.share({ title, url });
  } catch (e) {
    if (!(e instanceof DOMException && e.name === 'AbortError')) toast("Couldn't share the link.", false); // else closed without choosing
  }
}
