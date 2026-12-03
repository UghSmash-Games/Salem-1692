// A minimal Android WebView overlaid on the Unity view.
//
// 🔴 WHY A WEBVIEW AND NOT A UNITY PLAYER UI. The host's own seat needs the full player surface:
// the Day turn, target selection, the tryal pick, the masked secret phase, the deck rearrange, the
// card pick, the confirmation — the whole IPlayerInput contract. That surface already exists, is
// already the thing every other player uses, and carries the MASKING invariant (identical layout,
// controls and timing whatever your role) with 249 tests behind it. Rebuilding it in Unity would
// put a fairness-critical UI in a SECOND renderer that has no play-mode test harness at all, where
// a masking regression would be silent and would leak who is acting. Reusing the web client means
// there is exactly one player UI in the project, and the host is just another phone pointed at it.
//
// ⚠ NO NEW PACKAGE. This uses com.unity.modules.androidjni, already in the manifest, rather than a
// WebView asset — so nothing is added to the dependency list for a feature only one platform has.
//
// 🔴 WHY IN-APP AND NOT THE SYSTEM BROWSER. Launching Chrome would background Unity, and a
// backgrounded host STOPS THE GAME for everyone until it returns (that is the whole subject of the
// host-reconnection work, and the room is reaped after 120s). An embedded view keeps Unity
// foregrounded and pumping its socket while the host plays.
//
// PC is untouched: every JNI call is inside #if UNITY_ANDROID && !UNITY_EDITOR, and every public
// method is a no-op elsewhere, so the desktop host compiles and behaves exactly as before.

using UnityEngine;

namespace Salem.UI.HostDisplay
{
    /// <summary>
    /// Owns one Android WebView added on top of Unity's content view. Create it once, Open/Close as
    /// needed, and Dispose on teardown.
    /// </summary>
    public class AndroidWebView
    {
        /// <summary>True while the view exists and is visible.</summary>
        public bool IsOpen { get; private set; }

        /// <summary>True once the native view has been created (whether visible or not).</summary>
        public bool Exists =>
#if UNITY_ANDROID && !UNITY_EDITOR
            webView != null;
#else
            false;
#endif

#if UNITY_ANDROID && !UNITY_EDITOR
        // android.view.View constants. Named here because a bare 8 in a Call("setVisibility", 8) is
        // unreadable and easy to get wrong.
        private const int ViewVisible = 0;
        private const int ViewGone = 8;

        // android.view.ViewGroup.LayoutParams.MATCH_PARENT
        private const int MatchParent = -1;

        // android.view.Gravity.BOTTOM — the panel hangs from the bottom so a Unity-drawn bar can
        // own the strip above it.
        private const int GravityBottom = 80;

        // Held as fields for lifetime, not convenience: these are JNI global references and the
        // native view would be collected out from under us otherwise.
        private AndroidJavaObject webView;
        private AndroidJavaObject activity;
        private string pendingUrl;
        private int topInsetPx;
#endif

        /// <summary>
        /// Show the panel at <paramref name="url"/>, leaving <paramref name="topInset"/> pixels
        /// clear at the top of the screen for a Unity-drawn close bar. Creates the native view on
        /// first call and reuses it afterwards, so toggling does not reload the page — which
        /// matters: a reload would drop the player's current prompt back to a fresh join screen.
        /// </summary>
        public void Open(string url, int topInset)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            pendingUrl = url;
            topInsetPx = Mathf.Max(0, topInset);

            RunOnUiThread(() =>
            {
                if (webView == null) CreateView();
                else
                {
                    webView.Call("setVisibility", ViewVisible);
                    webView.Call<bool>("requestFocus");
                }
            });
#endif
            IsOpen = true;
        }

        /// <summary>
        /// Hide the panel without destroying it. Hidden rather than removed on purpose: the page
        /// keeps its socket, its seat and any open prompt, so the host can glance at the board and
        /// come back mid-decision. A removed view would have to re-join.
        /// </summary>
        public void Close()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            RunOnUiThread(() =>
            {
                if (webView != null) webView.Call("setVisibility", ViewGone);
            });
#endif
            IsOpen = false;
        }

        /// <summary>Destroy the native view. Call on teardown; the panel cannot be reopened after.</summary>
        public void Dispose()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            RunOnUiThread(() =>
            {
                if (webView == null) return;
                try
                {
                    // Detach before destroy(), or Android logs "WebView.destroy() called while
                    // still attached" and leaks the view.
                    var parent = webView.Call<AndroidJavaObject>("getParent");
                    if (parent != null) parent.Call("removeView", webView);
                    webView.Call("destroy");
                }
                catch (System.Exception e)
                {
                    Debug.LogWarning($"[AndroidWebView] Teardown failed (non-fatal): {e.Message}");
                }
                webView.Dispose();
                webView = null;
            });
#endif
            IsOpen = false;
        }

#if UNITY_ANDROID && !UNITY_EDITOR
        private void CreateView()
        {
            activity ??= new AndroidJavaClass("com.unity3d.player.UnityPlayer")
                .GetStatic<AndroidJavaObject>("currentActivity");

            webView = new AndroidJavaObject("android.webkit.WebView", activity);

            using (var settings = webView.Call<AndroidJavaObject>("getSettings"))
            {
                settings.Call("setJavaScriptEnabled", true);

                // 🔴 LOAD-BEARING. The player client keeps its SEAT TOKEN in localStorage, which is
                // DOM storage — without this the host's seat could not survive a page reload, which
                // is the exact failure the seat token exists to prevent. It is also why the client
                // uses localStorage rather than sessionStorage in the first place.
                settings.Call("setDomStorageEnabled", true);

                // The player UI is built mobile-first and already sizes itself; letting the WebView
                // apply its own desktop-style overview zoom would shrink it to unreadable.
                settings.Call("setUseWideViewPort", false);
                settings.Call("setLoadWithOverviewMode", false);
                settings.Call("setSupportZoom", false);
            }

            int height = Mathf.Max(1, Screen.height - topInsetPx);
            using (var layoutParams = new AndroidJavaObject(
                       "android.widget.FrameLayout$LayoutParams", MatchParent, height, GravityBottom))
            {
                activity.Call("addContentView", webView, layoutParams);
            }

            webView.Call("loadUrl", pendingUrl);
            webView.Call<bool>("requestFocus");

            Debug.Log($"[AndroidWebView] Panel created at {pendingUrl} " +
                      $"({Screen.width}x{height}, {topInsetPx}px reserved at top).");
        }

        private void RunOnUiThread(System.Action action)
        {
            activity ??= new AndroidJavaClass("com.unity3d.player.UnityPlayer")
                .GetStatic<AndroidJavaObject>("currentActivity");

            // Every WebView call MUST be on Android's UI thread. Called from Unity's main thread it
            // throws, and the throw surfaces as an unrelated-looking JNI error.
            activity.Call("runOnUiThread", new AndroidJavaRunnable(() =>
            {
                try { action(); }
                catch (System.Exception e)
                {
                    Debug.LogError($"[AndroidWebView] UI-thread call failed: {e}");
                }
            }));
        }
#endif
    }
}
