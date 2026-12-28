<script lang="ts">
  import { message, put } from '../../lib/api';
  import { Cached } from '../../lib/cache.svelte';
  import * as icons from '../../lib/icons';
  import { cover, type ArrImage } from '../../lib/library';
  import { genreLinks, isFact, lasts, type MediaMore } from '../../lib/media';
  import { clock } from '../../lib/scrub.svelte';
  import { titles } from '../../lib/titles.svelte';
  import { toast } from '../../lib/toast.svelte';
  import { loadProgress, resumeAt, restorePlace, type Progress } from '../../lib/watch';
  import { session } from '../../lib/session.svelte';
  import CacheNotice from '../../components/CacheNotice.svelte';
  import IconButton from '../../components/IconButton.svelte';
  import LoadError from '../../components/LoadError.svelte';
  import ListButton from '../../components/media/ListButton.svelte';
  import PlanNight from '../../components/media/PlanNight.svelte';
  import NotForMe from '../../components/media/NotForMe.svelte';
  import NamedLists from '../../components/media/NamedLists.svelte';
  import DownloadVideo from '../../components/media/DownloadVideo.svelte';
  import TitleMenu from '../../components/media/TitleMenu.svelte';
  import Coming from '../../components/media/Coming.svelte';
  import FollowButton from '../../components/media/FollowButton.svelte';
  import Languages from '../../components/media/Languages.svelte';
  import Makers from '../../components/media/Makers.svelte';
  import LeavingNote from '../../components/media/LeavingNote.svelte';
  import ReportProblem from '../../components/media/ReportProblem.svelte';
  import Moments from '../../components/media/Moments.svelte';
  import FromOthers from '../../components/media/FromOthers.svelte';
  import Recommend from '../../components/media/Recommend.svelte';
  import ShareTitle from '../../components/media/ShareTitle.svelte';
  import Thumbs from '../../components/media/Thumbs.svelte';
  import TitleAge from '../../components/media/TitleAge.svelte';
  import MediaHeader from '../../components/media/MediaHeader.svelte';
  import MediaHero from '../../components/media/MediaHero.svelte';
  import MoreLike from '../../components/media/MoreLike.svelte';
  import Overview from '../../components/Overview.svelte';
  import TvButton from '../../components/TvButton.svelte';
  import WatchedOn from '../../components/media/WatchedOn.svelte';
  import WatchMark from '../../components/WatchMark.svelte';

  // MEDIA-11: a movie to watch. Its files are managed in the Radarr library.
  interface Movie { id: number; title: string; year: number; has_file: boolean; overview: string | null; runtime: number; movie_file_id: number; quality: string | null; codec: string | null; uhd: string | null; images: ArrImage[] | null;
    certification: string | null; genres: string[] | null; rating: number | null; audio: string[] | null; subtitles: string[] | null }
  let { id, movieId }: { id: string; movieId: string } = $props(); // the page is built again for each

  let movie = $state<Movie | null>(null);
  let error = $state('');
  const data = new Cached<Movie>(() => `/api/instances/${id}/movies/${movieId}`, (m) => (movie = m));
  $effect(() => {
    data.load().catch((e) => (movie ? toast(message(e), false) : (error = message(e))));
  });
  let progress = $state<Progress | undefined>();
  let known = $state(false); // until then Play might be Resume
  const readProgress = () => loadProgress(id).then((all) => (progress = all[Number(movieId)])).catch((e) => toast(message(e), false)).finally(() => (known = true));
  $effect(() => void readProgress());

  const at = $derived(resumeAt(progress));
  const play = $derived(`/watch/radarr/${id}/${movieId}`);
  const facts = $derived(movie ? [movie.year || null, lasts(movie.runtime), movie.certification, movie.rating && `★ ${movie.rating}`, genreLinks('movies', movie.genres),
    movie.has_file && movie.quality, movie.has_file && movie.uhd, movie.has_file && movie.codec].filter(isFact) : []);

  // WATCH-56: every time, the last first; the last one is only over once it was watched to the end
  const times = $derived(!progress?.before?.length ? [] : [...(progress.watched && !progress.position ? [progress.updated_at!] : []), ...progress.before]);
  const dayOf = (at: string) => new Date(at).toLocaleDateString(undefined, { day: 'numeric', month: 'long', year: 'numeric' });

  let trailer = $state<string | null>(null); // MEDIA-32
  let makers = $state<MediaMore['makers']>([]); // MEDIA-65
  let marking = $state(false);
  const reread = async () => {
    await readProgress();
    if (titles.data) await titles.read.load(); // so the grid behind this page has it
  };
  async function mark() {
    const [watched, was] = [!progress?.watched, progress];
    marking = true;
    try {
      await put(`/api/media/${id}/watched`, { movie_id: Number(movieId), watched });
      toast(`Marked ${movie!.title} as ${watched ? 'watched' : 'not watched'}.`, true, { label: 'Undo', run: () =>
        restorePlace(id, { movie_id: Number(movieId) }, was).then(reread).catch((e) => toast(message(e), false)) });
      await reread();
    } catch (e) {
      toast(message(e), false);
    } finally {
      marking = false;
    }
  }
