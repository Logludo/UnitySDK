using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using UnityEngine;

namespace LogLudo.Internal
{
    internal sealed class LogLudoEnvironmentInfo
    {
        public string Platform = "Unknown";
        public string ClientType = "Desktop";
        public string OsInfo = "Unknown";
        public string DeviceModel = "Unknown";
        public string EngineVersion = "";
        public string AppVersion = "1.0.0";
        public bool IsDebugBuild;
        public bool IsWeb;
    }

    internal interface ILogLudoHost
    {
        long GetUtcUnixSeconds();
        long GetTicksMs();
        long GetTicksUsec();
        string ReadStorage(string suffix);
        bool WriteStorage(string suffix, string content);
        void DeleteStorage(string suffix);
        void LogInfo(string message);
        void LogWarning(string message);
        void SendTelemetryBatch(string url, string jsonBody, Action<bool, int> onComplete);
        void FetchExperiments(string url, Action<bool, int, string> onComplete);
        void ScheduleExperimentTimeout(int timeoutMs, Action onTimeout);
        LogLudoEnvironmentInfo DetectEnvironment();
        bool TryGetTrackedCoords(object target, string planeOverride, out float x, out float y);
        bool IsTargetAlive(object target);
        string GetTargetKey(object target);
        int GetCurrentFps();
        string GetActiveSceneName();
    }

    /// <summary>
    /// Pure C# telemetry engine backing <see cref="LogLudoSDK"/>.
    /// Encapsulates device cohorts, offline queue, crash recovery, spam/dedup guards,
    /// aggregators, funnels, A/B experiments, and SceneLytics path minification.
    /// </summary>
#if UNITY_6000_5_OR_NEWER
    [Unity.Scripting.LifecycleManagement.NoAutoStaticsCleanup]
#endif
    internal sealed class LogLudoCore
    {
        public const string SdkVersion = "unity-1.0.1";
        public const string DefaultApiUrl = "https://api.logludo.com/v0";
        public const string GameIdPlaceholder = "__LOGLUDO_" + "INJECT_GAME_ID_HERE__";
        public const int MaxOfflineEvents = 400;
        public const int MaxBatchSize = 50;
        public const int DefaultTileSize = 3000;

        private static readonly HashSet<string> AllowedCategories = new HashSet<string>(StringComparer.Ordinal)
        {
            "session_start",
            "session_end",
            "error",
            "progression",
            "monetization",
            "gameplay",
            "design",
            "performance",
        };

        private sealed class SpamRecord
        {
            public long LastFrame;
            public int ConsecFrames;
            public long WinStartMs;
            public int WinCount;
            public long WarnedMs;
            public long BlockedUntilMs;
        }

        private sealed class PathCallRecord
        {
            public long LastFrame;
            public int Consec;
            public long WarnedMs;
        }

        private sealed class TrackedPathEntry
        {
            public object Target;
            public readonly List<float[]> Points = new List<float[]>();
            public int MaxLen = 60;
            public string Plane = "";
            public int DeadFrames;
            public float? LastX;
            public float? LastY;
        }

        private sealed class DedupEntry
        {
            public string Key;
            public long TimeMs;
        }

        private sealed class AggregateEntry
        {
            public string Type;
            public double Value;
            public double Sum;
            public int Count;
            public Dictionary<string, int> FrequencyMap;
        }

        private readonly ILogLudoHost _host;

        // Public state
        public bool Initialized { get; private set; }
        public string SessionId { get; private set; } = string.Empty;
        public int Bucket { get; private set; } = 1;
        public int DaysSinceInstall { get; private set; }
        public int SessionCount { get; private set; }
        public int ActiveMask { get; private set; }
        public long FirstOpenDate { get; private set; }
        public long InstallTime { get; private set; }
        public bool IsFirstSessionToday { get; private set; }
        public bool IsDev { get; private set; }
        public bool IsWeb { get; private set; }
        public bool ExperimentsLoaded { get; private set; }

        public readonly List<string> ActiveExperiments = new List<string>();
        public readonly Dictionary<string, bool> ExperimentFlags = new Dictionary<string, bool>(StringComparer.Ordinal);

        public event Action<Dictionary<string, bool>> ExperimentsReady;

        // Settings
        private string _gameId = GameIdPlaceholder;
        private string _apiUrl = DefaultApiUrl;
        private string _gameVersion = "1.0.0";
        private string _logLevel = "info";
        private bool _captureCrashes = true;
        private bool _autoPerformance = true;
        private int _performanceDelayMs = 10000;
        private int _performanceIntervalMs = 60000;
        private bool _captureHotkeysEnabled = true;
        private bool _captureRequireModifier = true;
        private string _capture3dMode = "topdown";
        private int _captureTileSize = DefaultTileSize;
        private bool _autoFlush = true;
        private bool _autoFlushOnSceneChange = false;
        private int _batchLimit = 10;
        private int _flushIntervalMs = 60000;
        private int _dedupWindowMs = 2000;
        private double _defaultExperimentPercentage = 50.0;
        private string _storagePrefix = "logludo";
        private Dictionary<string, object> _sessionStartPayload;
        private bool? _explicitDebug;
        private string _buildType = string.Empty;
        private string _plane3d = "xz";
        private bool _playtestMode;
        private bool _customBatchLimit;
        private bool _customFlushInterval;

        // Runtime queues & guards
        private readonly List<string> _completedFunnelSteps = new List<string>();
        private readonly List<string> _completedFunnelDropoffs = new List<string>();
        private readonly List<Dictionary<string, object>> _eventBuffer = new List<Dictionary<string, object>>();
        private readonly List<string> _bufferRaws = new List<string>();
        private int _pendingBatchCount;
        private bool _isFlushing;
        private bool _flushQueued;
        private bool _flushQueuedForce;
        private bool _offlineDirty;
        private long _retryAfterMs;
        private int _retryBackoffMs;

        private readonly List<DedupEntry> _recentEventHistory = new List<DedupEntry>();
        private const int DedupHistoryLimit = 32;
        private long _dedupWarnedMs = -99999;

        private long _frame;
        private readonly Dictionary<string, SpamRecord> _spamTracker = new Dictionary<string, SpamRecord>(StringComparer.Ordinal);
        private readonly Dictionary<string, PathCallRecord> _pathCallTracker = new Dictionary<string, PathCallRecord>(StringComparer.Ordinal);
        private long _rateWarnedMs = -99999;
        private int _eventsThisSecond;
        private long _lastEventSecond = -1;
        private long _lastFlushMs;
        private long _lastSaveMs;
        private bool _gameIdWarned;
        private long _sessionStartMs;
        private bool _sessionEnded;

        private string _currentSceneName = "main";
        private long _sceneEnterMs;
        private bool _scenePingSent;
        private long _lastPerfPingMs;
        private bool _flushNextSceneEntry;
        private bool _isCapturing;

        private readonly List<Action> _experimentReadyCallbacks = new List<Action>();
        private readonly Dictionary<string, bool> _experimentWarned = new Dictionary<string, bool>(StringComparer.Ordinal);
        private bool _experimentTimeoutScheduled;
        private bool _experimentsFetching;
        private double _configuredSampleRate = 1.0;
        private double _sessionSampleRate = 1.0;
        private bool _isSessionSampled = true;
        private bool _configFetching;

        private readonly Dictionary<string, TrackedPathEntry> _trackedPaths = new Dictionary<string, TrackedPathEntry>(StringComparer.Ordinal);
        private readonly Dictionary<string, string> _activeLinks = new Dictionary<string, string>(StringComparer.Ordinal);
        private int _linkSeq;
        private readonly Dictionary<string, AggregateEntry> _aggregates = new Dictionary<string, AggregateEntry>(StringComparer.Ordinal);
        private string _currentUIScreen = string.Empty;
        private readonly Dictionary<string, int> _uiScreenVisits = new Dictionary<string, int>(StringComparer.Ordinal);
        private readonly HashSet<string> _uiImpressionsSent = new HashSet<string>(StringComparer.Ordinal);
        private readonly Dictionary<string, List<long>> _uiClickHistory = new Dictionary<string, List<long>>(StringComparer.Ordinal);

        private readonly System.Random _rng = new System.Random();

        public LogLudoCore(ILogLudoHost host)
        {
            _host = host ?? throw new ArgumentNullException(nameof(host));
        }

        // Exposed internally for tests & capture orchestration
        internal int EventBufferCount => _eventBuffer.Count;
        internal IReadOnlyList<Dictionary<string, object>> EventBuffer => _eventBuffer;
        internal string StoragePrefix => string.IsNullOrWhiteSpace(_storagePrefix) ? "logludo" : _storagePrefix.Trim();
        internal string GameId => _gameId;
        internal string ApiUrl => _apiUrl;
        internal string GameVersion => _gameVersion;
        internal bool CaptureHotkeysEnabled => _captureHotkeysEnabled;
        internal bool CaptureRequireModifier => _captureRequireModifier;
        internal string Capture3dMode => _capture3dMode;
        internal int CaptureTileSize => _captureTileSize;
        internal bool CaptureCrashes => _captureCrashes;
        internal string Plane3d => _plane3d;
        internal bool PlaytestMode => _playtestMode;
        internal string CurrentSceneName => _currentSceneName;

        internal void SetCapturingState(bool capturing)
        {
            _isCapturing = capturing;
        }

        public static bool IsValidGameId(string gid)
        {
            if (string.IsNullOrWhiteSpace(gid)) return false;
            string trimmed = gid.Trim();
            return trimmed.Length > 0 && !trimmed.Contains("INJECT_GAME_ID");
        }

        public void ApplySettingsAsset(LogLudoSettings settings, string embeddedGameId)
        {
            if (IsValidGameId(embeddedGameId))
            {
                _gameId = embeddedGameId.Trim();
            }

            if (settings == null)
            {
                RefreshRuntimeFlags();
                return;
            }

            if (IsValidGameId(settings.gameId))
            {
                _gameId = settings.gameId.Trim();
            }
            if (!string.IsNullOrWhiteSpace(settings.apiUrl))
            {
                _apiUrl = settings.apiUrl.Trim().TrimEnd('/');
            }
            if (!string.IsNullOrWhiteSpace(settings.logLevel))
            {
                _logLevel = settings.logLevel.Trim();
            }
            _captureCrashes = settings.captureCrashes;
            _autoPerformance = settings.autoPerformance;
            _performanceDelayMs = Math.Max(1000, settings.performanceDelayMs);
            _performanceIntervalMs = Math.Max(0, settings.performanceIntervalMs);
            _captureHotkeysEnabled = settings.captureHotkeysEnabled;
            _captureRequireModifier = settings.captureRequireModifier;
            if (!string.IsNullOrWhiteSpace(settings.capture3dMode))
            {
                _capture3dMode = settings.capture3dMode.Trim();
            }
            _captureTileSize = Math.Max(256, settings.captureTileSize);
            _autoFlush = settings.autoFlush;
            _autoFlushOnSceneChange = settings.autoFlushOnSceneChange;
            if (!string.IsNullOrWhiteSpace(settings.plane3d))
            {
                _plane3d = settings.plane3d.Trim().ToLowerInvariant();
            }
            _defaultExperimentPercentage = ClampDouble(settings.defaultExperimentPercentage, 0.0, 100.0);
            _playtestMode = settings.playtestMode;

            var env = _host.DetectEnvironment();
            if (!string.IsNullOrWhiteSpace(env.AppVersion))
            {
                _gameVersion = env.AppVersion;
            }

            RefreshRuntimeFlags();
        }

