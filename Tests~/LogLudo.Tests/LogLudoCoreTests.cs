using System;
using System.Collections.Generic;
using LogLudo.Internal;
using UnityEngine;
using Xunit;

namespace LogLudo.Tests
{
    internal sealed class MockLogLudoHost : ILogLudoHost
    {
        public long UtcSeconds = 1765728000;
        public long TicksMs = 1000;
        public long TicksUsec = 1000000;
        public bool IsDebugBuild = true;
        public bool IsWeb = false;
        public string ActiveScene = "Level_1";
        public int CurrentFps = 60;

        public readonly Dictionary<string, string> Storage = new Dictionary<string, string>(StringComparer.Ordinal);
        public readonly List<string> Warnings = new List<string>();
        public readonly List<string> Infos = new List<string>();
        public readonly List<(string Url, string Body)> PostedBatches = new List<(string, string)>();

        public Func<string, (bool Success, int Status, string Body)> ExperimentsHandler;
        public Action PendingExperimentTimeout;
        public Action<bool, int> LastTelemetryCallback;
        public Action<bool, int, string> LastExperimentsCallback;
        public bool HoldTelemetryRequests;
        public bool HoldExperimentRequests;

        public readonly Dictionary<object, (float X, float Y)> Coords = new Dictionary<object, (float, float)>();
        public readonly HashSet<object> DeadTargets = new HashSet<object>();

        public long GetUtcUnixSeconds() => UtcSeconds;
        public long GetTicksMs() => TicksMs;
        public long GetTicksUsec() => TicksUsec++;

        public string ReadStorage(string suffix) => Storage.TryGetValue(suffix, out string val) ? val : string.Empty;

        public bool WriteStorage(string suffix, string content)
        {
            Storage[suffix] = content;
            return true;
        }

        public void DeleteStorage(string suffix) => Storage.Remove(suffix);
        public void LogInfo(string message) => Infos.Add(message);
        public void LogWarning(string message) => Warnings.Add(message);

        public void SendTelemetryBatch(string url, string jsonBody, Action<bool, int> onComplete)
        {
            PostedBatches.Add((url, jsonBody));
            if (HoldTelemetryRequests)
            {
                LastTelemetryCallback = onComplete;
            }
            else
            {
                onComplete(true, 200);
            }
        }

        public void FetchExperiments(string url, Action<bool, int, string> onComplete)
        {
            if (HoldExperimentRequests)
            {
                LastExperimentsCallback = onComplete;
                return;
            }
            if (ExperimentsHandler != null)
            {
                var res = ExperimentsHandler(url);
                onComplete(res.Success, res.Status, res.Body);
            }
        }

        public void ScheduleExperimentTimeout(int timeoutMs, Action onTimeout)
        {
            PendingExperimentTimeout = onTimeout;
        }

        public LogLudoEnvironmentInfo DetectEnvironment() => new LogLudoEnvironmentInfo
        {
            Platform = IsWeb ? "Web" : "macOS",
            ClientType = IsWeb ? "Web" : "Desktop",
            OsInfo = "macOS 15",
            DeviceModel = "TestRunner",
            EngineVersion = "2022.3.10f1",
            AppVersion = "1.2.3",
            IsDebugBuild = IsDebugBuild,
            IsWeb = IsWeb,
        };

        public bool TryGetTrackedCoords(object target, string planeOverride, out float x, out float y)
        {
            if (target != null && Coords.TryGetValue(target, out var pt))
            {
                x = pt.X;
                y = pt.Y;
                return true;
            }
            x = 0f;
            y = 0f;
            return false;
        }

        public bool IsTargetAlive(object target) => target != null && !DeadTargets.Contains(target);
        public string GetTargetKey(object target) => target?.GetHashCode().ToString() ?? string.Empty;
        public int GetCurrentFps() => CurrentFps;
        public string GetActiveSceneName() => ActiveScene;
    }

    public class LogLudoCoreTests
    {
        private static LogLudoCore CreateCore(out MockLogLudoHost host, bool autoFlush = false)
        {
            host = new MockLogLudoHost();
            var core = new LogLudoCore(host);
            core.Configure(new LogLudoOptions
            {
                GameId = "test_unity_game",
                ApiUrl = "https://api.logludo.com/v0",
                AutoFlush = autoFlush,
                Debug = true,
            });
            core.Init();
            return core;
        }

