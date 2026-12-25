<script lang="ts">
  import { cast, control, placeOf, running, slide, tracks, type Cast } from '../lib/cast.svelte';
  import { message } from '../lib/api';
  import * as icons from '../lib/icons';
  import { clock } from '../lib/scrub.svelte';
  import { navigate } from '../lib/router.svelte';
  import { toast } from '../lib/toast.svelte';
  import { skippable } from '../lib/watch';
  import IconButton from './IconButton.svelte';
  import Modal from './Modal.svelte';

  // CAST-06, 11, 13: the remote for what plays on a TV, on every page. Music that this page's queue belongs to has the player bar.
  const shown = $derived(running().filter((c) => c.id !== cast.follow));
  let drag = $state<{ id: string; to: number } | null>(null);
  let going = $state(false);
  const at = (c: Cast) => (drag?.id === c.id ? drag.to : placeOf(c));
  const says = (c: Cast) => (c.asking && c.state === 'paused' ? `Still watching? It waits on ${c.device}` : c.state === 'opening' ? `Opening on ${c.device}…` : c.state === 'paused' ? `Paused on ${c.device}` : c.state === 'waiting' ? `Loading on ${c.device}…` : `Playing on ${c.device}`)
    + (c.by ? ` · started by ${c.by}` : '') + (c.sleep_end ? ' · stops after this one' : c.sleep_at ? ` · stops at ${new Date(c.sleep_at).toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' })}` : '');
  async function here(c: Cast) {
    await control(c.id, 'stop'); // which keeps the place
    if (c.video) navigate(`/watch/${c.video.app}/${c.video.instance_id}/${c.video.item_id}`);
  }
  async function next(c: Cast) {
    going = true;
    await control(c.id, 'next');
    going = false;
  }
  const skipOf = (c: Cast) => (c.video && c.state !== 'opening' ? skippable(c.video.skips, placeOf(c), c.duration, !!c.video.next) : null);
  const nextOf = (c: Cast) => [c.video!.next!.code, c.video!.next!.title].filter(Boolean).join(' · ');

  // CAST-11
  let choosing = $state<string | null>(null);
  let changing = $state(false);
  const chosen = $derived(shown.find((c) => c.id === choosing && c.video));
  async function change(c: Cast, subtitle: string | null, audio: number | null) {
    changing = true;
    try {
      await tracks(c, subtitle, audio);
    } catch (e) {
      toast(message(e), false);
    } finally {
      changing = false;
    }
  }
</script>

