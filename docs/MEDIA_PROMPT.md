# My Media: kick-off prompt

Paste the block below into a new Claude Code session at the repo root, to start or to pick up. It works out where things stand from the
branch and the table of steps in `docs/MEDIA.md`. Optionally fill in the last line to force a step.

---

```text
You are adding My Media, a Plex- or Jellyfin-style place to browse and play Sonarr shows and Radarr movies, to rn-huntarr
(.NET 10 backend in src/RnHuntarr, Svelte 5 UI in ui/). The player itself exists (WATCH-01..19).

Sources of truth, read them first:
- docs/MEDIA.md: the spec: requirements MEDIA-01..18, pages and API (§4), layouts and design (§5), testing (§6), risks (§7), steps (§8).
- docs/PLAYER.md for the player, docs/PLAN.md "Conventions" and docs/SPEC.md: existing requirement IDs and house rules still apply.

Work out where we are:
1. All work happens on the branch `feature/my-media`, never on main. Check it out (create it from main only if it doesn't exist).
   Run `git status`, `git log --oneline -15` and `git diff main...HEAD --stat`.
2. Read §8 of docs/MEDIA.md. Resume a step marked `doing`; otherwise take the first `todo` step (or the one I name).
3. Tell me in 2-3 lines which step you're on, what I'll be able to try after it, and anything in the spec that looks ambiguous
   or wrong against the code as it is now. If it is genuinely ambiguous, ask before coding; otherwise go on.

Do the step:
- Set it to `doing` in §8. Implement only that step; note anything else you find in §7.
- Reuse what §2 lists, and the app's own colours, buttons and components. Smallest design that meets the requirements: no
  settings or options the spec doesn't name, and no new dependencies.
- The layouts in §5 are the aim, not pixels: improve on them where the real page shows a better way, and say so in §7.
- Don't change how the existing library pages or the player behave, except where the spec says so.
- A database change needs both migrations (SQLite and MariaDB; see PLAN.md Conventions).
- Verify: `dotnet build` (no warnings), `dotnet test`, and in ui/ `npm run build` and `npm test`. Then look at it in a browser,
  at computer and phone size, in the light and dark theme, with the Docker image built from the branch, a throwaway config folder, test clips
  and a stand-in Sonarr and Radarr that serve posters and fanart, never the real dev config. This PC has no ffmpeg; the image does.
  Stop the containers and programs you started.

Finish:
- Set the step to `done` in §8 and record decisions and deviations in §7.
- Commit on `feature/my-media` citing MEDIA IDs. Do not bump the version, push or merge.
- Show me a screenshot of what's new, at computer and phone size. Report how it was checked, and anything skipped or risky.
  Then stop and ask whether to go on.
- After M7: ask whether to merge into main.

Step: (optional, e.g. M3; leave empty to auto-pick)
```