        [Fact]
        public void Initialization_SetsCohortAndQueuesSessionStart()
        {
            var core = CreateCore(out var host);
            Assert.True(core.Initialized);
            Assert.InRange(core.Bucket, 1, 10);
            Assert.Equal(1, core.SessionCount);
            Assert.Equal(1, core.EventBufferCount);

            var startEv = core.EventBuffer[0];
            Assert.Equal("session_start", startEv["event_name"]);
            Assert.Equal("test_unity_game", startEv["game_id"]);
            Assert.Equal("1.2.3", startEv["game_version"]);

            var pl = (Dictionary<string, object>)startEv["payload"];
            Assert.Equal("Unity", pl["sdk_engine"]);
            Assert.Equal("unity-1.0.1", pl["sdk_version"]);
            Assert.Equal("Level_1", pl["scene_name"]);
            Assert.Equal("run", pl["build_type"]);
            Assert.True(host.Storage.ContainsKey("device"));
        }

        [Fact]
        public void JsonSerializerAndParser_HandlesUnityTypesAndEscapes()
        {
            var dict = new Dictionary<string, object>
            {
                { "text", "line1\n\"quoted\"\\slash" },
                { "pos2", new Vector2(12.345f, -6.789f) },
                { "pos3", new Vector3(1.5f, 2.5f, 3.5f) },
                { "tint", new Color(1f, 0f, 0.5f, 1f) },
                { "nan", double.NaN },
                { "flag", true },
                { "count", 42 },
            };

            string json = LogLudoJson.Serialize(dict);
            var parsed = LogLudoJson.DeserializeObject(json);
            Assert.NotNull(parsed);
            Assert.Equal("line1\n\"quoted\"\\slash", parsed["text"]);
            Assert.Equal(true, parsed["flag"]);
            Assert.Equal(42L, parsed["count"]);
            Assert.Equal(0L, parsed["nan"]);
            Assert.Equal("#FF0080FF", parsed["tint"]);
            var pos3 = (Dictionary<string, object>)parsed["pos3"];
            Assert.Equal(1.5, Convert.ToDouble(pos3["x"]), 2);
            Assert.Equal(3.5, Convert.ToDouble(pos3["z"]), 2);
        }

        [Fact]
        public void Aggregators_SumAverageFrequency_PopAndFlushOnSessionEnd()
        {
            var core = CreateCore(out var host);

            core.AggregateAdd("coins_spent", 25, "sum");
            core.AggregateAdd("coins_spent", 15, "sum");
            Assert.Equal(40L, core.AggregatePop("coins_spent"));
            Assert.Null(core.AggregatePop("coins_spent"));

            core.AggregateAdd("frame_ms", 16.0, "average");
            core.AggregateAdd("frame_ms", 20.0, "average");
            Assert.Equal(18.0, Convert.ToDouble(core.AggregatePop("frame_ms")), 5);

            core.AggregateAdd("weapon", "sword", "frequency");
            core.AggregateAdd("weapon", "sword", "frequency");
            core.AggregateAdd("weapon", "bow", "frequency");
            var freq = (List<Dictionary<string, object>>)core.AggregatePop("weapon");
            Assert.Equal(2, freq.Count);
            Assert.Equal("sword", freq[0]["item"]);
            Assert.Equal(2, freq[0]["count"]);

            core.AggregateAdd("shots_fired", 7, "sum");
            host.HoldTelemetryRequests = true;
            core.EndSession("normal_quit");
            Assert.NotEmpty(host.PostedBatches);
            var flushed = LogLudoJson.DeserializeArray(host.PostedBatches[host.PostedBatches.Count - 1].Body);
            var endEv = (Dictionary<string, object>)flushed[flushed.Count - 1];
            Assert.Equal("session_end", endEv["event_name"]);
            var endPl = (Dictionary<string, object>)endEv["payload"];
            Assert.Equal(7L, endPl["shots_fired"]);
            Assert.Empty(core.AggregateGetAll());
        }

