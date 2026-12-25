using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEngine;
using UnityEngine.Networking;
using UnityEngine.SceneManagement;
using LogLudo.Internal;

namespace LogLudo
{
    /// <summary>
    /// Persistent Unity runtime host for <see cref="LogLudoSDK"/>.
    /// Automatically bootstrapped before the first scene loads via <see cref="RuntimeInitializeOnLoadMethodAttribute"/>.
    /// </summary>
#if UNITY_6000_5_OR_NEWER
    [Unity.Scripting.LifecycleManagement.AutoStaticsCleanup]
#endif
    [DisallowMultipleComponent]
    public sealed partial class LogLudoBehaviour : MonoBehaviour, ILogLudoHost
    {
        private struct PendingLogError
        {
            public string Condition;
            public string StackTrace;
            public string Severity;
        }

        private static LogLudoBehaviour _instance;
        private static bool _quitting;

        private LogLudoCore _core;
        private LogLudoCapture _capture;
        private readonly object _fileLock = new object();
        private readonly object _errorQueueLock = new object();
        private readonly Queue<PendingLogError> _pendingLogErrors = new Queue<PendingLogError>();

        private long _startTicksMs;
        private string _persistentRoot;

        // Smoothed FPS counter
        private int _fpsFrames;
        private float _fpsTimer;
        private int _currentFps = 60;

        internal static LogLudoBehaviour Instance
        {
            get
            {
                if (_instance == null && !_quitting)
                {
                    EnsureInitialized();
                }
                return _instance;
            }
        }

        internal LogLudoCore Core => _core;
        internal LogLudoCapture Capture => _capture;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void AutoBootstrap()
        {
            LogLudoSettings settings = Resources.Load<LogLudoSettings>("LogLudoSettings");
            if (settings != null && !settings.autoInitialize)
            {
                return;
            }
            EnsureInitialized(settings);
        }

        internal static LogLudoBehaviour EnsureInitialized(LogLudoSettings loadedSettings = null)
        {
            if (_instance != null) return _instance;

#if UNITY_2022_3_OR_NEWER
            LogLudoBehaviour existing = FindAnyObjectByType<LogLudoBehaviour>();
#else
            LogLudoBehaviour existing = FindObjectOfType<LogLudoBehaviour>();
#endif
            if (existing != null)
            {
                _instance = existing;
                existing.InitializeHost(loadedSettings);
                return existing;
            }

            var go = new GameObject("[LogLudo]");
            DontDestroyOnLoad(go);
            _instance = go.AddComponent<LogLudoBehaviour>();
            _instance.InitializeHost(loadedSettings);
            return _instance;
        }

        private void Awake()
        {
            if (_instance != null && _instance != this)
            {
                Destroy(gameObject);
                return;
            }
            _instance = this;
            DontDestroyOnLoad(gameObject);
            if (_core == null)
            {
                InitializeHost(null);
            }
        }

        private void InitializeHost(LogLudoSettings preloadedSettings)
        {
            if (_core != null) return;

            _startTicksMs = Stopwatch.GetTimestamp() * 1000L / Math.Max(1L, Stopwatch.Frequency);
            _persistentRoot = Application.persistentDataPath;

            _core = new LogLudoCore(this);
            _capture = new LogLudoCapture(this, _core, this);

            LogLudoSettings settings = preloadedSettings != null
                ? preloadedSettings
                : Resources.Load<LogLudoSettings>("LogLudoSettings");
            _core.ApplySettingsAsset(settings, LogLudoSettings.EmbeddedGameId);

            SceneManager.activeSceneChanged += OnActiveSceneChanged;
            Application.logMessageReceivedThreaded += OnUnityLogMessageThreaded;
            Application.quitting += OnApplicationQuittingEvent;

            _core.Init();
            _capture.InitializeOnBoot();
            if (_core.PlaytestMode)
            {
                LogLudoSDK.EnablePlaylytics();
            }
        }

        private void OnDestroy()
        {
            if (_instance == this)
            {
                SceneManager.activeSceneChanged -= OnActiveSceneChanged;
                Application.logMessageReceivedThreaded -= OnUnityLogMessageThreaded;
                Application.quitting -= OnApplicationQuittingEvent;
                _core?.EndSession("destroy");
                _instance = null;
            }
        }

        private void Update()
        {
            if (_core == null) return;

            _fpsFrames++;
            _fpsTimer += Time.unscaledDeltaTime;
            if (_fpsTimer >= 0.5f)
            {
                _currentFps = Mathf.RoundToInt(_fpsFrames / _fpsTimer);
                _fpsFrames = 0;
                _fpsTimer = 0f;
            }

            DrainPendingLogErrors();
            _core.Tick();
            _capture?.PollHotkeys();
        }

