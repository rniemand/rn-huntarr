# Library cache — kick-off prompt

Paste the block below into a new Claude Code session at the repo root. It is safe to reuse: it works out where things
stand from the branch and `docs/CACHE.md`'s progress table. Optionally append `Phase: C3` to force a phase.

---

```text
You are adding a database-backed cache for Sonarr/Radarr/Lidarr library data to rn-huntarr (.NET 10 backend in
src/RnHuntarr, Svelte 5 UI in ui/).

Sources of truth, read them first:
- docs/CACHE.md: the cache spec: requirements CACHE-01..12, design, the keys (§5), the invalidation matrix (§6),
  the history watcher (§7), risks (§8) and the phase table (§9).
- docs/SPEC.md and docs/PLAN.md "Conventions": existing requirement IDs and house rules still apply.

Work out where we are:
1. All work happens on the branch `feature/arr-cache`. Check it out (create it from main only if it doesn't exist).
   Run `git status`, `git log --oneline -15` and `git diff main...HEAD --stat`.
2. Read §9 of docs/CACHE.md. Resume a phase marked `doing`; otherwise take the first `todo` phase (or the one I name).
3. Tell me in 2-3 lines which phase you're on, what it delivers, and anything in the spec that looks ambiguous or
   wrong against the code as it is now. If it is genuinely ambiguous, ask before coding.

Do the phase:
- Set it to `doing` in §9. Implement only that phase; note anything else you find in §8 instead.
- Rule 1 of the spec is the one that matters most: after any RnHuntarr action, the next read of what it touched must
  be live. Rule 2: the cache holds only what the *arr said; encoded state, favourites, likes, paths and links are
  laid over it per request.
- Before you add invalidation for an endpoint, re-read that endpoint and grep for every other writer of the same *arr
  data; if §6 missed one, add it to §6 in the same commit.
- Tests: xUnit with a fake TimeProvider and a fake *arr HttpMessageHandler, as the existing tests do. Every §6 row
  your phase covers gets a test asserting exactly which keys were invalidated.
- Verify: `dotnet build` (no warnings), `dotnet test`, and `npm run build` in ui/. For UI phases run the app and check
  a page paints from cache, then refreshes, and that an action followed by its reload shows the new state.

Finish:
- Set the phase to `done` in §9 and record decisions or deviations in §8.
- Commit on `feature/arr-cache` citing CACHE IDs. Do not bump the version, push or merge.
- Report what was built, how it was verified, anything skipped or risky, and the next phase. Then stop and ask
  whether to continue.
- After C6: fold §3 into docs/SPEC.md as §24, update README.md, and ask whether to merge into main.

Phase: (optional, e.g. C3; leave empty to auto-pick)
```
