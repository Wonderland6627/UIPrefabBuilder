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

        internal static void Draw(UIExecutionPlan plan, Func<string, Sprite> load, ISet<PlanHierarchyNode> hiddenNodes)
        {
            var size = Resolution(plan);
            GUILayout.Space(10);
            GUILayout.Label($"Preview   ·   {size.x:0} × {size.y:0}", EditorStyles.boldLabel);
            GUILayout.Label("Approximate layout · Prefab internals and layout components are not simulated.", EditorStyles.wordWrappedMiniLabel);
            var area = GUILayoutUtility.GetRect(1, 1, GUILayout.ExpandWidth(true), GUILayout.ExpandHeight(true));
            if (Event.current.type != EventType.Repaint || area.width <= 12 || area.height <= 12) return;
            EditorGUI.DrawRect(area, new Color(.12f, .12f, .12f));
            float scale = Mathf.Min((area.width - 12) / size.x, (area.height - 12) / size.y);
            var screen = new Rect(area.center - size * (scale * .5f), size * scale);
            EditorGUI.DrawRect(screen, new Color(.4f, .42f, .45f));
            GUI.BeginGroup(screen);
            try
            {
                var label = new GUIStyle(EditorStyles.label)
                {
                    alignment = TextAnchor.MiddleCenter, wordWrap = true, clipping = TextClipping.Clip,
                    padding = new RectOffset(), richText = false
                };
                foreach (var item in Layout(plan, size, hiddenNodes))
                {
                    var rect = new Rect(item.rect.position * scale, item.rect.size * scale);
                    if (rect.width <= 0 || rect.height <= 0) continue;
                    DrawNode(plan, item.node, rect, scale, label, load);
                }
            }
            finally { GUI.EndGroup(); }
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
                        float left = rect.x + col * tile.x;
                        float top = rect.y + row * tile.y;
                        var dst = new Rect(left, top, Mathf.Min(tile.x, rect.xMax - left), Mathf.Min(tile.y, rect.yMax - top));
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
                var x = new Vector4(rect.x, rect.x + b.x * sx, rect.xMax - b.z * sx, rect.xMax);
                var y = new Vector4(rect.y, rect.y + b.w * sy, rect.yMax - b.y * sy, rect.yMax);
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