{#each shown as c (c.id)}
  {@const title = c.video?.title ?? c.song?.title ?? ''}
  {@const ready = c.state !== 'opening'}
  {@const skip = skipOf(c)}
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
      {#if c.video?.next}<IconButton plain icon={icons.skipForward} label={`${c.video.next.instance_id ? 'Next on the list' : 'Next episode'}: ${nextOf(c)}`} busy={going} onclick={() => next(c)} />{/if}
      {#if c.video}<IconButton plain icon={icons.subtitles} label="Subtitles, sound and sleep timer" onclick={() => (choosing = c.id)} />{/if}
    </div>
    <div class="seek">
      <span class="small muted">{clock(at(c))}</span>
      <input type="range" min="0" max={c.duration || 0} step="1" value={at(c)} disabled={!ready || !c.duration} aria-label="Seek" aria-valuetext={`${clock(at(c))} of ${clock(c.duration)}`}
        oninput={(e) => (drag = { id: c.id, to: Number(e.currentTarget.value) })} onchange={(e) => { void slide(c.id, 'seek', Number(e.currentTarget.value)); drag = null; }} />
      <span class="small muted">{clock(c.duration)}</span>
    </div>
    <div class="ends">
      {#if c.asking && c.state === 'paused'}<button type="button" class="primary" onclick={() => control(c.id, 'play')}>Go on</button>
      {:else if skip}<button type="button" disabled={going} onclick={() => (skip.to === null ? next(c) : slide(c.id, 'seek', skip.to))}>{skip.to === null && c.video?.next?.instance_id ? 'Next on the list' : skip.label}</button>{/if}
      {#if c.volume !== null}<input class="volume" type="range" min="0" max="1" step="0.02" value={c.muted ? 0 : c.volume} aria-label={`Volume of ${c.device}`} oninput={(e) => slide(c.id, 'volume', Number(e.currentTarget.value))} />{/if}
      {#if c.video && !c.by}<button type="button" onclick={() => here(c)}>Play here</button>{/if}
      <button type="button" onclick={() => control(c.id, 'stop')}>Stop</button>
    </div>
  </section>
{/each}

<Modal bind:open={() => !!chosen, (v) => { if (!v) choosing = null; }} title={`On ${chosen?.device ?? 'the TV'}`}>
  {#if chosen?.video}
    {@const c = chosen}
    {@const v = chosen.video}
    {@const busy = changing || c.state === 'opening'}
    <div class="choices">
      <label>Subtitles
        <select value={v.subtitle ?? ''} disabled={busy || !v.subtitles.length} onchange={(e) => change(c, e.currentTarget.value || null, v.audio_track)}>
          <option value="">{v.subtitles.length ? 'Off' : 'None in this video'}</option>
          {#each v.subtitles as t (t.key)}<option value={t.key}>{t.label}</option>{/each}
        </select>
      </label>
      <label>Sound
        <select value={String(v.audio_track ?? '')} disabled={busy || v.audio_tracks.length < 2} onchange={(e) => change(c, v.subtitle, Number(e.currentTarget.value))}>
          {#each v.audio_tracks as t (t.key)}<option value={String(t.key)}>{t.label}</option>{/each}
        </select>
      </label>
      <label>Sleep timer
        <select value={c.sleep_end ? '-1' : c.sleep_at ? 'on' : '0'} onchange={(e) => control(c.id, 'sleep', Number(e.currentTarget.value))}>
          <option value="0">Off</option>
          {#if c.sleep_at}<option value="on" disabled>At {new Date(c.sleep_at).toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' })}</option>{/if}
          {#each [15, 30, 60] as m (m)}<option value={String(m)}>In {m} minutes</option>{/each}
          <option value="-1">At the end of this one</option>
        </select>
      </label>
    </div>
    <p class="muted small" role="status">{busy ? 'Getting the video ready…' : 'Another subtitle or sound makes the TV load the video again, from the same place. What comes next has it too.'}</p>
  {/if}
</Modal>

<style>
  .cast { display: grid; grid-template-columns: auto minmax(0, 1fr) auto minmax(8rem, 1.4fr) auto; align-items: center; gap: 0.5rem 1rem; margin: 0 0 1rem; padding: 0.6rem 1rem; }
  .sign { width: 1.25rem; height: 1.25rem; color: var(--accent); }
  .what { display: grid; min-width: 0; line-height: 1.3; }
  .what > * { overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
  .keys, .ends, .seek { display: flex; align-items: center; gap: 0.5rem; }
  .seek { font-variant-numeric: tabular-nums; }
  .seek input { flex: 1; min-width: 0; padding: 0; accent-color: var(--accent); }
  .choices { display: grid; gap: 0.9rem; }
  .choices label { display: grid; gap: 0.3rem; }
  .choices select { width: 100%; }
  .volume { width: 5rem; padding: 0; accent-color: var(--accent); }
  @media (max-width: 1250px) {
    .cast { grid-template-columns: auto minmax(0, 1fr) auto auto; }
    .seek { grid-column: 1 / -1; order: 1; }
  }
  /* on a phone it stays in view, to pause quickly: the player is at the bottom there */
  @media (max-width: 900px) {
    .cast { grid-template-columns: minmax(0, 1fr) auto; padding: 0.5rem 0.75rem; }
    .sign { display: none; }
    .what, .seek { grid-column: 1 / -1; order: 0; }
    .ends { justify-content: flex-end; flex-wrap: wrap; }
  }
  @media (max-width: 600px) { .cast { position: sticky; top: var(--topbar-height, 0px); z-index: 7; } }
</style>
