// Android-only host behaviour. The whole file's body is inside #if UNITY_ANDROID, so on every other
// platform it compiles to an empty class and the PC build is untouched.
//
// Gated on UNITY_ANDROID alone, NOT `&& !UNITY_EDITOR`: excluding the Editor would mean this code
// could never be compiled on a machine without an Android player build — which is the machine it is
// most likely to be broken on. Switching the Editor's platform to Android compiles it, and nothing
// in here misbehaves there (a desktop Screen.safeArea is simply the whole screen).

using UnityEngine;
#if UNITY_ANDROID
using System.Collections.Generic;
using TMPro;
using UnityEngine.UI;
#endif

namespace Salem.UI.HostDisplay
{
    /// <summary>
    /// The three things an Android host needs that a PC host does not: a screen that will not switch
    /// itself off, a warning that the app has to stay in the foreground, and UI kept clear of the
    /// notch and the gesture bar.
    ///
    /// Self-bootstrapping and code-built, like <see cref="HostSplashScreen"/>,
    /// <see cref="HostTitleScreen"/> and <see cref="HostSystemMenu"/>. Same reason: it has to exist
    /// in whatever scene starts, and a lost scene reference would be noticed only by its absence,
    /// which nobody checks for. It also means **no scene edits at all** on this branch, so the PC
    /// build's scenes stay byte-identical.
    /// </summary>
    public class AndroidHostRuntime : MonoBehaviour
    {
#if UNITY_ANDROID

        /// <summary>
        /// The honest version of this warning. Android PAUSES Unity's game loop whenever the app
        /// leaves the foreground — <c>Application.runInBackground</c> does not change that — so a
        /// backgrounded host answers no relay traffic and drives no game.
        ///
        /// Host reconnection makes that survivable rather than fatal: the relay reserves the room
        /// for 120 seconds and the host reclaims it with its token on resume. But play really is
        /// stopped in the meantime, and past that window the room is reaped. So this says "keep it
        /// open" instead of implying that backgrounding is free.
        /// </summary>
        private const string Warning =
            "Keep this app open during the game. If you switch away, play pauses for everyone.";

        private const float BannerHeight = 64f;
        private static readonly Color PanelFill = new Color(0.08f, 0.07f, 0.06f, 0.92f);
        private static readonly Color Ember = new Color(0.71f, 0.27f, 0.18f, 1f);

        /// <summary>
        /// The board's own near-black, used to fill whatever the safe-area inset leaves bare.
        /// Matches the lobby and board background rather than being a new colour.
        /// </summary>
        private static readonly Color Ink = new Color(0.07f, 0.06f, 0.05f, 1f);

        /// <summary>
        /// The keep-open banner's height in CANVAS units, so another overlay can sit clear of it
        /// instead of hard-coding a second copy of this number.
        /// </summary>
        public static float BannerHeightUnits => BannerHeight;

        private HostLobbyPanel lobby;
        private GameObject banner;

        /// <summary>True while the keep-open banner is on screen (lobby only).</summary>
        public bool BannerShowing => banner != null && banner.activeSelf;

        /// <summary>
        /// A full-stretch node whose inset we own, with its offsets AS AUTHORED. Kept so the pass can
        /// re-run on rotation by setting offsets absolutely from the original — applying deltas would
        /// compound a larger inset every time the device turned.
        /// </summary>
        private readonly List<(RectTransform rt, Vector2 min, Vector2 max)> insetTargets = new();

        private Rect lastSafeArea = new Rect(float.NaN, 0f, 0f, 0f);
        private Vector2Int lastScreen;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Bootstrap()
        {
            if (FindFirstObjectByType<AndroidHostRuntime>() != null) return;
            var go = new GameObject("AndroidHostRuntime");
            go.AddComponent<AndroidHostRuntime>();
            DontDestroyOnLoad(go);
        }

        private void Awake()
        {
            // The host screen is a board people read across a room for an hour, with long stretches
            // of no touch input at all — exactly what the idle timer switches the screen off for.
            Screen.sleepTimeout = SleepTimeout.NeverSleep;

            PaintBehindTheInset();
            BuildBanner();
        }

