import { post } from './api';
import { expected, follow, jumped, type Heard, type RoomState } from './together';

type Change = { paused?: boolean; position?: number; waiting?: boolean; move?: boolean };
const now = () => performance.now() / 1000;
const keyOf = (instance: string, item: string | number) => `${instance}/${item}`;

/** WATCH-45: keeps a video in step with its room, and tells the room what the viewer does. The video's own events say that: whatever isn't as we set it,
 *  the viewer did (by a button, a key, headphones or the lock screen). */
export class Party {
  heard = $state.raw<Heard | null>(null);
  /** Loading, so the others wait. */
  busy = $state(true);
  /** The browser wants a click before it plays. */
  blocked = $state(false);
  /** The first news is in; false: there is no such room. */
  joined: Promise<boolean>;

  private events: EventSource;
  private member = '';
  private known = ''; // the title the room was at
  private going = ''; // on the way there with the room
  private latest: Heard | null = null; // heard while something was being told
  private telling = 0;
  private least = 0; // older news than our own last change doesn't count
  private playing = false; // whether we want it to
  private target: number | null = null; // where we are seeking to
  private soughtAt = -Infinity;
  private opening = false; // what is still in the video is the last thing's
  private settled: boolean; // the video is loaded: from now on its events are the viewer's
  private told = true; // waiting, as far as the room knows
  private timer: ReturnType<typeof setTimeout> | undefined;
  private off: () => void;

  constructor(code: string, private instance: string, private item: string, private video: HTMLVideoElement,
    private length: () => number, private onmove: (to: RoomState) => void, private ongone: () => void) {
    this.settled = video.readyState >= 3;
    this.playing = !video.paused;
    this.events = new EventSource(`/api/watch-together/${code}/events`);
    this.joined = new Promise((done) => {
      this.events.onmessage = (e: MessageEvent<string>) => {
        this.hear(JSON.parse(e.data));
        done(true);
      };
      this.events.onerror = () => {
        if (this.events.readyState !== EventSource.CLOSED) return; // it tries again by itself
        done(false);
        this.ongone();
      };
    });
    const on: Record<string, () => void> = {
      play: this.played, pause: this.paused, seeking: this.sought, seeked: () => { this.target = null; this.look(); },
      timeupdate: () => this.apply(false), waiting: this.look, canplay: this.look, playing: () => { this.blocked = false; this.look(); }, ended: this.look,
    };
    for (const [name, run] of Object.entries(on)) video.addEventListener(name, run);
    this.off = () => { for (const [name, run] of Object.entries(on)) video.removeEventListener(name, run); };
  }

  private get spot() { return { time: this.video.currentTime, duration: this.length() }; }
  position = () => (this.heard ? Math.max(0, expected(this.heard, now())) : 0);

  private hear({ member, state }: { member: string; state: RoomState }) {
    if (member !== this.member) { // joined, or again after the connection was lost: the room thinks we load
      this.member = member;
      this.told = true;
    }
    this.latest = { state, at: now() };
    this.take();
  }

  private take() {
    if (!this.latest || this.telling || this.latest.state.version < this.least) return;
    const heard = (this.heard = this.latest);
    this.latest = null;
    const title = keyOf(heard.state.instance_id, heard.state.item_id);
    if (title !== this.known) {
      this.known = title;
      this.told = true; // a new title: everyone has to load
      if (title !== keyOf(this.instance, this.item)) {
        this.going = title;
        return this.onmove(heard.state);
      }
    }
    this.look();
    this.apply(true);
  }

  private async tell(change: Change) {
    if (!this.member) return;
    if (this.heard && !change.move) { // at once here; the room's answer follows
      const { state } = this.heard;
      const paused = change.paused ?? state.paused;
      this.heard = { state: { ...state, paused, running: state.running && !paused, position: change.position ?? expected(this.heard, now()) }, at: now() };
    }
    this.telling++;
    try {
      const state = await post<RoomState>(`/api/watch-together/${this.heard?.state.code}`, { member: this.member, instance_id: this.instance, item_id: Number(this.item), ...change });
      this.least = Math.max(this.least, state.version);
      if (!this.latest || this.latest.state.version <= state.version) this.latest = { state, at: now() };
    } catch {
      // the connection was lost, or the room is gone: its events say what goes on
      this.told = !this.busy;
    } finally {
      this.telling--;
    }
    this.take();
  }

  /** A title was opened here. The room goes along if the viewer went there; false: the room is elsewhere and this player is on its way to it. */
  async arrive(item: string): Promise<boolean> {
    if (!(await this.joined)) return true;
    const title = keyOf(this.instance, item);
    if (this.going && this.going !== title) return false;
    [this.going, this.item] = ['', item];
    if (this.known !== title) await this.tell({ move: true, position: 0 });
    return true;
  }

  /** The video is about to load something else. */
  loading = () => {
    [this.opening, this.settled, this.target] = [true, false, null];
    this.look();
  };
  /** And now it does. */
  opened = () => {
    this.opening = false;
    this.look();
  };

  private look = () => {
    if (!this.settled && !this.opening && this.video.readyState >= 3) {
      this.settled = true;
      this.apply(true);
    }
    const busy = !this.settled || (this.video.readyState < 3 && !this.video.ended);
    clearTimeout(this.timer);
    if (!busy) this.report(false);
    else if (!this.busy) this.timer = setTimeout(() => this.report(true), 500); // not for every hitch
  };

  private report(waiting: boolean) {
    this.busy = waiting;
    if (waiting === this.told || !this.member) return;
    this.told = waiting;
    void this.tell({ waiting });
  }

  private apply(fresh: boolean) {
    if (!this.heard || !this.settled) return;
    const { video } = this;
    const { running } = this.heard.state;
    const { seek, rate } = follow(this.heard, now(), this.spot);
    if (seek !== null && this.target === null && !video.seeking && (fresh || now() - this.soughtAt > 5)) { // a slow stream gets time to get there
      this.soughtAt = now();
      video.currentTime = this.target = seek;
    }
    if (video.playbackRate !== rate) video.playbackRate = rate;
    this.playing = running;
    if (!fresh) return;
    if (!running) video.pause();
    else if (video.paused && !video.ended && !(this.length() && this.position() >= this.length() - 1))
      video.play().catch((e: unknown) => { if (e instanceof DOMException && e.name === 'NotAllowedError') this.blocked = true; });
  }

  private played = () => {
    if (!this.settled || this.playing || !this.heard) return;
    if (this.heard.state.paused) void this.tell({ paused: false, position: this.video.currentTime });
    else this.apply(true); // somebody has to load first
  };
  private paused = () => {
    if (!this.settled || !this.playing || !this.heard || this.video.ended || this.video.currentTime >= this.length() - 1) return;
    this.playing = false;
    void this.tell({ paused: true, position: this.video.currentTime });
  };
  private sought = () => {
    const { time } = this.spot;
    if (this.target !== null && Math.abs(time - this.target) < 1) return;
    if (this.settled && this.heard && jumped(this.heard, now(), this.spot)) {
      this.target = null;
      void this.tell({ position: time });
    }
    this.look();
  };

  /** WATCH-66: it comes back with the room's news, as the others' do. */
  react = (what: string) => post(`/api/watch-together/${this.heard?.state.code}/react`, { member: this.member, what });

  leave() {
    this.member = ''; // nothing more is told
    this.events.close();
    clearTimeout(this.timer);
    this.off();
  }
}
