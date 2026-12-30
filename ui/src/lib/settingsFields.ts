// The Settings page's fields and tabs (UI-04/07), apart from the page so global search can find a setting too (UI-52).
import type { Field } from './settings';

export interface General {
  research_after_hours: number;
  auth_mode: 'login' | 'local_bypass' | 'no_login';
  trusted_proxies: string[];
  ssl_verify: boolean;
  api_timeout: number;
  command_wait_delay: number;
  command_wait_attempts: number;
  max_download_queue_size: number;
  debug_mode: boolean;
  health_notices: boolean;
  disk_space_low_gb: number;
  check_for_updates: boolean;
  public_url: string;
  notify_offline_minutes: number;
  weekly_summary_day: number;
  weekly_summary_hour: number;
  history_retention_days: number;
  backup_keep: number;
  backup_folder: string;
  cleanup_auto: boolean;
  cleanup_auto_days: number;
  cleanup_auto_notice: number;
  cleanup_auto_low_only: boolean;
  daily_download_limit_gb: number;
  has_tmdb_api_key: boolean;
  has_open_subtitles_api_key: boolean; // SUBS-02
  open_subtitles_username: string;
  has_open_subtitles_password: boolean;
  encoding_enabled: boolean;
  encoding_format: string;
  encoding_quality: string;
  encoding_backup: boolean;
  encoding_auto: boolean;
  encoding_parallel: number;
  encoding_hold_watching: boolean;
  encoding_max_rate: number;
  encoding_sixteen_bit: boolean;
  encoding_stereo: boolean;
  video_encoding_sonarr: boolean;
  video_preset_sonarr: string;
  video_encoding_radarr: boolean;
  video_preset_radarr: string;
  video_all_audio: boolean;
  video_all_subtitles: boolean;
  video_keep_smaller: boolean;
  video_parallel: number;
  video_container: string;
  removal_subtitles_parallel: number;
  removal_audio_parallel: number;
  container_parallel: number;
  keep_languages: string;
  removal_keep_days: number;
  removal_auto_audio: boolean;
  removal_auto_subtitles: boolean;
  removal_auto_dub: boolean;
  find_intros: boolean;
  find_lines: boolean;
  cast_devices: string;
  cast_url: string;
  video_seek_pictures: boolean;
  video_seek_pictures_ahead: boolean;
  video_auto_sonarr: boolean;
  video_auto_radarr: boolean;
  video_arr_path_sonarr: string;
  video_local_path_sonarr: string;
  video_arr_path_radarr: string;
  video_local_path_radarr: string;
}
export type Key = keyof General;
export const system: Field<Key>[] = [
  { key: 'debug_mode', label: 'Enable verbose logging', type: 'bool',
    help: 'Log at DEBUG level instead of INFO. Takes effect as soon as you save.' },
  { key: 'health_notices', label: 'Show notices in health', type: 'bool',
    help: 'Also list the apps\' notices (such as "a new version is available") with their errors and warnings on Home.' },
  { key: 'disk_space_low_gb', label: 'Low disk space (GB)', type: 'int', min: 0, max: 100000,
    help: 'Warn when the disk of a Sonarr, Radarr or Lidarr root folder has less than this free. 0 turns the warning off.' },
  { key: 'check_for_updates', label: 'Check for new versions', type: 'bool',
    help: 'Ask Docker Hub once a day whether a newer RnHuntarr is out, and say so in the side panel. It sends only RnHuntarr\'s name and version.' },
];
export const stateful: Field<Key>[] = [
  { key: 'research_after_hours', label: 'Search an item again after (hours)', type: 'int', min: 1, max: 8760,
    help: 'After an item is searched, it is skipped for this many hours (1 to 8760). If searches keep finding nothing, it waits 2, 4, then 8 times as long, until it is imported. Changes apply to every item at once.' },
];
export const security: Field<Key>[] = [
  { key: 'auth_mode', label: 'Sign-in', type: 'select',
    help: 'Login: everyone signs in. Local bypass: no sign-in from your home network. No login: only behind a proxy that does its own sign-in.',
    options: [['login', 'Login'], ['local_bypass', 'Local bypass'], ['no_login', 'No login']] },
  { key: 'ssl_verify', label: 'Verify SSL certificates', type: 'bool',
    help: 'Check the HTTPS certificates of your *arr apps. Turn off only for self-signed certificates.' },
];
export const advanced: Field<Key>[] = [
  { key: 'api_timeout', label: 'API timeout (seconds)', type: 'int', min: 10, max: 600,
    help: 'How long to wait for each *arr request (10 to 600 seconds).' },
  { key: 'command_wait_delay', label: 'Command check interval (seconds)', type: 'int', min: 1,
    help: 'How often to ask an *arr whether a search command has finished.' },
  { key: 'command_wait_attempts', label: 'Command check attempts', type: 'int', min: 1,
    help: 'How many times to check a search command before giving up on waiting for it.' },
  { key: 'max_download_queue_size', label: 'Max download queue', type: 'int', min: -1,
    help: 'Skip a cycle while the download queue has at least this many items. -1 turns the check off. Instances can override it.' },
];
// NOTIFY-05/06
export const notify: Field<Key>[] = [
  { key: 'public_url', label: 'Public URL', type: 'text', placeholder: 'https://huntarr.example.com',
    help: 'RnHuntarr\'s address as you open it, so notifications can link to the right page. Leave empty for no links.' },
  { key: 'notify_offline_minutes', label: 'Offline delay (minutes)', type: 'int', min: 5, max: 120,
    help: 'How long an app must be unreachable before "App offline" is sent (5 to 120), so a restart doesn\'t notify.' },
  // NOTIFY-13
  { key: 'weekly_summary_day', label: 'New this week: day', type: 'select',
    help: 'The day the weekly "New this week" message is sent, to targets that have it ticked.',
    options: [[1, 'Monday'], [2, 'Tuesday'], [3, 'Wednesday'], [4, 'Thursday'], [5, 'Friday'], [6, 'Saturday'], [0, 'Sunday']] },
  { key: 'weekly_summary_hour', label: 'New this week: hour', type: 'select',
    help: 'The hour it is sent, in the server\'s time. Pick one outside a target\'s quiet hours.',
    options: Array.from({ length: 24 }, (_, h) => [h, `${String(h).padStart(2, '0')}:00`] as [number, string]) },
];
export const retention: Field<Key>[] = [
  { key: 'history_retention_days', label: 'Keep history for (days)', type: 'int', min: 1, max: 3650,
    help: 'History older than this is deleted once a day (1 to 3650 days).' },
];
export const backups: Field<Key>[] = [
  { key: 'backup_keep', label: 'Scheduled backups to keep', type: 'int', min: 1, max: 365,
    help: 'Once there are more, the oldest scheduled ones are deleted. Those you put there yourself stay.' },
  { key: 'backup_folder', label: 'Second folder', type: 'text', placeholder: '/backups',
    help: 'Scheduled backups are copied here too, best on another disk or a NAS. In Docker, mount the folder into the container first, read-write. Empty: no copies.' },
];
export const downloads: Field<Key>[] = [
  { key: 'daily_download_limit_gb', label: 'Daily download limit (GB)', type: 'int', min: 0, max: 100000,
    help: 'Stop searching for the rest of the day once your SABnzbd instances have downloaded this much today (SABnzbd\'s own "today" total). Searching resumes at midnight. 0 turns the limit off.' },
];
// WATCH-38
export const playing: Field<Key>[] = [
  { key: 'video_seek_pictures', label: 'Pictures on the seek bar', type: 'bool',
    help: 'Hold the pointer over the video player\'s seek bar, or drag along it, to see a picture of that place. ffmpeg makes each picture when it is asked for, which takes the server a moment of work.' },
  // WATCH-44
  { key: 'video_seek_pictures_ahead', label: 'Make them for every video beforehand', type: 'bool',
    help: 'With pictures on the seek bar on: ffmpeg makes them for every episode and movie in the background, the newest first, so they show at once. It reads each file whole, once: a big library takes days. They take about 3 MB for a film and 1 MB for an episode in the config folder.' },
  // WATCH-43, 60
  { key: 'find_intros', label: 'Find intros and credits by their sound', type: 'bool',
    help: 'For episodes whose file doesn\'t name them: compares the sound of a season\'s episodes, so the player can offer to skip the intro, and the next episode at the credits. Reads the first and last minutes of each episode once, in the background. A big library takes hours or days.' },
  // MEDIA-78
  { key: 'find_lines', label: 'Find scenes by what is said', type: 'bool',
    help: 'My Media\'s search then also finds a movie or episode by a line that is said in it, and plays it from there. For this RnHuntarr reads the subtitles of every file once, in the background, in the languages to keep. Subtitles inside a video need the whole file read, so a big library takes days. Subtitles that are pictures can\'t be searched.' },
  // CAST-02, 05
  { key: 'cast_devices', label: 'Chromecast addresses', type: 'text', placeholder: '192.168.1.20, 192.168.1.21',
    help: 'IP addresses of Chromecasts, TVs with Google Cast and speakers, with commas between them. Find devices fills this in. Only needed for those that aren\'t found by themselves, which in Docker is usually all of them. RnHuntarr follows a device that gets another address later.' },
  { key: 'cast_url', label: 'Address for TVs', type: 'text', placeholder: 'http://192.168.1.10:9705',
    help: 'Where a TV reaches RnHuntarr. Empty: at the address you have it open at. Enter one when that doesn\'t work, such as behind a proxy or with a certificate of your own.' },
];
// ENC-01: re-encoding Lidarr files; every option starts off.
export const encodingOn: Field<Key>[] = [
  { key: 'encoding_enabled', label: 'Enable encoding', type: 'bool',
    help: 'Lets you re-encode Lidarr track files with ffmpeg, from an album page or automatically, and shows them under Jobs in the menu.' },
];
// ENC-25: limits for hi-res and surround originals; each does nothing to a file already within it.
export const encodingLimits: Field<Key>[] = [
  { key: 'encoding_max_rate', label: 'Highest sample rate', type: 'select',
    help: 'Hi-res files above this are converted down; others keep their own rate. 88.2 and 176.4 kHz files always go to 44.1 kHz. Opus is always 48 kHz.',
    options: [[0, 'Same as the original'], [48000, '48 kHz'], [44100, '44.1 kHz (CD)']] },
  { key: 'encoding_stereo', label: 'Mix surround down to stereo', type: 'bool',
    help: 'Turn 5.1 and other multichannel tracks into stereo. Mono and stereo tracks are left as they are. MP3 is always stereo or mono.' },
];
export const encodingDepth: Field<Key>[] = [
  { key: 'encoding_sixteen_bit', label: 'Reduce to 16-bit', type: 'bool',
    help: 'For FLAC and ALAC: write 24-bit originals as 16-bit (CD depth, with dither), which makes much smaller files. 16-bit files are unchanged.' },
];
export const encodingBackup: Field<Key>[] = [
  { key: 'encoding_backup', label: 'Back up originals', type: 'bool',
    help: 'Move each original file to the backup folder (same path below it) instead of deleting it, so it can be restored from the Jobs page or the album page.' },
];
// ENC-47: for music and video
export const encodingWait: Field<Key>[] = [
  { key: 'encoding_hold_watching', label: 'Wait while someone watches', type: 'bool',
    help: 'No music or video file starts to encode while anyone watches a video in RnHuntarr or on a connected Plex, so that it plays smoothly. A file that is being encoded already is finished first.' },
];
export const encodingAuto: Field<Key>[] = [
  { key: 'encoding_auto', label: 'Encode new tracks automatically', type: 'bool',
    help: 'Every minute, queue the tracks Lidarr imported since the last check (with a backup first, if backups are on). Your existing library is not queued.' },
];
// ENC-15, VENC-17, SUBS-13: how many jobs of each kind run at once, side by side with the others
export const parallel: Field<Key>[] = [
  { key: 'encoding_parallel', label: 'Music encodes', type: 'int', min: 1, max: 14,
    help: 'How many Lidarr files are encoded at the same time (1–14). Each one uses about one CPU core.' },
  { key: 'video_parallel', label: 'Video encodes', type: 'int', min: 1, max: 8,
    help: 'How many Sonarr and Radarr files are encoded at the same time (1–8). HandBrake already uses every CPU core for one file, so more mostly helps with a GPU preset. Each takes 1 to 5 GB of memory and about 10 threads per CPU core: another one only starts while enough is free.' },
  { key: 'container_parallel', label: 'Conversions', type: 'int', min: 1, max: 4,
    help: 'How many Sonarr and Radarr files are converted to your file format at the same time (1–4). Each is copied, so the disk is the limit: more helps on an SSD or an array, and can be slower on one hard drive.' },
  { key: 'removal_subtitles_parallel', label: 'Subtitle removals', type: 'int', min: 1, max: 4,
    help: 'How many files have subtitles removed at the same time (1–4). Each is copied, so the disk is the limit here too.' },
  { key: 'removal_audio_parallel', label: 'Audio removals', type: 'int', min: 1, max: 4,
    help: 'How many files have audio removed at the same time (1–4). Each is copied, so the disk is the limit here too.' },
];
// VENC-09: HandBrake's presets keep one audio track and no subtitles; these keep them all.
export const videoTracks: Field<Key>[] = [
  { key: 'video_all_audio', label: 'Keep every audio track', type: 'bool',
    help: 'Encode all audio tracks (other languages, commentary), not only the first.' },
  { key: 'video_all_subtitles', label: 'Keep subtitles', type: 'bool',
    help: 'Keep every subtitle track, never burned into the picture. MP4 can\'t hold picture subtitles (Blu-ray PGS): use an MKV preset to keep those.' },
  { key: 'video_keep_smaller', label: 'Keep only if smaller', type: 'bool',
    help: 'Stop and discard an encode once it is no smaller than the original (the file is marked Skipped, and isn\'t queued again with the same preset).' },
];

