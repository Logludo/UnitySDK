using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using UnityEngine;
using UnityEngine.Networking;
using UnityEngine.SceneManagement;

namespace LogLudo.Internal
{
    /// <summary>
    /// Dev-only SceneLytics 2D tiled and 3D top-down/camera capture engine for Unity.
    /// Supports both Legacy Input Manager and Unity's New Input System without requiring
    /// an assembly reference to <c>Unity.InputSystem</c>.
    /// </summary>
    internal sealed class LogLudoCapture
    {
        private const int MaxCaptureDim = 18000;

        private readonly MonoBehaviour _runner;
        private readonly LogLudoCore _core;
        private readonly ILogLudoHost _host;

        private bool _isCapturing;
        private int _activeUploads;
        private bool _f9WasDown;
        private bool _f10WasDown;

        private Dictionary<string, object> _captureQueue;

        // Cached reflection handles for optional Unity.InputSystem
        private bool _inputSystemProbed;
        private PropertyInfo _keyboardCurrentProp;
        private PropertyInfo _ctrlKeyProp;
        private PropertyInfo _shiftKeyProp;
        private PropertyInfo _f9KeyProp;
        private PropertyInfo _f10KeyProp;
        private PropertyInfo _keyIsPressedProp;

        public event Action<string, bool> CaptureCompleted;

        public LogLudoCapture(MonoBehaviour runner, LogLudoCore core, ILogLudoHost host)
        {
            _runner = runner;
            _core = core;
            _host = host;
            _captureQueue = NewEmptyQueue();
        }

        public void InitializeOnBoot()
        {
            if (!_core.IsDev) return;
            LoadCaptureQueue();
            if (GetBool(_captureQueue, "active"))
            {
                _runner.StartCoroutine(ResumeCaptureTourNextFrame());
            }
        }

        public void PollHotkeys()
        {
            if (!_core.IsDev || !_core.CaptureHotkeysEnabled || _isCapturing) return;

            bool requireMod = _core.CaptureRequireModifier;
            ReadHotkeys(out bool ctrlDown, out bool shiftDown, out bool f9Down, out bool f10Down);
            bool modOk = !requireMod || (ctrlDown && shiftDown);

            if (f9Down && !_f9WasDown && modOk)
            {
                CaptureScene();
            }
            _f9WasDown = f9Down;

            if (f10Down && !_f10WasDown && modOk)
            {
                CaptureAllScenes();
            }
            _f10WasDown = f10Down;
        }

        public bool CaptureScene(string sceneNameOverride = "")
        {
            if (!_core.IsDev) return false;
            if (!LogLudoCore.IsValidGameId(_core.GameId))
            {
                _core.Log("errors", ">> LOGLUDO: Cannot capture scene before GameId is configured.");
                return false;
            }
            if (_isCapturing) return false;
            if (SystemInfo.graphicsDeviceType == UnityEngine.Rendering.GraphicsDeviceType.Null)
            {
                _core.Log("errors", ">> LOGLUDO: SceneLytics capture skipped in headless/nographics mode.");
                return false;
            }

            _runner.StartCoroutine(CaptureCurrentSceneRoutine(sceneNameOverride, null));
            return true;
        }