        private void OnApplicationPause(bool pauseStatus)
        {
            if (pauseStatus)
            {
                _core?.OnApplicationPauseOrFocusLost();
            }
        }

        private void OnApplicationFocus(bool hasFocus)
        {
            if (!hasFocus)
            {
                _core?.OnApplicationPauseOrFocusLost();
            }
        }

        private void OnApplicationQuit()
        {
            _quitting = true;
            _core?.EndSession("normal_quit");
        }

        private void OnApplicationQuittingEvent()
        {
            _quitting = true;
            _core?.EndSession("normal_quit");
        }

        private void OnActiveSceneChanged(Scene oldScene, Scene newScene)
        {
            if (!string.IsNullOrEmpty(newScene.name))
            {
                _core?.OnSceneChanged(newScene.name);
            }
        }

        private void OnUnityLogMessageThreaded(string condition, string stackTrace, LogType type)
        {
            if (_core == null || !_core.CaptureCrashes) return;
            if (type != LogType.Exception && type != LogType.Assert) return;
            if (!string.IsNullOrEmpty(condition) && condition.Contains("LOGLUDO")) return;

            string severity = type == LogType.Exception ? "fatal_crash" : "error";

            // Persist fatal crashes immediately in case the player process aborts this frame
            if (severity == "fatal_crash")
            {
                try
                {
                    var crashPayload = new Dictionary<string, object>(StringComparer.Ordinal)
                    {
                        { "action", "fatal_crash" },
                        { "severity", "fatal_crash" },
                        { "message", condition ?? string.Empty },
                        { "error_message", condition ?? string.Empty },
                        { "stack_trace", stackTrace ?? string.Empty },
                        { "current_scene", _core.CurrentSceneName },
                        { "room_name", _core.CurrentSceneName },
                    };
                    WriteStorage("crash", LogLudoJson.Serialize(crashPayload));
                }
                catch
                {
                    // Never throw inside log callback
                }
            }

            lock (_errorQueueLock)
            {
                if (_pendingLogErrors.Count < 8)
                {
                    _pendingLogErrors.Enqueue(new PendingLogError
                    {
                        Condition = condition,
                        StackTrace = stackTrace,
                        Severity = severity,
                    });
                }
            }
        }

        private void DrainPendingLogErrors()
        {
            while (true)
            {
                PendingLogError item;
                lock (_errorQueueLock)
                {
                    if (_pendingLogErrors.Count == 0) break;
                    item = _pendingLogErrors.Dequeue();
                }
                _core.HandleError(item.Condition, item.StackTrace, item.Severity);
            }
        }

        // =====================================================================
        // ILogLudoHost IMPLEMENTATION
        // =====================================================================

        long ILogLudoHost.GetUtcUnixSeconds()
        {
            return DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        }

        long ILogLudoHost.GetTicksMs()
        {
            long now = Stopwatch.GetTimestamp() * 1000L / Math.Max(1L, Stopwatch.Frequency);
            return Math.Max(0L, now - _startTicksMs);
        }

        long ILogLudoHost.GetTicksUsec()
        {
            return Stopwatch.GetTimestamp() * 1000000L / Math.Max(1L, Stopwatch.Frequency);
        }

        private string StorageKey(string suffix)
        {
            string prefix = _core != null ? _core.StoragePrefix : "logludo";
            return string.Format(CultureInfo.InvariantCulture, "{0}_{1}", prefix, suffix);
        }

        public string ReadStorage(string suffix)
        {
#if UNITY_WEBGL && !UNITY_EDITOR
            return PlayerPrefs.GetString(StorageKey(suffix), string.Empty);
#else
            if (string.IsNullOrEmpty(_persistentRoot)) return string.Empty;
            string path = Path.Combine(_persistentRoot, StorageKey(suffix) + ".json");
            lock (_fileLock)
            {
                try
                {
                    return File.Exists(path) ? File.ReadAllText(path, Encoding.UTF8) : string.Empty;
                }
                catch
                {
                    return string.Empty;
                }
            }
#endif
        }

        public bool WriteStorage(string suffix, string content)
        {
#if UNITY_WEBGL && !UNITY_EDITOR
            try
            {
                PlayerPrefs.SetString(StorageKey(suffix), content ?? string.Empty);
                PlayerPrefs.Save();
                return true;
            }
            catch
            {
                return false;
            }
#else
            if (string.IsNullOrEmpty(_persistentRoot)) return false;
            string path = Path.Combine(_persistentRoot, StorageKey(suffix) + ".json");
            lock (_fileLock)
            {
                try
                {
                    Directory.CreateDirectory(_persistentRoot);
                    File.WriteAllText(path, content ?? string.Empty, Encoding.UTF8);
                    return true;
                }
                catch
                {
                    return false;
                }
            }
#endif
        }