// VENC-24
export const containers: Field<Key>[] = [
  { key: 'video_container', label: 'File format', type: 'select', options: [['mkv', 'MKV'], ['mp4', 'MP4']],
    help: 'The format you want your Sonarr and Radarr files in. The Non-MKV or Non-MP4 tab of each library lists the others and can convert them. MKV holds anything. MP4 plays on more devices, but can\'t hold picture subtitles or some sound (DTS, TrueHD), which becomes AAC.' },
];

// SUBS-13
export const removals: Field<Key>[] = [
  // SUBS-17, SUBS-20
  { key: 'keep_languages', label: 'Languages to keep', type: 'text', placeholder: 'English',
    help: 'The audio and subtitles in these languages stay, separated by commas: English, French. The Non-EN Subs and Non-EN Audio tabs list the files with others. Audio is only removed from a file that has one of these.' },
  { key: 'removal_keep_days', label: 'Keep the originals (days)', type: 'int', min: 0, max: 90,
    help: 'How long a file is kept as it was before a removal or conversion, hidden beside the new one, so that it can be restored on the Jobs page. Until then no space is freed, and more is used. 0: not kept.' },
  // SUBS-21
  { key: 'removal_auto_audio', label: 'Remove audio from new imports', type: 'bool',
    help: 'When Sonarr or Radarr imports a file, remove its audio in languages you don\'t keep. Only from a file that has audio in one you keep. Your existing library is left as it is.' },
  { key: 'removal_auto_dub', label: 'Also when only a dub would remain', type: 'bool',
    help: 'Off: a new file whose original language you don\'t keep, or isn\'t known, keeps all its audio. On: its original audio goes too, as long as there is audio in a language you keep.' },
  { key: 'removal_auto_subtitles', label: 'Remove subtitles from new imports', type: 'bool',
    help: 'When Sonarr or Radarr imports a file, remove its subtitles in languages you don\'t keep, in the file and beside it.' },
];

