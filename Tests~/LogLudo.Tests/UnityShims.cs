using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;

namespace UnityEngine
{
    public struct Vector2
    {
        public float x, y;
        public static Vector2 zero => new Vector2(0f, 0f);
        public Vector2(float x, float y) { this.x = x; this.y = y; }
        public static Vector2 operator -(Vector2 a, Vector2 b) => new Vector2(a.x - b.x, a.y - b.y);
        public float magnitude => (float)Math.Sqrt(x * x + y * y);
    }

    public struct Vector3
    {
        public float x, y, z;
        public Vector3(float x, float y, float z) { this.x = x; this.y = y; this.z = z; }
        public static Vector3 zero => new Vector3(0f, 0f, 0f);
        public static Vector3 operator +(Vector3 a, Vector3 b) => new Vector3(a.x + b.x, a.y + b.y, a.z + b.z);
        public static Vector3 operator *(Vector3 a, float d) => new Vector3(a.x * d, a.y * d, a.z * d);
        public float sqrMagnitude => x * x + y * y + z * z;
        public Vector3 normalized
        {
            get
            {
                float mag = (float)Math.Sqrt(sqrMagnitude);
                return mag > 1e-5f ? new Vector3(x / mag, y / mag, z / mag) : zero;
            }
        }
    }

    public struct Vector2Int
    {
        public int x, y;
        public Vector2Int(int x, int y) { this.x = x; this.y = y; }
    }

    public struct Vector3Int
    {
        public int x, y, z;
        public Vector3Int(int x, int y, int z) { this.x = x; this.y = y; this.z = z; }
    }

    public enum EventType { Repaint, Layout, MouseDown, MouseDrag, MouseUp }
    public enum ScaleMode { StretchToFill, ScaleToFit }

    public class Event
    {
        public static Event current => null;
        public EventType type;
        public int button;
        public Vector2 mousePosition;
        public void Use() {}
    }

    public static class GUIUtility { public static void RotateAroundPivot(float angle, Vector2 pivot) {} }

    public static class GUI
    {
        public static bool enabled = true;
        public static Color color = Color.white;
        public static Color backgroundColor = Color.white;
        public static object matrix = null;
        public static bool Button(Rect r, string text) => false;
        public static void Label(Rect r, string text) {}
        public static string TextArea(Rect r, string text) => text;
        public static void DrawTexture(Rect r, Texture2D tex, ScaleMode mode = ScaleMode.StretchToFill) {}
    }

    public class WWWForm
    {
        public void AddBinaryData(string field, byte[] data, string fileName, string mimeType) {}
    }

    public struct Color
    {
        public float r, g, b, a;
        public static Color white => new Color(1f, 1f, 1f, 1f);
        public static Color black => new Color(0f, 0f, 0f, 1f);
        public static Color gray => new Color(0.5f, 0.5f, 0.5f, 1f);
        public Color(float r, float g, float b, float a = 1f) { this.r = r; this.g = g; this.b = b; this.a = a; }
    }

    public struct Color32
    {
        public byte r, g, b, a;
        public Color32(byte r, byte g, byte b, byte a) { this.r = r; this.g = g; this.b = b; this.a = a; }
    }

    public struct Quaternion
    {
        public float x, y, z, w;
        public Quaternion(float x, float y, float z, float w) { this.x = x; this.y = y; this.z = z; this.w = w; }
        public static Quaternion identity => new Quaternion(0f, 0f, 0f, 1f);
        public static Quaternion Euler(float x, float y, float z) => identity;
    }

    public struct Rect
    {
        public float x;
        public float y;
        public float width;
        public float height;
        public float xMin => x;
        public float yMin => y;
        public float xMax => x + width;
        public float yMax => y + height;
        public Rect(float x, float y, float w, float h) { this.x = x; this.y = y; this.width = w; this.height = h; }
        public bool Contains(Vector2 p) => p.x >= x && p.x <= xMax && p.y >= y && p.y <= yMax;
    }

