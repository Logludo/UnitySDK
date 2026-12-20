using System;
using System.Collections.Generic;
using UnityEngine;
using LogLudo.Internal;

namespace LogLudo
{
    /// <summary>
    /// Primary static C# API for the LogLudo Unity SDK.
    /// Automatically initializes before the first scene loads via <see cref="LogLudoBehaviour"/>.
    /// </summary>
    public static class LogLudoSDK
    {
        public static bool Initialized => LogLudoBehaviour.Instance != null && LogLudoBehaviour.Instance.Core.Initialized;
        public static string SessionId => LogLudoBehaviour.Instance?.Core.SessionId ?? string.Empty;
        public static int Bucket => LogLudoBehaviour.Instance?.Core.Bucket ?? 1;
        public static int DaysSinceInstall => LogLudoBehaviour.Instance?.Core.DaysSinceInstall ?? 0;
        public static int SessionCount => LogLudoBehaviour.Instance?.Core.SessionCount ?? 0;
        public static int ActiveMask => LogLudoBehaviour.Instance?.Core.ActiveMask ?? 0;
        public static bool IsFirstSessionToday => LogLudoBehaviour.Instance?.Core.IsFirstSessionToday ?? false;
        public static bool IsDev => LogLudoBehaviour.Instance?.Core.IsDev ?? false;
        public static bool IsWeb => LogLudoBehaviour.Instance?.Core.IsWeb ?? false;
        public static bool ExperimentsLoaded => LogLudoBehaviour.Instance?.Core.ExperimentsLoaded ?? false;
        public static IReadOnlyList<string> ActiveExperiments => LogLudoBehaviour.Instance?.Core.ActiveExperiments;
        public static IReadOnlyDictionary<string, bool> ExperimentFlags => LogLudoBehaviour.Instance?.Core.ExperimentFlags;

        public static event Action<Dictionary<string, bool>> OnExperimentsReady
        {
            add
            {
                var inst = LogLudoBehaviour.Instance;
                if (inst != null) inst.Core.ExperimentsReady += value;
            }
            remove
            {
                var inst = LogLudoBehaviour.Instance;
                if (inst != null) inst.Core.ExperimentsReady -= value;
            }
        }

        public static event Action<string, bool> OnCaptureCompleted
        {
            add
            {
                var inst = LogLudoBehaviour.Instance;
                if (inst != null) inst.Capture.CaptureCompleted += value;
            }
            remove
            {
                var inst = LogLudoBehaviour.Instance;
                if (inst != null) inst.Capture.CaptureCompleted -= value;
            }
        }

        /// <summary>Configures SDK options at runtime using a strongly-typed <see cref="LogLudoOptions"/> object.</summary>
        public static void Configure(LogLudoOptions options)
        {
            LogLudoBehaviour.Instance?.Core.Configure(options);
        }

        /// <summary>Configures SDK options at runtime using a dictionary (camelCase or snake_case keys).</summary>
        public static void Configure(IDictionary<string, object> options)
        {
            LogLudoBehaviour.Instance?.Core.Configure(options);
        }

        /// <summary>Initializes the SDK explicitly if auto-initialization is disabled.</summary>
        public static void Init(LogLudoOptions options = null)
        {
            LogLudoBehaviour.Instance?.Core.Init(options);
        }

        /// <summary>Initializes the SDK explicitly with dictionary options.</summary>
        public static void Init(IDictionary<string, object> options)
        {
            LogLudoBehaviour.Instance?.Core.Init(options);
        }

        /// <summary>Returns true when running in the Unity Editor or a Development Build.</summary>
        public static bool IsDevMode()
        {
            return IsDev;
        }

        /// <summary>
        /// Queues a telemetry event under an allowed category (<c>gameplay</c>, <c>progression</c>,
        /// <c>monetization</c>, <c>design</c>, <c>performance</c>, <c>error</c>).
        /// </summary>
        public static void SendEvent(string eventName, IDictionary<string, object> payload = null)
        {
            LogLudoBehaviour.Instance?.Core.SendEvent(eventName, payload);
        }

        /// <summary>
        /// Notifies LogLudo of an explicit stage/level change for games that swap level prefabs inside a single Unity scene.
        /// </summary>
        public static void EnterScene(string sceneName)
        {
            LogLudoBehaviour.Instance?.Core.EnterScene(sceneName);
        }

