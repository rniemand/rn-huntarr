<script lang="ts">
  import { cast, castNext, control, placeOf, running, slide, type Cast } from '../lib/cast.svelte';
  import { message } from '../lib/api';
  import * as icons from '../lib/icons';
  import { clock } from '../lib/scrub.svelte';
  import { navigate } from '../lib/router.svelte';
  import { toast } from '../lib/toast.svelte';
  import IconButton from './IconButton.svelte';

  // CAST-06: the remote for what plays on a TV, on every page. Music that this page's queue belongs to has the player bar.
  const shown = $derived(running().filter((c) => c.id !== cast.follow));
  let drag = $state<{ id: string; to: number } | null>(null);
  let going = $state(false);
  const at = (c: Cast) => (drag?.id === c.id ? drag.to : placeOf(c));
  const says = (c: Cast) => (c.state === 'opening' ? `Opening on ${c.device}…` : c.state === 'paused' ? `Paused on ${c.device}` : c.state === 'waiting' ? `Loading on ${c.device}…` : `Playing on ${c.device}`);
  async function here(c: Cast) {
    await control(c.id, 'stop'); // which keeps the place
    if (c.video) navigate(`/watch/${c.video.app}/${c.video.instance_id}/${c.video.item_id}`);
  }
  async function next(c: Cast) {
    going = true;
    try {
      await castNext(c);
    } catch (e) {
      toast(message(e), false);
    } finally {
      going = false;
    }
  }
</script>

{#each shown as c (c.id)}
  {@const title = c.video?.title ?? c.song?.title ?? ''}
  {@const ready = c.state !== 'opening'}
  <section class="card cast" aria-label={`On ${c.device}`}>
    <span class="icon sign" aria-hidden="true" style:mask-image={`url("${icons.cast}")`}></span>
    <div class="what">
      <strong {title}>{title}{#if c.video?.detail ?? c.song?.artist}<span class="muted">{` · ${c.video?.detail ?? c.song?.artist}`}</span>{/if}</strong>
      <span class="muted small" role="status">{says(c)}</span>
    </div>
    <div class="keys">
      {#if c.video}<IconButton plain icon={icons.back10} label="Back 10 seconds" disabled={!ready} onclick={() => slide(c.id, 'seek', Math.max(0, placeOf(c) - 10))} />{/if}
      <IconButton plain icon={c.state === 'paused' ? icons.play : icons.pause} label={c.state === 'paused' ? 'Play' : 'Pause'} disabled={!ready} onclick={() => control(c.id, c.state === 'paused' ? 'play' : 'pause')} />
      {#if c.video}<IconButton plain icon={icons.forward10} label="Forward 10 seconds" disabled={!ready} onclick={() => slide(c.id, 'seek', placeOf(c) + 10)} />{/if}
      {#if c.video?.next}<IconButton plain icon={icons.skipForward} label={`Next episode: ${c.video.next.code}`} busy={going} onclick={() => next(c)} />{/if}
    </div>
    <div class="seek">
      <span class="small muted">{clock(at(c))}</span>
      <input type="range" min="0" max={c.duration || 0} step="1" value={at(c)} disabled={!ready || !c.duration} aria-label="Seek" aria-valuetext={`${clock(at(c))} of ${clock(c.duration)}`}
        oninput={(e) => (drag = { id: c.id, to: Number(e.currentTarget.value) })} onchange={(e) => { void slide(c.id, 'seek', Number(e.currentTarget.value)); drag = null; }} />
      <span class="small muted">{clock(c.duration)}</span>
    </div>
    <div class="ends">
      {#if c.volume !== null}<input class="volume" type="range" min="0" max="1" step="0.02" value={c.muted ? 0 : c.volume} aria-label={`Volume of ${c.device}`} oninput={(e) => slide(c.id, 'volume', Number(e.currentTarget.value))} />{/if}
      {#if c.video}<button type="button" onclick={() => here(c)}>Play here</button>{/if}
      <button type="button" onclick={() => control(c.id, 'stop')}>Stop</button>
    </div>
  </section>
{/each}

<style>
  .cast { display: grid; grid-template-columns: auto minmax(0, 1fr) auto minmax(8rem, 1.4fr) auto; align-items: center; gap: 0.5rem 1rem; margin: 0 0 1rem; padding: 0.6rem 1rem; }
  .sign { width: 1.25rem; height: 1.25rem; color: var(--accent); }
  .what { display: grid; min-width: 0; line-height: 1.3; }
  .what > * { overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
  .keys, .ends, .seek { display: flex; align-items: center; gap: 0.5rem; }
  .seek { font-variant-numeric: tabular-nums; }
  .seek input { flex: 1; min-width: 0; padding: 0; accent-color: var(--accent); }
  .volume { width: 5rem; padding: 0; accent-color: var(--accent); }
  /* on a phone it stays in view, to pause quickly: the player is at the bottom there */
  @media (max-width: 900px) {
    .cast { grid-template-columns: minmax(0, 1fr) auto; padding: 0.5rem 0.75rem; }
    .sign { display: none; }
    .what, .seek { grid-column: 1 / -1; }
    .ends { justify-content: flex-end; flex-wrap: wrap; }
  }
  @media (max-width: 600px) { .cast { position: sticky; top: var(--topbar-height, 0px); z-index: 7; } }
</style>
