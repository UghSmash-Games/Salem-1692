// EDITOR-ONLY. Lives in Assets/Project/Scripts/Editor/ — Unity's special "Editor" folder rule puts
// this in Assembly-CSharp-Editor, so it is never in a player build.
//
// Android host build: the settings, and a one-click debug APK.
//
// 🔴 WHY THE SETTINGS ARE CODE AND NOT A CHECKLIST. Every value here is a field in
// ProjectSettings.asset, which Unity holds in memory and REWRITES ON EXIT — so editing that file
// underneath a running Editor is silently reverted (the same trap documented for
// scripts/set-version.mjs). Applying them through PlayerSettings instead works with the Editor open,
// is reviewable in a diff, and cannot drift from the build that consumes it, because
// BuildAndroidDebug calls ConfigureAndroid first rather than trusting whoever clicked last.

using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Build;
using UnityEngine;

namespace Salem.EditorTools
{
    /// <summary>
    /// Configures the Android player settings for the Salem host, and builds a debug APK.
    ///
    /// ⚠ Menu path is <c>Tools/Salem/Android/…</c>, matching the existing
    /// <see cref="HostCardSpriteRegistryPopulator"/> rather than adding a second top-level menu —
    /// one home for Salem tooling.
    /// </summary>
    public static class AndroidHostBuild
    {
        /// <summary>Android application id. PC is untouched and keeps its own Standalone id.</summary>
        private const string AndroidApplicationId = "com.ughsmashgames.salem1692";

        /// <summary>
        /// Google Play requires **API 36 (Android 16)** for new apps and updates as of
        /// 31 August 2026; existing apps need 35 to stay visible on newer devices.
        ///
        /// Cast from an int on purpose: the named <c>AndroidSdkVersions</c> member for a given level
        /// only exists in Editor versions that shipped after it, and a hard reference would stop
        /// this file compiling on an older Unity. The level still has to be INSTALLED in the Android
        /// SDK for a build to succeed — that is a tooling install, not a code change.
        ///
        /// ⚠ Only binding if you ship through Play. A sideloaded APK or an itch.io build has no
        /// target-API requirement at all, which for a local-group party game is a legitimate route.
        /// </summary>
        private const int PlayTargetSdk = 36;

        /// <summary>
        /// The one scene the host needs. Named explicitly rather than read from
        /// <see cref="EditorBuildSettings.scenes"/> because that list does not contain it and has
        /// every entry disabled — a build driven from it would ship no scenes at all. One scene is
        /// genuinely enough: the splash, title and system menu are code-built DontDestroyOnLoad
        /// overlays, not scenes.
        /// </summary>
        private const string HostScene = "Assets/Project/Scenes/Game/Networked_Game.unity";

        private const string OutputDir = "Builds/Android";
        private const string ApkName = "Salem1692-debug.apk";

        // ─── Settings ─────────────────────────────────────────────

        [MenuItem("Tools/Salem/Android/Configure Android Settings")]
        public static void ConfigureAndroid()
        {
            var android = NamedBuildTarget.Android;

            // Android only. Standalone keeps whatever it has, so the PC build is unaffected.
            PlayerSettings.SetApplicationIdentifier(android, AndroidApplicationId);

            PlayerSettings.SetScriptingBackend(android, ScriptingImplementation.IL2CPP);
            // ARM64 alone. ARMv7 doubles IL2CPP build time and 64-bit has been required on Play
            // since 2019; add it only if a specific old device turns up.
            PlayerSettings.Android.targetArchitectures = AndroidArchitecture.ARM64;

            // Landscape, both ways round, so the host can be set down either way.
            //
            // ⚠ These four flags are NOT per-platform — they are shared player settings. Harmless
            // for the PC host (a desktop window ignores autorotation) but worth knowing before
            // adding a portrait phone target later.
            PlayerSettings.defaultInterfaceOrientation = UIOrientation.AutoRotation;
            PlayerSettings.allowedAutorotateToLandscapeLeft = true;
            PlayerSettings.allowedAutorotateToLandscapeRight = true;
            PlayerSettings.allowedAutorotateToPortrait = false;
            PlayerSettings.allowedAutorotateToPortraitUpsideDown = false;

            // The host is useless without the relay, so ask for the permission outright rather than
            // relying on Unity inferring it from the build.
            PlayerSettings.Android.forceInternetPermission = true;

            PlayerSettings.Android.targetSdkVersion = (AndroidSdkVersions)PlayTargetSdk;

            // Not touched, deliberately: minSdkVersion (whatever the project already allows),
            // keystore settings (never in version control), and the bundle version code, which
            // belongs to the release process rather than a per-build toggle.

            AssetDatabase.SaveAssets();

            Debug.Log(
                "[AndroidHostBuild] Android settings applied:\n" +
                $"  application id      {PlayerSettings.GetApplicationIdentifier(android)}\n" +
                $"  scripting backend   {PlayerSettings.GetScriptingBackend(android)}\n" +
                $"  architectures       {PlayerSettings.Android.targetArchitectures}\n" +
                $"  target SDK          {(int)PlayerSettings.Android.targetSdkVersion} " +
                $"(requested {PlayTargetSdk})\n" +
                $"  min SDK             {(int)PlayerSettings.Android.minSdkVersion} (unchanged)\n" +
                $"  internet permission {PlayerSettings.Android.forceInternetPermission}\n" +
                "  orientation         landscape left + right only");

            // Said out loud rather than left to a build failure: the cast above sets the field even
            // when the Editor cannot deliver it.
            if ((int)PlayerSettings.Android.targetSdkVersion != PlayTargetSdk)
            {
                Debug.LogWarning(
                    $"[AndroidHostBuild] Target SDK did not take ({(int)PlayerSettings.Android.targetSdkVersion} " +
                    $"instead of {PlayTargetSdk}). This Editor or its Android SDK does not have that " +
                    "platform. Install it via Android Studio's SDK Manager, or Unity Hub's Android " +
                    "module, before shipping to Google Play.");
            }
        }

