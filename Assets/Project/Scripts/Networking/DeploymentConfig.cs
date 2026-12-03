using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace Salem.Networking
{
    /// <summary>
    /// Where this host build points: the relay it connects to, and the web-client URL it prints on
    /// the TV for players to type.
    ///
    /// 🔴 WHY THIS IS NOT JUST INSPECTOR FIELDS. Both values are deployment-specific, and a
    /// serialized field is baked into the scene at build time — so a standalone host would be
    /// permanently pointed at whatever was in the Inspector the day it was built, and moving between
    /// a LAN dev server and production would mean a rebuild. Worse for the client URL: it lived in
    /// TWO separate fields (HostLobbyPanel.baseUrl and HostHeader.displayUrl) that had to be edited
    /// by hand in step with each other, and nothing stopped the lobby and the in-game header from
    /// printing different addresses.
    ///
    /// Precedence for both, most specific first:
    ///   1. a command-line argument   (how you launch a built DESKTOP host)
    ///   2. an on-device config file  (DEVELOPMENT BUILDS ONLY — the only tier Android can use)
    ///   3. an environment variable
    ///   4. the Inspector value       (the fallback, and what the Editor normally uses)
    /// </summary>
    public static class DeploymentConfig
    {
        /// <summary>`-server wss://relay.example.com` — the relay this host connects to.</summary>
        public const string ServerArg = "-server";
        public const string ServerEnv = "SALEM_SERVER_URL";

        /// <summary>`-clienturl https://game.example.com` — the web client's BASE url (no path).
        /// The lobby appends /join and /display; the header appends /join.</summary>
        public const string ClientArg = "-clienturl";
        public const string ClientEnv = "SALEM_CLIENT_URL";

        /// <summary>The launch-time override for a setting, or null when none was supplied.</summary>
        public static string Override(string argName, string envName)
        {
            var args = Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length - 1; i++)
            {
                if (args[i] == argName && !string.IsNullOrWhiteSpace(args[i + 1]))
                    return args[i + 1].Trim();
            }

            var fromFile = FromConfigFile(envName);
            if (fromFile != null) return fromFile;

            var fromEnv = Environment.GetEnvironmentVariable(envName);
            return string.IsNullOrWhiteSpace(fromEnv) ? null : fromEnv.Trim();
        }

        // ─── Device config file (development builds only) ──────────

        /// <summary>
        /// The file a device build reads its overrides from, in
        /// <see cref="Application.persistentDataPath"/>. Lines are `KEY=value`, using the same keys
        /// as the environment variables; `#` starts a comment.
        ///
        /// 🔴 WHY A FILE EXISTS AT ALL. On Android **neither** of the other two tiers is reachable:
        /// there is no command line to pass `-server` on, and no shell to export `SALEM_SERVER_URL`
        /// in. Without this, pointing a phone at a LAN relay would mean editing the Inspector value
        /// and rebuilding — a 25-minute IL2CPP build to change one string, and a scene edit that
        /// could easily be committed by accident and ship a dev URL to players.
        ///
        /// ⛔ DEVELOPMENT BUILDS ONLY, and that gate is a security boundary, not tidiness. The relay
        /// carries every player's `private_state` — their tryal cards and role — so a file that
        /// redirects the host to an arbitrary relay is a way to read the whole table's secrets. In a
        /// release APK this method does not exist, so the file is inert no matter who writes it.
        /// </summary>
        public const string ConfigFileName = "salem-config.txt";

#if DEVELOPMENT_BUILD || UNITY_EDITOR
        private static Dictionary<string, string> configFile;

        private static string FromConfigFile(string key)
        {
            if (configFile == null)
            {
                configFile = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                try
                {
                    var path = Path.Combine(Application.persistentDataPath, ConfigFileName);
                    if (File.Exists(path))
                    {
                        foreach (var raw in File.ReadAllLines(path))
                        {
                            var line = raw.Trim();
                            if (line.Length == 0 || line[0] == '#') continue;

                            int eq = line.IndexOf('=');
                            if (eq <= 0) continue;

                            var k = line.Substring(0, eq).Trim();
                            var v = line.Substring(eq + 1).Trim();
                            if (k.Length > 0 && v.Length > 0) configFile[k] = v;
                        }
                        // Logged loudly: a host silently pointed somewhere unexpected is far harder
                        // to diagnose than one that says where it is going.
                        Debug.LogWarning(
                            $"[DeploymentConfig] Using on-device overrides from {path} " +
                            $"({configFile.Count} setting(s)). Development builds only.");
                    }
                }
                catch (Exception e)
                {
                    // Never fatal: a malformed or unreadable file falls through to the normal
                    // precedence rather than stopping the host from starting.
                    Debug.LogWarning($"[DeploymentConfig] Could not read {ConfigFileName}: {e.Message}");
                }
            }

            return configFile.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value)
                ? value.Trim()
                : null;
        }
#else
        private static string FromConfigFile(string key) => null;
#endif

        /// <summary>The relay URL override, or null to use the Inspector fallback.</summary>
        public static string ServerUrlOverride() => Override(ServerArg, ServerEnv);

        /// <summary>
        /// The web-client base URL override, or null to use the Inspector fallback.
        /// Trailing slashes are trimmed so callers can append "/join" without doubling it.
        /// </summary>
        public static string ClientBaseUrlOverride()
        {
            var url = Override(ClientArg, ClientEnv);
            return url?.TrimEnd('/');
        }
    }
}
