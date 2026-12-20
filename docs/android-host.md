# Android host

Running the Unity host on an Android phone or tablet, so a group can play with no PC in the room.

The Android host is **the same host**, not a reduced one. It connects out to the deployed relay over
`wss://`, shows the room code and join URL, and holds the whole game in memory exactly as the PC
build does. Nothing in the protocol changes, nothing in the rules changes, and the relay cannot tell
the two apart. `protocolVersion` stays **1**.

---

## What is actually Android-specific

Three things, and that is the whole list. Everything else is shared code running unmodified.

| | Where | Why |
|---|---|---|
| Screen never sleeps | `AndroidHostRuntime` | The board is read across a room for an hour with no touch input — precisely what the idle timer switches the screen off for. |
| "Keep this app open" notice in the lobby | `AndroidHostRuntime` | Android pauses Unity's game loop when the app leaves the foreground. See below. |
| Safe-area inset | `AndroidHostRuntime` | Keeps the board clear of the notch, punch-hole and gesture bar. |

`Assets/Project/Scripts/UI/HostDisplay/AndroidHostRuntime.cs` holds all three, inside a single
`#if UNITY_ANDROID`, so on every other platform it compiles to an empty class. It is
self-bootstrapping (`[RuntimeInitializeOnLoadMethod]`) like `HostSplashScreen`, `HostTitleScreen`
and `HostSystemMenu` — which means **no scene was edited**, and the PC build's scenes are
byte-identical on this branch.

The gate is `#if UNITY_ANDROID` and deliberately **not** `&& !UNITY_EDITOR`: excluding the Editor
would mean this code could never be compiled on a machine with no Android player module — the
machine it is most likely to be broken on.

### Backgrounding: survivable, not free

🔴 **Android PAUSES Unity's game loop whenever the app leaves the foreground.** A notification
pulled down, the screen locking, a switch to another app — the host stops answering the relay and
stops driving the game. `Application.runInBackground` does not change this, and **an Android
foreground service would not either**: a service keeps a *process* alive, and the problem is that
Unity's own loop is stopped.

So the fix is not to prevent it but to survive it, which is what host reconnection is for:

- The relay **reserves** the room (`host_disconnected`, not `room_closed`) and keeps every seat,
  every seat token and the room code.
- On resume, `NetworkManager.AfterSocketConnected` sends `rejoin_host` with the host token and gets
  the **same room code** back, plus the roster it missed.
- `OnApplicationPause` / `OnApplicationFocus` reset the reconnect backoff, so a host backgrounded
  for a minute does not come back with its retry budget already spent.
- The window is **`HOST_GRACE_MS` = 120 seconds**. Past that the room is reaped and the game is over.

That is why the lobby notice says *"Keep this app open during the game. If you switch away, play
pauses for everyone."* — it is accurate, which "the game will be fine" would not be.

See `docs/host-reconnect-playtest.md` and CLAUDE.md → *Host Reconnection*.

### Touch needed no code at all

Checked rather than assumed:

- `activeInputHandler: 2` (both input systems), so `Input.GetKeyDown` works.
- The host scene has an `EventSystem`, and `HostTitleScreen` / `HostSystemMenu` each create one if
  there is not one — so buttons are live in any scene.
- Every host control is a real `UnityEngine.UI.Button`, and the standalone input module routes
  touches to buttons on Android without configuration.
- Android's **back** gesture arrives as `KeyCode.Escape`, which is already exactly what
  `HostSystemMenu` opens on and what `HostTitleScreen` uses to leave the instructions page.
- `HostSplashScreen` dismisses on `Input.anyKeyDown || GetMouseButtonDown(0)`; a tap satisfies the
  second.

---

## Compile-checking the Android code without an Android module

An ordinary batchmode compile builds for the **active** platform, so it never looks inside
`#if UNITY_ANDROID` — it proves the class exists and is empty, which is the right answer for the PC
build and no answer at all for the Android one. That is a real gap: otherwise the Android branch is
first compiled by the first person who has the module installed.

