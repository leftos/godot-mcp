---
name: godot-mcp-nextup
description: Profile for the user-level `nextup` skill in the godot-mcp repo — loaded by `nextup` at its step 0 for this project's plan order and gates. Not a loop of its own; invoke `/nextup`.
---

# godot-mcp profile for `nextup`

The generic loop is the user-level `nextup` skill; this file supplies only what is godot-mcp-specific.

siblings: none
linear: godot-mcp

## Plan and tracker

- The plan lives in Linear: every task is a Linear issue in team GMCP, per `~/.claude/docs/plan-operations.md`; `docs/plans/MAIN.md` is its generated snapshot, never edited by hand. Project order, which is the order the queue is worked: `Ideas from the survey and the projects`, `Singles`, `Docs`. The next item is the first Todo of the first project that has one; inside a project, bug reports and requests from the game repos come ahead of the backlog.
- A steer or a finding the item does not fix gets an **add**, in the project whose files it shares, else in `Singles`.
- Tracker: **triage** as plan-operations says (GitHub issues reach the team through Linear's sync; an untriaged one is top-level with no project), each untriaged issue placed in the project that shares its files, else in `Singles`.
- **A friction report from another repo takes priority and joins vNext at once.**

  A report a game repo files (its body names the `**Project:**` it came from, or a "From <repo>" opening) is the owner's standing authorization: at triage, or the moment it is read, it gets `linear release add godot-mcp <ID>` and `linear edit <ID> --priority high --by owner`, so the release fence admits it and the queue works it ahead of every Medium item.

  vNext holds only such reports, large designs among them, and flaky or timing-out tests (Urgent, `load-proof-tests`), which join vNext the moment they are booked. Other work of this repo's own (survey ideas, conventions to meet, internal findings) goes to `vNext+1`.

  The owner has authorized everything godot-xaml asks of godot-mcp at High: each of its requests, and each item booked to deliver one (a follow-up or a defect found on the way included), joins vNext at High as above, and its reply names the IDs and their release so godot-xaml's tracking issue can follow them.
- **No owner interview.** `nextup`'s interview and decision round are replaced here by CLAUDE.md's autonomy rule: each open question, branch verdict and design question is settled by the recommended option, written into the design doc and a comment on the issue, and dispatched on. A question a guess cannot settle goes to the ticket's filer (an issue comment, or an inbox request to the filing repo) with the item **block**ed on it, never to the owner.
- A design for open work stays in `docs/plans/<name>.md`, linked from its issue. Once its last step lands, its rulings go into `docs/DECISIONS.md` and the file moves to `docs/plans/archive/`.
- Pre-loop hook: **trade driving lessons with the other projects.** Run the user-level `conventions-sync` skill once with `--stack driving`, before the queue is read. When it changed anything, `docs/DRIVING_CONVENTIONS.md` and `docs/.conventions-sync-driving.json` land on main as their own `docs:` commit, staged by name, before the first worktree is cut; the skill commits its side of `~/.claude` itself.

## Inbox watch

Every `nextup` session here also runs the `monitor-inbox` skill, so a request or issue that arrives mid-session is worked in it, not left for the next one. Load it once section 0 is done and arm its watch before the first dispatch; its rules hold for the whole session, with these differences:

- **An arrival joins the slice.** It is booked and placed as "Plan and tracker" above says, then takes the next free slot, urgent ones first, ahead of the queue's next item. Independence and the concurrency ceiling still apply, and no running item is stopped for it.
- **The watch is not work in flight.** It never holds a refill, a landing or the checkpoint.
- **The watch outlives the checkpoint.** After the closing message it stays armed, so a request that arrives before the `/clear` is worked in this session. Ship when its quiet line fires, as `monitor-inbox` says, if the checkpoint has not already.
- **The checkpoint handoff is the only handoff.** From 600K of context take no new request, stop re-arming the watch and write the checkpoint handoff, never `/handoff monitor-inbox`; what arrives after that stays unread for the next session, whose section 0 reads it.

## Gates

Each runs through `run.ps1`, which wraps it in `gate run` through `tools/gate.ps1` and writes `.tmp/<command>.log`: `pwsh run.ps1 build` (warnings are errors), `pwsh run.ps1 test` (unit), `pwsh run.ps1 gdtest` (headless GDScript tests), `pwsh run.ps1 pytest` (for a change under `tools/`), `pwsh run.ps1 format-check`, and the itest groups that exercise the change (`pwsh run.ps1 itest -Groups <a,b>`, or `-Filter` for a class).

**The full itest runs only for a release** (owner ruling): it takes 23 minutes on a free builder and far longer on a busy one. A brief names its itest groups, usually one to three, and never `-Since`, whose rules select every group for most changes under `src/`. A change to the launch, the stop, the bridge's frames or the test harness names the groups it can reach, still not all of them.

`prek run --all-files` runs the lint hooks (CSharpier, line length, the build, gdformat, gdlint, gdcomplexity, ruff) and no test.

## Release step

A Ship (`/monitor-inbox`, `/ship-to-main`, a `nextup` checkpoint) cuts a release without asking whenever `CHANGELOG.md` has an `## Unreleased` section with bullets; landings that took no bullet (docs only) wait for the next one.

1. Run the release gates: `pwsh run.ps1 build`, `test`, `gdtest`, `format-check` and the full `pwsh run.ps1 itest`. A red gate holds the release and becomes the next item, booked Urgent.
2. Run DEVELOPMENT.md's "CI and releases" procedure as written: choose the version by its rule, land the version commit, push the tag, `linear release complete`, `pwsh run.ps1 install` from the main checkout, then the note to every Godot repo on this machine, which finishes the release.
3. The install adds a version folder behind the launcher and stops no running server: each keeps the version it started with. It prints a line for every Claude session whose server still runs an older version, naming the session and its project folder, so the user can `/mcp` it; each such line goes into the reply, as does any `install: stopped the godot-mcp server …` line (only the migration of an install from before the versioned layout prints one).
4. The install also runs `--sweep-agents` (the `godot-agent-sweep` skill), so a new tool reaches every agent that drives Godot: an agent spawns with only the tools its `tools:` list names. Its `unmarked, skipped` and error lines go into the reply with the install's own.

## Orchestration

- Source and test edits go to the `implementer` agent; the main session owns docs, plans and commits, and never commits while an implementer has work in the tree.
