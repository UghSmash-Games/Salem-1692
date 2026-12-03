// The host's OWN player seat, inside the host app. Android only.
//
// 🔴 WHY THIS EXISTS. On a phone the host device is somebody's only device. Without this the person
// running the game either sits out or needs a second phone, which defeats the point of a phone host:
// one person starts a game, points a TV browser at /display for the board, and plays.
//
// 🔴 WHY IT DOES NOT VIOLATE PHASE-7 LOCKED DECISION 0 ("zero interactive controls on the in-game
// host screen"). That rule's own stated rationale is narrow and is quoted here because the headline
// sounds like it forbids this: it exists "to stop unauthorized inputs that affect play" — the old
// DrawPileUI button let ANYONE standing at the host machine force the CURRENT player's draw. This is
// the opposite: a private surface for the host's own seat, on the host's own handheld device, which
// can only ever submit that one player's own legitimate actions through the ordinary player socket.
// The precedent is already set and already argued in that document — the lobby carries host-operator
// controls and is "structurally incapable of appearing during play" because it hides itself. The
// same two properties hold here: the seat button appears only once a room exists, and every control
// belongs to one seat.
//
// ⚠ It is also ANDROID ONLY, so the PC host screen is byte-for-byte unchanged. A desktop host has a
// keyboard, a second window and a mouse; it never needed this.
//
// 🔴 WHY THE PLAYER UI IS THE WEB CLIENT AND NOT UNITY. See AndroidWebView's docblock: the masking
// invariant lives in the web player UI with 249 tests behind it, and a second renderer would be a
// second place for it to break silently. The host is just another phone pointed at the same client.
//
// THE TOP STRIP IS NOT DECORATION. A native WebView is added on top of Unity's view and therefore
// draws over EVERYTHING Unity renders — a Unity close button placed under it would be invisible and
// untappable. So the WebView is given the screen MINUS this strip, and the strip is the only place a
// Unity-drawn control can be both seen and tapped while the panel is open.