It can be checked here. Unity keeps the exact compiler arguments it used, so the same compile can be
re-run with the platform defines swapped:

```powershell
(Get-ChildItem "Library\Bee\artifacts\*.dag\Assembly-CSharp.rsp").FullName
```

Copy that response file; drop its `-out:` and `-refout:` lines, drop the `UNITY_STANDALONE*` and
`UNITY_EDITOR*` defines, add `-define:UNITY_ANDROID` and a scratch `-out:`; then run Roslyn:

🔴 **`-refout:` is the one that bites, and this is not hypothetical — it cost a build on
2026-12-02.** The response file carries **two** output paths, and the second is easy to miss:

```
-out:"Library/Bee/artifacts/<hash>.dag/Assembly-CSharp.dll"
-refout:"Library/Bee/artifacts/<hash>.dag/Assembly-CSharp.ref.dll"
```

Redirect `-out:` but leave `-refout:`, and your scratch compile cheerfully **overwrites Unity's own
reference assembly in its build cache** with one whose assembly identity is your scratch name. Unity
then compiles `Assembly-CSharp-Editor` against it, records a dependency on an assembly that does not
exist, and refuses to load the editor assembly — so the failure arrives later, somewhere else, as:

```
executeMethod class 'AndroidHostBuild' could not be found.
...
Assembly 'Library/ScriptAssemblies/Assembly-CSharp-Editor.dll' will not be loaded due to errors:
Unable to resolve reference 'AndroidPlayerCheck'.
```

Nothing in that message points at the compile check, nothing appears in `git status` (it is all under
`Library/`), and the project looks fine. **Recovery:** delete the dag's `Assembly-CSharp.ref.dll`,
`Assembly-CSharp.dll` and both `Assembly-CSharp-Editor` DLLs plus their `Library/ScriptAssemblies/`
copies, then recompile — Bee regenerates them. **Prevention:** strip every line matching
`^-(out|refout|doc|pdb):`, never just `-out:`, and point each one you need at the scratch directory.

```powershell
& "D:\Program Files\Unity\Hub\Editor\6000.0.72f1\Editor\Data\NetCoreRuntime\dotnet.exe" "D:\Program Files\Unity\Hub\Editor\6000.0.72f1\Editor\Data\DotNetSdkRoslyn\csc.dll" "@<your-copy>.rsp"
```

**Verified 2026-12-01:** exit 0, with only the four warnings the project already had. The resulting
assembly contains `UpdateSafeArea`, `CollectInsetTargets`, `UpdateBannerVisibility`, `BuildBanner`
and the notice string — so the gated code really was the code compiled, which is the part a green
exit code alone does not tell you.

A bonus worth knowing: this turns on **every** `UNITY_ANDROID` branch in the project at once, so it
is the cheapest way to check the lot after any Android-specific change.

⚠ It is a COMPILE check and nothing more. It is not a real build configuration (the desktop defines
are removed by hand, not by Unity), it links against desktop reference assemblies, and it proves
nothing about behaviour on a device — the checklist at the end of this file is still the only thing
that does.

## Building

### Manual Editor steps (must be done by hand, once)

1. **Install Android Build Support.** Unity Hub ▸ Installs ▸ 6000.0.72f1 ▸ ⚙ ▸ Add modules ▸
   **Android Build Support**, and tick both sub-items, **OpenJDK** and **Android SDK & NDK Tools**.
   ⚠ Without this the Editor cannot switch platform or build, and
   `Tools/Salem/Android/Build Android (debug APK)` will say so and change nothing.
2. **Switch the active platform.** File ▸ Build Profiles (or Build Settings) ▸ **Android** ▸ Switch
   Platform. The first switch re-imports every texture and takes a while.
