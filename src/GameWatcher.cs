using System;
using System.Collections.Generic;
using System.IO;

namespace LocalClip
{
    public enum WatcherAction
    {
        None = 0,
        LaunchObs = 1,
        StopObs = 2
    }

    public sealed class WatcherDecision
    {
        public WatcherAction Action { get; set; }
        public string MatchedGame { get; set; }

        public static WatcherDecision None(string matchedGame = null)
        {
            return new WatcherDecision { Action = WatcherAction.None, MatchedGame = matchedGame };
        }
    }

    public sealed class GameWatcher
    {
        private readonly TimeSpan _gracePeriod;
        private readonly HashSet<string> _watchedGames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly string _gamesFilePath;
        private DateTime _gamesFileLastWriteUtc = DateTime.MinValue;

        private bool _obsAutoStarted;
        private bool _suppressAutoStartUntilNoGames;
        private DateTime? _noGamesSinceUtc;
        private string _activeGameName;

        public GameWatcher(string gamesFilePath, TimeSpan gracePeriod)
        {
            _gamesFilePath = gamesFilePath;
            _gracePeriod = gracePeriod;
            ReloadGamesFileIfNeeded(true);
        }

        public static string DefaultGamesFilePath
        {
            get { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "games.txt"); }
        }

        public bool ObsAutoStarted { get { return _obsAutoStarted; } }
        public int WatchedCount { get { return _watchedGames.Count; } }
        public string GamesFilePath { get { return _gamesFilePath; } }

        public void SetGames(IEnumerable<string> processNames)
        {
            _watchedGames.Clear();
            if (processNames == null) return;
            foreach (string raw in processNames)
            {
                string norm = NormalizeProcessName(raw);
                if (!string.IsNullOrEmpty(norm))
                    _watchedGames.Add(norm);
            }
        }

        public static IEnumerable<string> ParseGamesText(string content)
        {
            if (string.IsNullOrEmpty(content)) yield break;
            using (var reader = new StringReader(content))
            {
                string line;
                while ((line = reader.ReadLine()) != null)
                {
                    string trimmed = line.Trim();
                    if (trimmed.Length == 0 || trimmed.StartsWith("#") || trimmed.StartsWith(";"))
                        continue;
                    string norm = NormalizeProcessName(trimmed);
                    if (!string.IsNullOrEmpty(norm))
                        yield return norm;
                }
            }
        }

        public static string NormalizeProcessName(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
            string name = raw.Trim();
            if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                name = name.Substring(0, name.Length - 4);
            return name.Trim();
        }

        public bool ReloadGamesFileIfNeeded(bool force = false)
        {
            if (string.IsNullOrEmpty(_gamesFilePath) || !File.Exists(_gamesFilePath))
                return false;
            try
            {
                DateTime writeUtc = File.GetLastWriteTimeUtc(_gamesFilePath);
                if (!force && writeUtc == _gamesFileLastWriteUtc)
                    return false;
                SetGames(ParseGamesText(File.ReadAllText(_gamesFilePath)));
                _gamesFileLastWriteUtc = writeUtc;
                return true;
            }
            catch
            {
                return false;
            }
        }

        public string FindWatchedGame(IEnumerable<string> runningProcessNames)
        {
            if (runningProcessNames == null || _watchedGames.Count == 0)
                return null;
            foreach (string proc in runningProcessNames)
            {
                string norm = NormalizeProcessName(proc);
                if (!string.IsNullOrEmpty(norm) && _watchedGames.Contains(norm))
                    return norm;
            }
            return null;
        }

        public WatcherDecision Evaluate(IEnumerable<string> runningProcessNames, bool obsRunning, DateTime nowUtc)
        {
            string matched = FindWatchedGame(runningProcessNames);

            if (!string.IsNullOrEmpty(matched))
            {
                _noGamesSinceUtc = null;
                _activeGameName = matched;

                if (!obsRunning && !_suppressAutoStartUntilNoGames)
                {
                    _obsAutoStarted = true;
                    return new WatcherDecision { Action = WatcherAction.LaunchObs, MatchedGame = matched };
                }

                return WatcherDecision.None(matched);
            }

            _activeGameName = null;
            _suppressAutoStartUntilNoGames = false;

            if (!_obsAutoStarted)
            {
                _noGamesSinceUtc = null;
                return WatcherDecision.None();
            }

            if (!obsRunning)
            {
                _obsAutoStarted = false;
                _noGamesSinceUtc = null;
                return WatcherDecision.None();
            }

            if (!_noGamesSinceUtc.HasValue)
            {
                _noGamesSinceUtc = nowUtc;
                return WatcherDecision.None();
            }

            if ((nowUtc - _noGamesSinceUtc.Value) >= _gracePeriod)
            {
                _obsAutoStarted = false;
                _noGamesSinceUtc = null;
                return new WatcherDecision { Action = WatcherAction.StopObs, MatchedGame = null };
            }

            return WatcherDecision.None();
        }

        public void NotifyManualObsStart()
        {
            _obsAutoStarted = false;
            _noGamesSinceUtc = null;
            _suppressAutoStartUntilNoGames = false;
        }

        public void NotifyManualObsStop()
        {
            _obsAutoStarted = false;
            _noGamesSinceUtc = null;
            if (!string.IsNullOrEmpty(_activeGameName))
                _suppressAutoStartUntilNoGames = true;
        }

        public void NotifyAutoLaunchFailed()
        {
            _obsAutoStarted = false;
        }
    }
}