        /// <summary>Flushes buffered events immediately (respecting backoff unless <paramref name="force"/> is true).</summary>
        public static void Flush(bool force = false)
        {
            LogLudoBehaviour.Instance?.Core.Flush(force);
        }

        /// <summary>Flushes on the next scene transition, or toggles automatic flushing on every scene change.</summary>
        public static void FlushOnSceneEntry(bool? autoEnable = null)
        {
            LogLudoBehaviour.Instance?.Core.FlushOnSceneEntry(autoEnable);
        }

        /// <summary>Reports a caught runtime error or fatal crash.</summary>
        public static void HandleError(string message, string stackTrace = "", string severity = "error", IDictionary<string, object> extra = null)
        {
            LogLudoBehaviour.Instance?.Core.HandleError(message, stackTrace, severity, extra);
        }

        /// <summary>Reports a caught C# <see cref="Exception"/>.</summary>
        public static void HandleException(Exception ex, string severity = "fatal_crash", IDictionary<string, object> extra = null)
        {
            LogLudoBehaviour.Instance?.Core.HandleException(ex, severity, extra);
        }

        /// <summary>Accumulates high-frequency loop metrics (<c>"sum"</c>, <c>"average"</c>, or <c>"frequency"</c>) in memory.</summary>
        public static void AggregateAdd(string name, object value, string aggType = "sum")
        {
            LogLudoBehaviour.Instance?.Core.AggregateAdd(name, value, aggType);
        }

        /// <summary>Returns the formatted value of an aggregator and removes it.</summary>
        public static object AggregatePop(string name)
        {
            return LogLudoBehaviour.Instance?.Core.AggregatePop(name);
        }

        /// <summary>Returns all active aggregators as a dictionary (optionally clearing them).</summary>
        public static Dictionary<string, object> AggregateGetAll(bool pop = false)
        {
            return LogLudoBehaviour.Instance?.Core.AggregateGetAll(pop) ?? new Dictionary<string, object>();
        }

        /// <summary>Records a once-per-device progression funnel milestone.</summary>
        public static void FunnelStep(string stepId, IDictionary<string, object> payload = null)
        {
            LogLudoBehaviour.Instance?.Core.FunnelStep(stepId, payload);
        }

        /// <summary>Records a once-per-device progression funnel drop-off.</summary>
        public static void FunnelDropoff(string stepId, string reason = "abandoned", IDictionary<string, object> payload = null)
        {
            LogLudoBehaviour.Instance?.Core.FunnelDropoff(stepId, reason, payload);
        }

        /// <summary>Evaluates an A/B experiment flag with an explicit boolean fallback.</summary>
        public static bool Experiment(string experimentName, bool defaultValue = false)
        {
            var inst = LogLudoBehaviour.Instance;
            return inst != null ? inst.Core.Experiment(experimentName, defaultValue) : defaultValue;
        }

        /// <summary>Evaluates an A/B experiment flag with a deterministic local percentage rollout fallback (0-100).</summary>
        public static bool Experiment(string experimentName, double fallbackPercentage)
        {
            var inst = LogLudoBehaviour.Instance;
            return inst != null && inst.Core.Experiment(experimentName, fallbackPercentage);
        }

        /// <summary>Evaluates an A/B experiment flag with an explicit boolean default and fallback percentage.</summary>
        public static bool Experiment(string experimentName, bool defaultValue, double fallbackPercentage)
        {
            var inst = LogLudoBehaviour.Instance;
            return inst != null ? inst.Core.Experiment(experimentName, defaultValue, fallbackPercentage) : defaultValue;
        }

        /// <summary>Returns true once server or cached experiment flags have loaded.</summary>
        public static bool IsExperimentsReady()
        {
            return LogLudoBehaviour.Instance != null && LogLudoBehaviour.Instance.Core.IsExperimentsReady();
        }

        /// <summary>Invokes <paramref name="callback"/> once experiment flags finish loading or after <paramref name="timeoutMs"/>.</summary>
        public static void WhenExperimentsReady(Action callback, int timeoutMs = 500)
        {
            LogLudoBehaviour.Instance?.Core.WhenExperimentsReady(callback, timeoutMs);
        }