        // ─── Build ────────────────────────────────────────────────

        [MenuItem("Tools/Salem/Android/Build Android (debug APK)")]
        public static void BuildAndroidDebug()
        {
            // Checked first, because without the module BuildPipeline fails with an error that does
            // not name the actual cause.
            if (!BuildPipeline.IsBuildTargetSupported(BuildTargetGroup.Android, BuildTarget.Android))
            {
                Fail("Android Build Support is not installed",
                     "This Editor has no Android module, so it cannot build an APK.\n\n" +
                     "Install it with:  unity install-modules --editor-version <ver> --module android " +
                     "--child-modules\n(or Unity Hub ▸ Installs ▸ Add modules ▸ Android Build " +
                     "Support, with the OpenJDK and Android SDK & NDK Tools sub-items).\n\n" +
                     "Nothing has been changed.");
                return;
            }

            if (!File.Exists(HostScene))
            {
                Fail("Host scene missing",
                     $"Expected the host scene at:\n{HostScene}\n\nNothing has been built.");
                return;
            }

            ConfigureAndroid();

            // An APK, not an App Bundle: this is for sideloading onto a test device, and a .aab
            // cannot be installed directly.
            EditorUserBuildSettings.buildAppBundle = false;

            // 🔴 BuildOptions.Development does NOT set this, and that cost a build on 2026-12-02.
            // They are two separate pieces of state: the BuildOptions flag below genuinely produces a
            // debuggable development player (verified — the APK manifest carries android:debuggable),
            // while EditorUserBuildSettings.development is the Editor's own toggle and stayed false.
            // Anything that has to ASK whether this is a development build can only see the latter,
            // so a build post-processor read "release" while building a development APK and skipped
            // the dev-only cleartext patch. Setting it here makes the two agree, and makes the
            // Editor's Build Profiles window show the truth about what this menu item does.
            EditorUserBuildSettings.development = true;

            Directory.CreateDirectory(OutputDir);
            var outputPath = Path.Combine(OutputDir, ApkName);

            var options = new BuildPlayerOptions
            {
                scenes = new[] { HostScene },
                locationPathName = outputPath,
                target = BuildTarget.Android,
                // Development: enables the DEVELOPMENT_BUILD define, which is what makes the
                // deliberate socket drop (NetworkManager, F9) available for the reconnection test.
                // A release build has neither.
                options = BuildOptions.Development | BuildOptions.AllowDebugging,
            };

            var report = BuildPipeline.BuildPlayer(options);
            var summary = report.summary;

            if (summary.result == UnityEditor.Build.Reporting.BuildResult.Succeeded)
            {
                // The size is read off DISK, not from summary.totalSize. On Android those differ by
                // more than an order of magnitude — totalSize counts the uncompressed build output
                // (it reported 1337 MB for a 91 MB APK), and the number anyone cares about is what
                // actually has to reach a phone.
                long apkBytes = File.Exists(outputPath) ? new FileInfo(outputPath).Length : 0L;

                Debug.Log(
                    $"[AndroidHostBuild] APK built: {Path.GetFullPath(outputPath)}\n" +
                    $"  apk size  {apkBytes / (1024f * 1024f):0.0} MB on disk " +
                    $"({summary.totalSize / (1024 * 1024)} MB uncompressed)\n" +
                    $"  duration  {summary.totalTime:mm\\:ss}\n" +
                    "Install with: adb install -r \"" + outputPath + "\"");
            }
            else
            {
                var errors = report.steps
                    .SelectMany(s => s.messages)
                    .Where(m => m.type == LogType.Error || m.type == LogType.Exception)
                    .Select(m => m.content)
                    .Take(5);

                Fail($"Build {summary.result} with {summary.totalErrors} error(s)",
                     string.Join("\n", errors));
            }
        }

        /// <summary>
        /// Reports a failure in whichever way the caller can actually see.
        ///
        /// 🔴 THE BATCHMODE EXIT CODE IS THE POINT. The first version of this only called
        /// <c>Debug.LogError</c>, and because Unity was launched with <c>-quit</c> the process still
        /// exited **0** — so a build that failed with eight compiler errors and produced no APK
        /// looked exactly like a success to anything reading the exit code, including CI. A failure
        /// that reports itself as a pass is worse than a failure.
        ///
        /// <c>EditorUtility.DisplayDialog</c> is deliberately NOT used in batchmode: there is nobody
        /// to click it, and a modal in a headless run is a hang rather than a message.
        /// </summary>
        private static void Fail(string title, string detail)
        {
            Debug.LogError($"[AndroidHostBuild] {title}\n{detail}");

            if (Application.isBatchMode) EditorApplication.Exit(1);
            else EditorUtility.DisplayDialog(title, detail, "OK");
        }
    }
}
