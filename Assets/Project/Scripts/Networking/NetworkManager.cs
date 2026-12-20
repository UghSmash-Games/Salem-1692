using System;
using System.Collections.Generic;
using UnityEngine;

namespace Salem.Networking
{
    /// <summary>
    /// Singleton MonoBehaviour that bridges the SocketIOClient to game systems.
    /// Game systems subscribe to C# events; NetworkManager handles serialization,
    /// connection lifecycle, and reconnection.
    ///
    /// This is a relay bridge ΓÇö it does NOT drive GamePhaseManager or GameTurnManager.
    /// Game systems subscribe to events and decide what to do.
    /// </summary>
    public class NetworkManager : MonoBehaviour
    {
        // ΓöÇΓöÇΓöÇ Singleton ΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇ

        public static NetworkManager Instance { get; private set; }

        // ΓöÇΓöÇΓöÇ Inspector Fields ΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇ

        [Header("Server")]
        [SerializeField, Tooltip("Fallback server URL. A -server argument or SALEM_SERVER_URL " +
                                 "environment variable overrides this, so a BUILT host can be " +
                                 "pointed at a different relay without rebuilding.")]
        private string serverUrl = "ws://localhost:3000";
        [SerializeField] private int maxReconnectAttempts = 5;
        [SerializeField] private float baseReconnectDelay = 1.0f;

        // ΓöÇΓöÇΓöÇ Public State ΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇ

        /// <summary>
        /// The relay URL actually used. The Inspector field is only the FALLBACK — see
        /// <see cref="DeploymentConfig"/> for why, and for the argument/environment precedence it
        /// shares with the web-client URL.
        /// </summary>
        private string ResolveServerUrl() => DeploymentConfig.ServerUrlOverride() ?? serverUrl;

        /// <summary>
        /// Resolve the URL and warn about the one misconfiguration that fails confusingly: a plaintext
        /// ws:// pointed at a remote host. Deployed relays terminate TLS (Fly's force_https), so ws://
        /// is refused or redirected and the error surfaces as a bare connection failure with nothing
        /// naming the scheme as the cause. Local development over ws:// is normal and not warned about.
        /// </summary>
        private string ServerUrlForConnect()
        {
            var url = ResolveServerUrl();

            bool isLocal = url.Contains("localhost") || url.Contains("127.0.0.1") ||
                           url.Contains("192.168.") || url.Contains("10.0.");
            if (url.StartsWith("ws://") && !isLocal)
            {
                Debug.LogWarning($"[NetworkManager] {url} is plaintext ws:// but not local. A deployed " +
                                 "relay serves TLS — use wss:// or the connection will simply fail.");
            }

            return url;
        }

        public bool IsConnected => socketClient != null && socketClient.IsConnected;
        public string RoomCode { get; private set; }

        /// <summary>
        /// 🔴 The host seat secret. Held in MEMORY ONLY and never exposed: no property, no log line,
        /// no payload. See <see cref="RoomCreatedMsg.hostToken"/> for why the public room code
        /// cannot serve this purpose.
        ///
        /// Not persisted, deliberately. Unity holds the whole game — tryals, hands, turn order,
        /// phase — in memory, so a relaunched app has no board to resume with; a token that
        /// outlived the process could only reconnect into a room it no longer understands.
        /// </summary>
        private string hostToken;

        /// <summary>
        /// True when this build holds a room it could reclaim after a socket drop. The lobby shows
        /// the room code from <see cref="RoomCode"/>, which is public; this says nothing about the
        /// token beyond whether one exists.
        /// </summary>
        public bool CanRejoinAsHost =>
            !string.IsNullOrEmpty(RoomCode) && !string.IsNullOrEmpty(hostToken);

        // ΓöÇΓöÇΓöÇ Inbound Events (game systems subscribe to these) ΓöÇΓöÇΓöÇΓöÇ

        public event Action<string> OnRoomCreated;                    // room code
        public event Action<string, string> OnPlayerJoined;           // playerId, displayName
        public event Action<string> OnPlayerLeft;                     // playerId
        public event Action<string, string> OnPlayerRejoined;         // playerId, displayName
        public event Action<PlayerActionMsg> OnPlayerAction;
        public event Action<SecretPhaseSubmitMsg> OnSecretPhaseSubmit;
        public event Action<ConfessMsg> OnConfess;
        public event Action<DeckRearrangeSubmitMsg> OnDeckRearrangeSubmit;
        public event Action<CardPickSubmitMsg> OnCardPickSubmit;
        public event Action<ConfirmSubmitMsg> OnConfirmSubmit;
        public event Action<TargetSubmitMsg> OnTargetSubmit;
        public event Action<TryalPickSubmitMsg> OnTryalPickSubmit;
        public event Action<PhaseResolveMsg> OnPhaseResolveEcho;
        public event Action OnRoomClosed;

