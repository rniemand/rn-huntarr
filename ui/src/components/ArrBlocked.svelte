<script lang="ts">
  import { untrack } from 'svelte';
  import { api, get, message } from '../lib/api';
  import * as icons from '../lib/icons';
  import { appTitles, type InstanceStatus } from '../lib/settings';
  import { toast } from '../lib/toast.svelte';
  import IconButton from './IconButton.svelte';
  import LoadError from './LoadError.svelte';
  import Pager from './Pager.svelte';

  // HOME-28: the releases the *arr won't download again, blocked from its queue (HOME-12) or by itself after a failure.
  let { instance }: { instance: InstanceStatus } = $props();
  interface Blocked { id: number; title: string; for: string | null; date: string | null; indexer: string | null; reason: string | null }
  const pageSize = 20;
  const url = untrack(() => `/api/instances/${instance.instance_id}/blocklist`);
  const arr = untrack(() => appTitles[instance.app]);
  let list = $state<{ total: number; items: Blocked[] } | null>(null);
  let page = $state(1);
  let error = $state('');
  let busy = $state(0); // the one being unblocked
  const pages = $derived(Math.max(1, Math.ceil((list?.total ?? 0) / pageSize)));

  async function load(to = page) {
    try {
      let read = await get<{ total: number; items: Blocked[] }>(`${url}?page=${to}`);
      if (!read.items.length && to > 1) read = await get(`${url}?page=${(to = Math.max(1, Math.ceil(read.total / pageSize)))}`); // the last of its page was unblocked
      [list, page, error] = [read, to, ''];
    } catch (e) {
      error = message(e);
    }
  }
  load();

  async function unblock(b: Blocked) {
    busy = b.id;
    try {
      await api('DELETE', `${url}/${b.id}`);
      toast(`Unblocked ${b.title}. ${arr} may download it again.`);
      await load();
    } catch (e) {
      toast(message(e), false);
    } finally {
      busy = 0;
    }
  }
</script>

{#if error}<LoadError small text={`Blocked releases: ${error}`} retry={() => load()} />{/if}
{#if list?.items.length}
  <p class="muted small">{arr} won't download these releases again, unless you unblock them.</p>
  <div class="table-wrap">
    <table class="small stack">
      <thead><tr><th>Release</th><th>For</th><th>Blocked</th><th>Indexer</th><th></th></tr></thead>
      <tbody>
        {#each list.items as b (b.id)}
          <tr>
            <td class="primary">{b.title}{#if b.reason}<span class="reason muted">{b.reason}</span>{/if}</td>
            <td data-label="For" class="muted">{b.for ?? '—'}</td>
            <td data-label="Blocked" class="muted">{b.date ? new Date(b.date).toLocaleString([], { dateStyle: 'medium', timeStyle: 'short' }) : '—'}</td>
            <td data-label="Indexer" class="muted">{b.indexer || '—'}</td>
            <td class="row-action"><IconButton icon={icons.reset} text="Unblock" label={`Unblock ${b.title}`} busy={busy === b.id} disabled={!!busy} onclick={() => unblock(b)} /></td>
          </tr>
        {/each}
      </tbody>
    </table>
  </div>
  {#if pages > 1}<Pager {page} {pages} onpage={(p) => load(p)} />{/if}
{:else if list}
  <p class="muted small">No blocked releases. You can block one when you delete it from the queue.</p>
{:else if !error}
  <div class="skeleton" role="status" aria-label="Loading"></div>
{/if}

<style>
  .primary { overflow-wrap: anywhere; }
  .reason { display: block; font-weight: normal; }
</style>