3. **Enable USB debugging on the device.** Settings ▸ About phone ▸ tap *Build number* seven times ▸
   back ▸ System ▸ Developer options ▸ **USB debugging**. Accept the RSA prompt when the cable goes in.

### Then, from the Editor menu

```
Tools ▸ Salem ▸ Android ▸ Configure Android Settings
Tools ▸ Salem ▸ Android ▸ Build Android (debug APK)
```

`Configure Android Settings` is applied **through the `PlayerSettings` API, not by editing
`ProjectSettings.asset`** — Unity holds that file in memory and rewrites it on exit, so a hand edit
under a running Editor is silently reverted (the same trap as `scripts/set-version.mjs`). The build
command calls the configure command first, so the two cannot drift.

What it sets (`Assets/Project/Scripts/Editor/AndroidHostBuild.cs`):

| Setting | Value | Note |
|---|---|---|
| Application id | `com.ughsmashgames.salem1692` | Android only; Standalone keeps its own. |
| Scripting backend | IL2CPP | Required for 64-bit. |
| Architecture | ARM64 only | 64-bit has been required on Play since 2019; ARMv7 only doubles build time. |
| Orientation | Landscape left + right | The board is a landscape layout. ⚠ These flags are **not** per-platform. |
| Internet permission | Forced on | The host is useless without the relay. |
| Target SDK | 36 | See below. |

Left alone on purpose: `minSdkVersion`, keystore settings (never in version control), and the bundle
version code, which belongs to the release process.

The output is `Builds/Android/Salem1692-debug.apk`, a **Development build** — which is what defines
`DEVELOPMENT_BUILD` and so makes the deliberate socket drop (F9) available for reconnection testing.
`Builds/Android/`, `*.keystore`, `*.jks` and `keystore.properties` are all git-ignored.

Install it with:

```powershell
adb install -r "Builds\Android\Salem1692-debug.apk"
```

### First successful build — 2026-12-02

| | |
|---|---|
| APK | `Builds/Android/Salem1692-debug.apk`, **90.9 MB** |
| Build time | **26 min** (first Android build: full texture re-import + IL2CPP from cold) |
| Application id | `com.ughsmashgames.salem1692` |
| Backend / ABI | IL2CPP, **arm64-v8a only** — verified as the one `lib/` ABI in the APK |
| SDK | target **36**, min **23** |
| Contents verified | `AndroidManifest.xml`, `classes.dex`, `libil2cpp.so`, `libunity.so`, 85 `assets/bin/Data` entries, 477 entries total |

🔴 **The first attempt failed, and the cause was not Android.** Eight clang errors, all of them
`D:/GitHub/Salem-1692/version(1,1): error: expected unqualified-id` — the repo's version file was
named plain `VERSION`, Unity puts the project root on the C++ include path, and the NDK's libc++
headers `#include <version>`. See [versioning.md](versioning.md) → *The `.txt` is load-bearing*. It
could only ever have surfaced here, because Android forces IL2CPP and the desktop player does not.

⚠ `Builds/Android/` also gets a `Salem 1692_BurstDebugInformation_DoNotShip/` folder. It is
git-ignored along with the rest of `Builds/Android/`, and the name means what it says.

### Target API 36

Google Play requires **API 36 (Android 16)** for new apps and updates from **31 August 2026**. The
value is set by an int cast rather than a named `AndroidSdkVersions` member, so the file still
compiles on an Editor that shipped before that level existed; the level must still be *installed* in
the Android SDK for a build to succeed, and `ConfigureAndroid` logs a warning naming the problem if
the setting did not take.

⚠ **Only binding if you ship through Play.** A sideloaded APK or an itch.io download has no
target-API requirement at all, which for a local-group party game is a legitimate route — and the
one this debug APK is for.