        public void Configure(LogLudoOptions options)
        {
            if (options == null) return;

            bool wasConfigured = IsValidGameId(_gameId);

            if (options.GameId != null) _gameId = options.GameId.Trim();
            if (!string.IsNullOrWhiteSpace(options.ApiUrl)) _apiUrl = options.ApiUrl.Trim().TrimEnd('/');
            if (!string.IsNullOrWhiteSpace(options.GameVersion)) _gameVersion = options.GameVersion.Trim();
            if (!string.IsNullOrWhiteSpace(options.LogLevel)) _logLevel = options.LogLevel.Trim();
            if (options.CaptureCrashes.HasValue) _captureCrashes = options.CaptureCrashes.Value;
            if (options.AutoPerformance.HasValue) _autoPerformance = options.AutoPerformance.Value;
            if (options.PerformanceDelayMs.HasValue) _performanceDelayMs = Math.Max(1000, options.PerformanceDelayMs.Value);
            if (options.PerformanceIntervalMs.HasValue) _performanceIntervalMs = Math.Max(0, options.PerformanceIntervalMs.Value);
            if (options.CaptureHotkeysEnabled.HasValue) _captureHotkeysEnabled = options.CaptureHotkeysEnabled.Value;
            if (options.CaptureRequireModifier.HasValue) _captureRequireModifier = options.CaptureRequireModifier.Value;
            if (!string.IsNullOrWhiteSpace(options.Capture3dMode)) _capture3dMode = options.Capture3dMode.Trim();
            if (options.CaptureTileSize.HasValue) _captureTileSize = Math.Max(256, options.CaptureTileSize.Value);
            if (options.AutoFlush.HasValue) _autoFlush = options.AutoFlush.Value;
            if (options.AutoFlushOnSceneChange.HasValue) _autoFlushOnSceneChange = options.AutoFlushOnSceneChange.Value;
            if (options.BatchLimit.HasValue)
            {
                _batchLimit = Math.Max(1, options.BatchLimit.Value);
                _customBatchLimit = true;
            }
            if (options.FlushIntervalMs.HasValue)
            {
                _flushIntervalMs = Math.Max(500, options.FlushIntervalMs.Value);
                _customFlushInterval = true;
            }
            if (options.DedupWindowMs.HasValue) _dedupWindowMs = Math.Max(0, options.DedupWindowMs.Value);
            if (options.DefaultExperimentPercentage.HasValue)
            {
                _defaultExperimentPercentage = ClampDouble(options.DefaultExperimentPercentage.Value, 0.0, 100.0);
            }
            if (!string.IsNullOrWhiteSpace(options.StoragePrefix)) _storagePrefix = options.StoragePrefix.Trim();
            if (options.SessionStartPayload != null) _sessionStartPayload = CloneDictionary(options.SessionStartPayload);
            if (options.BuildType != null) _buildType = options.BuildType.Trim();
            if (options.Debug.HasValue) _explicitDebug = options.Debug.Value;
            if (!string.IsNullOrWhiteSpace(options.Plane3D)) _plane3d = options.Plane3D.Trim().ToLowerInvariant();
            if (options.PlaytestMode.HasValue) _playtestMode = options.PlaytestMode.Value;

            OnPostConfigure(wasConfigured);
        }

        public void Configure(IDictionary<string, object> options)
        {
            if (options == null || options.Count == 0) return;

            bool wasConfigured = IsValidGameId(_gameId);

            foreach (var kvp in options)
            {
                string key = kvp.Key ?? string.Empty;
                object val = kvp.Value;
                switch (key)
                {
                    case "game_id":
                    case "gameId":
                    case "game_ID":
                        if (val != null) _gameId = val.ToString().Trim();
                        break;
                    case "api_url":
                    case "apiUrl":
                        if (val != null && !string.IsNullOrWhiteSpace(val.ToString()))
                            _apiUrl = val.ToString().Trim().TrimEnd('/');
                        break;
                    case "game_version":
                    case "gameVersion":
                    case "appVersion":
                    case "app_version":
                        if (val != null && !string.IsNullOrWhiteSpace(val.ToString()))
                            _gameVersion = val.ToString().Trim();
                        break;
                    case "log_level":
                    case "logLevel":
                        if (val != null && !string.IsNullOrWhiteSpace(val.ToString()))
                            _logLevel = val.ToString().Trim();
                        break;
                    case "capture_crashes":
                    case "captureCrashes":
                        _captureCrashes = ToBool(val, _captureCrashes);
                        break;
                    case "auto_performance":
                    case "autoPerformance":
                        _autoPerformance = ToBool(val, _autoPerformance);
                        break;
                    case "performance_delay_ms":
                    case "performanceDelayMs":
                        _performanceDelayMs = Math.Max(1000, ToInt(val, _performanceDelayMs));
                        break;
                    case "performance_interval_ms":
                    case "performanceIntervalMs":
                        _performanceIntervalMs = Math.Max(0, ToInt(val, _performanceIntervalMs));
                        break;
                    case "capture_hotkeys_enabled":
                    case "captureHotkeysEnabled":
                        _captureHotkeysEnabled = ToBool(val, _captureHotkeysEnabled);
                        break;
                    case "capture_require_modifier":
                    case "captureRequireModifier":
                        _captureRequireModifier = ToBool(val, _captureRequireModifier);
                        break;
                    case "capture_3d_mode":
                    case "capture3dMode":
                        if (val != null && !string.IsNullOrWhiteSpace(val.ToString()))
                            _capture3dMode = val.ToString().Trim();
                        break;
                    case "capture_tile_size":
                    case "captureTileSize":
                        _captureTileSize = Math.Max(256, ToInt(val, _captureTileSize));
                        break;
                    case "auto_flush":
                    case "autoFlush":
                        _autoFlush = ToBool(val, _autoFlush);
                        break;
                    case "auto_flush_on_scene_change":
                    case "autoFlushOnSceneChange":
                    case "autoFlushOnRoomEntry":
                    case "auto_flush_on_room_entry":
                        _autoFlushOnSceneChange = ToBool(val, _autoFlushOnSceneChange);
                        break;
                    case "batch_limit":
                    case "batchLimit":
                        _batchLimit = Math.Max(1, ToInt(val, _batchLimit));
                        _customBatchLimit = true;
                        break;
                    case "flush_interval_ms":
                    case "flushIntervalMs":
                        _flushIntervalMs = Math.Max(500, ToInt(val, _flushIntervalMs));
                        _customFlushInterval = true;
                        break;
                    case "dedup_window_ms":
                    case "dedupWindowMs":
                        _dedupWindowMs = Math.Max(0, ToInt(val, _dedupWindowMs));
                        break;
                    case "default_experiment_percentage":
                    case "defaultExperimentPercentage":
                        _defaultExperimentPercentage = ClampDouble(ToDouble(val, _defaultExperimentPercentage), 0.0, 100.0);
                        break;
                    case "storage_prefix":
                    case "storagePrefix":
                        if (val != null && !string.IsNullOrWhiteSpace(val.ToString()))
                            _storagePrefix = val.ToString().Trim();
                        break;
                    case "session_start_payload":
                    case "sessionStartPayload":
                        if (val is IDictionary<string, object> d)
                            _sessionStartPayload = CloneDictionary(d);
                        break;
                    case "build_type":
                    case "buildType":
                        _buildType = val?.ToString()?.Trim() ?? string.Empty;
                        break;
                    case "debug":
                    case "explicit_debug":
                        if (val is bool b) _explicitDebug = b;
                        break;
                    case "plane_3d":
                    case "plane3d":
                    case "plane3D":
                        if (val != null && !string.IsNullOrWhiteSpace(val.ToString()))
                            _plane3d = val.ToString().Trim().ToLowerInvariant();
                        break;
                    case "playtest_mode":
                    case "playtestMode":
                        _playtestMode = ToBool(val, _playtestMode);
                        break;
                }
            }

            OnPostConfigure(wasConfigured);
        }

        private void OnPostConfigure(bool wasConfigured)
        {
            RefreshRuntimeFlags();

            if (Initialized && !wasConfigured && IsValidGameId(_gameId))
            {
                _gameIdWarned = false;
                SaveDeviceData();
                LoadCachedConfig();
                LockSessionSampling();
                FetchConfig();
                FetchExperiments();
                if (_eventBuffer.Count > 0)
                {
                    Flush(false);
                }
            }
        }

        public void Init(LogLudoOptions options = null)
        {
            if (options != null)
            {
                Configure(options);
            }
            InitInternal();
        }

        public void Init(IDictionary<string, object> options)
        {
            if (options != null && options.Count > 0)
            {
                Configure(options);
            }
            InitInternal();
        }

        private void InitInternal()
        {
            if (Initialized)
            {
                return;
            }

            Initialized = true;
            _sessionEnded = false;
            RefreshRuntimeFlags();

            long nowSec = _host.GetUtcUnixSeconds();
            long nowMs = _host.GetTicksMs();
            _sessionStartMs = nowMs;
            _sceneEnterMs = nowMs;
            _lastFlushMs = nowMs;
            _lastSaveMs = nowMs;
            SessionId = string.Format(CultureInfo.InvariantCulture, "sess_{0}_{1}", nowSec, _host.GetTicksUsec());

            string activeScene = _host.GetActiveSceneName();
            if (!string.IsNullOrWhiteSpace(activeScene))
            {
                _currentSceneName = activeScene.Trim();
            }

            // 1. Load unsent offline buffer
            LoadOfflineBuffer();

            // 2. Load or create anonymous device cohort data
            LoadOrCreateDeviceData(nowSec);

            if (!IsValidGameId(_gameId) && !_gameIdWarned)
            {
                _gameIdWarned = true;
                Log("errors", ">> LOGLUDO WARNING: game_id is not configured. Open Window -> LogLudo -> Settings or call LogLudoSDK.Configure(new LogLudoOptions { GameId = \"...\" }). Telemetry uploads are paused until configured.");
            }

            // 3. Load cached sampling config & experiment flags, then fetch latest
            LoadCachedConfig();
            LockSessionSampling();
            FetchConfig();
            LoadCachedExperiments();
            FetchExperiments();

            // 4. Replay pending fatal crash file from previous run
            FlushPendingCrashFile();

            // 5. Emit automatic session_start
            var envInfo = _host.DetectEnvironment();
            if (string.IsNullOrWhiteSpace(_gameVersion) || _gameVersion == "1.0.0")
            {
                if (!string.IsNullOrWhiteSpace(envInfo.AppVersion))
                {
                    _gameVersion = envInfo.AppVersion;
                }
            }

            var startPayload = new Dictionary<string, object>(StringComparer.Ordinal)
            {
                { "app_version", _gameVersion },
                { "sdk_version", SdkVersion },
                { "sdk_engine", "Unity" },
                { "engine_version", string.IsNullOrEmpty(envInfo.EngineVersion) ? "2021.3+" : envInfo.EngineVersion },
                { "platform", envInfo.Platform },
                { "client_type", envInfo.ClientType },
                { "os_info", envInfo.OsInfo },
                { "device_model", envInfo.DeviceModel },
                { "days_since_install", DaysSinceInstall },
                { "test_bucket", Bucket },
                { "session_count", SessionCount },
                { "active_mask", ActiveMask },
                { "first_open_date", FirstOpenDate },
                { "is_first_session_today", IsFirstSessionToday },
                { "scene_name", _currentSceneName },
            };

            if (_sessionStartPayload != null)
            {
                foreach (var kvp in _sessionStartPayload)
                {
                    startPayload[kvp.Key] = kvp.Value;
                }
            }

            SendEvent("session_start", startPayload);
        }

