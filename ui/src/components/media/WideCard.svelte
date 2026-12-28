<script lang="ts">
  import * as icons from '../../lib/icons';
  import { formatCount } from '../../lib/count';
  import { playing, small, takes, upNext, type MediaCard } from '../../lib/media';
  import { spoilers } from '../../lib/spoilers.svelte';
  import { resumeAt } from '../../lib/watch';
  import IconButton from '../IconButton.svelte';
  import EpisodePicture from './EpisodePicture.svelte';
  import TvButton from '../TvButton.svelte';
  import WatchMark from '../WatchMark.svelte';

  // MEDIA-06: something to go on with: pressing it plays it. onremove: takes it out of the row; onwatched: it was watched elsewhere (MEDIA-86).
  let { card, onremove, onwatched, busy = false }: { card: MediaCard; onremove: () => void; onwatched: () => void; busy?: boolean } = $props();
  const at = $derived(resumeAt(card));
  const line = $derived([card.code, upNext(card), (card.left ?? 0) > 1 && `${formatCount(card.left!)} episodes to go${card.left_minutes ? `, ${takes(card.left_minutes)}` : ''}`, card.instance_name].filter(Boolean).join(' · '));
  let noArt = $state(false);
</script>

<div class="wide">
<a href={playing(card)} aria-label={`${at ? 'Resume' : 'Play'} ${card.title}, ${line}`}>
  <span class="art">
    {#if !card.fanart || noArt}<span class="blank">{card.title}</span>{/if}
    <EpisodePicture src={card.picture} blur={spoilers.hide && card.kind === 'episode' && !card.watched} art={card.fanart && small(card.fanart)} onmissing={() => (noArt = true)} />
    <span class="play" aria-hidden="true"><span style:mask-image={`url("${icons.play}")`}></span></span>
    {#if at}<span class="line"><WatchMark progress={{ item_id: card.id, position: card.position, duration: card.duration, watched: false }} /></span>{/if}
  </span>
  <span class="name">{card.title}</span>
  <span class="muted small">{line}</span>
</a>
<span class="remove"><TvButton id={card.instance_id} item={card.id} series={card.kind === 'movie' ? null : card.series_id} title={[card.title, card.code].filter(Boolean).join(' ')} /><IconButton icon={icons.markWatched} label={`Mark ${[card.title, card.code].filter(Boolean).join(' ')} as watched`} {busy} onclick={onwatched} /><IconButton icon={icons.clear} label={`Remove ${card.title} from Continue watching`} {busy} onclick={onremove} /></span>
</div>

<style>
  .wide { position: relative; }
  .remove { position: absolute; top: 0.4rem; right: 0.4rem; display: flex; gap: 0.35rem; }
  .remove > :global(.icon-btn) { border-color: transparent; background: rgb(0 0 0 / 0.6); color: #fff; }
  a { display: flex; flex-direction: column; gap: 0.15rem; min-width: 0; color: var(--text); text-decoration: none; }
  .art { position: relative; aspect-ratio: 16 / 9; margin-bottom: 0.25rem; border: 1px solid var(--border); border-radius: var(--radius-sm); overflow: hidden; background: var(--panel-2);
    transition: transform 0.15s ease, border-color 0.15s ease; }
  .blank { display: grid; place-items: center; height: 100%; padding: 0.75rem; text-align: center; color: var(--muted); }
  .play { position: absolute; inset: 0; margin: auto; display: grid; place-items: center; width: 3rem; height: 3rem; border-radius: 50%; background: rgb(0 0 0 / 0.6); color: #fff;
    transition: background var(--ease); }
  .play span { width: 1.6rem; height: 1.6rem; background: currentColor; mask-size: contain; mask-repeat: no-repeat; mask-position: center; }
  a:focus-visible .art { transform: translateY(-2px); border-color: var(--accent); }
  a:focus-visible .play { background: var(--accent); }
  @media not ((hover: none) and (pointer: coarse)) {
    a:hover .art { transform: translateY(-2px); border-color: var(--accent); }
    a:hover .play { background: var(--accent); }
  }
  .line { position: absolute; inset: auto 0 0; }
  .line :global(progress) { max-width: none; height: 5px; margin: 0; border-radius: 0; }
  .name { font-weight: 600; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
</style>
