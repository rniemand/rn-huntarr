# SABnzbd, Prowlarr and Profilarr

[← Back to the README](../../README.md)

All three are optional. Connect them under **Apps** in the side panel (**Connect more apps**, once you have one); each then gets a tile on Home.

## SABnzbd

![SABnzbd on Home](../images/sabnzbd.png)

- **Queue:** live, with speed and time left. Pause, resume, reorder, sort or delete downloads, one or several at once.
- **Search** the whole queue by name.
- **Select several:** tick downloads on any page, or tick a page and choose **Select all** for the whole queue or everything a search found.
  Then pause, resume or delete them together.
- **Pause all / Resume all:** pause every download, then resume a few at a time to spread a long queue over several days.
- **Limit** on the Download speed card slows SABnzbd down, until you choose None or SABnzbd restarts.
- **While watching** beside it slows SABnzbd down only while someone watches a video in RnHuntarr or on a connected [Plex](video.md#plex). About two minutes after, the limit from before is back.
- To have another limit at night, add a schedule with **Limit SABnzbd to…** in [Scheduling](hunting.md#scheduling), and one with **Lift SABnzbd's limit**.
- **Speed graph** of the last 5 minutes, and totals for today, this week, this month and what's left in the queue.
- **History** with filters, and why something failed. **Retry** downloads a failed one again, while SABnzbd still has its files.
- **Categories:** add, change and remove SABnzbd's own categories.
- **Servers:** what each news server delivered, over 7 days to a year.
- **Daily download limit:** stop [hunting](hunting.md#limits) for the day after a set number of GB.
- **Browser notifications** when a download finishes or fails, set per browser on the SABnzbd page.

You can add up to 9 instances. Home shows the primary one.

## Prowlarr

Search all your indexers from one place, by text, category or indexer, and send a result straight to SABnzbd. Releases you've
already sent are marked, so you don't get them twice. Recent searches and sent releases have their own tabs.

![Prowlarr search](../images/prowlarr.png)

## Profilarr

See how many quality profiles your databases hold, which apps they are synced to, and when that last happened. Works with
Profilarr v2; an API key with read access to System is enough.
