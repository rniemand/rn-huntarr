// NOTIFY-01..11: notification targets; url and token are write-only (has_url / has_token say whether they're set).
export type NotifyKind = 'discord' | 'ntfy' | 'apprise' | 'webhook';
export interface NotifyTarget {
  id: string | null; name: string; kind: NotifyKind; has_url: boolean; has_token: boolean; enabled: boolean; events: string[];
  quiet_start: string | null; quiet_end: string | null; last_error: string | null; last_error_at: string | null;
}
export interface SentNotification { at: string; event: string; title: string; target_id: string; target: string; ok: boolean; error: string | null }

export const MAX_TARGETS = 5;

export const events: [string, string, string][] = [
  ['media_ready', 'Ready to watch', 'New episodes and movies have arrived, sent once a batch has finished. Better-quality replacements are left out.'],
  ['weekly_summary', 'New this week', 'Once a week, the episodes and movies that arrived in the last 7 days, and what the hunts searched for. The day and hour are under All targets.'],
  ['media_request', 'Media request', 'A user asks for a movie or show. Approve or decline it in My Media, under Requests.'],
  ['problem_report', 'Problem report', 'A user reports a problem with a movie or an episode. It is in My Media, under Problems.'],
  ['item_failing', 'Keeps failing', 'Three downloads in a row failed for an episode, movie or album, so it needs a release picked by hand. Sent once, until it is imported.'],
  ['encode_failed', 'Encode failed', 'Files that failed to encode, grouped over 2 minutes.'],
  ['encode_finished', 'Encoding finished', 'The encode queue ran dry: how many were encoded or failed, and the space saved.'],
  ['download_limit', 'Daily download limit', 'Hunting stopped for the day because SABnzbd reached the limit.'],
  ['app_offline', 'App offline', 'An app has been unreachable for the offline delay; and when it is back. Also when RnHuntarr had no MariaDB for that long, once it has again.'],
  ['health_issue', 'Health issue', 'An app reports an error or warning that is still there at the next check; and when it clears.'],
  ['backup_failed', 'Backup or schedule failed', 'A scheduled backup of RnHuntarr could not be saved, or another schedule failed, such as a speed limit while SABnzbd was away.'],
  ['sign_in_failed', 'Failed sign-ins', '5 failed sign-ins from one address within 15 minutes; at most once an hour per address.'],
  ['hunt_command_failed', 'Search failed', 'A search command failed or timed out. Noisy with slow indexers, so off for new targets.'],
];

/** NOTIFY-11: a sent event as the settings call it; five more are sent without being picked. */
export const eventName = (id: string) => ({ app_online: 'App back online', database_back: 'Database back', schedule_failed: 'Schedule failed', quiet_summary: 'Quiet hours summary', test: 'Test' } as Record<string, string>)[id]
  ?? events.find(([e]) => e === id)?.[1] ?? id.replaceAll('_', ' ');

/** The URL and token fields each kind asks for. */
export const kinds: Record<NotifyKind, { title: string; url: string; urlHelp: string; placeholder: string; token: string | null; tokenHelp: string }> = {
  discord: { title: 'Discord', url: 'Webhook URL', placeholder: 'https://discord.com/api/webhooks/…',
    urlHelp: 'In Discord: Server Settings → Integrations → Webhooks → New Webhook → Copy Webhook URL.', token: null, tokenHelp: '' },
  ntfy: { title: 'ntfy', url: 'Topic URL', placeholder: 'https://ntfy.sh/my-topic',
    urlHelp: 'The ntfy server and topic, for example https://ntfy.sh/my-secret-topic.',
    token: 'Access token', tokenHelp: 'Only for a protected topic (tk_…). Optional.' },
  apprise: { title: 'Apprise', url: 'Apprise API URL', placeholder: 'http://apprise:8000/notify/apprise',
    urlHelp: 'Your Apprise API server\'s notify address: /notify/{key} for a saved configuration, or /notify with the Apprise URLs below. Apprise reaches Telegram, Pushover, Slack, email and 100+ more.',
    token: 'Apprise URLs', tokenHelp: 'Only with /notify: the Apprise URLs to send to, for example tgram://bottoken/chatid. Optional.' },
  webhook: { title: 'Webhook', url: 'URL', placeholder: 'https://example.com/hook',
    urlHelp: 'Receives a POST with JSON: event, level, title, body, link, instance and at.',
    token: 'Bearer token', tokenHelp: 'Sent as Authorization: Bearer …. Optional.' },
};