        /// <summary>
        /// A mirror screen just connected. The host answers with a full re-broadcast so the mirror
        /// syncs to the CURRENT state instead of waiting for the next incidental event.
        ///
        /// Necessary because broadcasts are event-driven (turn / phase / elimination / card played /
        /// tryal revealed) with no periodic tick — so a mirror that connects during the LOBBY, or
        /// during any quiet stretch, receives nothing at all and renders an empty board. Keeping the
        /// re-broadcast on the HOST rather than caching state server-side preserves the server as a
        /// pure relay: it never stores or originates game state.
        /// </summary>
        public event Action OnMirrorJoined;
        public event Action OnConnectedToServer;
        public event Action OnDisconnectedFromServer;

        /// <summary>
        /// The room came back on a new socket after a host drop, with the relay's current roster.
        ///
        /// ⚠ This fires INSTEAD of <see cref="OnConnectedToServer"/>, which is what asks for a
        /// brand-new room. Firing both would have the host create a second room with a second code
        /// while every phone still holds the first — the exact bug that made a reconnect useless
        /// before the room was reservable.
        /// </summary>
        public event Action<HostRejoinedMsg> OnHostRejoined;

        // ΓöÇΓöÇΓöÇ Private State ΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇ

        private SocketIOClient socketClient;
        private int reconnectAttempts;
        private float reconnectTimer;
        private bool reconnecting;

        /// <summary>
        /// A connect is in flight: the socket is neither usable yet nor dead.
        ///
        /// 🔴 Without this there is no such state — every "is it up?" check reads a connecting
        /// socket as a DEAD one, so anything that reacts to a dead socket fires again on top of a
        /// connect that was already on its way. At launch that is three overlapping connects (the
        /// coordinator's, plus the resume kicks from pause and focus), each one tearing down the
        /// last.
        /// </summary>
        private bool connecting;

        /// <summary>
        /// Wall-clock deadline for the connect in flight.
        ///
        /// ⚠ Needed BECAUSE of <see cref="connecting"/>: now that a pending connect suppresses the
        /// resume and reconnect paths, a <c>Connect</c> that neither completes nor throws would
        /// park this host offline permanently and silently. The deadline turns that into an
        /// ordinary failed attempt.
        /// </summary>
        private float connectDeadline;

        /// <summary>
        /// Something has asked for a connection and has not asked to stop.
        ///
        /// 🔴 Distinct from "do we have a socket" on purpose: <see cref="DisconnectImmediate"/>
        /// nulls the client, so a dropped host and a host that has never connected look identical.
        /// The resume path has to tell them apart — reconnecting the first is the whole point;
        /// "reconnecting" the second starts a connection before anything asked for one, which is
        /// exactly what the focus event does on the first frame of a Windows build.
        /// </summary>
        private bool wantConnection;

        /// <summary>How long a connect may take before it counts as failed.</summary>
        private const float ConnectTimeoutSeconds = 10f;

        // ΓöÇΓöÇΓöÇ Unity Lifecycle ΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇ

        private void Awake()
        {
            if (Instance != null && Instance != this)
            {
                Destroy(gameObject);
                return;
            }

            Instance = this;
            DontDestroyOnLoad(gameObject);

            // Keep Update() (and thus the socket message pump) running when the
            // Editor/standalone window loses focus, so Engine.io pings are answered
            // and the server doesn't idle-close the connection.
            Application.runInBackground = true;
        }

