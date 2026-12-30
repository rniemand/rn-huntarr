<script lang="ts">
  import { untrack } from 'svelte';
  import { api, get, message, post } from '../../lib/api';
  import { episodeChoices, episodesFrom, type Episodes } from '../../lib/episodes';
  import * as icons from '../../lib/icons';
  import { spaced } from '../../lib/library';
  import { onDay } from '../../lib/media';
  import { lookupPath, urlParam } from '../../lib/url';
  import { isTitleLink, sharedTerm } from '../../lib/titleLink';
  import { navigate } from '../../lib/router.svelte';
  import { filterRequests, statuses, together, askFor, declined, loadRequests, news, releaseText, requests, sawAnswers, seasonText, state as stateOf, waits, type Hit, type HitKind, type MediaRequest, type RequestHit, type RequestRules } from '../../lib/requests.svelte';
  import { session } from '../../lib/session.svelte';
  import { poller } from '../../lib/poll';
  import { loadSources, sources } from '../../lib/titles.svelte';
  import { toast } from '../../lib/toast.svelte';
  import IconButton from '../../components/IconButton.svelte';
  import LoadError from '../../components/LoadError.svelte';
  import MediaHeader from '../../components/media/MediaHeader.svelte';
  import Overview from '../../components/Overview.svelte';
  import PushToggle from '../../components/media/PushToggle.svelte';
  import Modal from '../../components/Modal.svelte';
  import Suggestions from '../../components/media/Suggestions.svelte';
  import Who from '../../components/Who.svelte';

  // REQ-02..04: a user finds a movie or show and asks for it; an admin sees what everyone asked for, and answers.
  const admin = session.role === 'admin';
  let error = $state('');
  const failed = (e: unknown) => toast(message(e), false);
  const load = () => loadRequests(true).then(() => (error = '')).catch((e) => (requests.list ? failed(e) : (error = message(e))));
  const poll = poller(load, 30000); // REQ-09
  $effect(() => { void poll.run(); return poll.start(); });
  $effect(() => { if (!admin && news().length) sawAnswers(); }); // REQ-08

  let rules = $state<RequestRules | null>(null); // REQ-14
  const loadRules = () => (admin ? Promise.resolve() : get<RequestRules>('/api/media/requests/rules').then((r) => void (rules = r)).catch(() => {})); // asking says it too
  void loadRules();
  // REQ-18: movies and shows together, of whichever there is an app
  const has = (app: string) => !!sources.list?.some((s) => s.app === app);
  const videos = $derived(([['movie', 'radarr'], ['show', 'sonarr']] as const).filter(([, app]) => !sources.list || has(app)).map(([k]) => k));
  // REQ-23: music apart, as a name fits too many songs' artists and albums
  const groups = $derived<[string, HitKind[]][]>([...(videos.length ? [[videos.length === 2 ? 'Movies and shows' : videos[0] === 'movie' ? 'Movies' : 'Shows', videos] as [string, HitKind[]]] : []),
    ...(has('lidarr') ? [['Artists', ['artist']], ['Albums', ['album']]] as [string, HitKind[]][] : [])]);
  let chosen = $state(0);
  const kinds = $derived((groups[chosen] ?? groups[0])?.[1] ?? []);
  const kindNames = { movie: 'Movie', show: 'Show', artist: 'Artist', album: 'Album' };
  const looking = $derived(`Find ${kinds.length === 2 ? 'a movie or show' : `${kinds[0] === 'artist' || kinds[0] === 'album' ? 'an' : 'a'} ${kinds[0] ?? 'movie'}`} by name`);
  // REQ-32: which Radarr, Sonarr or Lidarr to ask, when there are several; the primary one first
  const appOf = { movie: 'radarr', show: 'sonarr', artist: 'lidarr', album: 'lidarr' } as const;
  const several = (app: string) => { const all = (sources.list ?? []).filter((s) => s.app === app); return all.length > 1 ? all.sort((a, b) => Number(b.primary) - Number(a.primary) || a.name.localeCompare(b.name)) : []; };
  let picks = $state<Record<string, string>>({});
  const from = (kind: HitKind) => (picks[appOf[kind]] ? `&instance=${picks[appOf[kind]]}` : '');
  const nameOf = (r: MediaRequest) => several(appOf[r.kind]).find((s) => s.instance_id === r.instance_id)?.name;
  let term = $state(urlParam('term') ?? sharedTerm(new URLSearchParams(location.search))); // REQ-12: what a search here didn't find; REQ-28: shared from another app
  let found = $state<Hit[] | null>(null);
  let searched = $state('');
  let searching = $state(false);
  let working = $state<number | string | null>(null); // a hit's, or a request's id
  const hitKey = (h: Hit) => `${h.kind}/${h.mbid ?? h.tmdb ?? h.key}`;

  async function find(e?: SubmitEvent) {
    e?.preventDefault();
    const q = term.trim();
    if (!q || searching) return;
    searching = true;
    const link = isTitleLink(q);
    if (link && videos.length) chosen = 0; // REQ-28: whatever was being looked for
    try {
      const read = await Promise.allSettled(kinds.map((kind) => get<{ instance_id: string; results: RequestHit[] }>(`/api/media/requests/search?kind=${kind}&term=${encodeURIComponent(q)}${from(kind)}`)
        .then(({ instance_id, results }) => results.map((hit, at) => ({ ...hit, kind, instance_id, at })))));
      const lost = read.filter((r) => r.status === 'rejected');
      if (lost.length === read.length) throw lost[0]?.reason;
      if (lost.length && !link) failed(lost[0].reason); // the other app's still show; a link is only one app's
      const exact = (h: Hit) => Number(spaced(h.title) === spaced(q));
      // those with just that name, then in turns, each app's best first
      const hits = read.flatMap((r) => (r.status === 'fulfilled' ? r.value : [])).sort((a, b) => exact(b) - exact(a) || a.at - b.at);
      [found, searched] = [hits, link ? 'this link' : `“${q}”`];
      if (link && !hits.length && lost.length) failed(lost[0].reason);
    } catch (err) {
      failed(err);
    } finally {
      searching = false;
    }
  }
  if (!admin && untrack(() => term).trim()) void Promise.resolve(sources.list ?? loadSources().catch(() => {})).then(() => { // which kinds there are is asked first
    if (urlParam('kind') === 'artist') chosen = Math.max(0, groups.findIndex(([, k]) => k.includes('artist')));
    return find();
  });
  // REQ-28: an admin adds it at once: to the title's page when it is here, else to the search that adds it
  let looked = $state('');
  if (admin && untrack(() => term).trim() && location.search) void (async () => {
    looked = 'Looking up what you shared…';
    await Promise.resolve(sources.list ?? loadSources().catch(() => {}));
    await find();
    const hit = found?.[0];
    if (hit?.here && hit.item_id) return navigate(page(hit), true);
    const app = (hit?.kind ?? videos[0]) === 'show' ? 'sonarr' : 'radarr';
    if (hit || !isTitleLink(term)) return navigate(lookupPath(app, hit && isTitleLink(term) ? `${app === 'radarr' ? 'tmdb' : 'tvdb'}:${hit.key}` : term.trim()), true);
    looked = "Radarr and Sonarr don't know what you shared.";
  })();
  // REQ-10: a show with several seasons asks which; of one that is here, those that aren't
  let picking = $state<Hit | null>(null);
  let picked = $state<number[]>([]);
  const missing = (hit: RequestHit) => (hit.seasons ?? []).filter((s) => !s.here);
  async function pick(hit: Hit) {
    if (hit.tmdb) { // REQ-21: a suggested show: Sonarr knows its seasons
      working = hitKey(hit);
      try {
        const { results } = await get<{ results: RequestHit[] }>(`/api/media/requests/search?kind=show&tmdb=${hit.tmdb}${from('show')}`);
        if (!results.length) return void toast(`Sonarr doesn't know ${named(hit)}.`, false);
        Object.assign(hit, { ...results[0], poster: hit.poster, tmdb: null });
      } catch (e) {
        return failed(e);
      } finally {
        working = null;
      }
    }
    if (!hit.here && (hit.seasons?.length ?? 0) < 2) return void ask(hit);
    [picking, picked] = [hit, hit.here ? [] : missing(hit).map((s) => s.number)];
  }
  let note = $state(''); // REQ-24
  async function ask(hit: Hit, seasons: number[] | null = null) {
    working = hitKey(hit);
    try {
      const done = await askFor(hit.instance_id, hit.key, named(hit), seasons, { ...(hit.mbid && { mbid: hit.mbid, album: hit.kind === 'album' }), ...(note.trim() && { note }) });
      note = '';
      hit.requested = true;
      picking = null;
      toast(done);
      void loadRules();
      await load();
    } catch (e) {
      failed(e);
    } finally {
      working = null;
    }
  }
  const named = (r: { title: string; year: number | null; artist: string | null }) => `${r.title}${r.artist ? ` by ${r.artist}` : ''}${r.year ? ` (${r.year})` : ''}`;

  async function change(r: MediaRequest, run: () => Promise<unknown>, done: string, undo?: () => unknown) {
    working = r.id;
    try {
      await run();
      toast(done, true, undo && { label: 'Undo', run: undo });
      await load();
      return true;
    } catch (e) {
      failed(e);
      return false;
    } finally {
      working = null;
    }
  }
  const remove = (r: MediaRequest, all = [r]) => change(r, () => Promise.all(all.map((x) => api('DELETE', `/api/media/requests/${x.id}`))), waits(r) && !admin ? `Took back the request for ${named(r)}.` : `Removed the request for ${named(r)}.`,
    () => Promise.all(all.map((x) => post(`/api/media/requests/${x.id}/restore`))).then(() => { void loadRules(); return load(); }).catch(failed)); // REQ-16
  // REQ-07
  let declining = $state<MediaRequest | null>(null);
  let reason = $state('');
  async function decline(e: SubmitEvent) {
    e.preventDefault();
    const r = declining!;
    if (await change(r, () => post(`/api/media/requests/${r.id}/decline`, { reason }), `Declined ${named(r)}.`)) declining = null;
  }

  // Approving asks what adding needs, starting with what was chosen last on Discover and Search
  let approving = $state<MediaRequest | null>(null);
  let choices = $state<{ profiles: { id: number; name: string }[]; root_folders: string[] } | null>(null);
  let profile = $state(0);
  let folder = $state('');
  let episodes = $state<Episodes>('all');
  const prefKey = (r: MediaRequest) => `rn-huntarr.home.discover.${r.instance_id}`;
  async function approve(r: MediaRequest) {
    [approving, choices] = [r, null];
    try {
      const got = await get<{ profiles: { id: number; name: string }[]; root_folders: string[] }>(`/api/instances/${r.instance_id}/lookup?term=${r.mbid ? encodeURIComponent(r.artist || r.title) : `${r.kind === 'movie' ? 'tmdb' : 'tvdb'}:${r.key}`}`);
      if (approving !== r) return;
      const last = (() => { try { return JSON.parse(localStorage.getItem(prefKey(r)) ?? '{}') ?? {}; } catch { return {}; } })();
      profile = (got.profiles.find((p) => p.id === last.profile) ?? got.profiles[0])?.id ?? 0;
      folder = got.root_folders.includes(last.folder) ? last.folder : (got.root_folders[0] ?? '');
      episodes = episodesFrom(last.episodes);
      choices = got;
    } catch (e) {
      failed(e);
      if (approving === r) approving = null;
    }
  }
  async function add(e: SubmitEvent) {
    e.preventDefault();
    const r = approving!;
    if (await change(r, () => post(`/api/media/requests/${r.id}/approve`, { quality_profile_id: profile, root_folder: folder || null, ...(r.kind === 'show' && !r.seasons && { monitor: episodes }) }), `Approved ${named(r)}: it is being searched for.`)) approving = null;
  }
  function page(r: { kind: HitKind; instance_id: string; item_id: number | null; mbid: string | null; album_id: number | null }) {
    return `/media/${r.mbid ? 'music' : r.kind}/${r.instance_id}/${r.item_id}${r.album_id ? `/${r.album_id}` : ''}`;
  }
  const list = $derived([...(requests.list ?? [])].sort((a, b) => Number(waits(b)) - Number(waits(a)))); // else the newest first, as they come
  // REQ-25, 26
  let search = $state('');
  let status = $state('');
  const shown = $derived(together(filterRequests(list, search, status)));
  const many = $derived(list.length > 5 || !!search || !!status);
  // REQ-27: several at once, each as what was added last to its app
  let choosing = $state(false);
  let ticked = $state<number[]>([]); // the first request of each entry
  const waiting = $derived(shown.filter((all) => waits(all[0])));
  const chosenOnes = $derived(waiting.filter((all) => ticked.includes(all[0].id)));
  let sure = $state<'' | 'approve' | 'decline'>('');
  async function answerAll(e: SubmitEvent) {
    e.preventDefault();
    const [yes, chosen] = [sure === 'approve', chosenOnes.map((all) => all[0])];
    working = -1;
    const lost: string[] = [];
    for (const r of chosen) // one after another: each adds to the same app
      await post(`/api/media/requests/${r.id}/${yes ? 'approve?usual=true' : 'decline'}`, yes ? {} : { reason }).catch((err) => lost.push(`${named(r)}: ${message(err)}`));
    [working, sure, ticked, choosing] = [null, '', [], false];
    const done = chosen.length - lost.length;
    if (done) toast(`${yes ? 'Approved' : 'Declined'} ${done} ${done === 1 ? 'request' : 'requests'}.`);
    if (lost.length) toast(`Not ${yes ? 'approved' : 'declined'}: ${lost.join(' ')}`, false);
    await load();
  }
