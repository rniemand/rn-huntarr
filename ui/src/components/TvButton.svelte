<script lang="ts">
  import { castAfter, castTitle } from '../lib/cast.svelte';
  import * as icons from '../lib/icons';
  import CastDevices from './CastDevices.svelte';
  import IconButton from './IconButton.svelte';
  import Modal from './Modal.svelte';

  // CAST-12: plays it on a TV, without opening the player. item: the movie or episode; series: the episode's show; position: null: where this account was.
  let { id, item, series = null, title, position = null, labelled = false, plain = false }: { id: string; item: number; series?: number | null; title: string; position?: number | null; labelled?: boolean; plain?: boolean } = $props();
  let open = $state(false);
</script>

<IconButton icon={icons.cast} {labelled} {plain} text={labelled ? 'On a TV' : ''} label={`Play ${title} on a TV`} onclick={() => (open = true)} />
<Modal bind:open title="Play on a TV">
  <p>{title}</p>
  <CastDevices what="TV" onpick={async (device, over) => { await castTitle(device, id, item, series, over, position); open = false; }}
    onafter={async (c) => { await castAfter(c, id, item, series, position); open = false; }} />
</Modal>
