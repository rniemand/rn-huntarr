<script lang="ts">
  import { api, get, message, post, put } from '../../lib/api';
  import { formatCount } from '../../lib/count';
  import { about, playing, type MediaCard, type MediaHistory } from '../../lib/media';
  import * as icons from '../../lib/icons';
  import { monthName } from '../../lib/months';
  import { listView } from '../../lib/paged.svelte';
  import { session } from '../../lib/session.svelte';
  import { setUrlParam, urlParam } from '../../lib/url';
  import { toast } from '../../lib/toast.svelte';
  import { loadProgress, restorePlace, restorePlaces, resumeAt, sameTimeOn, saved, today } from '../../lib/watch';
  import Count from '../../components/Count.svelte';
  import IconButton from '../../components/IconButton.svelte';
  import LoadError from '../../components/LoadError.svelte';
  import MediaHeader from '../../components/media/MediaHeader.svelte';
  import MediaUnreachable from '../../components/media/MediaUnreachable.svelte';
  import Modal from '../../components/Modal.svelte';
  import Pager from '../../components/Pager.svelte';
  import ImportHistory from '../../components/media/ImportHistory.svelte';
  import Recommend from '../../components/media/Recommend.svelte';
  import WatchMark from '../../components/WatchMark.svelte';

  // MEDIA-31: what this account watched, or marked as watched, the newest first; each time it was (WATCH-56).
  let { of = null }: { of?: number | null } = $props(); // USERS-43: another account's, for an admin: only to read
  const size = 50; // the server's
  // svelte-ignore state_referenced_locally
  const view = listView(`media-history${of ?? ''}`);
  // MEDIA-110: a month from Your viewing; once, so coming back to this page finds what was chosen here since
  const from = urlParam('month');
  if (from) {
    Object.assign(view, { query: '', page: 1, kind: '', month: from });
    setUrlParam('month', null);
  }
  let kind = $state(view.kind ?? '');
  let month = $state(view.month ?? '');
  let data = $state.raw<MediaHistory | null>(null);
  let error = $state('');
  let loading = $state(false);
  let page = $state(view.page);
  let search = $state(view.query); // MEDIA-57
  let asked = 0;

  async function load(to: number) {
    const [mine, q] = [++asked, search.trim()];
    loading = true;
    try {
      await saved(); // a place just saved first, as on Home
      const read = await get<MediaHistory>(`${of === null ? '/api/media/history' : `/api/users/${of}/history`}?page=${to}${q ? `&q=${encodeURIComponent(q)}` : ''}${kind && `&kind=${kind}`}${month && `&month=${month}`}`);
      if (mine !== asked) return; // typed on since
      data = read;
      [view.query, view.page, view.kind, view.month] = [search, (page = to), kind, month];
      error = '';
      if (!data.items.length && data.total) await load(1); // it got shorter since
    } catch (e) {
      if (mine !== asked) return;
      if (data) toast(message(e), false);
      else error = message(e);
    } finally {
      if (mine === asked) loading = false;
    }
  }
  load(view.page);
  let typing: ReturnType<typeof setTimeout> | undefined;
  function typed() {
    clearTimeout(typing);
    typing = setTimeout(() => load(1), 250);
  }

  const narrowed = $derived(!!(search.trim() || kind || month));
  function everything() {
    [search, kind, month] = ['', '', ''];
    void load(1);
  }

  // MEDIA-35
  let removing = $state('');
  let clearing = $state(false);
  const key = (c: MediaCard) => `${c.instance_id}/${c.kind}/${c.id}/${c.at}`;
  const failed = (e: unknown) => toast(message(e), false);
  async function remove(c: MediaCard) {
    removing = key(c);
    try {
      const places = await loadProgress(c.instance_id, c.series_id ? String(c.series_id) : undefined);
      const was = Object.values(places).filter((p) => Date.parse(p!.updated_at!) === Date.parse(c.at) && (c.series_id || p!.item_id === c.id)).map((p): [number, typeof p] => [p!.item_id, p]);
      const gone = await api<{ items: unknown[] }>('DELETE', `/api/media/${c.instance_id}/history?${c.series_id ? `series_id=${c.series_id}` : `movie_id=${c.id}`}&at=${encodeURIComponent(c.at)}`);
      toast(`Removed ${[c.title, c.code].filter(Boolean).join(' ')} from the history.`, true, { label: 'Undo', run: () =>
        undo(c, was, gone).then(() => load(page)).catch(failed) });
      await load(page);
    } catch (e) {
      failed(e);
    } finally {
      removing = '';
    }
  }
  /** What was the last time, and what was before one. */
  async function undo(c: MediaCard, was: Parameters<typeof restorePlaces>[2], gone: { items: unknown[] }) {
    if (was.length) await (c.series_id ? restorePlaces(c.instance_id, { series_id: c.series_id }, was) : restorePlace(c.instance_id, { movie_id: c.id }, was[0][1]));
    if (gone.items.length) await put(`/api/media/${c.instance_id}/history`, gone);
  }
  // MEDIA-105
  let moving = $state.raw<MediaCard | null>(null);
  let to = $state('');
  const dayOf = (at: string) => new Date(at).toLocaleDateString('sv-SE');
  async function move(c: MediaCard) {
    removing = key(c);
    try {
      const set = (at: string, to: string) => post(`/api/media/${c.instance_id}/history/move`, { ...(c.series_id ? { series_id: c.series_id } : { movie_id: c.id }), at, to });
      const on = sameTimeOn(to, c.at);
      await set(c.at, on);
      moving = null;
      toast(`Moved ${[c.title, c.code].filter(Boolean).join(' ')} to ${new Date(on).toLocaleDateString(undefined, { day: 'numeric', month: 'long', year: 'numeric' })}.`, true, { label: 'Undo', run: () => set(on, c.at).then(() => load(page)).catch(failed) });
      await load(page);
    } catch (e) {
      failed(e);
    } finally {
      removing = '';
    }
  }
  async function clear() {
    removing = 'all';
    try {
      await api('DELETE', '/api/media/history');
      await load(1);
      clearing = false;
      toast('Cleared your history.', true, { label: 'Undo', run: () => post('/api/media/history/restore', {}).then(() => load(1)).catch(failed) }); // MEDIA-109
    } catch (e) {
      failed(e);
    } finally {
      removing = '';
    }
  }

  const day = (c: MediaCard) => new Date(c.at).toLocaleDateString(undefined, { weekday: 'long', day: 'numeric', month: 'long', year: 'numeric' });
  const days = $derived.by(() => {
    const out: [string, MediaCard[]][] = [];
    for (const c of data?.items ?? []) {
      if (out.at(-1)?.[0] === day(c)) out.at(-1)![1].push(c);
      else out.push([day(c), [c]]);
    }
    return out;
  });
  const time = (c: MediaCard) => new Date(c.at).toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' });
  const line = (c: MediaCard) => [c.kind === 'movie' ? c.year || 'Movie' : c.kind === 'episode' ? [c.code, c.episode_title].filter(Boolean).join(' · ') : c.new ? `${formatCount(c.new)} episodes` : 'Show',
    c.instance_name].filter(Boolean).join(' · ');
