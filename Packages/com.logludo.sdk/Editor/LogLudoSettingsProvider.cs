using System.IO;
using UnityEditor;
using UnityEngine;

namespace LogLudo.Editor
{
    /// <summary>
    /// Unity Editor integration for LogLudo: Project Settings panel, quick asset creation,
    /// and SceneLytics capture shortcuts.
    /// </summary>
    internal static class LogLudoSettingsProvider
    {
        private const string AssetPath = "Assets/Resources/LogLudoSettings.asset";

        [MenuItem("Window/LogLudo/Settings", false, 100)]
        public static void OpenOrCreateSettings()
        {
            LogLudoSettings settings = GetOrCreateSettingsAsset();
            Selection.activeObject = settings;
            EditorGUIUtility.PingObject(settings);
        }

        [MenuItem("Tools/LogLudo/Capture Current Scene (Play Mode)", false, 200)]
        public static void CaptureCurrentSceneMenu()
        {
            if (!EditorApplication.isPlaying)
            {
                EditorUtility.DisplayDialog(
                    "LogLudo SceneLytics",
                    "Enter Play Mode first, then trigger Capture Current Scene (or press Ctrl+Shift+F9 in the Game view).",
                    "OK"
                );
                return;
            }
            LogLudoSDK.CaptureScene();
        }

        [MenuItem("Tools/LogLudo/Capture All Build Scenes (Play Mode)", false, 201)]
        public static void CaptureAllScenesMenu()
        {
            if (!EditorApplication.isPlaying)
            {
                EditorUtility.DisplayDialog(
                    "LogLudo SceneLytics",
                    "Enter Play Mode first, then trigger Capture All Build Scenes (or press Ctrl+Shift+F10 in the Game view).",
                    "OK"
                );
                return;
            }
            LogLudoSDK.CaptureAllScenes();
        }

        [SettingsProvider]
        public static SettingsProvider CreateProjectSettingsProvider()
        {
            var provider = new SettingsProvider("Project/LogLudo", SettingsScope.Project)
            {
                label = "LogLudo Analytics",
                guiHandler = _ =>
                {
                    LogLudoSettings settings = Resources.Load<LogLudoSettings>("LogLudoSettings");
                    if (settings == null)
                    {
                        EditorGUILayout.HelpBox(
                            "No LogLudoSettings asset found at Assets/Resources/LogLudoSettings.asset.\n" +
                            "If you integrated via Autolytics, your Game ID is already embedded in code. " +
                            "Create a settings asset only if you want to override configuration in the Inspector.",
                            MessageType.Info
                        );
                        if (GUILayout.Button("Create Assets/Resources/LogLudoSettings.asset", GUILayout.Height(28)))
                        {
                            settings = GetOrCreateSettingsAsset();
                            Selection.activeObject = settings;
                        }
                        return;
                    }

                    UnityEditor.Editor editor = UnityEditor.Editor.CreateEditor(settings);
                    editor.OnInspectorGUI();
                    Object.DestroyImmediate(editor);
                },
                keywords = new[] { "LogLudo", "Analytics", "Telemetry", "SceneLytics", "Experiments" },
            };
            return provider;
        }

        private static LogLudoSettings GetOrCreateSettingsAsset()
        {
            LogLudoSettings existing = AssetDatabase.LoadAssetAtPath<LogLudoSettings>(AssetPath);
            if (existing != null) return existing;

            string dir = Path.GetDirectoryName(AssetPath);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
            {
                Directory.CreateDirectory(dir);
            }

            LogLudoSettings created = ScriptableObject.CreateInstance<LogLudoSettings>();
            AssetDatabase.CreateAsset(created, AssetPath);
            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();
            return created;
        }
    }
}
