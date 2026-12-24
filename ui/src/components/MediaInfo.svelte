<script lang="ts">
  import { get, message } from '../lib/api';
  import { bytes } from '../lib/sabnzbd';
  import { languageName } from '../lib/subtitles.svelte';
  import Modal from './Modal.svelte';
  import LoadError from './LoadError.svelte';

  // LIB-79: what's in a video file: picture, sound tracks and subtitles, as ffprobe reads them.
  interface Track {
    type: 'video' | 'audio' | 'subtitle'; codec: string; profile: string | null; language: string | null; title: string | null; default: boolean; forced: boolean; sdh: boolean; extra: boolean;
    width: number; height: number; frame_rate: number; bit_depth: number; hdr: string; channels: number; layout: string | null; sample_rate: number; bit_rate: number;
  }
  interface Info {
    name: string; size: number; details: { container: string | null; duration: number; bit_rate: number; tracks: Track[] };
    subtitle_files: { name: string; language: string | null; forced: boolean; sdh: boolean }[];
  }
  /** The file's /info path; null: closed. */
  let { url = $bindable(null) }: { url: string | null } = $props();

  let tries = $state(0);

  const codecs: Record<string, string> = {
    h264: 'H.264 (AVC)', hevc: 'H.265 (HEVC)', av1: 'AV1', vp9: 'VP9', mpeg2video: 'MPEG-2', mpeg4: 'MPEG-4', vc1: 'VC-1',
    aac: 'AAC', ac3: 'Dolby Digital', eac3: 'Dolby Digital Plus', truehd: 'Dolby TrueHD', dts: 'DTS', flac: 'FLAC', opus: 'Opus', mp3: 'MP3',
    subrip: 'SRT', ass: 'ASS', mov_text: 'MP4 text', webvtt: 'WebVTT', hdmv_pgs_subtitle: 'PGS (pictures)', dvd_subtitle: 'VobSub (pictures)',
  };
  // DTS-HD and Atmos are only in the profile
  const codec = (t: Track) => (t.codec === 'dts' && t.profile ? t.profile : (codecs[t.codec] ?? t.codec.toUpperCase()) + (t.profile?.includes('Atmos') ? ' with Atmos' : ''));
  const rate = (bits: number) => (bits >= 1e6 ? `${(bits / 1e6).toFixed(1)} Mbps` : bits > 0 ? `${Math.round(bits / 1000)} kbps` : '');
  const length = (s: number) => [Math.floor(s / 3600), Math.floor(s / 60) % 60, Math.floor(s) % 60].map((n) => String(n).padStart(2, '0')).join(':');
  const language = (code: string | null) => (code ? languageName(code) : 'Not labelled');
  const list = (...parts: (string | false | null)[]) => parts.filter(Boolean).join(' · ') || '—';
</script>

{#snippet flags(t: { forced: boolean; sdh: boolean; default?: boolean; extra?: boolean })}
  {#each [t.default && 'Default', t.forced && 'Forced', t.sdh && 'SDH', t.extra && 'Commentary or description'].filter(Boolean) as f (f)}<span class="badge">{f}</span>{' '}{/each}
{/snippet}

<Modal bind:open={() => url !== null, (v) => { if (!v) url = null; }} title="Media info" wide>
  {#if url}
    {#key tries}{#await get<Info>(url)}
      <p class="muted" role="status">Reading the file…</p>
    {:then { name, size, details, subtitle_files }}
      {@const of = (type: Track['type']) => details.tracks.filter((t) => t.type === type)}
      <p class="name"><strong>{name}</strong><br /><span class="muted small">{list(bytes(size), details.duration > 0 && length(details.duration), rate(details.bit_rate), details.container)}</span></p>
      <h3>Video</h3>
      <div class="table-wrap"><table class="stack">
        <thead><tr><th>Codec</th><th>Resolution</th><th>Frame rate</th><th>Colour</th><th>Bit rate</th></tr></thead>
        <tbody>
          {#each of('video') as t, i (i)}
            <tr><td class="primary">{codec(t)}{t.profile ? ` ${t.profile}` : ''}</td><td>{t.width}×{t.height}</td><td>{t.frame_rate > 0 ? `${t.frame_rate} fps` : '—'}</td>
              <td>{list(t.bit_depth > 0 && `${t.bit_depth}-bit`, t.hdr || 'SDR')}</td><td>{rate(t.bit_rate) || '—'}</td></tr>
          {:else}<tr><td colspan="5" class="muted">No video.</td></tr>{/each}
        </tbody>
      </table></div>
      <h3>Audio</h3>
      <div class="table-wrap"><table class="stack">
        <thead><tr><th>Language</th><th>Codec</th><th>Channels</th><th>Bit rate</th><th>Name</th><th></th></tr></thead>
        <tbody>
          {#each of('audio') as t, i (i)}
            <tr><td class="primary">{language(t.language)}</td><td>{codec(t)}</td><td>{list(t.layout?.replace(/\(.*\)/, '') ?? (t.channels > 0 && `${t.channels}`), t.sample_rate > 0 && `${t.sample_rate / 1000} kHz`)}</td>
              <td>{rate(t.bit_rate) || '—'}</td><td class="muted name">{t.title ?? ''}</td><td>{@render flags(t)}</td></tr>
          {:else}<tr><td colspan="6" class="muted">No audio.</td></tr>{/each}
        </tbody>
      </table></div>
      <h3>Subtitles</h3>
      <div class="table-wrap"><table class="stack">
        <thead><tr><th>Language</th><th>Format</th><th>Name</th><th></th></tr></thead>
        <tbody>
          {#each of('subtitle') as t, i (i)}
            <tr><td class="primary">{language(t.language)}</td><td>{codec(t)}</td><td class="muted name">{t.title ?? ''}</td><td>{@render flags(t)}</td></tr>
          {/each}
          {#each subtitle_files as f (f.name)}
            <tr><td class="primary">{language(f.language)}</td><td>Separate file</td><td class="muted name">{f.name}</td><td>{@render flags(f)}</td></tr>
          {/each}
          {#if !of('subtitle').length && !subtitle_files.length}<tr><td colspan="4" class="muted">No subtitles.</td></tr>{/if}
        </tbody>
      </table></div>
    {:catch e}
      <LoadError text={message(e)} retry={() => { tries++; }} />
    {/await}{/key}
  {/if}
</Modal>

<style>
  .name { overflow-wrap: anywhere; }
  h3 { margin: 1rem 0 0.25rem; }
</style>