✅ **Confirmed 2026-12-02.** 6000.0.72f1 ships API 36 — installing the Android module brought down
`android-sdk-platforms-34/35/36`, `android-sdk-build-tools-36.0.0`, `android-ndk-r27c`,
`cmake-3.22.1` and OpenJDK 17.0.9, and a real build reported `target SDK 36 (requested 36)`. No
newer Editor is needed.

---

## Relay and client URLs

The host reads them with this precedence (`DeploymentConfig`): **command-line argument → on-device
config file → environment variable → Inspector value**. The scene already carries the production
values, so a normal Android build needs no configuration at all.

🔴 **On Android the config file is the ONLY tier that works.** There is no command line to pass
`-server` on and no shell to export `SALEM_SERVER_URL` in, so the other two overrides are
unreachable. Without the file, pointing a phone at a LAN relay would mean editing the Inspector value
and rebuilding — a 25-minute IL2CPP build to change one string, and a scene edit that could be
committed by accident and ship a dev URL to players.

⛔ **Development builds only, and that is a security boundary.** The relay carries every player's
`private_state` — their tryal cards and role — so a file that redirects the host to an arbitrary
relay is a way to read the whole table's secrets. In a release APK the reader is compiled out, so the
file is inert whoever writes it. The host also logs a warning naming the file and the settings it
took, because a host quietly pointed somewhere unexpected is much harder to diagnose than one that
says where it is going.

### Pointing a device at your own machine

Write `salem-config.txt` — `KEY=value` lines, the same keys as the environment variables, `#` for
comments:

```
SALEM_SERVER_URL=ws://192.168.1.155:3000
SALEM_CLIENT_URL=http://192.168.1.155:5173
```

Push it into the app's own files directory (no root needed):

```powershell
adb push salem-config.txt /sdcard/Android/data/com.ughsmashgames.salem1692/files/salem-config.txt
```

Then start the two local processes, both reachable from the phone:

```powershell
cd D:\GitHub\Salem-1692\server; $env:CORS_ORIGIN='http://192.168.1.155:5173'; & "D:\Program Files\nodejs\node.exe" src/index.js
```

```powershell
cd D:\GitHub\Salem-1692\webclient; & "D:\Program Files\nodejs\node.exe" .\node_modules\vite\bin\vite.js --host
```

⚠ **`localhost` on a phone is the phone.** Both URLs must be the PC's LAN address, the PC and phone
must be on the same wifi, and Windows Firewall has to allow inbound 3000 and 5173 — a silent
firewall block looks exactly like the relay being down.

✅ **The deployed relay HAS host reservation, as of 2026-12-20** (relay 1.2.0 on Fly). Verified
against production: `create_room` returns a 32-character `hostToken`, and a `rejoin_host` from a
brand-new socket reclaims the SAME room code. Reconnection can now be tested against production as
well as a local relay, and the host should no longer log *"relay sent no host token — a drop will
END this game"*.

⚠ If that line DOES appear against production, the relay has been rolled back — it is not a client
bug and cannot be fixed from the client side.

---

## Device test checklist

Nothing below is covered by the automated suites, and the first two are the whole reason the Android
host needed work at all.

- [x] 🔴 **Background the app mid-game** (home gesture), wait ~10s, return. Phones show *"Waiting for
      the host"* and then clear; **the room code is unchanged**; the board and the turn are intact.
      A *new* code means the host created a second room — the exact bug host reconnection exists to
      fix, and it looks like success from the host screen.
      **PASSED on device 2026-12-02** (13s away, mid-conspiracy). Room `QSKL` reclaimed, not recreated.
- [x] 🔴 **Lock the screen mid-game**, wait ~10s, unlock. Same expectations. This is the
      `OnApplicationPause` path, and it cannot be exercised on Windows at all.
      **PASSED on device 2026-12-02** (13s locked). Same room, same board, play continued.

#### What the device log showed, 2026-12-02

The phones clearing on their own is the visible half; the log is the half that proves it was the SAME
room rather than a convincing replacement.

