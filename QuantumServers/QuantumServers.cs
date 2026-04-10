using MelonLoader;
using MelonLoader.Utils;
using System.IO;
using System.Text.Json;
using UnityEngine;

[assembly: MelonInfo(typeof(TexasSizedServerProbe.ServerSpeedBoost), "Quantum Servers", "2.3.0", "Big Texas Jerky")]
[assembly: MelonGame(null, "Data Center")]

namespace TexasSizedServerProbe
{
    public class ServerSpeedBoost : MelonMod
    {
        private static string ModFolder => Path.Combine(MelonEnvironment.ModsDirectory, "QuantumServers");
        private static string ConfigPath => Path.Combine(ModFolder, "config.json");
        private static string ReadmePath => Path.Combine(ModFolder, "README.txt");

        private RootConfig _rootConfig = new RootConfig();
        private float _elapsed = 0f;
        private bool _firstScanLogged = false;
        private int _lastMatchedCount = -1;
        private float _lastReloadCheck = 0f;
        private System.DateTime _lastConfigWriteTimeUtc = System.DateTime.MinValue;
        private bool _quantumJokeShown = false;

        private string _popupMessage = string.Empty;
        private float _popupUntilTime = 0f;

        // Returns the combined scan interval (minimum across all profiles)
        private float ScanIntervalSeconds =>
            System.Math.Min(_rootConfig.small.ScanIntervalSeconds, _rootConfig.large.ScanIntervalSeconds);

        public override void OnInitializeMelon()
        {
            EnsureFilesExist();
            LoadConfig();

            MelonLogger.Msg("Quantum Servers loaded.");
            MelonLogger.Msg($"Config path: {ConfigPath}");
            MelonLogger.Msg($"[small] Targeting {_rootConfig.small.TargetSizeU}U servers.");
            MelonLogger.Msg($"[large] Targeting {_rootConfig.large.TargetSizeU}U servers.");
            MelonLogger.Msg($"Scan interval: {ScanIntervalSeconds:0.##} seconds");
            MelonLogger.Msg("Config auto-reload is enabled when config.json changes.");
        }

        public override void OnUpdate()
        {
            _lastReloadCheck += Time.deltaTime;
            if (_lastReloadCheck >= 2.0f)
            {
                _lastReloadCheck = 0f;
                TryHotReloadIfChanged();
            }

            _elapsed += Time.deltaTime;
            if (_elapsed < ScanIntervalSeconds)
                return;

            _elapsed = 0f;
            ApplyBoostToServers();
        }

        public override void OnGUI()
        {
            if (Time.unscaledTime > _popupUntilTime)
                return;

            float width = 620f;
            float height = 95f;

            Rect rect = new Rect(
                (Screen.width - width) * 0.5f,
                35f,
                width,
                height);

            Rect textRect = new Rect(
                rect.x + 12f,
                rect.y + 12f,
                rect.width - 24f,
                rect.height - 24f);

            UnityEngine.GUI.Box(rect, "");
            UnityEngine.GUI.Label(textRect, _popupMessage);
        }

        private void ApplyBoostToServers()
        {
            int scanned = 0;
            int matched = 0;
            int changed = 0;

            Il2Cpp.Server[] servers = Resources.FindObjectsOfTypeAll<Il2Cpp.Server>();
            if (servers == null || servers.Length == 0)
            {
                if (!_firstScanLogged)
                {
                    MelonLogger.Warning("No Il2Cpp.Server instances found yet.");
                    _firstScanLogged = true;
                }

                return;
            }

            foreach (Il2Cpp.Server server in servers)
            {
                if (server == null)
                    continue;

                scanned++;

                int sizeInU;
                try
                {
                    sizeInU = server.sizeInU;
                }
                catch
                {
                    continue;
                }

                // Match against small or large profile
                ModConfig profile = null;
                if (sizeInU == _rootConfig.small.TargetSizeU)
                    profile = _rootConfig.small;
                else if (sizeInU == _rootConfig.large.TargetSizeU)
                    profile = _rootConfig.large;

                if (profile == null)
                    continue;

                matched++;

                string goName = SafeName(server);
                float targetSpeed = GetTargetSpeed(goName, profile);

                bool serverChanged = false;

                try
                {
                    if (!NearlyEqual(server.maxProcessingSpeed, targetSpeed))
                    {
                        server.maxProcessingSpeed = targetSpeed;
                        serverChanged = true;
                    }
                }
                catch { }

                try
                {
                    if (profile.ForceCurrentProcessingSpeed && !NearlyEqual(server.currentProcessingSpeed, targetSpeed))
                    {
                        server.currentProcessingSpeed = targetSpeed;
                        serverChanged = true;
                    }
                }
                catch { }

                try
                {
                    if (profile.ForcePreviousProcessingSpeed && !NearlyEqual(server.previousProcessingSpeed, targetSpeed))
                    {
                        server.previousProcessingSpeed = targetSpeed;
                        serverChanged = true;
                    }
                }
                catch { }

                if (serverChanged && profile.LogEachChangedServer)
                {
                    MelonLogger.Msg(
                        $"Boosted {sizeInU}U server: {goName} | targetSpeed={targetSpeed:0.####} | uid={SafeInt(() => server.uid)} | rackPositionUID={SafeInt(() => server.rackPositionUID)}");
                    changed++;
                }
                else if (serverChanged)
                {
                    changed++;
                }
            }

            bool logSmall = _rootConfig.small.LogScanSummary;
            bool logLarge = _rootConfig.large.LogScanSummary;

            if (!_firstScanLogged || matched != _lastMatchedCount || changed > 0 || logSmall || logLarge)
            {
                MelonLogger.Msg(
                    $"Quantum Servers scan complete | scanned={scanned} | matched={matched} | changed={changed}");
                _firstScanLogged = true;
                _lastMatchedCount = matched;
            }
        }

