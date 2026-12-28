<script lang="ts">
  import { songMenu, closeSongMenu } from '../lib/songMenu.svelte';
  import { playNow, playNext, enqueue, entry, type QueueItem } from '../lib/player.svelte';
  import { toSaved } from '../lib/savedTracks';
  import { route, navigate } from '../lib/router.svelte';
  import { toast } from '../lib/toast.svelte';
  import RatingStars from './RatingStars.svelte';
  import PlayCount from './PlayCount.svelte';
  import { message } from '../lib/api';
  import { canSave, isSaved, removeSongs, saveSongs } from '../lib/offline.svelte';
  import LikeButton from './LikeButton.svelte';
  import AddToPlaylist from './AddToPlaylist.svelte';
  import Modal from './Modal.svelte';
  import RadioChoices from './RadioChoices.svelte';
  import ReportProblem from './media/ReportProblem.svelte';

  // UI-31: the song menu, mounted once in the layout: Play, Play next, Add to queue, Add to playlist, like and rate, and
  // the song's album and artist pages. It closes on a pick, Escape, a click elsewhere, scrolling or leaving the page.
  const item = $derived(songMenu.item);
  let radio = $state.raw<QueueItem | null>(null); // PLAY-33: the song it starts from
  let reported = $state.raw({ id: '', itemId: 0, title: '' }); // PROB-09
  let reporting = $state(false);
  let menu = $state<HTMLDivElement>();
  let adder = $state<AddToPlaylist>();
  let adding = $state<ReturnType<typeof toSaved>>(null);
  let pos = $state({ x: 0, y: 0 });
  let returnTo: Element | null = null;

  $effect(() => {
    if (!item || !menu) return;
    returnTo = document.activeElement;
    const { width, height } = menu.getBoundingClientRect();
    const x = Math.max(8, Math.min(songMenu.x - (songMenu.x + width > innerWidth - 8 ? width : 0), innerWidth - width - 8));
    const y = songMenu.y + height > innerHeight - 8 ? Math.max(8, songMenu.y - height) : songMenu.y;
    pos = { x, y };
    menu.querySelector<HTMLElement>('[role=menuitem]:not(:disabled)')?.focus();
  });
  $effect(() => {
    void route.path;
    closeSongMenu();
  });

  function close(refocus = true) {
    closeSongMenu();
    if (refocus && returnTo instanceof HTMLElement) returnTo.focus();
  }
  function act(run: (song: NonNullable<typeof item>) => void) {
    const song = item;
    close();
    if (song) run(song);
  }
  function onkey(e: KeyboardEvent) {
    if (!item || !menu) return;
    if (e.key === 'Escape') return void (e.preventDefault(), close());
    if (e.key !== 'ArrowDown' && e.key !== 'ArrowUp') return;
    e.preventDefault();
    const items = [...menu.querySelectorAll<HTMLElement>('[role=menuitem]:not(:disabled)')];
    const at = items.indexOf(document.activeElement as HTMLElement);
    items[(at + (e.key === 'ArrowDown' ? 1 : items.length - 1)) % items.length]?.focus();
  }
  const outside = (e: Event) => item && menu && !(e.target instanceof Node && menu.contains(e.target)) && close(false);
</script>

<svelte:window onkeydown={onkey} onpointerdown={outside} onresize={() => item && close(false)}
  onscroll={() => item && close(false)} />

