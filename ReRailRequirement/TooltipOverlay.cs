using System.Reflection;
using UnityEngine;
using UnityModManagerNet;

namespace ReRailRequirement
{
    /// <summary>
    /// Tooltip ÜBER dem Mod Manager (Vorlage: CareerRework TooltipOverlay.cs).
    /// IMGUI zeichnet in Aufrufreihenfolge: alles, was UMM NACH den Mod-Settings zeichnet, läge über einem Tooltip aus Draw.
    /// Darum zeichnet ein eigenes Fenster den Tooltip – es wird jeden Frame nach vorn geholt und liegt über dem UMM-Fenster.
    ///
    /// Regeln: deckender Hintergrund, 2 px gelbe Linie oben, Breite ≈ 45 % des Settings-Bereichs (320–560 px),
    /// ragt nie aus dem Fenster heraus, liegt nie unter dem Mauszeiger.
    /// </summary>
    internal sealed class TooltipOverlay : MonoBehaviour
    {
        private const int WindowId = 0x52525254;        // "RRRT"

        private static TooltipOverlay _instance;

        // von Settings.DrawTooltip beim Repaint gesetzt (Bildschirmkoordinaten, UMM-Skalierung in der Matrix)
        private static string _text = "";
        private static Vector2 _mouse;
        private static Rect _area;
        private static Matrix4x4 _matrix = Matrix4x4.identity;
        private static GUISkin _skin;
        private static int _frame = -10;

        private static GUIStyle _style;
        private Rect _rect;
        private GUIContent _content = GUIContent.none;
        private string _contentText;

        // ------------------------------------------------------------------ aus Settings.Draw

        private static Rect _areaScreen;

        /// <summary>Erster Aufruf in Draw: Breite/Lage des Settings-Bereichs merken.</summary>
        public static void CaptureArea()
        {
            Rect r = GUILayoutUtility.GetRect(0f, 0f, GUILayout.ExpandWidth(true));
            if (Event.current.type != EventType.Repaint)
                return;
            Vector2 tl = GUIUtility.GUIToScreenPoint(new Vector2(r.x, r.y));
            _areaScreen = new Rect(tl.x, tl.y, r.width, 0f);
        }

        /// <summary>Letzter Aufruf in Draw: Tooltip ans Overlay geben und GUI.tooltip leeren (sonst zeigt UMM ihn zusätzlich).</summary>
        public static void DrawTooltip()
        {
            if (Event.current.type != EventType.Repaint)
                return;
            string tip = GUI.tooltip;
            GUI.tooltip = string.Empty;
            if (string.IsNullOrEmpty(tip))
                return;

            Vector2 mouse = GUIUtility.GUIToScreenPoint(Event.current.mousePosition);
            Rect win = UmmWindow();
            float xMin = Mathf.Max(_areaScreen.xMin, win.xMin), xMax = Mathf.Min(_areaScreen.xMax, win.xMax);
            if (_areaScreen.width <= 10f || xMax - xMin < 200f) { xMin = win.xMin; xMax = win.xMax; }
            Show(tip, mouse, new Rect(xMin, win.yMin, xMax - xMin, win.height), GUI.matrix, GUI.skin);
        }

        // Reflection nur EINMAL auflösen (Fensterrechteck und Instanz des Mod Managers)
        private static bool _searched;
        private static FieldInfo _rectField;
        private static PropertyInfo _instanceProp;

