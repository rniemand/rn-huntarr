// WATCH-04: seeking in the video player. A drag or held key only moves the bar; the video follows once, since each seek to a place that isn't
// converted yet restarts ffmpeg there.

/** 7:05, or 1:07:05 for the long ones. */
export function clock(seconds: number): string {
  const s = Math.max(0, Math.floor(seconds || 0));
  const two = (n: number) => String(n).padStart(2, '0');
  return s >= 3600 ? `${Math.floor(s / 3600)}:${two(Math.floor(s / 60) % 60)}:${two(s % 60)}` : `${Math.floor(s / 60)}:${two(s % 60)}`;
}

export class Scrub {
  /** Where the bar is while it's ahead of the video. */
  target = $state<number | null>(null);
  #timer: ReturnType<typeof setTimeout> | undefined;

  constructor(private video: () => HTMLVideoElement | undefined, private duration: () => number) {}

  drag(to: number) {
    clearTimeout(this.#timer);
    this.target = Math.max(0, Math.min(this.duration(), to));
  }

  commit = () => {
    clearTimeout(this.#timer);
    const video = this.video();
    if (video && this.target !== null) video.currentTime = this.target;
    this.target = null;
  };

  /** Back or forward; to a place that isn't loaded, once the key has rested. */
  skip(by: number) {
    const video = this.video();
    if (!video || !video.readyState) return;
    this.drag((this.target ?? video.currentTime) + by);
    const loaded = video.buffered;
    for (let i = 0; i < loaded.length; i++) if (this.target! >= loaded.start(i) && this.target! < loaded.end(i)) return this.commit();
    this.#timer = setTimeout(this.commit, 350);
  }
}
