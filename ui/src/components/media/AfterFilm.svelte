<script lang="ts">
  import { get } from '../../lib/api';
  import { afterFilm, keyOf, type MediaMore, type MediaTitle } from '../../lib/media';
  import { navigate } from '../../lib/router.svelte';
  import Thumbs from './Thumbs.svelte';

  // WATCH-57: at the end of a film: a thumb for it and, unless its series goes on (similar off), films like it that weren't watched. An extra: when they can't be read there are none.
  let { id, itemId, title, similar }: { id: string; itemId: string; title: string; similar: boolean } = $props();
  let list = $state.raw<MediaTitle[]>([]);
  let faceless = $state.raw(new Set<string>());
  $effect(() => {
    if (!similar) return;
    let gone = false;
    get<MediaMore>(`/api/media/${id}/more/${itemId}`).then((m) => { if (!gone) list = afterFilm(m); }).catch(() => {});
    return () => { gone = true; };
  });
  /** In the player's place in the history: Back from there goes to where the film was opened, not to its end. */
  function open(e: MouseEvent, href: string) {
    if (e.button || e.metaKey || e.ctrlKey || e.shiftKey || e.altKey) return;
    e.preventDefault();
    navigate(href, true);
  }
</script>

<div class="liked"><span>Did you like it?</span> <Thumbs {id} {itemId} {title} /></div>
{#if list.length}
  <p id="like-it">More like this</p>
  <ul aria-labelledby="like-it">
    {#each list as t (keyOf(t))}
      {@const href = `/media/${t.kind}/${t.instance_id}/${t.id}`}
      <li><a {href} onclick={(e) => open(e, href)}>
        {#if t.poster && !faceless.has(t.poster)}<img src={t.poster} alt="" onerror={() => (faceless = new Set(faceless).add(t.poster!))} />{:else}<span class="blank" aria-hidden="true"></span>{/if}
        <span class="name">{t.title}</span>
      </a></li>
    {/each}
  </ul>
{/if}

<style>
  .liked { display: flex; align-items: center; justify-content: center; gap: 0.75rem; margin-bottom: 0.75rem; }
  p { margin: 0 0 0.5rem; }
  ul { display: grid; grid-template-columns: repeat(4, minmax(0, 5.5rem)); justify-content: center; gap: 0.6rem; list-style: none; margin: 0 0 0.9rem; padding: 0; }
  a { display: grid; gap: 0.25rem; color: inherit; text-decoration: none; font-size: 0.8rem; }
  a:is(:hover, :focus-visible) .name { text-decoration: underline; }
  img, .blank { display: block; width: 100%; aspect-ratio: 2 / 3; object-fit: cover; border-radius: var(--radius-sm); background: rgb(255 255 255 / 0.12); }
  .name { overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
  @media (max-height: 480px) { ul { grid-template-columns: repeat(4, 3.25rem); margin-bottom: 0.5rem; } .liked, p { margin-bottom: 0.25rem; } } /* a phone on its side */
</style>
