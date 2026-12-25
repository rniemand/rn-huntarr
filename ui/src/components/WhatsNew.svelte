<script lang="ts">
  import { session } from '../lib/session.svelte';
  import { toldAll, untold } from '../lib/whatsNew';
  import Modal from './Modal.svelte';
  import NewsList from './NewsList.svelte';

  // UPD-03: once for each account, after an update; one line, so the page stays where it was.
  let news = $state.raw(untold(session.role === 'admin', session.createdAt));
  let open = $state(false);
  function done() {
    toldAll();
    [open, news] = [false, []];
  }
</script>

{#if news.length}
  <section class="card" aria-label="What’s new">
    <p><strong>What’s new:</strong> {news.slice(0, 2).map((n) => n.title).join(' · ')}{news.length > 2 ? ` · ${news.length - 2} more` : ''}</p>
    <button type="button" class="primary" onclick={() => (open = true)}>Show me</button>
    <button type="button" onclick={done}>Got it</button>
  </section>
  <Modal bind:open={() => open, (v) => { if (!v) done(); }} title="What’s new">
    <NewsList {news} onopen={done} />
    <p class="muted small">{session.username ? 'You find this again under Account → What’s new.' : ''}</p>
  </Modal>
{/if}

<style>
  section { display: flex; flex-wrap: wrap; align-items: center; gap: 0.5rem; margin: 0 0 1rem; padding: 0.6rem 1rem; }
  section p { flex: 1 1 14rem; margin: 0; }
</style>
