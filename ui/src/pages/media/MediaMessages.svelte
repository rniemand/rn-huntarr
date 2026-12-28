<script lang="ts">
  import { api, get, message, post } from '../../lib/api';
  import { ago } from '../../lib/cache.svelte';
  import { inbox, loadUnread, type InboxMessage } from '../../lib/inbox.svelte';
  import { navigate } from '../../lib/router.svelte';
  import { toast } from '../../lib/toast.svelte';
  import * as icons from '../../lib/icons';
  import { nameOf, needAccounts } from '../../lib/accounts.svelte';
  import IconButton from '../../components/IconButton.svelte';
  import Who from '../../components/Who.svelte';
  import LoadError from '../../components/LoadError.svelte';
  import AnswerMessage from '../../components/media/AnswerMessage.svelte';
  import MediaHeader from '../../components/media/MediaHeader.svelte';
  import PushToggle from '../../components/media/PushToggle.svelte';

  // NOTIFY-23: what this account was told, the newest first. Looking at the list doesn't make them read: opening one does.
  needAccounts();
  let list = $state<InboxMessage[] | null>(null);
  let error = $state('');
  let busy = $state(false);
  const load = async () => {
    list = await get<InboxMessage[]>('/api/messages');
    await loadUnread();
  };
  $effect(() => void load().catch((e) => (error = message(e))));
  $effect(() => { // one came in while this is open
    if (list && inbox.unread > list.filter((m) => !m.read).length) load().catch(() => {});
  });
  async function act(what: () => Promise<unknown>) {
    busy = true;
    try {
      await what();
      await load();
    } catch (e) {
      toast(message(e), false);
    } finally {
      busy = false;
    }
  }
  /** NOTIFY-25 */
  const remove = (path: string, said: string) => act(async () => {
    const { undo } = await api<{ undo: number | null }>('DELETE', path);
    if (undo) toast(said, true, { label: 'Undo', run: () => act(() => post(`/api/messages/${undo}/restore`)) });
  });
  const read = (id: number | null) => post('/api/messages/read', { id });
  function open(e: MouseEvent, m: InboxMessage) {
    if (!m.read) void read(m.id).then(loadUnread).catch(() => {});
    m.read = true;
    if (e.ctrlKey || e.metaKey || e.shiftKey) return; // in a tab of its own
    e.preventDefault();
    navigate(m.url);
  }
  const when = (at: string) => { const s = (Date.now() - Date.parse(at)) / 1000; return s < 60 ? 'Just now' : `${ago(s)} ago`; };
</script>

<MediaHeader>
  <div class="page-head">
    <h1>Messages</h1>
    {#if list?.length}
      <div class="tools">
        <button type="button" disabled={busy || !list.some((m) => !m.read)} onclick={() => act(() => read(null))}>Mark all as read</button>
        <button type="button" disabled={busy} onclick={() => remove('/api/messages', 'Messages cleared.')}>Clear</button>
      </div>
    {/if}
  </div>
  {#if error}
    <LoadError text={error} />
  {:else if !list}
    <div class="skeleton" role="status" aria-label="Loading"></div>
  {:else}
    {#if list.length}
      <ul class="card">
        {#each list as m (m.id)}
          <li class:unread={!m.read}>
            <div><a href={m.url} onclick={(e) => open(e, m)}>
              <strong>{#if !m.read}<span class="dot" role="img" aria-label="Not read"></span>{/if}{#if nameOf(m.from)}<Who bare name={nameOf(m.from)!} />{' '}{/if}{m.title}</strong>
              {#if m.body}<span>{m.body}</span>{/if}
              <span class="muted small">{when(m.created_at)}</span>
            </a>
            {#if m.reply || !m.read}<AnswerMessage of={m} ondone={() => void load().catch(() => {})} />{/if}</div>
            <IconButton icon={icons.clear} label={`Remove the message: ${m.title}`} disabled={busy} onclick={() => remove(`/api/messages/${m.id}`, 'Message removed.')} />
          </li>
        {/each}
      </ul>
    {:else}
      <p class="muted">No messages. Answers to your requests, news of what you follow and what others recommend to you come here.</p>
    {/if}
    <PushToggle choices />
  {/if}
</MediaHeader>

<style>
  ul { list-style: none; margin: 0 0 1.5rem; padding: 0; }
  li { display: flex; align-items: center; gap: 0.5rem; padding-right: 0.75rem; }
  li + li { border-top: 1px solid var(--border); }
  li div { flex: 1; min-width: 0; }
  li div :global(.answer) { padding: 0 1rem 0.75rem; }
  li a { display: grid; gap: 0.15rem; padding: 0.75rem 1rem; color: inherit; text-decoration: none; overflow-wrap: anywhere; }
  li a:hover strong { text-decoration: underline; }
  li:not(.unread) strong { font-weight: 500; }
  .dot { display: inline-block; width: 0.5rem; height: 0.5rem; margin-right: 0.5rem; border-radius: 50%; background: var(--accent); vertical-align: 0.1em; }
</style>