    public static class Screen
    {
        public static int width = 1280;
        public static int height = 720;
    }

    public class RectTransform : Transform
    {
        public Rect rect = new Rect(0f, 0f, 100f, 40f);
        public void GetWorldCorners(Vector3[] fourCornersArray)
        {
            if (fourCornersArray == null || fourCornersArray.Length < 4) return;
            fourCornersArray[0] = new Vector3(rect.xMin, rect.yMin, 0f);
            fourCornersArray[1] = new Vector3(rect.xMin, rect.yMax, 0f);
            fourCornersArray[2] = new Vector3(rect.xMax, rect.yMax, 0f);
            fourCornersArray[3] = new Vector3(rect.xMax, rect.yMin, 0f);
        }
    }

    public static class RectTransformUtility
    {
        public static bool ScreenPointToLocalPointInRectangle(RectTransform rect, Vector2 screenPoint, Camera cam, out Vector2 localPoint)
        {
            localPoint = screenPoint;
            return rect != null;
        }
        public static Vector2 WorldToScreenPoint(Camera cam, Vector3 worldPoint) => new Vector2(worldPoint.x, worldPoint.y);
    }

    public struct Bounds
    {
        public Vector3 center;
        public Vector3 size;
        public Vector3 min => new Vector3(center.x - size.x * 0.5f, center.y - size.y * 0.5f, center.z - size.z * 0.5f);
        public Vector3 max => new Vector3(center.x + size.x * 0.5f, center.y + size.y * 0.5f, center.z + size.z * 0.5f);
        public Bounds(Vector3 center, Vector3 size) { this.center = center; this.size = size; }
        public void Encapsulate(Bounds other) {}
        public void Expand(Vector3 amount) { size = size + amount; }
    }

    public static class ColorUtility
    {
        public static string ToHtmlStringRGBA(Color c)
        {
            return string.Format(CultureInfo.InvariantCulture, "{0:X2}{1:X2}{2:X2}{3:X2}",
                (byte)Mathf.Clamp(Mathf.RoundToInt(c.r * 255f), 0, 255),
                (byte)Mathf.Clamp(Mathf.RoundToInt(c.g * 255f), 0, 255),
                (byte)Mathf.Clamp(Mathf.RoundToInt(c.b * 255f), 0, 255),
                (byte)Mathf.Clamp(Mathf.RoundToInt(c.a * 255f), 0, 255));
        }
        public static string ToHtmlStringRGBA(Color32 c) =>
            string.Format(CultureInfo.InvariantCulture, "{0:X2}{1:X2}{2:X2}{3:X2}", c.r, c.g, c.b, c.a);
    }

    public static class Mathf
    {
        public static float Sqrt(float f) => (float)Math.Sqrt(f);
        public static float Max(float a, float b) => a > b ? a : b;
        public static int Max(int a, int b) => a > b ? a : b;
        public static float Min(float a, float b) => a < b ? a : b;
        public static int Min(int a, int b) => a < b ? a : b;
        public static int Clamp(int v, int min, int max) => v < min ? min : (v > max ? max : v);
        public static int RoundToInt(float f) => (int)Math.Round(f);
        public static int CeilToInt(float f) => (int)Math.Ceiling(f);
        public static float Clamp01(float v) => v < 0f ? 0f : (v > 1f ? 1f : v);
        public static float Atan2(float y, float x) => (float)Math.Atan2(y, x);
        public const float Rad2Deg = 57.29578f;
    }

    public class Object
    {
        public string name = "";
        public int GetInstanceID() => GetHashCode();
        public static T FindObjectOfType<T>() where T : Object => null;
        public static T[] FindObjectsOfType<T>() where T : Object => Array.Empty<T>();
        public static void DontDestroyOnLoad(Object target) {}
        public static void Destroy(Object obj) {}
        public static void DestroyImmediate(Object obj) {}
    }