</script>

<MediaHeader>
  {#if of !== null}<div class="page-head"><h1>{data?.username ? `What ${data.username} watched` : 'Watch history'}</h1><a href="/users">Users</a></div>
  {:else}<div class="page-head"><h1>Watch history</h1><div class="tools"><IconButton labelled sameTab icon={icons.thumbUp} href="/media/thumbs" label="Your thumbs: what you liked, and what is not for you" text="Your thumbs" /><IconButton labelled sameTab icon={icons.playlistAdd} href="/media/moments" label="Your moments: places in videos you saved" text="Your moments" />{#if session.mode === 'login'}<IconButton labelled sameTab icon={icons.movieNight} href="/media/nights" label="Movie nights: planned and past" text="Movie nights" />{/if}<ImportHistory onimported={() => void load(1)} />{#if data && (data.total || search)}<IconButton labelled sameTab icon={icons.history} href="/media/viewing" label="Your viewing: hours, titles and genres by year" text="Your viewing" /> <button type="button" onclick={() => (clearing = true)}>Clear history</button>{/if}</div></div>{/if}
  {#if data?.seen}<p class="muted">The admins can see this list too, as your account has an age limit or a screen time.</p>{/if}
  {#if data && (data.total || narrowed)}<div class="narrowing"><input type="search" class="find" aria-label="Search the history" placeholder="Search by title" maxlength="200" bind:value={search} oninput={typed} />
    <select aria-label="Movies or shows" bind:value={kind} onchange={() => load(1)}><option value="">Movies and shows</option><option value="movie">Movies</option><option value="show">Shows</option></select>
    <select aria-label="Month" bind:value={month} onchange={() => load(1)}><option value="">Every month</option>{#if month && !data.months.includes(month)}<option value={month}>{monthName(month)}</option>{/if}{#each data.months as m (m)}<option value={m}>{monthName(m)}</option>{/each}</select></div>{/if}
  <MediaUnreachable list={data?.unreachable} />
  {#if error}
    <LoadError text={error} retry={() => load(page)} />
  {:else if !data}
    <div class="skeleton" role="status" aria-label="Loading"></div>
  {:else if !data.total}
    {#if narrowed}<p class="muted">{#if loading}Searching…{:else}Nothing watched matches. <button type="button" class="link" onclick={everything}>Show everything</button>{/if}</p>
    {:else if !data.unreachable.length}<p class="muted">Nothing watched yet.{of === null ? ' What you play, or mark as watched, shows here.' : ''}</p>{/if}
  {:else}
    {#each days as [name, cards] (name)}
      <h2>{name}</h2>
      <ul>
        {#each cards as c (key(c))}
          <li>
            <a href={about(c)}>
              {#if c.poster}<img src={c.poster} alt="" loading="lazy" />{:else}<span class="blank"></span>{/if}
              <span class="what">
                <span class="title">{c.title}</span>
                <span class="muted small">{line(c)}</span>
                <WatchMark progress={{ item_id: c.id, position: c.position, duration: c.duration, watched: c.watched }} />
              </span>
            </a>
            <time class="muted small" datetime={c.at}>{time(c)}</time>
            {#if of === null}{#if c.kind !== 'show'}<IconButton plain sameTab icon={icons.play} href={playing(c)} label={`${resumeAt(c) ? 'Resume' : 'Play'} ${[c.title, c.code].filter(Boolean).join(' ')}`} />{/if}
            {#if c.kind !== 'show' && c.watched}<Recommend together plain id={c.instance_id} itemId={String(c.id)} title={[c.title, c.code].filter(Boolean).join(' ')} />{/if}
            {#if c.watched || c.kind === 'show'}<IconButton plain icon={icons.calendar} disabled={removing !== ''} label={`Change the day you watched ${[c.title, c.code].filter(Boolean).join(' ')}`} onclick={() => ([moving, to] = [c, dayOf(c.at)])} />{/if}
            <IconButton plain icon={icons.clear} busy={removing === key(c)} disabled={removing !== ''} label={`Remove ${[c.title, c.code].filter(Boolean).join(' ')} from the history`} onclick={() => remove(c)} />{/if}
          </li>
        {/each}
      </ul>
    {/each}
    <p class="muted small"><Count n={data.total} /> {data.total === 1 ? 'entry' : 'entries'}. Each time something was watched is an entry; what was marked together is one.{of === null ? ' Removing the only one of a title marks it as not watched.' : ' What was removed from the history isn’t here.'}</p>
    {#if data.total > size}<Pager {page} pages={Math.ceil(data.total / size)} onpage={load} disabled={loading} />{/if}
  {/if}
</MediaHeader>

<Modal bind:open={clearing} title="Clear history">
  <p>Forget everything you watched? No movie or episode is marked as watched any more, Continue watching starts empty, and so does Your viewing. You can undo it right after.</p>
  <div class="buttons">
    <button type="button" onclick={() => (clearing = false)}>Cancel</button>
    <button type="button" class="danger" disabled={removing !== ''} onclick={clear}>Clear history</button>
  </div>
</Modal>

<Modal bind:open={() => moving !== null, (v) => { if (!v) moving = null; }} title={`When did you watch ${moving?.title ?? ''}?`}>
  <form onsubmit={(e) => { e.preventDefault(); if (moving) void move(moving); }}>
    <label>Day <input type="date" bind:value={to} max={today()} min="1900-01-01" required /></label>
    <div class="buttons"><button type="button" onclick={() => (moving = null)}>Cancel</button> <button class="primary" disabled={removing !== '' || !to || (moving !== null && to === dayOf(moving.at))}>Save</button></div>
  </form>
</Modal>

<style>
  .narrowing { display: flex; flex-wrap: wrap; gap: 0.5rem; }
  .narrowing select { width: auto; }
  .find { flex: 1 1 14rem; max-width: 25rem; }
  h2 { margin: 1.25rem 0 0.4rem; font-size: 1rem; }
  ul { list-style: none; margin: 0; padding: 0; max-width: 50rem; }
  li { display: flex; flex-wrap: wrap; /* UI-84: large text on a phone */ justify-content: flex-end; align-items: center; gap: 0.75rem; padding: 0.4rem 0; border-bottom: 1px solid var(--border); }
  li a { flex: 1 1 8rem; min-width: 0; display: flex; align-items: center; gap: 0.75rem; color: inherit; text-decoration: none; }
  li :global(.icon-btn) { flex: none; }
  img, .blank { flex: none; width: 2.75rem; aspect-ratio: 2 / 3; object-fit: cover; border-radius: var(--radius-sm); background: var(--panel-2); }
  .what { flex: 1; min-width: 0; display: flex; flex-direction: column; align-items: flex-start; gap: 0.1rem; overflow-wrap: anywhere; }
  .title { font-weight: 600; }
  @media not ((hover: none) and (pointer: coarse)) { a:hover .title { color: var(--accent); } }
  time { white-space: nowrap; }
  .buttons { display: flex; justify-content: flex-end; gap: 0.5rem; margin-top: 1rem; }
</style>
