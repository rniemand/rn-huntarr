<script lang="ts">
  import { get, message } from '../lib/api';
  import { poller } from '../lib/poll';
  import { clock } from '../lib/scrub.svelte';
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

  const states: Record<string, string> = { playing: 'Playing', paused: 'Paused', buffering: 'Buffering' };
  const percent = (s: Stream) => (s.duration > 0 ? Math.min(100, (100 * s.position) / s.duration) : 0);
</script>

{#if now?.streams.length}
  <section class="card instance" aria-label="Playing on Plex">
    {#if home}<h2>Playing on Plex</h2>{/if}
    <ul>
      {#each now.streams as s (s.id)}
        <li>
          {#if s.picture}<img src={`/api/plex/playing/${s.picture}`} alt="" class:square={s.kind === 'track'} />{:else}<span class="none"></span>{/if}
          <div>
            <strong>{s.title}</strong>
            {#if s.detail}<span class="muted small">{s.detail}</span>{/if}
            <span class="small">{s.user}{#if s.player}{' '}<span class="muted">on {s.player}</span>{/if}</span>
            {#if s.duration > 0}<div class="bar"><span style={`width: ${percent(s)}%`}></span></div>{/if}
            <span class="muted small">{states[s.state] ?? 'Playing'}{#if s.duration > 0}{' '}{clock(s.position)} of {clock(s.duration)}{/if} · {s.how}{#if s.remote}{' '}· Away from home{/if}</span>
          </div>
        </li>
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
</style>