        private float GetTargetSpeed(string goName, ModConfig profile)
        {
            string n = (goName ?? string.Empty).ToLowerInvariant();

            if (n.Contains("purple") || n.Contains("pink"))
                return SanitizeSpeed(profile.PurpleSpeed);

            if (n.Contains("blue"))
                return SanitizeSpeed(profile.BlueSpeed);

            if (n.Contains("yellow"))
                return SanitizeSpeed(profile.YellowSpeed);

            if (n.Contains("green"))
                return SanitizeSpeed(profile.GreenSpeed);

            return SanitizeSpeed(profile.DefaultSpeed);
        }

        private void EnsureFilesExist()
        {
            Directory.CreateDirectory(ModFolder);

            if (!File.Exists(ConfigPath))
            {
                RootConfig defaultConfig = RootConfig.CreateDefault();
                string json = JsonSerializer.Serialize(defaultConfig, new JsonSerializerOptions
                {
                    WriteIndented = true
                });

                File.WriteAllText(ConfigPath, json);
            }

            if (!File.Exists(ReadmePath))
            {
                File.WriteAllText(ReadmePath, GetReadmeText());
            }
        }

        private void LoadConfig()
        {
            try
            {
                if (!File.Exists(ConfigPath))
                    EnsureFilesExist();

                string json = File.ReadAllText(ConfigPath);
                RootConfig loaded = JsonSerializer.Deserialize<RootConfig>(json);

                if (loaded == null || loaded.small == null || loaded.large == null)
                {
                    MelonLogger.Warning("Config was empty or invalid. Using defaults.");
                    _rootConfig = RootConfig.CreateDefault();
                }
                else
                {
                    _rootConfig = loaded;
                }

                ApplyConfigSafety();
                _lastConfigWriteTimeUtc = File.GetLastWriteTimeUtc(ConfigPath);

                MelonLogger.Msg("Quantum Servers config loaded successfully.");
                MelonLogger.Msg($"[small] TargetSizeU={_rootConfig.small.TargetSizeU} | Purple={_rootConfig.small.PurpleSpeed:0.####} | Blue={_rootConfig.small.BlueSpeed:0.####} | Yellow={_rootConfig.small.YellowSpeed:0.####} | Green={_rootConfig.small.GreenSpeed:0.####} | Default={_rootConfig.small.DefaultSpeed:0.####}");
                MelonLogger.Msg($"[large] TargetSizeU={_rootConfig.large.TargetSizeU} | Purple={_rootConfig.large.PurpleSpeed:0.####} | Blue={_rootConfig.large.BlueSpeed:0.####} | Yellow={_rootConfig.large.YellowSpeed:0.####} | Green={_rootConfig.large.GreenSpeed:0.####} | Default={_rootConfig.large.DefaultSpeed:0.####}");

                TryShowQuantumEntanglementEasterEgg();
            }
            catch (System.Exception ex)
            {
                MelonLogger.Error($"Failed to load config. Using safe defaults. Error: {ex.Message}");
                _rootConfig = RootConfig.CreateDefault();
                ApplyConfigSafety();
            }
        }

        private void TryHotReloadIfChanged()
        {
            try
            {
                if (!File.Exists(ConfigPath))
                    return;

                System.DateTime writeTime = File.GetLastWriteTimeUtc(ConfigPath);
                if (writeTime > _lastConfigWriteTimeUtc)
                {
                    LoadConfig();
                    MelonLogger.Msg("Quantum Servers detected config change and reloaded.");
                }
            }
            catch { }
        }

        private void ApplyConfigSafety()
        {
            ApplyProfileSafety(_rootConfig.small);
            ApplyProfileSafety(_rootConfig.large);
        }

        private void ApplyProfileSafety(ModConfig profile)
        {
            if (profile.TargetSizeU <= 0)
                profile.TargetSizeU = 7;

            if (profile.ScanIntervalSeconds < 0.1f)
                profile.ScanIntervalSeconds = 0.1f;

            profile.PurpleSpeed = SanitizeSpeed(profile.PurpleSpeed);
            profile.BlueSpeed = SanitizeSpeed(profile.BlueSpeed);
            profile.YellowSpeed = SanitizeSpeed(profile.YellowSpeed);
            profile.GreenSpeed = SanitizeSpeed(profile.GreenSpeed);
            profile.DefaultSpeed = SanitizeSpeed(profile.DefaultSpeed);
        }

