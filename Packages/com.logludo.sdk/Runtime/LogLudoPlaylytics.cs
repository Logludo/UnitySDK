using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEngine;
using UnityEngine.Networking;
using LogLudo.Internal;

namespace LogLudo
{
    public enum PlaylyticsButtonPosition
    {
        TopLeft,
        TopCenter,
        TopRight,
        MiddleLeft,
        MiddleRight,
        BottomLeft,
        BottomCenter,
        BottomRight
    }

    public sealed class PlaylyticsOptions
    {
        public PlaylyticsButtonPosition ButtonPosition { get; set; } = PlaylyticsButtonPosition.BottomRight;
        public KeyCode Hotkey { get; set; } = KeyCode.F8;
        public bool PromptOnExit { get; set; } = true;
        public string DashboardUrl { get; set; } = "https://dash.logludo.com";
        public string InviteToken { get; set; }
        public string TesterName { get; set; } = "Playtester";
        public string TesterEmail { get; set; }
        public string VideoFilePath { get; set; }
        public Action OnPause { get; set; }
        public Action OnResume { get; set; }
    }

    /// <summary>
    /// Zero-dependency in-game PlayLytics playtester overlay for Unity.
    /// Supports all 8 button positions, hotkey pause, freeze-frame capture,
    /// freehand circle drawing, comments, exit feedback interception, and video upload.
    /// </summary>
    public sealed class LogLudoPlaylytics : MonoBehaviour
    {
        private const int MaxRecordedEvents = 600;

        public static LogLudoPlaylytics Instance { get; private set; }

        private string _gameId = string.Empty;
        private string _sdkSessionId = string.Empty;
        private string _gameVersion = "1.0.0";
        private string _dashboardUrl = "https://dash.logludo.com";
        private PlaylyticsOptions _options = new PlaylyticsOptions();

        private string _sessionId = string.Empty;
        private string _pairingCode = string.Empty;
        private string _uploadUrl = string.Empty;
        private string _fallbackUploadUrl = string.Empty;
        private float _startedAtRealtime;
        private string _currentScene = "main";
        private readonly List<Dictionary<string, object>> _sceneTimeline = new List<Dictionary<string, object>>();
        private readonly List<Dictionary<string, object>> _events = new List<Dictionary<string, object>>();

        private bool _overlayOpen;
        private bool _finishOpen;
        private bool _finished;
        private bool _allowQuit;
        private bool _isSubmitting;
        private float _prevTimeScale = 1f;

        private Texture2D _freezeTexture;
        private Texture2D _pixelTex;
        private string _commentText = string.Empty;
        private string _finalFeedbackText = string.Empty;
        private string _statusMessage = string.Empty;
        private int _rating;

        private sealed class Stroke
        {
            public string ColorHex;
            public Color Color;
            public List<Vector2> Points = new List<Vector2>();
        }

        private readonly List<Stroke> _strokes = new List<Stroke>();
        private Stroke _activeStroke;
        private Color _activeColor = new Color(0.94f, 0.27f, 0.27f, 1f);
        private string _activeColorHex = "#ef4444";

        private static readonly (string Hex, Color Col)[] Swatches = new[]
        {
            ("#ef4444", new Color(0.94f, 0.27f, 0.27f, 1f)),
            ("#f59e0b", new Color(0.96f, 0.62f, 0.04f, 1f)),
            ("#10b981", new Color(0.06f, 0.73f, 0.51f, 1f)),
            ("#38bdf8", new Color(0.22f, 0.74f, 0.97f, 1f)),
        };

