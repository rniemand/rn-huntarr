<script lang="ts">
  import { message, post, put } from '../../lib/api';
  import { Cached, worst } from '../../lib/cache.svelte';
  import * as icons from '../../lib/icons';
  import { bySeason, cover, type ArrImage } from '../../lib/library';
  import { type MediaMore, firstUp, genreLinks, isFact, lastSeen, lasts, near, nearDay, notHere, onDay, showLeft, small, takes, upTo } from '../../lib/media';
  import { navigate, route } from '../../lib/router.svelte';
  import { askFor, loadRequests, requests } from '../../lib/requests.svelte';
  import { spokenText } from '../../lib/spoken';
  import { clock } from '../../lib/scrub.svelte';
  import { titles } from '../../lib/titles.svelte';
  import { toast } from '../../lib/toast.svelte';
  import { loadContinue, loadProgress, resumeAt, restorePlace, restorePlaces, eveningOf, today, unmarkOn, type Next, type Progress, watchedText } from '../../lib/watch';
  import { session } from '../../lib/session.svelte';
  import { hideSpoilers, spoilers } from '../../lib/spoilers.svelte';
  import CacheNotice from '../../components/CacheNotice.svelte';
  import IconButton from '../../components/IconButton.svelte';
  import LoadError from '../../components/LoadError.svelte';
  import EpisodePicture from '../../components/media/EpisodePicture.svelte';
  import ListButton from '../../components/media/ListButton.svelte';
  import PlanNight from '../../components/media/PlanNight.svelte';
  import NotForMe from '../../components/media/NotForMe.svelte';
  import NamedLists from '../../components/media/NamedLists.svelte';
  import KeepAhead from '../../components/media/KeepAhead.svelte';
  import DownloadVideo from '../../components/media/DownloadVideo.svelte';
  import TitleMenu from '../../components/media/TitleMenu.svelte';
  import FollowButton from '../../components/media/FollowButton.svelte';
  import Languages from '../../components/media/Languages.svelte';
  import Makers from '../../components/media/Makers.svelte';
  import LeavingNote from '../../components/media/LeavingNote.svelte';
  import WatchedOn from '../../components/media/WatchedOn.svelte';
  import ReportProblem from '../../components/media/ReportProblem.svelte';
  import Moments from '../../components/media/Moments.svelte';
  import FromOthers from '../../components/media/FromOthers.svelte';
  import Recommend from '../../components/media/Recommend.svelte';
  import ShareTitle from '../../components/media/ShareTitle.svelte';
  import Thumbs from '../../components/media/Thumbs.svelte';
  import TitleAge from '../../components/media/TitleAge.svelte';
  import MediaHeader from '../../components/media/MediaHeader.svelte';
  import MediaHero from '../../components/media/MediaHero.svelte';
  import Modal from '../../components/Modal.svelte';
  import Story from '../../components/media/Story.svelte';
  import MoreLike from '../../components/media/MoreLike.svelte';
  import Overview from '../../components/Overview.svelte';
  import TvButton from '../../components/TvButton.svelte';
  import WatchMark from '../../components/WatchMark.svelte';
  import Count from '../../components/Count.svelte';
  import { formatCount } from '../../lib/count';

  // MEDIA-12: a show to watch: where to go on, and a season's episodes. Its files are managed in the Sonarr library.
  interface Show { id: number; title: string; year: number; overview: string | null; images: ArrImage[] | null; certification: string | null; runtime: number;
    genres: string[] | null; ratings: { value: number } | null; tvdb_id: number; monitored: boolean }
  interface Episode { id: number; season_number: number; episode_number: number; title: string | null; overview: string | null; runtime: number; has_file: boolean; monitored: boolean; air_date_utc: string | null; episode_file_id: number; codec: string | null; uhd: string | null; audio: string[] | null; subtitles: string[] | null }
  let { id, seriesId, season }: { id: string; seriesId: string; season?: string } = $props(); // the page is built again for each show

  let show = $state<Show | null>(null);
  let episodes = $state<Episode[]>([]);
  let progress = $state<Record<number, Progress | undefined>>({});
  let next = $state<Next | null>(null);
  let ready = $state(false); // which season opens depends on all of them
  let error = $state('');
  const showRead = new Cached<Show>(() => `/api/instances/${id}/series/${seriesId}`, (s) => (show = s));
  const episodeRead = new Cached<Episode[]>(() => `/api/instances/${id}/series/${seriesId}/episodes`, (e) => (episodes = e));
  const readWatched = async () => {
    [progress, next] = await Promise.all([loadProgress(id, seriesId), loadContinue(id, seriesId)]);
  };
  const failed = (e: unknown) => toast(message(e), false);
  $effect(() => {
    Promise.all([showRead.load(), episodeRead.load(), readWatched().catch(failed)])
      .then(() => (ready = true)).catch((e) => (show && episodes.length ? ((ready = true), failed(e)) : (error = message(e))));
  });

  const code = (e: Episode) => `S${String(e.season_number).padStart(2, '0')}E${String(e.episode_number).padStart(2, '0')}`;
  const named = (n: number) => (n === 0 ? 'Specials' : `Season ${n}`);
  const here = $derived(episodes.filter((e) => e.has_file));
  const isWatched = (e: Episode) => !!progress[e.id]?.watched;
  // WATCH-08; with nothing begun or nothing left after it, the first not watched, else the first
  const up = $derived(here.find((e) => e.id === next?.item_id) ?? firstUp(here, isWatched));
  const at = $derived(up ? resumeAt(progress[up.id]) : 0);
  const seasons = $derived(bySeason([...new Set(here.map((e) => e.season_number))].map((n) => ({ season_number: n }))).map((s) => s.season_number));
  // the season that opened stays while its episodes are marked
  let opened = $state<number>();
  $effect(() => {
    if (ready && opened === undefined) opened = up?.season_number;
  });
  const open = $derived(season !== undefined && seasons.includes(Number(season)) ? Number(season) : (opened ?? seasons[0]));
  const listed = $derived(here.filter((e) => e.season_number === open));
  // MEDIA-54: the one to go on with, once something of the show was watched or begun
  const marked = $derived(up && !isWatched(up) && here.some((e) => isWatched(e) || resumeAt(progress[e.id])) ? up : undefined);
  const recap = $derived(lastSeen(episodes, marked, progress, Date.now())); // MEDIA-79
  function toNext() {
    const link = document.querySelector<HTMLElement>('[data-next] .still');
    link?.closest('li')?.scrollIntoView({ block: 'center', behavior: matchMedia('(prefers-reduced-motion: reduce)').matches ? 'auto' : 'smooth' });
    link?.focus({ preventScroll: true });
  }
  const left = $derived(showLeft(here, progress, show?.runtime ?? 0, Date.now())); // MEDIA-98
  // MEDIA-33
  const airs = $derived(notHere(episodes, Date.now()).coming[0]);
  const absent = $derived(notHere(episodes.filter((e) => e.season_number === open), Date.now()));
  // REQ-22
  const looked = $derived(!!show?.monitored && absent.missing.every((e) => e.monitored)); // Sonarr looks for them already
  const wanted = $derived(!!requests.list?.some((r) => r.instance_id === id && r.key === show?.tvdb_id && r.rest && r.approved !== false && r.seasons?.includes(open!)));
  let wanting = $state(false);
  async function want() {
    wanting = true;
    try {
      toast(await askFor(id, show!.tvdb_id, show!.title, [open!], { rest: true }));
      await Promise.all([loadRequests(), episodeRead.load(true)]);
    } catch (e) {
      failed(e);
    } finally {
      wanting = false;
    }
  }
  // MEDIA-62: not the one it would go on with, as Play has that already
  const lucky = $derived(here.filter((e) => e.season_number > 0));
  function random() {
    const list = lucky.length > 1 ? lucky.filter((e) => e.id !== up?.id) : lucky;
    navigate(`/watch/sonarr/${id}/${list[Math.floor(Math.random() * list.length)].id}`);
  }
  const done = (list: Episode[]) => list.length > 0 && list.every(isWatched);

  /** In the address, in place of this one, so Back leaves the show; not through navigate(), which would scroll to the top. */
  function pick(n: number) {
    const path = `/media/show/${id}/${seriesId}/${n}`;
    history.replaceState(history.state, '', path);
    route.path = path;
  }

  const facts = $derived(show ? [show.year || null, lasts(show.runtime), show.certification, show.ratings?.value && `★ ${Math.round(show.ratings.value * 10) / 10}`,
    genreLinks('shows', show.genres), here.length && `${formatCount(here.length)} ${here.length === 1 ? 'episode' : 'episodes'}`].filter(isFact) : []);

  // MEDIA-13
  let trailer = $state<string | null>(null); // MEDIA-32
  let makers = $state<MediaMore['makers']>([]); // MEDIA-65
  // MEDIA-63: once for a season whose episodes are all alike, else at each
  const alike = $derived(new Set(listed.map((e) => spokenText(e).whole)).size === 1);
  let marking = $state<string | null>(null); // what is being marked: an episode's id, 'season' or 'show'
  let day = $state('');
  $effect(() => { if (!asking) day = ''; });
  let asking = $state<'' | 'season' | 'show'>(''); // marking forgets the place in each episode
  const all = $derived(asking === 'season' ? listed : here); // of what is asked about
  const unmark = $derived(done(all));
  const reread = async () => {
    await readWatched();
    if (titles.data) await titles.read.load(); // so the grid behind this page has it
  };
  /** One episode isn't asked about, but can be undone (MEDIA-24). */
  async function markOne(e: Episode) {
    const was = progress[e.id];
    if (await mark(String(e.id), !was?.watched, { episode_id: e.id }))
      toast(`Marked ${code(e)} as ${was?.watched ? 'not watched' : 'watched'}.`, true, { label: 'Undo', run: () =>
        restorePlace(id, { series_id: Number(seriesId), episode_id: e.id }, was).then(reread).catch(failed) });
  }
  /** MEDIA-27: that episode and those before it, with Undo. */
  async function markUpTo(e: Episode) {
    const those = new Set(upTo(here, e));
    // with every place in the show: one that has none left is put back whole
    const was = here.filter((x) => those.has(x) || progress[x.id]).map((x): [number, Progress | undefined] => [x.id, progress[x.id]]);
    if (!(await mark(`to ${e.id}`, true, { episode_id: e.id, up_to: true }))) return;
    toast(`Marked everything up to ${code(e)} as watched.`, true, { label: 'Undo', run: async () => {
      marking = `to ${e.id}`;
      await restorePlaces(id, { series_id: Number(seriesId) }, was).catch(failed);
      await reread().catch(failed);
      marking = null;
    } });
  }
  /** The season or show asked about, with Undo (MEDIA-26). */
  async function markAll() {
    const [what, season, watched] = [asking as 'season' | 'show', asking === 'season' ? open : undefined, !unmark];
    const was = episodes.filter((e) => (e.has_file || !watched) && (season === undefined || e.season_number === season))
      .map((e): [number, Progress | undefined] => [e.id, progress[e.id]]).filter(([, p]) => watched || p);
    const on = watched && day ? eveningOf(day) : undefined; // MEDIA-101
    if (!(await mark(what, watched, { season, on }))) return;
    toast(`Marked ${season === undefined ? show!.title : named(season)} as ${watched ? 'watched' : 'not watched'}.`, true, { label: 'Undo', run: async () => {
      marking = what;
      await restorePlaces(id, { series_id: Number(seriesId), season }, was).then(async () => { if (on) await unmarkOn(id, { series_id: Number(seriesId), season }, on); }).catch(failed);
      await reread().catch(failed);
      marking = null;
    } });
  }
  /** WATCH-56: from the first episode again; when they were watched stays in the history. */
  let again = $state(false);
  async function startOver() {
    marking = 'again';
    try {
      const places = await loadProgress(id, seriesId);
      const was = episodes.filter((e) => places[e.id]).map((e): [number, Progress | undefined] => [e.id, places[e.id]]);
      await post(`/api/media/${id}/again/${seriesId}`);
      await reread();
      if (up) pick(up.season_number);
      toast(`${show!.title} starts over${up ? ` with ${code(up)}` : ''}.`, true, { label: 'Undo', run: async () => {
        marking = 'again';
        await restorePlaces(id, { series_id: Number(seriesId) }, was).catch(failed);
        await reread().catch(failed);
        marking = null;
      } });
    } catch (e) {
      failed(e);
    } finally {
      marking = null;
      again = false;
    }
  }
  async function mark(what: string, watched: boolean, of: { season?: number; episode_id?: number; up_to?: boolean; on?: string } = {}) {
    marking = what;
    try {
      await put(`/api/media/${id}/watched`, { series_id: Number(seriesId), watched, ...of });
      await reread();
      return true;
    } catch (e) {
      failed(e);
      return false;
    } finally {
      marking = null;
      asking = '';
    }
  }
