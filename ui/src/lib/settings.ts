// Instance and app-default settings (SPEC §5.1): types, field definitions with help text, and helpers.

export type AppName = 'sonarr' | 'radarr' | 'lidarr';

export const appTitles: Record<AppName, string> = { sonarr: 'Sonarr', radarr: 'Radarr', lidarr: 'Lidarr' };

export interface SearchSettings {
  app: AppName;
  sleep_duration: number;
  hourly_cap: number;
  monitored_only: boolean;
  missing_count: number;
  upgrade_count: number;
  skip_future: boolean;
  newest_first: boolean; // HUNT-30
  max_download_queue_size: number | null;
  missing_mode: string | null;
  upgrade_mode: string | null;
  release_type: string | null;
}

export interface Instance extends SearchSettings {
  id: string;
  name: string;
  api_url: string;
  has_api_key: boolean;
  enabled: boolean;
  paused: boolean;
  cap_override: number | null;
  import_path: string | null; // IMPORT-01
  quality_profile_id: number | null; // LPROF-01
  only_tag_id: number | null; // HUNT-29
  skip_tag_id: number | null;
  primary: boolean; // HOME-01: shown on Home; set via POST .../primary
}

export type Field<K extends string = keyof SearchSettings> =
  | { key: K; label: string; help: string; type: 'int'; min: number; max?: number; nullable?: boolean }
  | { key: K; label: string; help: string; type: 'bool' }
  | { key: K; label: string; help: string; type: 'select'; options: [string | number, string][] }
  | { key: K; label: string; help: string; type: 'text'; placeholder?: string };

const unit: Record<AppName, [string, string]> = {
  sonarr: ['units (see missing mode)', 'episodes or seasons (see upgrade mode)'],
  radarr: ['movies', 'movies'],
  lidarr: ['units (see missing mode)', 'albums'],
};

/** The search settings shown for an app, in display order. */
export function searchFields(app: AppName): Field[] {
  const [missingUnit, upgradeUnit] = unit[app];
  const fields: Field[] = [
    { key: 'missing_count', label: 'Missing per cycle', type: 'int', min: 0, max: 100,
      help: `How many missing ${missingUnit} to search each cycle. 0 turns missing searches off.` },
    { key: 'upgrade_count', label: 'Upgrades per cycle', type: 'int', min: 0, max: 100,
      help: `How many ${upgradeUnit} below their quality cutoff to search each cycle. 0 turns upgrade searches off.` },
  ];
  if (app === 'sonarr') {
    fields.push(
      { key: 'missing_mode', label: 'Missing mode', type: 'select',
        help: 'Episodes: search single episodes, grouped per series. Season packs: search whole seasons (good for torrents). Shows: search every missing episode of a series.',
        options: [['episodes', 'Episodes'], ['season_packs', 'Season packs'], ['shows', 'Shows']] },
      { key: 'upgrade_mode', label: 'Upgrade mode', type: 'select',
        help: 'Episodes: upgrade single episodes. Season packs: search whole seasons that have episodes below cutoff.',
        options: [['episodes', 'Episodes'], ['season_packs', 'Season packs']] },
    );
  }
  if (app === 'lidarr') {
    fields.push({ key: 'missing_mode', label: 'Missing mode', type: 'select',
      help: 'Artist: search all missing albums of an artist. Album: search single albums.',
      options: [['artist', 'Artist'], ['album', 'Album']] });
  }
  if (app === 'radarr') {
    fields.push({ key: 'release_type', label: 'Release date', type: 'select',
      help: 'Which release date decides whether a movie is out yet (used by "Skip future releases").',
      options: [['physical', 'Physical'], ['digital', 'Digital'], ['cinema', 'Cinema']] });
  }
  fields.push(
    { key: 'sleep_duration', label: 'Seconds between cycles', type: 'int', min: 60, max: 604800,
      help: 'Time in seconds between cycles for this instance (60 to 604800).' },
    { key: 'hourly_cap', label: 'Hourly search cap', type: 'int', min: 1, max: 500,
      help: 'Maximum search commands per hour for this instance (1 to 500). Protects your indexers.' },
    { key: 'max_download_queue_size', label: 'Max download queue', type: 'int', min: -1, nullable: true,
      help: 'Skip a cycle while the download queue has at least this many items. -1 turns the check off; empty uses the general setting.' },
    { key: 'monitored_only', label: 'Monitored only', type: 'bool',
      help: 'Only search items that are monitored (and whose series, artist or author is monitored).' },
    { key: 'skip_future', label: 'Skip future releases', type: 'bool',
      help: 'Skip items that are not released yet or have no release date.' },
    { key: 'newest_first', label: 'Newest first', type: 'bool',
      help: 'Search the latest releases first, missing items and upgrades alike. Off: a random pick, so old and new get the same chance.' },
  );
  return fields;
}

