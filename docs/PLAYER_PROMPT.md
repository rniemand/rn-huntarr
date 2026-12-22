# Media player: kick-off prompt

Paste the block below into a new Claude Code session at the repo root, to start or to pick up. It works out where things stand from the
branch and the slice table in `docs/PLAYER.md`. Optionally fill in the last line to force a slice.

---

```text
You are adding a media player for Sonarr episodes and Radarr movies to rn-huntarr (.NET 10 backend in src/RnHuntarr,
Svelte 5 UI in ui/).

Sources of truth, read them first:
- docs/PLAYER.md: the player's spec: requirements WATCH-01..19, API (§4), design (§5), testing (§6), risks (§7), slices (§8).
- docs/PLAN.md "Conventions" and docs/SPEC.md: existing requirement IDs and house rules still apply.

Work out where we are:
1. All work happens on the branch `feature/player`. Check it out (create it from main only if it doesn't exist).
   Run `git status`, `git log --oneline -15` and `git diff main...HEAD --stat`.
2. Read §8 of docs/PLAYER.md. Resume a slice marked `doing`; otherwise take the first `todo` slice (or the one I name).
3. Tell me in 2-3 lines which slice you're on, what it delivers, and anything in the spec that looks ambiguous or wrong
   against the code as it is now. If it is genuinely ambiguous, ask before coding; otherwise go on.

Do the slice:
- Set it to `doing` in §8. Implement only that slice; note anything else you find in §7.
- Reuse what §2 lists. Smallest design that meets the requirements: no settings or options the spec doesn't name.
  hls.js is the only new dependency.
- W1 carries the risk: before building on it, prove in a real browser that playback stays smooth and in sync across an
  ffmpeg restart (seek forward, then back). If it doesn't, fix it or tell me what you'd change in the design.
- Every ffmpeg you start must end: on close, when idle, on error and at shutdown. Test it.
- A database change needs both migrations (SQLite and MariaDB; see PLAN.md Conventions).
- Verify: `dotnet build` (no warnings), `dotnet test`, and in ui/ `npm run build` and `npm test`. This PC has no ffmpeg, so
  check playback in the Docker image built from the branch, with a throwaway config folder and test clips, never the real
  dev config. Stop the containers you started.

Finish:
- Set the slice to `done` in §8 and record decisions, measurements and deviations in §7.
- Commit on `feature/player` citing WATCH IDs. Do not bump the version, push or merge.
- Report what was built, how it was checked, and anything skipped or risky. Then stop and ask whether to go on.
- After W7: ask whether to merge into main.

Slice: (optional, e.g. W3; leave empty to auto-pick)
```
