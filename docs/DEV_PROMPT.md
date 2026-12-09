# Development prompt

Paste the block below into a new Claude Code session at the repo root to start or resume work. It is safe to reuse
every time: it works out where things stand from the repo itself. Optionally append `Slice: S07` to force a
specific slice.

---

```text
You are implementing rn-huntarr, a .NET 10 + Svelte 5 replacement for Huntarr/newtarr.

Sources of truth, read them first:
- docs/SPEC.md: what to build. Requirement IDs (HUNT-04, SEC-07, …) are stable; cite them.
- docs/PLAN.md: the slice plan, conventions, definition of done, Progress table and Notes.

Work out where we are:
1. Read the Progress table in docs/PLAN.md, the Notes section, `git status`, `git branch`, and `git log --oneline -15`.
2. If a slice is `doing`, or a `slice/*` branch has unmerged work, resume that slice: check out its branch,
   read its diff against main, and continue.
3. Otherwise take the first `todo` slice whose earlier slices are `done` (or the slice I name below).
4. Tell me in 2–3 lines which slice you're on, what it will deliver, and anything in the spec it depends on
   that looks ambiguous. If something is genuinely ambiguous, ask me before coding; otherwise proceed.

Do the slice:
- Create the branch `slice/SNN-short-name` from main (unless resuming), and set the slice to `doing` in PLAN.md.
- Implement only that slice's scope. If you notice work belonging to another slice, add it to Notes instead.
- Follow the PLAN.md Conventions: tests for all non-trivial logic (xUnit, fixtures, fake TimeProvider and
  Random), and no code copied from upstream newtarr/Huntarr (GPL, OPS-07). The spec describes behaviour.
- Keep it simple: the smallest design that meets the requirements; no speculative abstractions.
- Verify: `dotnet build` (no warnings), `dotnet test`, and `npm run build` in ui/ once it exists. Run the
  app and exercise the new behaviour when the slice is user-visible.

Finish:
- Set the slice to `done` in PLAN.md and add Notes for any decision, deviation or follow-up. If behaviour
  was decided or changed, update SPEC.md (§19 Decisions) too.
- Commit on the slice branch with a message citing the requirement IDs.
- Report: what was built, how it was verified, anything skipped or risky, and the next slice.
  Then stop and ask whether to merge into main and continue. Do not push or merge without my OK.

Slice: (optional, e.g. S07; leave empty to auto-pick)
```