        internal void Initialize(string gameId, string sdkSessionId, string gameVersion, string initialScene, PlaylyticsOptions options)
        {
            Instance = this;
            _gameId = gameId ?? string.Empty;
            _sdkSessionId = sdkSessionId ?? string.Empty;
            _gameVersion = string.IsNullOrEmpty(gameVersion) ? "1.0.0" : gameVersion;
            _options = options ?? new PlaylyticsOptions();
            _dashboardUrl = (string.IsNullOrEmpty(_options.DashboardUrl) ? "https://dash.logludo.com" : _options.DashboardUrl).TrimEnd('/');
            _currentScene = string.IsNullOrEmpty(initialScene) ? "main" : initialScene;
            _startedAtRealtime = Time.realtimeSinceStartup;

            _sceneTimeline.Clear();
            _sceneTimeline.Add(new Dictionary<string, object>
            {
                { "scene", _currentScene },
                { "startMs", 0 },
                { "endMs", 0 }
            });

            _pixelTex = new Texture2D(1, 1);
            _pixelTex.SetPixel(0, 0, Color.white);
            _pixelTex.Apply();

            if (_options.PromptOnExit)
            {
                Application.wantsToQuit += HandleWantsToQuit;
            }

            StartCoroutine(StartRemoteSession());
        }

        private void OnDestroy()
        {
            if (_options.PromptOnExit)
            {
                Application.wantsToQuit -= HandleWantsToQuit;
            }
            if (_freezeTexture != null) Destroy(_freezeTexture);
            if (_pixelTex != null) Destroy(_pixelTex);
            if (Instance == this) Instance = null;
        }

        private int ElapsedMs()
        {
            return Mathf.Max(0, Mathf.RoundToInt((Time.realtimeSinceStartup - _startedAtRealtime) * 1000f));
        }

        private bool HandleWantsToQuit()
        {
            if (_allowQuit || _finished) return true;
            OpenFinish();
            return false;
        }

        public void RecordScene(string sceneName)
        {
            string clean = (sceneName ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(clean) || clean == _currentScene) return;
            int t = ElapsedMs();
            if (_sceneTimeline.Count > 0)
            {
                _sceneTimeline[_sceneTimeline.Count - 1]["endMs"] = t;
            }
            _currentScene = clean;
            _sceneTimeline.Add(new Dictionary<string, object>
            {
                { "scene", clean },
                { "startMs", t },
                { "endMs", t }
            });
        }

        public void RecordEvent(string eventName, string category = "gameplay", string detail = "")
        {
            if (_events.Count >= MaxRecordedEvents) return;
            string n = eventName ?? string.Empty;
            if (n.Length > 120) n = n.Substring(0, 120);
            string d = detail ?? string.Empty;
            if (d.Length > 200) d = d.Substring(0, 200);
            _events.Add(new Dictionary<string, object>
            {
                { "tMs", ElapsedMs() },
                { "name", n },
                { "category", category ?? "gameplay" },
                { "detail", d }
            });
        }

        public void SetVideoFilePath(string path)
        {
            _options.VideoFilePath = path;
        }

        private void Update()
        {
            if (_overlayOpen || _finishOpen || _finished) return;
            if (Input.GetKeyDown(_options.Hotkey))
            {
                OpenFeedback();
            }
        }

        public void OpenFeedback()
        {
            if (_overlayOpen || _finishOpen || _finished) return;
            StartCoroutine(CaptureAndOpenOverlay());
        }

        private IEnumerator CaptureAndOpenOverlay()
        {
            yield return new WaitForEndOfFrame();
            if (_freezeTexture != null) Destroy(_freezeTexture);
            _freezeTexture = ScreenCapture.CaptureScreenshotAsTexture();
            _strokes.Clear();
            _activeStroke = null;
            _commentText = string.Empty;
            _prevTimeScale = Time.timeScale;
            Time.timeScale = 0f;
            _overlayOpen = true;
            _options.OnPause?.Invoke();
        }

        public void CloseOverlay()
        {
            _overlayOpen = false;
            _finishOpen = false;
            Time.timeScale = _prevTimeScale;
            _options.OnResume?.Invoke();
        }

        public void OpenFinish()
        {
            if (_finished || _finishOpen) return;
            _overlayOpen = false;
            _prevTimeScale = Time.timeScale;
            Time.timeScale = 0f;
            _finishOpen = true;
            _statusMessage = string.Empty;
            _options.OnPause?.Invoke();
        }

