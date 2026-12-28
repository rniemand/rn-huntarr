<script lang="ts">
  import { tick } from 'svelte';
  import { api, get, message, put } from '../../lib/api';
  import * as icons from '../../lib/icons';
  import { about, first, keyOf, near, nearDay, onDay, playing, upNext, type AlbumCard, type MediaCard, type MediaTitle } from '../../lib/media';
  import { poller } from '../../lib/poll';
  import { albums, loadSources, sources } from '../../lib/titles.svelte';
  import { session } from '../../lib/session.svelte';
  import { spoilers } from '../../lib/spoilers.svelte';
  import { because, home } from '../../lib/titles.svelte';
  import { linkTo, names, type RoomState } from '../../lib/together';
  import { toast } from '../../lib/toast.svelte';
  import { loadProgress, restorePlace, resumeAt, saved, type ScreenTime } from '../../lib/watch';
  import Elsewhere from '../../components/Elsewhere.svelte';
  import AskTime from '../../components/media/AskTime.svelte';
  import IconButton from '../../components/IconButton.svelte';
  import LoadError from '../../components/LoadError.svelte';
  import MediaHeader from '../../components/media/MediaHeader.svelte';
  import MediaHero from '../../components/media/MediaHero.svelte';
  import MediaRow from '../../components/media/MediaRow.svelte';
  import MediaUnreachable from '../../components/media/MediaUnreachable.svelte';
  import HomeRows from '../../components/media/HomeRows.svelte';
  import { loadNights, nights, timeOf, toTell, whenOf } from '../../lib/nights.svelte';
  import { rows } from '../../lib/homeRows.svelte';
  import { isSeason, yearOf } from '../../lib/year';
  import WideCard from '../../components/media/WideCard.svelte';
  import Story from '../../components/media/Story.svelte';
  import PosterTile from '../../components/PosterTile.svelte';
  import { formatCount } from '../../lib/count';
  import InstallApp from '../../components/InstallApp.svelte';

  // MEDIA-05..08: what to go on with, and what's new.
  const data = $derived(home.data);
  let error = $state('');
  $effect(() => {
    // a place just saved first, so the page the player closes to has it
    saved().then(() => home.read.load()).catch((e) => (home.data ? toast(message(e), false) : (error = message(e))));
    saved().then(() => because.read.load()).catch(() => {}); // MEDIA-37: an extra: Home is whole without it
  });

  // MEDIA-71: the albums played last, or without any the newest
  $effect(() => {
    loadSources().then(() => { if (sources.list!.some((s) => s.app === 'lidarr')) return albums.read.load(); }).catch(() => {});
  });
  const listened = $derived(albums.data?.recent.length ? albums.data.recent : (albums.data?.added ?? []));
  // USERS-38
  let screen = $state<ScreenTime | null>(null);
  $effect(() => (session.screenTime ? poller(() => get<ScreenTime>('/api/media/screen-time').then((s) => (screen = s)), 60_000).start() : undefined));
  const time = (seconds: number) => { const m = Math.ceil(seconds / 60); return [m >= 60 && `${Math.floor(m / 60)} h`, m % 60 && `${m % 60} min`].filter(Boolean).join(' '); };

  // MEDIA-95
  const yearNow = yearOf(new Date());
  const yearKey = 'rn-huntarr.year-seen'; // follows the account (UI-24)
  let telling = $state(isSeason(new Date()) && localStorage.getItem(yearKey) !== String(yearNow));

  let rooms = $state.raw<RoomState[]>([]); // WATCH-45
  $effect(() => poller(() => get<RoomState[]>('/api/watch-together').then((r) => (rooms = r)), 30_000).start());
  let picks = $state.raw<{ code: string; kind: string; members: { name: string }[] }[]>([]); // MEDIA-77
  $effect(() => poller(() => get<typeof picks>('/api/media/picks').then((r) => { picks = r; }), 15_000).start());

  $effect(() => poller(loadNights, 60_000).start()); // MEDIA-99

  // MEDIA-49: coming back to the app or tab reads the rows again; nothing moves while someone is looking
  $effect(() => {
    let read = Date.now();
    const back = () => {
      if (document.hidden || Date.now() - read < 60_000) return;
      read = Date.now();
      home.read.load().catch(() => {}); // the rows stay; the connection banner says when RnHuntarr is away
      because.read.load().catch(() => {});
    };
    document.addEventListener('visibilitychange', back);
    return () => document.removeEventListener('visibilitychange', back);
  });

  const hero = $derived(data && first(data));
  // MEDIA-06
  let removing = $state('');
  async function remove(c: MediaCard) {
    removing = key(c);
    const at = data!.continue.indexOf(c);
    try {
      await api('DELETE', `/api/media/${c.instance_id}/continue/${c.series_id || c.id}`);
      // MEDIA-23
      toast(`Removed ${c.title} from Continue watching.`, true, { label: 'Undo', run: () =>
        put(`/api/media/${c.instance_id}/continue/${c.series_id || c.id}`).then(() => home.read.load()).catch((e) => toast(message(e), false)) });
      if (home.data) home.data = { ...home.data, continue: home.data.continue.filter((x) => key(x) !== key(c)) };
      await tick();
      // the button is gone: the keyboard goes on with the card that took its place
      const links = document.querySelectorAll<HTMLElement>('.remove > .icon-btn:last-child');
      links[Math.min(at, links.length - 1)]?.focus();
      await home.read.load(); // a 21st may take its place
    } catch (e) {
      toast(message(e), false);
    } finally {
      removing = '';
    }
  }
  // MEDIA-86
  async function watched(c: MediaCard) {
    removing = key(c);
    const at = data!.continue.indexOf(c);
    const of = c.kind === 'movie' ? { movie_id: c.id } : { series_id: c.series_id, episode_id: c.id };
    try {
      const was = (await loadProgress(c.instance_id, c.series_id ? String(c.series_id) : undefined))[c.id];
      await put(`/api/media/${c.instance_id}/watched`, { ...of, watched: true });
      toast(`Marked ${[c.title, c.code].filter(Boolean).join(' ')} as watched.`, true, { label: 'Undo', run: () =>
        restorePlace(c.instance_id, of, was).then(() => home.read.load()).catch((e) => toast(message(e), false)) });
      await home.read.load(); // a show goes on with its next episode
      await tick();
      const links = document.querySelectorAll<HTMLElement>('.remove > .icon-btn:nth-last-child(2)');
      links[Math.min(at, links.length - 1)]?.focus();
    } catch (e) {
      toast(message(e), false);
    } finally {
      removing = '';
    }
  }
  const key = (c: MediaCard) => `${c.instance_id}/${c.kind}/${c.id}`;
  const facts = (c: MediaCard) => [c.code && [c.code, c.episode_title].filter(Boolean).join(' · '), c.kind === 'show' && c.new > 1 && `${formatCount(c.new)} new episodes`,
    c.kind === 'movie' && c.year, data?.continue.includes(c) && upNext(c), c.instance_name].filter(Boolean).map(String);
  const added = (c: MediaCard) => [c.kind === 'movie' || !c.new ? c.year || null : (c.code ?? `${formatCount(c.new)} new episodes`), c.instance_name].filter(Boolean).join(' · ');