        [Fact]
        public void Funnels_DeduplicateCaseInsensitivelyAndTrackPriorSteps()
        {
            var core = CreateCore(out _);

            core.FunnelStep("Tutorial_Start");
            core.FunnelStep("tutorial_start");
            core.FunnelStep("tutorial_jump", new Dictionary<string, object> { { "height", 2.5 } });
            core.FunnelDropoff("tutorial_jump", "quit"); // Already completed -> ignored
            core.FunnelDropoff("boss_1", "died");
            core.FunnelDropoff("boss_1", "died"); // Duplicate dropoff -> ignored

            var prog = new List<Dictionary<string, object>>();
            foreach (var ev in core.EventBuffer)
            {
                if (Equals(ev["event_name"], "progression")) prog.Add(ev);
            }

            Assert.Equal(3, prog.Count);
            var jumpPl = (Dictionary<string, object>)prog[1]["payload"];
            Assert.Equal("funnel_step", jumpPl["action"]);
            Assert.Contains("tutorial_start", (List<string>)jumpPl["prior_steps"]);

            var dropPl = (Dictionary<string, object>)prog[2]["payload"];
            Assert.Equal("dropoff", dropPl["action"]);
            Assert.Equal("died", dropPl["dropoff_reason"]);
        }

        [Fact]
        public void Experiments_DeterministicFallbackAndRetroactiveTagging()
        {
            var host = new MockLogLudoHost { HoldExperimentRequests = true };
            var core = new LogLudoCore(host);
            core.Configure(new LogLudoOptions
            {
                GameId = "test_unity_game",
                AutoFlush = false,
            });
            core.Init();

            // Before server flags return, local deterministic fallback works consistently
            bool a = core.Experiment("fast_respawn", 50);
            bool b = core.Experiment("fast_respawn", 50);
            Assert.Equal(a, b);

            // Register callback while request is in flight, then complete server response
            bool callbackFired = false;
            core.WhenExperimentsReady(() => callbackFired = true, 500);
            Assert.NotNull(host.LastExperimentsCallback);
            host.LastExperimentsCallback(true, 200, "{\"success\":true,\"experiments\":[\"boss_hp_buff\"],\"flags\":{\"boss_hp_buff\":true,\"double_coins\":false}}");

            Assert.True(core.IsExperimentsReady());
            Assert.True(core.Experiment("boss_hp_buff", false));
            Assert.False(core.Experiment("double_coins", true));
            Assert.True(callbackFired);

            // session_start buffered before fetch should now have retroactive flags
            var startPl = (Dictionary<string, object>)core.EventBuffer[0]["payload"];
            Assert.True(startPl.ContainsKey("experiment_flags"));
        }

        [Fact]
        public void SceneLytics_PathMinificationLinksAndDedup()
        {
            var core = CreateCore(out var host);
            var player = new object();
            host.Coords[player] = (0f, 0f);

            string linkId = core.StartLink("combat");
            Assert.StartsWith("combat_", linkId);

            string minified = LogLudoCore.MinifyPath(new List<float[]>
            {
                new[] { 0f, 0f },
                new[] { 5f, 0f },
                new[] { 10f, 0f },
                new[] { 20f, 15f },
            }, 20, 15, 60);
            Assert.Equal("0,0;10,0;20,15", minified);

            core.TrackPath(player, 60);
            host.TicksMs += 100;
            core.Tick();
            host.Coords[player] = (10f, 0f);
            host.TicksMs += 100;
            core.Tick();
            host.Coords[player] = (20f, 15f);
            host.TicksMs += 100;
            core.Tick();

            core.SendEvent("gameplay", new Dictionary<string, object>
            {
                { "action", "player_death" },
                { "track_id", player },
                { "link_scope", "combat" },
                { "scenelytics", new Dictionary<string, object> { { "type", "point" }, { "pointType", "x" }, { "color", "red" } } },
            });

            // Identical event within dedup window is suppressed
            core.SendEvent("gameplay", new Dictionary<string, object>
            {
                { "action", "player_death" },
                { "track_id", player },
                { "link_scope", "combat" },
                { "scenelytics", new Dictionary<string, object> { { "type", "point" }, { "pointType", "x" }, { "color", "red" } } },
            });

            var deaths = new List<Dictionary<string, object>>();
            foreach (var ev in core.EventBuffer)
            {
                if (Equals(ev["event_name"], "gameplay"))
                {
                    var pl = (Dictionary<string, object>)ev["payload"];
                    if (Equals(pl["action"], "player_death")) deaths.Add(pl);
                }
            }

            Assert.Single(deaths);
            var sc = (Dictionary<string, object>)deaths[0]["scenelytics"];
            Assert.Equal(linkId, sc["link_id"]);
            Assert.Equal("0,0;10,0;20,15", sc["recent_path"]);
            Assert.Equal("Level_1", deaths[0]["room_name"]);
        }