export const allFields = [...system, ...stateful, ...security, ...advanced, ...retention, ...downloads, ...backups]; // checked before a save

// UI-07: one form split into tabs
export type Tab = 'general' | 'state' | 'discover' | 'subtitles' | 'encoding' | 'notifications' | 'security' | 'advanced';
export const tabs = [['general', 'General'], ['state', 'Search state'], ['discover', 'Discover'], ['subtitles', 'Subtitles'], ['encoding', 'Encoding'],
  ['notifications', 'Notifications'], ['security', 'Security'], ['advanced', 'Advanced']] as const;
export const tabOf: Record<string, Tab> = Object.fromEntries([
  ...[...system, ...retention, ...backups, ...downloads, ...playing].map((f) => [f.key, 'general']),
  ['tmdb_api_key', 'discover'],
  ...['open_subtitles_api_key', 'open_subtitles_username', 'open_subtitles_password'].map((k) => [k, 'subtitles']),
  ...['encoding_enabled', 'encoding_format', 'encoding_quality', 'encoding_backup', 'encoding_auto', ...parallel.map((f) => f.key), 'encoding_hold_watching', 'encoding_max_rate', 'encoding_sixteen_bit', 'encoding_stereo', 'video_encoding_sonarr', 'video_preset_sonarr',
    'video_encoding_radarr', 'video_preset_radarr', 'video_all_audio', 'video_all_subtitles',
    'video_keep_smaller', 'video_container', 'keep_languages', 'removal_keep_days', 'removal_auto_audio', 'removal_auto_dub', 'removal_auto_subtitles', 'video_auto_sonarr', 'video_auto_radarr', 'video_arr_path_sonarr', 'video_local_path_sonarr',
    'video_arr_path_radarr', 'video_local_path_radarr'].map((k) => [k, 'encoding']),
  ...stateful.map((f) => [f.key, 'state']),
  ...notify.map((f) => [f.key, 'notifications']),
  ...[...security.map((f) => f.key), 'trusted_proxies'].map((k) => [k, 'security']),
  ...advanced.map((f) => [f.key, 'advanced']),
]);

