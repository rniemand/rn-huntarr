<script lang="ts">
  import { untrack } from 'svelte';
  import { api, ApiError, get, message, post } from '../../lib/api';
  import * as icons from '../../lib/icons';
  import { lasts, lengths, type MediaTitle } from '../../lib/media';
  import { poller } from '../../lib/poll';
  import { navigate } from '../../lib/router.svelte';
  import { swipe } from '../../lib/swipe';
  import { names } from '../../lib/together';
  import { titles as library } from '../../lib/titles.svelte';
  import { toast } from '../../lib/toast.svelte';
  import IconButton from '../../components/IconButton.svelte';
  import Who from '../../components/Who.svelte';
  import InvitePeople from '../../components/media/InvitePeople.svelte';
  import MediaHeader from '../../components/media/MediaHeader.svelte';
  import PlanNight from '../../components/media/PlanNight.svelte';
  import ShareTitle from '../../components/media/ShareTitle.svelte';

  // MEDIA-77: choosing something to watch with others, each on their own device: the first title everybody says yes to.
  type Card = Pick<MediaTitle, 'kind' | 'instance_id' | 'id' | 'title' | 'year' | 'poster' | 'runtime' | 'rating' | 'genres'>;
  interface State { code: string; kind: 'movie' | 'show'; cards: number; members: { name: string; voted: number; done: boolean }[]; match: Card | null; best: { card: Card; yes: number }[]; watch: string | null }
  interface Joined { member: string; titles: Card[]; voted: (boolean | null)[]; state: State }

  let code = $state(new URLSearchParams(location.search).get('code') ?? '');
  let kind = $state<'movie' | 'show'>(new URLSearchParams(location.search).get('kind') === 'show' ? 'show' : 'movie');
  let unseen = $state(true);
  // MEDIA-84
  let under = $state('');
  let genre = $state('');
  const genres = $derived([...new Set((library.data?.titles ?? []).filter((t) => t.kind === kind && t.here).flatMap((t) => t.genres))].sort());
  if (!library.data) library.read.load().catch(() => {}); // only the genres to choose from
  let busy = $state(false);
  let member = '';
  let titles = $state.raw<Card[]>([]);
  let said = $state.raw<Record<string, boolean>>({});
  let now = $state.raw<State | null>(null);
  let rooms = $state.raw<State[]>([]);
  const key = (c: Pick<Card, 'instance_id' | 'id'>) => `${c.instance_id}/${c.id}`;
  const left = $derived(titles.filter((t) => !(key(t) in said)));
  const card = $derived(left[0]);
  const facts = (c: Card) => [c.year || null, lasts(c.runtime), c.rating && `★ ${Math.round(c.rating * 10) / 10}`, c.genres.slice(0, 3).join(', ')].filter(Boolean).join(' · ');
  const link = (c: Card) => `/media/${c.kind}/${c.instance_id}/${c.id}`;
  const others = $derived(now ? now.members.length - 1 : 0);
  const memberKey = (c: string) => `rnh-pick-${c}`; // in this tab: a reload goes on as the same one

  const failed = (e: unknown) => {
    if (!(e instanceof ApiError && e.status === 404)) return toast(message(e), false);
    leave(false);
    toast('Nobody is choosing there any more.', false);
  };
  async function join(to: string) {
    const j = await post<Joined>(`/api/media/picks/${to}/join`, { member: sessionStorage.getItem(memberKey(to)) });
    sessionStorage.setItem(memberKey(to), (member = j.member));
    [titles, now] = [j.titles, j.state];
    said = Object.fromEntries(j.titles.flatMap((t, i) => (j.voted[i] === null ? [] : [[key(t), j.voted[i]!]])));
    if (code !== to) {
      code = to;
      history.replaceState(history.state, '', `/media/pick?code=${to}`);
    }
  }
  async function enter(to: string) {
    busy = true;
    await join(to).catch(failed);
    busy = false;
  }
  async function start() {
    busy = true;
    try {
      await join((await post<State>('/api/media/picks', { kind, unseen, under: under ? Number(under) : null, genre: genre || null })).code);
    } catch (e) {
      failed(e);
    } finally {
      busy = false;
    }
  }
  function leave(tell = true) {
    if (tell && code) void api('DELETE', `/api/media/picks/${code}/members/${member}`).catch(() => {});
    sessionStorage.removeItem(memberKey(code));
    [code, now, titles, said] = ['', null, [], {}];
    history.replaceState(history.state, '', '/media/pick');
  }
  async function take(state: State) {
    if (state.cards !== now?.cards) await join(code); // somebody came who may not see all of them, or a choice was turned down
    else {
      const off = state.watch && state.watch !== now.watch; // not one from before this page opened: Back would lead there again
      now = state;
      if (off) navigate(state.watch!);
    }
  }
  // MEDIA-82: starts it for everybody here; when it runs already, this one joins
  async function together() {
    busy = true;
    try {
      const state = await post<State>(`/api/media/picks/${code}/watch`, { member, instance_id: now!.match!.instance_id, id: now!.match!.id });
      if (state.watch && state.watch === now?.watch) navigate(state.watch);
      else await take(state);
    } catch (e) {
      failed(e);
    } finally {
      busy = false;
    }
  }
  async function vote(yes: boolean) {
    const c = card;
    if (!c || now?.match) return;
    said = { ...said, [key(c)]: yes }; // the next one at once
    try {
      await take(await post<State>(`/api/media/picks/${code}/vote`, { member, instance_id: c.instance_id, id: c.id, yes }));
    } catch (e) {
      const { [key(c)]: _, ...rest } = said;
      said = rest;
      failed(e);
    }
  }
  const again = () => post<State>(`/api/media/picks/${code}/again`, { member, instance_id: now!.match!.instance_id, id: now!.match!.id }).then(take).catch(failed);

  if (untrack(() => code)) void enter(untrack(() => code));
  $effect(() => (code
    ? poller(async () => { const at = code; if (!now) return; try { const s = await get<State>(`/api/media/picks/${at}?member=${member}`); if (code === at) await take(s); } catch (e) { if (e instanceof ApiError && e.status === 404) failed(e); } }, 2000)
    : poller(() => get<State[]>('/api/media/picks').then((r) => { rooms = r; }), 5000)).start());
  function onkey(e: KeyboardEvent) {
    if (!card || now?.match || e.ctrlKey || e.metaKey || e.altKey || (e.target instanceof Element && e.target.closest('input, select, textarea, dialog'))) return;
    if (e.key !== 'ArrowLeft' && e.key !== 'ArrowRight') return;
    e.preventDefault();
    if (!e.repeat) void vote(e.key === 'ArrowRight');
  }