    public class ScriptableObject : Object
    {
        public static T CreateInstance<T>() where T : ScriptableObject, new() => new T();
    }

    public class Component : Object
    {
        public GameObject gameObject => new GameObject();
        public Transform transform => new Transform();
        public T GetComponent<T>() where T : class => null;
        public T GetComponentInParent<T>() where T : class => null;
    }

    public class Transform : Component
    {
        public Vector3 position;
        public Quaternion rotation;
    }

    public class GameObject : Object
    {
        public bool activeInHierarchy = true;
        public Transform transform { get; } = new Transform();
        public GameObject() {}
        public GameObject(string name) { this.name = name; }
        public T AddComponent<T>() where T : Component, new() => new T();
    }

    public class MonoBehaviour : Component
    {
        public Coroutine StartCoroutine(IEnumerator routine) => new Coroutine();
    }

    public class Coroutine {}
    public class YieldInstruction {}
    public sealed class WaitForEndOfFrame : YieldInstruction {}
    public sealed class WaitForSecondsRealtime : YieldInstruction { public WaitForSecondsRealtime(float s) {} }
    public static class JsonUtility
    {
        public static T FromJson<T>(string json) => default;
    }

    public class AsyncOperation
    {
        public bool isDone => true;
        public event Action<AsyncOperation> completed;
    }

    public class Renderer : Component { public bool enabled = true; public Bounds bounds; }
    public class SpriteRenderer : Renderer {}
    public class MeshRenderer : Renderer {}
    public class SkinnedMeshRenderer : Renderer {}
    public class Canvas : Component {}

    public class TerrainData { public Vector3 size; }
    public class Terrain : Component
    {
        public TerrainData terrainData;
        public static Terrain[] activeTerrains => Array.Empty<Terrain>();
    }

    public class Rigidbody : Component {}
    public class Rigidbody2D : Component {}
    public class Collider : Component {}
    public class Collider2D : Component {}

    public enum CameraClearFlags { Skybox, SolidColor }
    public class Camera : Component
    {
        public static Camera main => null;
        public bool enabled;
        public bool orthographic;
        public float orthographicSize;
        public float aspect;
        public float nearClipPlane;
        public float farClipPlane;
        public CameraClearFlags clearFlags;
        public Color backgroundColor;
        public int cullingMask;
        public RenderTexture targetTexture;
        public void Render() {}
    }

    public enum RenderTextureFormat { ARGB32 }
    public enum TextureFormat { RGBA32 }
    public class RenderTexture : Object
    {
        public static RenderTexture active;
        public static RenderTexture GetTemporary(int w, int h, int d, RenderTextureFormat f) => new RenderTexture();
        public static void ReleaseTemporary(RenderTexture rt) {}
    }

    public class Texture2D : Object
    {
        public int width = 100, height = 100;
        public Texture2D(int w, int h) { width = w; height = h; }
        public Texture2D(int w, int h, TextureFormat f, bool m) { width = w; height = h; }
        public void SetPixel(int x, int y, Color c) {}
        public void ReadPixels(Rect r, int x, int y) {}
        public void Apply(bool m = true) {}
        public byte[] EncodeToPNG() => new byte[] { 137, 80, 78, 71 };
    }

    public static class ScreenCapture
    {
        public static Texture2D CaptureScreenshotAsTexture() => new Texture2D(100, 100, TextureFormat.RGBA32, false);
    }

    public enum KeyCode { LeftControl, RightControl, LeftCommand, RightCommand, LeftShift, RightShift, F8, F9, F10 }
    public static class Input
    {
        public static bool GetKey(KeyCode k) => false;
        public static bool GetKeyDown(KeyCode k) => false;
    }

    public static class Resources
    {
        public static T Load<T>(string path) where T : Object => null;
    }

    public static class Time
    {
        public static float unscaledDeltaTime => 0.016f;
        public static float realtimeSinceStartup => 0f;
        public static float timeScale = 1f;
    }