        private void TryShowQuantumEntanglementEasterEgg()
        {
            bool overclockedBeyondReason =
                _rootConfig.small.PurpleSpeed > 1.5f ||
                _rootConfig.small.BlueSpeed > 1.5f ||
                _rootConfig.small.YellowSpeed > 1.5f ||
                _rootConfig.small.GreenSpeed > 1.5f ||
                _rootConfig.small.DefaultSpeed > 1.5f ||
                _rootConfig.large.PurpleSpeed > 1.5f ||
                _rootConfig.large.BlueSpeed > 1.5f ||
                _rootConfig.large.YellowSpeed > 1.5f ||
                _rootConfig.large.GreenSpeed > 1.5f ||
                _rootConfig.large.DefaultSpeed > 1.5f;

            if (!overclockedBeyondReason)
            {
                _quantumJokeShown = false;
                return;
            }

            if (_quantumJokeShown)
                return;

            _quantumJokeShown = true;

            string msg =
                "Quantum anomaly detected.\n" +
                "These servers are now operating so fast they may be communicating through quantum entanglement.\n" +
                "If packets start arriving before you send them, that is now a feature, not a bug. =)\n" +
                "This message will disappear in 30 seconds.";

            MelonLogger.Warning("Quantum anomaly detected.");
            MelonLogger.Warning("These servers are now operating so fast they may be communicating through quantum entanglement.");
            MelonLogger.Warning("If packets start arriving before you send them, that is now a feature, not a bug. =)");
            MelonLogger.Warning("This message will disappear in 30 seconds.");

            ShowPopup(msg, 30f);
        }

        private void ShowPopup(string message, float durationSeconds)
        {
            _popupMessage = message ?? string.Empty;
            _popupUntilTime = Time.unscaledTime + Mathf.Max(1f, durationSeconds);
        }

        private float SanitizeSpeed(float value)
        {
            if (value < 0f) return 0f;
            if (value > 1000f) return 1000f;
            return value;
        }

        private string SafeName(Il2Cpp.Server server)
        {
            try
            {
                if (server.gameObject != null)
                    return server.gameObject.name;
            }
            catch { }

            return "<unknown>";
        }

        private int SafeInt(System.Func<int> getter)
        {
            try { return getter(); }
            catch { return -1; }
        }

        private bool NearlyEqual(float a, float b)
        {
            float diff = a - b;
            if (diff < 0f) diff = -diff;
            return diff < 0.0001f;
        }

        private string GetReadmeText()
        {
            return
@"Quantum Servers
================

What this mod does:
- Supports two server size profiles: ""small"" and ""large""
- Lets you set server speeds per profile and per color in config.json
- Auto-reloads config if you edit and save the file while the game is running
- Something fun happens if you set any value above 1.5

Folder:
Mods\QuantumServers\

Files:
- config.json
- README.txt

Config format:
{
  ""small"": {
    ""TargetSizeU"": 3,
    ""ScanIntervalSeconds"": 2,
    ""PurpleSpeed"": 0.5,
    ...
  },
  ""large"": {
    ""TargetSizeU"": 7,
    ""ScanIntervalSeconds"": 2,
    ""PurpleSpeed"": 2.25,
    ...
  }
}

How to use:
1. Put QuantumServers.dll in your Mods folder
2. Start the game once to generate config.json
3. Open Mods\QuantumServers\config.json
4. Edit the speed values for each profile
5. Save the file
6. Wait a couple seconds for auto-reload

Notes:
- Each profile targets a specific server size (TargetSizeU)
- Higher values may make the game unstable or cause weird display numbers
- If a server color/type is unknown, DefaultSpeed is used";
        }

        // Root object matching { "small": {...}, "large": {...} }
        public class RootConfig
        {
            public ModConfig small { get; set; } = new ModConfig { TargetSizeU = 3, DefaultSpeed = 0.5f, PurpleSpeed = 0.5f, BlueSpeed = 0.5f, YellowSpeed = 0.5f, GreenSpeed = 0.5f };
            public ModConfig large { get; set; } = new ModConfig { TargetSizeU = 7, DefaultSpeed = 2.25f, PurpleSpeed = 2.25f, BlueSpeed = 2.25f, YellowSpeed = 2.25f, GreenSpeed = 2.25f };

            public static RootConfig CreateDefault() => new RootConfig();
        }

        public class ModConfig
        {
            public int TargetSizeU { get; set; } = 7;
            public float ScanIntervalSeconds { get; set; } = 2.0f;

            public float PurpleSpeed { get; set; } = 1.5f;
            public float BlueSpeed { get; set; } = 1.5f;
            public float YellowSpeed { get; set; } = 1.5f;
            public float GreenSpeed { get; set; } = 1.5f;
            public float DefaultSpeed { get; set; } = 1.5f;

            public bool ForceCurrentProcessingSpeed { get; set; } = true;
            public bool ForcePreviousProcessingSpeed { get; set; } = true;

            public bool LogEachChangedServer { get; set; } = false;
            public bool LogScanSummary { get; set; } = false;
        }
    }
}
