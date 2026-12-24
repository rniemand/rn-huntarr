<script lang="ts">
  import { get, message } from '../../lib/api';
  import { formatCount } from '../../lib/count';
  import { about, playing, type MediaCard, type MediaHistory } from '../../lib/media';
  import * as icons from '../../lib/icons';
  import { listView } from '../../lib/paged.svelte';
  import { toast } from '../../lib/toast.svelte';
  import { resumeAt, saved } from '../../lib/watch';
  import Count from '../../components/Count.svelte';
  import IconButton from '../../components/IconButton.svelte';
  import LoadError from '../../components/LoadError.svelte';
  import MediaHeader from '../../components/media/MediaHeader.svelte';
  import MediaUnreachable from '../../components/media/MediaUnreachable.svelte';
  import Pager from '../../components/Pager.svelte';
  import WatchMark from '../../components/WatchMark.svelte';

  // MEDIA-31: what this account watched, or marked as watched, the newest first.
  const size = 50; // the server's
  const view = listView('media-history');
  let data = $state.raw<MediaHistory | null>(null);
  let error = $state('');
  let loading = $state(false);
  let page = $state(view.page);

  async function load(to: number) {
    loading = true;
    try {
      await saved(); // a place just saved first, as on Home
      data = await get<MediaHistory>(`/api/media/history?page=${to}`);
      view.page = page = to;
      error = '';
      if (!data.items.length && data.total) await load(1); // it got shorter since
    } catch (e) {
      if (data) toast(message(e), false);
      else error = message(e);
    } finally {
      loading = false;
    }
  }
  load(view.page);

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
  <h1>Watch history</h1>
  <MediaUnreachable list={data?.unreachable} />
  {#if error}
    <LoadError text={error} retry={() => load(page)} />
  {:else if !data}
    <div class="skeleton" role="status" aria-label="Loading"></div>
  {:else if !data.total}
    {#if !data.unreachable.length}<p class="muted">Nothing watched yet. What you play, or mark as watched, shows here.</p>{/if}
  {:else}
    {#each days as [name, cards] (name)}
      <h2>{name}</h2>
      <ul>
        {#each cards as c (`${c.instance_id}/${c.kind}/${c.id}/${c.at}`)}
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
            {#if c.kind !== 'show'}<IconButton plain sameTab icon={icons.play} href={playing(c)} label={`${resumeAt(c) ? 'Resume' : 'Play'} ${[c.title, c.code].filter(Boolean).join(' ')}`} />{/if}
          </li>
        {/each}
      </ul>
    {/each}
    <p class="muted small"><Count n={data.total} /> {data.total === 1 ? 'entry' : 'entries'}. Each title shows once, when you last watched it; what was marked together is one entry.</p>
    {#if data.total > size}<Pager {page} pages={Math.ceil(data.total / size)} onpage={load} disabled={loading} />{/if}
  {/if}
</MediaHeader>

<style>
  h2 { margin: 1.25rem 0 0.4rem; font-size: 1rem; }
  ul { list-style: none; margin: 0; padding: 0; max-width: 50rem; }
  li { display: flex; align-items: center; gap: 0.75rem; padding: 0.4rem 0; border-bottom: 1px solid var(--border); }
  a { flex: 1; min-width: 0; display: flex; align-items: center; gap: 0.75rem; color: inherit; text-decoration: none; }
  li :global(.icon-btn) { flex: none; }
  img, .blank { flex: none; width: 2.75rem; aspect-ratio: 2 / 3; object-fit: cover; border-radius: var(--radius-sm); background: var(--panel-2); }
  .what { flex: 1; min-width: 0; display: flex; flex-direction: column; align-items: flex-start; gap: 0.1rem; overflow-wrap: anywhere; }
  .title { font-weight: 600; }
  @media not ((hover: none) and (pointer: coarse)) { a:hover .title { color: var(--accent); } }
  time { white-space: nowrap; }
</style>