        private Rect GetButtonRect()
        {
            const float bw = 154f;
            const float bh = 38f;
            const float pad = 16f;
            switch (_options.ButtonPosition)
            {
                case PlaylyticsButtonPosition.TopLeft:
                    return new Rect(pad, pad, bw, bh);
                case PlaylyticsButtonPosition.TopCenter:
                    return new Rect((Screen.width - bw) * 0.5f, pad, bw, bh);
                case PlaylyticsButtonPosition.TopRight:
                    return new Rect(Screen.width - bw - pad, pad, bw, bh);
                case PlaylyticsButtonPosition.MiddleLeft:
                    return new Rect(pad, (Screen.height - bh) * 0.5f, bw, bh);
                case PlaylyticsButtonPosition.MiddleRight:
                    return new Rect(Screen.width - bw - pad, (Screen.height - bh) * 0.5f, bw, bh);
                case PlaylyticsButtonPosition.BottomLeft:
                    return new Rect(pad, Screen.height - bh - pad, bw, bh);
                case PlaylyticsButtonPosition.BottomCenter:
                    return new Rect((Screen.width - bw) * 0.5f, Screen.height - bh - pad, bw, bh);
                default:
                    return new Rect(Screen.width - bw - pad, Screen.height - bh - pad, bw, bh);
            }
        }

        private void OnGUI()
        {
            if (_finished) return;

            if (!string.IsNullOrEmpty(_pairingCode))
            {
                GUI.Label(new Rect(12f, 10f, 120f, 22f), $"#{_pairingCode}");
            }

            if (!_overlayOpen && !_finishOpen)
            {
                var prevBg = GUI.backgroundColor;
                GUI.backgroundColor = new Color(0.02f, 0.23f, 0.18f, 0.96f);
                if (GUI.Button(GetButtonRect(), $"● Feedback ({_options.Hotkey})"))
                {
                    OpenFeedback();
                }
                GUI.backgroundColor = prevBg;
                return;
            }

            // Dark backdrop
            DrawRect(new Rect(0, 0, Screen.width, Screen.height), new Color(0.004f, 0.08f, 0.06f, 0.90f));

            if (_overlayOpen)
            {
                DrawFeedbackModal();
            }
            else if (_finishOpen)
            {
                DrawFinishModal();
            }
        }

        private void DrawFeedbackModal()
        {
            float mw = Mathf.Min(820f, Screen.width - 32f);
            float mh = Mathf.Min(600f, Screen.height - 32f);
            Rect box = new Rect((Screen.width - mw) * 0.5f, (Screen.height - mh) * 0.5f, mw, mh);
            DrawRect(box, new Color(0.02f, 0.23f, 0.18f, 1f));

            float x = box.x + 16f;
            float y = box.y + 12f;
            float cw = box.width - 32f;

            GUI.Label(new Rect(x, y, cw - 120f, 24f), $"Game Paused — Circle & Annotate ({ElapsedMs() / 1000}s)");
            if (GUI.Button(new Rect(box.xMax - 126f, y, 110f, 26f), "Resume Game"))
            {
                CloseOverlay();
                return;
            }
            y += 34f;

            float imgH = Mathf.Max(180f, mh - 205f);
            Rect imgRect = new Rect(x, y, cw, imgH);
            if (_freezeTexture != null)
            {
                GUI.DrawTexture(imgRect, _freezeTexture, ScaleMode.StretchToFill);
                HandleDrawingInput(imgRect);
                DrawStrokes(imgRect);
            }
            else
            {
                DrawRect(imgRect, Color.black);
                GUI.Label(new Rect(imgRect.x + 12f, imgRect.y + 12f, imgRect.width - 24f, 40f), "Freeze frame unavailable. You can still leave a note below.");
            }
            y += imgH + 10f;

            // Color swatches & clear
            float sx = x;
            foreach (var sw in Swatches)
            {
                var prev = GUI.backgroundColor;
                GUI.backgroundColor = sw.Col;
                if (GUI.Button(new Rect(sx, y, 28f, 24f), _activeColorHex == sw.Hex ? "✓" : ""))
                {
                    _activeColor = sw.Col;
                    _activeColorHex = sw.Hex;
                }
                GUI.backgroundColor = prev;
                sx += 34f;
            }
            if (GUI.Button(new Rect(box.xMax - 136f, y, 120f, 24f), "Clear Drawings"))
            {
                _strokes.Clear();
            }
            y += 32f;

            _commentText = GUI.TextArea(new Rect(x, y, cw, 74f), _commentText);
            y += 84f;

            if (GUI.Button(new Rect(x, y, 180f, 32f), "End Playtest & Upload"))
            {
                OpenFinish();
                return;
            }
            GUI.enabled = !_isSubmitting && !string.IsNullOrWhiteSpace(_commentText);
            if (GUI.Button(new Rect(box.xMax - 180f, y, 164f, 32f), "Save Note & Resume"))
            {
                StartCoroutine(SubmitAnnotation(ElapsedMs(), _commentText.Trim()));
            }
            GUI.enabled = true;
        }

