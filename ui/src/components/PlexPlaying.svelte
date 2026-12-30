<script lang="ts">
  import { get, message } from '../lib/api';
  import { poller } from '../lib/poll';
  import { clock } from '../lib/scrub.svelte';
  import { tip } from '../lib/tooltip';
  import LoadError from './LoadError.svelte';

  // PLEX-17/18: what is playing on Plex. On Home only while someone plays something.
  let { home = false }: { home?: boolean } = $props();
  interface Stream {
    id: string; kind: 'movie' | 'episode' | 'track' | 'other'; title: string; detail: string; user: string; player: string; state: string;
    position: number; duration: number; remote: boolean; how: string; picture: string | null;
  }
  let now = $state<{ connected: boolean; error: string | null; streams: Stream[] } | null>(null);
  let error = $state('');

  async function load() {
    try {
      now = await get('/api/plex/playing');
      error = '';
    } catch (e) {
      error = message(e);
    }
  }
  const poll = poller(load, () => (now?.connected === false ? 60_000 : 10_000));
  poll.run();
  $effect(() => poll.start());

  // PLEX-20: on Home it folds to a small picture and the progress of each.
  const foldKey = 'rn-huntarr.home.plex-collapsed';
  let folded = $state(localStorage.getItem(foldKey) === 'true');
  const collapsed = $derived(home && folded);
  function toggle() {
    folded = !folded;
    localStorage.setItem(foldKey, String(folded));
  }

  const states: Record<string, string> = { playing: 'Playing', paused: 'Paused', buffering: 'Buffering' };
  const percent = (s: Stream) => (s.duration > 0 ? Math.min(100, (100 * s.position) / s.duration) : 0);
  const summary = (s: Stream) => [s.title, s.detail, s.player ? `${s.user} on ${s.player}` : s.user, states[s.state] ?? 'Playing'].filter(Boolean).join(' · ');
</script>

{#snippet picture(s: Stream)}
  {#if s.picture}<img src={`/api/plex/playing/${s.picture}`} alt="" class:square={s.kind === 'track'} />{:else}<span class="none"></span>{/if}
{/snippet}
{#snippet progress(s: Stream)}<div class="bar"><span style={`width: ${percent(s)}%`}></span></div>{/snippet}

{#if now?.streams.length}
  <section class="card instance" class:collapsed aria-label="Playing on Plex">
    {#if home}
      <h2><button type="button" class="fold" aria-label="Playing on Plex" aria-expanded={!collapsed} onclick={toggle}><span class="chev" aria-hidden="true"></span>{#if !collapsed}Playing on Plex{/if}</button></h2>
    {/if}
    <ul>
      {#each now.streams as s (s.id)}
        {#if collapsed}
        <li aria-label={`${summary(s)}${s.duration > 0 ? ` · ${Math.round(percent(s))}%` : ''}`} use:tip={summary(s)}>
          {@render picture(s)}
          {#if s.duration > 0}{@render progress(s)}{/if}
        </li>
        {:else}
        <li>
          {@render picture(s)}
          <div>
            <strong>{s.title}</strong>
            {#if s.detail}<span class="muted small">{s.detail}</span>{/if}
            <span class="small">{s.user}{#if s.player}{' '}<span class="muted">on {s.player}</span>{/if}</span>
            {#if s.duration > 0}{@render progress(s)}{/if}
            <span class="muted small">{states[s.state] ?? 'Playing'}{#if s.duration > 0}{' '}{clock(s.position)} of {clock(s.duration)}{/if} · {s.how}{#if s.remote}{' '}· Away from home{/if}</span>
          </div>
        </li>
        {/if}
      {/each}
    </ul>
    {#if now.error && !home}<p class="error small">{now.error} This is what was playing a moment ago.</p>{/if}
  </section>
{:else if !home}
  <section class="card instance">
    {#if error && !now}<LoadError text={error} retry={load} />
    {:else if !now}<div class="skeleton" role="status" aria-label="Loading"></div>
    {:else if !now.connected}<p class="muted">Connect Plex first, on the Connection tab.</p>
    {:else if now.error}<LoadError small text={now.error} retry={load} />
    {:else}<p class="muted">Nobody is playing anything on Plex.</p>{/if}
  </section>
{/if}

<style>
  h2 { margin-bottom: 0.75rem; }
  ul { list-style: none; margin: 0; padding: 0; display: grid; grid-template-columns: repeat(auto-fill, minmax(min(20rem, 100%), 1fr)); gap: 1rem; }
  li { display: flex; gap: 0.75rem; min-width: 0; }
  li > div { flex: 1; min-width: 0; }
  strong, li > div > .small { display: block; overflow-wrap: anywhere; }
  img, .none { width: 3.5rem; height: 5.25rem; flex: none; object-fit: cover; border-radius: var(--radius-sm); background: var(--panel-2); }
  .square { height: 3.5rem; }
  .fold { display: flex; align-items: center; justify-content: flex-start; gap: 0.6rem; width: 100%; padding: 0; border: none; background: none; color: inherit; font: inherit; text-align: left; cursor: pointer; }
  .fold:hover { background: none; }
  .chev { flex: none; width: 0.5rem; height: 0.5rem; margin-left: 0.15rem; border: solid var(--muted); border-width: 0 1.5px 1.5px 0;
    transform: translateY(-2px) rotate(45deg); transition: transform var(--ease); }
  .fold[aria-expanded='false'] .chev { transform: rotate(-45deg); }
  .collapsed { display: flex; align-items: center; gap: 0.75rem; padding: 0.4rem 1.25rem; }
  .collapsed h2 { margin: 0; }
  .collapsed .fold { width: 2rem; height: 2rem; }
  .collapsed ul { flex: 1; min-width: 0; display: flex; flex-wrap: wrap; gap: 0.4rem 1.25rem; }
  .collapsed li { align-items: center; gap: 0.5rem; }
  .collapsed :is(img, .none) { width: 1.5rem; height: 2.25rem; }
  .collapsed .square { height: 1.5rem; }
  .collapsed li > .bar { flex: none; width: 5rem; height: 0.5rem; margin: 0; }
</style>