        public void DeleteStorage(string suffix)
        {
#if UNITY_WEBGL && !UNITY_EDITOR
            PlayerPrefs.DeleteKey(StorageKey(suffix));
            PlayerPrefs.Save();
#else
            if (string.IsNullOrEmpty(_persistentRoot)) return;
            string path = Path.Combine(_persistentRoot, StorageKey(suffix) + ".json");
            lock (_fileLock)
            {
                try
                {
                    if (File.Exists(path)) File.Delete(path);
                }
                catch
                {
                    // Ignore
                }
            }
#endif
        }

        void ILogLudoHost.LogInfo(string message)
        {
            UnityEngine.Debug.Log(message);
        }

        void ILogLudoHost.LogWarning(string message)
        {
            UnityEngine.Debug.LogWarning(message);
        }

        void ILogLudoHost.SendTelemetryBatch(string url, string jsonBody, Action<bool, int> onComplete)
        {
            StartCoroutine(PostJsonRoutine(url, jsonBody, onComplete));
        }

        void ILogLudoHost.FetchExperiments(string url, Action<bool, int, string> onComplete)
        {
            StartCoroutine(GetTextRoutine(url, onComplete));
        }

        void ILogLudoHost.ScheduleExperimentTimeout(int timeoutMs, Action onTimeout)
        {
            StartCoroutine(DelayRoutine(timeoutMs / 1000f, onTimeout));
        }

        private IEnumerator PostJsonRoutine(string url, string jsonBody, Action<bool, int> onComplete)
        {
            byte[] bodyRaw = Encoding.UTF8.GetBytes(jsonBody ?? "[]");
            using (var req = new UnityWebRequest(url, UnityWebRequest.kHttpVerbPOST))
            {
                req.uploadHandler = new UploadHandlerRaw(bodyRaw);
                req.downloadHandler = new DownloadHandlerBuffer();
                req.timeout = 15;
                req.SetRequestHeader("Content-Type", "application/json");
                yield return req.SendWebRequest();

                bool ok = req.result == UnityWebRequest.Result.Success;
                int code = (int)req.responseCode;
                if (!ok && code >= 400 && code < 500 && code != 429)
                {
                    string body = req.downloadHandler?.text;
                    if (!string.IsNullOrEmpty(body))
                    {
                        _core?.Log("errors", string.Format(CultureInfo.InvariantCulture, ">> LOGLUDO API {0} ({1}): {2}", code, url, body));
                    }
                }
                onComplete?.Invoke(ok, code);
            }
        }

        private static IEnumerator GetTextRoutine(string url, Action<bool, int, string> onComplete)
        {
            using (var req = UnityWebRequest.Get(url))
            {
                req.timeout = 10;
                yield return req.SendWebRequest();

                bool ok = req.result == UnityWebRequest.Result.Success;
                string text = ok ? req.downloadHandler?.text : null;
                onComplete?.Invoke(ok, (int)req.responseCode, text);
            }
        }

        private static IEnumerator DelayRoutine(float seconds, Action callback)
        {
            yield return new WaitForSecondsRealtime(Mathf.Max(0.05f, seconds));
            callback?.Invoke();
        }

        LogLudoEnvironmentInfo ILogLudoHost.DetectEnvironment()
        {
            string platformName;
            string clientType;
            bool isWeb = false;

            switch (Application.platform)
            {
                case RuntimePlatform.WebGLPlayer:
                    platformName = "Web";
                    clientType = "Web";
                    isWeb = true;
                    break;
                case RuntimePlatform.Android:
                    platformName = "Android";
                    clientType = "Mobile";
                    break;
                case RuntimePlatform.IPhonePlayer:
                    platformName = "iOS";
                    clientType = "Mobile";
                    break;
                case RuntimePlatform.WindowsPlayer:
                case RuntimePlatform.WindowsEditor:
                    platformName = "Windows";
                    clientType = "Desktop";
                    break;
                case RuntimePlatform.OSXPlayer:
                case RuntimePlatform.OSXEditor:
                    platformName = "macOS";
                    clientType = "Desktop";
                    break;
                case RuntimePlatform.LinuxPlayer:
                case RuntimePlatform.LinuxEditor:
                case RuntimePlatform.LinuxServer:
                    platformName = "Linux";
                    clientType = "Desktop";
                    break;
                case RuntimePlatform.Switch:
                    platformName = "Switch";
                    clientType = "Console";
                    break;
                case RuntimePlatform.PS4:
                case RuntimePlatform.PS5:
                    platformName = "PlayStation";
                    clientType = "Console";
                    break;
                case RuntimePlatform.XboxOne:
                case RuntimePlatform.GameCoreXboxOne:
                case RuntimePlatform.GameCoreXboxSeries:
                    platformName = "Xbox";
                    clientType = "Console";
                    break;
                default:
                    platformName = Application.platform.ToString();
                    clientType = "Unknown";
                    break;
            }

            string deviceModel = SystemInfo.deviceModel;
            if (string.IsNullOrWhiteSpace(deviceModel) || deviceModel == "System Product Name" || deviceModel == "GenericDevice")
            {
                deviceModel = !string.IsNullOrWhiteSpace(SystemInfo.graphicsDeviceName)
                    ? SystemInfo.graphicsDeviceName
                    : SystemInfo.processorType;
            }
            if (isWeb)
            {
                deviceModel = ParseBrowserFromDeviceString(SystemInfo.deviceModel + " " + SystemInfo.operatingSystem);
            }

            return new LogLudoEnvironmentInfo
            {
                Platform = platformName,
                ClientType = clientType,
                OsInfo = string.IsNullOrWhiteSpace(SystemInfo.operatingSystem) ? platformName : SystemInfo.operatingSystem,
                DeviceModel = string.IsNullOrWhiteSpace(deviceModel) ? "Unknown" : deviceModel.Trim(),
                EngineVersion = Application.unityVersion,
                AppVersion = string.IsNullOrWhiteSpace(Application.version) ? "1.0.0" : Application.version,
                IsDebugBuild = UnityEngine.Debug.isDebugBuild || Application.isEditor,
                IsWeb = isWeb,
            };
        }

