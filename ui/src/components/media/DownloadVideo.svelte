<script lang="ts">
  import { message } from '../../lib/api';
  import * as icons from '../../lib/icons';
  import { sizeText } from '../../lib/offline.svelte';
  import { askedText, askPhoneVideo, estimate, loadPhoneVideos, sizes, type PhoneVideo } from '../../lib/phoneVideos.svelte';
  import { navigate } from '../../lib/router.svelte';
  import IconButton from '../IconButton.svelte';
  import Modal from '../Modal.svelte';

  // MEDIA-74: a video as it is, or made smaller for a phone. `files`: of a season, each episode's; `original`: where the original comes from.
  let { id, files, title, text = '', minutes, original, show = null, plain = false }:
    { id: string; files: number[]; title: string; text?: string; minutes: number; original: string; show?: string | null; plain?: boolean } = $props();
  const each = $derived([...new Set(files)]);
  let open = $state(false);
  let busy = $state(false);
  let error = $state('');
  let asked = $state<PhoneVideo[]>([]);
  let done = $state(false);

  function start() {
    [open, busy, error, asked, done] = [true, false, '', [], false];
  }
  async function make(height: number) {
    [busy, error, asked] = [true, '', []];
    try {
      for (const file of each) asked.push(await askPhoneVideo(id, file, height, show));
      done = true;
    } catch (e) {
      error = message(e);
    } finally {
      busy = false;
      loadPhoneVideos().catch(() => {});
    }
  }
</script>

<IconButton {plain} labelled={!plain} icon={icons.saveFile} onclick={start} label={`Download ${title}`} {text} />

<Modal bind:open title={`Download ${title}`}>
  <div class="body">
    {#if done}
      <p role="status">{askedText(asked)}</p>
      <div class="actions">
        <button type="button" onclick={() => (open = false)}>Close</button>
        <button type="button" class="primary" onclick={() => navigate('/media/downloads')}>Go to Downloads</button>
      </div>
    {:else}
      {#each sizes as s (s.height)}
        <button type="button" class="choice" disabled={busy} onclick={() => make(s.height)}>
          <strong>{s.name}</strong>
          <span class="muted small">{s.height}p MP4{each.length > 1 ? `, a file for each of the ${each.length} episodes` : ''}{minutes ? `. At most ${sizeText(estimate(minutes, s.kbits))}${each.length > 1 ? ' together' : ''}` : ''}. The server makes it first.</span>
        </button>
      {/each}
      <a class="choice" href={original} target="_blank" rel="noopener noreferrer" onclick={() => (open = false)}>
        <strong>{each.length > 1 ? 'The original files' : 'The original file'}</strong>
        <span class="muted small">{each.length > 1 ? 'As they are, in one zip file. It can be large, and a phone may not play them.' : 'As it is, without waiting. It can be large, and a phone may not play it.'}</span>
      </a>
      {#if busy}<p class="small" role="status"><span class="spinner"></span> {each.length > 1 ? `Asking for ${asked.length + 1} of ${each.length}…` : 'Asking for it…'}</p>{/if}
      {#if error}<p class="error small" role="alert">{asked.length ? `${asked.length} of ${each.length} are being made. The next one couldn't be added: ` : ''}{error}</p>{/if}
      <div class="actions"><button type="button" onclick={() => (open = false)}>Cancel</button></div>
    {/if}
  </div>
</Modal>

<style>
  .body { display: grid; gap: 0.75rem; }
  .body p { margin: 0; }
  .choice { display: grid; grid-template-columns: minmax(0, 1fr); gap: 0.2rem; justify-items: start; justify-content: stretch; height: auto; padding: 0.75rem 1rem; border: 1px solid var(--border); border-radius: var(--radius); background: var(--panel); color: inherit; font: inherit;
    text-align: left; text-decoration: none; white-space: normal; }
  .choice:hover:not(:disabled) { border-color: var(--accent); }
  .choice span { font-weight: 400; }
  .actions { justify-content: flex-end; }
</style>
