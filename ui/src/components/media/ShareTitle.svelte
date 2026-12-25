<script lang="ts">
  import * as icons from '../../lib/icons';
  import { canShare, shareLink } from '../../lib/share';
  import IconButton from '../IconButton.svelte';

  // MEDIA-72: a link to this page.
  let { path, title }: { path: string; title: string } = $props();
</script>

<IconButton labelled icon={icons.share} onclick={() => shareLink(path, title)} text={canShare ? 'Share' : 'Copy link'} label={canShare ? `Share a link to ${title}` : `Copy a link to ${title}`} />