        public bool CaptureAllScenes()
        {
            if (!_core.IsDev) return false;
            if (!LogLudoCore.IsValidGameId(_core.GameId))
            {
                _core.Log("errors", ">> LOGLUDO: Cannot capture scenes before GameId is configured.");
                return false;
            }
            if (_isCapturing) return false;
            if (SystemInfo.graphicsDeviceType == UnityEngine.Rendering.GraphicsDeviceType.Null)
            {
                _core.Log("errors", ">> LOGLUDO: SceneLytics capture tour skipped in headless/nographics mode.");
                return false;
            }

            var scenes = DiscoverBuildScenes();
            if (scenes.Count == 0)
            {
                _core.Log("info", ">> LOGLUDO: No enabled scenes found in Build Settings for capture tour.");
                return false;
            }

            _core.Log("info", string.Format(
                CultureInfo.InvariantCulture,
                ">> LOGLUDO: Starting SceneLytics full-game capture tour ({0} scenes)...",
                scenes.Count
            ));

            var remaining = new List<object>(scenes.Count);
            foreach (string s in scenes) remaining.Add(s);

            _captureQueue = new Dictionary<string, object>(StringComparer.Ordinal)
            {
                { "game_id", _core.GameId },
                { "active", true },
                { "attempting_scene", scenes[0] },
                { "completed_scenes", new List<object>() },
                { "skipped_scenes", new List<object>() },
                { "remaining_scenes", remaining },
            };
            SaveCaptureQueue();
            _runner.StartCoroutine(RunCaptureTourRoutine());
            return true;
        }

        private IEnumerator ResumeCaptureTourNextFrame()
        {
            yield return null;
            if (!_core.IsDev || !GetBool(_captureQueue, "active")) yield break;
            string attempting = GetString(_captureQueue, "attempting_scene");
            if (!string.IsNullOrEmpty(attempting))
            {
                MarkSceneSkipped(attempting);
            }
            yield return RunCaptureTourRoutine();
        }

        private IEnumerator RunCaptureTourRoutine()
        {
            while (GetBool(_captureQueue, "active"))
            {
                string nextScene = GetNextUncapturedScene();
                if (string.IsNullOrEmpty(nextScene)) break;

                _captureQueue["attempting_scene"] = nextScene;
                SaveCaptureQueue();
                _core.Log("info", string.Format(CultureInfo.InvariantCulture, ">> LOGLUDO: Capturing scene '{0}'...", nextScene));

                AsyncOperation loadOp = SceneManager.LoadSceneAsync(nextScene, LoadSceneMode.Single);
                if (loadOp == null)
                {
                    MarkSceneSkipped(nextScene);
                    continue;
                }
                while (!loadOp.isDone)
                {
                    yield return null;
                }

                // Wait a couple frames for camera/renderers/awake hooks to settle
                yield return null;
                yield return null;
                yield return new WaitForEndOfFrame();

                bool sceneOk = false;
                yield return CaptureCurrentSceneRoutine(string.Empty, res => sceneOk = res);
                if (sceneOk)
                {
                    MarkSceneCompleted(nextScene);
                }
                else
                {
                    MarkSceneSkipped(nextScene);
                }
            }

            _captureQueue["active"] = false;
            _captureQueue["attempting_scene"] = string.Empty;
            SaveCaptureQueue();

            int completedCount = GetList(_captureQueue, "completed_scenes").Count;
            int skippedCount = GetList(_captureQueue, "skipped_scenes").Count;
            _core.Log("info", string.Format(
                CultureInfo.InvariantCulture,
                ">> LOGLUDO: SceneLytics capture tour complete ({0} captured, {1} skipped).",
                completedCount,
                skippedCount
            ));

            int waitFrames = 0;
            while (_activeUploads > 0 && waitFrames < 180)
            {
                waitFrames++;
                yield return null;
            }

            if (SceneManager.sceneCountInBuildSettings > 0)
            {
                SceneManager.LoadScene(0);
            }
        }

        private IEnumerator CaptureCurrentSceneRoutine(string sceneNameOverride, Action<bool> onDone)
        {
            _isCapturing = true;
            _core.SetCapturingState(true);

            string sceneName = string.IsNullOrWhiteSpace(sceneNameOverride)
                ? _host.GetActiveSceneName()
                : sceneNameOverride.Trim();
            if (string.IsNullOrEmpty(sceneName))
            {
                sceneName = "main";
            }

            bool is2D = IsScene2D();
            bool ok = false;

            if (is2D)
            {
                yield return Capture2DSceneRoutine(sceneName, res => ok = res);
            }
            else
            {
                yield return Capture3DSceneRoutine(sceneName, res => ok = res);
            }

            _isCapturing = false;
            _core.SetCapturingState(false);
            CaptureCompleted?.Invoke(sceneName, ok);
            onDone?.Invoke(ok);
        }