        private void DrawFinishModal()
        {
            float mw = Mathf.Min(520f, Screen.width - 32f);
            float mh = 300f;
            Rect box = new Rect((Screen.width - mw) * 0.5f, (Screen.height - mh) * 0.5f, mw, mh);
            DrawRect(box, new Color(0.02f, 0.23f, 0.18f, 1f));

            float x = box.x + 20f;
            float y = box.y + 16f;
            float cw = box.width - 40f;

            GUI.Label(new Rect(x, y, cw, 24f), "Finish Playtest & Final Feedback");
            y += 32f;

            for (int n = 1; n <= 5; n++)
            {
                var prev = GUI.backgroundColor;
                GUI.backgroundColor = _rating >= n ? new Color(0.96f, 0.62f, 0.04f, 1f) : Color.gray;
                if (GUI.Button(new Rect(x + (n - 1) * 52f, y, 46f, 28f), $"★ {n}"))
                {
                    _rating = n;
                }
                GUI.backgroundColor = prev;
            }
            y += 38f;

            _finalFeedbackText = GUI.TextArea(new Rect(x, y, cw, 110f), _finalFeedbackText);
            y += 120f;

            if (!string.IsNullOrEmpty(_statusMessage))
            {
                GUI.Label(new Rect(x, y, cw, 22f), _statusMessage);
                y += 24f;
            }

            GUI.enabled = !_isSubmitting;
            if (GUI.Button(new Rect(x, box.yMax - 48f, 120f, 32f), "Keep Playing"))
            {
                CloseOverlay();
            }
            if (GUI.Button(new Rect(box.xMax - 170f, box.yMax - 48f, 150f, 32f), _isSubmitting ? "Uploading..." : "Upload & Finish"))
            {
                StartCoroutine(SubmitFinish());
            }
            GUI.enabled = true;
        }

        private void HandleDrawingInput(Rect imgRect)
        {
            var e = Event.current;
            if (e == null) return;
            if (e.type == EventType.MouseDown && e.button == 0 && imgRect.Contains(e.mousePosition))
            {
                _activeStroke = new Stroke { ColorHex = _activeColorHex, Color = _activeColor };
                _activeStroke.Points.Add(NormPoint(imgRect, e.mousePosition));
                _strokes.Add(_activeStroke);
                e.Use();
            }
            else if (e.type == EventType.MouseDrag && _activeStroke != null && imgRect.Contains(e.mousePosition))
            {
                if (_activeStroke.Points.Count < 400)
                {
                    _activeStroke.Points.Add(NormPoint(imgRect, e.mousePosition));
                }
                e.Use();
            }
            else if (e.type == EventType.MouseUp && _activeStroke != null)
            {
                _activeStroke = null;
                e.Use();
            }
        }

        private static Vector2 NormPoint(Rect rect, Vector2 p)
        {
            return new Vector2(
                Mathf.Clamp01((p.x - rect.x) / rect.width),
                Mathf.Clamp01((p.y - rect.y) / rect.height)
            );
        }

