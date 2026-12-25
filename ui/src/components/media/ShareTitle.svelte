<script lang="ts">
  import * as icons from '../../lib/icons';
  import { copyText, toast } from '../../lib/toast.svelte';
  import IconButton from '../IconButton.svelte';

  // MEDIA-72: a link to this page: through the phone's own share sheet, else copied. Whoever opens it signs in first.
  let { path, title }: { path: string; title: string } = $props();
  const canShare = typeof navigator.share === 'function'; // only over https
  async function share() {
    const url = location.origin + path;
    if (!canShare) return void (await copyText(url, `Copied the link to ${title}.`));
    try {
      await navigator.share({ title, url });
    } catch (e) {
      if (!(e instanceof DOMException && e.name === 'AbortError')) toast("Couldn't share the link.", false); // else closed without choosing
    }
  }
</script>

<IconButton labelled icon={icons.share} onclick={share} text={canShare ? 'Share' : 'Copy link'} label={canShare ? `Share a link to ${title}` : `Copy a link to ${title}`} />