        /// <summary>
        /// Repaints the camera's clear colour, because the safe-area inset leaves part of the screen
        /// showing it.
        ///
        /// 🔴 THE BAND IS UNITY'S DEFAULT CAMERA BLUE. The scene's camera still carries the stock
        /// RGB(49,77,121), which never mattered while the UI covered every pixel. On a device with a
        /// display cutout it stops covering every pixel: UpdateSafeArea pulls the board in from the
        /// cutout edge, and the strip left behind renders as a bright blue band down the side of an
        /// otherwise near-black colonial board — on the title screen, the lobby and the game.
        ///
        /// Fixed HERE, at runtime and on Android only, rather than by editing the camera in the
        /// scene: the scene is shared with the PC build, and the whole point of this class is that
        /// the Android work touches no scene or prefab. A desktop host has no cutout, so it has
        /// nothing to fix.
        ///
        /// Only the colour is changed, not the clear FLAGS. The band proves the background colour is
        /// already what gets drawn, so changing the flags would alter rendering semantics to fix
        /// something the colour alone fixes.
        /// </summary>
        private void PaintBehindTheInset()
        {
            foreach (var cam in Camera.allCameras)
            {
                if (cam != null) cam.backgroundColor = Ink;
            }
        }

        private void OnDestroy()
        {
            // Hand the idle timer back rather than leaving a process-wide setting changed.
            Screen.sleepTimeout = SleepTimeout.SystemSetting;
        }

        private void Update()
        {
            // Re-asserted rather than set once: Unity restores the system setting across some
            // pause/resume transitions, and this host is backgrounded routinely.
            if (Screen.sleepTimeout != SleepTimeout.NeverSleep)
                Screen.sleepTimeout = SleepTimeout.NeverSleep;

            UpdateSafeArea();
            UpdateBannerVisibility();
        }

        // Keep-open warning ---------------------------------------------------

        private void UpdateBannerVisibility()
        {
            if (banner == null) return;

            // Shown with the lobby and gone with it. The warning matters most before anyone has
            // committed to a game; once play starts the board needs the whole screen.
            if (lobby == null) lobby = FindFirstObjectByType<HostLobbyPanel>();

            bool show = lobby != null && lobby.IsShowing
                        && !HostSplashScreen.IsPlaying && !HostTitleScreen.IsShowing;

            if (banner.activeSelf != show) banner.SetActive(show);
        }

        private void BuildBanner()
        {
            var canvasGo = new GameObject("Canvas", typeof(Canvas), typeof(CanvasScaler));
            canvasGo.transform.SetParent(transform, false);

            var canvas = canvasGo.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            // Above the scene canvas (0) but below the title screen (30000), so it never covers the
            // front door or the splash.
            canvas.sortingOrder = 20000;

            var scaler = canvasGo.GetComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920, 1080);   // the host's locked canvas size

            // A full-stretch holder, so the banner is inset by the SAME safe-area pass as the game's
            // own UI rather than carrying a second copy of the rule that could drift from it.
            var safe = new GameObject("SafeArea", typeof(RectTransform));
            safe.transform.SetParent(canvasGo.transform, false);
            var srt = safe.GetComponent<RectTransform>();
            srt.anchorMin = Vector2.zero;
            srt.anchorMax = Vector2.one;
            srt.offsetMin = Vector2.zero;
            srt.offsetMax = Vector2.zero;

            banner = new GameObject("KeepOpenWarning", typeof(Image));
            banner.transform.SetParent(safe.transform, false);
            banner.GetComponent<Image>().color = PanelFill;

            var rt = banner.GetComponent<RectTransform>();
            // Pinned to the BOTTOM: the top of a phone holds the notch and the status bar, and the
            // lobby's own room code and join URL live in the upper half of the board.
            rt.anchorMin = new Vector2(0f, 0f);
            rt.anchorMax = new Vector2(1f, 0f);
            rt.pivot = new Vector2(0.5f, 0f);
            rt.offsetMin = Vector2.zero;
            rt.offsetMax = new Vector2(0f, BannerHeight);

