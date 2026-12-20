#if !UNITY_TEST_SHIM
using UnityEngine;
using UnityEngine.EventSystems;

namespace LogLudo
{
    /// <summary>
    /// Drop-in component for any Unity UI element (Button, Toggle, Image, Tab).
    /// Automatically reports deduplicated impressions, exact element-relative (u, v) clicks/taps,
    /// hover dwell duration, rage clicks, and normalized screen layout rects to Scenelytics UI.
    /// </summary>
    [DisallowMultipleComponent]
    [RequireComponent(typeof(RectTransform))]
    public class LogLudoUITracker : MonoBehaviour, IPointerDownHandler, IPointerEnterHandler, IPointerExitHandler
    {
        [Tooltip("Stable analytics identifier (defaults to GameObject name when left empty).")]
        public string elementId = "";

        [Tooltip("Screen or overlay name owning this control (e.g. MainMenu, HUD, PauseModal).")]
        public string uiScreen = "";

        [Tooltip("Semantic element category: button, toggle, slider, tab, card, input, icon, link, menu_item.")]
        public string elementType = "button";

        [Tooltip("Optional human-readable label displayed in Scenelytics UI.")]
        public string elementLabel = "";

        [Tooltip("Record a deduplicated impression each time this element becomes active.")]
        public bool trackImpressionOnEnable = true;

        private RectTransform _rectTransform;
        private float _hoverEnterTime = -1f;

        private void Awake()
        {
            _rectTransform = GetComponent<RectTransform>();
        }

        private void OnEnable()
        {
            if (_rectTransform == null) _rectTransform = GetComponent<RectTransform>();
            if (trackImpressionOnEnable)
            {
                LogLudoSDK.TrackUIImpression(
                    ResolvedId(),
                    uiScreen: string.IsNullOrWhiteSpace(uiScreen) ? null : uiScreen,
                    elementType: elementType,
                    label: string.IsNullOrWhiteSpace(elementLabel) ? null : elementLabel,
                    rectTransform: _rectTransform);
            }
        }

        public void OnPointerEnter(PointerEventData eventData)
        {
            _hoverEnterTime = Time.unscaledTime;
        }

        public void OnPointerExit(PointerEventData eventData)
        {
            _hoverEnterTime = -1f;
        }

        public void OnPointerDown(PointerEventData eventData)
        {
            if (_rectTransform == null) _rectTransform = GetComponent<RectTransform>();
            int? hoverMs = null;
            if (_hoverEnterTime >= 0f)
            {
                hoverMs = Mathf.RoundToInt((Time.unscaledTime - _hoverEnterTime) * 1000f);
                _hoverEnterTime = -1f;
            }
            string inputType = eventData.pointerId >= 0 ? "touch" : "mouse";
            LogLudoSDK.TrackUI(
                ResolvedId(),
                _rectTransform,
                eventData.position,
                eventData.pressEventCamera,
                uiScreen: string.IsNullOrWhiteSpace(uiScreen) ? null : uiScreen,
                elementType: elementType,
                label: string.IsNullOrWhiteSpace(elementLabel) ? null : elementLabel,
                interaction: inputType == "touch" ? "tap" : "click",
                inputType: inputType,
                hoverMs: hoverMs);
        }

        private string ResolvedId()
        {
            return string.IsNullOrWhiteSpace(elementId) ? gameObject.name : elementId.Trim();
        }
    }
}
#endif
