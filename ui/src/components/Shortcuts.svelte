<script lang="ts">
  import Modal from './Modal.svelte';

  // PLAY-18, WATCH-31: what ? opens. keys: [key, what it does]
  let { open = $bindable(), about, keys }: { open: boolean; about: string; keys: [string, string][] } = $props();
</script>

<Modal bind:open title="Keyboard shortcuts">
  <p class="muted small">{about}</p>
  <table>
    <tbody>
      {#each keys as [key, what] (key)}<tr><th scope="row"><kbd>{key}</kbd></th><td>{what}</td></tr>{/each}
    </tbody>
  </table>
</Modal>

<style>
  th { text-align: left; white-space: nowrap; padding-right: 1rem; font-weight: normal; }
  kbd { padding: 0.1rem 0.4rem; border: 1px solid var(--border); border-bottom-width: 2px; border-radius: 4px; background: var(--panel-2); font: inherit; font-size: 0.85em; }
</style>
