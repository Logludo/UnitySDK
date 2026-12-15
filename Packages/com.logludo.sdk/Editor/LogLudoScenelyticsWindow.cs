#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using UnityEngine.Networking;

namespace LogLudo.Editor
{
    public class LogLudoScenelyticsWindow : EditorWindow
    {
        private const string DefaultEndpoint = "https://dashboard.logludo.com/api/scenelytics/3d";

        [Serializable]
        private class PointDto
        {
            public string id;
            public string timestamp;
            public string gameVersion;
            public string eventName;
            public string sceneName;
            public string platform;
            public float x;
            public float y;
            public float z;
            public float[] lookDir;
            public float value;
        }

        [Serializable]
        private class ResponseDto
        {
            public bool success;
            public string error;
            public PointDto[] events;
        }

        private string _gameId = "";
        private string _endpointUrl = DefaultEndpoint;
        private string _sceneFilter = "";
        private float _pointRadius = 0.35f;
        private bool _showOverlay = true;
        private bool _showSightlines = true;
        private string _status = "Ready. Enter Game ID and click Fetch.";

        private readonly List<PointDto> _points = new List<PointDto>();
        private PointDto _selectedPoint;
        private UnityWebRequest _activeRequest;

        [MenuItem("Window/LogLudo/SceneLytics 3D")]
        public static void ShowWindow()
        {
            GetWindow<LogLudoScenelyticsWindow>("SceneLytics 3D");
        }

        private void OnEnable()
        {
            SceneView.duringSceneGui += OnSceneGUI;
        }

        private void OnDisable()
        {
            SceneView.duringSceneGui -= OnSceneGUI;
            if (_activeRequest != null)
            {
                _activeRequest.Dispose();
                _activeRequest = null;
            }
        }

        private void OnGUI()
        {
            EditorGUILayout.LabelField("LogLudo SceneLytics 3D", EditorStyles.boldLabel);
            EditorGUILayout.Space(4);

            _gameId = EditorGUILayout.TextField("Game ID", _gameId);
            _endpointUrl = EditorGUILayout.TextField("3D API URL", _endpointUrl);
            _sceneFilter = EditorGUILayout.TextField("Scene Filter", _sceneFilter);
            _pointRadius = EditorGUILayout.Slider("Point Radius", _pointRadius, 0.05f, 3.0f);
            _showOverlay = EditorGUILayout.Toggle("Show Scene Overlay", _showOverlay);
            _showSightlines = EditorGUILayout.Toggle("Show Sightlines", _showSightlines);

            EditorGUILayout.Space(6);
            EditorGUILayout.BeginHorizontal();
            GUI.enabled = _activeRequest == null;
            if (GUILayout.Button("Fetch & Overlay"))
            {
                FetchPoints();
            }
            GUI.enabled = true;
            if (GUILayout.Button("Clear", GUILayout.Width(70)))
            {
                _points.Clear();
                _selectedPoint = null;
                _status = "Cleared.";
                SceneView.RepaintAll();
            }
            EditorGUILayout.EndHorizontal();

            EditorGUILayout.HelpBox(_status, MessageType.Info);

            if (_selectedPoint != null)
            {
                EditorGUILayout.Space(6);
                EditorGUILayout.LabelField("Selected Point", EditorStyles.boldLabel);
                EditorGUILayout.LabelField("Event", _selectedPoint.eventName);
                EditorGUILayout.LabelField("Scene", _selectedPoint.sceneName);
                Vector3 unityPos = ToUnityCoords(_selectedPoint);
                EditorGUILayout.Vector3Field("Unity Position", unityPos);
                EditorGUILayout.LabelField("Version", _selectedPoint.gameVersion);
                EditorGUILayout.LabelField("Timestamp", _selectedPoint.timestamp);
            }
        }

        private void FetchPoints()
        {
            if (string.IsNullOrWhiteSpace(_gameId))
            {
                _status = "Please enter a Game ID.";
                return;
            }

            string baseUrl = string.IsNullOrWhiteSpace(_endpointUrl) ? DefaultEndpoint : _endpointUrl.Trim();
            string url = $"{baseUrl}?gameId={UnityWebRequest.EscapeURL(_gameId.Trim())}";
            if (!string.IsNullOrWhiteSpace(_sceneFilter))
            {
                url += $"&sceneName={UnityWebRequest.EscapeURL(_sceneFilter.Trim())}";
            }

            _status = "Fetching 3D points...";
            _activeRequest = UnityWebRequest.Get(url);
            var op = _activeRequest.SendWebRequest();
            op.completed += _ =>
            {
                try
                {
                    if (_activeRequest.result != UnityWebRequest.Result.Success)
                    {
                        _status = $"Request failed: {_activeRequest.error}";
                    }
                    else
                    {
                        var resp = JsonUtility.FromJson<ResponseDto>(_activeRequest.downloadHandler.text);
                        if (resp != null && resp.success)
                        {
                            _points.Clear();
                            if (resp.events != null) _points.AddRange(resp.events);
                            _status = $"Loaded {_points.Count} 3D points.";
                        }
                        else
                        {
                            _status = resp?.error ?? "Invalid API response.";
                        }
                    }
                }
                catch (Exception ex)
                {
                    _status = $"Parse error: {ex.Message}";
                }
                finally
                {
                    _activeRequest.Dispose();
                    _activeRequest = null;
                    Repaint();
                    SceneView.RepaintAll();
                }
            };
        }

        private void OnSceneGUI(SceneView sceneView)
        {
            if (!_showOverlay || _points.Count == 0) return;

            for (int i = 0; i < _points.Count; i++)
            {
                PointDto pt = _points[i];
                Vector3 pos = ToUnityCoords(pt);
                Handles.color = ColorForEvent(pt.eventName);

                if (Handles.Button(pos, Quaternion.identity, _pointRadius, _pointRadius * 1.2f, Handles.SphereHandleCap))
                {
                    _selectedPoint = pt;
                    Repaint();
                }

                if (_showSightlines && pt.lookDir != null && pt.lookDir.Length >= 3)
                {
                    // Un-flip X from canonical rh_y_up back to Unity lh_y_up
                    Vector3 dir = new Vector3(-pt.lookDir[0], pt.lookDir[1], pt.lookDir[2]).normalized;
                    Handles.DrawLine(pos, pos + dir * (_pointRadius * 3.0f));
                }
            }
        }

        private static Vector3 ToUnityCoords(PointDto pt)
        {
            // Canonical storage is right-handed Y-up; Unity is left-handed Y-up
            return new Vector3(-pt.x, pt.y, pt.z);
        }

        private static Color ColorForEvent(string eventName)
        {
            switch ((eventName ?? "").ToLowerInvariant())
            {
                case "player_death":
                case "death":
                    return new Color(0.957f, 0.247f, 0.369f);
                case "fps_drop":
                    return new Color(0.961f, 0.620f, 0.043f);
                case "stuck_detected":
                case "stuck":
                    return new Color(0.984f, 0.573f, 0.235f);
                case "checkpoint_reached":
                case "checkpoint":
                    return new Color(0.063f, 0.725f, 0.506f);
                case "path_sample":
                case "breadcrumb":
                    return new Color(0.220f, 0.741f, 0.973f);
                default:
                    return new Color(0.659f, 0.333f, 0.969f);
            }
        }
    }
}
#endif
