using System.Collections.Generic;

namespace LogLudo
{
    /// <summary>
    /// Typed configuration options for <see cref="LogLudoSDK.Configure(LogLudoOptions)"/> and <see cref="LogLudoSDK.Init(LogLudoOptions)"/>.
    /// Leave any field null to retain the value from <see cref="LogLudoSettings"/> or SDK defaults.
    /// </summary>
    public sealed class LogLudoOptions
    {
        public string GameId { get; set; }
        public string ApiUrl { get; set; }
        public string GameVersion { get; set; }
        public string LogLevel { get; set; }
        public bool? CaptureCrashes { get; set; }
        public bool? AutoPerformance { get; set; }
        public int? PerformanceDelayMs { get; set; }
        public int? PerformanceIntervalMs { get; set; }
        public bool? CaptureHotkeysEnabled { get; set; }
        public bool? CaptureRequireModifier { get; set; }
        public string Capture3dMode { get; set; }
        public int? CaptureTileSize { get; set; }
        public bool? AutoFlush { get; set; }
        public bool? AutoFlushOnSceneChange { get; set; }
        public int? BatchLimit { get; set; }
        public int? FlushIntervalMs { get; set; }
        public int? DedupWindowMs { get; set; }
        public double? DefaultExperimentPercentage { get; set; }
        public string StoragePrefix { get; set; }
        public Dictionary<string, object> SessionStartPayload { get; set; }
        public string BuildType { get; set; }
        public bool? Debug { get; set; }
        public string Plane3D { get; set; }
        public bool? PlaytestMode { get; set; }
    }
}