        [Fact]
        public void SpamGuard_And_InvalidCategory_And_CrashRecovery()
        {
            var core = CreateCore(out var host);

            int beforeInvalid = core.EventBufferCount;
            core.SendEvent("not_a_real_category", new Dictionary<string, object> { { "foo", "bar" } });
            Assert.Equal(beforeInvalid, core.EventBufferCount);

            // Simulate Update loop spam over 5 consecutive frames
            for (int i = 0; i < 6; i++)
            {
                core.Tick();
                core.SendEvent("gameplay", new Dictionary<string, object> { { "action", "frame_spam" } });
            }
            int spamCount = 0;
            foreach (var ev in core.EventBuffer)
            {
                if (Equals(ev["event_name"], "gameplay"))
                {
                    var pl = (Dictionary<string, object>)ev["payload"];
                    if (Equals(pl["action"], "frame_spam")) spamCount++;
                }
            }
            Assert.Equal(0, spamCount);
            Assert.NotEmpty(host.Warnings);

            // Fatal crash persists to crash storage and replays on next boot
            core.HandleError("NullReferenceException", "at Player.Move()", "fatal_crash");
            Assert.True(host.Storage.ContainsKey("crash"));

            var nextBoot = new LogLudoCore(host);
            nextBoot.Configure(new LogLudoOptions { GameId = "test_unity_game", AutoFlush = false });
            nextBoot.Init();
            Assert.False(host.Storage.ContainsKey("crash"));
            bool replayed = false;
            foreach (var ev in nextBoot.EventBuffer)
            {
                if (Equals(ev["event_name"], "error")) replayed = true;
            }
            Assert.True(replayed);
        }

        [Fact]
        public void Flush_BatchesAndSucceeds_AndHandlesRetryAnd4xx()
        {
            var core = CreateCore(out var host, autoFlush: true);
            core.SendEvent("gameplay", new Dictionary<string, object> { { "action", "jump" } });
            Assert.NotEmpty(host.PostedBatches);
            Assert.Equal("https://api.logludo.com/v0", host.PostedBatches[0].Url);
            Assert.Equal(0, core.EventBufferCount);

            // Simulate transient 503 failure -> retains buffer & persists offline
            host.HoldTelemetryRequests = true;
            core.SendEvent("gameplay", new Dictionary<string, object> { { "action", "retry_me" } });
            Assert.Equal(1, core.EventBufferCount);
            host.LastTelemetryCallback(false, 503);
            Assert.Equal(1, core.EventBufferCount);
            Assert.True(host.Storage.ContainsKey("offline"));

            // Simulate permanent 404 (UnityWebRequest sets transportSuccess=false on ProtocolError) -> discards rejected batch cleanly
            core.Flush(true);
            host.LastTelemetryCallback(false, 404);
            Assert.Equal(0, core.EventBufferCount);
        }

        [Fact]
        public void Init_DiscardsOfflineEventsFromStaleOrDifferentGameId()
        {
            var host = new MockLogLudoHost();
            host.Storage["offline"] = "[{\"game_id\":\"00000000-0000-0000-0000-000000000000\",\"event_name\":\"gameplay\"},{\"game_id\":\"__LOGLUDO_INJECT_GAME_ID_HERE__\",\"event_name\":\"gameplay\"},{\"game_id\":\"11111111-1111-4111-8111-111111111111\",\"event_name\":\"gameplay\"}]";
            var core = new LogLudoCore(host);
            core.Configure(new LogLudoOptions
            {
                GameId = "11111111-1111-4111-8111-111111111111",
                AutoFlush = false,
                AutoPerformance = false,
                CaptureCrashes = false,
            });
            core.Init();

            // Only the matching offline event + session_start should be buffered
            Assert.Equal(2, core.EventBufferCount);
            Assert.All(core.EventBuffer, ev => Assert.Equal("11111111-1111-4111-8111-111111111111", ev["game_id"]));
        }

