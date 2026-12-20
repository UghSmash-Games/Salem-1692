# Steam release

Uploading a build to the **main** app with SteamPipe.

The script lives in `steam/` and is committed, so an upload is a repeatable command rather than a
remembered sequence of clicks.

⛔ **The Playtest app is ENDED (2026-12-20).** Releases go straight to the main app now. See
*The Playtest app, and what replaced it* below before reviving it — the IDs and the reasoning are
kept there, and `steam/app_build_playtest.vdf` is in git history (removed in this commit), not
lost.

---

## Release log

What actually shipped, and when. Steamworks shows builds per app; this shows a version next to the
tag it came from.

| Version | Date | Playtest (5526150) | Main (5409770) | Tag |
|---|---|---|---|---|
| 1.0.0 | 2026-11-07 | ✅ uploaded & released | ✅ uploaded & released | `v1.0.0` |
| 1.1.0 | 2026-11-25 | ✅ uploaded & released | ✅ uploaded & released | `v1.1.0` |
| 1.2.0 | — | ⛔ app ended | — | `v1.2.0` |

The Playtest column stays because those two releases genuinely went to both apps; a release log that
quietly rewrites what happened is worth nothing.

---

## One-time setup

**1. The IDs are filled in** and committed:

| File | App | Depot |
|---|---|---|
| `steam/app_build_main.vdf` | **5409770** (main) | 5409771 |

**2. steamcmd** — already present, inside the Steamworks SDK:

```
D:\steamworks_sdk_165\sdk\tools\ContentBuilder\builder\steamcmd.exe
```

Verified it launches and self-updates.

**3. A builder account.** Use a Steamworks account with *Edit App Metadata* / *Publish* rights, not
your personal account. Steam Guard will prompt on first login from a new machine; log in once
interactively so the token is cached:

```
steamcmd +login <builder-account> +quit
```

---

## Uploading

Build first (**File → Build Profiles → Build** into `D:\Test Builds`), then:

**PowerShell** (the default terminal — note the leading `&`, which is how PowerShell runs a quoted
executable path):

```powershell
& "D:\steamworks_sdk_165\sdk\tools\ContentBuilder\builder\steamcmd.exe" +login ughsmash_games `
    +run_app_build "D:\GitHub\Salem-1692\steam\app_build_main.vdf" +quit
```

**cmd.exe**, if you prefer it:

```bat
"D:\steamworks_sdk_165\sdk\tools\ContentBuilder\builder\steamcmd.exe" +login ughsmash_games ^
    +run_app_build "D:\GitHub\Salem-1692\steam\app_build_main.vdf" +quit
```

⚠️ `set SC=...` and `%SC%` are **cmd syntax** and silently do nothing in PowerShell — the variable
is never set and `%SC%` is passed through as a literal. Hence the full paths above.

⚠️ **The content root is OUTSIDE the repo.** `D:\Test Builds` is whatever was last built
there, so a git checkout alone does not reproduce a store build. Check the version stamp in the
corner of the host screen matches the tag you are shipping, before uploading.

⚠️ **Paths in a VDF are relative to steamcmd, not to the VDF.** Absolute paths, as above, avoid the
most common SteamPipe mistake: an upload that succeeds against the wrong folder.

### Then set it live — deliberately, in the web UI

Both scripts have `"setlive" ""` **on purpose**. A value there pushes the build live the instant the
upload finishes. Instead:

**Steamworks → your app → Builds → select the build → set the branch → Publish.**

That extra click is the only thing between a bad build and everyone's library.

---

## What is excluded, and why it matters

Unity emits a folder next to every build literally named
`Salem 1692_BurstDebugInformation_DoNotShip`. The depot config excludes it, along with `*.pdb` and
`*_BackUpThisFolder_ButDontShipItWithYourGame*`.

Verified against the actual build in `D:\Test Builds`: the exclusion matches that folder, and what
remains is exactly `Salem 1692.exe`, `Salem 1692_Data`, `UnityPlayer.dll`, `UnityCrashHandler64.exe`,
`MonoBleedingEdge` and `D3D12` — 111 MB.

⚠️ **The whole folder ships together.** The `.exe` alone will not start; `Salem 1692_Data` is not
optional. SteamPipe handles this correctly by uploading the content root recursively — this matters
when someone zips a build by hand instead.

---

## Steamworks app configuration (once)

- **Launch option** — executable `Salem 1692.exe`, OS Windows. Without one, Steam installs the depot
  and has nothing to run.
- **Playtest** — ended; see below. Nothing to configure.
- The game needs **no Steamworks SDK integration**: no achievements, no overlay hooks, no Steam
  networking. It is a standalone binary that happens to be distributed through Steam, and the host
  reaches the relay over plain HTTPS/WSS.

---

## The Playtest app, and what replaced it

**Ended 2026-12-20.** Steam Playtest app **5526150** (depot 5526151), created from the main app's
store page, carried 1.0.0 and 1.1.0 and is no longer used. Releases go to the main app, 5409770.

The IDs are recorded here rather than deleted because a Playtest app is not re-creatable with the
same identity — re-enabling Playtest on the store page makes one, and whether it comes back as this
App ID is Steam's business, not ours. `steam/app_build_playtest.vdf` is one `git show` away if it
is ever wanted; it was removed from the working tree so nobody can run it by habit and quietly push
a build to an app nobody is watching.

🔴 **What this costs, so the decision is honest.** The Playtest was the only place a build could be
put in front of real players before it reached everyone who owns the game — most importantly for a
`protocolVersion` bump, which breaks every installed host on purpose. A **beta branch on the main
app** is the replacement (see *Version discipline*). It is a genuine substitute, but it is opt-in
from the Steam client rather than a separate app, so nobody lands on it by accident and nobody lands
on it at all unless they are told to.

---

## Version discipline

The build's version comes from `VERSION.txt` via `scripts/set-version.mjs`, shows bottom-right on the
host screen, and should match the git tag:

```bash
node scripts/set-version.mjs 1.0.1
# build, test
git tag -a v1.0.1 -m "v1.0.1" && git push && git push --tags
```

Update `desc` in both VDFs to match, so the Steamworks build list maps one-to-one to a tag. A bug
report that says "v1.0.1" should lead to exactly one commit.

🔴 **A host build is the one tier players control the update of.** If a release bumps
`protocolVersion` (see protocol.md), every older host build stops being able to host — intentionally.

⚠️ **The Playtest app used to be where that got proved before it reached anyone, and it is gone.**
Use a **beta branch on the main app** instead: upload, set the build live on a named branch rather
than `default`, opt in from the Steam client's Betas tab, and confirm the refusal message reads
sensibly before promoting to `default`. A protocol bump shipped straight to `default` is the one
release that cannot be taken back quietly — every host build already installed stops working the
moment the relay and web client move.

---

## Checklist per release

- [ ] `node scripts/set-version.mjs <version>` — all three tiers agree
- [ ] Tests green: server `npx jest --runInBand`, webclient vitest single-thread
- [ ] Unity build into `D:\Test Builds`, launched once and verified
- [ ] `desc` updated in `steam/app_build_main.vdf`
- [ ] `CHANGELOG.md` entry written — it is the source for the Steamworks patch notes, so
      write it there and paste, rather than typing notes into Steam and losing them
- [ ] Upload to **main**, set live — and for a `protocolVersion` bump, to a beta branch first
- [ ] Relay deployed if it changed (`fly deploy … --ha=false`), between sessions
- [ ] `git tag` pushed