/** Every setting by its name and help text. The ones whose choices the server lists are named here; the page builds their fields. */
const perApp = (app: string, title: string, what: string) => [
  { key: `video_encoding_${app}`, label: `Encode ${what}`, help: 'HandBrake video encoding' },
  { key: `video_preset_${app}`, label: `${title} video preset`, help: 'HandBrake preset' },
  { key: `video_auto_${app}`, label: `Encode new ${title} imports automatically`, help: 'Queue imported files' },
  { key: `video_arr_path_${app}`, label: `${title}'s folder`, help: 'Path mapping, root folder' },
  { key: `video_local_path_${app}`, label: `${title}'s folder in RnHuntarr`, help: 'Path mapping, mounted folder' },
];
const index: { key: string; label: string; help: string }[] = [
  ...system, ...downloads, ...retention, ...backups, ...playing, ...encodingOn,
  { key: 'encoding_format', label: 'Music encoding format', help: 'The format files are encoded to: MP3, AAC, Opus, ALAC' },
  { key: 'encoding_quality', label: 'Music encoding quality', help: 'The quality preset for the chosen format, bitrate' },
  ...encodingLimits, ...encodingDepth, ...encodingAuto, ...encodingWait, ...encodingBackup, ...perApp('sonarr', 'Sonarr', 'Sonarr episodes'), ...perApp('radarr', 'Radarr', 'Radarr movies'),
  ...videoTracks, ...parallel, ...containers, ...removals, ...stateful, ...security, { key: 'trusted_proxies', label: 'Trusted proxy IPs/CIDRs', help: 'Reverse proxies, X-Forwarded-For' },
  ...notify, ...advanced, { key: 'tmdb_api_key', label: 'TMDB API key', help: 'Discover suggestions from TMDB' },
  { key: 'open_subtitles_api_key', label: 'OpenSubtitles API key', help: 'Fetch missing subtitles from OpenSubtitles.com' },
  { key: 'open_subtitles_username', label: 'OpenSubtitles username', help: 'Account for fetching missing subtitles' },
  { key: 'open_subtitles_password', label: 'OpenSubtitles password', help: 'Account for fetching missing subtitles' },
];
/** UI-41: the settings with every word of the query in their name or help, at most 8. */
export function findSettings(query: string) {
  const words = query.toLowerCase().split(/\s+/).filter(Boolean);
  if (!words.length) return [];
  return index.filter((f) => words.every((w) => `${f.label} ${f.help}`.toLowerCase().includes(w))).slice(0, 8)
    .map((f) => ({ key: f.key, label: f.label, tab: tabs.find(([id]) => id === tabOf[f.key])?.[1] ?? '' }));
}