export const searchKeys: (keyof SearchSettings)[] = [
  'sleep_duration', 'hourly_cap', 'monitored_only', 'missing_count', 'upgrade_count', 'skip_future', 'newest_first',
  'max_download_queue_size', 'missing_mode', 'upgrade_mode', 'release_type',
];

export function pickSearch(from: SearchSettings): Partial<SearchSettings> {
  return Object.fromEntries(searchKeys.map((k) => [k, from[k]]));
}

export function same(a: unknown, b: unknown): boolean {
  return JSON.stringify(a) === JSON.stringify(b);
}

/** Client-side checks for number fields, so obvious mistakes show before saving (the server checks again, CFG-01). */
export function checkFields<K extends string>(fields: Field<K>[], value: Record<K, unknown>): Record<string, string[]> {
  const errors: Record<string, string[]> = {};
  for (const f of fields) {
    if (f.type !== 'int') continue;
    const v = value[f.key] as number | null | undefined;
    if (v === null || v === undefined || Number.isNaN(v)) {
      if (!f.nullable) errors[f.key] = ['Required.'];
    } else if (!Number.isInteger(v) || v < f.min || (f.max !== undefined && v > f.max)) {
      errors[f.key] = [f.max === undefined ? `Must be a whole number of at least ${f.min}.` : `Must be between ${f.min} and ${f.max}.`];
    }
  }
  return errors;
}

/** Svelte turns an emptied number box into null or undefined; the API wants null. */
export function normalise<T extends object>(value: T): T {
  return Object.fromEntries(Object.entries(value).map(([k, v]) => [k, v === undefined || Number.isNaN(v) ? null : v])) as T;
}

export interface InstanceStatus {
  instance_id: string;
  app: AppName;
  name: string;
  api_url: string; // for the Open link on Home
  enabled: boolean;
  paused: boolean;
  online: boolean | null;
  state: 'stopped' | 'idle' | 'running' | 'sleeping';
  version: string | null;
  last_result: string | null;
  last_cycle_at: string | null;
  next_cycle_at: string | null;
  import_path: string | null;
  primary: boolean; // HOME-01
  quality_profile_id: number | null; // LPROF-01
  paused_until: string | null; // HOME-25
}

/** A new, unsaved instance (the server fills in nothing until it is saved). */
export interface InstanceDraft extends SearchSettings {
  id: string | null;
  name: string;
  api_url: string;
  has_api_key: boolean;
  enabled: boolean;
  import_path: string | null;
  quality_profile_id: number | null;
  only_tag_id: number | null;
  skip_tag_id: number | null;
  primary?: boolean;
}

export function connectionAndSearch(i: InstanceDraft): Partial<InstanceDraft> {
  return { name: i.name, api_url: i.api_url, enabled: i.enabled, import_path: i.import_path?.trim() || null,
    quality_profile_id: i.quality_profile_id, only_tag_id: i.only_tag_id, skip_tag_id: i.skip_tag_id, ...pickSearch(i) };
}