        public void Tick()
        {
            if (!Initialized) return;

            _frame++;
            long nowMs = _host.GetTicksMs();

            // 1. Sample tracked SceneLytics paths
            SampleTrackedPaths();

            // 2. Automatic scene performance ping
            if (_autoPerformance && !_isCapturing)
            {
                if (!_scenePingSent && (nowMs - _sceneEnterMs) >= _performanceDelayMs)
                {
                    EmitPerformancePing();
                    _scenePingSent = true;
                    _lastPerfPingMs = nowMs;
                }
                else if (_scenePingSent && _performanceIntervalMs > 0 && (nowMs - _lastPerfPingMs) >= _performanceIntervalMs)
                {
                    EmitPerformancePing();
                    _lastPerfPingMs = nowMs;
                }
            }

            // 3. Periodic flush & offline persistence
            if (_autoFlush && (nowMs - _lastFlushMs) >= _flushIntervalMs)
            {
                if (_eventBuffer.Count > 0 && !_isFlushing)
                {
                    Flush(false);
                }
            }

            if (_offlineDirty && (nowMs - _lastSaveMs) >= 5000)
            {
                SaveOffline();
                _lastSaveMs = nowMs;
            }
        }

        public void OnApplicationPauseOrFocusLost()
        {
            if (!Initialized) return;
            if (_eventBuffer.Count > 0)
            {
                SaveOffline();
                if (_autoFlush)
                {
                    Flush(false);
                }
            }
        }

        private void RefreshRuntimeFlags()
        {
            var env = _host.DetectEnvironment();
            IsWeb = env.IsWeb;

            if (_buildType == "run")
            {
                IsDev = true;
            }
            else if (_buildType == "build")
            {
                IsDev = false;
            }
            else if (_explicitDebug.HasValue)
            {
                IsDev = _explicitDebug.Value;
            }
            else
            {
                IsDev = env.IsDebugBuild;
            }

            if (!_customBatchLimit)
            {
                _batchLimit = IsWeb ? 4 : 10;
            }
            if (!_customFlushInterval)
            {
                _flushIntervalMs = IsDev ? 2000 : (IsWeb ? 5000 : 60000);
            }
        }

        private static int LogRank(string level)
        {
            switch (level)
            {
                case "silent": return 0;
                case "errors": return 1;
                case "info": return 2;
                case "verbose": return 3;
                default: return 2;
            }
        }

        internal void Log(string level, string msg)
        {
            if (!IsDev && level != "errors") return;
            if (LogRank(_logLevel) >= LogRank(level))
            {
                if (level == "errors")
                {
                    _host.LogWarning(msg);
                }
                else
                {
                    _host.LogInfo(msg);
                }
            }
        }

        // =====================================================================
        // PERSISTENT STORAGE & DEVICE COHORT
        // =====================================================================

        private void LoadOfflineBuffer()
        {
            string raw = _host.ReadStorage("offline");
            if (string.IsNullOrEmpty(raw)) return;
            var arr = LogLudoJson.DeserializeArray(raw);
            if (arr == null) return;

            int start = arr.Count > MaxOfflineEvents ? arr.Count - MaxOfflineEvents : 0;
            _eventBuffer.Clear();
            _bufferRaws.Clear();
            bool skippedStale = start > 0;
            for (int i = start; i < arr.Count; i++)
            {
                if (arr[i] is Dictionary<string, object> item && item.ContainsKey("event_name"))
                {
                    string itemGid = item.TryGetValue("game_id", out object gidObj) ? gidObj?.ToString()?.Trim() ?? string.Empty : string.Empty;
                    if (!IsValidGameId(itemGid) || (IsValidGameId(_gameId) && !string.Equals(itemGid, _gameId, StringComparison.Ordinal)))
                    {
                        skippedStale = true;
                        continue;
                    }
                    _eventBuffer.Add(item);
                    _bufferRaws.Add(string.Empty);
                }
                else
                {
                    skippedStale = true;
                }
            }
            _offlineDirty = _eventBuffer.Count > 0 || skippedStale;
            if (skippedStale)
            {
                SaveOffline();
            }
        }

        public void SaveOffline()
        {
            if (!_offlineDirty) return;
            if (_host.WriteStorage("offline", LogLudoJson.Serialize(_eventBuffer)))
            {
                _offlineDirty = false;
            }
        }

        private static string TodayUtcStr(long unixSec)
        {
            DateTimeOffset dt = DateTimeOffset.FromUnixTimeSeconds(unixSec).ToUniversalTime();
            return string.Format(CultureInfo.InvariantCulture, "{0}-{1}-{2}", dt.Year, dt.Month, dt.Day);
        }

        private void LoadOrCreateDeviceData(long nowSec)
        {
            string todayStr = TodayUtcStr(nowSec);
            bool reset = false;
            InstallTime = nowSec;

            string raw = _host.ReadStorage("device");
            var parsed = !string.IsNullOrEmpty(raw) ? LogLudoJson.DeserializeObject(raw) : null;
            if (parsed != null)
            {
                string savedGid = parsed.TryGetValue("game_id", out object sgidObj) ? sgidObj?.ToString() ?? "" : "";
                if (IsValidGameId(_gameId) && IsValidGameId(savedGid) && savedGid != _gameId)
                {
                    reset = true;
                }
                else
                {
                    if (parsed.TryGetValue("bucket", out object bObj))
                        Bucket = Math.Max(1, Math.Min(10, ToInt(bObj, 1)));
                    if (parsed.TryGetValue("install_time", out object itObj))
                        InstallTime = ToLong(itObj, nowSec);
                    if (parsed.TryGetValue("session_count", out object scObj))
                        SessionCount = Math.Max(0, ToInt(scObj, 0));
                    if (parsed.TryGetValue("active_mask", out object amObj))
                        ActiveMask = ToInt(amObj, 0);
                    if (parsed.TryGetValue("first_open_date", out object foObj))
                        FirstOpenDate = ToLong(foObj, nowSec);

                    _completedFunnelSteps.Clear();
                    if (parsed.TryGetValue("completed_funnel_steps", out object stepsObj) && stepsObj is List<object> stepsList)
                    {
                        foreach (object s in stepsList)
                        {
                            if (s != null) _completedFunnelSteps.Add(s.ToString());
                        }
                    }

                    _completedFunnelDropoffs.Clear();
                    if (parsed.TryGetValue("completed_funnel_dropoffs", out object dropObj) && dropObj is List<object> dropList)
                    {
                        foreach (object s in dropList)
                        {
                            if (s != null) _completedFunnelDropoffs.Add(s.ToString());
                        }
                    }

                    if (FirstOpenDate < 1000000000L)
                    {
                        FirstOpenDate = nowSec;
                    }
                    string lastDate = parsed.TryGetValue("last_session_date", out object ldObj) ? ldObj?.ToString() ?? "" : "";
                    IsFirstSessionToday = lastDate != todayStr;
                }
            }
            else
            {
                reset = true;
            }

            if (reset)
            {
                Bucket = _rng.Next(1, 11);
                FirstOpenDate = nowSec;
                SessionCount = 0;
                ActiveMask = 0;
                InstallTime = nowSec;
                IsFirstSessionToday = true;
                _completedFunnelSteps.Clear();
                _completedFunnelDropoffs.Clear();
            }

            SessionCount += 1;
            DaysSinceInstall = Math.Max(0, (int)Math.Floor((nowSec - FirstOpenDate) / 86400.0));
            if (DaysSinceInstall <= 30)
            {
                ActiveMask |= (1 << DaysSinceInstall);
            }

            SaveDeviceData();
        }

        private void SaveDeviceData()
        {
            long nowSec = _host.GetUtcUnixSeconds();
            var deviceData = new Dictionary<string, object>(StringComparer.Ordinal)
            {
                { "game_id", _gameId },
                { "bucket", Bucket },
                { "install_time", InstallTime },
                { "session_count", SessionCount },
                { "active_mask", ActiveMask },
                { "first_open_date", FirstOpenDate },
                { "last_session_date", TodayUtcStr(nowSec) },
                { "completed_funnel_steps", _completedFunnelSteps },
                { "completed_funnel_dropoffs", _completedFunnelDropoffs },
            };
            _host.WriteStorage("device", LogLudoJson.Serialize(deviceData));
        }

        // =====================================================================
        // CRASH RECOVERY & ERROR REPORTING
        // =====================================================================

        public void HandleError(string message, string stackTrace = "", string severity = "error", IDictionary<string, object> extra = null)
        {
            if (!Initialized) Init();

            var crashPayload = new Dictionary<string, object>(StringComparer.Ordinal)
            {
                { "action", severity == "fatal_crash" ? "fatal_crash" : "runtime_error" },
                { "severity", severity ?? "error" },
                { "message", message ?? string.Empty },
                { "error_message", message ?? string.Empty },
                { "stack_trace", stackTrace ?? string.Empty },
                { "current_scene", _currentSceneName },
                { "room_name", _currentSceneName },
            };

            if (extra != null)
            {
                foreach (var kvp in extra)
                {
                    if (!string.IsNullOrEmpty(kvp.Key))
                    {
                        crashPayload[kvp.Key] = kvp.Value;
                    }
                }
            }

            if (_captureCrashes && severity == "fatal_crash")
            {
                _host.WriteStorage("crash", LogLudoJson.Serialize(crashPayload));
            }

            SendEvent("error", crashPayload);
            if (_autoFlush)
            {
                Flush(true);
            }
        }

        public void HandleException(Exception ex, string severity = "fatal_crash", IDictionary<string, object> extra = null)
        {
            if (ex == null) return;
            HandleError(ex.Message, ex.StackTrace ?? string.Empty, severity, extra);
        }

        private void FlushPendingCrashFile()
        {
            string raw = _host.ReadStorage("crash");
            if (string.IsNullOrEmpty(raw)) return;
            var parsed = LogLudoJson.DeserializeObject(raw);
            if (parsed != null)
            {
                SendEvent("error", parsed);
            }
            _host.DeleteStorage("crash");
        }

        // =====================================================================
        // SCENE TRANSITIONS & PERFORMANCE
        // =====================================================================

        public void EnterScene(string sceneName)
        {
            if (!Initialized) Init();
            string clean = (sceneName ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(clean) || clean == _currentSceneName) return;
            OnSceneChanged(clean);
        }

