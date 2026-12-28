<script lang="ts">
  import { api, get, message, post, put } from '../../lib/api';
  import * as icons from '../../lib/icons';
  import { loadNights, localInput, nights, whenOf, type Night } from '../../lib/nights.svelte';
  import { poller } from '../../lib/poll';
  import { navigate } from '../../lib/router.svelte';
  import { toast } from '../../lib/toast.svelte';
  import IconButton from '../../components/IconButton.svelte';
  import LoadError from '../../components/LoadError.svelte';
  import Modal from '../../components/Modal.svelte';
  import Who from '../../components/Who.svelte';
  import PlanNight from '../../components/media/PlanNight.svelte';
  import MediaHeader from '../../components/media/MediaHeader.svelte';

  // MEDIA-99: what is planned to watch together: answer, start, change or call it off. A message opens it with ?night=, which comes first.
  const asked = Number(new URLSearchParams(location.search).get('night'));
  let error = $state('');
  let busy = $state(0);
  let off = $state.raw<Night | null>(null);
  $effect(() => poller(() => loadNights().then(() => (error = ''), (e) => { if (!nights.list) error = message(e); throw e; }), 30_000).start());
  const list = $derived([...(nights.list ?? [])].sort((a, b) => Number(b.id === asked) - Number(a.id === asked)));
  // MEDIA-103: those that were
  let past = $state.raw<Night[]>([]);
  get<Night[]>('/api/media/nights/past').then((r) => (past = r), (e) => toast(message(e), false));
  const were = (n: Night) => n.guests.map((g) => ({ ...g, says: g.coming === null ? "didn't answer" : g.coming ? "said they'd come" : "couldn't come" }));
  const answers = (n: Night) => n.guests.map((g) => ({ ...g, says: g.coming === null ? 'no answer yet' : g.coming ? 'comes' : "can't come" }));
  async function run(n: Night, what: () => Promise<unknown>) {
    busy = n.id;
    try {
      await what();
    } catch (e) {
      toast(message(e), false);
      await loadNights().catch(() => {});
    } finally {
      busy = 0;
    }
  }
  const answer = (n: Night, coming: boolean) => run(n, async () => {
    await post(`/api/media/nights/${n.id}/answer`, { coming });
    await loadNights();
    toast(coming ? `You're in. You get a reminder ten minutes before.` : `${n.host} knows you can't come.`);
  });
  const start = (n: Night) => run(n, async () => navigate((await post<{ url: string }>(`/api/media/nights/${n.id}/start`)).url));
  let changing = $state.raw<Night | null>(null);
  let [at, least, note] = $state(['', '', '']);
  let others = $state.raw<{ id: number; username: string }[]>([]); // who could be asked too
  let more = $state<number[]>([]);
  function change(n: Night) {
    [others, more] = [[], []];
    get<typeof others>(`/api/media/${n.instance_id}/recommend/${n.item_id}`).then((all) => { if (changing === n) others = all.filter((o) => !n.guests.some((g) => g.name === o.username)); }).catch(() => {}); // an extra
    const now = localInput(new Date());
    [changing, at, note] = [n, localInput(new Date(n.at)), n.note];
    least = at < now ? at : now; // one that has begun can have another note
  }
  const save = (n: Night) => run(n, async () => {
    const moved = at !== localInput(new Date(n.at));
    await put(`/api/media/nights/${n.id}`, { at: moved ? new Date(at).toISOString() : n.at, note, users: more });
    changing = null;
    await loadNights();
    toast(moved ? `Moved ${n.title}: ${whenOf(new Date(at).toISOString())}. Everyone you invited gets a message.` : more.length ? `Invited ${more.length === 1 ? others.find((o) => o.id === more[0])?.username : `${more.length} more`} to ${n.title}.` : 'Changed the note.');
  });
  const callOff = (n: Night) => run(n, async () => {
    await api('DELETE', `/api/media/nights/${n.id}`);
    off = null;
    await loadNights();
    toast(`Called off ${n.title}. Who would come gets a message.`);
  });
</script>