        private static Renderer[] FindSceneRenderers()
        {
#if UNITY_6000_5_OR_NEWER
            return UnityEngine.Object.FindObjectsByType<Renderer>(FindObjectsInactive.Exclude);
#elif UNITY_2022_3_OR_NEWER
            return UnityEngine.Object.FindObjectsByType<Renderer>(FindObjectsSortMode.None);
#else
            return UnityEngine.Object.FindObjectsOfType<Renderer>();
#endif
        }

        private static bool IsScene2D()
        {
            bool has2D = false;
            bool has3D = false;

            var renderers = FindSceneRenderers();
            for (int i = 0; i < renderers.Length; i++)
            {
                Renderer r = renderers[i];
                if (r == null || !r.enabled || !r.gameObject.activeInHierarchy) continue;
                if (r is SpriteRenderer || r.GetType().Name == "TilemapRenderer")
                {
                    has2D = true;
                }
                else if (r is MeshRenderer || r is SkinnedMeshRenderer)
                {
                    has3D = true;
                }
            }

            if (has2D && !has3D) return true;
            if (has3D && !has2D) return false;

            Camera mainCam = Camera.main;
            if (mainCam != null && mainCam.orthographic)
            {
                return true;
            }
            return false;
        }

        private static Bounds Compute2DWorldBounds()
        {
            bool hasBounds = false;
            Bounds total = new Bounds(Vector3.zero, Vector3.zero);

            var renderers = FindSceneRenderers();
            for (int i = 0; i < renderers.Length; i++)
            {
                Renderer r = renderers[i];
                if (r == null || !r.enabled || !r.gameObject.activeInHierarchy) continue;
                if (r.GetComponentInParent<Canvas>() != null) continue;
                if (!hasBounds)
                {
                    total = r.bounds;
                    hasBounds = true;
                }
                else
                {
                    total.Encapsulate(r.bounds);
                }
            }

            if (!hasBounds || total.size.x < 0.25f || total.size.y < 0.25f)
            {
                Camera cam = Camera.main;
                if (cam != null && cam.orthographic)
                {
                    float h = cam.orthographicSize * 2f;
                    float w = h * Mathf.Max(0.5f, cam.aspect);
                    return new Bounds(new Vector3(cam.transform.position.x, cam.transform.position.y, 0f), new Vector3(w, h, 10f));
                }
                return new Bounds(Vector3.zero, new Vector3(32f, 18f, 10f));
            }

            total.Expand(new Vector3(2f, 2f, 2f));
            return total;
        }

