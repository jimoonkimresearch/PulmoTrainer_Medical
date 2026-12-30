using System;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem.UI;
using UnityEngine.UI;

namespace PulmoTrainer.Clinical
{
    // Screen-space only. The canvas, event system and runtime assets belong to the menu scene.
    internal sealed class ClinicalLayout : IDisposable
    {
        internal static readonly Color Ink = new Color32(13, 37, 56, 255);
        internal static readonly Color Secondary = new Color32(44, 71, 88, 255);
        internal static readonly Color Accent = new Color32(0, 105, 95, 255);
        internal static readonly Color Mist = new Color32(222, 239, 238, 255);
        internal static readonly Color Warning = new Color32(167, 50, 46, 255);
        internal static readonly Color Background = new Color32(241, 247, 247, 255);
        private readonly Canvas canvas;
        private readonly Texture2D texture;
        private readonly Sprite surface;
        private readonly Font font;
        private readonly bool ownsFont;
        private RectTransform page;
        private RectTransform header, footer;
        private float designHeight;
        private float designWidth;

        internal ClinicalLayout(Transform host)
        {
            var root = new GameObject("Clinical canvas", typeof(RectTransform), typeof(Canvas));
            // ScreenSpaceOverlay must stay at the top level of the menu scene.
            canvas = root.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.pixelPerfect = true;
            root.AddComponent<GraphicRaycaster>();
            if (EventSystem.current == null)
            {
                var input = new GameObject("Menu input", typeof(EventSystem), typeof(InputSystemUIInputModule));
                input.transform.SetParent(host, false);
            }

            font = Font.CreateDynamicFontFromOSFont(new[] {
#if UNITY_EDITOR_WIN
                "Malgun Gothic", "Noto Sans KR", "Arial"
#else
                "Noto Sans CJK KR", "Noto Sans KR", "NotoSansCJKkr-Regular", "Apple SD Gothic Neo",
                "AppleSDGothicNeo-Regular", "Malgun Gothic", "SamsungOneKorean", "Droid Sans Fallback", "Arial"
#endif
            }, 32);
            ownsFont = font != null;
            if (!ownsFont) font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");

            // One shared nine-slice surface for every field and button.
            const int size = 44;
            texture = new Texture2D(size, size, TextureFormat.RGBA32, false);
            texture.wrapMode = TextureWrapMode.Clamp;
            for (int y = 0; y < size; ++y)
            for (int x = 0; x < size; ++x)
            {
                float dx = Mathf.Max(0f, Mathf.Abs(x - 21.5f) - 2f);
                float dy = Mathf.Max(0f, Mathf.Abs(y - 21.5f) - 2f);
                float alpha = Mathf.Clamp01(20f - Mathf.Sqrt(dx * dx + dy * dy));
                texture.SetPixel(x, y, new Color(1f, 1f, 1f, alpha));
            }
            texture.Apply(false, true);
            surface = Sprite.Create(texture, new Rect(0, 0, size, size), new Vector2(.5f, .5f),
                100f, 0, SpriteMeshType.FullRect, new Vector4(21, 21, 21, 21));

            var bg = Rect(root.transform, "Background", 0, 0, 0);
            bg.anchorMin = Vector2.zero;
            bg.anchorMax = Vector2.one;
            bg.sizeDelta = Vector2.zero;
            bg.gameObject.AddComponent<Image>().color = Background;
        }

        internal RectTransform NewPage(string name, bool landscape = false)
        {
            if (page != null)
            {
                page.gameObject.SetActive(false);
                UnityEngine.Object.Destroy(page.gameObject);
            }
            header = footer = null;
            designWidth = landscape ? 1210 : 720;
            designHeight = landscape ? 650 : 1200;
            page = Rect(canvas.transform, name, 0, designWidth, designHeight);
            page.anchorMin = page.anchorMax = page.pivot = new Vector2(.5f, .5f);
            FitScreen();
            return page;
        }

        internal void PinToSafeArea(RectTransform top, RectTransform bottom)
        {
            header = top;
            footer = bottom;
        }

        // Called while the menu is active, including during device rotation.
        internal void FitScreen()
        {
            if (page == null) return;
            Rect safe = Screen.safeArea;
            if (safe.width <= 0 || safe.height <= 0) return;
            float scale = Mathf.Min(safe.width / designWidth, safe.height / designHeight);
            if (canvas.scaleFactor != scale) canvas.scaleFactor = scale;
            var center = (safe.center - new Vector2(Screen.width, Screen.height) * .5f) / scale;
            float extra = (safe.height / scale - designHeight) * .5f;
            if (header != null) header.anchoredPosition = new Vector2(0, extra - 48f);
            if (footer != null) footer.anchoredPosition = new Vector2(0, -designHeight - extra + 130f);

            // Some Android keyboards return an empty area while opening. Keep
            // the selected field above the keyboard without resizing the form.
            if (TouchScreenKeyboard.visible && EventSystem.current != null)
            {
                GameObject selected = EventSystem.current.currentSelectedGameObject;
                if (selected != null && selected.transform.IsChildOf(page))
                {
                    RectTransform field = selected.transform as RectTransform;
                    if (field != null && selected.GetComponent<InputField>() != null)
                    {
                        float keyboard = TouchScreenKeyboard.area.yMax;
                        if (keyboard < 1f) keyboard = Screen.height * .48f;
                        float bottom = safe.center.y + (designHeight * .5f + field.anchoredPosition.y
                            - field.sizeDelta.y - 20f) * scale;
                        center.y += Mathf.Max(0, keyboard - bottom) / scale;
                    }
                }
            }
            page.anchoredPosition = center;
        }