        private void Update()
        {
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            // Before the null guard: the whole point is to be usable while the socket is down.
            DebugCheckDropKey();
#endif

            // ⚠ The reconnect timer runs OUTSIDE the null-client guard below, deliberately. It used
            // to sit inside it, which meant any path that left `socketClient` null while a
            // reconnect was pending stalled reconnection FOREVER — the timer simply never ticked
            // again, and nothing said so. The live path happened not to hit it (a dead socket still
            // leaves the SocketIOClient object in place), so it was a trap rather than a bug: the
            // reconnect machinery depended on a detail of who nulls what, several call sites away.
            if (reconnecting)
            {
                reconnectTimer -= Time.unscaledDeltaTime;
                if (reconnectTimer <= 0f)
                {
                    AttemptReconnect();
                    return;   // AttemptReconnect replaces socketClient; let the next frame use it
                }
            }

            // A connect that never finishes and never throws. See `connectDeadline`.
            if (connecting && Time.unscaledTime > connectDeadline)
            {
                Debug.LogWarning($"[NetworkManager] Connect did not complete within " +
                                 $"{ConnectTimeoutSeconds:F0}s — treating it as a failure.");
                DisconnectImmediate();
                connecting = false;
                HandleDisconnect("connect_timeout");
                return;
            }

            if (socketClient == null) return;

            // Dispatch queued WebSocket messages on the main thread
#if !UNITY_WEBGL || UNITY_EDITOR
            socketClient.DispatchMessageQueue();
#endif

            // Check for ping timeout ΓåÆ trigger reconnect
            if (socketClient.IsConnected &&
                socketClient.TimeSinceLastPing > socketClient.PingTimeoutThreshold)
            {
                Debug.LogWarning("[NetworkManager] Ping timeout ΓÇö connection may be stale. Reconnecting...");
                HandleDisconnect("ping_timeout");
            }
        }

        private void OnDestroy()
        {
            if (Instance == this)
            {
                Instance = null;
            }

            // Stop wanting one, or a focus event arriving during teardown would open a socket on
            // the way out.
            wantConnection = false;
            DisconnectImmediate();
        }

        private void OnApplicationQuit()
        {
            wantConnection = false;
            DisconnectImmediate();
        }

        /// <summary>
        /// Came back from being backgrounded — re-establish the socket AT ONCE, and from a clean
        /// slate.
        ///
        /// 🔴 Why resetting the counter matters. The backoff doubles each try and gives up after
        /// <c>maxReconnectAttempts</c>; a host backgrounded for a minute burns several attempts
        /// against a network that was never going to answer while the app was frozen, so it can
        /// return with its budget spent and never reconnect at all. Those failures say nothing
        /// about the network NOW, so they should not count against it.
        ///
        /// Not behind <c>#if UNITY_ANDROID</c> on purpose. Android is where it bites hardest —
        /// Unity always pauses a backgrounded app there, whatever <c>runInBackground</c> says — but
        /// a Windows host that sleeps or hibernates comes back to exactly the same dead socket, and
        /// a platform fork in the reconnect path would mean the PC build ran code no Android test
        /// ever covered, and vice versa.
        /// </summary>
        private void OnApplicationPause(bool paused)
        {
            if (paused) return;
            ResumeConnection("app resumed");
        }

        private void OnApplicationFocus(bool focused)
        {
            if (!focused) return;
            ResumeConnection("app focused");
        }

#if UNITY_EDITOR || DEVELOPMENT_BUILD
        /// <summary>
        /// ⚠ TEMP — DEBUG SCAFFOLDING. Kill the host's socket on purpose, to exercise the
        /// reserve → reclaim path without waiting for a real network fault.
        ///
        /// It exists because the failure is genuinely hard to stage otherwise: with the relay, the
        /// host and the phones all on one machine everything talks over loopback, so disabling the
        /// network adapter changes nothing, and restarting the relay destroys the room instead of
        /// reserving it — the opposite of the case under test.
        ///
        /// Faithful to a real drop rather than a shortcut: it tears the socket down and goes through
        /// the ordinary <see cref="HandleDisconnect"/>, so the relay sees a normal socket close and
        /// this build takes the same backoff → <see cref="AttemptReconnect"/> →
        /// <see cref="AfterSocketConnected"/> → <c>rejoin_host</c> path it would take at 3am on
        /// someone's bad wifi.
        ///
        /// Guarded so it cannot exist in a release build: a keystroke that kills the host's
        /// connection is the last thing a shipped game needs. In the Editor, right-click the
        /// NetworkManager component header in Play mode; in a Development Build, press F9.
        /// </summary>
        [ContextMenu("DEBUG — Drop the host socket")]
        public void DebugForceSocketDrop()
        {
            Debug.LogWarning("[NetworkManager] DEBUG: dropping the host socket on purpose.");
            DisconnectImmediate();
            HandleDisconnect("debug_forced_drop");
        }

        private void DebugCheckDropKey()
        {
            if (Input.GetKeyDown(KeyCode.F9)) DebugForceSocketDrop();
        }
#endif