        /// <summary>Starts recording movement breadcrumbs for a <see cref="Transform"/> or <see cref="Component"/>. Call once in <c>Start()</c>.</summary>
        public static void TrackPath(Component target, int maxLength = 60, string plane = "")
        {
            if (target == null) return;
            LogLudoBehaviour.Instance?.Core.TrackPath(target.transform, maxLength, plane);
        }

        /// <summary>Starts recording movement breadcrumbs for a <see cref="GameObject"/>. Call once in <c>Start()</c>.</summary>
        public static void TrackPath(GameObject target, int maxLength = 60, string plane = "")
        {
            if (target == null) return;
            LogLudoBehaviour.Instance?.Core.TrackPath(target.transform, maxLength, plane);
        }

        /// <summary>
        /// Tracks a 3D spatial telemetry point in Unity world space (left-handed Y-up).
        /// Session IDs remain strictly ephemeral and in-memory per run.
        /// </summary>
        public static void Track3D(string eventName, Vector3 position, Vector3? lookDir = null, IDictionary<string, object> metadata = null)
        {
            var scenePayload = metadata != null
                ? new Dictionary<string, object>(metadata, StringComparer.Ordinal)
                : new Dictionary<string, object>(StringComparer.Ordinal);

            scenePayload["dimension"] = "3d";
            scenePayload["coord_system"] = "lh_y_up";
            if (!scenePayload.ContainsKey("scene_name"))
            {
                scenePayload["scene_name"] = UnityEngine.SceneManagement.SceneManager.GetActiveScene().name;
            }
            scenePayload["x"] = Math.Round(position.x, 3);
            scenePayload["y"] = Math.Round(position.y, 3);
            scenePayload["z"] = Math.Round(position.z, 3);

            if (lookDir.HasValue && lookDir.Value.sqrMagnitude > 0.0001f)
            {
                Vector3 n = lookDir.Value.normalized;
                scenePayload["look_dir"] = new[]
                {
                    Math.Round(n.x, 3),
                    Math.Round(n.y, 3),
                    Math.Round(n.z, 3),
                };
            }

            SendEvent("gameplay", new Dictionary<string, object>(StringComparer.Ordinal)
            {
                { "action", string.IsNullOrEmpty(eventName) ? "point" : eventName },
                { "scenelytics", scenePayload },
            });
        }

        /// <summary>Samples raw 2D coordinates under a custom string key.</summary>
        public static void SamplePath(string key, float x, float y, int maxLength = 60)
        {
            LogLudoBehaviour.Instance?.Core.SamplePath(key, x, y, maxLength);
        }

        /// <summary>Stops recording movement breadcrumbs for a <see cref="Component"/>.</summary>
        public static void StopTrackingPath(Component target)
        {
            if (target == null) return;
            LogLudoBehaviour.Instance?.Core.StopTrackingPath(target.transform);
        }

        /// <summary>Stops recording movement breadcrumbs for a <see cref="GameObject"/>.</summary>
        public static void StopTrackingPath(GameObject target)
        {
            if (target == null) return;
            LogLudoBehaviour.Instance?.Core.StopTrackingPath(target.transform);
        }

        /// <summary>Stops recording movement breadcrumbs for a custom string key.</summary>
        public static void StopTrackingPath(string key)
        {
            LogLudoBehaviour.Instance?.Core.StopTrackingPath(key);
        }

        /// <summary>Generates and stores a causal SceneLytics link ID under <paramref name="scope"/>.</summary>
        public static string StartLink(string scope = "default")
        {
            return LogLudoBehaviour.Instance?.Core.StartLink(scope) ?? string.Empty;
        }

        /// <summary>Returns the active causal SceneLytics link ID for <paramref name="scope"/>, or null.</summary>
        public static string GetLink(string scope = "default")
        {
            return LogLudoBehaviour.Instance?.Core.GetLink(scope);
        }

        /// <summary>Clears the active causal SceneLytics link ID for <paramref name="scope"/>.</summary>
        public static void ClearLink(string scope = "default")
        {
            LogLudoBehaviour.Instance?.Core.ClearLink(scope);
        }

