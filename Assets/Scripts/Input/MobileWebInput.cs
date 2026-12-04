using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using UnityEngine.InputSystem.UI;
using UnityEngine.UI;

// Existing world tools read Mouse.current. Feed the same tools from touch so their
// ownership, visibility and drag validation continue to run on mobile clients.
[DefaultExecutionOrder(-10000)]
public sealed class MobileWebInput : MonoBehaviour
{
    public static bool IsCameraGesture { get; private set; }
    private Mouse _mouse;
    private Keyboard _keyboard;
    private Vector2 _previous;
    private bool _pressed;
    private bool _context;
    private bool _escape;
    private bool _keyDown;
    private bool _gestureHeld;
    private Canvas _canvas;
    private Button _contextButton;
    private readonly List<RaycastResult> _hits = new List<RaycastResult>();

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Install()
    {
#if UNITY_WEBGL && !UNITY_EDITOR
        var root = new GameObject("Mobile web controls");
        DontDestroyOnLoad(root);
        root.AddComponent<MobileWebInput>();
#endif
    }

    private void Update()
    {
        var touch = Touchscreen.current;
        if (touch == null) return;
        if (_canvas == null)
        {
            if (!touch.primaryTouch.press.isPressed) return;
            CreateControls();
        }
        _canvas.GetComponent<CanvasScaler>().scaleFactor = Mathf.Clamp(Mathf.Min(Screen.width / 400f, Screen.height / 280f), .75f, 2f);
        _canvas.enabled = Unity.Netcode.NetworkManager.Singleton != null && Unity.Netcode.NetworkManager.Singleton.IsConnectedClient;
        var module = EventSystem.current?.GetComponent<InputSystemUIInputModule>();
        if (module != null) module.pointerBehavior = UIPointerBehavior.SingleUnifiedPointer;

        if (_keyboard != null && _keyDown)
        {
            InputState.Change(_keyboard, new KeyboardState());
            _keyDown = false;
        }
        if (_escape)
        {
            if (_keyboard == null) _keyboard = InputSystem.AddDevice<Keyboard>("Mobile cancel");
            InputState.Change(_keyboard, new KeyboardState(Key.Escape));
            _keyDown = true;
        }
        _escape = false;

        int count = 0;
        foreach (var finger in touch.touches)
            if (finger.press.isPressed) count++;
        IsCameraGesture = count >= 2;
        if (count >= 2) _gestureHeld = true;
        if (count == 0) _gestureHeld = false;
        bool down = touch.primaryTouch.press.isPressed && !_gestureHeld;
        if (!down && !_pressed) return;
        var position = touch.primaryTouch.position.ReadValue();
        if (_mouse == null) _mouse = InputSystem.AddDevice<Mouse>("Mobile pointer");
        var state = new MouseState
        {
            position = position,
            delta = down && _pressed ? position - _previous : Vector2.zero
        };
        // A context tap sends only the secondary button, avoiding an initial drag.
        state = state.WithButton(_context && !OverUi(position) ? MouseButton.Right : MouseButton.Left, down);
        InputState.Change(_mouse, state);
        _mouse.MakeCurrent();
        _previous = position;
        if (!down && _pressed && _context)
        {
            _context = false;
            _contextButton.GetComponentInChildren<Text>().text = "Контекст";
        }
        _pressed = down;
    }

    private bool OverUi(Vector2 position)
    {
        if (EventSystem.current == null) return false;
        _hits.Clear();
        EventSystem.current.RaycastAll(new PointerEventData(EventSystem.current) { position = position }, _hits);
        return _hits.Count > 0;
    }

    private void CreateControls()
    {
        var root = new GameObject("Touch toolbar", typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
        root.transform.SetParent(transform, false);
        _canvas = root.GetComponent<Canvas>();
        _canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        _canvas.sortingOrder = 30000;
        var scaler = root.GetComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ConstantPixelSize;
        _contextButton = AddButton(root.transform, "Контекст", -210);
        _contextButton.onClick.AddListener(() =>
        {
            _context = !_context;
            _contextButton.GetComponentInChildren<Text>().text = _context ? "Коснитесь объекта" : "Контекст";
        });
        AddButton(root.transform, "Отмена", -58).onClick.AddListener(() => _escape = true);
    }

    private static Button AddButton(Transform parent, string label, float x)
    {
        var root = new GameObject(label, typeof(RectTransform), typeof(Image), typeof(Button));
        root.transform.SetParent(parent, false);
        var rect = (RectTransform)root.transform;
        rect.anchorMin = rect.anchorMax = new Vector2(1, 0);
        rect.pivot = new Vector2(1, 0);
        rect.anchoredPosition = new Vector2(x, 64);
        rect.sizeDelta = new Vector2(146, 44);
        root.GetComponent<Image>().color = new Color(.094f, .208f, .169f, .94f);
        var textRoot = new GameObject("Label", typeof(RectTransform), typeof(Text));
        textRoot.transform.SetParent(root.transform, false);
        var textRect = (RectTransform)textRoot.transform;
        textRect.anchorMin = Vector2.zero;
        textRect.anchorMax = Vector2.one;
        textRect.sizeDelta = Vector2.zero;
        var text = textRoot.GetComponent<Text>();
        text.text = label;
        text.font = AtlasUi.Body;
        text.fontSize = 16;
        text.alignment = TextAnchor.MiddleCenter;
        text.color = Color.white;
        text.raycastTarget = false;
        return root.GetComponent<Button>();
    }

    private void OnDisable()
    {
        IsCameraGesture = false;
        _pressed = false;
        _gestureHeld = false;
        if (_mouse != null) InputState.Change(_mouse, new MouseState { position = _previous });
        if (_keyboard != null) InputState.Change(_keyboard, new KeyboardState());
    }

    private void OnApplicationFocus(bool focused)
    {
        if (!focused) OnDisable();
    }

    private void OnDestroy()
    {
        if (_mouse != null && _mouse.added) InputSystem.RemoveDevice(_mouse);
        if (_keyboard != null && _keyboard.added) InputSystem.RemoveDevice(_keyboard);
    }
}
