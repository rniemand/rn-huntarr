# Hunting

[← Back to the README](../../README.md)

Hunting is what RnHuntarr is for: it asks Sonarr, Radarr and Lidarr to search for what's **missing**, and for **better
versions** of what's below your quality cutoff, a few items at a time so your indexers aren't flooded.

## How it works

Every instance runs its own cycle:

1. Pick a few missing items, and a few that can be upgraded: at random, or the [newest first](#settings-for-each-instance).
2. Ask the app to search for them.
3. Wait (15 minutes by default), then start again.

An item that was searched is left alone for a week. The app itself chooses and downloads the release, by its own quality
profiles.

The defaults are gentle: one missing item a cycle, no upgrades, at most 20 searches an hour. Raise them once you're happy.

## Settings for each instance

Add up to 9 instances of each app, each with its own settings. **App defaults** holds what new instances start with.

| Setting | Default | What it does |
|---|---|---|
| Missing per cycle | `1` | Missing items searched each cycle. 0 turns missing searches off. |
| Upgrades per cycle | `0` | Items below the cutoff searched each cycle. 0 turns upgrades off. |
| Seconds between cycles | `900` | Wait between cycles, 60 seconds to 7 days. |
| Hourly search cap | `20` | Most searches an hour; protects your indexers. |
| Max download queue | general setting | Skip a cycle while the download queue holds this many items. -1 turns it off. |
| Monitored only | on | Only search what's monitored. |
| Skip future releases | on | Skip what isn't released yet or has no release date. |
| Newest first | off | Search the latest releases first instead of a random pick. With a big backlog, old items can take long to get a turn. |
| Missing / Upgrade mode | per app | See below. |
| Quality profile for searches | each item's own | Move an item to this profile before searching for it. It stays on it. |
| Only search tagged | everything | Hunt only shows, movies or artists with this tag in the app. |
| Don't search tagged | no limit | Leave those with this tag alone, e.g. to never upgrade the kids' shows. |
| Import folder | empty | See [importing](#importing-a-folder). |

**Modes**

| App | Missing | Upgrades |
|---|---|---|
| Sonarr | Episodes, season packs (good for torrents) or whole shows | Episodes or season packs |
| Radarr | Movies, released physically, digitally or in cinemas | Movies |
| Lidarr | Every missing album of an artist, or single albums | Albums |

## Limits

- **Hourly search cap,** per instance. It counts from the top of the hour. Searches you start yourself don't count.
- **Daily download limit** (Settings → General): hunting stops for the day once SABnzbd has downloaded this many GB, and
  goes on at midnight. Needs [SABnzbd](downloads.md#sabnzbd) connected. Handy on a capped connection.
- **Low disk space** (Settings → General): an app doesn't hunt while all its root folders have less than this free.
- **Max download queue:** hunting waits while the queue is full.
- **Search an item again after** (Settings → Search state): 168 hours by default. An item that searches keep not
  finding waits longer each time: 2, 4, then at most 8 times as long, until it is imported or a download of it fails.
  When three downloads in a row fail, the wait grows the same way, and the item is marked "Failed 3×" in the Missing and Upgrades tabs:
  pick another release by hand, or take it [out of hunting](#doing-it-by-hand). A season, show or artist is
  searched again as soon as one of its items is due. The Missing and Upgrades tabs on Home show when each item is next. You can also reset this memory for everything, one app or one instance.

## Scheduling

**Configuration → Scheduling** runs actions at set times, every day or on chosen days, for everything, one app or one
instance:

- pause or resume hunting;
- change the hourly search cap, and put it back;
- [limit SABnzbd's speed](downloads.md), and lift the limit;
- pause or resume [encoding](encoding.md#the-jobs-page), for example to encode only at night;
- [back up](installation.md#updating-and-backups) RnHuntarr itself.

Times use the container's `TZ`. A History tab shows what ran.

## Doing it by hand

The [Home page](dashboard.md) has buttons to run a cycle now, pause and resume. **Pause all** at the top stops hunting for
every app until you press **Resume all**, or a schedule resumes it. **Pause for…** beside it stops it for 1, 3, 8 or 24 hours. Its Missing and Upgrades tabs list
everything the hunt will get to, where you can search for items yourself, pick a release, or take them out of hunting:

- **Don't search** (**Skip** on a phone) leaves an item alone but keeps it monitored, so the app can still pick it up by itself when a release appears.
  It stays in the list, marked "Don't search"; the button beside it undoes it.
- **Ignore** unmonitors it in the app, so nothing looks for it any more.

## Importing a folder

Give an instance an **Import folder**, as the app sees it, and its Home page gets a button that asks the app to scan and
import it. Type the folder, or pick one of SABnzbd's categories to fill it in.

## History

**Home → History** lists every item searched, with a link to it in its app. Filter by app, instance, missing or
upgrade, age, or text. Entries are kept for 90 days unless you change that in Settings.

**Result** says what came of each search:

| Result | Means |
|---|---|
| Imported | A release was found, downloaded and imported. |
| Grabbed | A release went to the download client, but isn't imported yet. |
| Failed | The download failed. If the app grabs another release soon after, it goes back to Grabbed. |
| Waiting | Searched less than an hour ago, nothing grabbed so far. |
| Nothing found | Nothing was grabbed within an hour. |

Searches from before RnHuntarr kept results show a dash. **Home** shows the share of the last 30 days' searches that ended in an
import, under Hunted and Upgrade searches.

**Save as CSV** saves what the page lists, on every page of it, for a spreadsheet.

**Clear** deletes what the page lists. With a search or filter on, only the entries that match go.
