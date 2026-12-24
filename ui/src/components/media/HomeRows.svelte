<script lang="ts">
  import { tick } from 'svelte';
  import * as icons from '../../lib/icons';
  import { homeRows, moved, readRows, rows, saveRows } from '../../lib/homeRows.svelte';
  import IconButton from '../IconButton.svelte';
  import Modal from '../Modal.svelte';

  // MEDIA-61: a change shows at once behind the dialog.
  let open = $state(false);
  let list = $state<HTMLElement>();
  const show = (at: number, shown: boolean) => saveRows(rows.list.map((r, i) => (i === at ? { ...r, shown } : r)));
  async function move(at: number, by: 1 | -1) {
    saveRows(moved(rows.list, at, by));
    await tick();
    // the keyboard goes along with the row; at an end that button is off
    const buttons = list?.children[at + by]?.querySelectorAll<HTMLButtonElement>('button');
    (buttons?.[by < 0 ? 0 : 1]?.disabled ? buttons?.[by < 0 ? 1 : 0] : buttons?.[by < 0 ? 0 : 1])?.focus();
  }
</script>

<IconButton labelled icon={icons.sliders} text="Choose rows" label="Choose which rows Home shows, and their order" onclick={() => (open = true)} />

<Modal bind:open title="Rows on Home">
  <p class="muted small">A row without anything in it never shows.</p>
  <ol bind:this={list}>
    {#each rows.list as r, i (r.id)}
      <li>
        <label class="check"><input type="checkbox" checked={r.shown} onchange={(e) => show(i, e.currentTarget.checked)} /> {homeRows[r.id]}</label>
        <IconButton plain icon={icons.moveUp} label={`Move ${homeRows[r.id]} up`} disabled={i === 0} onclick={() => move(i, -1)} />
        <IconButton plain icon={icons.moveDown} label={`Move ${homeRows[r.id]} down`} disabled={i === rows.list.length - 1} onclick={() => move(i, 1)} />
      </li>
    {/each}
  </ol>
  <div class="buttons">
    <button type="button" onclick={() => saveRows(readRows(null))}>As it was</button>
    <button type="button" class="primary" onclick={() => (open = false)}>Done</button>
  </div>
</Modal>

<style>
  ol { list-style: none; margin: 0; padding: 0; }
  li { display: flex; align-items: center; border-bottom: 1px solid var(--border); }
  label { flex: 1; min-width: 0; min-height: 2.5rem; }
  .buttons { display: flex; justify-content: flex-end; gap: 0.5rem; margin-top: 1rem; }
</style>