</script>

<MediaHeader>
  <CacheNotice meta={data.meta} app="Radarr" />
  {#if error}
    <LoadError text={error} title={movie?.title ?? 'Movie'} crumbs={[['Movies', '/media/movies']]} />
  {:else if !movie}
    <div class="skeleton" role="status" aria-label="Loading"></div>
  {:else}
    <MediaHero title={movie.title} art={cover(id, movie.images, 'fanart')} poster={cover(id, movie.images, 'poster')} {facts}>
      <WatchMark {progress} />
      {#if times.length}<p class="muted small">You watched it {times.length === 1 ? 'before, on' : `${times.length} times:`} {times.slice(0, 5).map(dayOf).join(' · ')}{times.length > 5 ? ' and earlier' : ''}.</p>{/if}
      {#if movie.overview}<Overview text={movie.overview} />{/if}
      <Makers by="Directed by" {makers} />
      {#if movie.has_file}<Languages of={movie} />{/if}
      {#if movie.has_file}<LeavingNote {id} itemId={movieId} title={movie.title} />{/if}
      {#if !movie.has_file}<p>This movie isn't here yet, so it can't be played.</p><Coming {id} itemId={movieId} title={movie.title} onhere={() => void data.load(true).catch(() => {})} />{/if}
      <div class="actions">
        {#if movie.has_file && known}
          {@const resume = at ? `Resume from ${clock(at)}` : 'Play'}
          <IconButton labelled sameTab tone="primary" icon={icons.play} href={play} label={`${resume}: ${movie.title}`} text={resume} />
          {#if at}<IconButton labelled sameTab icon={icons.restart} href={`${play}?start=0`} label={`Play from the start: ${movie.title}`} text="Play from the start" />{/if}
          <TvButton labelled {id} item={Number(movieId)} title={movie.title} />
          <ListButton {id} itemId={movieId} title={movie.title} />
          <Thumbs {id} itemId={movieId} title={movie.title} />
          <IconButton labelled icon={progress?.watched ? icons.inFormat : icons.markWatched} busy={marking} onclick={mark}
            label={progress?.watched ? 'Mark as not watched' : 'Mark as watched'} text={progress?.watched ? 'Watched' : 'Mark as watched'} />
        {/if}
        {#if !movie.has_file}
          <FollowButton movie {id} itemId={movieId} title={movie.title} />
          <ListButton {id} itemId={movieId} title={movie.title} />
        {/if}
        <TitleMenu title={movie.title}><!-- MEDIA-73 -->
          <NamedLists {id} itemId={movieId} title={movie.title} />
          {#if movie.has_file && known}<WatchedOn {id} of={{ movie_id: Number(movieId) }} title={movie.title} was={progress} onmarked={reread} />{/if}
          {#if movie.has_file}<Recommend {id} itemId={movieId} title={movie.title} />{/if}
          {#if progress?.watched}<Recommend together {id} itemId={movieId} title={movie.title} />{/if}
          {#if movie.has_file}<PlanNight {id} itemId={movieId} title={movie.title} />{/if}
          <NotForMe {id} itemId={movieId} title={movie.title} />
          <ShareTitle path={`/media/movie/${id}/${movieId}`} title={movie.title} />
          {#if movie.has_file && !session.screenTime}<DownloadVideo {id} files={[movie.movie_file_id!]} title={movie.title} minutes={movie.runtime ?? 0} original={`/api/instances/${id}/videofiles/${movie.movie_file_id}/download`} text="Download" />{/if}<!-- USERS-29, MEDIA-74 -->
          {#if trailer}<IconButton labelled icon={icons.trailer} href={`https://www.youtube.com/watch?v=${trailer}`} label={`Watch the trailer of ${movie.title} on YouTube`} text="Trailer" />{/if}
          {#if movie.has_file}<ReportProblem {id} itemId={movieId} title={movie.title} />{/if}
          {#if session.role === 'admin'}<TitleAge {id} itemId={movieId} title={movie.title} />{/if}
          {#if session.role === 'admin'}<IconButton labelled sameTab icon={icons.film} href={`/radarr/${id}/${movieId}`} label="Open in the Radarr library" text="In Radarr" />{/if}
        </TitleMenu>
      </div>
    </MediaHero>
    {#if known}<FromOthers url={`/media/movie/${id}/${movieId}`} watched={() => !!progress?.watched} onmarked={() => void reread()} />{/if}
    <Moments of={{ instance: id, movie: movieId }} />
    <MoreLike {id} itemId={movieId} bind:trailer bind:makers />
  {/if}
</MediaHeader>

<style>
  .actions { display: flex; flex-wrap: wrap; gap: 0.6rem; margin-top: 1.25rem; }
  @media (max-width: 480px) { /* Play on a line of its own, the rest two to a row */
    .actions > :global(:is(.icon-btn, .thumbs)) { flex: 1 1 calc(50% - 0.3rem); }
    .actions > :global(.icon-btn.primary) { flex-basis: 100%; }
    .actions > :global(.thumbs > *) { flex: 1; }
  }
</style>
