<script lang="ts">
  import { api, get, message, post } from '../../lib/api';
  import * as icons from '../../lib/icons';
  import { isOn, lists, loadLists, sharing, type NamedList } from '../../lib/lists.svelte';
  import { titles } from '../../lib/titles.svelte';
  import { toast } from '../../lib/toast.svelte';
  import IconButton from '../IconButton.svelte';
  import Modal from '../Modal.svelte';

  // MEDIA-14: puts a movie or show on My List, or takes it off.
  let { id, itemId, title }: { id: string; itemId: string; title: string } = $props();
  const path = $derived(`/api/media/${id}/list/${itemId}`);
  let listed = $state<boolean>();
  let busy = $state(false);
  $effect(() => {
    get<{ listed: boolean }>(path).then((r) => (listed = r.listed)).catch((e) => toast(message(e), false));
  });
  async function toggle() {
    busy = true;
    try {
      await api(listed ? 'DELETE' : 'PUT', path);
      listed = !listed;
      if (titles.data) await titles.read.load(); // so the list behind this page has it
    } catch (e) {
      toast(message(e), false);
    } finally {
      busy = false;
    }
  }

  // MEDIA-47: the lists with a name
  let choosing = $state(false);
  let name = $state('');
  let shared = $state(false);
  const failed = (e: unknown) => toast(message(e), false);
  loadLists().catch(() => {}); // for the count; opening them says what is wrong
  const on = $derived((lists.list ?? []).filter((l) => isOn(l, id, Number(itemId))).length);
  async function change(what: () => Promise<unknown>) {
    busy = true;
    try {
      await what();
    } catch (e) {
      failed(e);
    }
    await loadLists().catch(failed); // also after a failure, so a tick shows what is so
    busy = false;
  }
  const put = (list: number, there: boolean) => api(there ? 'PUT' : 'DELETE', `/api/media/${id}/lists/${list}/${itemId}`);
  const make = () => change(async () => {
    const made = await post<{ id: number }>('/api/media/lists', { name, shared });
    [name, shared] = ['', false];
    await put(made.id, true);
  });
</script>

{#if listed !== undefined}
  <IconButton labelled icon={listed ? icons.monitored : icons.playlistAdd} {busy} onclick={toggle} text={listed ? 'On My List' : 'My List'}
    label={listed ? `Remove ${title} from My List` : `Add ${title} to My List`} />
{/if}
<IconButton labelled icon={icons.playlist} text={on ? `On ${on} ${on === 1 ? 'list' : 'lists'}` : 'Lists'} label={`Put ${title} on a list`} onclick={() => { choosing = true; loadLists().catch(failed); }} />

<Modal bind:open={choosing} title={`Lists with ${title}`}>
  {#if !lists.list}
    <p role="status"><span class="spinner"></span> Loading…</p>
  {:else}
    {#if lists.list.length}
      <ul>
        {#each lists.list as l (l.id)}
          <li><label class="check"><input type="checkbox" disabled={busy} checked={isOn(l, id, Number(itemId))} onchange={(e) => change(() => put(l.id, e.currentTarget.checked))} /> {l.name}{#if sharing(l)}{' '}<span class="muted small">{sharing(l)}</span>{/if}</label></li>
        {/each}
      </ul>
    {:else}
      <p class="muted">No lists yet. Make one here: for the holidays, for the kids, or to choose from together.</p>
    {/if}
    <form onsubmit={(e) => { e.preventDefault(); void make(); }}>
      <label>New list <input bind:value={name} maxlength="60" required placeholder="Film night" /></label>
      <label class="check"><input type="checkbox" bind:checked={shared} /> Shared: everyone with an account sees it and can add to it</label>
      <div class="actions"><button type="button" onclick={() => (choosing = false)}>Done</button> <button class="primary" disabled={busy || !name.trim()}>Make and add</button></div>
    </form>
  {/if}
</Modal>

<style>
  ul { list-style: none; margin: 0 0 1rem; padding: 0; max-height: 40vh; overflow-y: auto; overflow-wrap: anywhere; }
</style>