{#if item}
  {@const playable = item.trackFileId > 0}
  <div class="song-menu" role="menu" aria-label={`${item.title}: actions`} bind:this={menu} style:left={`${pos.x}px`} style:top={`${pos.y}px`}>
    <p class="head small"><strong>{item.title}</strong><span class="muted">{item.artist}</span>{#if item.trackId != null}<span class="muted">Plays: <PlayCount {item} /></span>{/if}</p><!-- PLAY-29 -->
    <button type="button" role="menuitem" disabled={!playable} onclick={() => act((s) => playNow([entry(s)]))}>Play</button>
    <button type="button" role="menuitem" disabled={!playable} onclick={() => act((s) => { playNext([entry(s)]); toast(`${s.title} plays next.`); })}>Play next</button>
    <button type="button" role="menuitem" disabled={!playable} onclick={() => act((s) => { enqueue([entry(s)]); toast(`Added ${s.title} to the queue.`); })}>Add to queue</button>
    {#if item.trackId != null}
      <button type="button" role="menuitem" onclick={() => act((s) => (radio = s))}>Start a radio…</button>
      <button type="button" role="menuitem" onclick={() => act((s) => { adding = toSaved(s); queueMicrotask(() => adder?.show()); })}>Add to playlist…</button>
      <div class="rate"><LikeButton {item} onerror={(t) => toast(t, false)} /><RatingStars {item} onerror={(t) => toast(t, false)} /></div>
    {/if}
    {#if playable}<!-- LIB-51 -->
      <a role="menuitem" href={`/api/instances/${item.instanceId}/trackfiles/${item.trackFileId}/stream?download=true`} target="_blank" rel="noopener noreferrer" onclick={() => close()}>Download</a>
    {/if}
    {#if playable && canSave}<!-- PLAY-42 -->
      {@const there = isSaved(item)}
      <button type="button" role="menuitem" onclick={() => act((s) => { (there ? removeSongs([s]) : saveSongs([entry(s)])).then(() => toast(there ? `Removed ${s.title} from this device.` : `Saved ${s.title} on this device.`), (e) => toast(message(e), false)); })}>{there ? 'Remove from this device' : 'Save on this device'}</button>
    {/if}
    {#each songMenu.extra as x (x.label)}
      <button type="button" role="menuitem" disabled={x.disabled} onclick={() => act(() => x.run())}>{x.label}</button>
    {/each}
    <hr />
    <button type="button" role="menuitem" onclick={() => act((s) => navigate(s.albumUrl))}>Go to album</button>
    {#if item.artistId != null}
      <button type="button" role="menuitem" onclick={() => act((s) => navigate(`/lidarr/${s.instanceId}/${s.artistId}`))}>Go to artist</button>
    {/if}
    {#if item.trackId != null}<button type="button" role="menuitem" onclick={() => act((s) => { reported = { id: s.instanceId, itemId: s.trackId!, title: s.title }; reporting = true; })}>Report a problem…</button>{/if}
  </div>
{/if}

<ReportProblem bare music="song" bind:open={reporting} {...reported} />

<Modal bind:open={() => radio !== null, (v) => { if (!v) radio = null; }} title="Start a radio">
  {#if radio}
    <p class="muted small">Random songs, one after another{radio.trackFileId > 0 ? `, starting with “${radio.title}”` : ''}. They replace the queue.</p>
    <RadioChoices track={radio} from={radio.trackFileId > 0 ? radio : null} onstart={() => (radio = null)} />
  {/if}
</Modal>

<AddToPlaylist bind:this={adder} button={false} songs={() => (adding ? [adding] : [])} />

<style>
  .song-menu { position: fixed; z-index: 50; max-height: calc(100dvh - 1rem); overflow-y: auto; min-width: 12rem; max-width: 18rem; display: grid; padding: 0.3rem;
    border: 1px solid var(--border); border-radius: var(--radius-sm); background: var(--panel); box-shadow: 0 10px 28px rgb(0 0 0 / 0.35); }
  .head { display: grid; margin: 0; padding: 0.3rem 0.6rem 0.4rem; line-height: 1.3; }
  .head > * { overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
  [role='menuitem'] { justify-content: flex-start; text-align: left; min-height: 0; padding: 0.4rem 0.6rem; border: none; background: none; font: inherit; color: inherit; text-decoration: none; }
  [role='menuitem']:is(:hover, :focus-visible):not(:disabled) { background: var(--panel-2); }
  .rate { display: flex; align-items: center; gap: 0.25rem; padding: 0.15rem 0.35rem; }
  hr { width: 100%; margin: 0.25rem 0; border: none; border-top: 1px solid var(--border); }
</style>