        private void ResumeConnection(string why)
        {
            // Nothing has asked for a socket yet. 🔴 Windows delivers OnApplicationFocus(true) on
            // the FIRST FRAME of a build, before the coordinator has connected — without this the
            // app "resumes" a connection that was never started, racing the real one.
            if (!wantConnection) return;

            // 🔴 A CONNECT ALREADY UNDER WAY IS NOT A DEAD SOCKET — it reports IsConnected ==
            // false, so the check below cannot tell it from one that died. Android fires
            // OnApplicationPause(false) and OnApplicationFocus(true) in the SAME frame at launch,
            // a millisecond apart, on top of the app's own opening connect: three sockets for one
            // launch.
            //
            // The stale-socket guard keeps that harmless in the sense that only the newest socket
            // is ever listened to — but harmless is not free. A superseded socket whose handshake
            // HAD completed would have called create_room first, and the relay RESERVES an
            // abandoned room for 120 seconds, so a slow launch could leak a room, and its
            // four-letter code, on every start.
            if (connecting)
            {
                Debug.Log($"[NetworkManager] {why} while a connect is already in flight — leaving it alone.");
                return;
            }

            if (socketClient != null && socketClient.IsConnected) return;

            Debug.Log($"[NetworkManager] {why} with a dead socket — reconnecting now.");
            reconnectAttempts = 0;
            reconnecting = false;

            // Straight to the attempt rather than arming the timer: the wait has already happened,
            // in the form of however long the app was away.
            AttemptReconnect();
        }

        // ΓöÇΓöÇΓöÇ Public API ΓÇö Connection ΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇ

        /// <summary>
        /// Connect to the server. Call this before CreateRoom or any other server interaction.
        /// </summary>
        public void ConnectToServer()
        {
            wantConnection = true;

            if (connecting)
            {
                Debug.Log("[NetworkManager] Already connecting.");
                return;
            }

            if (socketClient != null && socketClient.IsConnected)
            {
                Debug.LogWarning("[NetworkManager] Already connected.");
                return;
            }

            OpenSocket();
        }

        /// <summary>
        /// Build a socket, wire it, and connect it. The ONE place a connection is opened, shared by
        /// the first connect and every reconnect — they used to be two near-identical copies, and
        /// the copies are what let the first connect and a reconnect behave differently.
        /// </summary>
        private async void OpenSocket()
        {
            connecting = true;
            connectDeadline = Time.unscaledTime + ConnectTimeoutSeconds;

            // Replace whatever came before. Safe now that a torn-down client's events are ignored.
            DisconnectImmediate();

            var client = new SocketIOClient();
            socketClient = client;
            RegisterHandlers();
            WireSocket(client);

            try
            {
                await client.Connect(ServerUrlForConnect());
            }
            catch (Exception e)
            {
                if (IsStale(client, "connect failure")) return;
                Debug.LogError($"[NetworkManager] Connection failed: {e.Message}");
                connecting = false;
                HandleDisconnect("connection_failed");
            }
        }

        /// <summary>
        /// Attach the connect/disconnect handling to one specific client.
        ///
        /// 🔴 THE INSTANCE CHECK IS THE WHOLE POINT, and its absence was a self-sustaining room-code
        /// loop. Opening a socket tears the previous one down, and that teardown raises
        /// <c>OnDisconnected</c> on the OLD client — which, handled blindly, reads as the network
        /// dropping and schedules yet another reconnect. The replacement connects fine, the orphaned
        /// close re-arms the loop, and because a reconnect with no host token asks for a NEW room,
        /// the code on the television changed roughly once a second, forever.
        ///
        /// Comparing the captured client against the live field means a socket we replaced ON
        /// PURPOSE can never be mistaken for one the network took away.
        /// </summary>
        private void WireSocket(SocketIOClient client)
        {
            client.OnConnected += () =>
            {
                if (IsStale(client, "connect")) return;
                connecting = false;
                Debug.Log("[NetworkManager] Connected to server.");
                AfterSocketConnected();
            };

            client.OnDisconnected += (reason) =>
            {
                if (IsStale(client, $"disconnect ({reason})")) return;
                connecting = false;
                Debug.Log($"[NetworkManager] Disconnected: {reason}");
                HandleDisconnect(reason);
            };
        }

        // ─── Pending prompt replay (reconnection) ─────────────────

        /// <summary>
        /// The last per-player prompt still awaiting an answer, kept so a phone that dropped can be
        /// handed it again when it returns.
        ///
        /// 🔴 WHY THIS IS NEEDED. Every per-player request is a one-shot emit to one socket. A phone
        /// that locks its screen mid-prompt comes back with an empty store and no idea it is holding
        /// the game up — and the game genuinely IS held up: the host waits on that answer until the
        /// phase times out. Re-sending is what turns a dropped connection into a pause instead of a
        /// lost turn.
        ///
        /// Entries are written by the Send*Request methods and cleared by NetworkInput when the
        /// matching wait ends, so a replay can only ever re-issue a prompt that is still open. A
        /// stale replay would be worse than none: the phone would show a prompt whose handler is
        /// already gone, and nothing it sent would be heard.
        /// </summary>
        private readonly Dictionary<string, PendingPrompt> pendingPrompts = new();

