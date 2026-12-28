<script lang="ts">
  import ListenTogether from '../../components/ListenTogether.svelte';
  import MediaHeader from '../../components/media/MediaHeader.svelte';

  // PLAY-47: what an invitation and the link to join open. Joining takes a click: a browser plays nothing before one.
  const code = new URLSearchParams(location.search).get('code') ?? '';
</script>

<MediaHeader>
  <h1>Listen together</h1>
  <ListenTogether only={code} />
</MediaHeader>