        private IEnumerator Capture2DSceneRoutine(string sceneName, Action<bool> onDone)
        {
            Bounds worldBounds = Compute2DWorldBounds();
            float worldW = Mathf.Max(1f, worldBounds.size.x);
            float worldH = Mathf.Max(1f, worldBounds.size.y);

            // Pick crisp pixel density (~64 px/world unit, clamped safely)
            float ppu = 64f;
            int totalW = Mathf.Clamp(Mathf.RoundToInt(worldW * ppu), 256, MaxCaptureDim);
            int totalH = Mathf.Clamp(Mathf.RoundToInt(worldH * ppu), 256, MaxCaptureDim);
            if (totalW == MaxCaptureDim || totalH == MaxCaptureDim)
            {
                float scale = Mathf.Min((float)MaxCaptureDim / worldW, (float)MaxCaptureDim / worldH);
                totalW = Mathf.Max(256, Mathf.RoundToInt(worldW * scale));
                totalH = Mathf.Max(256, Mathf.RoundToInt(worldH * scale));
            }

            int tileSize = Mathf.Max(256, _core.CaptureTileSize);
            int cols = Mathf.Max(1, Mathf.CeilToInt((float)totalW / tileSize));
            int rows = Mathf.Max(1, Mathf.CeilToInt((float)totalH / tileSize));

            _core.Log("info", string.Format(
                CultureInfo.InvariantCulture,
                ">> LOGLUDO: Capturing 2D scene '{0}' ({1}x{2}, {3}x{4} tiles)...",
                sceneName, totalW, totalH, cols, rows
            ));

            Camera templateCam = Camera.main;
            var camGo = new GameObject("LogLudo_CaptureCam2D");
            var cam = camGo.AddComponent<Camera>();
            cam.enabled = false;
            cam.orthographic = true;
            cam.clearFlags = templateCam != null ? templateCam.clearFlags : CameraClearFlags.SolidColor;
            cam.backgroundColor = templateCam != null ? templateCam.backgroundColor : new Color(0.06f, 0.08f, 0.1f, 1f);
            cam.cullingMask = templateCam != null ? templateCam.cullingMask : ~0;
            cam.nearClipPlane = -100f;
            cam.farClipPlane = 500f;

            float worldPerPixelX = worldW / totalW;
            float worldPerPixelY = worldH / totalH;

            bool allOk = true;
            for (int ty = 0; ty < rows && allOk; ty++)
            {
                for (int tx = 0; tx < cols && allOk; tx++)
                {
                    int ox = tx * tileSize;
                    int oy = ty * tileSize;
                    int cw = Mathf.Min(tileSize, totalW - ox);
                    int ch = Mathf.Min(tileSize, totalH - oy);

                    float tileWorldW = cw * worldPerPixelX;
                    float tileWorldH = ch * worldPerPixelY;
                    float centerWorldX = worldBounds.min.x + (ox * worldPerPixelX) + (tileWorldW * 0.5f);
                    // Row 0 is top of image (max.y) descending toward min.y
                    float centerWorldY = worldBounds.max.y - (oy * worldPerPixelY) - (tileWorldH * 0.5f);

                    cam.orthographicSize = tileWorldH * 0.5f;
                    cam.aspect = (float)cw / Mathf.Max(1, ch);
                    cam.transform.position = new Vector3(centerWorldX, centerWorldY, templateCam != null ? templateCam.transform.position.z : -10f);
                    cam.transform.rotation = Quaternion.identity;

                    byte[] pngBytes = RenderCameraToPng(cam, cw, ch);
                    if (pngBytes == null || pngBytes.Length == 0)
                    {
                        allOk = false;
                        break;
                    }

                    string b64 = Convert.ToBase64String(pngBytes);
                    bool tileOk = false;
                    yield return UploadCapturePayloadRoutine(new Dictionary<string, object>(StringComparer.Ordinal)
                    {
                        { "game_id", _core.GameId },
                        { "game_version", _core.GameVersion },
                        { "room_name", sceneName },
                        { "image_base64", b64 },
                        { "tile_x", tx },
                        { "tile_y", ty },
                    }, res => tileOk = res);

                    if (!tileOk) allOk = false;
                }
            }

            UnityEngine.Object.Destroy(camGo);
            if (!allOk)
            {
                onDone(false);
                yield break;
            }

            // Unity 2D +Y points up; LogLudoCore negates Y for Transform/Vector2 so SceneLytics top-down Y matches!
            var manifest = new Dictionary<string, object>(StringComparer.Ordinal)
            {
                { "width", totalW },
                { "height", totalH },
                { "tileSize", tileSize },
                { "columns", cols },
                { "rows", rows },
                { "originX", Math.Round(worldBounds.min.x, 4) },
                { "originY", Math.Round(-worldBounds.max.y, 4) },
                { "worldWidth", Math.Round(worldW, 4) },
                { "worldHeight", Math.Round(worldH, 4) },
                { "mode", "2d" },
            };

            bool manifestOk = false;
            yield return UploadCapturePayloadRoutine(new Dictionary<string, object>(StringComparer.Ordinal)
            {
                { "game_id", _core.GameId },
                { "game_version", _core.GameVersion },
                { "room_name", sceneName },
                { "manifest", manifest },
            }, res => manifestOk = res);

            if (manifestOk)
            {
                _core.Log("info", string.Format(CultureInfo.InvariantCulture, ">> LOGLUDO: SceneLytics 2D capture complete for '{0}'!", sceneName));
            }
            onDone(manifestOk);
        }

