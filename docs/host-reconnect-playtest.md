# Host reconnection — live test script

One session that proves the host can lose its socket mid-game and come back into the same room with
the game intact. Everything else about this feature is covered by tests (server 126, webclient 242)
and a clean batchmode compile; **this is the part only live play can close.**

⚠ **Test against the LOCAL relay.** The deployed Fly relay does not have the reservation code yet, so
against production the host still gets its room destroyed on every drop — which would look exactly
like the feature not working.

---

## Setup

Three processes. Node is not on the interactive PATH on this machine (a dangling nvm symlink), so it
is called by full path.

```powershell
cd D:\GitHub\Salem-1692\server; & "D:\Program Files\nodejs\node.exe" --watch src/index.js
```

```powershell
cd D:\GitHub\Salem-1692\webclient; & "D:\Program Files\nodejs\node.exe" .\node_modules\vite\bin\vite.js --host
```

The host must be pointed at the local relay. In the **Editor**, set the overrides in the shell that
launches Unity — the Editor inherits them, and nothing in the scene is touched:

```powershell
$env:SALEM_SERVER_URL = 'ws://localhost:3000'
```

```powershell
$env:SALEM_CLIENT_URL = 'http://192.168.1.155:5173'
```

In a **standalone build**, pass them as arguments instead (the documented path):

```powershell
& "D:\test builds\Salem 1692.exe" -server ws://localhost:3000 -clienturl http://192.168.1.155:5173
```

**Phones:** browser tabs at `http://localhost:5173/join` are enough for this test, and keep CORS
simple. For real phones on wifi use `http://192.168.1.155:5173/join` and start the relay with
`CORS_ORIGIN` set to that origin, or the handshake may be refused.

## Dropping the host's socket

There is no natural way to stage this with the relay, the host and the phones all on one machine:
loopback traffic ignores the network adapter, and restarting the relay *destroys* the room instead
of reserving it — the opposite of the case under test.

So the host carries a deliberate drop, guarded by `#if UNITY_EDITOR || DEVELOPMENT_BUILD` and
therefore absent from a release build:

- **Editor:** in Play mode, right-click the `NetworkManager` component header → **DEBUG — Drop the
  host socket**.
- **Development Build:** press **F9**.

It tears the socket down and goes through the ordinary `HandleDisconnect`, so the relay sees a normal
close and the host takes the same backoff → `AttemptReconnect` → `AfterSocketConnected` →
`rejoin_host` path it would take on bad wifi.

---

## The test

Two phones is enough. AI-fill the rest from the lobby.

### 1. Baseline — a drop in the LOBBY
1. Start the host; note the room code.
2. Join two phones.
3. Drop the host socket.
4. **Expect:** both phones show **"Waiting for the host"**; the roster stays on the host screen.
5. Within a second or two the host reclaims the room.
6. **Expect:** the banner clears, **the room code is UNCHANGED**, and both phones are still seated.

🔴 **The room code is the single most diagnostic thing on this list.** A *new* code means the host
created a second room instead of reclaiming the first — the exact bug this feature exists to fix, and
it will look superficially like success because the host screen is happy and the phones say nothing.

### 2. The real case — a drop MID-GAME
1. Start the game and play until at least one tryal is revealed and hands are non-trivial.
2. Drop the host socket.
3. **Expect:** phones show the banner; each phone still shows **its own** tryals and hand (they are
   local state, not re-fetched).
4. Let it reconnect.
5. **Expect:** the banner clears, the board on the host screen is unchanged, and the turn is still
   with the same player.
6. Play one more turn and confirm a card play from a phone actually reaches the host.

### 3. The one that previously stalled the game — a drop while a PROMPT is open
1. Get a phone onto a prompt it must answer (a target choice, or the confess window).
2. **Before answering**, drop the host socket.
3. Answer on the phone *during* the gap.
4. **Expect:** that answer is LOST — the relay has nowhere to forward it — and on reconnect the host
   **re-issues the prompt**, so the phone is asked again.
5. Answer again.
6. **Expect:** the game proceeds. ⚠ If instead it sits until the phase times out, prompt replay after
   a host rejoin is broken.

### 4. A phone that drops while the HOST is away
1. Drop the host socket.
2. During the gap, reload one phone.
3. **Expect:** the phone comes back into **its own seat** (its stored token still works — the relay
   kept the seat) and shows the waiting banner.
4. Let the host return.
5. **Expect:** that phone's board and private state are restored. The roster on `host_rejoined` is
   what makes this work: the `player_rejoined` that fired during the gap went to a socket that no
   longer existed, so without the roster the host would never re-send to it.

### 5. The grace window expiring
1. Drop the host socket and **stop the host process** (quit Unity Play mode).
2. Wait out `HOST_GRACE_MS` — **120 seconds**.
3. **Expect:** phones switch from the waiting banner to the join screen; the relay logs the reap.
4. **Expect:** the room code is now free; a new host gets a fresh code.

### 6. Security — the code is not the key
1. Start a host and note the room code.
2. Drop its socket.
3. From a terminal, claim the room with the CODE as the token:
   ```powershell
   cd D:\GitHub\Salem-1692\server; & "D:\Program Files\nodejs\node.exe" -e "const io=require('socket.io-client');const s=io('http://localhost:3000',{transports:['websocket']});s.on('connect',()=>s.emit('rejoin_host',{code:process.argv[1],token:process.argv[1]}));s.on('error_msg',d=>{console.log('REFUSED:',d.code);process.exit(0)});s.on('host_rejoined',()=>{console.log('SEIZED — THIS IS A BUG');process.exit(1)});" ABCD
   ```
   (replace `ABCD` with the real code)
4. **Expect:** `REFUSED: host_rejoin_failed`.
5. **Expect:** the real host still reclaims the room afterwards — a failed attempt must not disturb it.

---

## What a pass means, and what it does not

A pass closes the **mechanism**: reserve, reclaim, roster reconcile, prompt replay, reap.

It does **not** cover the case the feature was actually built for — an **Android** host backgrounded
by a notification or a screen lock, where the OS freezes Unity's game loop rather than merely killing
a socket. `OnApplicationPause` is the path that handles that, and it cannot be exercised on Windows.
That stays open until there is an Android build.

---

## Result — 2026-12-01: PASSED

All six cases passed against a local relay, a Unity Editor host and browser phones. **The room code
stayed the same across every reclaim.**

Also run: a 12-assertion smoke test against the live relay process over real sockets (host token
shape, no leak to a player, code-as-token refused, seat-token-as-host-token refused, same room code,
roster correctness, no seat token in the roster, and a player action reaching the reclaimed host).

Still open, and deliberately out of reach here: an **Android** host frozen by the OS. That is the
`OnApplicationPause` path and the reason the feature exists; it cannot be exercised on Windows.
Re-run case 2 and case 3 on a device once there is an Android build.
