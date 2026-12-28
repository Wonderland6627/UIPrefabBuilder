using System;
using System.Collections.Generic;
using System.Globalization;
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
            float px = anchor.Contains("left") ? 0 : anchor.Contains("right") ? 1 : .5f;
            float py = anchor.Contains("top") ? 0 : anchor.Contains("bottom") ? 1 : .5f;
            bool stretch = anchor.Contains("stretch");
            float w = (stretch && px == .5f) || node.width <= 0 ? parent.width : node.width;
            float h = (stretch && py == .5f) || node.height <= 0 ? parent.height : node.height;
            return new Rect(parent.x + (parent.width - w) * px + node.x,
                parent.y + (parent.height - h) * py - node.y, w, h);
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
            label.fontSize = Mathf.Clamp(Mathf.RoundToInt((node.fontSize > 0 ? node.fontSize : 24) * scale), 5, 160);
            label.normal.textColor = textOnly ? tint : Color.white;
            GUI.Label(rect, node.text, label);
        }

        private static void DrawBinding(Rect rect, PlanSpriteBinding binding, Color tint, float scale, Func<string, Sprite> load)
        {
            var sprite = binding == null || binding.missing ? null : load(binding.assetPath);
            if (sprite == null || sprite.texture == null)
            {
                EditorGUI.DrawRect(rect, binding == null ? tint : Color.white);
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