</script>

{#snippet picture(c: Card)}
  {#if c.poster}<img src={c.poster} alt="" />{:else}<span class="blank">{c.title}</span>{/if}
{/snippet}

<svelte:window onkeydown={onkey} />
<MediaHeader>
  <h1>Pick together</h1>
  {#if !now}
    {#each rooms as r (r.code)}
      <p class="room"><span><strong>{names(r.members.map((m) => m.name))}</strong> {r.members.length > 1 ? 'are' : 'is'} choosing a {r.kind}</span>
        <button type="button" class="primary" disabled={busy} onclick={() => enter(r.code)}>Join in</button></p>
    {/each}
    <p class="muted">Everybody says yes or no to the same titles on their own phone or computer. The first one you all like wins.</p>
    <form onsubmit={(e) => { e.preventDefault(); void start(); }}>
      <label>Choose a <select bind:value={kind} onchange={() => (under = genre = '')}><option value="movie">movie</option><option value="show">show</option></select></label>
      <select aria-label={kind === 'movie' ? 'Length' : "Length of an episode"} bind:value={under}>
        <option value="">Any length</option>
        {#each kind === 'movie' ? ['90', '100', '120'] : ['30', '60'] as l (l)}<option value={l}>{lengths[l][0]}</option>{/each}
      </select>
      <select aria-label="Genre" disabled={!genres.length} bind:value={genre}><option value="">All genres</option>{#each genres as g (g)}<option>{g}</option>{/each}</select>
      <label class="check"><input type="checkbox" bind:checked={unseen} /> Only what none of us has started</label>
      <button class="primary" disabled={busy}>Start</button>
    </form>
  {:else}
    <p class="room"><span role="status">{#if others}<span class="here">{#each now.members as m, i (i)}<Who name={m.name} />{/each}</span>{:else}Waiting for somebody to join: they open My Media and press <strong>Join in</strong>, or use your link.{/if}</span>
      <ShareTitle path={`/media/pick?code=${code}`} title="this choice" />
      {#if !now.match}<InvitePeople what="pick" {code} />{/if}
      <button type="button" onclick={() => leave()}>Leave</button></p>
    {#if now.match}
      <div class="won" role="status">
        <a href={link(now.match)}>{@render picture(now.match)}</a>
        <div><p>You all like</p><h2>{now.match.title}</h2><p class="muted">{facts(now.match)}</p>
          <div class="actions">{#if others}<IconButton labelled tone="primary" icon={icons.users} disabled={busy} label={`Watch ${now.match.title} together`} text="Watch together" onclick={together} />{/if}
            <IconButton labelled sameTab icon={icons.play} href={link(now.match)} label={`Open ${now.match.title}`} text="Open it" />
            <PlanNight id={now.match.instance_id} itemId={String(now.match.id)} title={now.match.title} who={now.members.map((m) => m.name)} /><button type="button" onclick={again}>Not this one, go on</button></div>
          {#if others}<p class="muted small">Watch together plays it on everybody's own device, in step. On one TV? Open it instead.</p>{/if}</div>
      </div>
    {:else if card}
      <div class="card one" use:swipe={(d) => { if (d === 'left' || d === 'right') void vote(d === 'right'); }}>
        {@render picture(card)}
        <h2 aria-live="polite">{card.title}</h2>
        <p class="muted">{facts(card)}</p>
        <div class="votes">
          <button type="button" class="no" onclick={() => vote(false)}>No</button>
          <button type="button" class="primary" onclick={() => vote(true)}>Yes</button>
        </div>
      </div>
      <p class="muted small">{left.length} to go. You can also swipe left for no and right for yes, or use the arrow keys.</p>
    {:else if now.best.length}
      <h2>Nothing you all like. These came closest:</h2>
      <ul>{#each now.best as b (key(b.card))}<li><a href={link(b.card)}>{b.card.title}</a> <span class="muted">{b.yes} of {now.members.length} said yes</span></li>{/each}</ul>
    {:else if others && now.members.every((m) => m.done)}
      <p>Nobody liked any of these. Leave, and start again for other ones.</p>
    {:else}
      <p role="status">That was all of them. {others ? `Waiting for ${names(now.members.filter((m) => !m.done).map((m) => m.name))}…` : ''}</p>
    {/if}
  {/if}
</MediaHeader>

<style>
  .room { display: flex; flex-wrap: wrap; align-items: center; gap: 0.5rem 1rem; }
  .here { display: flex; flex-wrap: wrap; gap: 0.4rem 1rem; }
  form { display: flex; flex-flow: row wrap; align-items: end; gap: 1rem; }
  form .check { min-height: 44px; }
  .one { max-width: 22rem; margin: 0 auto 0.75rem; padding: 1rem; text-align: center; touch-action: pan-y; user-select: none; }
  .one img, .one .blank { width: 100%; height: clamp(9rem, 100dvh - 33rem, 30rem); object-fit: contain; border-radius: var(--radius-sm); }
  .blank { display: grid; place-content: center; padding: 1rem; background: var(--panel-2); }
  .one h2 { margin: 0.75rem 0 0.25rem; font-size: 1.2rem; overflow-wrap: anywhere; }
  .one p { margin: 0 0 0.75rem; }
  .votes { display: flex; gap: 0.75rem; }
  .votes button { flex: 1; height: 3rem; font-size: 1.05rem; }
  .one + p { text-align: center; }
  .won { display: flex; flex-wrap: wrap; gap: 1.5rem; align-items: center; }
  .won img, .won .blank { width: 14rem; aspect-ratio: 2 / 3; object-fit: cover; border-radius: var(--radius); }
  .won h2 { margin: 0.25rem 0; font-size: 1.6rem; }
  .won p { margin: 0; }
  .won .actions + p { margin-top: 0.75rem; }
  .actions { display: flex; flex-wrap: wrap; gap: 0.6rem; margin-top: 1rem; }
</style>