</script>

<MediaHeader>
  <h1>Requests</h1>
  {#if looked}<p role="status">{looked}</p>{/if}
  {#if !admin}
    <p class="muted">Ask for {has('lidarr') ? (videos.length ? 'a movie, show, artist or album' : 'an artist or album') : 'a movie or show'} that isn't here yet. {rules?.auto_movies && rules.auto_shows ? 'It is added at once.' : rules?.auto_movies ? 'Movies are added at once, shows once an admin approves.'
      : rules?.auto_shows ? 'Shows are added at once, movies once an admin approves.' : 'It is added once an admin approves.'}{videos.length ? ' You can also paste a link from IMDb or TMDB.' : ''}{has('lidarr') && (rules?.auto_movies || rules?.auto_shows) ? ' Music is added once an admin approves.' : ''}{#if rules?.per_month != null}{' '}You can ask for {rules.per_month} a month, and have {rules.left} left.{/if}{#if (rules?.auto_movies && several('radarr').length) || (rules?.auto_shows && several('sonarr').length)}{' '}Only what you ask of the first one in the list is added at once.{/if}</p>
    <form onsubmit={find}>
      {#if groups.length > 1}
        <select aria-label="What to look for" bind:value={chosen} onchange={() => { found = null; if (term.trim()) void find(); }}>{#each groups as [name], i (name)}<option value={i}>{name}</option>{/each}</select>
      {/if}
      {#each new Set(kinds.map((k) => appOf[k])) as app (app)}
        {@const all = several(app)}
        {#if all.length}
          <select aria-label={`Which ${app === 'radarr' ? 'Radarr' : app === 'sonarr' ? 'Sonarr' : 'Lidarr'} to ask`} value={picks[app] || all[0].instance_id} onchange={(e) => { picks[app] = e.currentTarget.value; found = null; if (term.trim()) void find(); }}>
            {#each all as s (s.instance_id)}<option value={s.instance_id}>{s.name}</option>{/each}
          </select>
        {/if}
      {/each}
      <input type="search" bind:value={term} maxlength="500" placeholder={looking} aria-label={looking} />
      <button class="primary" disabled={searching || !term.trim()}>{searching ? 'Searching…' : 'Search'}</button>
    </form>
    {#if found}
      <p class="muted small" role="status">{found.length ? `Found for ${searched}:` : `Nothing found for ${searched}.`}</p>
      {#if found.some((h) => !h.requested && (!h.here || missing(h).length))}<label class="note">A note with what you ask for (you can leave it out)<input bind:value={note} maxlength="300" placeholder="The one from 1982, please" /></label>{/if}
      <ul>
        {#each found as hit (hitKey(hit))}
          <li>
            {#if hit.poster}<img class:square={hit.mbid} src={hit.poster} alt="" loading="lazy" />{:else}<span class="blank" class:square={hit.mbid}></span>{/if}
            <div class="what">
              {#if hit.here && hit.item_id}<a class="title" href={page(hit)}>{named(hit)}</a>{:else}<span class="title">{named(hit)}</span>{/if}<!-- REQ-19 -->
              <span class="muted small">{[kindNames[hit.kind], !hit.here && hit.release && releaseText(hit.release)].filter(Boolean).join(' · ')}</span>
              {#if hit.overview}<div class="muted small"><Overview plain lines={2} text={hit.overview} /></div>{/if}
            </div>
            {#if hit.here}<span class="badge good">In the library</span>{:else if hit.requested}<span class="badge good">Requested</span>{/if}
            {#if hit.here ? missing(hit).length : !hit.requested}
              <button type="button" disabled={working !== null} aria-label={`Request ${hit.here ? 'more seasons of ' : ''}${named(hit)}`} onclick={() => pick(hit)}>{hit.here ? 'More seasons' : 'Request'}</button>
            {/if}
          </li>
        {/each}
      </ul>
    {/if}
    {#if !found && sources.list}<Suggestions {from} kinds={[...videos, ...(has('lidarr') ? ['artist' as const] : [])]} working={working !== null} onask={(hit) => void pick(hit)} />{/if}
    <h2>Your requests</h2>
  {/if}
  <PushToggle />
  {#if error}
    <LoadError text={error} retry={load} />
  {:else if !requests.list}
    <div class="skeleton" role="status" aria-label="Loading"></div>
  {:else if !list.length}
    <p class="muted">{admin ? `Nobody asked for anything. Users ask for ${has('lidarr') ? 'movies, shows and music' : 'movies and shows'} here, and you approve or decline.` : 'Nothing yet.'}</p>
  {:else}
    {#if many}
      <div class="tools">
        <input type="search" class="small" bind:value={search} placeholder={admin ? 'Search title or person' : 'Search title'} aria-label={admin ? 'Search the requests by title or person' : 'Search your requests by title'} />
        <select class="small" aria-label="Status" bind:value={status}><option value="">Any status</option>{#each Object.entries(statuses) as [k, [label]] (k)}<option value={k}>{label}</option>{/each}</select>
      </div>
      {#if !shown.length}<p class="muted" role="status">No requests match. <button type="button" class="link" onclick={() => ([search, status] = ['', ''])}>Show all</button></p>{/if}
    {/if}
    {#if admin && waiting.length > 1}
      <div class="several">
        <button type="button" class="small" aria-pressed={choosing} onclick={() => { choosing = !choosing; ticked = []; }}>{choosing ? 'Done' : 'Answer several'}</button>
        {#if choosing}
          <label class="check all"><input type="checkbox" checked={chosenOnes.length === waiting.length} indeterminate={chosenOnes.length > 0 && chosenOnes.length < waiting.length} onchange={(e) => (ticked = e.currentTarget.checked ? waiting.map((all) => all[0].id) : [])} /> All {waiting.length}</label>
          <button type="button" class="primary small" disabled={!chosenOnes.length || working !== null} onclick={() => (sure = 'approve')}>Approve {chosenOnes.length || ''}</button>
          <button type="button" class="small" disabled={!chosenOnes.length || working !== null} onclick={() => { [sure, reason] = ['decline', '']; }}>Decline {chosenOnes.length || ''}</button>
        {/if}
      </div>
    {/if}
    <ul>
      {#each shown as all (all[0].id)}
        {@const r = all[0]}
        {@const [text, tone] = stateOf(r)}
        <li>
          {#if choosing && waits(r)}<input type="checkbox" class="tick" bind:group={ticked} value={r.id} aria-label={`Select ${named(r)}`} />{/if}
          {#if r.poster}<img class:square={r.mbid} src={r.poster} alt="" loading="lazy" />{:else}<span class="blank" class:square={r.mbid}></span>{/if}
          <div class="what">
            {#if r.item_id !== null}<a class="title" href={page(r)}>{named(r)}</a>{:else}<span class="title">{named(r)}</span>{/if}
            <span class="muted small">{[kindNames[r.kind], nameOf(r), seasonText(r.seasons), r.rest && 'the missing episodes', onDay(r.created_at)].filter(Boolean).join(' · ')}</span>
            {#if admin}<span class="small whose">{#each new Set(all.map((x) => x.username)) as name (name)}<Who {name} />{/each}</span>{/if}
            <span class="badge {tone}">{text}</span>
            {#each all.filter((x) => x.note) as x (x.id)}<span class="small">{all.length > 1 ? `${x.username}: ` : ''}“{x.note}”</span>{/each}
            {#if r.progress !== null && !r.ready}<progress value={r.progress} aria-label={`Download of ${named(r)}`}></progress>{/if}
            {#if r.reason && (r.item_id === null || r.seasons)}<span class="small">“{r.reason}”</span>{/if}
          </div>
          {#if admin && waits(r) && choosing}
            <!-- answered together -->
          {:else if admin && waits(r)}
            <div class="acts">
            <button type="button" class="primary" disabled={working !== null} aria-label={`Approve ${named(r)}`} onclick={() => approve(r)}>Approve</button>
            <button type="button" disabled={working !== null} aria-label={`Decline ${named(r)}`} onclick={() => { [declining, reason] = [r, '']; }}>Decline</button>
            </div>
          {:else}
            {#if admin && declined(r)}<button type="button" disabled={working !== null} aria-label={`Approve ${named(r)} anyway`} onclick={() => approve(r)}>Approve anyway</button>{/if}<!-- REQ-04 -->
            <IconButton plain icon={icons.clear} disabled={working !== null} label={`${waits(r) ? 'Take back' : 'Remove'} the request for ${named(r)}`} onclick={() => remove(r, all)} />
          {/if}
        </li>
      {/each}
    </ul>
  {/if}
</MediaHeader>

<Modal bind:open={() => approving !== null, (v) => { if (!v) approving = null; }} title={approving ? `Approve ${named(approving)}` : 'Approve'}>
  {#if !choices}
    <p role="status"><span class="spinner"></span> Loading…</p>
  {:else}
    <form class="approve" onsubmit={add}>
      {#if approving?.mbid}<p>{approving.kind === 'album' ? 'Lidarr adds this album, and searches for it.' : 'Lidarr adds the artist with every album, and searches for them.'}</p>
      {:else if approving?.rest}<p>The missing episodes of {seasonText(approving.seasons).toLowerCase()}: Sonarr searches for them.</p>
      {:else if approving?.seasons}<p>{seasonText(approving.seasons)}{approving.item_id !== null ? ' of a show that is in the library: Sonarr adds and searches for them.' : ''}</p>{/if}
      {#if approving?.item_id === null}<label>Quality profile<select bind:value={profile}>{#each choices.profiles as p (p.id)}<option value={p.id}>{p.name}</option>{/each}</select></label>{/if}
      {#if approving?.kind === 'show' && !approving.seasons}<label>Download<select bind:value={episodes}>{#each episodeChoices as [value, label] (value)}<option {value}>{label}</option>{/each}</select></label>{/if}
      {#if approving?.item_id === null && choices.root_folders.length > 1}<label>Root folder<select bind:value={folder}>{#each choices.root_folders as f (f)}<option value={f}>{f}</option>{/each}</select></label>{/if}
      <div class="buttons">
        <button type="button" onclick={() => (approving = null)}>Cancel</button>
        <button class="primary" disabled={!profile || working !== null}>{working !== null ? 'Adding…' : 'Approve and add'}</button>
      </div>
    </form>
  {/if}
</Modal>

<Modal bind:open={() => picking !== null, (v) => { if (!v) picking = null; }} title={picking ? `Request ${named(picking)}` : 'Request'}>
  {#if picking}
    {@const hit = picking}
    {@const whole = !hit.here && picked.length === hit.seasons!.length}
    <form class="approve" onsubmit={(e) => { e.preventDefault(); void ask(hit, whole ? null : [...picked].sort((a, b) => a - b)); }}>
      <fieldset>
        <legend>Which seasons?</legend>
        {#if missing(hit).length > 1}<label class="check"><input type="checkbox" checked={picked.length === missing(hit).length} indeterminate={picked.length > 0 && picked.length < missing(hit).length}
          onchange={(e) => (picked = e.currentTarget.checked ? missing(hit).map((s) => s.number) : [])} /> All</label>{/if}
        <div class="seasons">
          {#each hit.seasons ?? [] as s (s.number)}<label class="check"><input type="checkbox" value={s.number} disabled={s.here} checked={s.here || picked.includes(s.number)}
            onchange={(e) => (picked = e.currentTarget.checked ? [...picked, s.number] : picked.filter((n) => n !== s.number))} /> Season {s.number}{#if s.here}{' '}<span class="muted small">here</span>{/if}</label>{/each}
        </div>
      </fieldset>
      <label>A note (you can leave it out)<input bind:value={note} maxlength="300" /></label>
      <div class="buttons">
        <button type="button" onclick={() => (picking = null)}>Cancel</button>
        <button class="primary" disabled={!picked.length || working !== null}>{whole ? 'Request all' : 'Request'}</button>
      </div>
    </form>
  {/if}
</Modal>

<Modal bind:open={() => sure !== '', (v) => { if (!v) sure = ''; }} title={`${sure === 'decline' ? 'Decline' : 'Approve'} ${chosenOnes.length} ${chosenOnes.length === 1 ? 'request' : 'requests'}`}>
  <form class="approve" onsubmit={answerAll}>
    <p class="names">{chosenOnes.map((all) => named(all[0])).join(', ')}</p>
    {#if sure === 'approve'}<p class="muted small">Each is added with the quality profile, folder and episodes you chose last for its app, and searched for.</p>
    {:else}<label>Why (they see this; you can leave it out)<input bind:value={reason} maxlength="300" /></label>{/if}
    <div class="buttons">
      <button type="button" onclick={() => (sure = '')}>Cancel</button>
      <button class={sure === 'decline' ? 'danger' : 'primary'} disabled={working !== null}>{working !== null ? 'Working…' : sure === 'decline' ? 'Decline' : 'Approve and add'}</button>
    </div>
  </form>
</Modal>

<Modal bind:open={() => declining !== null, (v) => { if (!v) declining = null; }} title={declining ? `Decline ${named(declining)}` : 'Decline'}>
  <form class="approve" onsubmit={decline}>
    <label>Why (they see this; you can leave it out)<input bind:value={reason} maxlength="300" placeholder="Already on Netflix" /></label>
    <div class="buttons">
      <button type="button" onclick={() => (declining = null)}>Cancel</button>
      <button class="danger" disabled={working !== null}>Decline</button>
    </div>
  </form>
</Modal>

<style>
  .whose { display: flex; flex-wrap: wrap; gap: 0.25rem 0.75rem; }
  form { flex-flow: row wrap; gap: 0.5rem; max-width: 50rem; margin-bottom: 1rem; }
  form input:not([type=checkbox]) { flex: 1; min-width: 12rem; }
  .approve { flex-flow: column; margin: 0; }
  .approve label:not(.check) { display: flex; flex-direction: column; gap: 0.2rem; }
  .note { display: flex; flex-direction: column; gap: 0.2rem; max-width: 50rem; margin-bottom: 0.5rem; }
  .tools { margin-bottom: 0.5rem; }
  .tools input { flex: 0 1 18rem; min-width: 10rem; }
  .tools select { width: auto; }
  .names { max-height: 30vh; margin: 0; overflow-y: auto; overflow-wrap: anywhere; }
  .several { display: flex; flex-wrap: wrap; align-items: center; gap: 0.6rem; margin: 0.75rem 0; }
  .all { margin: 0; }
  .all input { flex: none; width: 1.1rem; height: 1.1rem; margin: 0; }
  .tick { flex: none; margin: 0; }
  fieldset { border: 0; margin: 0; padding: 0; }
  .seasons { display: grid; grid-template-columns: repeat(auto-fill, minmax(8rem, 1fr)); gap: 0.4rem; margin-top: 0.5rem; max-height: 50vh; overflow-y: auto; }
  progress { width: min(15rem, 100%); }
  .buttons { display: flex; justify-content: flex-end; gap: 0.5rem; margin-top: 0.5rem; }
  ul { list-style: none; margin: 0 0 1.5rem; padding: 0; max-width: 50rem; }
  li { display: flex; flex-wrap: wrap; align-items: center; gap: 0.5rem 0.75rem; padding: 0.5rem 0; border-bottom: 1px solid var(--border); }
  img, .blank { flex: none; width: 2.75rem; aspect-ratio: 2 / 3; object-fit: cover; border-radius: var(--radius-sm); background: var(--panel-2); }
  .square { aspect-ratio: 1; }
  form select { width: auto; }
  .what { flex: 1 1 10rem; min-width: 0; display: flex; flex-direction: column; align-items: flex-start; gap: 0.15rem; overflow-wrap: anywhere; }
  .title { font-weight: 600; color: inherit; }
  .acts { display: flex; flex-wrap: wrap; justify-content: flex-end; gap: 0.5rem; margin-left: auto; } /* on a phone they go below together */
</style>