        /// <summary>Sets the active UI screen or overlay context and resets per-screen impression deduplication.</summary>
        public static void EnterUIScreen(string screenName)
        {
            LogLudoBehaviour.Instance?.Core.EnterUIScreen(screenName);
        }

        /// <summary>Exits the active UI screen or overlay context.</summary>
        public static void ExitUIScreen(string screenName = null)
        {
            LogLudoBehaviour.Instance?.Core.ExitUIScreen(screenName);
        }

        /// <summary>
        /// Tracks an element-relative UI interaction using explicit normalized (u, v) coordinates.
        /// (0,0)=top-left, (0.5,0.5)=center, (1,1)=bottom-right; outside [0..1]=near-miss.
        /// </summary>
        public static void TrackUI(
            string elementId,
            Vector2 uv,
            string uiScreen = null,
            string elementType = "button",
            string label = null,
            string interaction = null,
            string inputType = null,
            bool? hit = null,
            int? hoverMs = null,
            string outcome = null,
            IDictionary<string, object> metadata = null)
        {
            LogLudoBehaviour.Instance?.Core.TrackUI(
                elementId,
                uv.x,
                uv.y,
                uiScreen,
                elementType,
                label,
                interaction,
                inputType,
                hit,
                viewportW: Screen.width,
                viewportH: Screen.height,
                hoverMs: hoverMs,
                outcome: outcome,
                metadata: metadata);
        }

        /// <summary>
        /// Tracks an element-relative UI interaction directly from a Unity <see cref="RectTransform"/>
        /// and screen-space pointer coordinate (works across all Canvas Scalers and aspect ratios).
        /// </summary>
        public static void TrackUI(
            string elementId,
            RectTransform rectTransform,
            Vector2 screenPoint,
            Camera uiCamera = null,
            string uiScreen = null,
            string elementType = "button",
            string label = null,
            string interaction = null,
            string inputType = null,
            int? hoverMs = null,
            string outcome = null,
            IDictionary<string, object> metadata = null)
        {
            if (rectTransform == null) return;
            if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(rectTransform, screenPoint, uiCamera, out Vector2 localPoint))
            {
                return;
            }
            Rect rect = rectTransform.rect;
            Vector2 uv = LogLudoCore.ComputeNormalizedElementUV(rect, localPoint);
            Rect? normScreenRect = ComputeNormalizedScreenRect(rectTransform, uiCamera);

            LogLudoBehaviour.Instance?.Core.TrackUI(
                elementId,
                uv.x,
                uv.y,
                uiScreen,
                elementType,
                label,
                interaction,
                inputType,
                elementW: rect.width,
                elementH: rect.height,
                viewportW: Screen.width,
                viewportH: Screen.height,
                normalizedScreenRect: normScreenRect,
                hoverMs: hoverMs,
                outcome: outcome,
                metadata: metadata);
        }

        /// <summary>Records a per-screen deduplicated UI element impression for CTR &amp; underutilization analytics.</summary>
        public static bool TrackUIImpression(
            string elementId,
            string uiScreen = null,
            string elementType = "button",
            string label = null,
            RectTransform rectTransform = null,
            Camera uiCamera = null,
            bool force = false)
        {
            var inst = LogLudoBehaviour.Instance;
            if (inst == null) return false;
            float? w = rectTransform != null ? rectTransform.rect.width : (float?)null;
            float? h = rectTransform != null ? rectTransform.rect.height : (float?)null;
            Rect? nr = rectTransform != null ? ComputeNormalizedScreenRect(rectTransform, uiCamera) : null;
            return inst.Core.TrackUIImpression(elementId, uiScreen, elementType, label, w, h, nr, force);
        }