        /// <summary>Fensterrechteck des Mod Managers (gleicher Koordinatenraum), sonst ganzer Bildschirm.</summary>
        private static Rect UmmWindow()
        {
            if (!_searched)
            {
                _searched = true;
                const BindingFlags f = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
                var t = typeof(UnityModManager.UI);
                _rectField = t.GetField("mWindowRect", f) ?? t.GetField("windowRect", f);
                _instanceProp = t.GetProperty("Instance", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            }
            try
            {
                object ui = _instanceProp?.GetValue(null, null);
                if (_rectField != null && ui != null && _rectField.GetValue(ui) is Rect w && w.width > 10f && w.height > 10f)
                    return w;
            }
            catch { }
            float sy = Mathf.Abs(GUI.matrix.m11) > 0.0001f ? GUI.matrix.m11 : 1f;
            float sx = Mathf.Abs(GUI.matrix.m00) > 0.0001f ? GUI.matrix.m00 : 1f;
            return new Rect(0f, 0f, Screen.width / sx, Screen.height / sy);
        }

        private static void Show(string tip, Vector2 mouseScreen, Rect areaScreen, Matrix4x4 guiMatrix, GUISkin guiSkin)
        {
            _text = tip;
            _mouse = mouseScreen;
            _area = areaScreen;
            _matrix = guiMatrix;
            _skin = guiSkin;
            _frame = Time.frameCount;

            if (_instance == null)
            {
                var go = new GameObject("ReRailRequirement.Tooltip") { hideFlags = HideFlags.HideAndDontSave };
                DontDestroyOnLoad(go);
                _instance = go.AddComponent<TooltipOverlay>();
            }
        }

        public static void DestroyInstance()
        {
            if (_instance != null) Destroy(_instance.gameObject);
            _instance = null;
        }

        // ------------------------------------------------------------------ Zeichnen

        private void OnGUI()
        {
            // nur solange Draw den Tooltip in diesem/letzten Frame gemeldet hat
            if (string.IsNullOrEmpty(_text) || Time.frameCount - _frame > 1)
                return;

            Matrix4x4 oldMatrix = GUI.matrix;
            GUISkin oldSkin = GUI.skin;
            GUI.matrix = _matrix;
            if (_skin != null)
                GUI.skin = _skin;

            if (_style == null)
            {
                _style = new GUIStyle(GUI.skin.label)
                {
                    wordWrap = true,
                    richText = true,
                    alignment = TextAnchor.UpperLeft,
                    padding = new RectOffset(10, 10, 8, 8),
                };
                _style.normal.textColor = new Color(0.95f, 0.95f, 0.95f);
            }

            const float margin = 6f, gap = 16f;
            float maxWidth = Mathf.Max(200f, _area.width - 2f * margin);
            float width = Mathf.Min(maxWidth, Mathf.Clamp(_area.width * 0.45f, 320f, 560f));
            if (!ReferenceEquals(_contentText, _text))
            {
                _contentText = _text;
                _content = new GUIContent(_text);
            }
            float height = _style.CalcHeight(_content, width);

            // waagerecht: links der Maus, sonst rechts, sonst so weit wie möglich – immer im Bereich
            float left = _area.xMin + margin, right = _area.xMax - margin;
            float x;
            if (_mouse.x - gap - width >= left) x = _mouse.x - gap - width;
            else if (_mouse.x + gap + width <= right) x = _mouse.x + gap;
            else x = Mathf.Clamp(_mouse.x - width / 2f, left, Mathf.Max(left, right - width));

            // senkrecht: unter der Maus, sonst darüber – immer im sichtbaren Bereich
            float scaleY = Mathf.Abs(_matrix.m11) > 0.0001f ? _matrix.m11 : 1f;
            float top = Mathf.Max(0f, _area.yMin), bottom = Mathf.Min(Screen.height / scaleY, _area.yMax);
            if (bottom - top < height + 2f * margin) { top = 0f; bottom = Screen.height / scaleY; }
            float y = _mouse.y + gap;
            if (y + height > bottom - margin) y = _mouse.y - gap - height;
            y = Mathf.Clamp(y, top + margin, Mathf.Max(top + margin, bottom - margin - height));

            _rect = new Rect(x, y, width, height);
            GUI.Window(WindowId, _rect, DrawWindow, GUIContent.none, GUIStyle.none);
            GUI.BringWindowToFront(WindowId);

            GUI.matrix = oldMatrix;
            GUI.skin = oldSkin;
        }

        private void DrawWindow(int id)
        {
            var r = new Rect(0f, 0f, _rect.width, _rect.height);
            if (Event.current.type == EventType.Repaint)
            {
                Color old = GUI.color;
                GUI.color = new Color(0.05f, 0.05f, 0.05f, 1f);     // deckend – nichts scheint durch
                GUI.DrawTexture(r, Texture2D.whiteTexture);
                GUI.color = new Color(1f, 0.8f, 0.3f, 1f);
                GUI.DrawTexture(new Rect(0f, 0f, r.width, 2f), Texture2D.whiteTexture);
                GUI.color = old;
            }
            if (_style != null)
                GUI.Label(r, _content, _style);
        }

        private void OnDestroy()
        {
            if (_instance == this)
                _instance = null;
        }
    }
}