```
20:00:47  Room created: QSKL          ← the ONLY create_room in the whole session
20:05:26  pauseUnity → 20:05:31 onResume      (5s away: no reconnect at all)
20:05:59  pauseUnity → 20:06:12 onResume      (13s away)
20:06:12  app resumed with a dead socket — reconnecting now.
20:06:12  app focused while a connect is already in flight — leaving it alone.
20:06:12  Reclaiming room QSKL on the new socket.
20:06:12  Room QSKL reclaimed — 2 seat(s) in the roster.
20:06:12  Re-sending action_request to p0 after reconnect.
20:06:28  pauseUnity → 20:06:41 onResume      (13s away, screen LOCKED)
20:06:41  Ignoring disconnect (Abnormal) from a socket already replaced.
20:06:41  Reclaiming room QSKL on the new socket.
20:06:41  Re-sending action_request to p0 after reconnect.
20:06:50  Tryal pick submit from p0 → Conspiracy resolved. Resuming Day phase.
```

Three things worth reading off that beyond the headline:

- **One `Room created` for the entire session**, across two drops. That single line is the test. Both
  reclaims name `QSKL`, and no `room_closed`, `host_rejoin_failed` or *"relay sent no host token"*
  appears anywhere in the buffer.
- ⚠ **A 5-second backgrounding did not drop the socket at all** — pause at 20:05:26, resume at
  20:05:31, and `ResumeConnection` found a live socket and did nothing. So the reconnect path is for
  *longer* interruptions; brief ones never reach it. Worth knowing before concluding from a short test
  that reconnection "works", because it may simply not have run.
- ✅ **`ResendPendingPrompt` ran on a real device**, twice. `action_request` to `p0` was re-issued
  after both drops, during a conspiracy, and that player's `tryal_pick_submit` landed afterwards and
  resolved the phase — so the host dropped twice while holding an open prompt and the game carried on.
  (The host-side prompt replay was already verified on desktop on 2026-12-01; what is new is that it
  holds through an `OnApplicationPause` freeze. The still-unverified case is the mirror image — a
  PHONE dropping while IT holds an open prompt — which this test does not touch.)
- [ ] Background the app for **over 120 seconds**. Expect the room reaped: phones return to the join
      screen, and the host is honest about the game being over rather than appearing to resume.
- [ ] **Leave it idle for 15 minutes on the lobby.** The screen must not switch off.
- [ ] **Rotate the device** 180°. The board re-insets and does not accumulate a growing margin (the
      inset is re-applied absolutely from the authored offsets, so a repeat rotation is a no-op).
- [ ] On a notched device, check **nothing important sits under the notch or the gesture bar** — the
      room code, the join URL, the seat ring, the event log.
- [ ] **Tap every control**: the splash dismisses, the title buttons and instructions Back respond,
      the lobby's Start / ± / pace buttons respond.
- [ ] Press the **back** gesture in-game: the system menu opens (Escape) and the app does not quit.
- [ ] The **lobby notice** is visible on the lobby and gone once the game starts.
- [ ] A **phone joins** using the URL and code shown on the Android host screen.
- [ ] A **mirror** (a TV browser, a second tablet) joins at `/display` and shows the same board — the
      case this is built for, since the host device is in someone's hand rather than on a table.
- [ ] Play a full short game through to `game_over`.
- [ ] **No red errors in `adb logcat -s Unity:V` during a game with AI seats.** The dead
      `AIPlayer.GameManager` field was removed on `dev` (`b974d92`) after it logged
      *"[AI Player] Missing GameManager reference for RNG"* once per AI seat — four times in one
      session, and the only error text in the whole buffer. Verified gone from the compiled assembly,
      but the APK on the device predates the fix, so confirm on the next build. Worth checking the
      buffer is genuinely EMPTY of errors rather than just missing that one line: the reason this
      mattered is that constant noise would bury a real error.