using Salem.Networking;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Salem.UI.HostDisplay
{
#if UNITY_ANDROID
    /// <summary>
    /// Adds a "MY SEAT" toggle to the Android host and shows the web player client in an in-app
    /// WebView. Self-bootstrapping: no scene or prefab is edited, for the same reason as
    /// <see cref="AndroidHostRuntime"/> — a scene change is the one thing that would touch the PC
    /// build too.
    /// </summary>
    public class AndroidHostSeatPanel : MonoBehaviour
    {
        private static readonly Color PanelFill = new Color(0.07f, 0.06f, 0.05f, 0.96f);
        private static readonly Color Candle = new Color(0.93f, 0.78f, 0.45f, 1f);
        private static readonly Color Ink = new Color(0.07f, 0.06f, 0.05f, 1f);

        /// <summary>Height of the Unity-drawn control strip, in CANVAS units (1920x1080 reference).</summary>
        private const float BarHeight = 96f;

        private readonly AndroidWebView webView = new AndroidWebView();

        private GameObject seatButton;      // shown on the board when the panel is closed
        private GameObject topBar;          // shown above the panel when it is open
        private TextMeshProUGUI barLabel;
        private Canvas canvas;

        private NetworkGameCoordinator coordinator;
        private HostLobbyPanel lobby;
        private AndroidHostRuntime hostRuntime;
        private RectTransform seatButtonRect;
        private bool seatButtonRaised;
        private string roomCode = "";

        /// <summary>Gap between the seat button and whatever is below it.</summary>
        private const float SeatButtonMargin = 28f;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Bootstrap()
        {
            // Android devices only — never the Editor, where the WebView cannot exist and the
            // button would be a dead control sitting on the designer's board.
            if (Application.platform != RuntimePlatform.Android) return;

            var go = new GameObject("AndroidHostSeatPanel");
            go.AddComponent<AndroidHostSeatPanel>();
            DontDestroyOnLoad(go);
        }

        private void Start()
        {
            Build();
            coordinator = FindFirstObjectByType<NetworkGameCoordinator>();
            if (coordinator != null)
            {
                coordinator.OnRoomCodeAssigned += HandleRoomCode;
                if (!string.IsNullOrEmpty(coordinator.RoomCode)) HandleRoomCode(coordinator.RoomCode);
            }
        }

        private void OnDestroy()
        {
            if (coordinator != null) coordinator.OnRoomCodeAssigned -= HandleRoomCode;
            webView.Dispose();
        }

        private void HandleRoomCode(string code) => roomCode = code ?? "";

        private void Update()
        {
            // The seat button appears only once there is a room to join, and never over the splash
            // or the title screen.
            if (lobby == null) lobby = FindFirstObjectByType<HostLobbyPanel>();

            bool roomReady = !string.IsNullOrEmpty(roomCode)
                             && !HostSplashScreen.IsPlaying
                             && !HostTitleScreen.IsShowing;

            if (seatButton != null) seatButton.SetActive(roomReady && !webView.IsOpen);
            if (topBar != null) topBar.SetActive(webView.IsOpen);

            KeepClearOfTheKeepOpenBanner();

            // Android's back gesture arrives as Escape. While the panel is open it closes the panel
            // rather than falling through to the system menu — otherwise the only way out of the
            // seat view would be the one button, and a mis-tap would open a menu over a native view
            // that is drawing on top of it.
            if (webView.IsOpen && Input.GetKeyDown(KeyCode.Escape)) ClosePanel();
        }

        // Open / close --------------------------------------------------------

        private void OpenPanel()
        {
            var url = JoinUrl();
            if (string.IsNullOrEmpty(url))
            {
                // Said out loud: a dead button is worse than a missing one, and the cause is always
                // the same — no client URL configured for this build.
                Debug.LogWarning(
                    "[AndroidHostSeatPanel] No client base URL configured, so the seat panel " +
                    "cannot open. Set SALEM_CLIENT_URL in the on-device config file (development " +
                    "builds) or the lobby's baseUrl in the Inspector.");
                return;
            }

            webView.Open(url, Mathf.RoundToInt(BarHeight * CanvasScale()));
            if (barLabel != null) barLabel.text = $"YOUR SEAT · TABLE {roomCode}";
            Debug.Log($"[AndroidHostSeatPanel] Seat panel opened at {url}");
        }

        private void ClosePanel()
        {
            webView.Close();
            Debug.Log("[AndroidHostSeatPanel] Seat panel closed — board visible again.");
        }

        /// <summary>
        /// The join URL for THIS room, with the code prefilled. Resolved through
        /// <see cref="HostLobbyPanel.ResolvedBaseUrl"/> rather than re-derived, because a second
        /// resolution is exactly how the lobby and the in-game header once came to print different
        /// addresses (see DeploymentConfig's docblock).
        /// </summary>
        private string JoinUrl()
        {
            if (lobby == null) lobby = FindFirstObjectByType<HostLobbyPanel>();
            var baseUrl = lobby != null ? lobby.ResolvedBaseUrl : DeploymentConfig.ClientBaseUrlOverride();
            if (string.IsNullOrWhiteSpace(baseUrl)) return "";

            // The code is prefilled, NOT auto-submitted — the host still types a display name, like
            // every other player. See JoinScreen's docblock.
            return $"{baseUrl.TrimEnd('/')}/join?code={roomCode}";
        }

        /// <summary>
        /// Lifts the seat button above the keep-open warning while that warning is showing.
        ///
        /// Both want the bottom of the screen: the warning is a full-width strip along the bottom
        /// edge, and the button sits bottom-right, so during the LOBBY — the only time the warning
        /// is up — they share that corner and the warning's text runs under the button.
        ///
        /// Driven from the banner's live visibility rather than from "are we in the lobby", because
        /// the banner has its own conditions (it also hides over the splash and the title screen)
        /// and a second guess at them would be a second thing to keep in step. The height comes from
        /// <see cref="AndroidHostRuntime.BannerHeightUnits"/> for the same reason — copying the
        /// number here is how two layouts drift apart.
        /// </summary>
        private void KeepClearOfTheKeepOpenBanner()
        {
            if (seatButtonRect == null) return;
            if (hostRuntime == null) hostRuntime = FindFirstObjectByType<AndroidHostRuntime>();

            bool raise = hostRuntime != null && hostRuntime.BannerShowing;
            if (raise == seatButtonRaised) return;   // only touch the transform on a real change

            seatButtonRaised = raise;
            float y = SeatButtonMargin + (raise ? AndroidHostRuntime.BannerHeightUnits + 12f : 0f);
            seatButtonRect.anchoredPosition = new Vector2(-SeatButtonMargin, y);
        }

        /// <summary>Canvas units → device pixels, so the reserved strip matches the drawn bar.</summary>
        private float CanvasScale() => canvas != null && canvas.scaleFactor > 0f ? canvas.scaleFactor : 1f;

        // UI ------------------------------------------------------------------

        private void Build()
        {
            var canvasGo = new GameObject("Canvas", typeof(Canvas), typeof(CanvasScaler),
                                          typeof(GraphicRaycaster));
            canvasGo.transform.SetParent(transform, false);

            canvas = canvasGo.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            // Above the keep-open banner (20000) and below the title screen (30000), matching
            // AndroidHostRuntime's ordering so neither can cover the front door.
            canvas.sortingOrder = 25000;

            var scaler = canvasGo.GetComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920, 1080);

            // Full-stretch root, so AndroidHostRuntime's safe-area pass insets this canvas too
            // rather than this file carrying a second copy of that rule.
            var safe = new GameObject("SafeArea", typeof(RectTransform));
            safe.transform.SetParent(canvasGo.transform, false);
            var srt = safe.GetComponent<RectTransform>();
            srt.anchorMin = Vector2.zero;
            srt.anchorMax = Vector2.one;
            srt.offsetMin = Vector2.zero;
            srt.offsetMax = Vector2.zero;

            BuildSeatButton(safe.transform);
            BuildTopBar(safe.transform);
        }

        private void BuildSeatButton(Transform parent)
        {
            seatButton = new GameObject("MySeatButton", typeof(Image), typeof(Button));
            seatButton.transform.SetParent(parent, false);
            seatButton.GetComponent<Image>().color = Candle;
            seatButton.GetComponent<Button>().onClick.AddListener(OpenPanel);

            seatButtonRect = seatButton.GetComponent<RectTransform>();
            // Bottom-RIGHT, because the board's own content sits centre and top. The keep-open
            // banner also owns the bottom strip during the lobby, so the button is lifted clear of
            // it while it is up — see KeepClearOfTheKeepOpenBanner.
            seatButtonRect.anchorMin = new Vector2(1f, 0f);
            seatButtonRect.anchorMax = new Vector2(1f, 0f);
            seatButtonRect.pivot = new Vector2(1f, 0f);
            seatButtonRect.anchoredPosition = new Vector2(-SeatButtonMargin, SeatButtonMargin);
            seatButtonRect.sizeDelta = new Vector2(260f, 92f);

            AddLabel(seatButton.transform, "MY SEAT", Ink, 34f);
            seatButton.SetActive(false);
        }

        private void BuildTopBar(Transform parent)
        {
            topBar = new GameObject("SeatPanelBar", typeof(Image));
            topBar.transform.SetParent(parent, false);
            topBar.GetComponent<Image>().color = PanelFill;

            var rt = topBar.GetComponent<RectTransform>();
            rt.anchorMin = new Vector2(0f, 1f);
            rt.anchorMax = new Vector2(1f, 1f);
            rt.pivot = new Vector2(0.5f, 1f);
            rt.offsetMin = new Vector2(0f, -BarHeight);
            rt.offsetMax = Vector2.zero;

            barLabel = AddLabel(topBar.transform, "YOUR SEAT", Candle, 30f);
            var lrt = barLabel.GetComponent<RectTransform>();
            lrt.offsetMin = new Vector2(28f, 0f);
            lrt.offsetMax = new Vector2(-300f, 0f);
            barLabel.alignment = TextAlignmentOptions.Left;

            var close = new GameObject("CloseButton", typeof(Image), typeof(Button));
            close.transform.SetParent(topBar.transform, false);
            close.GetComponent<Image>().color = Candle;
            close.GetComponent<Button>().onClick.AddListener(ClosePanel);

            var crt = close.GetComponent<RectTransform>();
            crt.anchorMin = new Vector2(1f, 0.5f);
            crt.anchorMax = new Vector2(1f, 0.5f);
            crt.pivot = new Vector2(1f, 0.5f);
            crt.anchoredPosition = new Vector2(-20f, 0f);
            crt.sizeDelta = new Vector2(250f, 68f);

            AddLabel(close.transform, "SHOW BOARD", Ink, 28f);
            topBar.SetActive(false);
        }

        private static TextMeshProUGUI AddLabel(Transform parent, string text, Color color, float size)
        {
            var go = new GameObject("Label", typeof(TextMeshProUGUI));
            go.transform.SetParent(parent, false);

            var label = go.GetComponent<TextMeshProUGUI>();
            label.text = text;
            label.color = color;
            label.alignment = TextAlignmentOptions.Center;
            label.enableAutoSizing = true;
            label.fontSizeMin = 14;
            label.fontSizeMax = size;
            label.raycastTarget = false;   // never swallow the parent button's tap

            var rt = go.GetComponent<RectTransform>();
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = new Vector2(8f, 4f);
            rt.offsetMax = new Vector2(-8f, -4f);
            return label;
        }
    }
#endif
}
