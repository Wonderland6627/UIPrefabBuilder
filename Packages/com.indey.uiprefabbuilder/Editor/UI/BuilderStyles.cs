using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace Indey.UIPrefabBuilder.UI
{
    /// <summary>
    /// Shared IMGUI theme for UIPrefabBuilder editor panels.
    /// </summary>
    public static class BuilderStyles
    {
        public const float SectionGap = 4f;
        public const float SubGap = 4f;
        public const float AddIconWidth = 20f;
        public const float RemoveIconWidth = 20f;
        public const float AddLabeledWidth = 100f;

        public static readonly Color Success = new Color(0.4f, 0.9f, 0.4f);
        public static readonly Color Warning = new Color(1f, 0.85f, 0.2f);
        public static readonly Color Error = new Color(1f, 0.35f, 0.35f);
        public static readonly Color Accent = new Color(0.3f, 0.6f, 1f);
        public static readonly Color Dirty = new Color(1f, 0.8f, 0.3f);
        public static readonly Color InfoBlue = new Color(0.5f, 0.8f, 1f);
        public static readonly Color Splitter = new Color(0.15f, 0.15f, 0.15f, 1f);
        public static readonly Color SplitterActive = new Color(0.3f, 0.6f, 1f, 0.8f);

        public static readonly Color LogTimestamp = new Color(0.5f, 0.5f, 0.5f);
        public static readonly Color LogInfo = new Color(0.78f, 0.78f, 0.78f);
        public static readonly Color ToolCallText = new Color(0.6f, 0.8f, 0.9f);
        public static readonly Color ToolCallDetail = new Color(0.68f, 0.78f, 0.82f);

        public static readonly Color BubbleUser = new Color(0.15f, 0.38f, 0.75f, 0.35f);
        public static readonly Color BubbleAI = new Color(0.22f, 0.22f, 0.28f, 0.35f);
        public static readonly Color BubbleThink = new Color(0.5f, 0.4f, 0.7f, 0.2f);
        public static readonly Color BubbleCode = new Color(0.07f, 0.12f, 0.09f, 0.88f);
        public static readonly Color CodeAccent = new Color(0.45f, 0.82f, 0.58f, 1f);
        public static readonly Color CodeTitle = new Color(0.78f, 0.93f, 0.82f);
        public static readonly Color CodeNote = new Color(0.62f, 0.74f, 0.66f);
        public static readonly Color BubbleResult = new Color(0.1f, 0.5f, 0.2f, 0.25f);
        public static readonly Color BubbleError = new Color(0.55f, 0.15f, 0.15f, 0.35f);
        public static readonly Color BubbleToolCall = new Color(0.12f, 0.3f, 0.45f, 0.25f);
        public static readonly Color BubbleDirective = new Color(0.34f, 0.25f, 0.08f, 0.55f);
        public static readonly Color DirectiveAccent = new Color(0.95f, 0.72f, 0.28f, 1f);
        public static readonly Color DirectiveTitle = new Color(0.98f, 0.82f, 0.42f);
        public static readonly Color DirectiveBody = new Color(0.90f, 0.84f, 0.70f);

        public static readonly Color StateIdle = Color.gray;
        public static readonly Color StateThinking = Accent;
        public static readonly Color StateTool = new Color(1f, 0.7f, 0.2f);
        public static readonly Color StateConfirm = new Color(0.2f, 0.9f, 0.4f);
        public static readonly Color StateDone = new Color(0.2f, 0.8f, 0.2f);
        public static readonly Color StateError = Color.red;
        public static readonly Color StateContext = new Color(0.4f, 0.7f, 1f);
        public static readonly Color StateExtract = new Color(0.5f, 0.5f, 1f);
        public static readonly Color StateCompile = new Color(1f, 0.8f, 0.2f);
        public static readonly Color StateExecute = new Color(1f, 0.6f, 0.2f);

        private static bool _stylesInit;
        private static GUIStyle _panelTitle;
        private static GUIStyle _sectionLabel;
        private static GUIStyle _wrappedTextArea;
        private static GUIStyle _errorLabel;
        private static GUIStyle _logTimestamp;
        private static GUIStyle _logInfo;
        private static GUIStyle _logWarn;
        private static GUIStyle _logError;

        public static GUIStyle PanelTitle
        {
            get
            {
                EnsureStyles();
                return _panelTitle;
            }
        }

        public static GUIStyle SectionLabel
        {
            get
            {
                EnsureStyles();
                return _sectionLabel;
            }
        }

        public static GUIStyle WrappedTextArea
        {
            get
            {
                EnsureStyles();
                return _wrappedTextArea;
            }
        }

        public static GUIStyle ErrorLabel
        {
            get
            {
                EnsureStyles();
                return _errorLabel;
            }
        }

        public static GUIStyle LogTimestampStyle
        {
            get
            {
                EnsureStyles();
                return _logTimestamp;
            }
        }

        public static GUIStyle LogInfoStyle
        {
            get
            {
                EnsureStyles();
                return _logInfo;
            }
        }

        public static GUIStyle LogWarnStyle
        {
            get
            {
                EnsureStyles();
                return _logWarn;
            }
        }

        public static GUIStyle LogErrorStyle
        {
            get
            {
                EnsureStyles();
                return _logError;
            }
        }

        public static void EnsureStyles()
        {
            if (_stylesInit) return;
            _stylesInit = true;

            _panelTitle = new GUIStyle(EditorStyles.miniBoldLabel)
            {
                alignment = TextAnchor.MiddleLeft
            };
            _sectionLabel = new GUIStyle(EditorStyles.miniBoldLabel);
            _wrappedTextArea = new GUIStyle(EditorStyles.textArea) { wordWrap = true };
            _errorLabel = new GUIStyle(EditorStyles.miniLabel)
            {
                wordWrap = true,
                normal = { textColor = Error }
            };
            _logTimestamp = new GUIStyle(EditorStyles.miniLabel)
            {
                normal = { textColor = LogTimestamp },
                alignment = TextAnchor.MiddleLeft
            };
            _logInfo = new GUIStyle(EditorStyles.miniLabel)
            {
                wordWrap = true,
                richText = false,
                normal = { textColor = LogInfo }
            };
            _logWarn = new GUIStyle(_logInfo)
            {
                normal = { textColor = Warning }
            };
            _logError = new GUIStyle(_logInfo)
            {
                normal = { textColor = Error }
            };
        }

        /// <summary>
        /// Draws a panel toolbar with a left title and right-side action buttons.
        /// </summary>
        public static void DrawPanelToolbar(string title, Action drawButtons, float titleWidth = 0f)
        {
            EditorGUILayout.BeginHorizontal(EditorStyles.toolbar);
            if (titleWidth > 0f)
                GUILayout.Label(title, PanelTitle, GUILayout.Width(titleWidth));
            else
                GUILayout.Label(title, PanelTitle);

            drawButtons?.Invoke();
            EditorGUILayout.EndHorizontal();
        }

        /// <summary>
        /// Draws a foldout header section. Returns true when expanded.
        /// </summary>
        public static bool BeginSectionFoldout(ref bool fold, string title)
        {
            fold = EditorGUILayout.Foldout(fold, title, true, EditorStyles.foldoutHeader);
            return fold;
        }

        /// <summary>
        /// Draws a foldout header with an optional trailing action (e.g. "+" button).
        /// Returns true when expanded.
        /// </summary>
        public static bool BeginSectionFoldout(ref bool fold, string title, Action drawTrailing)
        {
            EditorGUILayout.BeginHorizontal();
            fold = EditorGUILayout.Foldout(fold, title, true, EditorStyles.foldoutHeader);
            GUILayout.FlexibleSpace();
            drawTrailing?.Invoke();
            EditorGUILayout.EndHorizontal();
            return fold;
        }

        public static void ColoredLabel(string text, Color color, GUIStyle style = null, params GUILayoutOption[] options)
        {
            var prev = GUI.contentColor;
            GUI.contentColor = color;
            GUILayout.Label(text, style ?? EditorStyles.label, options);
            GUI.contentColor = prev;
        }

        public static void StatusIcon(bool ok, bool warning = false)
        {
            if (ok)
                ColoredLabel("\u2713", Success, EditorStyles.label, GUILayout.Width(16));
            else if (warning)
                ColoredLabel("\u2717", Warning, EditorStyles.label, GUILayout.Width(16));
            else
                ColoredLabel("\u2717", Error, EditorStyles.label, GUILayout.Width(16));
        }

        public static GUIStyle CreateBubbleStyle(Color bg)
        {
            var tex = new Texture2D(1, 1);
            tex.SetPixel(0, 0, bg);
            tex.Apply();
            tex.hideFlags = HideFlags.HideAndDontSave;
            return new GUIStyle(EditorStyles.helpBox)
            {
                normal = { background = tex },
                padding = new RectOffset(8, 8, 6, 6),
                margin = new RectOffset(4, 4, 2, 2),
                wordWrap = true
            };
        }

        public static GUIStyle CreateInputStyle()
        {
            return new GUIStyle(EditorStyles.textArea) { wordWrap = true, fontSize = 13 };
        }

        private static readonly Dictionary<string, Texture2D> IconCache = new Dictionary<string, Texture2D>(StringComparer.Ordinal);
        private static readonly Dictionary<string, GUIContent> IconContentCache = new Dictionary<string, GUIContent>(StringComparer.Ordinal);
        private static GUIStyle _iconLabelStyle;
        private static GUIStyle _iconMiniButtonStyle;
        private static GUIStyle _iconToolbarButtonStyle;
        private static readonly Dictionary<string, Texture2D> IconThumbCache = new Dictionary<string, Texture2D>(StringComparer.Ordinal);

        public static GUIStyle IconLabelStyle => _iconLabelStyle ??= new GUIStyle(GUIStyle.none)
        {
            alignment = TextAnchor.MiddleCenter,
            padding = new RectOffset(1, 1, 1, 1),
            margin = new RectOffset(2, 2, 2, 0),
        };

        public static GUIStyle IconMiniButtonStyle => _iconMiniButtonStyle ??= new GUIStyle(EditorStyles.miniButton)
        {
            alignment = TextAnchor.MiddleCenter,
            padding = new RectOffset(2, 2, 1, 1),
        };

        public static GUIStyle IconToolbarButtonStyle => _iconToolbarButtonStyle ??= new GUIStyle(EditorStyles.toolbarButton)
        {
            alignment = TextAnchor.MiddleCenter,
            padding = new RectOffset(4, 4, 1, 1),
        };

        public static Texture2D LoadIcon(string iconName)
        {
            if (string.IsNullOrEmpty(iconName)) return null;
            if (IconCache.TryGetValue(iconName, out var cached) && cached != null) return cached;
            var icon = Resources.Load<Texture2D>("Icons/" + iconName);
            IconCache[iconName] = icon;
            return icon;
        }

        /// <summary>小尺寸缩略图：64px 原图直接放进 GUIContent 会按原始尺寸撑宽按钮。</summary>
        public static Texture2D LoadIconThumb(string iconName, int targetSize = 16)
        {
            if (string.IsNullOrEmpty(iconName)) return null;
            var original = LoadIcon(iconName);
            if (original == null) return null;
            int px = Mathf.Max(1, Mathf.RoundToInt(targetSize * EditorGUIUtility.pixelsPerPoint));
            if (original.width <= px && original.height <= px) return original;
            var key = iconName + "@" + px;
            if (IconThumbCache.TryGetValue(key, out var cached) && cached != null) return cached;

            var rt = RenderTexture.GetTemporary(px, px, 0, RenderTextureFormat.ARGB32);
            rt.filterMode = FilterMode.Bilinear;
            Graphics.Blit(original, rt);
            var prevActive = RenderTexture.active;
            RenderTexture.active = rt;
            var thumb = new Texture2D(px, px, TextureFormat.RGBA32, false)
            {
                hideFlags = HideFlags.HideAndDontSave,
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
            };
            thumb.ReadPixels(new Rect(0, 0, px, px), 0, 0);
            thumb.Apply();
            RenderTexture.active = prevActive;
            RenderTexture.ReleaseTemporary(rt);
            IconThumbCache[key] = thumb;
            return thumb;
        }

        public static GUIContent IconContent(string iconName, string tooltip = null, string fallbackText = null)
        {
            var key = (iconName ?? "") + "\u001f" + (tooltip ?? "") + "\u001f" + (fallbackText ?? "");
            if (IconContentCache.TryGetValue(key, out var cached) && (cached.image != null || LoadIcon(iconName) == null))
                return cached;

            var icon = LoadIcon(iconName);
            var content = icon != null
                ? new GUIContent(icon, tooltip ?? "")
                : new GUIContent(fallbackText ?? iconName ?? "", tooltip ?? "");
            IconContentCache[key] = content;
            return content;
        }

        public static GUIContent IconTextContent(string iconName, string text, string tooltip = null)
        {
            var label = text ?? "";
            var key = "IT\u001f" + (iconName ?? "") + "\u001f" + label + "\u001f" + (tooltip ?? "");
            if (IconContentCache.TryGetValue(key, out var cached) && (cached.image != null || LoadIconThumb(iconName) == null))
                return cached;

            var icon = LoadIconThumb(iconName);
            var content = icon != null
                ? new GUIContent(string.IsNullOrEmpty(label) ? "" : " " + label, icon, tooltip ?? "")
                : new GUIContent(label, tooltip ?? "");
            IconContentCache[key] = content;
            return content;
        }

        public static bool IconTextButton(string iconName, string text, string tooltip = null,
            float width = 0f, float height = 18f, GUIStyle style = null)
        {
            var content = IconTextContent(iconName, text, tooltip);
            var buttonStyle = style ?? IconMiniButtonStyle;
            if (width > 0f)
                return GUILayout.Button(content, buttonStyle, GUILayout.Width(width), GUILayout.Height(height));
            return GUILayout.Button(content, buttonStyle, GUILayout.Height(height));
        }

        public static bool IconButton(string iconName, string tooltip = null, string fallbackText = null,
            float width = 24f, float height = 18f, float fallbackWidth = 52f, GUIStyle style = null)
        {
            var content = IconContent(iconName, tooltip, fallbackText);
            if (content.image != null)
            {
                var iconStyle = style ?? IconMiniButtonStyle;
                return GUILayout.Button(content, iconStyle, GUILayout.Width(width), GUILayout.Height(height));
            }
            var fallbackStyle = style ?? EditorStyles.miniButton;
            return GUILayout.Button(content, fallbackStyle, GUILayout.Width(fallbackWidth), GUILayout.Height(height));
        }
    }
}