    public enum RuntimePlatform { WindowsPlayer, WindowsEditor, OSXPlayer, OSXEditor, LinuxPlayer, LinuxEditor, LinuxServer, Android, IPhonePlayer, WebGLPlayer, Switch, PS4, PS5, XboxOne, GameCoreXboxOne, GameCoreXboxSeries }
    public enum LogType { Error, Assert, Warning, Log, Exception }

    public static class Application
    {
        public static bool isMobilePlatform => false;
        public static RuntimePlatform platform => RuntimePlatform.OSXEditor;
        public static string persistentDataPath => System.IO.Path.GetTempPath();
        public static string unityVersion => "2022.3.10f1";
        public static string version => "1.0.0";
        public static bool isEditor => true;
        public delegate void LogCallback(string condition, string stackTrace, LogType type);
        public static event LogCallback logMessageReceivedThreaded;
        public static event Action quitting;
        public static event Func<bool> wantsToQuit;
        public static void Quit() {}
        internal static void ClearShimEvents() { logMessageReceivedThreaded = null; quitting = null; wantsToQuit = null; }
    }

    public static class Debug
    {
        public static bool isDebugBuild => true;
        public static void Log(object msg) {}
        public static void LogWarning(object msg) {}
    }

    namespace Rendering { public enum GraphicsDeviceType { Null, Metal } }

    public static class SystemInfo
    {
        public static Rendering.GraphicsDeviceType graphicsDeviceType => Rendering.GraphicsDeviceType.Metal;
        public static string deviceModel => "MacBookPro";
        public static string operatingSystem => "macOS";
        public static string graphicsDeviceName => "Apple M3";
        public static string processorType => "Apple Silicon";
    }

    public enum RuntimeInitializeLoadType { BeforeSceneLoad }

    [AttributeUsage(AttributeTargets.Method)]
    public sealed class RuntimeInitializeOnLoadMethodAttribute : Attribute
    {
        public RuntimeInitializeOnLoadMethodAttribute(RuntimeInitializeLoadType t) {}
    }

    [AttributeUsage(AttributeTargets.Class)]
    public sealed class DisallowMultipleComponent : Attribute {}

    [AttributeUsage(AttributeTargets.Class)]
    public sealed class CreateAssetMenuAttribute : Attribute
    {
        public string fileName;
        public string menuName;
        public int order;
    }

    [AttributeUsage(AttributeTargets.Field)] public sealed class HeaderAttribute : Attribute { public HeaderAttribute(string h) {} }
    [AttributeUsage(AttributeTargets.Field)] public sealed class TooltipAttribute : Attribute { public TooltipAttribute(string t) {} }
    [AttributeUsage(AttributeTargets.Field)] public sealed class RangeAttribute : Attribute { public RangeAttribute(float min, float max) {} }
}

namespace UnityEngine.Networking
{
    public class UploadHandlerRaw { public UploadHandlerRaw(byte[] data) {} }
    public class DownloadHandlerBuffer { public string text => ""; }
    public sealed class UnityWebRequest : IDisposable
    {
        public const string kHttpVerbPOST = "POST";
        public enum Result { InProgress, Success, ConnectionError, ProtocolError }
        public UploadHandlerRaw uploadHandler;
        public DownloadHandlerBuffer downloadHandler;
        public int timeout;
        public Result result => Result.Success;
        public long responseCode => 200;
        public string error => "";
        public UnityWebRequest(string url, string method) {}
        public static UnityWebRequest Get(string url) => new UnityWebRequest(url, "GET");
        public static UnityWebRequest Post(string url, WWWForm form) => new UnityWebRequest(url, "POST");
        public static string EscapeURL(string s) => Uri.EscapeDataString(s ?? "");
        public void SetRequestHeader(string k, string v) {}
        public UnityEngine.AsyncOperation SendWebRequest() => new UnityEngine.AsyncOperation();
        public void Dispose() {}
    }
}

