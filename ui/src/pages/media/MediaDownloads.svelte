<script lang="ts">
  import { api, message } from '../../lib/api';
  import { sizeText } from '../../lib/offline.svelte';
  import { loadPhoneVideos, phoneVideos, type PhoneVideo } from '../../lib/phoneVideos.svelte';
  import { poller } from '../../lib/poll';
  import { toast } from '../../lib/toast.svelte';
  import * as icons from '../../lib/icons';
  import IconButton from '../../components/IconButton.svelte';
  import LoadError from '../../components/LoadError.svelte';
  import Modal from '../../components/Modal.svelte';
  import MediaHeader from '../../components/media/MediaHeader.svelte';

  // MEDIA-74: what this account asked for as a smaller video: being made, or ready to save.
  let error = $state('');
  let removing = $state<PhoneVideo | null>(null);
  let busy = $state(false);
  const list = $derived(phoneVideos.list);
  const poll = poller(async () => {
    try {
      await loadPhoneVideos();
      error = '';
    } catch (e) {
      if (!phoneVideos.list) error = message(e); // else the list shown stays
    }
  }, () => (phoneVideos.list?.some((v) => v.state === 'waiting' || v.state === 'making') ? 3000 : 30000));
  poll.run();
  $effect(() => poll.start());

  const day = (at: string) => new Date(at).toLocaleString(undefined, { weekday: 'long', hour: 'numeric', minute: '2-digit' });
  const says = (v: PhoneVideo) => v.state === 'ready' ? `${v.height}p · ${sizeText(v.size)} · kept until ${day(v.kept_until!)}`
    : v.state === 'failed' ? v.error : `${v.height}p · ${v.state === 'making' ? `${Math.floor((v.progress ?? 0) * 100)}% made` : 'Waiting for its turn'}`;

  async function remove(event: SubmitEvent) {
    event.preventDefault();
    busy = true;
    try {
      await api('DELETE', `/api/phone-videos/${removing!.id}`);
      removing = null;
      await loadPhoneVideos();
    } catch (e) {
      toast(message(e), false);
    } finally {
      busy = false;
    }
  }
</script>

<MediaHeader>
  <h1>Downloads</h1>
  {#if error}
    <LoadError text={error} />
  {:else if !list}
    <div class="skeleton" role="status" aria-label="Loading"></div>
  {:else if !list.length}
    <p class="muted">Nothing here. Press Download on a movie, an episode or a season to have it made smaller for your phone.</p>
  {:else}
    <p class="muted small">Save them to your phone or tablet to watch without a connection. Each is kept here for 3 days.</p>
    <ul class="card">
      {#each list as v (v.id)}
        <li>
          <div class="what">
            <a href={v.url}><strong>{v.title}</strong></a>
            <span class="small" class:muted={v.state !== 'failed'} class:error={v.state === 'failed'}>{says(v)}</span>
            {#if v.state === 'making'}<progress max="1" value={v.progress ?? 0} aria-label={`Making ${v.title}`}></progress>{/if}
          </div>
          {#if v.file}<IconButton labelled sameTab tone="primary" icon={icons.saveFile} href={v.file} label={`Save ${v.title}`} text="Save" />{/if}
          <IconButton icon={icons.clear} label={v.state === 'ready' || v.state === 'failed' ? `Remove ${v.title}` : `Stop making ${v.title}`} onclick={() => (removing = v)} />
        </li>
      {/each}
    </ul>
  {/if}
</MediaHeader>

<Modal bind:open={() => removing !== null, (v) => { if (!v) removing = null; }} title="Remove the smaller video">
  <form onsubmit={remove}>
    <p>Remove <strong>{removing?.title}</strong> from Downloads? {removing?.state === 'ready' ? 'What you saved on your device stays there, and so does the original.' : 'The original stays.'}</p>
    <div class="actions">
      <button type="button" onclick={() => (removing = null)}>Cancel</button>
      <button class="danger" disabled={busy}>Remove</button>
    </div>
  </form>
</Modal>

<style>
  ul { list-style: none; margin: 0; padding: 0; max-width: 60rem; }
  li { display: flex; align-items: center; gap: 0.6rem; padding: 0.75rem 1rem; }
  li + li { border-top: 1px solid var(--border); }
  .what { flex: 1; min-width: 0; display: grid; gap: 0.25rem; overflow-wrap: anywhere; }
  .what a { color: inherit; text-decoration: none; }
  .what a:hover { text-decoration: underline; }
  progress { width: 100%; accent-color: var(--accent); }
</style>