## The host's own seat (Step 4)

The host device is somebody's **only** device, so the person running the game has to be able to play
on it. Built as an in-app **WebView panel** that loads the ordinary web player client at
`/join?code=ABCD`, toggled by a `MY SEAT` button on the board.

### Why the web client and not a Unity player UI

The player surface is the whole `IPlayerInput` contract — seven prompts: `RunTurn`,
`RequestTarget`, `RequestTryal`, `RequestSecretPhase`, `RequestDeckRearrange`, `RequestCardPick`,
`RequestConfirmation`. That surface already exists, is what every other player uses, and carries the
**masking invariant** (identical layout, controls and timing whatever your role) with 249 tests
behind it.

🔴 Rebuilding it in Unity would put a **fairness-critical UI in a second renderer that has no
play-mode test harness at all**. A masking regression there would be silent, and it would leak who
is acting — in a social deduction game. Reusing the web client means the project has exactly one
player UI and the host is just another phone pointed at it.

**No new package.** It uses `com.unity.modules.androidjni`, already in the manifest, rather than a
WebView asset.

**In-app, not the system browser.** Launching Chrome would background Unity, and a backgrounded host
**stops the game for everyone** until it returns — the whole subject of the host-reconnection work,
with the room reaped after 120s. An embedded view keeps Unity foregrounded and pumping its socket.

### Phase-7 locked decision 0 does not forbid this

The headline *"zero interactive controls on the in-game host screen"* sounds like it does, so the
rule's own stated rationale is what matters: it exists *"to stop unauthorized inputs that affect
play"* — the old `DrawPileUI` button let **anyone standing at the host machine force the current
player's draw**. This is the opposite: a private surface for the host's own seat, on the host's own
handheld, which can only submit that one player's legitimate actions through the ordinary player
socket. The precedent is already argued in that document for the lobby's host-operator controls,
which are *"structurally incapable of appearing during play"*. Both properties hold here — the
button appears only once a room exists, and every control belongs to one seat. It is also **Android
only**, so the PC host screen is unchanged.

### Three things that are not obvious

- **The top strip is not decoration.** A native WebView is added on top of Unity's view and draws
  over **everything Unity renders**, so a Unity close button underneath it would be invisible and
  untappable. The WebView is therefore given the screen *minus* a 96-unit strip, and that strip is
  the only place a Unity-drawn control can be both seen and tapped while the panel is open.
- **`setDomStorageEnabled(true)` is load-bearing.** The player client keeps its **seat token** in
  `localStorage`, which is DOM storage. Without it the host's seat could not survive a page reload —
  the exact failure the seat token exists to prevent.
- **Closing HIDES the view, it does not destroy it.** The page keeps its socket, its seat and any
  open prompt, so the host can glance at the board mid-decision and come back. A destroyed view would
  have to re-join.

### Cleartext HTTP: dev builds only

A LAN dev client is plain `http://<lan-ip>:5173`, and Android blocks cleartext by default.

⚠ **It looks as though Android does not care, and that is misleading.** The host already reaches
`ws://<lan-ip>:3000` with no manifest change — because Unity's NativeWebSocket opens a **raw TCP
socket**, which Android's network-security policy never inspects. The policy covers Android's own
HTTP stacks, WebView included. So the relay connection is invisible to it while the seat panel is
squarely inside it, failing with a bare `ERR_CLEARTEXT_NOT_PERMITTED`.

`AndroidCleartextForDevBuilds` adds `usesCleartextTraffic="true"` to the **generated** manifest, and
**only when `EditorUserBuildSettings.development` is set**. That gate is a security boundary: a
shipped host must refuse plain http, because the relay carries every player's `private_state` —
their tryal cards and their role. Same posture as `DeploymentConfig`'s on-device override file.