namespace UnityEngine.SceneManagement
{
    public enum LoadSceneMode { Single }
    public struct Scene
    {
        public string name => "MainScene";
        public bool IsValid() => true;
    }
    public static class SceneManager
    {
        public static int sceneCountInBuildSettings => 1;
        public static event Action<Scene, Scene> activeSceneChanged;
        public static Scene GetActiveScene() => new Scene();
        public static void LoadScene(int idx) {}
        public static UnityEngine.AsyncOperation LoadSceneAsync(string path, LoadSceneMode mode) => new UnityEngine.AsyncOperation();
        internal static void ClearShimEvents() { activeSceneChanged = null; }
    }
    public static class SceneUtility
    {
        public static string GetScenePathByBuildIndex(int i) => "Assets/Scenes/MainScene.unity";
    }
}

namespace UnityEditor
{
    public enum MessageType { Info }
    public enum SettingsScope { Project }
    [AttributeUsage(AttributeTargets.Method)]
    public sealed class MenuItemAttribute : Attribute { public MenuItemAttribute(string itemName, bool isValidateFunction = false, int priority = 0) {} }
    [AttributeUsage(AttributeTargets.Method)]
    public sealed class SettingsProviderAttribute : Attribute {}
    public static class Selection { public static UnityEngine.Object activeObject; }
    public static class EditorGUIUtility { public static void PingObject(UnityEngine.Object obj) {} }
    public static class EditorApplication { public static bool isPlaying => false; }
    public static class EditorUtility { public static bool DisplayDialog(string t, string m, string ok) => true; }
    public static class EditorGUILayout
    {
        public static void HelpBox(string m, MessageType t) {}
        public static void LabelField(string label, object style = null) {}
        public static void LabelField(string label, string value) {}
        public static string TextField(string label, string value) => value;
        public static float Slider(string label, float value, float left, float right) => value;
        public static bool Toggle(string label, bool value) => value;
        public static UnityEngine.Vector3 Vector3Field(string label, UnityEngine.Vector3 value) => value;
        public static void Space(float width = 6f) {}
        public static void BeginHorizontal() {}
        public static void EndHorizontal() {}
    }
    public static class EditorStyles { public static object boldLabel => null; }
    public static class GUILayout
    {
        public static bool Button(string t, params object[] opts) => false;
        public static object Height(float h) => null;
        public static object Width(float w) => null;
    }
    public class EditorWindow : UnityEngine.ScriptableObject
    {
        public static T GetWindow<T>(string title = null) where T : EditorWindow, new() => new T();
        public void Repaint() {}
    }
    public class SceneView
    {
        public static event Action<SceneView> duringSceneGui;
        public static void RepaintAll() {}
    }
    public static class Handles
    {
        public delegate void CapFunction(int controlID, UnityEngine.Vector3 position, UnityEngine.Quaternion rotation, float size, UnityEngine.EventType eventType);
        public static UnityEngine.Color color;
        public static void SphereHandleCap(int controlID, UnityEngine.Vector3 position, UnityEngine.Quaternion rotation, float size, UnityEngine.EventType eventType) {}
        public static bool Button(UnityEngine.Vector3 position, UnityEngine.Quaternion direction, float size, float pickSize, CapFunction capFunction) => false;
        public static void DrawLine(UnityEngine.Vector3 p1, UnityEngine.Vector3 p2) {}
    }
    public class Editor : UnityEngine.ScriptableObject { public static Editor CreateEditor(UnityEngine.Object obj) => new Editor(); public void OnInspectorGUI() {} }
    public class SettingsProvider
    {
        public string label;
        public Action<string> guiHandler;
        public string[] keywords;
        public SettingsProvider(string path, SettingsScope scope) {}
    }
    public static class AssetDatabase
    {
        public static T LoadAssetAtPath<T>(string p) where T : UnityEngine.Object => null;
        public static void CreateAsset(UnityEngine.Object o, string p) {}
        public static void SaveAssets() {}
        public static void Refresh() {}
    }
}