        public void OnSceneChanged(string newSceneName)
        {
            string clean = (newSceneName ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(clean)) return;

            long nowMs = _host.GetTicksMs();
            string prevScene = _currentSceneName;
            double elapsedS = Math.Max(0.0, Math.Round((nowMs - _sceneEnterMs) / 100.0) / 10.0);

            if (!string.IsNullOrEmpty(prevScene) && prevScene != clean && elapsedS >= 0.2)
            {
                SendEvent("gameplay", new Dictionary<string, object>(StringComparer.Ordinal)
                {
                    { "action", "scene_exit" },
                    { "room_name", prevScene },
                    { "scene_name", prevScene },
                    { "next_scene", clean },
                    { "duration_seconds", elapsedS },
                    { "is_session_exit", false },
                });
            }

            _currentSceneName = clean;
            _sceneEnterMs = nowMs;
            _scenePingSent = false;
            LogLudoPlaylytics.Instance?.RecordScene(clean);
            _lastPerfPingMs = nowMs;
            _activeLinks.Clear();

            // Clean up destroyed Unity objects from tracked paths
            var toRemove = new List<string>();
            foreach (var kvp in _trackedPaths)
            {
                if (kvp.Value.Target != null && !_host.IsTargetAlive(kvp.Value.Target))
                {
                    toRemove.Add(kvp.Key);
                }
            }
            foreach (string key in toRemove)
            {
                _trackedPaths.Remove(key);
            }

            if (_flushNextSceneEntry || _autoFlushOnSceneChange)
            {
                _flushNextSceneEntry = false;
                Flush(false);
            }
        }

        public void FlushOnSceneEntry(bool? autoEnable = null)
        {
            if (!Initialized) Init();
            if (autoEnable.HasValue)
            {
                _autoFlushOnSceneChange = autoEnable.Value;
                if (!autoEnable.Value)
                {
                    _flushNextSceneEntry = false;
                    return;
                }
            }
            _flushNextSceneEntry = true;
        }

        private void EmitPerformancePing()
        {
            SendEvent("performance", new Dictionary<string, object>(StringComparer.Ordinal)
            {
                { "action", "ping" },
                { "average_fps", _host.GetCurrentFps() },
                { "current_scene", _currentSceneName },
                { "room_name", _currentSceneName },
            });
        }

        // =====================================================================
        // IN-MEMORY AGGREGATORS
        // =====================================================================

        public void AggregateAdd(string aggName, object value, string aggType = "sum")
        {
            if (string.IsNullOrEmpty(aggName)) return;

            if (!_aggregates.TryGetValue(aggName, out AggregateEntry agg))
            {
                string resolvedType = string.IsNullOrEmpty(aggType) ? "sum" : aggType;
                agg = new AggregateEntry
                {
                    Type = resolvedType,
                    FrequencyMap = resolvedType == "frequency" ? new Dictionary<string, int>(StringComparer.Ordinal) : null,
                };
                _aggregates[aggName] = agg;
            }

            if (agg.Type == "sum")
            {
                if (TryToNumeric(value, out double num))
                {
                    agg.Value += num;
                }
            }
            else if (agg.Type == "average")
            {
                if (TryToNumeric(value, out double num))
                {
                    agg.Sum += num;
                    agg.Count += 1;
                }
            }
            else if (agg.Type == "frequency")
            {
                if (agg.FrequencyMap == null)
                {
                    agg.FrequencyMap = new Dictionary<string, int>(StringComparer.Ordinal);
                }
                string k = value?.ToString() ?? string.Empty;
                agg.FrequencyMap[k] = agg.FrequencyMap.TryGetValue(k, out int existing) ? existing + 1 : 1;
            }
        }

        private static object FormatAggregate(AggregateEntry agg)
        {
            if (agg.Type == "sum")
            {
                double rounded = Math.Round(agg.Value);
                if (Math.Abs(agg.Value - rounded) < 1e-9 && Math.Abs(rounded) <= long.MaxValue)
                {
                    return (long)rounded;
                }
                return agg.Value;
            }
            if (agg.Type == "average")
            {
                return agg.Count > 0 ? agg.Sum / agg.Count : 0.0;
            }
            if (agg.Type == "frequency")
            {
                var items = new List<Dictionary<string, object>>();
                if (agg.FrequencyMap != null)
                {
                    foreach (var kvp in agg.FrequencyMap)
                    {
                        items.Add(new Dictionary<string, object>(StringComparer.Ordinal)
                        {
                            { "item", kvp.Key },
                            { "count", kvp.Value },
                        });
                    }
                    items.Sort((a, b) => ((int)b["count"]).CompareTo((int)a["count"]));
                    if (items.Count > 10)
                    {
                        items.RemoveRange(10, items.Count - 10);
                    }
                }
                return items;
            }
            return null;
        }

        public object AggregatePop(string aggName)
        {
            if (string.IsNullOrEmpty(aggName) || !_aggregates.TryGetValue(aggName, out AggregateEntry agg))
            {
                return null;
            }
            object res = FormatAggregate(agg);
            _aggregates.Remove(aggName);
            return res;
        }

        public Dictionary<string, object> AggregateGetAll(bool pop = false)
        {
            var res = new Dictionary<string, object>(StringComparer.Ordinal);
            foreach (var kvp in _aggregates)
            {
                res[kvp.Key] = FormatAggregate(kvp.Value);
            }
            if (pop)
            {
                _aggregates.Clear();
            }
            return res;
        }

        // =====================================================================
        // PROGRESSION FUNNELS
        // =====================================================================

        public void FunnelStep(string stepId, IDictionary<string, object> payload = null)
        {
            if (!Initialized) Init();
            string stepKey = (stepId ?? string.Empty).Trim().ToLowerInvariant();
            if (string.IsNullOrEmpty(stepKey)) return;
            if (_completedFunnelSteps.Contains(stepKey)) return;

            var prior = new List<string>(_completedFunnelSteps);
            _completedFunnelSteps.Add(stepKey);
            SaveDeviceData();

            var p = payload != null ? CloneDictionary(payload) : new Dictionary<string, object>(StringComparer.Ordinal);
            p["action"] = "funnel_step";
            p["step_id"] = stepId;
            p["step_name"] = stepId;
            p["funnel_once"] = true;
            if (!p.ContainsKey("prior_steps"))
            {
                p["prior_steps"] = prior;
            }
            SendEvent("progression", p);
        }

        public void FunnelDropoff(string stepId, string reason = "abandoned", IDictionary<string, object> payload = null)
        {
            if (!Initialized) Init();
            string stepKey = (stepId ?? string.Empty).Trim().ToLowerInvariant();
            if (string.IsNullOrEmpty(stepKey)) return;
            if (_completedFunnelSteps.Contains(stepKey) || _completedFunnelDropoffs.Contains(stepKey)) return;

            _completedFunnelDropoffs.Add(stepKey);
            SaveDeviceData();

            var p = payload != null ? CloneDictionary(payload) : new Dictionary<string, object>(StringComparer.Ordinal);
            p["action"] = "dropoff";
            p["step_id"] = stepId;
            p["step_name"] = stepId;
            p["dropoff_reason"] = string.IsNullOrEmpty(reason) ? "abandoned" : reason;
            p["funnel_once"] = true;
            SendEvent("progression", p);
        }

        // =====================================================================
        // A/B EXPERIMENTS & FEATURE FLAGS
        // =====================================================================

        public bool IsExperimentsReady()
        {
            if (!Initialized) Init();
            return ExperimentsLoaded;
        }

        public void WhenExperimentsReady(Action callback, int timeoutMs = 500)
        {
            if (callback == null) return;
            if (!Initialized) Init();
            if (ExperimentsLoaded)
            {
                callback();
                return;
            }
            _experimentReadyCallbacks.Add(callback);
            if (timeoutMs > 0 && !_experimentTimeoutScheduled)
            {
                _experimentTimeoutScheduled = true;
                _host.ScheduleExperimentTimeout(Math.Max(50, timeoutMs), FlushExperimentCallbacks);
            }
        }

        private void FlushExperimentCallbacks()
        {
            _experimentTimeoutScheduled = false;
            if (_experimentReadyCallbacks.Count == 0) return;

            var cbs = new List<Action>(_experimentReadyCallbacks);
            _experimentReadyCallbacks.Clear();
            foreach (var cb in cbs)
            {
                try
                {
                    cb?.Invoke();
                }
                catch (Exception ex)
                {
                    Log("errors", ">> LOGLUDO ERROR in experiment callback: " + ex.Message);
                }
            }
            ExperimentsReady?.Invoke(new Dictionary<string, bool>(ExperimentFlags, StringComparer.Ordinal));
        }

        internal int HashExperimentBucket(string expName)
        {
            string seedStr = string.Format(CultureInfo.InvariantCulture, "{0}:{1}", Bucket, expName ?? string.Empty);
            int h = 0;
            for (int i = 0; i < seedStr.Length; i++)
            {
                h = unchecked((h * 31) + seedStr[i]);
            }
            long absVal = Math.Abs((long)h);
            return (int)(absVal % 100L);
        }

        public bool Experiment(string expName, object defaultOrPct = null, double? fallbackPct = null)
        {
            if (!Initialized) Init();
            if (string.IsNullOrEmpty(expName)) return false;

            if (ExperimentFlags.TryGetValue(expName, out bool flagVal))
            {
                return flagVal;
            }
            if (ActiveExperiments.Contains(expName))
            {
                return true;
            }

            bool explicitDefault = defaultOrPct is bool b && b;
            double? pctToUse = null;
            if (fallbackPct.HasValue)
            {
                pctToUse = ClampDouble(fallbackPct.Value, 0.0, 100.0);
            }
            else if (defaultOrPct != null && !(defaultOrPct is bool) && TryToNumeric(defaultOrPct, out double numPct))
            {
                pctToUse = ClampDouble(numPct, 0.0, 100.0);
            }
            else if (defaultOrPct == null)
            {
                pctToUse = ClampDouble(_defaultExperimentPercentage, 0.0, 100.0);
            }

            if (!ExperimentsLoaded && pctToUse.HasValue)
            {
                double pct = pctToUse.Value;
                int bval = HashExperimentBucket(expName);
                bool assigned = pct >= 100.0 || (pct > 0.0 && bval < pct);

                ExperimentFlags[expName] = assigned;
                if (assigned && !ActiveExperiments.Contains(expName))
                {
                    ActiveExperiments.Add(expName);
                }

                if (IsDev && !_experimentWarned.ContainsKey(expName))
                {
                    _experimentWarned[expName] = true;
                    Log("info", string.Format(
                        CultureInfo.InvariantCulture,
                        ">> LOGLUDO: Experiment(\"{0}\") assigned locally at {1}% default ({2}) while awaiting server flags.",
                        expName,
                        Math.Round(pct),
                        assigned ? "experiment/true" : "control/false"
                    ));
                }
                return assigned;
            }

            if (!ExperimentsLoaded && IsDev && !_experimentWarned.ContainsKey(expName))
            {
                _experimentWarned[expName] = true;
                Log("info", string.Format(
                    CultureInfo.InvariantCulture,
                    ">> LOGLUDO WARNING: Experiment(\"{0}\") called before server experiments loaded; returning default ({1}).",
                    expName,
                    explicitDefault
                ));
            }

            return explicitDefault;
        }

        private static double ClampSampleRate(double rate)
        {
            if (double.IsNaN(rate) || double.IsInfinity(rate) || rate <= 0.0) return 1.0;
            if (rate > 1.0) return 1.0;
            return Math.Max(0.001, Math.Round(rate * 10000.0) / 10000.0);
        }

        private static double HashSessionToUnit(string sessionId)
        {
            uint hash = 2166136261u;
            if (!string.IsNullOrEmpty(sessionId))
            {
                for (int i = 0; i < sessionId.Length; i++)
                {
                    hash ^= (uint)sessionId[i];
                    unchecked
                    {
                        hash *= 16777619u;
                    }
                }
            }
            return hash / 4294967296.0;
        }