        private readonly struct PendingPrompt
        {
            public readonly string Event;
            public readonly string Json;
            public PendingPrompt(string evt, string json) { Event = evt; Json = json; }
        }

        private void RememberPrompt(string playerId, string evt, string json)
        {
            if (string.IsNullOrEmpty(playerId)) return;   // local/AI seats have no socket
            pendingPrompts[playerId] = new PendingPrompt(evt, json);
        }

        /// <summary>The prompt is answered (or expired) — stop offering to replay it.</summary>
        public void ClearPendingPrompt(string playerId)
        {
            if (string.IsNullOrEmpty(playerId)) return;
            pendingPrompts.Remove(playerId);
        }

        /// <summary>
        /// Re-send this player's open prompt, if any, to whatever socket now holds their seat.
        /// Addressed by playerId exactly like the original, so the relay routes it to the new socket
        /// with no idea a reconnection happened.
        /// </summary>
        public void ResendPendingPrompt(string playerId)
        {
            if (string.IsNullOrEmpty(playerId)) return;
            if (!pendingPrompts.TryGetValue(playerId, out var prompt)) return;
            if (!GuardConnected("ResendPendingPrompt")) return;

            Debug.Log($"[NetworkManager] Re-sending {prompt.Event} to {playerId} after reconnect.");
            _ = socketClient.Emit(prompt.Event, prompt.Json);
        }

        /// <summary>Drop every remembered prompt — a new game owes nobody an answer.</summary>
        public void ClearAllPendingPrompts() => pendingPrompts.Clear();

        // ΓöÇΓöÇΓöÇ Public API ΓÇö Outbound Messages ΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇ

        public void CreateRoom()
        {
            if (!GuardConnected("CreateRoom")) return;

            // The host declares the wire version the room will speak; the relay then refuses any
            // phone or mirror that disagrees. Sent as JSON rather than a bare emit so the field has
            // somewhere to live — see docs/protocol.md → Protocol version.
            _ = socketClient.Emit("create_room", JsonUtility.ToJson(new CreateRoomMsg
            {
                protocolVersion = Protocol.Version,
            }));
        }

        public void SendGameStateUpdate(GameStateUpdateMsg msg)
        {
            if (!GuardConnected("SendGameStateUpdate")) return;
            _ = socketClient.Emit("game_state_update", JsonUtility.ToJson(msg));
        }

        public void SendPrivateState(PrivateStateMsg msg)
        {
            if (!GuardConnected("SendPrivateState")) return;
            _ = socketClient.Emit("private_state", JsonUtility.ToJson(msg));
        }

        public void SendSecretPhasePrompt(SecretPhasePromptMsg msg)
        {
            if (!GuardConnected("SendSecretPhasePrompt")) return;

            // Remembered PER ENTRY, each as its own single-entry batch: a replay must carry only
            // the returning player's own prompt. Replaying the whole batch would hand one phone
            // every other player's `acting` flag — the masking model's one unforgivable leak.
            if (msg?.prompts != null)
            {
                foreach (var entry in msg.prompts)
                {
                    if (entry == null || string.IsNullOrEmpty(entry.playerId)) continue;
                    var single = new SecretPhasePromptMsg { prompts = new[] { entry } };
                    RememberPrompt(entry.playerId, "secret_phase_prompt", JsonUtility.ToJson(single));
                }
            }

            _ = socketClient.Emit("secret_phase_prompt", JsonUtility.ToJson(msg));
        }

        public void SendActionRequest(ActionRequestMsg msg)
        {
            if (!GuardConnected("SendActionRequest")) return;
            var json = JsonUtility.ToJson(msg);
            RememberPrompt(msg.playerId, "action_request", json);
            _ = socketClient.Emit("action_request", json);
        }

        public void SendDeckRearrangeRequest(DeckRearrangeRequestMsg msg)
        {
            if (!GuardConnected("SendDeckRearrangeRequest")) return;
            var json = JsonUtility.ToJson(msg);
            RememberPrompt(msg.playerId, "deck_rearrange_request", json);
            _ = socketClient.Emit("deck_rearrange_request", json);
        }