        private static Bounds Compute3DWorldBounds()
        {
            bool hasBounds = false;
            Bounds total = new Bounds(Vector3.zero, Vector3.zero);

            var renderers = FindSceneRenderers();
            for (int i = 0; i < renderers.Length; i++)
            {
                Renderer r = renderers[i];
                if (r == null || !r.enabled || !r.gameObject.activeInHierarchy) continue;
                if (r.GetComponentInParent<Canvas>() != null) continue;
                if (!hasBounds)
                {
                    total = r.bounds;
                    hasBounds = true;
                }
                else
                {
                    total.Encapsulate(r.bounds);
                }
            }

            var terrains = Terrain.activeTerrains;
            if (terrains != null)
            {
                for (int i = 0; i < terrains.Length; i++)
                {
                    Terrain t = terrains[i];
                    if (t == null || t.terrainData == null) continue;
                    Vector3 tPos = t.transform.position;
                    Vector3 tSize = t.terrainData.size;
                    Bounds tb = new Bounds(tPos + tSize * 0.5f, tSize);
                    if (!hasBounds)
                    {
                        total = tb;
                        hasBounds = true;
                    }
                    else
                    {
                        total.Encapsulate(tb);
                    }
                }
            }

            if (!hasBounds || total.size.x < 0.5f || total.size.z < 0.5f)
            {
                return new Bounds(Vector3.zero, new Vector3(50f, 20f, 50f));
            }

            total.Expand(new Vector3(2f, 2f, 2f));
            return total;
        }