        private void DrawStrokes(Rect imgRect)
        {
            foreach (var st in _strokes)
            {
                for (int i = 1; i < st.Points.Count; i++)
                {
                    Vector2 a = new Vector2(imgRect.x + st.Points[i - 1].x * imgRect.width, imgRect.y + st.Points[i - 1].y * imgRect.height);
                    Vector2 b = new Vector2(imgRect.x + st.Points[i].x * imgRect.width, imgRect.y + st.Points[i].y * imgRect.height);
                    DrawLine(a, b, st.Color, 4f);
                }
            }
        }

        private void DrawRect(Rect r, Color c)
        {
            if (_pixelTex == null) return;
            var prev = GUI.color;
            GUI.color = c;
            GUI.DrawTexture(r, _pixelTex);
            GUI.color = prev;
        }

        private void DrawLine(Vector2 a, Vector2 b, Color c, float width)
        {
            if (_pixelTex == null) return;
            var delta = b - a;
            float len = delta.magnitude;
            if (len < 0.5f) return;
            float angle = Mathf.Atan2(delta.y, delta.x) * Mathf.Rad2Deg;
            var prevMatrix = GUI.matrix;
            var prevColor = GUI.color;
            GUI.color = c;
            GUIUtility.RotateAroundPivot(angle, a);
            GUI.DrawTexture(new Rect(a.x, a.y - width * 0.5f, len, width), _pixelTex);
            GUI.matrix = prevMatrix;
            GUI.color = prevColor;
        }

        private IEnumerator StartRemoteSession()
        {
            if (!string.IsNullOrEmpty(_sessionId)) yield break;
            var payload = new Dictionary<string, object>
            {
                { "gameId", _gameId },
                { "sdkSessionId", _sdkSessionId },
                { "testerName", _options.TesterName ?? "Playtester" },
                { "platform", "unity" },
                { "gameVersion", _gameVersion }
            };
            if (!string.IsNullOrEmpty(_options.InviteToken)) payload["token"] = _options.InviteToken;
            if (!string.IsNullOrEmpty(_options.TesterEmail)) payload["testerEmail"] = _options.TesterEmail;

            byte[] body = Encoding.UTF8.GetBytes(LogLudoJson.Serialize(payload));
            using (var req = new UnityWebRequest($"{_dashboardUrl}/api/playlytics/sessions", "POST"))
            {
                req.uploadHandler = new UploadHandlerRaw(body);
                req.downloadHandler = new DownloadHandlerBuffer();
                req.SetRequestHeader("Content-Type", "application/json");
                yield return req.SendWebRequest();
                if (req.result == UnityWebRequest.Result.Success)
                {
                    var dict = LogLudoJson.DeserializeObject(req.downloadHandler.text);
                    if (dict != null && dict.TryGetValue("sessionId", out var sidObj) && sidObj != null)
                    {
                        _sessionId = sidObj.ToString();
                        if (dict.TryGetValue("pairingCode", out var pcObj) && pcObj != null) _pairingCode = pcObj.ToString();
                        if (dict.TryGetValue("uploadUrl", out var upObj) && upObj != null) _uploadUrl = upObj.ToString();
                        if (dict.TryGetValue("fallbackUploadUrl", out var fbObj) && fbObj != null) _fallbackUploadUrl = fbObj.ToString();
                    }
                }
            }
        }

