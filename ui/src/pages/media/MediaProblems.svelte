<script lang="ts">
  import { untrack } from 'svelte';
  import { SvelteSet } from 'svelte/reactivity';
  import { api, message, post } from '../../lib/api';
  import * as icons from '../../lib/icons';
  import { onDay } from '../../lib/media';
  import { poller } from '../../lib/poll';
  import { filterProblems, isOpen, kindText, loadProblems, nameOf, problems, unseen, type Problem } from '../../lib/problems.svelte';
  import { session } from '../../lib/session.svelte';
  import { toast } from '../../lib/toast.svelte';
  import IconButton from '../../components/IconButton.svelte';
  import LoadError from '../../components/LoadError.svelte';
  import MediaHeader from '../../components/media/MediaHeader.svelte';
  import Modal from '../../components/Modal.svelte';
  import Who from '../../components/Who.svelte';

  // PROB-02..04: a user's reports with their answers; for an admin everyone's, with the way to each title's files.
  const admin = session.role === 'admin';
  let error = $state('');
  const failed = (e: unknown) => toast(message(e), false);
  const load = () => loadProblems().then(() => (error = '')).catch((e) => (problems.list ? failed(e) : (error = message(e))));
  const poll = poller(load, 30000);
  $effect(() => { void poll.run(); return poll.start(); });
  const fresh = $derived(unseen(problems.list ?? []).length); // they are on the screen now
  $effect(() => {
    if (!fresh) return;
    untrack(() => { for (const p of problems.list ?? []) if (p.new) written.add(p.id); });
    post('/api/media/problems/seen').then(loadProblems).catch(() => {});
  });
  // PROB-08
  const written = new SvelteSet<number>(); // whose new messages this page shows: marked until it is left
  let writing = $state<number | null>(null);
  let text = $state('');
  async function send(e: SubmitEvent, p: Problem) {
    e.preventDefault();
    if (await run(p, () => post(`/api/media/problems/${p.id}/messages`, { text }), 'Sent.')) [writing, text] = [null, ''];
  }

  const list = $derived([...(problems.list ?? [])].sort((a, b) => Number(isOpen(b)) - Number(isOpen(a)))); // else the newest first, as they come
  let search = $state(''); // PROB-10
  let status = $state('');
  const many = $derived(list.length > 5 || !!search || !!status);
  const shown = $derived(filterProblems(list, search, status));
  let working = $state<number | null>(null);
  let solving = $state<Problem | null>(null);
  let answer = $state('');
  let replacing = $state<Problem | null>(null); // PROB-05
  async function replace(p: Problem) {
    working = p.id;
    try {
      const { blocked } = await post<{ blocked: boolean }>(`/api/media/problems/${p.id}/replace`);
      toast(`Looking for another release of ${nameOf(p)}.${blocked ? '' : ' Which release the file came from isn\'t known, so it may come back.'}`);
      replacing = null;
    } catch (e) {
      failed(e);
    } finally {
      working = null;
      await load();
    }
  }
  async function run(p: Problem, what: () => Promise<unknown>, done: string, undo?: () => unknown) {
    working = p.id;
    try {
      await what();
      toast(done, true, undo && { label: 'Undo', run: undo });
      solving = null;
      await load();
      return true;
    } catch (e) {
      failed(e);
    } finally {
      working = null;
    }
  }
  const page = (p: Problem) => p.type === 'music' ? `/media/music/${p.instance_id}/${p.season}/${p.media_id}` : `/media/${p.type}/${p.instance_id}/${p.media_id}${p.type === 'show' ? `/${p.season}` : ''}`;
  const apps = { movie: ['Radarr', icons.film], show: ['Sonarr', icons.tv], music: ['Lidarr', icons.music] };
  const files = (p: Problem) => p.type === 'music' ? `/lidarr/${p.instance_id}/${p.season}/${p.media_id}` : `/${p.type === 'movie' ? 'radarr' : 'sonarr'}/${p.instance_id}/${p.media_id}${p.type === 'show' ? `/${p.season}` : ''}`;
</script>

