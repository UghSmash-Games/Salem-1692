// EDITOR-ONLY. In Assets/Project/Scripts/Editor/, so it lands in Assembly-CSharp-Editor and is
// never part of a player build.
//
// Allows cleartext HTTP in the Android manifest — FOR DEVELOPMENT BUILDS ONLY.
//
// 🔴 WHY THIS IS NEEDED AT ALL, AND WHY IT IS NOT ALREADY. The host already talks to a LAN relay
// over ws://192.168.1.155:3000 with no manifest change, which makes it look as though Android does
// not care. It does care — it just does not see that traffic. Android's network security policy
// covers Android's OWN http stacks (HttpURLConnection, OkHttp, Cronet, and WebView). Unity's
// NativeWebSocket opens a RAW TCP socket, which the policy never inspects. So the relay connection
// is invisible to it and works, while the host's in-app player panel (a real WebView loading
// http://<lan-ip>:5173) is squarely inside it and is blocked with a bare "net::ERR_CLEARTEXT_NOT_
// PERMITTED" and no hint as to why.
//
// ⛔ DEVELOPMENT BUILDS ONLY, and that gate is the security boundary, not tidiness. Turning
// cleartext on permanently would mean a SHIPPED host silently accepts an unencrypted relay — and
// that relay carries every player's private_state: their tryal cards and their role. A release APK
// must refuse plain http so a misconfigured or hostile URL fails loudly instead of quietly handing
// the table's secrets to anyone on the network. This is the same posture, and the same reasoning,
// as DeploymentConfig's on-device override file.
//
// ⚠ It patches the GENERATED gradle manifest, not a checked-in one. An Assets/Plugins/Android/
// AndroidManifest.xml would override Unity's whole manifest and then silently rot every time Unity
// changed what it generates; this adds one attribute to whatever Unity produced and leaves the rest
// alone.

#if UNITY_ANDROID
using System.IO;
using System.Xml;
using UnityEditor;
using UnityEditor.Android;
using UnityEngine;

namespace Salem.EditorTools
{
    public class AndroidCleartextForDevBuilds : IPostGenerateGradleAndroidProject
    {
        // Runs after Unity has written the gradle project and before it is assembled.
        public int callbackOrder => 0;

        private const string AndroidNs = "http://schemas.android.com/apk/res/android";

        public void OnPostGenerateGradleAndroidProject(string path)
        {
            // The single question that decides everything this class does.
            //
            // ⚠ EditorUserBuildSettings.development is the ONLY development signal a build
            // post-processor can see, and it is NOT set by BuildOptions.Development — they are
            // separate state. A build driven by code therefore has to set it explicitly, which
            // AndroidHostBuild.BuildAndroidDebug now does. Before it did, this method read
            // "release" while a genuinely debuggable APK was being built and silently skipped the
            // patch, leaving the seat panel to fail on device with a bare
            // ERR_CLEARTEXT_NOT_PERMITTED. If that ever reappears, check this flag first.
            if (!EditorUserBuildSettings.development)
            {
                Debug.Log(
                    "[AndroidCleartext] Release build — cleartext HTTP left BLOCKED. The in-app " +
                    "player panel will require https/wss. This is deliberate: the relay carries " +
                    "every player's private state. (If you expected a DEV build, check that the " +
                    "build path sets EditorUserBuildSettings.development — BuildOptions.Development " +
                    "does not.)");
                return;
            }

            var manifestPath = Path.Combine(path, "src", "main", "AndroidManifest.xml");
            if (!File.Exists(manifestPath))
            {
                // Not fatal: a changed Unity layout should not break the build, but it must not
                // pass silently either, or a dev build would fail later with an opaque WebView error.
                Debug.LogWarning(
                    $"[AndroidCleartext] No manifest at {manifestPath} — cleartext NOT enabled. " +
                    "If the in-app player panel shows ERR_CLEARTEXT_NOT_PERMITTED, this is why.");
                return;
            }

            var doc = new XmlDocument();
            doc.Load(manifestPath);

            var application = doc.SelectSingleNode("/manifest/application") as XmlElement;
            if (application == null)
            {
                Debug.LogWarning("[AndroidCleartext] Manifest has no <application> element — skipped.");
                return;
            }

            // Idempotent: a value already set by hand or by another processor is respected rather
            // than fought over.
            var existing = application.GetAttribute("usesCleartextTraffic", AndroidNs);
            if (existing == "true")
            {
                Debug.Log("[AndroidCleartext] Cleartext already enabled in the generated manifest.");
                return;
            }

            application.SetAttribute("usesCleartextTraffic", AndroidNs, "true");
            doc.Save(manifestPath);

            Debug.LogWarning(
                "[AndroidCleartext] DEVELOPMENT build — cleartext HTTP ENABLED so the in-app " +
                "player panel can load a LAN web client over plain http. A release build does NOT " +
                "get this.");
        }
    }
}
#endif