        private void LockSessionSampling()
        {
            _sessionSampleRate = _configuredSampleRate;
            _isSessionSampled = _sessionSampleRate >= 1.0 || HashSessionToUnit(SessionId) < _sessionSampleRate;
        }

        private void LoadCachedConfig()
        {
            string raw = _host.ReadStorage("config");
            if (string.IsNullOrEmpty(raw)) return;
            var parsed = LogLudoJson.DeserializeObject(raw);
            if (parsed != null && parsed.TryGetValue("sample_rate", out object srObj) && srObj != null)
            {
                if (double.TryParse(srObj.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out double sr))
                {
                    _configuredSampleRate = ClampSampleRate(sr);
                }
            }
        }

        private void SaveCachedConfig(double rate)
        {
            double clamped = ClampSampleRate(rate);
            _configuredSampleRate = clamped;
            _host.WriteStorage("config", LogLudoJson.Serialize(new Dictionary<string, object>(StringComparer.Ordinal)
            {
                { "sample_rate", clamped }
            }));
        }

        public void FetchConfig()
        {
            if (!IsValidGameId(_gameId) || _configFetching) return;
            _configFetching = true;
            string url = string.Format(
                CultureInfo.InvariantCulture,
                "{0}/config?game_id={1}",
                _apiUrl.TrimEnd('/'),
                Uri.EscapeDataString(_gameId)
            );
            _host.FetchExperiments(url, (success, statusCode, body) =>
            {
                _configFetching = false;
                if (success && statusCode >= 200 && statusCode < 300 && !string.IsNullOrEmpty(body))
                {
                    var parsed = LogLudoJson.DeserializeObject(body);
                    if (parsed != null && parsed.TryGetValue("sample_rate", out object srObj) && srObj != null)
                    {
                        if (double.TryParse(srObj.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out double sr))
                        {
                            SaveCachedConfig(sr);
                        }
                    }
                }
            });
        }

        public void FetchExperiments()
        {
            if (!IsValidGameId(_gameId))
            {
                ExperimentsLoaded = true;
                FlushExperimentCallbacks();
                return;
            }
            if (_experimentsFetching) return;

            _experimentsFetching = true;
            string url = string.Format(
                CultureInfo.InvariantCulture,
                "{0}/experiments?game_id={1}&bucket={2}",
                _apiUrl.TrimEnd('/'),
                Uri.EscapeDataString(_gameId),
                Bucket
            );

            _host.FetchExperiments(url, (success, statusCode, body) =>
            {
                _experimentsFetching = false;
                if (success && statusCode >= 200 && statusCode < 300 && !string.IsNullOrEmpty(body))
                {
                    var parsed = LogLudoJson.DeserializeObject(body);
                    if (parsed != null && parsed.TryGetValue("success", out object okObj) && ToBool(okObj, false))
                    {
                        if (parsed.TryGetValue("experiments", out object expsObj) && expsObj is List<object> expsList)
                        {
                            ActiveExperiments.Clear();
                            foreach (object e in expsList)
                            {
                                if (e != null) ActiveExperiments.Add(e.ToString());
                            }
                        }

                        if (parsed.TryGetValue("flags", out object flagsObj) && flagsObj is Dictionary<string, object> flagsDict)
                        {
                            ExperimentFlags.Clear();
                            foreach (var kvp in flagsDict)
                            {
                                ExperimentFlags[kvp.Key] = ToBool(kvp.Value, false);
                            }
                        }

                        // Retroactively tag buffered events waiting for flags
                        foreach (var ev in _eventBuffer)
                        {
                            if (ev.TryGetValue("payload", out object plObj) && plObj is Dictionary<string, object> pl)
                            {
                                if (ActiveExperiments.Count > 0 && !pl.ContainsKey("experiments"))
                                {
                                    pl["experiments"] = new List<string>(ActiveExperiments);
                                }
                                if (ExperimentFlags.Count > 0 && !pl.ContainsKey("experiment_flags"))
                                {
                                    pl["experiment_flags"] = new Dictionary<string, bool>(ExperimentFlags, StringComparer.Ordinal);
                                }
                            }
                        }

                        _host.WriteStorage("experiments", body);
                        Log("info", string.Format(CultureInfo.InvariantCulture, ">> LOGLUDO: Experiments loaded ({0} active)", ActiveExperiments.Count));
                    }
                }

                ExperimentsLoaded = true;
                FlushExperimentCallbacks();
                ExperimentsReady?.Invoke(new Dictionary<string, bool>(ExperimentFlags, StringComparer.Ordinal));
            });
        }

        private void LoadCachedExperiments()
        {
            string raw = _host.ReadStorage("experiments");
            if (string.IsNullOrEmpty(raw)) return;
            var parsed = LogLudoJson.DeserializeObject(raw);
            if (parsed == null) return;

            if (parsed.TryGetValue("experiments", out object expsObj) && expsObj is List<object> expsList)
            {
                ActiveExperiments.Clear();
                foreach (object e in expsList)
                {
                    if (e != null) ActiveExperiments.Add(e.ToString());
                }
            }
            if (parsed.TryGetValue("flags", out object flagsObj) && flagsObj is Dictionary<string, object> flagsDict)
            {
                ExperimentFlags.Clear();
                foreach (var kvp in flagsDict)
                {
                    ExperimentFlags[kvp.Key] = ToBool(kvp.Value, false);
                }
            }
            ExperimentsLoaded = true;
        }

        private void AttachExperimentContext(Dictionary<string, object> payload)
        {
            if (ActiveExperiments.Count > 0 && !payload.ContainsKey("experiments"))
            {
                payload["experiments"] = new List<string>(ActiveExperiments);
            }
            if (ExperimentFlags.Count > 0 && !payload.ContainsKey("experiment_flags"))
            {
                payload["experiment_flags"] = new Dictionary<string, bool>(ExperimentFlags, StringComparer.Ordinal);
            }
        }

        // =====================================================================
        // SCENELYTICS: PATH TRACKING, CAUSAL LINKS, & RDP MINIFICATION
        // =====================================================================

        public void TrackPath(object target, int maxLength = 60, string plane = "")
        {
            if (target == null || !_host.IsTargetAlive(target)) return;
            if (!Initialized) Init();

            string key = _host.GetTargetKey(target);
            if (string.IsNullOrEmpty(key)) return;
            string chosenPlane = string.IsNullOrWhiteSpace(plane) ? _plane3d : plane.Trim().ToLowerInvariant();

            if (_trackedPaths.TryGetValue(key, out TrackedPathEntry existing))
            {
                existing.MaxLen = Math.Max(2, maxLength);
                if (!string.IsNullOrWhiteSpace(plane))
                {
                    existing.Plane = chosenPlane;
                }

                if (_pathCallTracker.TryGetValue(key, out PathCallRecord pt))
                {
                    long df = _frame - pt.LastFrame;
                    if (df >= 1 && df <= 2) pt.Consec += 1;
                    else if (df > 2) pt.Consec = 1;
                    pt.LastFrame = _frame;
                    long nowMs = _host.GetTicksMs();
                    if (pt.Consec >= 4 && (nowMs - pt.WarnedMs) >= 10000)
                    {
                        pt.WarnedMs = nowMs;
                        Log("errors", ">> LOGLUDO WARNING: LogLudoSDK.TrackPath() is being called every frame (likely in Update). Call it once in Start() instead.");
                    }
                }
                else
                {
                    _pathCallTracker[key] = new PathCallRecord { LastFrame = _frame, Consec = 1, WarnedMs = -99999 };
                }
                return;
            }

            _trackedPaths[key] = new TrackedPathEntry
            {
                Target = target,
                MaxLen = Math.Max(2, maxLength),
                Plane = chosenPlane,
                DeadFrames = 0,
                LastX = null,
                LastY = null,
            };
        }

        public void SamplePath(string key, float x, float y, int maxLength = 60)
        {
            if (string.IsNullOrEmpty(key)) return;
            if (!Initialized) Init();

            if (!_trackedPaths.TryGetValue(key, out TrackedPathEntry tr))
            {
                tr = new TrackedPathEntry
                {
                    Target = null,
                    MaxLen = Math.Max(2, maxLength),
                    Plane = "2d",
                };
                _trackedPaths[key] = tr;
            }
            tr.MaxLen = Math.Max(2, maxLength);
            AppendPathPoint(tr, x, y);
        }

        public void StopTrackingPath(object targetOrKey)
        {
            if (targetOrKey == null) return;
            string key = targetOrKey is string s ? s : _host.GetTargetKey(targetOrKey);
            if (string.IsNullOrEmpty(key)) return;
            _trackedPaths.Remove(key);
            _pathCallTracker.Remove(key);
        }

        private static void AppendPathPoint(TrackedPathEntry tr, float rawX, float rawY)
        {
            if (float.IsNaN(rawX) || float.IsInfinity(rawX) || float.IsNaN(rawY) || float.IsInfinity(rawY))
            {
                return;
            }
            float rx = (float)Math.Round(rawX, 2);
            float ry = (float)Math.Round(rawY, 2);
            if (!tr.LastX.HasValue || !tr.LastY.HasValue || Math.Abs(rx - tr.LastX.Value) >= 0.75f || Math.Abs(ry - tr.LastY.Value) >= 0.75f)
            {
                tr.LastX = rx;
                tr.LastY = ry;
                tr.Points.Add(new[] { rx, ry });
                int cap = tr.MaxLen * 2;
                if (tr.Points.Count >= cap)
                {
                    int removeCount = tr.Points.Count - tr.MaxLen;
                    if (removeCount > 0)
                    {
                        tr.Points.RemoveRange(0, removeCount);
                    }
                }
            }
        }

        private void SampleTrackedPaths()
        {
            if (_trackedPaths.Count == 0) return;

            var keys = new List<string>(_trackedPaths.Keys);
            foreach (string key in keys)
            {
                if (!_trackedPaths.TryGetValue(key, out TrackedPathEntry tr)) continue;
                if (tr.Target == null) continue; // Primitive SamplePath entry

                if (_host.IsTargetAlive(tr.Target))
                {
                    tr.DeadFrames = 0;
                    if (_host.TryGetTrackedCoords(tr.Target, tr.Plane, out float cx, out float cy))
                    {
                        AppendPathPoint(tr, cx, cy);
                    }
                }
                else
                {
                    tr.DeadFrames += 1;
                    if (tr.DeadFrames > 120)
                    {
                        _trackedPaths.Remove(key);
                    }
                }
            }
        }

        private static string FormatCoord(double val)
        {
            long t = (long)Math.Round(val * 10.0);
            if (t == 0) return "0";
            bool neg = t < 0;
            long absT = Math.Abs(t);
            long whole = absT / 10;
            long frac = absT % 10;
            string s = frac == 0
                ? whole.ToString(CultureInfo.InvariantCulture)
                : string.Format(CultureInfo.InvariantCulture, "{0}.{1}", whole, frac);
            return neg ? ("-" + s) : s;
        }

