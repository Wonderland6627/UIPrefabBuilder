using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text.RegularExpressions;
using Indey.UIPrefabBuilder.Config;
using Indey.UIPrefabBuilder.Core;
using UnityEditor;
using UnityEngine;
using UnityEngine.Sprites;

namespace Indey.UIPrefabBuilder.UI
{
    // Draw directly in IMGUI. No Canvas, scene objects, Undo entries or asset writes.
    internal static class PlanPreview
    {
        private static readonly Regex ColorToken = new Regex(
            @"(?<!<color=)#(?:[a-f\d]{8}|[a-f\d]{6}|[a-f\d]{4}|[a-f\d]{3})(?![a-f\d])|\brgba?\([\d.,\s]+\)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        internal static string WithSwatches(string richText)
        {
            return ColorToken.Replace(richText, match => TryColor(match.Value, out var color)
                ? match.Value + " <color=#" + ColorUtility.ToHtmlStringRGBA(color) + ">■</color>"
                : match.Value);
        }

        internal static bool TryColor(string value, out Color color)
        {
            color = Color.white;
            if (string.IsNullOrWhiteSpace(value)) return false;
            value = value.Trim();
            if (!value.StartsWith("rgb", StringComparison.OrdinalIgnoreCase))
                return ColorUtility.TryParseHtmlString(value, out color);
            var open = value.IndexOf('(');
            if (open < 0 || !value.EndsWith(")", StringComparison.Ordinal)) return false;
            var parts = value.Substring(open + 1, value.Length - open - 2).Split(',');
            if (parts.Length != 3 && parts.Length != 4) return false;
            for (int i = 0; i < parts.Length; i++)
            {
                if (!float.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out var v)) return false;
                color[i] = Mathf.Clamp01(i == 3 && v <= 1 ? v : v / 255f);
            }
            return true;
        }