<MediaHeader>
  <h1>Problems</h1>
  <p class="muted">{admin ? 'What users say is wrong. Get another release, or fix it in the library and mark it solved. They hear of it either way.'
    : 'What you reported, and what came of it. Report a problem on a movie’s or an album’s page, beside an episode, or in a song’s menu.'}</p>
  {#if error}
    <LoadError text={error} retry={load} />
  {:else if !problems.list}
    <div class="skeleton" role="status" aria-label="Loading"></div>
  {:else if !list.length}
    <p class="muted">Nothing is reported.</p>
  {:else}
    {#if many}
      <div class="tools">
        <input type="search" class="small" bind:value={search} placeholder={admin ? 'Search title or person' : 'Search title'} aria-label={admin ? 'Search the problems by title or person' : 'Search your reports by title'} />
        <select class="small" aria-label="Status" bind:value={status}><option value="">Open and solved</option><option value="open">Open</option><option value="solved">Solved</option></select>
      </div>
      {#if !shown.length}<p class="muted" role="status">No problems match. <button type="button" class="link" onclick={() => ([search, status] = ['', ''])}>Show all</button></p>{/if}
    {/if}
    <ul>
      {#each shown as p (p.id)}
        <li>
          <div class="what">
            <a class="title" href={page(p)}>{nameOf(p)}</a>
            <span>{kindText(p.kind, p.type)}{#if p.note}: “{p.note}”{/if}</span>
            <span class="muted small">{#if admin}<Who name={p.username} /> · {/if}{onDay(p.created_at)}</span>
            {#if isOpen(p)}<span class="badge warn">{p.replacing ? 'Another release is looked for' : 'Open'}</span>{:else}<span class="badge good">Solved {onDay(p.solved_at!)}</span>{/if}
            {#if p.answer}<span class="small">“{p.answer}”</span>{/if}
          </div>
          <div class="acts">
          {#if isOpen(p) && writing !== p.id}<button type="button" aria-label={`Write about ${nameOf(p)}`} onclick={() => ([writing, text] = [p.id, ''])}>{p.messages.length ? 'Answer' : admin && !p.mine ? 'Ask' : 'Add something'}</button>{/if}
          {#if admin && isOpen(p)}
            <IconButton labelled sameTab icon={apps[p.type][1]} href={files(p)} label={`Open ${nameOf(p)} in the ${apps[p.type][0]} library`} text="Its files" />
            {#if !p.replacing && p.type !== 'music'}<button type="button" disabled={working !== null} aria-label={`Get another release of ${nameOf(p)}`} onclick={() => (replacing = p)}>Get another release</button>{/if}
            <button type="button" class="primary" disabled={working !== null} aria-label={`Mark the problem with ${nameOf(p)} as solved`} onclick={() => { [solving, answer] = [p, '']; }}>Solved</button>
          {/if}
          {#if !isOpen(p) || p.mine}
            <IconButton plain icon={icons.clear} disabled={working !== null} label={`${isOpen(p) ? 'Take back' : 'Remove'} the report about ${nameOf(p)}`}
              onclick={() => void run(p, () => api('DELETE', `/api/media/problems/${p.id}`), `${isOpen(p) ? 'Took back' : 'Removed'} the report about ${nameOf(p)}.`,
                () => post(`/api/media/problems/${p.id}/restore`).then(load).catch(failed))} /><!-- PROB-06 -->
          {/if}
          </div>
          {#if p.messages.length || writing === p.id}
            <div class="talk">
              {#if p.messages.length}
                <ol aria-label={`Messages about ${nameOf(p)}`}>
                  {#each p.messages as m, i (i)}<li class:mine={m.mine}><span class="muted small">{#if m.mine}You{:else}<Who name={m.username} />{/if} · {onDay(m.at)}{#if !m.mine && written.has(p.id) && i === p.messages.length - 1}{' '}<span class="badge good">New</span>{/if}</span><span>{m.text}</span></li>{/each}
                </ol>
              {/if}
              {#if writing === p.id}
                <form onsubmit={(e) => send(e, p)}>
                  <!-- svelte-ignore a11y_autofocus -->
                  <input bind:value={text} maxlength="500" required autofocus aria-label={`A message about ${nameOf(p)}`} placeholder={admin && !p.mine ? 'Which language do you need?' : 'It is the English subtitles'} />
                  <button class="primary" disabled={working !== null || !text.trim()}>Send</button> <button type="button" onclick={() => (writing = null)}>Cancel</button>
                </form>
              {/if}
            </div>
          {/if}
        </li>
      {/each}
    </ul>
  {/if}
</MediaHeader>

<Modal bind:open={() => solving !== null, (v) => { if (!v) solving = null; }} title={solving ? `Solved: ${nameOf(solving)}` : 'Solved'}>
  <form onsubmit={(e) => { e.preventDefault(); const p = solving!; void run(p, () => post(`/api/media/problems/${p.id}/solve`, { answer }), `Marked ${nameOf(p)} as solved.`); }}>
    <label>What you did (they see this; you can leave it out)<input bind:value={answer} maxlength="500" placeholder="Replaced it with another release" /></label>
    <p class="muted small">Everyone who reported the same about it hears of it.</p>
    <div class="buttons"><button type="button" onclick={() => (solving = null)}>Cancel</button> <button class="primary" disabled={working !== null}>Mark as solved</button></div>
  </form>
</Modal>

<Modal bind:open={() => replacing !== null, (v) => { if (!v) replacing = null; }} title="Get another release">
  {#if replacing}
    {@const p = replacing}
    <p>Delete the file of <strong>{nameOf(p)}</strong> and look for another release? The release it came from is blocked, so it isn't downloaded again.</p>
    <p class="muted small">The file can't be brought back. Until another one is found there is nothing to play. The report closes by itself then, and whoever reported it hears of it.</p>
    <div class="buttons"><button type="button" onclick={() => (replacing = null)}>Cancel</button> <button type="button" class="danger" disabled={working !== null} onclick={() => replace(p)}>{working !== null ? 'Deleting…' : 'Delete and search'}</button></div>
  {/if}
</Modal>

<style>
  ul { list-style: none; margin: 0; padding: 0; max-width: 60rem; }
  li { display: flex; flex-wrap: wrap; align-items: center; gap: 0.5rem 0.75rem; padding: 0.75rem 0; border-bottom: 1px solid var(--border); }
  .what { flex: 1 1 16rem; min-width: 0; display: grid; justify-items: start; gap: 0.15rem; overflow-wrap: anywhere; }
  .title { font-weight: 600; color: inherit; }
  .acts { display: flex; flex-wrap: wrap; align-items: center; justify-content: flex-end; gap: 0.5rem; margin-left: auto; } /* on a phone they go below together */
  .talk { flex-basis: 100%; min-width: 0; padding-left: 0.75rem; border-left: 2px solid var(--border); }
  .talk ol { list-style: none; margin: 0; padding: 0; display: grid; gap: 0.4rem; }
  .talk li { display: grid; gap: 0.1rem; padding: 0; border: 0; overflow-wrap: anywhere; }
  .talk form { flex-flow: row wrap; gap: 0.5rem; margin-top: 0.5rem; max-width: 40rem; }
  .talk input { flex: 1 1 12rem; min-width: 0; }
  form label { display: flex; flex-direction: column; gap: 0.2rem; }
  .buttons { display: flex; justify-content: flex-end; gap: 0.5rem; margin-top: 0.5rem; }
</style>