        public static string MinifyPath(IList<float[]> rawPath, double? curX = null, double? curY = null, int maxPoints = 0)
        {
            int rawLen = rawPath?.Count ?? 0;
            int startIdx = (maxPoints > 0 && rawLen > maxPoints) ? (rawLen - maxPoints) : 0;

            var pxArr = new List<double>();
            var pyArr = new List<double>();
            double lastX = 0.0;
            double lastY = 0.0;

            for (int i = startIdx; i < rawLen; i++)
            {
                float[] p = rawPath[i];
                if (p == null || p.Length < 2) continue;
                double px = p[0];
                double py = p[1];
                if (pxArr.Count == 0 || Math.Abs(px - lastX) >= 0.75 || Math.Abs(py - lastY) >= 0.75)
                {
                    pxArr.Add(px);
                    pyArr.Add(py);
                    lastX = px;
                    lastY = py;
                }
            }

            if (curX.HasValue && curY.HasValue)
            {
                double cx = curX.Value;
                double cy = curY.Value;
                if (pxArr.Count == 0 || Math.Abs(cx - lastX) >= 0.75 || Math.Abs(cy - lastY) >= 0.75)
                {
                    pxArr.Add(cx);
                    pyArr.Add(cy);
                }
            }

            int n = pxArr.Count;
            if (n < 2) return string.Empty;

            bool[] keep = new bool[n];
            keep[0] = true;
            keep[n - 1] = true;

            if (n > 2)
            {
                var stack = new Stack<int[]>();
                stack.Push(new[] { 0, n - 1 });
                const double epsSq = 2.25; // 1.5 unit tolerance squared

                while (stack.Count > 0)
                {
                    int[] seg = stack.Pop();
                    int i0 = seg[0];
                    int i1 = seg[1];
                    if (i1 - i0 <= 1) continue;

                    double x0 = pxArr[i0];
                    double y0 = pyArr[i0];
                    double x1 = pxArr[i1];
                    double y1 = pyArr[i1];
                    double dx = x1 - x0;
                    double dy = y1 - y0;
                    double lenSq = dx * dx + dy * dy;
                    double maxDSq = -1.0;
                    int maxIdx = -1;

                    for (int j = i0 + 1; j < i1; j++)
                    {
                        double qx = pxArr[j];
                        double qy = pyArr[j];
                        double dSq;
                        if (lenSq <= 0.0001)
                        {
                            double ox = qx - x0;
                            double oy = qy - y0;
                            dSq = ox * ox + oy * oy;
                        }
                        else
                        {
                            double t = ClampDouble(((qx - x0) * dx + (qy - y0) * dy) / lenSq, 0.0, 1.0);
                            double ox = qx - (x0 + t * dx);
                            double oy = qy - (y0 + t * dy);
                            dSq = ox * ox + oy * oy;
                        }

                        if (dSq > maxDSq)
                        {
                            maxDSq = dSq;
                            maxIdx = j;
                        }
                    }

                    if (maxDSq > epsSq && maxIdx != -1)
                    {
                        keep[maxIdx] = true;
                        stack.Push(new[] { i0, maxIdx });
                        stack.Push(new[] { maxIdx, i1 });
                    }
                }
            }

            var sb = new StringBuilder();
            bool first = true;
            for (int k = 0; k < n; k++)
            {
                if (!keep[k]) continue;
                if (!first) sb.Append(';');
                first = false;
                sb.Append(FormatCoord(pxArr[k]));
                sb.Append(',');
                sb.Append(FormatCoord(pyArr[k]));
            }
            return sb.ToString();
        }

        public string StartLink(string scope = "default")
        {
            _linkSeq += 1;
            string key = string.IsNullOrWhiteSpace(scope) ? "default" : scope.Trim();
            string prefix = key == "default" ? "l" : key;
            string linkId = string.Format(CultureInfo.InvariantCulture, "{0}_{1}", prefix, _linkSeq);
            _activeLinks[key] = linkId;
            return linkId;
        }

        public string GetLink(string scope = "default")
        {
            string key = string.IsNullOrWhiteSpace(scope) ? "default" : scope.Trim();
            return _activeLinks.TryGetValue(key, out string val) ? val : null;
        }

        public void ClearLink(string scope = "default")
        {
            string key = string.IsNullOrWhiteSpace(scope) ? "default" : scope.Trim();
            _activeLinks.Remove(key);
        }

        // =====================================================================
        // SCENELYTICS UI (CROSS-PLATFORM ELEMENT-RELATIVE OFFSET TRACKING)
        // =====================================================================

        /// <summary>Sets active UI screen/overlay context and resets per-screen impression deduplication.</summary>
        public void EnterUIScreen(string screenName)
        {
            if (string.IsNullOrWhiteSpace(screenName)) return;
            string clean = screenName.Trim();
            _currentUIScreen = clean;
            _uiScreenVisits[clean] = _uiScreenVisits.TryGetValue(clean, out int v) ? v + 1 : 1;
            string prefix = clean + "::";
            _uiImpressionsSent.RemoveWhere(k => k.StartsWith(prefix, StringComparison.Ordinal));
        }

        public void ExitUIScreen(string screenName = null)
        {
            if (string.IsNullOrWhiteSpace(screenName) || string.Equals(_currentUIScreen, screenName.Trim(), StringComparison.Ordinal))
            {
                _currentUIScreen = string.Empty;
            }
        }

        /// <summary>
        /// Converts a local-space point inside a Unity <see cref="Rect"/> (bottom-left origin, Y-up)
        /// into canonical Scenelytics UI normalized coordinates (top-left origin, Y-down):
        /// (0,0)=top-left, (0.5,0.5)=center, (1,1)=bottom-right; outside [0..1]=near-miss.
        /// </summary>
        public static Vector2 ComputeNormalizedElementUV(Rect rect, Vector2 localPoint)
        {
            if (rect.width <= 0f || rect.height <= 0f)
            {
                return new Vector2(0.5f, 0.5f);
            }
            float u = (localPoint.x - rect.xMin) / rect.width;
            // Flip Y because Unity UI local rects are bottom-up while canonical (u, v) is top-down
            float v = 1f - ((localPoint.y - rect.yMin) / rect.height);
            return new Vector2(u, v);
        }

        public void TrackUI(
            string elementId,
            float? u = null,
            float? v = null,
            string uiScreen = null,
            string elementType = "button",
            string label = null,
            string interaction = null,
            string inputType = null,
            bool? hit = null,
            float? elementW = null,
            float? elementH = null,
            float? viewportW = null,
            float? viewportH = null,
            Rect? normalizedScreenRect = null,
            int? hoverMs = null,
            string outcome = null,
            IDictionary<string, object> metadata = null)
        {
            if (string.IsNullOrWhiteSpace(elementId)) return;
            string cleanId = elementId.Trim();
            string screen = !string.IsNullOrWhiteSpace(uiScreen)
                ? uiScreen.Trim()
                : (!string.IsNullOrWhiteSpace(_currentUIScreen) ? _currentUIScreen : _currentSceneName);
            if (string.IsNullOrWhiteSpace(screen)) screen = "Default";

            bool hasUV = u.HasValue && v.HasValue && !float.IsNaN(u.Value) && !float.IsNaN(v.Value)
                && !float.IsInfinity(u.Value) && !float.IsInfinity(v.Value);
            float cu = hasUV ? Math.Max(-1.5f, Math.Min(2.5f, (float)Math.Round(u.Value, 4))) : 0.5f;
            float cv = hasUV ? Math.Max(-1.5f, Math.Min(2.5f, (float)Math.Round(v.Value, 4))) : 0.5f;

            bool insideBounds = !hasUV || (cu >= 0f && cu <= 1f && cv >= 0f && cv <= 1f);
            string resolvedInteraction = string.IsNullOrWhiteSpace(interaction)
                ? (insideBounds ? "click" : "miss")
                : interaction.Trim().ToLowerInvariant();
            bool isHit = hit ?? (resolvedInteraction != "miss" && insideBounds);
            if (resolvedInteraction == "miss") isHit = false;

            int clickCount = 0;
            if (isHit && (resolvedInteraction == "click" || resolvedInteraction == "tap"))
            {
                long nowMs = _host.GetTicksMs();
                string hkey = screen + "::" + cleanId;
                if (!_uiClickHistory.TryGetValue(hkey, out var list))
                {
                    list = new List<long>();
                    _uiClickHistory[hkey] = list;
                }
                list.RemoveAll(t => nowMs - t > 800L);
                list.Add(nowMs);
                if (list.Count >= 3)
                {
                    resolvedInteraction = "rage_click";
                    clickCount = list.Count;
                }
            }

            string resolvedInput = string.IsNullOrWhiteSpace(inputType)
                ? (resolvedInteraction == "tap" ? "touch" : (Application.isMobilePlatform ? "touch" : "mouse"))
                : inputType.Trim().ToLowerInvariant();

            var scenePayload = metadata != null
                ? new Dictionary<string, object>(metadata, StringComparer.Ordinal)
                : new Dictionary<string, object>(StringComparer.Ordinal);

            scenePayload["dimension"] = "ui";
            scenePayload["ui_screen"] = screen;
            scenePayload["element_id"] = cleanId;
            scenePayload["element_type"] = string.IsNullOrWhiteSpace(elementType) ? "button" : elementType.Trim().ToLowerInvariant();
            scenePayload["interaction"] = resolvedInteraction;
            scenePayload["input_type"] = resolvedInput;
            scenePayload["hit"] = isHit;

            if (!string.IsNullOrWhiteSpace(label))
            {
                string trimmedLabel = label.Trim();
                scenePayload["element_label"] = trimmedLabel.Length > 64 ? trimmedLabel.Substring(0, 64) : trimmedLabel;
            }
            if (hasUV)
            {
                scenePayload["u"] = Math.Round(cu, 4);
                scenePayload["v"] = Math.Round(cv, 4);
            }
            if (elementW.HasValue && elementW.Value > 0f) scenePayload["element_w"] = Math.Round(elementW.Value, 1);
            if (elementH.HasValue && elementH.Value > 0f) scenePayload["element_h"] = Math.Round(elementH.Value, 1);
            if (hasUV && elementW.HasValue && elementH.HasValue && elementW.Value > 0f && elementH.Value > 0f)
            {
                scenePayload["offset_x"] = Math.Round(cu * elementW.Value, 1);
                scenePayload["offset_y"] = Math.Round(cv * elementH.Value, 1);
            }
            if (viewportW.HasValue && viewportW.Value > 0f) scenePayload["viewport_w"] = (int)Math.Round(viewportW.Value);
            if (viewportH.HasValue && viewportH.Value > 0f) scenePayload["viewport_h"] = (int)Math.Round(viewportH.Value);
            if (normalizedScreenRect.HasValue)
            {
                Rect nr = normalizedScreenRect.Value;
                scenePayload["element_rect"] = new Dictionary<string, object>(StringComparer.Ordinal)
                {
                    { "x", Math.Round(nr.x, 4) },
                    { "y", Math.Round(nr.y, 4) },
                    { "w", Math.Round(nr.width, 4) },
                    { "h", Math.Round(nr.height, 4) },
                    { "normalized", true },
                };
            }
            if (hoverMs.HasValue && hoverMs.Value >= 0) scenePayload["hover_ms"] = hoverMs.Value;
            if (clickCount > 0) scenePayload["click_count"] = clickCount;
            if (!string.IsNullOrWhiteSpace(outcome)) scenePayload["outcome"] = outcome.Trim();

            SendEvent("gameplay", new Dictionary<string, object>(StringComparer.Ordinal)
            {
                { "action", "ui_" + resolvedInteraction },
                { "scene_name", screen },
                { "scenelytics", scenePayload },
            });
        }