        internal static Vector2 Resolution(UIExecutionPlan plan)
        {
            if (plan.canvasWidth > 0 && plan.canvasHeight > 0)
                return new Vector2(plan.canvasWidth, plan.canvasHeight);
            // Older files have no snapshot. Prefer an explicit full-screen root.
            var root = plan.hierarchyNodes.Find(n => n != null && n.width > 0 && n.height > 0 &&
                (string.IsNullOrEmpty(n.parent) || n.parent == "Canvas") &&
                (n.controlType == "Canvas" || string.Equals(n.anchor, "stretch", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(n.anchor, "StretchAll", StringComparison.OrdinalIgnoreCase)));
            if (root != null) return new Vector2(root.width, root.height);
            var basic = ProjectConfig.Current.basicInfo;
            return new Vector2(Math.Max(1, basic.designWidth), Math.Max(1, basic.designHeight));
        }

        internal static void Draw(UIExecutionPlan plan, Func<string, Sprite> load, ISet<PlanHierarchyNode> hiddenNodes,
            ISet<PlanHierarchyNode> highlightedNodes = null, float highlightStrength = 0f,
            Action<PlanHierarchyNode> onNodeClicked = null)
        {
            var size = Resolution(plan);
            GUILayout.Space(10);
            GUILayout.Label($"Preview   ·   {size.x:0} × {size.y:0}", EditorStyles.boldLabel);
            GUILayout.Label("Approximate layout · Click to locate node or sprite card.", EditorStyles.wordWrappedMiniLabel);
            var area = GUILayoutUtility.GetRect(1, 1, GUILayout.ExpandWidth(true), GUILayout.ExpandHeight(true));
            if (area.width <= 12 || area.height <= 12) return;
            float scale = Mathf.Min((area.width - 12) / size.x, (area.height - 12) / size.y);
            float ppp = Mathf.Max(1f, EditorGUIUtility.pixelsPerPoint);
            var origin = area.center - size * (scale * .5f);
            origin.x = Mathf.Round(origin.x * ppp) / ppp;
            origin.y = Mathf.Round(origin.y * ppp) / ppp;
            var screen = new Rect(origin, size * scale);

            var ev = Event.current;
            if (ev.type == EventType.MouseDown && ev.button == 0 && onNodeClicked != null && screen.Contains(ev.mousePosition))
            {
                var canvasPos = (ev.mousePosition - screen.position) / scale;
                var hit = HitTest(plan, size, hiddenNodes, canvasPos);
                if (hit != null)
                {
                    onNodeClicked(hit);
                    ev.Use();
                }
                return;
            }
            if (ev.type != EventType.Repaint) return;

            EditorGUI.DrawRect(area, new Color(.12f, .12f, .12f));
            EditorGUI.DrawRect(screen, new Color(.4f, .42f, .45f));
            GUI.BeginGroup(screen);
            try
            {
                var label = new GUIStyle(EditorStyles.label)
                {
                    alignment = TextAnchor.MiddleCenter, wordWrap = true, clipping = TextClipping.Clip,
                    padding = new RectOffset(), richText = false
                };
                var items = Layout(plan, size, hiddenNodes);
                foreach (var item in items)
                {
                    var rect = new Rect(item.rect.position * scale, item.rect.size * scale);
                    if (rect.width <= 0 || rect.height <= 0) continue;
                    DrawNode(plan, item.node, rect, scale, label, load);
                }
                if (highlightedNodes != null && highlightedNodes.Count > 0 && highlightStrength > 0f)
                    DrawHighlights(plan, size, screen.size, scale, items, highlightedNodes, highlightStrength);
            }
            finally { GUI.EndGroup(); }
        }

        private static PlanHierarchyNode HitTest(UIExecutionPlan plan, Vector2 canvasSize, ISet<PlanHierarchyNode> hiddenNodes, Vector2 canvasPos)
        {
            var items = Layout(plan, canvasSize, hiddenNodes);
            PlanHierarchyNode fallback = null;
            for (int i = items.Count - 1; i >= 0; i--)
            {
                var (node, rect) = items[i];
                if (rect.width <= 0f || rect.height <= 0f || !rect.Contains(canvasPos)) continue;
                if (IsVisualNode(plan, node)) return node;
                if (fallback == null) fallback = node;
            }
            return fallback;
        }

        private static bool IsVisualNode(UIExecutionPlan plan, PlanHierarchyNode node)
        {
            if (node == null) return false;
            if (!string.IsNullOrEmpty(node.text) || plan.BindingFor(node) != null) return true;
            var type = (node.controlType ?? "").ToLowerInvariant();
            return type.Contains("image") || type.Contains("button") || type == "panel"
                || type.Contains("text") || type.Contains("tmp") || type.Contains("prefab");
        }

        private static void DrawHighlights(UIExecutionPlan plan, Vector2 canvasSize, Vector2 screenSize, float scale,
            List<(PlanHierarchyNode node, Rect rect)> visibleItems, ISet<PlanHierarchyNode> highlightedNodes, float strength)
        {
            var drawn = new HashSet<PlanHierarchyNode>();
            foreach (var item in visibleItems)
            {
                if (!highlightedNodes.Contains(item.node)) continue;
                var rect = new Rect(item.rect.position * scale, item.rect.size * scale);
                DrawHighlightBox(rect, screenSize, item.node.name, false, strength);
                drawn.Add(item.node);
            }
            if (drawn.Count >= highlightedNodes.Count) return;

            // Also reveal hidden nodes if the user explicitly locates one.
            foreach (var item in Layout(plan, canvasSize, null))
            {
                if (!highlightedNodes.Contains(item.node) || drawn.Contains(item.node)) continue;
                var rect = new Rect(item.rect.position * scale, item.rect.size * scale);
                DrawHighlightBox(rect, screenSize, item.node.name, true, strength);
            }
        }

        private static void DrawHighlightBox(Rect rect, Vector2 screenSize, string nodeName, bool hidden, float strength)
        {
            float alpha = Mathf.Clamp01(strength);
            var fill = new Color(1f, 0.78f, 0.16f, 0.28f * alpha);
            var border = new Color(1f, 0.80f, 0.18f, 0.98f * alpha);
            var outline = new Color(0.08f, 0.08f, 0.08f, 0.85f * alpha);

            if (rect.width > 0f && rect.height > 0f)
                EditorGUI.DrawRect(rect, fill);

            var box = new Rect(rect.x - 2f, rect.y - 2f, Mathf.Max(rect.width + 4f, 10f), Mathf.Max(rect.height + 4f, 10f));
            DrawRectBorder(new Rect(box.x - 1f, box.y - 1f, box.width + 2f, box.height + 2f), 1f, outline);
            DrawRectBorder(box, 2.5f, border);

            if (string.IsNullOrEmpty(nodeName)) return;
            var tagText = hidden ? nodeName + " (hidden)" : nodeName;
            var tagStyle = new GUIStyle(EditorStyles.miniBoldLabel)
            {
                alignment = TextAnchor.MiddleCenter,
                padding = new RectOffset(5, 5, 1, 1),
                richText = false
            };
            tagStyle.normal.textColor = new Color(1f, 0.95f, 0.72f, alpha);
            var tagSize = tagStyle.CalcSize(new GUIContent(tagText));
            float tagX = Mathf.Clamp(box.center.x - tagSize.x * 0.5f, 2f, Mathf.Max(2f, screenSize.x - tagSize.x - 2f));
            float tagY = box.y - tagSize.y - 3f;
            if (tagY < 2f) tagY = Mathf.Min(box.yMax + 3f, Mathf.Max(2f, screenSize.y - tagSize.y - 2f));
            var tagRect = new Rect(tagX, tagY, tagSize.x, tagSize.y);
            EditorGUI.DrawRect(tagRect, new Color(0.08f, 0.08f, 0.1f, 0.88f * alpha));
            DrawRectBorder(tagRect, 1f, new Color(1f, 0.80f, 0.18f, 0.75f * alpha));
            GUI.Label(tagRect, tagText, tagStyle);
        }

        private static void DrawRectBorder(Rect r, float thickness, Color color)
        {
            if (r.width <= 0f || r.height <= 0f) return;
            EditorGUI.DrawRect(new Rect(r.x, r.y, r.width, thickness), color);
            EditorGUI.DrawRect(new Rect(r.x, r.yMax - thickness, r.width, thickness), color);
            EditorGUI.DrawRect(new Rect(r.x, r.y + thickness, thickness, Mathf.Max(0f, r.height - thickness * 2f)), color);
            EditorGUI.DrawRect(new Rect(r.xMax - thickness, r.y + thickness, thickness, Mathf.Max(0f, r.height - thickness * 2f)), color);
        }

        internal static List<(PlanHierarchyNode node, Rect rect)> Layout(UIExecutionPlan plan, Vector2 size,
            ISet<PlanHierarchyNode> hiddenNodes = null)
        {
            var nodes = plan.hierarchyNodes;
            var byName = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var children = new List<int>[nodes.Count + 1];
            int root = nodes.Count;
            for (int i = 0; i < nodes.Count; i++)
                if (!string.IsNullOrEmpty(nodes[i]?.name)) byName[nodes[i].name] = i;

            for (int i = 0; i < nodes.Count; i++)
            {
                if (nodes[i] == null) continue;
                var parent = nodes[i].parent ?? "";
                if (!byName.TryGetValue(parent.Substring(parent.LastIndexOf('/') + 1), out int index) || index == i)
                    index = root;
                if (children[index] == null) children[index] = new List<int>();
                children[index].Add(i);
            }

            var result = new List<(PlanHierarchyNode, Rect)>(nodes.Count);
            var stack = new Stack<(int index, Rect rect)>();
            stack.Push((root, new Rect(Vector2.zero, size)));
            // Only walk nodes reachable from the canvas. A transient parent cycle
            // during editing cannot recurse forever or invalidate the other branches.
            while (stack.Count > 0)
            {
                var (index, rect) = stack.Pop();
                if (index != root) result.Add((nodes[index], rect));
                var list = children[index];
                if (list == null) continue;
                list.Sort((a, b) => nodes[a].siblingOrder == nodes[b].siblingOrder
                    ? a.CompareTo(b) : nodes[a].siblingOrder.CompareTo(nodes[b].siblingOrder));
                for (int j = list.Count - 1; j >= 0; j--)
                {
                    int child = list[j];
                    // Skip the subtree without changing the children's own active states.
                    if (hiddenNodes?.Contains(nodes[child]) == true) continue;
                    stack.Push((child, Place(nodes[child], rect)));
                }
            }
            return result;
        }

        private static Rect Place(PlanHierarchyNode node, Rect parent)
        {
            string anchor = (node.anchor ?? "").ToLowerInvariant();
            float ax = anchor.Contains("left") ? 0f : anchor.Contains("right") ? 1f : 0.5f;
            float ay = anchor.Contains("top") ? 0f : anchor.Contains("bottom") ? 1f : 0.5f;
            bool stretch = anchor.Contains("stretch");
            bool stretchX = (stretch && ax == 0.5f) || node.width <= 0f;
            bool stretchY = (stretch && ay == 0.5f) || node.height <= 0f;
            float w = stretchX ? parent.width : node.width;
            float h = stretchY ? parent.height : node.height;
            // UGUI default pivot is (0.5, 0.5); anchoredPosition offsets the node center from the anchor point.
            float x = stretchX ? parent.x + node.x : parent.x + parent.width * ax + node.x - w * 0.5f;
            float y = stretchY ? parent.y - node.y : parent.y + parent.height * ay - node.y - h * 0.5f;
            return new Rect(x, y, w, h);
        }

        private static void DrawNode(UIExecutionPlan plan, PlanHierarchyNode node, Rect rect, float scale,
            GUIStyle label, Func<string, Sprite> load)
        {
            var type = (node.controlType ?? "").ToLowerInvariant();
            var tint = TryColor(node.color, out var color) ? color : Color.white;
            var main = plan.BindingFor(node);
            bool textOnly = type.Contains("text") || type.Contains("tmp");
            if (main != null || type.Contains("image") || type.Contains("button") || type == "panel")
                DrawBinding(rect, main, tint, scale, load);

            // Legacy plans sometimes describe both the frame and a separate icon
            // on the same prefab node without providing an icon rect.
            if (type.Contains("prefab"))
            {
                foreach (var extra in plan.spriteBindings)
                {
                    if (extra == null || extra == main || extra.nodeName != node.name) continue;
                    DrawBinding(new Rect(rect.center - rect.size * .33f, rect.size * .66f), extra, Color.white, scale, load);
                }
            }
            if (string.IsNullOrEmpty(node.text)) return;
            var visual = ResolveTextVisual(node, textOnly);
            DrawTextVisual(rect, node.text, visual, scale, label);
        }

        internal struct ResolvedTextVisual
        {
            public string PresetName;
            public string FontRole;
            public string FontAssetPath;
            public string FontDisplayName;
            public float FontSize;
            public Color Color;
            public FontStyle FontStyle;
            public TextAnchor Alignment;
            public float OutlineWidth;
            public Color OutlineColor;
            public bool Shadow;
            public Color ShadowColor;
        }

        private static readonly Dictionary<string, Font> PreviewFontCache = new Dictionary<string, Font>(StringComparer.OrdinalIgnoreCase);

        private static readonly Vector2[] OutlineDirs =
        {
            new Vector2(-1, 0), new Vector2(1, 0), new Vector2(0, -1), new Vector2(0, 1),
            new Vector2(-1, -1), new Vector2(1, -1), new Vector2(-1, 1), new Vector2(1, 1)
        };

        internal static ResolvedTextVisual ResolveTextVisual(PlanHierarchyNode node, bool useNodeTintAsTextColor = true)
        {
            var typo = ProjectConfig.Current?.typography;
            var preset = !string.IsNullOrWhiteSpace(node?.stylePreset)
                ? typo?.FindStylePreset(node.stylePreset)
                : null;

            var fontRole = !string.IsNullOrWhiteSpace(node?.fontRole) ? node.fontRole : (preset?.fontRole ?? "");
            var fontAssetPath = !string.IsNullOrWhiteSpace(node?.fontAssetPath)
                ? node.fontAssetPath
                : (typo?.FindFontAssetPath(fontRole) ?? "");

            float fontSize = node != null && node.fontSize > 0
                ? node.fontSize
                : (preset != null && preset.fontSize > 0f ? preset.fontSize : 24f);

            Color color = Color.white;
            if (useNodeTintAsTextColor && node != null && TryColor(node.color, out var nodeColor))
                color = nodeColor;
            else if (preset != null && TryColor(preset.colorHex, out var presetColor))
                color = presetColor;

            var styleStr = !string.IsNullOrWhiteSpace(node?.fontStyle) ? node.fontStyle : (preset?.fontStyle ?? "");
            var fontStyle = ParseFontStyle(styleStr);
            var alignment = ParseAlignment(node?.alignment);

            float outlineWidth = node != null && node.outlineWidth > 0f
                ? node.outlineWidth
                : (preset != null && preset.outlineWidth > 0f ? preset.outlineWidth : 0f);
            Color outlineColor = new Color(0f, 0f, 0f, 0.85f);
            if (node != null && TryColor(node.outlineColor, out var nodeOutline))
                outlineColor = nodeOutline;
            else if (preset != null && TryColor(preset.outlineColor, out var presetOutline))
                outlineColor = presetOutline;

            bool shadow = (node != null && node.shadow) || (preset != null && preset.shadow);
            Color shadowColor = new Color(0f, 0f, 0f, 0.65f);
            if (node != null && TryColor(node.shadowColor, out var nodeShadow))
                shadowColor = nodeShadow;
            else if (preset != null && TryColor(preset.shadowColor, out var presetShadow))
                shadowColor = presetShadow;

            var fontName = !string.IsNullOrWhiteSpace(fontAssetPath)
                ? Path.GetFileNameWithoutExtension(fontAssetPath)
                : "";

            return new ResolvedTextVisual
            {
                PresetName = preset != null ? preset.name : (node?.stylePreset ?? ""),
                FontRole = fontRole,
                FontAssetPath = fontAssetPath,
                FontDisplayName = fontName,
                FontSize = fontSize,
                Color = color,
                FontStyle = fontStyle,
                Alignment = alignment,
                OutlineWidth = outlineWidth,
                OutlineColor = outlineColor,
                Shadow = shadow,
                ShadowColor = shadowColor
            };
        }

        private static readonly Regex RichColorTag = new Regex(
            @"</?color(?:=[^>]*)?>",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private static readonly Regex RichSizeTag = new Regex(
            @"<size=(\d+(?:\.\d+)?)>",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private static string ScaleRichTextSizes(string text, float scale)
        {
            if (string.IsNullOrEmpty(text) || text.IndexOf("<size=", StringComparison.OrdinalIgnoreCase) < 0)
                return text;
            return RichSizeTag.Replace(text, m =>
            {
                if (!float.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var sz))
                    return m.Value;
                int scaled = Mathf.Clamp(Mathf.RoundToInt(sz * scale), 5, 160);
                return $"<size={scaled}>";
            });
        }

        private static void DrawTextVisual(Rect rect, string text, ResolvedTextVisual visual, float scale, GUIStyle label)
        {
            var prevFont = label.font;
            var prevStyle = label.fontStyle;
            var prevAlign = label.alignment;
            var prevColor = label.normal.textColor;
            var prevRichText = label.richText;

            try
            {
                int scaledSize = Mathf.Clamp(Mathf.RoundToInt(visual.FontSize * scale), 5, 160);
                var bodyText = ScaleRichTextSizes(text, scale);
                var effectText = (visual.Shadow || visual.OutlineWidth > 0f)
                    ? RichColorTag.Replace(bodyText, "")
                    : bodyText;

                label.font = LoadPreviewFont(visual.FontAssetPath);
                label.fontSize = scaledSize;
                label.fontStyle = visual.FontStyle;
                label.alignment = visual.Alignment;
                label.richText = true;

                if (visual.Shadow)
                {
                    float dx = Mathf.Max(1f, Mathf.Round(1.5f * scale));
                    float dy = Mathf.Max(1f, Mathf.Round(2f * scale));
                    label.normal.textColor = visual.ShadowColor;
                    GUI.Label(new Rect(rect.x + dx, rect.y + dy, rect.width, rect.height), effectText, label);
                }

                if (visual.OutlineWidth > 0f)
                {
                    int radius = Mathf.Clamp(Mathf.RoundToInt(visual.OutlineWidth * scaledSize * 0.14f), 1, 3);
                    label.normal.textColor = visual.OutlineColor;
                    for (int i = 0; i < OutlineDirs.Length; i++)
                    {
                        var dir = OutlineDirs[i];
                        GUI.Label(new Rect(rect.x + dir.x * radius, rect.y + dir.y * radius, rect.width, rect.height), effectText, label);
                    }
                }

                label.normal.textColor = visual.Color;
                GUI.Label(rect, bodyText, label);
            }
            finally
            {
                label.font = prevFont;
                label.fontStyle = prevStyle;
                label.alignment = prevAlign;
                label.normal.textColor = prevColor;
                label.richText = prevRichText;
            }
        }

        private static Font LoadPreviewFont(string assetPath)
        {
            if (string.IsNullOrWhiteSpace(assetPath)) return null;
            var normalized = assetPath.Replace('\\', '/').Trim();
            if (PreviewFontCache.TryGetValue(normalized, out var cached))
                return cached != null ? cached : null;

            Font resolved = AssetDatabase.LoadAssetAtPath<Font>(normalized);
            if (resolved == null)
            {
                var main = AssetDatabase.LoadMainAssetAtPath(normalized);
                if (main != null)
                    resolved = ExtractSourceFontFromAsset(main) ?? FindSiblingSourceFont(normalized);
            }

            PreviewFontCache[normalized] = resolved;
            return resolved;
        }

        private static Font ExtractSourceFontFromAsset(UnityEngine.Object asset)
        {
            var type = asset.GetType();
            var flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

            // 1. Dynamic TMP_FontAsset: sourceFontFile / m_SourceFontFile
            var prop = type.GetProperty("sourceFontFile", flags);
            if (prop != null && typeof(Font).IsAssignableFrom(prop.PropertyType))
            {
                try
                {
                    var f = prop.GetValue(asset) as Font;
                    if (f != null) return f;
                }
                catch { }
            }

            // 2. Static TMP_FontAsset: m_SourceFontFile_EditorRef / m_SourceFontFile / m_SourceFontFileGUID
            var so = new SerializedObject(asset);
            var editorRef = so.FindProperty("m_SourceFontFile_EditorRef");
            if (editorRef != null && editorRef.propertyType == SerializedPropertyType.ObjectReference
                && editorRef.objectReferenceValue is Font editorFont)
                return editorFont;

            var runtimeRef = so.FindProperty("m_SourceFontFile");
            if (runtimeRef != null && runtimeRef.propertyType == SerializedPropertyType.ObjectReference
                && runtimeRef.objectReferenceValue is Font runtimeFont)
                return runtimeFont;

            var guidProp = so.FindProperty("m_SourceFontFileGUID");
            if (guidProp != null && guidProp.propertyType == SerializedPropertyType.String
                && !string.IsNullOrWhiteSpace(guidProp.stringValue))
            {
                var guidPath = AssetDatabase.GUIDToAssetPath(guidProp.stringValue.Trim());
                if (!string.IsNullOrEmpty(guidPath))
                {
                    var byGuid = AssetDatabase.LoadAssetAtPath<Font>(guidPath);
                    if (byGuid != null) return byGuid;
                }
            }

            // 3. Fallback: match project Font by m_FaceInfo.m_FamilyName
            var familyProp = so.FindProperty("m_FaceInfo.m_FamilyName");
            if (familyProp != null && familyProp.propertyType == SerializedPropertyType.String
                && !string.IsNullOrWhiteSpace(familyProp.stringValue))
            {
                var byFamily = FindProjectFontByName(familyProp.stringValue.Trim());
                if (byFamily != null) return byFamily;
            }

            return null;
        }

        private static Font FindProjectFontByName(string familyName)
        {
            if (string.IsNullOrWhiteSpace(familyName)) return null;
            var guids = AssetDatabase.FindAssets($"{familyName} t:Font");
            if (guids == null || guids.Length == 0) return null;
            var path = AssetDatabase.GUIDToAssetPath(guids[0]);
            return string.IsNullOrEmpty(path) ? null : AssetDatabase.LoadAssetAtPath<Font>(path);
        }

        private static Font FindSiblingSourceFont(string assetPath)
        {
            var dir = Path.GetDirectoryName(assetPath)?.Replace('\\', '/');
            if (string.IsNullOrEmpty(dir)) return null;
            var stem = Path.GetFileNameWithoutExtension(assetPath);
            if (stem.EndsWith(" SDF", StringComparison.OrdinalIgnoreCase))
                stem = stem.Substring(0, stem.Length - 4).Trim();

            var ttf = AssetDatabase.LoadAssetAtPath<Font>($"{dir}/{stem}.ttf");
            if (ttf != null) return ttf;
            return AssetDatabase.LoadAssetAtPath<Font>($"{dir}/{stem}.otf");
        }

        private static FontStyle ParseFontStyle(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return FontStyle.Normal;
            var s = value.Trim().ToLowerInvariant();
            if (s.Contains("bold") && s.Contains("italic")) return FontStyle.BoldAndItalic;
            if (s.Contains("bold")) return FontStyle.Bold;
            if (s.Contains("italic")) return FontStyle.Italic;
            return FontStyle.Normal;
        }

        private static TextAnchor ParseAlignment(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return TextAnchor.MiddleCenter;
            var s = value.Trim().ToLowerInvariant().Replace("_", "").Replace(" ", "");
            switch (s)
            {
                case "left":
                case "middleleft":
                case "midlineleft":
                    return TextAnchor.MiddleLeft;
                case "right":
                case "middleright":
                case "midlineright":
                    return TextAnchor.MiddleRight;
                case "topleft":
                case "upperleft":
                    return TextAnchor.UpperLeft;
                case "top":
                case "topcenter":
                case "uppercenter":
                    return TextAnchor.UpperCenter;
                case "topright":
                case "upperright":
                    return TextAnchor.UpperRight;
                case "bottomleft":
                case "lowerleft":
                    return TextAnchor.LowerLeft;
                case "bottom":
                case "bottomcenter":
                case "lowercenter":
                    return TextAnchor.LowerCenter;
                case "bottomright":
                case "lowerright":
                    return TextAnchor.LowerRight;
                default:
                    return TextAnchor.MiddleCenter;
            }
        }

        private static void DrawBinding(Rect rect, PlanSpriteBinding binding, Color tint, float scale, Func<string, Sprite> load)
        {
            var sprite = binding == null || binding.missing ? null : load(binding.assetPath);
            if (sprite == null || sprite.texture == null)
            {
                if (binding != null && binding.missing)
                {
                    EditorGUI.DrawRect(rect, new Color(0.85f, 0.28f, 0.35f, 0.28f));
                    DrawRectBorder(rect, 1.5f, new Color(0.95f, 0.38f, 0.42f, 0.85f));
                }
                else
                {
                    EditorGUI.DrawRect(rect, binding == null ? tint : Color.white);
                }
                return;
            }
            var previous = GUI.color;
            GUI.color = tint;
            try
            {
                float ppp = Mathf.Max(1f, EditorGUIUtility.pixelsPerPoint);
                float Snap(float val) => Mathf.Round(val * ppp) / ppp;
                var uv = DataUtility.GetOuterUV(sprite);
                float pixelScale = scale * 100f / Mathf.Max(1, sprite.pixelsPerUnit);
                if (string.Equals(binding.imageType, "Tiled", StringComparison.OrdinalIgnoreCase))
                {
                    // Limit draw calls for very small tiles on full-screen backgrounds.
                    var tile = sprite.rect.size * pixelScale;
                    tile.x = Mathf.Max(rect.width / 24, tile.x);
                    tile.y = Mathf.Max(rect.height / 24, tile.y);
                    for (int row = 0; row < Mathf.CeilToInt(rect.height / tile.y); row++)
                    for (int col = 0; col < Mathf.CeilToInt(rect.width / tile.x); col++)
                    {
                        float left = col == 0 ? rect.x : Snap(rect.x + col * tile.x);
                        float top = row == 0 ? rect.y : Snap(rect.y + row * tile.y);
                        float right = Mathf.Min(rect.xMax, Snap(rect.x + (col + 1) * tile.x));
                        float bottom = Mathf.Min(rect.yMax, Snap(rect.y + (row + 1) * tile.y));
                        var dst = Rect.MinMaxRect(left, top, right, bottom);
                        if (dst.width <= 0 || dst.height <= 0) continue;
                        var src = Rect.MinMaxRect(uv.x, Mathf.Lerp(uv.w, uv.y, dst.height / tile.y),
                            Mathf.Lerp(uv.x, uv.z, dst.width / tile.x), uv.w);
                        GUI.DrawTextureWithTexCoords(dst, sprite.texture, src);
                    }
                    return;
                }
                if (!string.Equals(binding.imageType, "Sliced", StringComparison.OrdinalIgnoreCase) || sprite.border == Vector4.zero)
                {
                    GUI.DrawTextureWithTexCoords(rect, sprite.texture, Rect.MinMaxRect(uv.x, uv.y, uv.z, uv.w));
                    return;
                }
                var inner = DataUtility.GetInnerUV(sprite);
                var b = sprite.border * pixelScale;
                float sx = Mathf.Min(1, rect.width / Mathf.Max(.001f, b.x + b.z));
                float sy = Mathf.Min(1, rect.height / Mathf.Max(.001f, b.y + b.w));
                // Align interior slice seams to device pixels so adjacent IMGUI quads never leave 1px sub-pixel gaps.
                float x1 = Mathf.Clamp(Snap(rect.x + b.x * sx), rect.x, rect.xMax);
                float x2 = Mathf.Clamp(Snap(rect.xMax - b.z * sx), x1, rect.xMax);
                float y1 = Mathf.Clamp(Snap(rect.y + b.w * sy), rect.y, rect.yMax);
                float y2 = Mathf.Clamp(Snap(rect.yMax - b.y * sy), y1, rect.yMax);
                var x = new Vector4(rect.x, x1, x2, rect.xMax);
                var y = new Vector4(rect.y, y1, y2, rect.yMax);
                var u = new Vector4(uv.x, inner.x, inner.z, uv.z);
                var v = new Vector4(uv.w, inner.w, inner.y, uv.y);
                for (int row = 0; row < 3; row++)
                for (int col = 0; col < 3; col++)
                {
                    var dst = Rect.MinMaxRect(x[col], y[row], x[col + 1], y[row + 1]);
                    if (dst.width <= 0 || dst.height <= 0) continue;
                    GUI.DrawTextureWithTexCoords(dst, sprite.texture, Rect.MinMaxRect(u[col], v[row + 1], u[col + 1], v[row]));
                }
            }
            finally { GUI.color = previous; }
        }
    }
}