        public void SendCardPickRequest(CardPickRequestMsg msg)
        {
            if (!GuardConnected("SendCardPickRequest")) return;
            var json = JsonUtility.ToJson(msg);
            RememberPrompt(msg.playerId, "card_pick_request", json);
            _ = socketClient.Emit("card_pick_request", json);
        }

        public void SendConfirmRequest(ConfirmRequestMsg msg)
        {
            if (!GuardConnected("SendConfirmRequest")) return;
            var json = JsonUtility.ToJson(msg);
            RememberPrompt(msg.playerId, "confirm_request", json);
            _ = socketClient.Emit("confirm_request", json);
        }

        public void SendTargetRequest(TargetRequestMsg msg)
        {
            if (!GuardConnected("SendTargetRequest")) return;
            var json = JsonUtility.ToJson(msg);
            RememberPrompt(msg.playerId, "target_request", json);
            _ = socketClient.Emit("target_request", json);
        }

        public void SendTryalPickRequest(TryalPickRequestMsg msg)
        {
            if (!GuardConnected("SendTryalPickRequest")) return;
            var json = JsonUtility.ToJson(msg);
            RememberPrompt(msg.playerId, "tryal_pick_request", json);
            _ = socketClient.Emit("tryal_pick_request", json);
        }

        // Host-facing echoes of the outgoing PUBLIC dramatic-beat messages. The host TV display
        // (Salem.UI.HostDisplay) subscribes to these so it renders the SAME payloads sent to phones/mirrors
        // — in particular public_reveal is NOT echoed to the host over the socket, so this is the host's
        // only signal for it. Carry only public data (a timestamp / already-public DTOs).
        public static event System.Action<long> OnPhaseResolveSent;
        public static event System.Action<EliminationResultMsg> OnEliminationResultSent;
        public static event System.Action<PublicRevealMsg> OnPublicRevealSent;
        public static event System.Action<GameEventMsg> OnGameEventSent;
        // The server does not echo game_over back to the host, so this send-event is the host
        // display's only signal that the game ended. Carries the PUBLIC winner label only.
        public static event System.Action<GameOverMsg> OnGameOverSent;

        public void SendPhaseResolve(PhaseResolveMsg msg)
        {
            if (!GuardConnected("SendPhaseResolve")) return;
            _ = socketClient.Emit("phase_resolve", JsonUtility.ToJson(msg));
            OnPhaseResolveSent?.Invoke(msg.revealAt);
        }

        public void SendPublicReveal(PublicRevealMsg msg)
        {
            if (!GuardConnected("SendPublicReveal")) return;
            _ = socketClient.Emit("public_reveal", JsonUtility.ToJson(msg));
            OnPublicRevealSent?.Invoke(msg);
        }

        // Public event-log entry. Like public_reveal, this is NOT echoed back to the host by the
        // server, so the send-event is the host display's only signal.
        public void SendGameEvent(GameEventMsg msg)
        {
            if (!GuardConnected("SendGameEvent")) return;
            _ = socketClient.Emit("game_event", JsonUtility.ToJson(msg));
            OnGameEventSent?.Invoke(msg);
        }

        public void SendEliminationResult(EliminationResultMsg msg)
        {
            if (!GuardConnected("SendEliminationResult")) return;
            _ = socketClient.Emit("elimination_result", JsonUtility.ToJson(msg));
            OnEliminationResultSent?.Invoke(msg);
        }

        public void SendGameOver(GameOverMsg msg)
        {
            if (!GuardConnected("SendGameOver")) return;
            _ = socketClient.Emit("game_over", JsonUtility.ToJson(msg));
            OnGameOverSent?.Invoke(msg);
        }

        // ΓöÇΓöÇΓöÇ Handler Registration ΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇ

        private void RegisterHandlers()
        {
            socketClient.On("room_created", json =>
            {
                var msg = JsonUtility.FromJson<RoomCreatedMsg>(json);
                RoomCode = msg.code;
                // Kept, never printed. The code below is safe to log — it is on the television.
                hostToken = msg.hostToken;
                Debug.Log($"[NetworkManager] Room created: {msg.code}" +
                          (string.IsNullOrEmpty(hostToken)
                              ? " (relay sent no host token — a drop will END this game)"
                              : ""));
                OnRoomCreated?.Invoke(msg.code);
            });

            socketClient.On("host_rejoined", json =>
            {
                var msg = JsonUtility.FromJson<HostRejoinedMsg>(json);
                int n = msg?.players?.Length ?? 0;
                Debug.Log($"[NetworkManager] Room {msg?.code} reclaimed — {n} seat(s) in the roster.");
                OnHostRejoined?.Invoke(msg);
            });

            socketClient.On("player_joined", json =>
            {
                var msg = JsonUtility.FromJson<PlayerJoinedMsg>(json);
                Debug.Log($"[NetworkManager] Player joined: {msg.playerId} ({msg.displayName})");
                OnPlayerJoined?.Invoke(msg.playerId, msg.displayName);
            });

            socketClient.On("player_left", json =>
            {
                var msg = JsonUtility.FromJson<PlayerLeftMsg>(json);
                Debug.Log($"[NetworkManager] Player left: {msg.playerId}");
                OnPlayerLeft?.Invoke(msg.playerId);
            });

            socketClient.On("player_rejoined", json =>
            {
                var msg = JsonUtility.FromJson<PlayerRejoinedMsg>(json);
                Debug.Log($"[NetworkManager] Player rejoined: {msg.playerId} ({msg.displayName})");
                OnPlayerRejoined?.Invoke(msg.playerId, msg.displayName);
            });

            socketClient.On("player_action", json =>
            {
                var msg = JsonUtility.FromJson<PlayerActionMsg>(json);
                Debug.Log($"[NetworkManager] Player action from {msg.playerId}: {msg.card} ΓåÆ {msg.targetPlayerId}");
                OnPlayerAction?.Invoke(msg);
            });

            socketClient.On("secret_phase_submit", json =>
            {
                var msg = JsonUtility.FromJson<SecretPhaseSubmitMsg>(json);
                Debug.Log($"[NetworkManager] Secret phase submit from {msg.playerId}: {msg.selection}");
                OnSecretPhaseSubmit?.Invoke(msg);
            });

            socketClient.On("confess", json =>
            {
                var msg = JsonUtility.FromJson<ConfessMsg>(json);
                Debug.Log($"[NetworkManager] Confess from {msg.playerId}: tryal index {msg.tryalIndex}");
                OnConfess?.Invoke(msg);
            });

            socketClient.On("deck_rearrange_submit", json =>
            {
                var msg = JsonUtility.FromJson<DeckRearrangeSubmitMsg>(json);
                Debug.Log($"[NetworkManager] Deck rearrange submit from {msg.playerId}: confirmed={msg.confirmed}");
                OnDeckRearrangeSubmit?.Invoke(msg);
            });

            socketClient.On("card_pick_submit", json =>
            {
                var msg = JsonUtility.FromJson<CardPickSubmitMsg>(json);
                Debug.Log($"[NetworkManager] Card pick submit from {msg.playerId}: index {msg.index}");
                OnCardPickSubmit?.Invoke(msg);
            });

            socketClient.On("confirm_submit", json =>
            {
                var msg = JsonUtility.FromJson<ConfirmSubmitMsg>(json);
                Debug.Log($"[NetworkManager] Confirm submit from {msg.playerId}: confirmed={msg.confirmed}");
                OnConfirmSubmit?.Invoke(msg);
            });

            socketClient.On("target_submit", json =>
            {
                var msg = JsonUtility.FromJson<TargetSubmitMsg>(json);
                Debug.Log($"[NetworkManager] Target submit from {msg.playerId}: target={msg.targetPlayerId}");
                OnTargetSubmit?.Invoke(msg);
            });

            socketClient.On("tryal_pick_submit", json =>
            {
                var msg = JsonUtility.FromJson<TryalPickSubmitMsg>(json);
                Debug.Log($"[NetworkManager] Tryal pick submit from {msg.playerId}: ordinal={msg.ordinal}");
                OnTryalPickSubmit?.Invoke(msg);
            });

            socketClient.On("phase_resolve", json =>
            {
                var msg = JsonUtility.FromJson<PhaseResolveMsg>(json);
                Debug.Log($"[NetworkManager] Phase resolve echo: revealAt={msg.revealAt}");
                OnPhaseResolveEcho?.Invoke(msg);
            });

            socketClient.On("room_closed", json =>
            {
                Debug.Log("[NetworkManager] Room closed by server.");
                ForgetRoom();
                OnRoomClosed?.Invoke();
            });

            socketClient.On("mirror_joined", json =>
            {
                Debug.Log("[NetworkManager] Mirror screen connected.");
                OnMirrorJoined?.Invoke();
            });

            socketClient.On("error_msg", json =>
            {
                Debug.LogWarning($"[NetworkManager] Server error: {json}");

                var err = JsonUtility.FromJson<ErrorMsg>(json);
                switch (err?.code)
                {
                    // The room is gone for good — the grace window expired while this host was
                    // away, so the relay reaped it and told the players. Forget it, or every
                    // subsequent reconnect would keep trying to reclaim a room that no longer
                    // exists and never ask for a new one.
                    case "host_rejoin_failed":
                        ForgetRoom();
                        OnRoomClosed?.Invoke();
                        break;

                    // Another device reclaimed this room with the token. Stand down rather than
                    // fight over it: two host sockets would both receive every per-player private
                    // payload.
                    case "host_taken":
                        ForgetRoom();
                        OnRoomClosed?.Invoke();
                        break;
                }
            });
        }