</script>

{#snippet aired(c: MediaCard)}
  <PosterTile href={about(c)} src={c.poster} title={c.title} subtitle={added(c)} detail={nearDay(c.at)} />
{/snippet}
{#snippet soon(c: MediaCard)}
  <PosterTile href={about(c)} src={c.poster} title={c.title} subtitle={[c.code ?? (c.year || null), c.instance_name].filter(Boolean).join(' · ')} detail={nearDay(c.at)} />
{/snippet}
{#snippet leaving(c: MediaCard)}
  <PosterTile href={about(c)} src={c.poster} title={c.title} subtitle={[c.year || null, c.instance_name].filter(Boolean).join(' · ')} detail={`Until ${near(c.at) ?? onDay(c.at)}`} />
{/snippet}
{#snippet poster(c: MediaCard)}
  <PosterTile href={about(c)} src={c.poster} title={c.title} subtitle={added(c)} check={c.watched ? 'Watched' : ''}
    progress={c.position > 0 ? { item_id: c.id, position: c.position, duration: c.duration, watched: false } : undefined} />
{/snippet}

{#snippet album(a: AlbumCard)}
  <PosterTile square href={`/media/music/${a.instance_id}/${a.artist_id}/${a.id}`} src={a.cover} title={a.title} subtitle={a.artist} />
{/snippet}
{#snippet like(t: MediaTitle)}
  <PosterTile href={`/media/${t.kind}/${t.instance_id}/${t.id}`} src={t.poster} title={t.title} subtitle={String(t.year || '')} />
{/snippet}

<MediaHeader>
  <h1 class="unseen">My Media</h1>
  <MediaUnreachable list={data?.unreachable} />
  {#if data}<InstallApp />{/if}<!-- UI-83 -->
  {#if screen?.why}<p class="note">{screen.why} <AskTime asked={screen.asked} /></p>{:else if screen?.seconds_left}<p class="muted">You can watch for {time(screen.seconds_left)} more now. {#if screen.seconds_left <= 300}<AskTime asked={screen.asked} early />{/if}</p>{/if}
  <Elsewhere />
  {#each rooms as r (r.code)}
    <p class="together"><span><strong>{names(r.members.map((m) => m.name))}</strong> {r.members.length > 1 ? 'are' : 'is'} watching <strong>{r.title}</strong></span>
      <IconButton labelled sameTab icon={icons.users} href={linkTo(r)} label={`Join ${names(r.members.map((m) => m.name))}: ${r.title}`} text="Watch along" /></p>
  {/each}
  {#each toTell(nights.list ?? []) as n (n.id)}
    <p class="together"><span>{#if n.open}<strong>{n.title}</strong> starts {new Date(n.at) > new Date() ? `at ${timeOf(n.at)}` : 'now'}{:else}<strong>{n.host}</strong> invites you to <strong>{n.title}</strong>, {whenOf(n.at)}{/if}</span>
      <IconButton labelled sameTab icon={icons.movieNight} href={`/media/nights?night=${n.id}`} label={n.open ? `Watch ${n.title} together` : `Answer ${n.host}: ${n.title}`} text={n.open ? 'Watch together' : 'Answer'} /></p>
  {/each}
  {#each picks as p (p.code)}
    <p class="together"><span><strong>{names(p.members.map((m) => m.name))}</strong> {p.members.length > 1 ? 'are' : 'is'} choosing a {p.kind} to watch</span>
      <IconButton labelled sameTab icon={icons.pickTogether} href={`/media/pick?code=${p.code}`} label={`Choose with ${names(p.members.map((m) => m.name))}`} text="Join in" /></p>
  {/each}
  {#if telling && data}<p class="together"><span>Your <strong>{yearNow}</strong> in movies, shows and music</span>
    <span><IconButton labelled sameTab icon={icons.star} href={`/media/year?year=${yearNow}`} label={`Look back at your ${yearNow}`} text="Look back" /> <button type="button" class="link" onclick={() => { telling = false; localStorage.setItem(yearKey, String(yearNow)); }}>Hide</button></span></p>{/if}<!-- MEDIA-95 -->
  {#if error}
    <LoadError text={error} />
  {:else if !data}
    <div class="skeleton" role="status" aria-label="Loading"></div>
  {:else if !hero}
    {#if !data.unreachable.length}<p class="muted">Nothing to play yet. Movies and shows appear here once Radarr or Sonarr has downloaded them.</p>{/if}
  {:else}
    <MediaHero title={hero.title} heading="h2" art={hero.fanart} poster={hero.poster} facts={facts(hero)}>
      {#if hero.overview}<Story text={hero.overview} hidden={spoilers.hide && hero.kind === 'episode' && !hero.watched} of={[hero.title, hero.code].filter(Boolean).join(' ')} />{/if}
      <div class="actions">
        {#if hero.kind !== 'show'}
          {@const text = resumeAt(hero) ? 'Resume' : 'Play'}
          <IconButton labelled sameTab tone="primary" icon={icons.play} href={playing(hero)} label={`${text} ${hero.title}`} {text} />
        {/if}
        <!-- a new show: its page knows which episode to start with -->
        <IconButton labelled sameTab tone={hero.kind === 'show' ? 'primary' : ''} icon={icons.details} href={about(hero)} label={`Details of ${hero.title}`} text="Details" />
      </div>
    </MediaHero>
    {#each rows.list.filter((r) => r.shown) as { id } (id)}<!-- MEDIA-61 -->
    {#if id === 'continue'}<MediaRow title="Continue watching" list={data.continue} {key} wide>{#snippet card(c)}<WideCard card={c} onremove={() => remove(c)} onwatched={() => watched(c)} busy={removing === key(c)} />{/snippet}</MediaRow>
    {:else if id === 'music'}<MediaRow title={albums.data?.recent.length ? 'Recently played music' : 'New music'} href="/media/music" list={listened.slice(0, 20)} key={(a) => `${a.instance_id}/${a.id}`} card={album} />
    {:else if id === 'list'}<MediaRow title="My List" href="/media/list" list={data.list} {key} card={poster} />
    {:else if id === 'aired'}<MediaRow title="Recently aired shows" href="/media/shows" list={data.aired} {key} card={aired} />
    {:else if id === 'soon'}<MediaRow title="Coming soon" list={data.soon} {key} card={soon} /><!-- MEDIA-34 -->
    {:else if id === 'leaving'}<MediaRow title="Leaving soon" list={data.leaving} {key} card={leaving} /><!-- CLEAN-10 -->
    {:else if id === 'because'}{#each because.data ?? [] as b (keyOf(b.titles[0]))}<MediaRow title={`Because you ${b.liked ? 'liked' : 'watched'} ${b.title}`} list={b.titles} key={keyOf} card={like} />{/each}
    {:else if id === 'movies'}<MediaRow title="Recently added movies" href="/media/movies" list={data.movies} {key} card={poster} />
    {:else if id === 'episodes'}<MediaRow title="Recently added episodes" href="/media/shows" list={data.episodes} {key} card={poster} />{/if}
    {/each}
    <HomeRows />
  {/if}
</MediaHeader>

<style>
  .together { display: flex; flex-wrap: wrap; align-items: center; gap: 0.5rem 1rem; margin: 0 0 1rem; }
  .unseen { position: absolute; width: 1px; height: 1px; margin: 0; overflow: hidden; clip-path: inset(50%); white-space: nowrap; }
  .actions { display: flex; flex-wrap: wrap; gap: 0.6rem; margin-top: 1.25rem; }
  @media (max-width: 480px) { .actions > :global(.icon-btn) { flex: 1 1 100%; } }
</style>