            var labelGo = new GameObject("Label", typeof(TextMeshProUGUI));
            labelGo.transform.SetParent(banner.transform, false);

            var label = labelGo.GetComponent<TextMeshProUGUI>();
            label.text = Warning;
            label.color = Ember;
            label.alignment = TextAlignmentOptions.Center;
            label.enableAutoSizing = true;
            label.fontSizeMin = 18;
            label.fontSizeMax = 30;

            var lrt = labelGo.GetComponent<RectTransform>();
            lrt.anchorMin = Vector2.zero;
            lrt.anchorMax = Vector2.one;
            lrt.offsetMin = new Vector2(32f, 6f);
            lrt.offsetMax = new Vector2(-32f, -6f);

            banner.SetActive(false);
        }

        // Safe area -----------------------------------------------------------

        /// <summary>
        /// Insets every overlay canvas's full-stretch root node by <c>Screen.safeArea</c>, so nothing
        /// lands under a notch, a punch-hole or the gesture bar.
        ///
        /// Why the ROOT NODE and not the canvas: a canvas's own RectTransform is driven by Unity and
        /// cannot be inset. The host scene happens to have exactly the right shape for this — one
        /// <c>HostDisplayCanvas</c> with a single full-stretch child holding the whole board — so one
        /// inset moves everything without touching a single authored layout value.
        ///
        /// This is a SHIFT, not a redesign. The 1920x1080 reference resolution is unchanged and no
        /// screen is re-laid-out; anything genuinely too small on a phone is recorded in
        /// <c>docs/android-host.md</c> rather than quietly adjusted here.
        /// </summary>
        private void UpdateSafeArea()
        {
            var safeArea = Screen.safeArea;
            var screen = new Vector2Int(Screen.width, Screen.height);

            // Rotation changes both. A resolution change on its own still invalidates the
            // pixel-to-canvas conversion, so both are watched.
            if (safeArea == lastSafeArea && screen == lastScreen && insetTargets.Count > 0) return;

            lastSafeArea = safeArea;
            lastScreen = screen;

            CollectInsetTargets();

            // Pixel insets, per edge.
            float left = safeArea.xMin;
            float bottom = safeArea.yMin;
            float right = screen.x - safeArea.xMax;
            float top = screen.y - safeArea.yMax;

            foreach (var (rt, origMin, origMax) in insetTargets)
            {
                if (rt == null) continue;

                // offsetMin/offsetMax are in CANVAS units and the safe area is in PIXELS, and a
                // ScaleWithScreenSize canvas is 1:1 with neither — so convert per canvas.
                var canvas = rt.GetComponentInParent<Canvas>();
                float scale = (canvas != null && canvas.scaleFactor > 0f) ? canvas.scaleFactor : 1f;

                rt.offsetMin = origMin + new Vector2(left, bottom) / scale;
                rt.offsetMax = origMax - new Vector2(right, top) / scale;
            }
        }

        private void CollectInsetTargets()
        {
            insetTargets.RemoveAll(t => t.rt == null);

            foreach (var canvas in FindObjectsByType<Canvas>(FindObjectsSortMode.None))
            {
                if (canvas.renderMode != RenderMode.ScreenSpaceOverlay) continue;

                var canvasRt = canvas.transform as RectTransform;
                if (canvasRt == null) continue;

                for (int i = 0; i < canvasRt.childCount; i++)
                {
                    var child = canvasRt.GetChild(i) as RectTransform;
                    if (child == null) continue;

                    // Full-stretch nodes only. A child anchored to one corner was positioned
                    // deliberately, and insetting it would move it somewhere its author did not
                    // choose; a stretched one is a container, which is exactly what should shrink.
                    if (child.anchorMin != Vector2.zero || child.anchorMax != Vector2.one) continue;

                    bool known = false;
                    foreach (var t in insetTargets)
                    {
                        if (t.rt == child) { known = true; break; }
                    }

                    // Captured ONCE. Re-capturing after a rotation would read back our own inset as
                    // the authored value and compound it.
                    if (!known) insetTargets.Add((child, child.offsetMin, child.offsetMax));
                }
            }
        }

#endif
    }
}