        private static string ParseBrowserFromDeviceString(string ua)
        {
            string low = (ua ?? string.Empty).ToLowerInvariant();
            if (low.Contains("edg")) return "Edge";
            if (low.Contains("opera") || low.Contains("opr")) return "Opera";
            if (low.Contains("chrome") || low.Contains("crios")) return "Chrome";
            if (low.Contains("firefox") || low.Contains("fxios")) return "Firefox";
            if (low.Contains("safari")) return "Safari";
            return "Browser";
        }

        bool ILogLudoHost.TryGetTrackedCoords(object target, string planeOverride, out float x, out float y)
        {
            x = 0f;
            y = 0f;
            Transform tr = ExtractTransform(target);
            if (tr == null) return false;

            Vector3 pos = tr.position;
            string plane = string.IsNullOrWhiteSpace(planeOverride) ? (_core?.Plane3d ?? "xz") : planeOverride.Trim().ToLowerInvariant();

            // Auto-detect 2D components or orthographic main camera when plane wasn't forced
            if (string.IsNullOrWhiteSpace(planeOverride))
            {
                bool has2D = tr.GetComponent<SpriteRenderer>() != null ||
                             tr.GetComponent<Collider2D>() != null ||
                             tr.GetComponent<Rigidbody2D>() != null;
                bool has3D = tr.GetComponent<MeshRenderer>() != null ||
                             tr.GetComponent<Collider>() != null ||
                             tr.GetComponent<Rigidbody>() != null;
                if (has2D && !has3D)
                {
                    plane = "xy";
                }
                else if (!has3D && Camera.main != null && Camera.main.orthographic)
                {
                    plane = "xy";
                }
            }

            if (plane == "xy" || plane == "2d")
            {
                x = pos.x;
                y = -pos.y;
            }
            else
            {
                x = pos.x;
                y = -pos.z;
            }
            return true;
        }

        bool ILogLudoHost.IsTargetAlive(object target)
        {
            if (target is UnityEngine.Object uo)
            {
                return uo != null;
            }
            return target != null;
        }

        private static string GetObjectKey(UnityEngine.Object obj)
        {
            if (obj == null) return string.Empty;
#if UNITY_6000_3_OR_NEWER
            return obj.GetEntityId().ToString();
#else
            return obj.GetInstanceID().ToString(CultureInfo.InvariantCulture);
#endif
        }

        string ILogLudoHost.GetTargetKey(object target)
        {
            if (target is Transform tr) return GetObjectKey(tr);
            if (target is GameObject go) return go != null ? GetObjectKey(go.transform) : string.Empty;
            if (target is Component comp) return comp != null ? GetObjectKey(comp.transform) : string.Empty;
            return target?.ToString() ?? string.Empty;
        }

        int ILogLudoHost.GetCurrentFps()
        {
            return Math.Max(1, _currentFps);
        }

        string ILogLudoHost.GetActiveSceneName()
        {
            Scene active = SceneManager.GetActiveScene();
            return active.IsValid() && !string.IsNullOrEmpty(active.name) ? active.name : "main";
        }

        private static Transform ExtractTransform(object target)
        {
            if (target is Transform tr) return tr != null ? tr : null;
            if (target is GameObject go) return go != null ? go.transform : null;
            if (target is Component comp) return comp != null ? comp.transform : null;
            return null;
        }
    }
}