        /// <summary>Finds the nearest UI candidate inside <paramref name="maxMargin"/> and logs a near-miss event.</summary>
        public static void TrackUIMiss(
            string screenName,
            Vector2 screenPoint,
            IEnumerable<RectTransform> candidates,
            Camera uiCamera = null,
            float maxMargin = 0.5f,
            string inputType = "")
        {
            if (candidates == null) return;
            RectTransform best = null;
            Vector2 bestUV = Vector2.zero;
            float bestDist = float.MaxValue;
            foreach (var rt in candidates)
            {
                if (rt == null || !rt.gameObject.activeInHierarchy) continue;
                if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(rt, screenPoint, uiCamera, out Vector2 lp)) continue;
                Rect r = rt.rect;
                if (r.width <= 0f || r.height <= 0f) continue;
                Vector2 uv = LogLudoCore.ComputeNormalizedElementUV(r, lp);
                if (uv.x >= 0f && uv.x <= 1f && uv.y >= 0f && uv.y <= 1f) return;
                float dx = uv.x < 0f ? -uv.x : (uv.x > 1f ? uv.x - 1f : 0f);
                float dy = uv.y < 0f ? -uv.y : (uv.y > 1f ? uv.y - 1f : 0f);
                if (dx <= maxMargin && dy <= maxMargin)
                {
                    float dist = Mathf.Sqrt(dx * dx + dy * dy);
                    if (dist < bestDist)
                    {
                        bestDist = dist;
                        best = rt;
                        bestUV = uv;
                    }
                }
            }
            if (best != null)
            {
                LogLudoBehaviour.Instance?.Core.TrackUI(
                    best.gameObject.name,
                    bestUV.x,
                    bestUV.y,
                    uiScreen: screenName,
                    interaction: "miss",
                    inputType: string.IsNullOrEmpty(inputType) ? null : inputType,
                    hit: false,
                    elementW: best.rect.width,
                    elementH: best.rect.height,
                    viewportW: Screen.width,
                    viewportH: Screen.height,
                    normalizedScreenRect: ComputeNormalizedScreenRect(best, uiCamera));
            }
        }

        private static Rect? ComputeNormalizedScreenRect(RectTransform rt, Camera uiCamera)
        {
            if (rt == null || Screen.width <= 0 || Screen.height <= 0) return null;
            var corners = new Vector3[4];
            rt.GetWorldCorners(corners);
            Vector2 bl = RectTransformUtility.WorldToScreenPoint(uiCamera, corners[0]);
            Vector2 tr = RectTransformUtility.WorldToScreenPoint(uiCamera, corners[2]);
            float x = bl.x / Screen.width;
            float w = (tr.x - bl.x) / Screen.width;
            float y = 1f - (tr.y / Screen.height);
            float h = (tr.y - bl.y) / Screen.height;
            if (w <= 0f || h <= 0f) return null;
            return new Rect(x, y, w, h);
        }

        /// <summary>Captures the active 2D or 3D scene and uploads it to SceneLytics (Editor / Development builds only).</summary>
        public static bool CaptureScene(string sceneNameOverride = "")
        {
            return LogLudoBehaviour.Instance != null && LogLudoBehaviour.Instance.Capture.CaptureScene(sceneNameOverride);
        }

        /// <summary>Tours all scenes in Build Settings and captures them to SceneLytics (Editor / Development builds only).</summary>
        public static bool CaptureAllScenes()
        {
            return LogLudoBehaviour.Instance != null && LogLudoBehaviour.Instance.Capture.CaptureAllScenes();
        }

        /// <summary>Enables the in-game PlayLytics playtester overlay, freeze-frame annotations, and exit upload prompt.</summary>
        public static LogLudoPlaylytics EnablePlaylytics(PlaylyticsOptions options = null)
        {
            var inst = LogLudoBehaviour.Instance;
            if (inst == null) return null;
            if (LogLudoPlaylytics.Instance != null) return LogLudoPlaylytics.Instance;
            var overlay = inst.gameObject.AddComponent<LogLudoPlaylytics>();
            overlay.Initialize(
                inst.Core.GameId,
                inst.Core.SessionId,
                inst.Core.GameVersion,
                UnityEngine.SceneManagement.SceneManager.GetActiveScene().name,
                options
            );
            return overlay;
        }

        /// <summary>Opens the PlayLytics freeze-frame annotation overlay programmatically.</summary>
        public static void OpenPlaylyticsFeedback()
        {
            LogLudoPlaylytics.Instance?.OpenFeedback();
        }

        /// <summary>Opens the PlayLytics final feedback & upload modal.</summary>
        public static void FinishPlaytest()
        {
            LogLudoPlaylytics.Instance?.OpenFinish();
        }
    }
}
