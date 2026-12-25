<script lang="ts">
  import { remoteOn, setRemote } from '../lib/remote';

  // UI-82: kept on this device. On a TV it is on by itself.
  let on = $state(remoteOn());
</script>

<div class="row">
  <div><span class="label">TV remote</span><span class="muted small">{on ? 'On: the arrow keys move between the buttons and posters, OK picks, Back goes back.' : 'Off: the arrow keys seek in the player. Turn it on when you use this device with a remote.'}</span></div>
  <button type="button" onclick={() => setRemote((on = !on))}>{on ? 'Turn off' : 'Turn on'}</button>
</div>

<style>
  .row { display: flex; align-items: center; justify-content: space-between; gap: 1rem; padding: 1rem 0; }
  .row > div { display: flex; flex-direction: column; gap: 0.2rem; }
  .row button { flex: none; }
</style>
