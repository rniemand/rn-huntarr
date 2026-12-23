/** SDISC-04: which episodes a newly added show downloads: Sonarr's name for it, the menu's text, and what the message after adding says. */
export const episodeChoices = [
  ['all', 'All seasons', 'Sonarr is searching for its episodes'],
  ['firstSeason', 'Season 1 only', 'Sonarr is searching for season 1'],
  ['pilot', 'Pilot only', 'Sonarr is searching for the pilot'],
  ['lastSeason', 'Latest season and new ones', 'Sonarr is searching for the latest season'],
  ['future', 'New episodes only', 'Sonarr will get new episodes as they air'],
  ['none', 'Nothing yet', 'nothing is downloaded until you monitor something'],
] as const;
export type Episodes = (typeof episodeChoices)[number][0];
/** A saved choice, or all seasons when it isn't one. */
export const episodesFrom = (saved: unknown): Episodes => episodeChoices.find(([v]) => v === saved)?.[0] ?? 'all';
export const afterAdding = (e: Episodes) => episodeChoices.find(([v]) => v === e)![2];