        [Fact]
        public void EnterScene_EmitsSceneExitWithDuration()
        {
            var core = CreateCore(out var host, autoFlush: false);
            host.TicksMs += 2500;
            core.EnterScene("BossArena");

            Dictionary<string, object> exitPl = null;
            foreach (var ev in core.EventBuffer)
            {
                if (Equals(ev["event_name"], "gameplay"))
                {
                    var pl = (Dictionary<string, object>)ev["payload"];
                    if (Equals(pl["action"], "scene_exit")) exitPl = pl;
                }
            }
            Assert.NotNull(exitPl);
            Assert.Equal("Level_1", exitPl["scene_name"]);
            Assert.Equal("BossArena", exitPl["next_scene"]);
            Assert.Equal(2.5, Convert.ToDouble(exitPl["duration_seconds"]), 1);
        }

        [Fact]
        public void ScenelyticsUI_NormalizesUV_DetectsMissesRageClicksAndDedupesImpressions()
        {
            var rect = new Rect(-100f, -30f, 200f, 60f);
            // Center of centered RectTransform -> (0.5, 0.5)
            var centerUV = LogLudoCore.ComputeNormalizedElementUV(rect, new Vector2(0f, 0f));
            Assert.Equal(0.5f, centerUV.x, 3);
            Assert.Equal(0.5f, centerUV.y, 3);
            // Top-left corner in Unity bottom-up coords (-100, +30) -> (0, 0) canonical top-down
            var tlUV = LogLudoCore.ComputeNormalizedElementUV(rect, new Vector2(-100f, 30f));
            Assert.Equal(0f, tlUV.x, 3);
            Assert.Equal(0f, tlUV.y, 3);

            var core = CreateCore(out var host, autoFlush: false);
            core.Configure(new Dictionary<string, object> { { "dedupWindowMs", 0 } });
            core.EnterUIScreen("MainMenu");

            core.TrackUI("btn_play", u: 0.75f, v: 0.25f, elementW: 200f, elementH: 60f, inputType: "touch");
            core.TrackUI("btn_play", u: -0.2f, v: 0.5f, elementW: 200f, elementH: 60f, inputType: "touch");

            // Rage click burst (3 hits within 800ms)
            core.TrackUI("btn_shop", u: 0.5f, v: 0.5f);
            host.TicksMs += 150;
            core.TrackUI("btn_shop", u: 0.52f, v: 0.48f);
            host.TicksMs += 150;
            core.TrackUI("btn_shop", u: 0.49f, v: 0.51f);

            Assert.True(core.TrackUIImpression("btn_play"));
            Assert.False(core.TrackUIImpression("btn_play"));
            core.EnterUIScreen("MainMenu");
            Assert.True(core.TrackUIImpression("btn_play"));

            var uiPayloads = new List<Dictionary<string, object>>();
            foreach (var ev in core.EventBuffer)
            {
                var pl = ev["payload"] as Dictionary<string, object>;
                if (pl != null && pl.TryGetValue("scenelytics", out var scObj) && scObj is Dictionary<string, object> sc && Equals(sc["dimension"], "ui"))
                {
                    uiPayloads.Add(sc);
                }
            }

            Assert.Equal(7, uiPayloads.Count);
            Assert.Equal(true, uiPayloads[0]["hit"]);
            Assert.Equal("click", uiPayloads[0]["interaction"]);
            Assert.Equal(false, uiPayloads[1]["hit"]);
            Assert.Equal("miss", uiPayloads[1]["interaction"]);
            Assert.Equal("rage_click", uiPayloads[4]["interaction"]);
            Assert.Equal(3, Convert.ToInt32(uiPayloads[4]["click_count"]));
        }
    }
}