<MediaHeader>
  <h1>Movie nights</h1>
  {#if error}
    <LoadError text={error} retry={loadNights} />
  {:else if !nights.list}
    <div class="skeleton" role="status" aria-label="Loading"></div>
  {:else}
    {#if asked && !list.some((n) => n.id === asked)}<p class="note">That one is over, or was called off.</p>{/if}
    {#each list as n (n.id)}
      <section class="card">
        <div class="what">
          <h2><a href={`/media/${n.kind}/${n.instance_id}/${n.item_id}`}>{n.title}</a></h2>
          <p><strong>{whenOf(n.at)}</strong> · {n.mine ? 'planned by you' : `planned by ${n.host}`}</p>
          {#if n.note}<p>“{n.note}”</p>{/if}
          <ul>{#each answers(n) as g (g.name)}<li><Who name={g.name} /> <span class="muted small">{g.says}</span></li>{/each}</ul>
        </div>
        <div class="buttons">
          {#if n.open && (n.mine || n.coming !== false)}<IconButton labelled tone="primary" icon={icons.play} busy={busy === n.id} onclick={() => start(n)} text="Watch together" label={`Watch ${n.title} together now`} />{/if}
          {#if n.mine}<button type="button" disabled={busy === n.id} aria-label={`Change ${n.title}`} onclick={() => change(n)}>Change</button>
            <button type="button" class="danger" disabled={busy === n.id} aria-label={`Call off ${n.title}`} onclick={() => (off = n)}>Call it off</button>
          {:else}
            <button type="button" class:primary={n.coming === null && !n.open} aria-pressed={n.coming === true} disabled={busy === n.id || n.coming === true} onclick={() => answer(n, true)}>{n.coming ? "You're coming" : "I'm coming"}</button>
            <button type="button" aria-pressed={n.coming === false} disabled={busy === n.id || n.coming === false} onclick={() => answer(n, false)}>{n.coming === false ? "You can't come" : "I can't"}</button>
          {/if}
        </div>
      </section>
    {:else}
      <p class="muted">Nothing planned. On a movie's or show's page, press More, then Plan a night, to invite others to watch it together.</p>
    {/each}
    {#if past.length}
      <h2 class="past">Past nights</h2>
      {#each past as n (n.id)}
        <section class="card">
          <div class="what">
            <h3><a href={`/media/${n.kind}/${n.instance_id}/${n.item_id}`}>{n.title}</a></h3>
            <p>{whenOf(n.at)} · {n.mine ? 'planned by you' : `planned by ${n.host}`}</p>
            {#if n.note}<p>“{n.note}”</p>{/if}
            <ul>{#each were(n) as g (g.name)}<li><Who name={g.name} /> <span class="muted small">{g.says}</span></li>{/each}</ul>
          </div>
          <div class="buttons"><PlanNight id={n.instance_id} itemId={String(n.item_id)} title={n.title} who={[n.host, ...n.guests.map((g) => g.name)]} text="Plan another" /></div>
        </section>
      {/each}
    {/if}
  {/if}
</MediaHeader>

<Modal bind:open={() => off !== null, (v) => { if (!v) off = null; }} title="Call it off">
  <p>Call off <strong>{off?.title}</strong>, {off && whenOf(off.at)}? Everyone who didn't say no gets a message.</p>
  <div class="actions"><button type="button" onclick={() => (off = null)}>Keep it</button> <button type="button" class="danger" disabled={busy !== 0} onclick={() => off && callOff(off)}>Call it off</button></div>
</Modal>

<Modal bind:open={() => changing !== null, (v) => { if (!v) changing = null; }} title={`Change ${changing?.title ?? ''}`}>
  <form onsubmit={(e) => { e.preventDefault(); if (changing) void save(changing); }}>
    <label>When <input type="datetime-local" bind:value={at} min={least} required /></label>
    <label>Note <input bind:value={note} maxlength="200" placeholder="I bring popcorn (optional)" /></label>
    {#if others.length}
      <fieldset>
        <legend>Invite too</legend>
        {#each others as o (o.id)}<label class="check"><input type="checkbox" bind:group={more} value={o.id} /> <Who name={o.username} /></label>{/each}
      </fieldset>
    {/if}
    <p class="muted small">With another time, everyone you invited gets a message. Who comes, still comes; who couldn't is asked again.</p>
    <div class="actions"><button type="button" onclick={() => (changing = null)}>Cancel</button> <button class="primary" disabled={busy !== 0 || !at}>Save</button></div>
  </form>
</Modal>

<style>
  section { display: flex; flex-wrap: wrap; align-items: center; justify-content: space-between; gap: 0.75rem 1.5rem; margin-bottom: 1rem; max-width: 60rem; }
  .what { min-width: 0; overflow-wrap: anywhere; }
  h2, h3, p { margin: 0 0 0.35rem; }
  .past { margin-top: 2rem; }
  h3 { font-size: 1.05rem; }
  h2 a, h3 a { color: inherit; }
  ul { display: flex; flex-wrap: wrap; gap: 0.35rem 1.25rem; list-style: none; margin: 0.5rem 0 0; padding: 0; }
  .buttons { display: flex; flex-wrap: wrap; gap: 0.5rem; }
  fieldset { border: 0; margin: 0; padding: 0; display: grid; gap: 0.4rem; max-height: 30vh; overflow-y: auto; overflow-wrap: anywhere; }
  legend { margin-bottom: 0.4rem; font-weight: 600; }
  .actions { display: flex; justify-content: flex-end; gap: 0.5rem; margin-top: 1rem; }
</style>