        public bool TrackUIImpression(
            string elementId,
            string uiScreen = null,
            string elementType = "button",
            string label = null,
            float? elementW = null,
            float? elementH = null,
            Rect? normalizedScreenRect = null,
            bool force = false)
        {
            if (string.IsNullOrWhiteSpace(elementId)) return false;
            string cleanId = elementId.Trim();
            string screen = !string.IsNullOrWhiteSpace(uiScreen)
                ? uiScreen.Trim()
                : (!string.IsNullOrWhiteSpace(_currentUIScreen) ? _currentUIScreen : _currentSceneName);
            if (string.IsNullOrWhiteSpace(screen)) screen = "Default";

            string dedupKey = screen + "::" + cleanId;
            if (!force && _uiImpressionsSent.Contains(dedupKey)) return false;
            _uiImpressionsSent.Add(dedupKey);

            int visit = _uiScreenVisits.TryGetValue(screen, out int v) ? v : 1;
            TrackUI(
                cleanId,
                uiScreen: screen,
                elementType: elementType,
                label: label,
                interaction: "impression",
                hit: true,
                elementW: elementW,
                elementH: elementH,
                normalizedScreenRect: normalizedScreenRect,
                metadata: new Dictionary<string, object>(StringComparer.Ordinal) { { "visit", visit } });
            return true;
        }

        // =====================================================================
        // TELEMETRY INGESTION, SPAM GUARD, DEDUP, & BATCH FLUSHING
        // =====================================================================

        private void PurgeUnflushedSpam(string eventName, string actionStr)
        {
            int locked = _isFlushing ? _pendingBatchCount : 0;
            for (int i = _eventBuffer.Count - 1; i >= locked; i--)
            {
                var ev = _eventBuffer[i];
                if (ev.TryGetValue("event_name", out object en) && string.Equals(en?.ToString(), eventName, StringComparison.Ordinal))
                {
                    string evAct = string.Empty;
                    if (ev.TryGetValue("payload", out object plObj) && plObj is Dictionary<string, object> pl &&
                        pl.TryGetValue("action", out object actObj) && actObj != null)
                    {
                        evAct = actObj.ToString();
                    }

                    if (string.Equals(evAct, actionStr, StringComparison.Ordinal))
                    {
                        _eventBuffer.RemoveAt(i);
                        if (i < _bufferRaws.Count)
                        {
                            _bufferRaws.RemoveAt(i);
                        }
                        _offlineDirty = true;
                    }
                }
            }
        }

        private bool CheckStepSpam(string eventName, string actionStr, bool isExempt)
        {
            if (isExempt) return false;

            long nowMs = _host.GetTicksMs();
            if (_spamTracker.Count > 64)
            {
                var stale = new List<string>();
                foreach (var kvp in _spamTracker)
                {
                    if ((nowMs - kvp.Value.WinStartMs) > 10000 && nowMs >= kvp.Value.BlockedUntilMs)
                    {
                        stale.Add(kvp.Key);
                    }
                }
                foreach (string sk in stale) _spamTracker.Remove(sk);
            }

            string sig = eventName + "|" + actionStr;
            if (_spamTracker.TryGetValue(sig, out SpamRecord rec))
            {
                long df = _frame - rec.LastFrame;
                if (df >= 1 && df <= 2) rec.ConsecFrames += 1;
                else if (df > 2) rec.ConsecFrames = 1;
                rec.LastFrame = _frame;

                if ((nowMs - rec.WinStartMs) >= 1000)
                {
                    rec.WinStartMs = nowMs;
                    rec.WinCount = 1;
                }
                else
                {
                    rec.WinCount += 1;
                }
            }
            else
            {
                rec = new SpamRecord
                {
                    LastFrame = _frame,
                    ConsecFrames = 1,
                    WinStartMs = nowMs,
                    WinCount = 1,
                    WarnedMs = -99999,
                    BlockedUntilMs = 0,
                };
                _spamTracker[sig] = rec;
            }

            bool isLoopSpam = (rec.ConsecFrames >= 4) || (rec.WinCount > 12 && rec.ConsecFrames >= 3) || (nowMs < rec.BlockedUntilMs);
            if (isLoopSpam)
            {
                rec.BlockedUntilMs = nowMs + 2000;
                PurgeUnflushedSpam(eventName, actionStr);
                if ((nowMs - rec.WarnedMs) >= 10000)
                {
                    rec.WarnedMs = nowMs;
                    string label = string.IsNullOrEmpty(actionStr) ? eventName : (eventName + " / " + actionStr);
                    Log("errors", string.Format(
                        CultureInfo.InvariantCulture,
                        ">> LOGLUDO WARNING: Event '{0}' is being called repeatedly every frame (likely in Update/FixedUpdate). Blocked to prevent spam & wasted quota. Move it out of Update or use LogLudoSDK.AggregateAdd().",
                        label
                    ));
                }
                return true;
            }
            return false;
        }

        public void SendEvent(string eventName, IDictionary<string, object> payload = null)
        {
            if (!Initialized) Init();

            if (string.IsNullOrEmpty(eventName) || !AllowedCategories.Contains(eventName))
            {
                Log("errors", string.Format(
                    CultureInfo.InvariantCulture,
                    ">> LOGLUDO WARNING: Unknown event category '{0}'. Allowed categories: session_start, session_end, error, progression, monetization, gameplay, design, performance.",
                    eventName ?? string.Empty
                ));
                return;
            }

            bool isCriticalUnsampled = eventName == "error" || eventName == "monetization";
            if (!isCriticalUnsampled && !_isSessionSampled)
            {
                return;
            }

            var p = payload != null ? CloneDictionary(payload) : new Dictionary<string, object>(StringComparer.Ordinal);
            string actionStr = p.TryGetValue("action", out object actObj) && actObj != null ? actObj.ToString() : string.Empty;
            LogLudoPlaylytics.Instance?.RecordEvent(string.IsNullOrEmpty(actionStr) ? eventName : actionStr, eventName);
            bool isFunnel = p.TryGetValue("funnel_once", out object foObj) && ToBool(foObj, false);
            bool isLifecycle = eventName == "session_start" || eventName == "session_end";
            bool isCritical = isLifecycle || eventName == "error" || eventName == "monetization" || isFunnel;

            // 1. Loop / Update spam guard
            if (CheckStepSpam(eventName, actionStr, isLifecycle || isFunnel))
            {
                return;
            }

            // 2. Global rate limit (20/sec for non-critical events)
            long nowMs = _host.GetTicksMs();
            long curSec = nowMs / 1000L;
            if (curSec != _lastEventSecond)
            {
                _lastEventSecond = curSec;
                _eventsThisSecond = 0;
            }
            _eventsThisSecond += 1;

            if (_eventsThisSecond > 20 && !isCritical)
            {
                if ((nowMs - _rateWarnedMs) >= 5000)
                {
                    _rateWarnedMs = nowMs;
                    Log("errors", string.Format(
                        CultureInfo.InvariantCulture,
                        ">> LOGLUDO WARNING: Event rate limit (>20/sec) exceeded while logging '{0}'. Dropping excess events.",
                        eventName
                    ));
                }
                return;
            }

            if (_eventBuffer.Count >= (isCritical ? MaxOfflineEvents : 150))
            {
                return;
            }

            // 3. Spatial & SceneLytics normalization
            object trackTarget = null;
            if (p.TryGetValue("track_id", out object tidTop))
            {
                trackTarget = tidTop;
            }
            else if (p.TryGetValue("scenelytics", out object scTopObj) && scTopObj is Dictionary<string, object> scTop && scTop.TryGetValue("track_id", out object tidNested))
            {
                trackTarget = tidNested;
            }

            // Allow passing position: Vector2 / Vector3 directly in payload
            if (p.TryGetValue("position", out object posObj))
            {
                if (posObj is Vector2 v2)
                {
                    if (!p.ContainsKey("x")) p["x"] = (double)v2.x;
                    if (!p.ContainsKey("y")) p["y"] = (double)(-v2.y);
                    p.Remove("position");
                }
                else if (posObj is Vector3 v3)
                {
                    if (!p.ContainsKey("x")) p["x"] = (double)v3.x;
                    if (!p.ContainsKey("y")) p["y"] = _plane3d == "xy" ? (double)(-v3.y) : (double)(-v3.z);
                    p.Remove("position");
                }
            }

            string trackKey = trackTarget != null ? (trackTarget is string ts ? ts : _host.GetTargetKey(trackTarget)) : string.Empty;
            bool trackExists = trackTarget != null && (_host.IsTargetAlive(trackTarget) || (!string.IsNullOrEmpty(trackKey) && _trackedPaths.ContainsKey(trackKey)));
            bool hasCoords = p.ContainsKey("x") || p.ContainsKey("y") || p.ContainsKey("endX") || p.ContainsKey("endY") ||
                             p.ContainsKey("link_id") || p.ContainsKey("link_scope") || trackExists;

            if (hasCoords && !(p.TryGetValue("scenelytics", out object scExisting) && scExisting is Dictionary<string, object>))
            {
                p["scenelytics"] = new Dictionary<string, object>(StringComparer.Ordinal);
            }

            if (p.TryGetValue("scenelytics", out object sceneDictObj) && sceneDictObj is Dictionary<string, object> sceneDict)
            {
                string[] moveFields = { "x", "y", "endX", "endY", "link_id", "link_scope" };
                foreach (string field in moveFields)
                {
                    if (p.TryGetValue(field, out object fVal))
                    {
                        if (!sceneDict.ContainsKey(field))
                        {
                            sceneDict[field] = fVal;
                        }
                        p.Remove(field);
                    }
                }
                p.Remove("track_id");

                if (sceneDict.TryGetValue("link_scope", out object lsObj))
                {
                    string resolved = GetLink(lsObj?.ToString() ?? "default");
                    if (!string.IsNullOrEmpty(resolved) && !sceneDict.ContainsKey("link_id"))
                    {
                        sceneDict["link_id"] = resolved;
                    }
                    sceneDict.Remove("link_scope");
                }

                if (sceneDict.TryGetValue("link_id", out object lidObj))
                {
                    string lid = lidObj?.ToString()?.Trim() ?? string.Empty;
                    if (string.IsNullOrEmpty(lid))
                    {
                        sceneDict.Remove("link_id");
                    }
                    else
                    {
                        sceneDict["link_id"] = lid;
                    }
                }

                if (trackTarget != null)
                {
                    if (_host.TryGetTrackedCoords(trackTarget, string.Empty, out float tx, out float ty))
                    {
                        if (!sceneDict.ContainsKey("x")) sceneDict["x"] = (double)tx;
                        if (!sceneDict.ContainsKey("y")) sceneDict["y"] = (double)ty;
                    }
                    else if (!string.IsNullOrEmpty(trackKey) && _trackedPaths.TryGetValue(trackKey, out TrackedPathEntry trEntry) && trEntry.Points.Count > 0)
                    {
                        float[] lastPt = trEntry.Points[trEntry.Points.Count - 1];
                        if (!sceneDict.ContainsKey("x")) sceneDict["x"] = (double)lastPt[0];
                        if (!sceneDict.ContainsKey("y")) sceneDict["y"] = (double)lastPt[1];
                    }
                    sceneDict.Remove("track_id");
                }

                string[] coordKeys = { "x", "y", "endX", "endY" };
                foreach (string ck in coordKeys)
                {
                    if (sceneDict.TryGetValue(ck, out object cv) && TryToNumeric(cv, out double num))
                    {
                        sceneDict[ck] = Math.Round(num, 2);
                    }
                }

                if (!p.ContainsKey("room_name") && !p.ContainsKey("scene_name"))
                {
                    p["room_name"] = _currentSceneName;
                }
                else if (!p.ContainsKey("room_name") && p.TryGetValue("scene_name", out object snObj))
                {
                    p["room_name"] = snObj;
                }
            }

            p["build_type"] = IsDev ? "run" : "build";
            AttachExperimentContext(p);

            // 4. Canonical deduplication BEFORE attaching volatile recent_path breadcrumbs
            string dedupStr = LogLudoJson.Serialize(p);
            int minBuf = Math.Min(_eventBuffer.Count, _bufferRaws.Count);
            int checkStart = Math.Max(0, minBuf - 20);
            for (int i = minBuf - 1; i >= checkStart; i--)
            {
                if (_bufferRaws[i] == dedupStr &&
                    _eventBuffer[i].TryGetValue("event_name", out object bn) &&
                    string.Equals(bn?.ToString(), eventName, StringComparison.Ordinal))
                {
                    return;
                }
            }

            string dedupKey = eventName + "|" + dedupStr;
            for (int i = _recentEventHistory.Count - 1; i >= 0; i--)
            {
                DedupEntry entry = _recentEventHistory[i];
                if ((nowMs - entry.TimeMs) >= _dedupWindowMs)
                {
                    _recentEventHistory.RemoveAt(i);
                }
                else if (entry.Key == dedupKey)
                {
                    entry.TimeMs = nowMs;
                    if (IsDev && (nowMs - _dedupWarnedMs) >= 2000)
                    {
                        _dedupWarnedMs = nowMs;
                        Log("info", string.Format(
                            CultureInfo.InvariantCulture,
                            ">> LOGLUDO: Suppressed duplicate event '{0}' within {1}ms dedup window.",
                            eventName,
                            _dedupWindowMs
                        ));
                    }
                    return;
                }
            }

            _recentEventHistory.Add(new DedupEntry { Key = dedupKey, TimeMs = nowMs });
            if (_recentEventHistory.Count > DedupHistoryLimit)
            {
                _recentEventHistory.RemoveAt(0);
            }

            // 5. Attach minified recent_path only after dedup passes
            if (p.TryGetValue("scenelytics", out object scFinalObj) &&
                scFinalObj is Dictionary<string, object> sceneObj &&
                trackTarget != null &&
                !string.IsNullOrEmpty(trackKey) &&
                _trackedPaths.TryGetValue(trackKey, out TrackedPathEntry tracked))
            {
                double? cx = sceneObj.TryGetValue("x", out object cxObj) && TryToNumeric(cxObj, out double cxVal) ? cxVal : (double?)null;
                double? cy = sceneObj.TryGetValue("y", out object cyObj) && TryToNumeric(cyObj, out double cyVal) ? cyVal : (double?)null;
                string minified = MinifyPath(tracked.Points, cx, cy, tracked.MaxLen);
                if (!string.IsNullOrEmpty(minified))
                {
                    sceneObj["recent_path"] = minified;
                }
            }

            var envelope = new Dictionary<string, object>(StringComparer.Ordinal)
            {
                { "game_id", _gameId },
                { "game_version", _gameVersion },
                { "session_id", SessionId },
                { "event_name", eventName },
                { "sample_rate", isCriticalUnsampled ? 1.0 : _sessionSampleRate },
                { "payload", p },
            };
            _eventBuffer.Add(envelope);
            _bufferRaws.Add(dedupStr);
            _offlineDirty = true;

            if (_autoFlush)
            {
                bool flushNow = IsDev || (IsWeb && isCritical) || (_eventBuffer.Count >= _batchLimit);
                if (flushNow && !_isFlushing && nowMs >= _retryAfterMs)
                {
                    Flush(false);
                }
            }
        }