It patches Unity's generated manifest rather than checking in an `Assets/Plugins/Android/
AndroidManifest.xml`, which would override the whole manifest and then silently rot whenever Unity
changed what it generates.

### Verifying it compiles

`#if UNITY_ANDROID && !UNITY_EDITOR` bodies are invisible to **every** Editor compile, batchmode
included, so "0 errors" proves nothing about them. Re-run Unity's own `.rsp` through Roslyn with the
`UNITY_EDITOR*` defines stripped (see *Compile-checking the Android code* above), then confirm the
symbols landed:

| symbol / literal | player cfg | editor cfg |
|---|---|---|
| `AndroidWebView`, `AndroidHostSeatPanel` | yes | yes |
| `CreateView`, `RunOnUiThread` | **yes** | no |
| `setDomStorageEnabled`, `addContentView`, `android.webkit.WebView` | **yes** | no |

The second and third rows are the point: present in a player build, absent from the Editor's. A
compile that showed them in neither would be the false pass this check exists to catch.

### Device-verified 2026-12-02

Ran on hardware, first attempt, and every part a compiler could not judge worked:

```
[AndroidCleartext] DEVELOPMENT build — cleartext HTTP ENABLED
[AndroidHostSeatPanel] Seat panel opened at http://192.168.1.155:5173/join?code=AMXE
[AndroidWebView] Panel created at ... (2340x963, 117px reserved at top)
WebView{... 0,117-2340,1080}            ← Android's own layout, matching the reservation exactly
[AndroidHostSeatPanel] Seat panel closed — board visible again.
```

- **The WebView renders** — no black-until-focused, which was the most likely failure.
- **The reserved strip lines up.** The Unity bar is drawn in the top 117px and Android placed the
  view at `y=117`, so the two agree on the same device. Still unproven on a device whose
  `Canvas.scaleFactor` differs.
- **Cleartext passes** — no `ERR_CLEARTEXT_NOT_PERMITTED`. Only benign `chromium` tile-memory
  warnings.
- **The code arrives prefilled and the name field is empty**, so the join is still deliberate.
- **Zero error-level Unity lines for the whole session**, including a 4-AI game that dealt, ran turns
  and reached `AITurnSequencer` — which is also what confirms the dead `AIPlayer.GameManager` field
  is gone (that error used to fire once per AI seat, at `Instantiate`).

✅ **Played through, owner-confirmed the same day.** The host joined its own table from the panel
and played the game — so the panel carries real play, not just the join screen. The soft keyboard
over the Unity view is covered by implication rather than by direct report: the Join button stays
disabled until a display name is entered, so joining at all means text was typed into the WebView. That was the last open question
about the approach: the reused web client behaves as a normal seat when the seat happens to be
inside the host app.

### Two cosmetic defects found while testing

Neither affects play; both are recorded rather than fixed, because they belong to the host-screen
layout rather than to this feature.

1. **An unpainted band down the left edge**, roughly 85px, showing the camera's clear colour. It is
   the display-cutout region that `AndroidHostRuntime`'s safe-area pass insets the UI away from —
   nothing paints the space left behind. Visible on the title screen, the lobby and behind the seat
   bar. The fix is a full-bleed background behind the inset canvas, not a change to the inset.
2. **`MY SEAT` overlaps the keep-open warning.** The warning is a full-width bottom strip and the
   button is bottom-right, so they share that corner during the lobby. Moving the button above the
   strip while the lobby is showing would settle it.

### Earlier limitation, now addressed

**The host could not play from inside the app.** The intended setup — one person's phone hosts and that
same person plays — needs a player surface in Unity for roughly ten prompt types, and it collides
head-on with Phase-7 locked decision 0 (*no interactive controls on the in-game host screen*), so it
has to be a separate surface rather than additions to the board. Until it exists, the host player
joins on a second device, or the group plays with the host as a pure board.

The workable interim setup, and a good one: **host on the phone, cast or point a TV browser at
`/display`**. The phone is then the game server and the TV is the board.
