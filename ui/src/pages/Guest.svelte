<script lang="ts">
  import { ApiError, message, post } from '../lib/api';
  import { inviteToken } from '../lib/invite';
  import { poller } from '../lib/poll';

  // PLAY-51: what a guest's phone opens: search the host's music and add songs to what plays there. Nobody is signed in here.
  interface View { host: string; here: boolean; title: string | null; artist: string | null; next: string[] }
  interface Hit { instance_id: string; track_id: number; title: string; artist: string; album: string }
  const nameKey = 'rn-huntarr.guest-name';
  let code = $state(inviteToken(location.hash));
  let view = $state.raw<View | null>(null);
  let over = $state('');
  let error = $state('');
  let name = $state(localStorage.getItem(nameKey) ?? '');
  let text = $state('');
  let hits = $state.raw<Hit[]>([]);
  let searched = $state('');
  let complete = $state(true);
  let searching = $state(false);
  let said = $state<Record<string, { ok: boolean; text: string }>>({});
  const idOf = (h: Hit) => `${h.instance_id}/${h.track_id}`;
  const gone = (e: unknown) => { if (e instanceof ApiError && e.status === 404) over = e.message; };

  $effect(() => {
    const of = code;
    [view, over, error] = [null, '', ''];
    return poller(async () => {
      if (over) return;
      try {
        const v = await post<View>('/api/guest', { code: of });
        if (of === code) [view, error] = [v, ''];
      } catch (e) {
        gone(e);
        error = message(e);
      }
    }, 8000).start();
  });
  $effect(() => {
    const q = text.trim();
    if (q.length < 2) return void ([hits, searched, searching] = [[], '', false]);
    let stale = false;
    searching = true;
    const look = async () => {
      try {
        const r = await post<{ songs: Hit[]; complete: boolean }>('/api/guest/songs', { code, q });
        if (stale) return;
        [hits, complete, searched, error, said, searching] = [r.songs, r.complete, q, '', {}, false];
        if (!r.complete) timer = setTimeout(look, 3000); // the host's music is still being read
      } catch (e) {
        if (stale) return;
        gone(e);
        [error, searching] = [message(e), false];
      }
    };
    let timer = setTimeout(look, 350);
    return () => { stale = true; clearTimeout(timer); };
  });
  async function add(h: Hit) {
    said[idOf(h)] = { ok: true, text: 'Adding…' };
    try {
      localStorage.setItem(nameKey, name.trim());
      await post('/api/guest/add', { code, instance_id: h.instance_id, track_id: h.track_id, name: name.trim() });
      said[idOf(h)] = { ok: true, text: 'Added' };
    } catch (e) {
      said[idOf(h)] = { ok: false, text: message(e) };
    }
  }
</script>

<svelte:window onhashchange={() => (code = inviteToken(location.hash))} />
<svelte:head><title>Add songs</title></svelte:head>

<main>
  <h1>Add songs</h1>
  {#if over}
    <p role="alert">{over}</p>
  {:else if !view}
    {#if error}<p class="error" role="alert">{error}</p>{:else}<p role="status">Loading…</p>{/if}
  {:else}
    <section class="card">
      <p class="muted small">{view.here ? `At ${view.host}'s now` : `${view.host}'s player is closed or has no connection. What you add plays once it is back.`}</p>
      {#if view.title}<p><strong>{view.title}</strong>{#if view.artist}<span class="muted">{' '}· {view.artist}</span>{/if}</p>{:else}<p>Nothing plays yet. Add the first song.</p>{/if}
      {#if view.next.length}<details><summary>Next</summary><ol>{#each view.next as n, i (i)}<li>{n}</li>{/each}</ol></details>{/if}
    </section>
    <label>Your name, if you like <input bind:value={name} maxlength="30" autocomplete="given-name" /></label>
    <label>Find a song <input type="search" bind:value={text} maxlength="200" placeholder="Song, artist or album" autocomplete="off" /></label>
    {#if error}<p class="error" role="alert">{error}</p>{/if}
    <p class="small muted" role="status">{searching ? 'Searching…' : searched && !hits.length ? (complete ? 'No song matches.' : 'Nothing yet: the music is still being read.') : ''}</p>
    <ul>
      {#each hits as h (idOf(h))}
        {@const s = said[idOf(h)]}
        <li>
          <span class="what"><strong>{h.title}</strong><span class="muted small">{h.artist} · {h.album}</span>{#if s && !s.ok}<span class="error small" role="alert">{s.text}</span>{/if}</span>
          {#if s?.ok}<span role="status">{s.text}</span>{:else}<button type="button" class="primary" aria-label={`Add ${h.title} by ${h.artist}`} onclick={() => add(h)}>Add</button>{/if}
        </li>
      {/each}
    </ul>
  {/if}
</main>

<style>
  main { display: grid; align-content: start; gap: 0.9rem; max-width: 36rem; margin: 0 auto; padding: 1rem; }
  h1, p { margin: 0; }
  section { display: grid; gap: 0.4rem; overflow-wrap: anywhere; }
  summary { min-height: 2rem; cursor: pointer; }
  label { display: grid; gap: 0.3rem; }
  label input { min-height: 44px; font-size: 1rem; }
  ul { list-style: none; margin: 0; padding: 0; }
  li { overflow-wrap: anywhere; }
  ul li { display: flex; align-items: center; justify-content: space-between; gap: 0.75rem; padding: 0.6rem 0; border-top: 1px solid var(--border); }
  .what { display: grid; min-width: 0; }
  li button { min-height: 44px; min-width: 4rem; }
</style>