        // ΓöÇΓöÇΓöÇ Reconnection ΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇ

        /// <summary>
        /// The one place that decides what a live socket means. Shared by the first connect and
        /// every reconnect, because the two used to differ only by a stale comment — and getting
        /// this wrong is what made reconnecting pointless.
        /// </summary>
        private void AfterSocketConnected()
        {
            reconnectAttempts = 0;
            reconnecting = false;

            // Holding a room already? Reclaim THAT room. Asking for a new one would strand every
            // phone and mirror on a code that no longer exists.
            if (CanRejoinAsHost)
            {
                Debug.Log($"[NetworkManager] Reclaiming room {RoomCode} on the new socket.");
                _ = socketClient.Emit("rejoin_host", JsonUtility.ToJson(new RejoinHostMsg
                {
                    code = RoomCode,
                    token = hostToken,
                }));
                return;
            }

            OnConnectedToServer?.Invoke();
        }

        /// <summary>
        /// Forget the room. Called when the relay says the room is gone for good, so the next
        /// connect asks for a fresh one instead of reclaiming a room that no longer exists.
        /// </summary>
        private void ForgetRoom()
        {
            RoomCode = null;
            hostToken = null;
        }

        private void HandleDisconnect(string reason)
        {
            if (reconnecting) return;

            OnDisconnectedFromServer?.Invoke();

            if (reconnectAttempts >= maxReconnectAttempts)
            {
                Debug.LogError($"[NetworkManager] Max reconnect attempts ({maxReconnectAttempts}) reached. Giving up.");
                reconnecting = false;
                return;
            }

            reconnecting = true;
            float delay = baseReconnectDelay * Mathf.Pow(2, reconnectAttempts);
            reconnectTimer = delay;
            reconnectAttempts++;

            Debug.Log($"[NetworkManager] Will attempt reconnect #{reconnectAttempts} in {delay:F1}s");
        }

        private void AttemptReconnect()
        {
            reconnecting = false;

            // Never stack a second attempt on a connect that has not resolved. The timer, the
            // resume kicks and a failure can all land in the same breath.
            if (connecting) return;

            Debug.Log($"[NetworkManager] Reconnect attempt #{reconnectAttempts}...");
            OpenSocket();
        }

        // ΓöÇΓöÇΓöÇ Helpers ΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇΓöÇ

        /// <summary>
        /// Is this event coming from a socket we have already replaced?
        ///
        /// 🔴 The check that makes a deliberate teardown distinguishable from a dropped network.
        /// Opening a socket closes the previous one, and that close raises <c>OnDisconnected</c> on
        /// the OLD client — which, handled blindly, reads as the network going away and schedules
        /// another reconnect, forever.
        ///
        /// Logged rather than silently swallowed: a stale event is normal during a reconnect, but a
        /// flood of them means sockets are being replaced faster than they can close.
        /// </summary>
        private bool IsStale(SocketIOClient client, string what)
        {
            if (ReferenceEquals(socketClient, client)) return false;

            Debug.Log($"[NetworkManager] Ignoring {what} from a socket already replaced.");
            return true;
        }

        private bool GuardConnected(string methodName)
        {
            if (IsConnected) return true;
            Debug.LogWarning($"[NetworkManager] {methodName} called but not connected to server.");
            return false;
        }

        private void DisconnectImmediate()
        {
            var client = socketClient;
            if (client == null) return;

            // 🔴 Cleared BEFORE the close, not after. The instance check in WireSocket is what makes
            // a deliberate teardown distinguishable from a dropped network, and it compares against
            // this field — so if Disconnect() raises OnDisconnected synchronously, the field must
            // already have stopped pointing at the client being closed.
            socketClient = null;

            try
            {
                _ = client.Disconnect();
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[NetworkManager] Error during disconnect: {e.Message}");
            }
        }
    }
}
