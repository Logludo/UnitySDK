using UnityEngine;

namespace LogLudo
{
    /// <summary>
    /// Optional ScriptableObject configuration asset loaded from <c>Resources/LogLudoSettings</c>.
    /// Create and edit it via <b>Window → LogLudo → Settings</b> (or <b>Edit → Project Settings → LogLudo</b>).
    /// </summary>
    [CreateAssetMenu(fileName = "LogLudoSettings", menuName = "LogLudo/Settings", order = 100)]
    public sealed class LogLudoSettings : ScriptableObject
    {
        /// <summary>
        /// Replaced automatically by LogLudo Autolytics during GitHub repository integration.
        /// Any valid <see cref="gameId"/> set in a <c>Resources/LogLudoSettings</c> asset or via
        /// <see cref="LogLudoSDK.Configure(LogLudoOptions)"/> takes precedence at runtime.
        /// </summary>
        public const string EmbeddedGameId = "__LOGLUDO_INJECT_GAME_ID_HERE__";

        [Header("Project Identity")]
        [Tooltip("Your LogLudo Game ID. Replaced automatically by Autolytics or set here manually.")]
        public string gameId = EmbeddedGameId;

        [Tooltip("LogLudo ingestion API base URL.")]
        public string apiUrl = "https://api.logludo.com/v0";

        [Header("Lifecycle & Logging")]
        [Tooltip("Automatically initialize LogLudo before the first scene loads.")]
        public bool autoInitialize = true;

        [Tooltip("Minimum SDK log verbosity (silent, errors, info, verbose).")]
        public string logLevel = "info";

        [Tooltip("Automatically capture unhandled exceptions and replay fatal crash logs on next boot.")]
        public bool captureCrashes = true;

        [Header("Performance & Batching")]
        [Tooltip("Emit automatic FPS performance pings per scene.")]
        public bool autoPerformance = true;

        [Tooltip("Milliseconds after entering a scene before emitting the first performance ping.")]
        public int performanceDelayMs = 10000;

        [Tooltip("Optional recurring performance ping interval in milliseconds (0 disables recurring pings).")]
        public int performanceIntervalMs = 0;

        [Tooltip("Automatically flush queued events on interval, batch limit, and quit/pause.")]
        public bool autoFlush = true;

        [Tooltip("Automatically flush queued events whenever the active Unity scene changes.")]
        public bool autoFlushOnSceneChange = false;

        [Header("SceneLytics™ & Spatial Capture")]
        [Tooltip("Default 3D projection plane for Transform tracking ('xz' top-down or 'xy' side-scroller).")]
        public string plane3d = "xz";

        [Tooltip("Enable Ctrl+Shift+F9 (single scene) and Ctrl+Shift+F10 (all Build Settings scenes) capture hotkeys in Editor/Development builds.")]
        public bool captureHotkeysEnabled = true;

        [Tooltip("Require holding Ctrl+Shift with F9/F10 to trigger SceneLytics captures.")]
        public bool captureRequireModifier = true;

        [Tooltip("3D capture projection mode ('topdown' orthographic or 'camera' active viewport).")]
        public string capture3dMode = "topdown";

        [Tooltip("2D capture tile size in pixels (default 3000).")]
        public int captureTileSize = 3000;

        [Header("A/B Experiments")]
        [Tooltip("Default local rollout percentage (0-100) before server flags load when no explicit default is passed.")]
        [Range(0f, 100f)]
        public double defaultExperimentPercentage = 50.0;

        [Header("PlayLytics™ Playtest Export")]
        [Tooltip("When enabled for a Playtest Export, automatically displays the in-game feedback overlay (bottom-right, F8, prompt on exit).")]
        public bool playtestMode = false;
    }
}