        private IEnumerator Capture3DSceneRoutine(string sceneName, Action<bool> onDone)
        {
            string mode = string.IsNullOrWhiteSpace(_core.Capture3dMode) ? "topdown" : _core.Capture3dMode;
            Bounds worldBounds = Compute3DWorldBounds();
            float worldW = Mathf.Max(1f, worldBounds.size.x);
            float worldD = Mathf.Max(1f, worldBounds.size.z);

            int imgW = 1920;
            int imgH = Mathf.Clamp(Mathf.RoundToInt(imgW * (worldD / worldW)), 480, 3000);

            byte[] pngBytes = null;
            if (mode == "camera")
            {
                yield return new WaitForEndOfFrame();
                Texture2D screenTex = ScreenCapture.CaptureScreenshotAsTexture();
                if (screenTex != null)
                {
                    imgW = screenTex.width;
                    imgH = screenTex.height;
                    pngBytes = screenTex.EncodeToPNG();
                    UnityEngine.Object.Destroy(screenTex);
                }
            }
            else
            {
                Camera mainCam = Camera.main;
                var camGo = new GameObject("LogLudo_CaptureCam3D");
                var orthoCam = camGo.AddComponent<Camera>();
                orthoCam.enabled = false;
                orthoCam.orthographic = true;
                orthoCam.orthographicSize = worldD * 0.5f;
                orthoCam.aspect = (float)imgW / Mathf.Max(1, imgH);
                orthoCam.nearClipPlane = 0.05f;
                orthoCam.farClipPlane = Mathf.Max(250f, worldBounds.size.y + 120f);
                orthoCam.clearFlags = mainCam != null ? mainCam.clearFlags : CameraClearFlags.Skybox;
                orthoCam.backgroundColor = mainCam != null ? mainCam.backgroundColor : new Color(0.08f, 0.1f, 0.12f, 1f);
                orthoCam.cullingMask = mainCam != null ? mainCam.cullingMask : ~0;

                Vector3 center = worldBounds.center;
                orthoCam.transform.position = new Vector3(center.x, worldBounds.max.y + 25f, center.z);
                orthoCam.transform.rotation = Quaternion.Euler(90f, 0f, 0f);

                pngBytes = RenderCameraToPng(orthoCam, imgW, imgH);
                UnityEngine.Object.Destroy(camGo);
            }

            if (pngBytes == null || pngBytes.Length == 0)
            {
                onDone(false);
                yield break;
            }

            string b64 = Convert.ToBase64String(pngBytes);
            bool tileOk = false;
            yield return UploadCapturePayloadRoutine(new Dictionary<string, object>(StringComparer.Ordinal)
            {
                { "game_id", _core.GameId },
                { "game_version", _core.GameVersion },
                { "room_name", sceneName },
                { "image_base64", b64 },
                { "tile_x", 0 },
                { "tile_y", 0 },
            }, res => tileOk = res);

            if (!tileOk)
            {
                onDone(false);
                yield break;
            }

            var manifest = new Dictionary<string, object>(StringComparer.Ordinal)
            {
                { "width", imgW },
                { "height", imgH },
                { "tileSize", Mathf.Max(imgW, imgH) },
                { "columns", 1 },
                { "rows", 1 },
                { "mode", "3d_" + mode },
            };

            if (mode != "camera")
            {
                // Top-down camera Euler(90,0,0) places +Z at top of image and -Z at bottom.
                manifest["originX"] = Math.Round(worldBounds.min.x, 4);
                manifest["originY"] = Math.Round(-worldBounds.max.z, 4);
                manifest["worldWidth"] = Math.Round(worldW, 4);
                manifest["worldHeight"] = Math.Round(worldD, 4);
            }

            bool manifestOk = false;
            yield return UploadCapturePayloadRoutine(new Dictionary<string, object>(StringComparer.Ordinal)
            {
                { "game_id", _core.GameId },
                { "game_version", _core.GameVersion },
                { "room_name", sceneName },
                { "manifest", manifest },
            }, res => manifestOk = res);

            if (manifestOk)
            {
                _core.Log("info", string.Format(CultureInfo.InvariantCulture, ">> LOGLUDO: SceneLytics 3D capture complete for '{0}'!", sceneName));
            }
            onDone(manifestOk);
        }

        private static byte[] RenderCameraToPng(Camera cam, int width, int height)
        {
            RenderTexture rt = RenderTexture.GetTemporary(width, height, 24, RenderTextureFormat.ARGB32);
            RenderTexture prevActive = RenderTexture.active;
            RenderTexture prevTarget = cam.targetTexture;
            Texture2D tex = null;

            try
            {
                cam.targetTexture = rt;
                cam.Render();
                RenderTexture.active = rt;
                tex = new Texture2D(width, height, TextureFormat.RGBA32, false);
                tex.ReadPixels(new Rect(0, 0, width, height), 0, 0);
                tex.Apply(false);
                return tex.EncodeToPNG();
            }
            finally
            {
                cam.targetTexture = prevTarget;
                RenderTexture.active = prevActive;
                RenderTexture.ReleaseTemporary(rt);
                if (tex != null)
                {
                    UnityEngine.Object.Destroy(tex);
                }
            }
        }

        private IEnumerator UploadCapturePayloadRoutine(Dictionary<string, object> payload, Action<bool> onDone)
        {
            _activeUploads++;
            string url = _core.ApiUrl.TrimEnd('/') + "/capture";
            string json = LogLudoJson.Serialize(payload);
            byte[] bodyRaw = System.Text.Encoding.UTF8.GetBytes(json);

            using (var req = new UnityWebRequest(url, UnityWebRequest.kHttpVerbPOST))
            {
                req.uploadHandler = new UploadHandlerRaw(bodyRaw);
                req.downloadHandler = new DownloadHandlerBuffer();
                req.timeout = 25;
                req.SetRequestHeader("Content-Type", "application/json");
                yield return req.SendWebRequest();

                _activeUploads = Math.Max(0, _activeUploads - 1);
                bool ok = req.result == UnityWebRequest.Result.Success && req.responseCode >= 200 && req.responseCode < 300;
                if (!ok)
                {
                    _core.Log("errors", string.Format(
                        CultureInfo.InvariantCulture,
                        ">> LOGLUDO ERROR (Capture): HTTP {0} ({1})",
                        req.responseCode,
                        req.error ?? "error"
                    ));
                }
                onDone?.Invoke(ok);
            }
        }