        private IEnumerator SubmitAnnotation(int timestampMs, string comment)
        {
            _isSubmitting = true;
            RecordEvent("Playtester Comment", "comment", comment);

            var drawings = new List<Dictionary<string, object>>();
            foreach (var st in _strokes)
            {
                var pts = new List<Dictionary<string, object>>();
                foreach (var p in st.Points)
                {
                    pts.Add(new Dictionary<string, object> { { "x", p.x }, { "y", p.y } });
                }
                drawings.Add(new Dictionary<string, object> { { "color", st.ColorHex }, { "width", 4 }, { "points", pts } });
            }

            string dataUrl = null;
            if (_freezeTexture != null)
            {
                byte[] png = _freezeTexture.EncodeToPNG();
                if (png != null && png.Length > 0)
                {
                    dataUrl = "data:image/png;base64," + Convert.ToBase64String(png);
                }
            }

            if (!string.IsNullOrEmpty(_sessionId))
            {
                var payload = new Dictionary<string, object>
                {
                    { "timestampMs", timestampMs },
                    { "sceneName", _currentScene },
                    { "comment", comment },
                    { "drawings", drawings }
                };
                if (!string.IsNullOrEmpty(dataUrl)) payload["screenshotDataUrl"] = dataUrl;
                byte[] body = Encoding.UTF8.GetBytes(LogLudoJson.Serialize(payload));
                using (var req = new UnityWebRequest($"{_dashboardUrl}/api/playlytics/sessions/{_sessionId}/annotations", "POST"))
                {
                    req.uploadHandler = new UploadHandlerRaw(body);
                    req.downloadHandler = new DownloadHandlerBuffer();
                    req.SetRequestHeader("Content-Type", "application/json");
                    yield return req.SendWebRequest();
                }
            }

            _isSubmitting = false;
            CloseOverlay();
        }

        private IEnumerator SubmitFinish()
        {
            _isSubmitting = true;
            int durationMs = ElapsedMs();
            if (_sceneTimeline.Count > 0)
            {
                _sceneTimeline[_sceneTimeline.Count - 1]["endMs"] = durationMs;
            }

            byte[] videoBytes = null;
            if (!string.IsNullOrEmpty(_options.VideoFilePath) && File.Exists(_options.VideoFilePath))
            {
                videoBytes = File.ReadAllBytes(_options.VideoFilePath);
            }

            bool uploaded = false;
            if (videoBytes != null && videoBytes.Length > 0)
            {
                _statusMessage = "Uploading gameplay video...";
                if (!string.IsNullOrEmpty(_uploadUrl))
                {
                    var form = new WWWForm();
                    form.AddBinaryData("file", videoBytes, "playtest.webm", "video/webm");
                    using (var up = UnityWebRequest.Post(_uploadUrl, form))
                    {
                        yield return up.SendWebRequest();
                        uploaded = up.result == UnityWebRequest.Result.Success;
                    }
                }
                else if (!string.IsNullOrEmpty(_fallbackUploadUrl))
                {
                    using (var up = new UnityWebRequest($"{_dashboardUrl}{_fallbackUploadUrl}", "PUT"))
                    {
                        up.uploadHandler = new UploadHandlerRaw(videoBytes);
                        up.downloadHandler = new DownloadHandlerBuffer();
                        up.SetRequestHeader("Content-Type", "video/webm");
                        yield return up.SendWebRequest();
                        uploaded = up.result == UnityWebRequest.Result.Success;
                    }
                }
            }

            if (!string.IsNullOrEmpty(_sessionId))
            {
                _statusMessage = "Finalizing playtest session...";
                var payload = new Dictionary<string, object>
                {
                    { "finalFeedback", (_finalFeedbackText ?? string.Empty).Trim() },
                    { "durationMs", durationMs },
                    { "videoSizeBytes", videoBytes?.Length ?? 0 },
                    { "videoUploaded", uploaded },
                    { "sceneTimeline", _sceneTimeline },
                    { "events", _events }
                };
                if (_rating >= 1 && _rating <= 5) payload["rating"] = _rating;

                byte[] body = Encoding.UTF8.GetBytes(LogLudoJson.Serialize(payload));
                using (var req = new UnityWebRequest($"{_dashboardUrl}/api/playlytics/sessions/{_sessionId}/complete", "POST"))
                {
                    req.uploadHandler = new UploadHandlerRaw(body);
                    req.downloadHandler = new DownloadHandlerBuffer();
                    req.SetRequestHeader("Content-Type", "application/json");
                    yield return req.SendWebRequest();
                }
            }

            _finished = true;
            _allowQuit = true;
            _isSubmitting = false;
            Time.timeScale = _prevTimeScale;
            Application.Quit();
        }
    }
}