        internal static RectTransform Rect(Transform parent, string name, float top, float width,
            float height, float x = 0)
        {
            var box = new GameObject(name, typeof(RectTransform)).GetComponent<RectTransform>();
            box.SetParent(parent, false);
            box.anchorMin = box.anchorMax = box.pivot = new Vector2(.5f, 1);
            box.sizeDelta = new Vector2(width, height);
            box.anchoredPosition = new Vector2(x, -top);
            return box;
        }

        internal Image Panel(Transform parent, string name, float top, float width, float height,
            Color color, float x = 0, bool rounded = true)
        {
            Image image = Rect(parent, name, top, width, height, x).gameObject.AddComponent<Image>();
            if (rounded)
            {
                image.sprite = surface;
                image.type = Image.Type.Sliced;
            }
            image.color = color;
            image.raycastTarget = false;
            return image;
        }

        internal Text Label(Transform parent, string text, float top, float width, float height, int size,
            Color color, bool bold = false, TextAnchor align = TextAnchor.MiddleCenter, float x = 0)
        {
            var label = Rect(parent, "Label", top, width, height, x).gameObject.AddComponent<Text>();
            label.font = font;
            label.fontSize = size;
            label.fontStyle = bold ? FontStyle.Bold : FontStyle.Normal;
            label.color = color;
            label.supportRichText = false;
            label.alignment = align;
            label.raycastTarget = false;
            label.text = text;
            return label;
        }

        internal void Button(Transform parent, string title, float top, float width, float height,
            Action clicked, bool primary = true, int size = 32, float x = 0)
        {
            var face = Panel(parent, "Button", top, width, height, primary ? Accent : Mist, x);
            face.raycastTarget = true;
            var button = face.gameObject.AddComponent<Button>();
            button.targetGraphic = face;
            button.onClick.AddListener(() => clicked());
            var text = Label(face.transform, title, 0, width - 24, height, size,
                primary ? Color.white : Accent, true);
            if (title.Length > 18) FitLongValue(text);
        }

        internal static void FitLongValue(Text text)
        {
            text.resizeTextMinSize = 18;
            text.resizeTextMaxSize = text.fontSize;
            text.resizeTextForBestFit = true;
        }

        private Image FieldBox(Transform parent, string title, float top)
        {
            Label(parent, title, top, 608, 44, 29, Ink, true, TextAnchor.MiddleLeft);
            Image box = Panel(parent, "Input", top + 46, 620, 86, Color.white);
            box.raycastTarget = true;
            return box;
        }

        internal Text Choice(Transform parent, string title, string value, float top, Action open)
        {
            Image box = FieldBox(parent, title, top);
            var button = box.gameObject.AddComponent<Button>();
            button.targetGraphic = box;
            button.onClick.AddListener(() => open());
            Label(box.transform, "▼", 0, 566, 86, 25, Accent, false, TextAnchor.MiddleRight);
            var caption = Label(box.transform, value, 0, 510, 86, 32, Ink, false, TextAnchor.MiddleLeft, -28);
            FitLongValue(caption);
            return caption;
        }

        internal InputField Field(Transform parent, string title, string hint, string value,
            float top, int length, bool code = false)
        {
            Image box = FieldBox(parent, title, top);
            var field = box.gameObject.AddComponent<InputField>();
            field.targetGraphic = box;
            var input = Label(box.transform, "", 4, 566, 78, 32, Ink, false, TextAnchor.MiddleLeft);
            input.horizontalOverflow = HorizontalWrapMode.Overflow;
            field.textComponent = input;
            field.placeholder = Label(box.transform, hint, 4, 566, 78, 29, Secondary, false, TextAnchor.MiddleLeft);
            field.lineType = InputField.LineType.SingleLine;
            field.keyboardType = code ? TouchScreenKeyboardType.ASCIICapable : TouchScreenKeyboardType.Default;
            field.characterLimit = length;
            field.text = value ?? "";
            return field;
        }

        public void Dispose()
        {
            if (ownsFont) UnityEngine.Object.Destroy(font);
            UnityEngine.Object.Destroy(surface);
            UnityEngine.Object.Destroy(texture);
        }
    }
}
