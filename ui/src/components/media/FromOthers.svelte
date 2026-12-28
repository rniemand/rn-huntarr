<script lang="ts">
  import { get } from '../../lib/api';
  import { loadUnread, readAbout, type InboxMessage } from '../../lib/inbox.svelte';
  import { session } from '../../lib/session.svelte';
  import { watchedTogether } from '../../lib/watchedTogether';
  import AnswerMessage from './AnswerMessage.svelte';

  // On a title's page, what another account said about it that waits for an answer: MEDIA-87, 89. An extra: when it can't be read there is none.
  let { url, watched, onmarked }: { url: string; watched?: (item: number) => boolean; onmarked?: () => void } = $props();
  const here = location.pathname + location.search;
  const seen = watchedTogether(here);
  let gone = $state(false);
  let said = $state.raw<InboxMessage | null>(null);
  $effect(() => {
    if (session.mode !== 'login') return;
    if (seen) readAbout(here).catch(() => {});
    get<InboxMessage | undefined>(`/api/messages/recommended?url=${encodeURIComponent(url)}`).then((m) => (said = m ?? null)).catch(() => {});
  });
  const done = () => { said = null; loadUnread().catch(() => {}); };
</script>

{#if seen && !gone && !watched?.(seen.item)}
  <div class="card said"><p>You watched this together. Mark it as watched for you too?</p>
    <AnswerMessage of={{ id: 0, url: here }} ondone={() => { gone = true; onmarked?.(); done(); }} /></div>
{/if}
{#if said}
  <div class="card said"><p><strong>{said.title}</strong>{#if said.body}<br />{said.body}{/if}</p> <AnswerMessage of={said} ondone={done} /></div>
{/if}

<style>
  .said { display: flex; flex-wrap: wrap; align-items: center; justify-content: space-between; gap: 0.5rem 1rem; overflow-wrap: anywhere; }
  p { margin: 0; }
</style>