        public void Flush(bool force = false)
        {
            if (!Initialized) Init();

            if (!IsValidGameId(_gameId))
            {
                if (!_gameIdWarned)
                {
                    _gameIdWarned = true;
                    Log("errors", ">> LOGLUDO WARNING: Skipping flush because game_id is not configured.");
                }
                return;
            }

            if (_eventBuffer.Count == 0) return;

            if (_isFlushing)
            {
                _flushQueued = true;
                if (force) _flushQueuedForce = true;
                return;
            }

            long nowMs = _host.GetTicksMs();
            if (!force && nowMs < _retryAfterMs)
            {
                return;
            }

            _flushQueued = false;
            _flushQueuedForce = false;
            _lastFlushMs = nowMs;

            int count = Math.Min(_eventBuffer.Count, MaxBatchSize);
            var batch = _eventBuffer.GetRange(0, count);
            _pendingBatchCount = count;
            _isFlushing = true;

            string json = LogLudoJson.Serialize(batch);
            Log("verbose", ">> LOGLUDO PACKET OUTBOUND: " + json);

            string url = _apiUrl.TrimEnd('/');
            _host.SendTelemetryBatch(url, json, OnTelemetryRequestCompleted);
        }

        private void OnTelemetryRequestCompleted(bool transportSuccess, int responseCode)
        {
            if (transportSuccess && responseCode >= 200 && responseCode < 300)
            {
                Log("info", string.Format(CultureInfo.InvariantCulture, ">> LOGLUDO: Batch Accepted! ({0})", responseCode));
                ClearPending();
            }
            else if (responseCode >= 400 && responseCode < 500 && responseCode != 429)
            {
                Log("errors", string.Format(CultureInfo.InvariantCulture, ">> LOGLUDO: Permanent 4xx client error ({0}). Discarding rejected batch to prevent retry storm.", responseCode));
                ClearPending();
            }
            else
            {
                Log("errors", string.Format(CultureInfo.InvariantCulture, ">> LOGLUDO ERROR: HTTP {0} (success={1})", responseCode, transportSuccess));
                MarkFlushFailed();
            }
        }

        private void MarkFlushFailed()
        {
            _pendingBatchCount = 0;
            _isFlushing = false;
            _retryBackoffMs = _retryBackoffMs <= 0 ? 2000 : Math.Min(_retryBackoffMs * 2, 30000);
            _retryAfterMs = _host.GetTicksMs() + _retryBackoffMs;
            SaveOffline();
        }

        private void ClearPending()
        {
            int delCount = Math.Min(_pendingBatchCount, _eventBuffer.Count);
            if (delCount > 0)
            {
                _eventBuffer.RemoveRange(0, delCount);
                int rawDel = Math.Min(delCount, _bufferRaws.Count);
                if (rawDel > 0)
                {
                    _bufferRaws.RemoveRange(0, rawDel);
                }
                _offlineDirty = true;
            }
            _pendingBatchCount = 0;
            _isFlushing = false;
            _retryAfterMs = 0;
            _retryBackoffMs = 0;
            SaveOffline();

            if (_flushQueued || _eventBuffer.Count >= _batchLimit)
            {
                bool useForce = _flushQueuedForce;
                _flushQueued = false;
                _flushQueuedForce = false;
                Flush(useForce);
            }
        }

        public void EndSession(string exitState = "normal_quit")
        {
            if (!Initialized || _sessionEnded) return;
            _sessionEnded = true;

            long nowMs = _host.GetTicksMs();
            double sceneElapsedS = Math.Max(0.0, Math.Round((nowMs - _sceneEnterMs) / 100.0) / 10.0);
            if (!string.IsNullOrEmpty(_currentSceneName))
            {
                SendEvent("gameplay", new Dictionary<string, object>(StringComparer.Ordinal)
                {
                    { "action", "scene_exit" },
                    { "room_name", _currentSceneName },
                    { "scene_name", _currentSceneName },
                    { "next_scene", string.Empty },
                    { "duration_seconds", sceneElapsedS },
                    { "is_session_exit", true },
                    { "exit_state", exitState },
                });
            }

            var endPayload = new Dictionary<string, object>(StringComparer.Ordinal)
            {
                { "duration_seconds", Math.Max(0, (long)Math.Round((nowMs - _sessionStartMs) / 1000.0)) },
                { "exit_state", exitState },
                { "last_scene", string.IsNullOrEmpty(_currentSceneName) ? "main" : _currentSceneName },
            };

            var aggs = AggregateGetAll(true);
            foreach (var kvp in aggs)
            {
                endPayload[kvp.Key] = kvp.Value;
            }

            SendEvent("session_end", endPayload);
            SaveOffline();
            Flush(true);
        }

        // =====================================================================
        // HELPERS
        // =====================================================================

        private static Dictionary<string, object> CloneDictionary(IDictionary<string, object> src)
        {
            var copy = new Dictionary<string, object>(StringComparer.Ordinal);
            if (src == null) return copy;

            foreach (var kvp in src)
            {
                if (string.IsNullOrEmpty(kvp.Key)) continue;
                copy[kvp.Key] = CloneValue(kvp.Value);
            }
            return copy;
        }

        private static object CloneValue(object val)
        {
            if (val is IDictionary<string, object> d)
            {
                return CloneDictionary(d);
            }
            if (val is IDictionary rawDict)
            {
                var copy = new Dictionary<string, object>(StringComparer.Ordinal);
                foreach (DictionaryEntry entry in rawDict)
                {
                    string key = entry.Key?.ToString();
                    if (!string.IsNullOrEmpty(key))
                    {
                        copy[key] = CloneValue(entry.Value);
                    }
                }
                return copy;
            }
            if (val is List<string> strList)
            {
                return new List<string>(strList);
            }
            if (val is IList list && !(val is Array))
            {
                var copyList = new List<object>(list.Count);
                foreach (object item in list)
                {
                    copyList.Add(CloneValue(item));
                }
                return copyList;
            }
            return val;
        }

        private static bool TryToNumeric(object val, out double result)
        {
            switch (val)
            {
                case int i: result = i; return true;
                case long l: result = l; return true;
                case float f: result = f; return !float.IsNaN(f) && !float.IsInfinity(f);
                case double d: result = d; return !double.IsNaN(d) && !double.IsInfinity(d);
                case decimal dec: result = (double)dec; return true;
                case short s: result = s; return true;
                case byte b: result = b; return true;
                case uint ui: result = ui; return true;
                case ulong ul: result = ul; return true;
                default:
                    result = 0.0;
                    return false;
            }
        }

        private static int ToInt(object val, int fallback)
        {
            return TryToNumeric(val, out double d) ? (int)Math.Round(d) : fallback;
        }

        private static long ToLong(object val, long fallback)
        {
            return TryToNumeric(val, out double d) ? (long)Math.Round(d) : fallback;
        }

        private static double ToDouble(object val, double fallback)
        {
            return TryToNumeric(val, out double d) ? d : fallback;
        }

        private static bool ToBool(object val, bool fallback)
        {
            if (val is bool b) return b;
            if (val is string s && bool.TryParse(s, out bool parsed)) return parsed;
            if (TryToNumeric(val, out double d)) return Math.Abs(d) > 1e-9;
            return fallback;
        }

        private static double ClampDouble(double value, double min, double max)
        {
            if (value < min) return min;
            if (value > max) return max;
            return value;
        }
    }
}
