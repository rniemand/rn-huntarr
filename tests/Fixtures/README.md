# *arr API fixtures

JSON responses used by the tests with a fake `HttpMessageHandler` (see PLAN.md conventions).
Files are named after the endpoint they stand in for. Until real recordings replace them, they are
hand-written in the shape of the current APIs (Sonarr v4, Radarr v5, Lidarr v2, Readarr 0.4), trimmed to the
fields we read plus a few neighbours. Never put real API keys or private hostnames in here.

`lidarr/wanted-missing.json` is recorded from Lidarr 3.1.6 (trimmed to the fields read); `lidarr/wanted-cutoff.json` is
hand-made from those records, because a library without files has no cutoff-unmet albums.

`sabnzbd/queue.json` is hand-written in the shape of SABnzbd 4.x `mode=queue&output=json` (numbers as strings, as
SABnzbd sends them).