</script>

<MediaHeader>
  <CacheNotice meta={worst(showRead.meta, episodeRead.meta)} app="Sonarr" />
  {#if error}
    <LoadError text={error} title={show?.title ?? 'Show'} crumbs={[['Shows', '/media/shows']]} />
  {:else if !show || !ready}
    <div class="skeleton" role="status" aria-label="Loading"></div>
  {:else}
    {@const art = cover(id, show.images, 'fanart')}
    <MediaHero title={show.title} {art} poster={cover(id, show.images, 'poster')} {facts}>
      {#if done(here)}<WatchMark progress={{ item_id: 0, position: 0, duration: 0, watched: true }} />{/if}
      {#if show.overview}<Overview text={show.overview} />{/if}
      <Makers by="Created by" {makers} />
      {#if airs}<p>{code(airs)}{airs.title && airs.title !== 'TBA' ? ` · ${airs.title}` : ''} airs <strong>{near(airs.air_date_utc!) ?? onDay(airs.air_date_utc!)}</strong>.</p>{/if}
      {#if left.episodes && left.minutes}
        <p class="muted small">{here.some(isWatched) ? 'Still to watch: ' : ''}{formatCount(left.episodes)} {left.episodes === 1 ? 'episode' : 'episodes'}, {takes(left.minutes)}.{#if left.done}{' '}At the pace of the last two weeks, you finish it {near(left.done) ?? `around ${onDay(left.done)}`}.{/if}</p>
      {/if}
      {#if here.length}<LeavingNote {id} itemId={seriesId} title={show.title} />{/if}
      {#if !here.length}<p>No episode is downloaded, so there is nothing to play.</p>{/if}
      <div class="actions">
        {#if up}
          <IconButton labelled sameTab tone="primary" icon={icons.play} href={`/watch/sonarr/${id}/${up.id}`} text={`${at ? 'Resume' : 'Play'} ${code(up)}`}
            label={`${at ? `Resume from ${clock(at)}` : 'Play'}: ${code(up)}${up.title ? ` · ${up.title}` : ''}`} />
          <TvButton labelled {id} item={up.id} series={Number(seriesId)} title={`${show.title} ${code(up)}`} />
          <ListButton {id} itemId={seriesId} title={show.title} />
          <Thumbs {id} itemId={seriesId} title={show.title} />
          <IconButton labelled icon={done(here) ? icons.inFormat : icons.markWatched} busy={marking === 'show'} onclick={() => (asking = 'show')}
            label={done(here) ? 'Mark the show as not watched' : 'Mark the show as watched'} text={done(here) ? 'Watched' : 'Mark as watched'} />
        {/if}
        {#if !up}<ListButton {id} itemId={seriesId} title={show.title} />{/if}
        <FollowButton {id} itemId={seriesId} title={show.title} />
        <TitleMenu title={show.title}><!-- MEDIA-73 -->
          <NamedLists {id} itemId={seriesId} title={show.title} />
          {#if up && !session.screenTime}<KeepAhead {id} itemId={seriesId} title={show.title} minutes={show.runtime} />{/if}<!-- MEDIA-76 -->
          {#if up && lucky.length > 1}<IconButton labelled icon={icons.dice} onclick={random} label={`Play an episode of ${show.title} at random`} text="Random episode" />{/if}
          {#if here.some(isWatched)}<IconButton labelled icon={icons.again} busy={marking === 'again'} onclick={() => (again = true)} text="Watch again" label={`Watch ${show.title} again from the first episode`} />{/if}
          {#if up}<Recommend {id} itemId={seriesId} title={show.title} />{/if}
          {#if up}<PlanNight {id} itemId={seriesId} title={show.title} />{/if}
          <NotForMe {id} itemId={seriesId} title={show.title} />
          <ShareTitle path={`/media/show/${id}/${seriesId}`} title={show.title} />
          {#if trailer}<IconButton labelled icon={icons.trailer} href={`https://www.youtube.com/watch?v=${trailer}`} label={`Watch the trailer of ${show.title} on YouTube`} text="Trailer" />{/if}
          {#if session.role === 'admin'}<TitleAge {id} itemId={seriesId} title={show.title} />{/if}
          {#if session.role === 'admin'}<IconButton labelled sameTab icon={icons.tv} href={`/sonarr/${id}/${seriesId}`} label="Open in the Sonarr library" text="In Sonarr" />{/if}<!-- USERS-29 -->
        </TitleMenu>
      </div>
    </MediaHero>
    {#if ready}<FromOthers url={`/media/show/${id}/${seriesId}`} watched={(item) => !!progress[item]?.watched} onmarked={() => void readWatched().catch(failed)} />{/if}

    {#if recap.length}
      <details class="card recap" open>
        <summary>Where was I?</summary>
        <p class="muted small">{recap.length === 1 ? 'The last episode' : `The last ${recap.length} episodes`} you watched, before {code(marked!)}.</p>
        {#each recap as e (e.id)}
          <h3>{code(e)}{e.title ? ` · ${e.title}` : ''}</h3>
          <p>{e.overview}</p>
        {/each}
      </details>
    {/if}

    {#if open !== undefined}
      <div class="season">
        {#if seasons.length > 1}
          <select aria-label="Season" value={open} onchange={(e) => pick(Number(e.currentTarget.value))}>
            {#each seasons as n (n)}<option value={n}>{named(n)}</option>{/each}
          </select>
        {:else}
          <h2>{named(open)}</h2>
        {/if}
        <span class="whole">
          {#if marked && listed.indexOf(marked) > 2}<button type="button" onclick={toNext}>Go to {code(marked)}</button>{/if}
          <IconButton labelled icon={icons.ignore} on={spoilers.hide} onclick={() => hideSpoilers(!spoilers.hide)} text={spoilers.hide ? 'Spoilers hidden' : 'Hide spoilers'}
            label={spoilers.hide ? 'Show the pictures and stories of episodes you have not watched' : 'Hide the pictures and stories of episodes you have not watched, in every show'} /><!-- MEDIA-55 -->
          {#if !session.screenTime}<DownloadVideo {id} files={listed.map((e) => e.episode_file_id)} title={named(open)} minutes={listed.reduce((all, e) => all + (e.runtime || show!.runtime || 0), 0)} show={`${id}/${seriesId}`}
            original={`/api/instances/${id}/series/${seriesId}/seasons/${open}/download`} text={open === 0 ? 'Download specials' : 'Download season'} />{/if}<!-- MEDIA-42, 74 -->
          <button type="button" disabled={marking !== null} onclick={() => (asking = 'season')}>
            {done(listed) ? 'Mark season as not watched' : 'Mark season as watched'}</button>
        </span>
      </div>
      {#if alike}<Languages of={listed[0]} />{/if}
      <ol>
        {#each listed as e (e.id)}
          {@const p = progress[e.id]}
          {@const from = resumeAt(p)}
          {@const name = `${e.episode_number} · ${e.title || 'Untitled'}`}
          {@const secret = spoilers.hide && !p?.watched}
          <li data-next={e === marked || undefined}>
            <a class="still" href={`/watch/sonarr/${id}/${e.id}`} aria-label={`${from ? `Resume from ${clock(from)}` : 'Play'}: ${name}`}>
              <EpisodePicture src={`/api/instances/${id}/series/${seriesId}/episodes/${e.id}/picture?file=${e.episode_file_id}`} art={art && small(art)} blur={secret} />
              <span class="play" aria-hidden="true"><span style:mask-image={`url("${icons.play}")`}></span></span>
              {#if p && p.position > 0}<span class="line"><WatchMark progress={{ ...p, watched: false }} /></span>{/if}
            </a>
            <div class="what">
              <h3><a href={`/watch/sonarr/${id}/${e.id}`} tabindex="-1">{name}</a></h3><!-- MEDIA-52 -->
              <p class="muted small">{#if e === marked}<span class="badge good">Up next</span>{' '}{/if}{[lasts(e.runtime || show.runtime), e.uhd, e.codec, watchedText(p)].filter(Boolean).join(' · ')}</p>
              {#if !alike}<Languages of={e} />{/if}
            </div>
            <span class="mark">
              {#if !session.screenTime}<DownloadVideo plain {id} files={[e.episode_file_id]} title={code(e)} minutes={e.runtime || show.runtime || 0} show={`${id}/${seriesId}`} original={`/api/instances/${id}/videofiles/${e.episode_file_id}/download`} />{/if}
              {#if upTo(here, e).some((x) => x.episode_file_id !== e.episode_file_id && !isWatched(x))}
                <IconButton plain icon={icons.watchedUpTo} busy={marking === `to ${e.id}`} disabled={marking !== null} label={`Mark everything up to ${code(e)} as watched`} onclick={() => markUpTo(e)} />
              {/if}
              <IconButton plain icon={p?.watched ? icons.inFormat : icons.markWatched} busy={marking === String(e.id)} disabled={marking !== null}
              label={`Mark ${code(e)} as ${p?.watched ? 'not watched' : 'watched'}`} onclick={() => markOne(e)} />
              <WatchedOn plain {id} of={{ series_id: Number(seriesId), episode_id: e.id }} title={`${show.title} ${code(e)}`} was={p} onmarked={reread} />
              <ReportProblem plain {id} itemId={e.id} title={`${show.title} ${code(e)}`} />
            </span>
            {#if e.overview}<div class="story small"><Story plain lines={3} text={e.overview} hidden={secret} of={code(e)} /></div>{/if}
          </li>
        {/each}
      </ol>
      {#if absent.coming.length}
        <h3>Not out yet</h3>
        <ul class="coming small">
          {#each absent.coming as e (e.id)}<li><span>{e.episode_number} · {e.title || 'Untitled'}</span><time class="muted" datetime={e.air_date_utc}>{nearDay(e.air_date_utc!)}</time></li>{/each}
        </ul>
      {/if}
      {#if absent.undated.length}<p class="muted small"><Count n={absent.undated.length} /> {absent.undated.length === 1 ? 'episode has' : 'episodes have'} no air date yet.</p>{/if}
      {#if absent.missing.length}
        <p class="muted small"><Count n={absent.missing.length} /> {absent.missing.length === 1 ? "episode that aired isn't" : "episodes that aired aren't"} downloaded{#if session.role === 'admin'}: <a href={`/sonarr/${id}/${seriesId}/${open}`}>see the season in Sonarr's library</a>{/if}.
          {#if session.role === 'user' && open > 0}{#if looked}{absent.missing.length === 1 ? 'It is' : 'They are'} being looked for.{:else if wanted}<span class="badge good">Requested</span>
            {:else if show.tvdb_id}<button type="button" class="link" disabled={wanting} onclick={want}>{absent.missing.length === 1 ? 'Ask for it' : 'Ask for them'}</button>{/if}{/if}</p>
      {/if}
    {/if}
    <Moments of={{ instance: id, series: seriesId }} />
    <MoreLike {id} itemId={seriesId} bind:trailer />
  {/if}
</MediaHeader>

<Modal bind:open={() => asking !== '', (v) => { if (!v) asking = ''; }} title={`Mark ${asking || 'show'} as ${unmark ? 'not watched' : 'watched'}`}>
  <p>Mark {all.length === 1 ? 'the' : 'all'} <Count n={all.length} /> {unmark ? '' : 'downloaded '}{all.length === 1 ? 'episode' : 'episodes'} of
    <strong>{show?.title}{asking === 'season' && open !== undefined ? ` · ${named(open)}` : ''}</strong> as {unmark ? 'not watched' : 'watched'}? Where you were in each is forgotten.</p>
  {#if !unmark}<label>Watched on another day? <input type="date" bind:value={day} max={today()} min="1900-01-01" /></label>
    {#if day}<p class="muted small">Episodes that are marked as watched already keep their day.</p>{/if}{/if}
  <div class="buttons">
    <button type="button" onclick={() => (asking = '')}>Cancel</button>
    <button type="button" class="primary" disabled={marking !== null} onclick={markAll}>{unmark ? 'Mark as not watched' : 'Mark as watched'}</button>
  </div>
</Modal>

<Modal bind:open={again} title={`Watch ${show?.title ?? 'it'} again`}>
  <p>Every episode is marked as not watched, so you start with the first one. When you watched them stays in your <a href="/media/history">history</a>. Where you were in an episode you hadn't finished is forgotten.</p>
  <div class="buttons">
    <button type="button" onclick={() => (again = false)}>Cancel</button>
    <button type="button" class="primary" disabled={marking !== null} onclick={startOver}>Watch again</button>
  </div>
</Modal>

<style>
  .actions { display: flex; flex-wrap: wrap; gap: 0.6rem; margin-top: 1.25rem; }
  .recap { margin-bottom: 1.25rem; }
  .recap summary { cursor: pointer; font-weight: 600; }
  .recap p { margin: 0.25rem 0 0.9rem; max-width: 75ch; overflow-wrap: anywhere; }
  .recap p:last-child { margin-bottom: 0; }
  .season { display: flex; flex-wrap: wrap; align-items: center; justify-content: space-between; gap: 0.75rem; margin-bottom: 0.5rem; }
  .season h2 { margin: 0; }
  .whole { display: flex; flex-wrap: wrap; gap: 0.6rem; }
  ol { list-style: none; margin: 0 0 1rem; padding: 0; }
  .coming { list-style: none; margin: 0.4rem 0 1rem; padding: 0; max-width: 40rem; }
  .coming li { display: flex; justify-content: space-between; gap: 1rem; padding: 0.35rem 0; border-bottom: 1px solid var(--border); overflow-wrap: anywhere; }
  .coming time { flex: none; }
  ol li { display: grid; grid-template-columns: 15rem minmax(0, 1fr) auto; grid-template-rows: auto 1fr; gap: 0.35rem 1.25rem; padding: 1rem 0; border-bottom: 1px solid var(--border); }
  .still { grid-row: 1 / 3; position: relative; aspect-ratio: 16 / 9; border-radius: var(--radius-sm); overflow: hidden; background: var(--panel-2); }
  .play { position: absolute; inset: 0; margin: auto; display: grid; place-items: center; width: 2.75rem; height: 2.75rem; border-radius: 50%; background: rgb(0 0 0 / 0.6); color: #fff;
    transition: background var(--ease); }
  .play span { width: 1.5rem; height: 1.5rem; background: currentColor; mask-size: contain; mask-repeat: no-repeat; mask-position: center; }
  .still:focus-visible .play { background: var(--accent); }
  @media not ((hover: none) and (pointer: coarse)) { .still:hover .play { background: var(--accent); } }
  .line { position: absolute; inset: auto 0 0; }
  .line :global(progress) { max-width: none; height: 5px; margin: 0; border-radius: 0; }
  .mark { display: flex; align-self: start; }
  h3 { margin: 0; font-size: 1.05rem; overflow-wrap: anywhere; }
  h3 a { color: inherit; text-decoration: none; }
  @media not ((hover: none) and (pointer: coarse)) { h3 a:hover { color: var(--accent); } }
  .what p { margin: 0; }
  .story { grid-column: 2 / 4; margin: 0; max-width: 75ch; }
  .buttons { display: flex; justify-content: flex-end; gap: 0.5rem; margin-top: 1rem; }
  @media (max-width: 600px) {
    ol li { grid-template-columns: 8.5rem minmax(0, 1fr) auto; column-gap: 0.75rem; }
    .still { grid-row: 1; align-self: start; }
    .mark { grid-column: 1 / 4; order: 1; justify-content: flex-end; }
    .mark :global(.icon-btn) { width: 44px; height: 44px; }
    .story { grid-column: 1 / 4; }
  }
  @media (max-width: 480px) { /* Play on a line of its own, the rest two to a row */
    .actions > :global(:is(.icon-btn, .thumbs)) { flex: 1 1 calc(50% - 0.3rem); }
    .actions > :global(.icon-btn.primary) { flex-basis: 100%; }
    .actions > :global(.thumbs > *) { flex: 1; }
  }
</style>