        // =====================================================================
        // INPUT HANDLING (LEGACY + NEW INPUT SYSTEM REFLECTION)
        // =====================================================================

        private void ReadHotkeys(out bool ctrlDown, out bool shiftDown, out bool f9Down, out bool f10Down)
        {
            ctrlDown = false;
            shiftDown = false;
            f9Down = false;
            f10Down = false;

            if (TryReadNewInputSystem(out ctrlDown, out shiftDown, out f9Down, out f10Down))
            {
                return;
            }

#if ENABLE_LEGACY_INPUT_MANAGER || !ENABLE_INPUT_SYSTEM
            try
            {
                ctrlDown = Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl) ||
                           Input.GetKey(KeyCode.LeftCommand) || Input.GetKey(KeyCode.RightCommand);
                shiftDown = Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);
                f9Down = Input.GetKey(KeyCode.F9);
                f10Down = Input.GetKey(KeyCode.F10);
            }
            catch (InvalidOperationException)
            {
                // Project configured exclusively with New Input System
            }
#endif
        }

        private bool TryReadNewInputSystem(out bool ctrlDown, out bool shiftDown, out bool f9Down, out bool f10Down)
        {
            ctrlDown = false;
            shiftDown = false;
            f9Down = false;
            f10Down = false;

            if (!_inputSystemProbed)
            {
                _inputSystemProbed = true;
                Type kbType = Type.GetType("UnityEngine.InputSystem.Keyboard, Unity.InputSystem");
                if (kbType != null)
                {
                    _keyboardCurrentProp = kbType.GetProperty("current", BindingFlags.Public | BindingFlags.Static);
                    _ctrlKeyProp = kbType.GetProperty("ctrlKey", BindingFlags.Public | BindingFlags.Instance);
                    _shiftKeyProp = kbType.GetProperty("shiftKey", BindingFlags.Public | BindingFlags.Instance);
                    _f9KeyProp = kbType.GetProperty("f9Key", BindingFlags.Public | BindingFlags.Instance);
                    _f10KeyProp = kbType.GetProperty("f10Key", BindingFlags.Public | BindingFlags.Instance);
                    Type keyCtrlType = Type.GetType("UnityEngine.InputSystem.Controls.KeyControl, Unity.InputSystem");
                    _keyIsPressedProp = keyCtrlType?.GetProperty("isPressed", BindingFlags.Public | BindingFlags.Instance);
                }
            }

            if (_keyboardCurrentProp == null || _keyIsPressedProp == null) return false;

            object kb = _keyboardCurrentProp.GetValue(null);
            if (kb == null) return true;

            ctrlDown = ReadKeyControlPressed(_ctrlKeyProp?.GetValue(kb));
            shiftDown = ReadKeyControlPressed(_shiftKeyProp?.GetValue(kb));
            f9Down = ReadKeyControlPressed(_f9KeyProp?.GetValue(kb));
            f10Down = ReadKeyControlPressed(_f10KeyProp?.GetValue(kb));
            return true;
        }

        private bool ReadKeyControlPressed(object keyControl)
        {
            if (keyControl == null || _keyIsPressedProp == null) return false;
            object val = _keyIsPressedProp.GetValue(keyControl);
            return val is bool b && b;
        }

        // =====================================================================
        // CAPTURE TOUR QUEUE PERSISTENCE
        // =====================================================================

        private static List<string> DiscoverBuildScenes()
        {
            var scenes = new List<string>();
            int count = SceneManager.sceneCountInBuildSettings;
            for (int i = 0; i < count; i++)
            {
                string path = SceneUtility.GetScenePathByBuildIndex(i);
                if (!string.IsNullOrEmpty(path))
                {
                    scenes.Add(path);
                }
            }
            return scenes;
        }

        private Dictionary<string, object> NewEmptyQueue()
        {
            return new Dictionary<string, object>(StringComparer.Ordinal)
            {
                { "game_id", _core.GameId },
                { "active", false },
                { "attempting_scene", string.Empty },
                { "completed_scenes", new List<object>() },
                { "skipped_scenes", new List<object>() },
                { "remaining_scenes", new List<object>() },
            };
        }

        private void LoadCaptureQueue()
        {
            string raw = _host.ReadStorage("capture_queue");
            if (!string.IsNullOrEmpty(raw))
            {
                var parsed = LogLudoJson.DeserializeObject(raw);
                if (parsed != null && GetString(parsed, "game_id") == _core.GameId)
                {
                    _captureQueue = parsed;
                    return;
                }
            }
            _captureQueue = NewEmptyQueue();
        }

        private void SaveCaptureQueue()
        {
            _captureQueue["game_id"] = _core.GameId;
            _host.WriteStorage("capture_queue", LogLudoJson.Serialize(_captureQueue));
        }

        private void MarkSceneCompleted(string scenePath)
        {
            var completed = GetList(_captureQueue, "completed_scenes");
            if (!ListContainsString(completed, scenePath))
            {
                completed.Add(scenePath);
                _captureQueue["completed_scenes"] = completed;
            }
            if (GetString(_captureQueue, "attempting_scene") == scenePath)
            {
                _captureQueue["attempting_scene"] = string.Empty;
            }
            SaveCaptureQueue();
        }

        private void MarkSceneSkipped(string scenePath)
        {
            var completed = GetList(_captureQueue, "completed_scenes");
            var skipped = GetList(_captureQueue, "skipped_scenes");
            if (!string.IsNullOrEmpty(scenePath) && !ListContainsString(completed, scenePath) && !ListContainsString(skipped, scenePath))
            {
                skipped.Add(scenePath);
                _captureQueue["skipped_scenes"] = skipped;
            }
            if (GetString(_captureQueue, "attempting_scene") == scenePath)
            {
                _captureQueue["attempting_scene"] = string.Empty;
            }
            SaveCaptureQueue();
        }

        private string GetNextUncapturedScene()
        {
            var completed = GetList(_captureQueue, "completed_scenes");
            var skipped = GetList(_captureQueue, "skipped_scenes");
            var candidates = GetList(_captureQueue, "remaining_scenes");
            if (candidates.Count == 0)
            {
                foreach (string s in DiscoverBuildScenes())
                {
                    candidates.Add(s);
                }
            }
            foreach (object item in candidates)
            {
                string sp = item?.ToString() ?? string.Empty;
                if (!string.IsNullOrEmpty(sp) && !ListContainsString(completed, sp) && !ListContainsString(skipped, sp))
                {
                    return sp;
                }
            }
            return string.Empty;
        }

        private static bool GetBool(Dictionary<string, object> dict, string key)
        {
            return dict != null && dict.TryGetValue(key, out object v) && v is bool b && b;
        }

        private static string GetString(Dictionary<string, object> dict, string key)
        {
            return dict != null && dict.TryGetValue(key, out object v) && v != null ? v.ToString() : string.Empty;
        }

        private static List<object> GetList(Dictionary<string, object> dict, string key)
        {
            if (dict != null && dict.TryGetValue(key, out object v) && v is List<object> list)
            {
                return list;
            }
            return new List<object>();
        }

        private static bool ListContainsString(List<object> list, string target)
        {
            for (int i = 0; i < list.Count; i++)
            {
                if (string.Equals(list[i]?.ToString(), target, StringComparison.Ordinal))
                {
                    return true;
                }
            }
            return false;
        }
    }
}
