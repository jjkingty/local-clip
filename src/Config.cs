using System;
using System.Collections.Generic;
using System.IO;
using System.Web.Script.Serialization;

namespace LocalClip
{
    public sealed class HotkeyConfig
    {
        public List<string> modifiers { get; set; }
        public string key { get; set; }
        public int rolloverMs { get; set; }
        public int cooldownMs { get; set; }

        public HotkeyConfig()
        {
            modifiers = new List<string> { "Ctrl", "Alt" };
            key = "F10";
            rolloverMs = 400;
            cooldownMs = 3000;
        }
    }

    public sealed class ObsConfig
    {
        public string exePath { get; set; }
        public string profile { get; set; }
        public string collection { get; set; }
        public string clipsDir { get; set; }
        public string wsHost { get; set; }
        public int wsPort { get; set; }
        public bool autoStartForGames { get; set; }
        public int watcherIntervalSeconds { get; set; }
        public int exitGraceSeconds { get; set; }

        public ObsConfig()
        {
            exePath = @"C:\Program Files\obs-studio\bin\64bit\obs64.exe";
            profile = "Replay";
            collection = "Replay";
            clipsDir = string.Empty;
            wsHost = "127.0.0.1";
            wsPort = 0;
            autoStartForGames = true;
            watcherIntervalSeconds = 10;
            exitGraceSeconds = 30;
        }
    }

    public sealed class NotificationConfig
    {
        public bool sound { get; set; }
        public bool balloon { get; set; }

        public NotificationConfig()
        {
            sound = true;
            balloon = true;
        }
    }

    public sealed class AppConfig
    {
        public HotkeyConfig hotkey { get; set; }
        public List<string> deviceFilter { get; set; }
        public ObsConfig obs { get; set; }
        public NotificationConfig notifications { get; set; }

        public AppConfig()
        {
            hotkey = new HotkeyConfig();
            deviceFilter = new List<string>();
            obs = new ObsConfig();
            notifications = new NotificationConfig();
        }

        public static string DefaultConfigPath
        {
            get { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "config.json"); }
        }

        public string ResolvedClipsDir
        {
            get
            {
                if (obs != null && !string.IsNullOrWhiteSpace(obs.clipsDir))
                    return Environment.ExpandEnvironmentVariables(obs.clipsDir);

                return Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.MyVideos),
                    "Clips");
            }
        }

        public static AppConfig LoadOrCreate(string path = null)
        {
            string target = string.IsNullOrWhiteSpace(path) ? DefaultConfigPath : path;
            var serializer = new JavaScriptSerializer();

            if (!File.Exists(target))
            {
                var def = new AppConfig();
                TrySaveDefault(target);
                return def;
            }

            try
            {
                string json = File.ReadAllText(target);
                var cfg = serializer.Deserialize<AppConfig>(json);
                if (cfg == null) return new AppConfig();
                if (cfg.hotkey == null) cfg.hotkey = new HotkeyConfig();
                if (cfg.hotkey.modifiers == null) cfg.hotkey.modifiers = new List<string>();
                if (cfg.deviceFilter == null) cfg.deviceFilter = new List<string>();
                if (cfg.obs == null) cfg.obs = new ObsConfig();
                if (cfg.notifications == null) cfg.notifications = new NotificationConfig();
                if (cfg.obs.watcherIntervalSeconds < 2) cfg.obs.watcherIntervalSeconds = 10;
                if (cfg.obs.exitGraceSeconds < 0) cfg.obs.exitGraceSeconds = 30;
                if (cfg.hotkey.cooldownMs < 0) cfg.hotkey.cooldownMs = 3000;
                if (cfg.hotkey.rolloverMs < 0) cfg.hotkey.rolloverMs = 400;
                return cfg;
            }
            catch
            {
                return new AppConfig();
            }
        }

        private static void TrySaveDefault(string target)
        {
            try
            {
                string example = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "config.example.json");
                if (File.Exists(example))
                {
                    File.Copy(example, target, false);
                    return;
                }

                string defaultJson =
                    "{\r\n" +
                    "  \"hotkey\": {\r\n" +
                    "    \"modifiers\": [\"Ctrl\", \"Alt\"],\r\n" +
                    "    \"key\": \"F10\",\r\n" +
                    "    \"rolloverMs\": 400,\r\n" +
                    "    \"cooldownMs\": 3000\r\n" +
                    "  },\r\n" +
                    "  \"deviceFilter\": [],\r\n" +
                    "  \"obs\": {\r\n" +
                    "    \"exePath\": \"C:\\\\Program Files\\\\obs-studio\\\\bin\\\\64bit\\\\obs64.exe\",\r\n" +
                    "    \"profile\": \"Replay\",\r\n" +
                    "    \"collection\": \"Replay\",\r\n" +
                    "    \"clipsDir\": \"\",\r\n" +
                    "    \"wsHost\": \"127.0.0.1\",\r\n" +
                    "    \"wsPort\": 0,\r\n" +
                    "    \"autoStartForGames\": true,\r\n" +
                    "    \"watcherIntervalSeconds\": 10,\r\n" +
                    "    \"exitGraceSeconds\": 30\r\n" +
                    "  },\r\n" +
                    "  \"notifications\": {\r\n" +
                    "    \"sound\": true,\r\n" +
                    "    \"balloon\": true\r\n" +
                    "  }\r\n" +
                    "}\r\n";
                File.WriteAllText(target, defaultJson);
            }
            catch
            {
            }
        }
    }
}
