using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Indey.UIPrefabBuilder.Core;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.UI;

namespace Indey.UIPrefabBuilder.Skills
{
    public static class PlanPhaseTools
    {
        public static string InspectPrefabSummary(JObject args)
        {
            var path = args?["path"]?.ToString();
            if (string.IsNullOrWhiteSpace(path))
                return Error("Missing 'path'.");

            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            if (prefab == null)
                return Error($"Prefab not found at '{path}'.");

            var sb = new StringBuilder();
            WalkPrefab(sb, prefab.transform, 0, 6);
            var sprites = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var img in prefab.GetComponentsInChildren<Image>(true))
            {
                if (img.sprite == null) continue;
                var spritePath = AssetDatabase.GetAssetPath(img.sprite);
                if (!string.IsNullOrEmpty(spritePath)) sprites.Add(spritePath);
            }

            var fonts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var c in prefab.GetComponentsInChildren<Component>(true))
            {
                if (c == null) continue;
                var font = c.GetType().GetProperty("font")?.GetValue(c) as UnityEngine.Object;
                if (font == null) continue;
                var fontPath = AssetDatabase.GetAssetPath(font);
                if (!string.IsNullOrEmpty(fontPath)) fonts.Add(fontPath);
            }

            return new JObject
            {
                ["success"] = true,
                ["path"] = path,
                ["hierarchy"] = sb.ToString(),
                ["sprites"] = new JArray(sprites),
                ["fonts"] = new JArray(fonts)
            }.ToString();
        }

        public static string GetUiStateDigest(JObject args)
        {
            var target = args?["target"]?.ToString();
            GameObject root = null;
            if (!string.IsNullOrEmpty(target))
                root = GameObject.Find(target) ?? FindByPath(target);
            if (root == null)
            {
                var canvases = UnityEngine.Object.FindObjectsOfType<Canvas>();
                if (canvases.Length > 0) root = canvases[0].gameObject;
            }
            if (root == null) return Error("No UI root found. Pass target or create a Canvas first.");

            var nodes = new JArray();
            CollectDigest(root.transform, root.name, nodes, 0, 12);
            return new JObject
            {
                ["success"] = true,
                ["root"] = root.name,
                ["count"] = nodes.Count,
                ["nodes"] = nodes
            }.ToString();
        }

        public static string PreviewSpritesSheet(JObject args)
        {
            var paths = ReadPathList(args);
            if (paths.Count == 0) return Error("Provide 'paths' or 'slots' with sprite asset paths.");

            const int cell = 96;
            const int cols = 4;
            int count = Math.Min(paths.Count, 24);
            int rows = (count + cols - 1) / cols;
            int width = cols * cell;
            int height = rows * (cell + 18);
            var sheet = new Texture2D(width, height, TextureFormat.RGBA32, false);
            var fill = new Color32(32, 32, 36, 255);
            var pixels = new Color32[width * height];
            for (int i = 0; i < pixels.Length; i++) pixels[i] = fill;
            sheet.SetPixels32(pixels);

            var legend = new JArray();
            for (int i = 0; i < count; i++)
            {
                var path = paths[i];
                var sprite = AssetDatabase.LoadAssetAtPath<Sprite>(path);
                int col = i % cols;
                int row = i / cols;
                int x = col * cell;
                int y = height - (row + 1) * (cell + 18) + 18;
                BlitPreview(sheet, sprite, x, y, cell - 8);
                DrawIndexLabel(sheet, i + 1, x + 2, y + cell - 22);
                var border = sprite != null && sprite.border != Vector4.zero;
                if (border) DrawSliceMark(sheet, x + cell - 14, y + cell - 14);
                legend.Add(new JObject
                {
                    ["index"] = i + 1,
                    ["assetPath"] = path,
                    ["width"] = sprite != null ? (int)sprite.rect.width : 0,
                    ["height"] = sprite != null ? (int)sprite.rect.height : 0,
                    ["sliced"] = border,
                    ["missing"] = sprite == null
                });
            }

            sheet.Apply();
            var png = sheet.EncodeToPNG();
            UnityEngine.Object.DestroyImmediate(sheet);

            var result = new JObject
            {
                ["success"] = true,
                ["count"] = count,
                ["legend"] = legend,
                ["message"] = "Contact sheet of candidate sprites. Pick by index after looking at the image. If none match, submit a missing binding with analysis for manual assignment."
            };

            if (Config.BuilderSettings.Get().SupportsVision && png != null)
            {
                result["_multimodal"] = true;
                result["_images"] = new JArray { "data:image/png;base64," + Convert.ToBase64String(png) };
            }
            return result.ToString();
        }

        public static string SubmitUiPlan(JObject args)
        {
            var plan = UIExecutionPlan.FromToken(args);
            if (plan == null) return Error("Could not parse UI execution plan.");
            var error = plan.Validate();
            if (error != null) return Error(error);

            var basic = Config.ProjectConfig.Current.basicInfo;
            plan.canvasWidth = basic.designWidth;
            plan.canvasHeight = basic.designHeight;
            if (!PlanWorkingMemory.ReviewEnabled)
                plan.PrepareForBuild(path => AssetDatabase.LoadAssetAtPath<Sprite>(path) != null);
            PlanWorkingMemory.Set(plan, locked: !PlanWorkingMemory.ReviewEnabled);
            return new JObject
            {
                ["success"] = true,
                ["reviewRequired"] = PlanWorkingMemory.ReviewEnabled,
                ["locked"] = plan.locked,
                ["summary"] = plan.BuildCompactSummary(),
                ["message"] = PlanWorkingMemory.ReviewEnabled
                    ? "Plan submitted. Waiting for the user to edit, revise, or click Build."
                    : "Plan accepted. Continue with the Build phase using this locked plan."
            }.ToString();
        }

        private static List<string> ReadPathList(JObject args)
        {
            var paths = new List<string>();
            if (args?["paths"] is JArray arr)
            {
                foreach (var t in arr)
                {
                    var s = t?.ToString();
                    if (!string.IsNullOrWhiteSpace(s)) paths.Add(s.Trim());
                }
            }
            if (args?["slots"] is JArray slots)
            {
                foreach (var slot in slots)
                {
                    if (!(slot is JObject obj)) continue;
                    if (obj["candidates"] is JArray cands)
                    {
                        foreach (var c in cands)
                        {
                            var s = c?.Type == JTokenType.Object ? c["assetPath"]?.ToString() : c?.ToString();
                            if (!string.IsNullOrWhiteSpace(s) && !paths.Contains(s)) paths.Add(s.Trim());
                        }
                    }
                    var single = obj["assetPath"]?.ToString();
                    if (!string.IsNullOrWhiteSpace(single) && !paths.Contains(single))
                        paths.Add(single.Trim());
                }
            }
            return paths;
        }

        private static readonly byte[] DigitBits =
        {
            0x1F, 0x11, 0x11, 0x11, 0x1F, // 0
            0x04, 0x0C, 0x04, 0x04, 0x0E, // 1
            0x1F, 0x01, 0x1F, 0x10, 0x1F, // 2
            0x1F, 0x01, 0x0F, 0x01, 0x1F, // 3
            0x11, 0x11, 0x1F, 0x01, 0x01, // 4
            0x1F, 0x10, 0x1F, 0x01, 0x1F, // 5
            0x1F, 0x10, 0x1F, 0x11, 0x1F, // 6
            0x1F, 0x01, 0x02, 0x04, 0x04, // 7
            0x1F, 0x11, 0x1F, 0x11, 0x1F, // 8
            0x1F, 0x11, 0x1F, 0x01, 0x1F  // 9
        };

        private static void DrawIndexLabel(Texture2D dest, int index, int x, int y)
        {
            var text = "#" + index;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (c == '#')
                {
                    DrawGlyph(dest, x + i * 8, y, new byte[] { 0x0A, 0x1F, 0x0A, 0x1F, 0x0A });
                    continue;
                }
                if (c < '0' || c > '9') continue;
                int d = c - '0';
                var rows = new byte[5];
                Array.Copy(DigitBits, d * 5, rows, 0, 5);
                DrawGlyph(dest, x + i * 8, y, rows);
            }
        }

        private static void DrawGlyph(Texture2D dest, int x, int y, byte[] rows)
        {
            for (int row = 0; row < rows.Length; row++)
            {
                for (int col = 0; col < 5; col++)
                {
                    if ((rows[row] & (1 << (4 - col))) == 0) continue;
                    int px = x + col;
                    int py = y + (rows.Length - 1 - row);
                    if (px < 0 || py < 0 || px >= dest.width || py >= dest.height) continue;
                    dest.SetPixel(px, py, Color.white);
                    if (px + 1 < dest.width) dest.SetPixel(px + 1, py, Color.white);
                }
            }
        }

        private static void DrawSliceMark(Texture2D dest, int x, int y)
        {
            for (int i = 0; i < 8; i++)
            {
                dest.SetPixel(x + i, y, Color.yellow);
                dest.SetPixel(x, y + i, Color.yellow);
            }
        }

        private static void BlitPreview(Texture2D dest, Sprite sprite, int x, int y, int size)
        {
            Texture2D src = null;
            Rect uv = new Rect(0, 0, 1, 1);
            if (sprite != null)
            {
                src = sprite.texture;
                if (src != null && src.width > 0 && src.height > 0)
                {
                    var r = sprite.textureRect;
                    uv = new Rect(r.x / src.width, r.y / src.height, r.width / src.width, r.height / src.height);
                }
            }
            if (src == null) return;

            RenderTexture rt = null;
            Texture2D readable = src;
            bool created = false;
            try
            {
                if (!src.isReadable)
                {
                    rt = RenderTexture.GetTemporary(src.width, src.height, 0);
                    Graphics.Blit(src, rt);
                    var prev = RenderTexture.active;
                    RenderTexture.active = rt;
                    readable = new Texture2D(src.width, src.height, TextureFormat.RGBA32, false);
                    readable.ReadPixels(new Rect(0, 0, src.width, src.height), 0, 0);
                    readable.Apply();
                    RenderTexture.active = prev;
                    created = true;
                }

                for (int py = 0; py < size; py++)
                {
                    for (int px = 0; px < size; px++)
                    {
                        float u = uv.x + uv.width * (px / (float)size);
                        float v = uv.y + uv.height * (py / (float)size);
                        var c = readable.GetPixelBilinear(u, v);
                        int dx = x + 4 + px;
                        int dy = y + 4 + py;
                        if (dx < 0 || dy < 0 || dx >= dest.width || dy >= dest.height) continue;
                        dest.SetPixel(dx, dy, c);
                    }
                }
            }
            catch
            {
                // Preview is best-effort; the legend still lists the path.
            }
            finally
            {
                if (rt != null) RenderTexture.ReleaseTemporary(rt);
                if (created && readable != null) UnityEngine.Object.DestroyImmediate(readable);
            }
        }

        private static void CollectDigest(Transform t, string path, JArray nodes, int depth, int maxDepth)
        {
            if (t == null || depth > maxDepth) return;
            var go = t.gameObject;
            var obj = new JObject
            {
                ["path"] = path,
                ["name"] = go.name,
                ["active"] = go.activeSelf,
                ["sibling"] = t.GetSiblingIndex()
            };
            var rt = go.GetComponent<RectTransform>();
            if (rt != null)
            {
                obj["anchorMin"] = rt.anchorMin.ToString();
                obj["anchorMax"] = rt.anchorMax.ToString();
                obj["size"] = rt.sizeDelta.ToString();
                obj["pos"] = rt.anchoredPosition.ToString();
            }
            var img = go.GetComponent<Image>();
            if (img != null)
            {
                obj["sprite"] = img.sprite != null ? AssetDatabase.GetAssetPath(img.sprite) : "";
                obj["imageType"] = img.type.ToString();
                obj["color"] = img.color.ToString();
            }
            var text = go.GetComponent<Text>();
            if (text != null)
            {
                obj["text"] = text.text;
                obj["fontSize"] = text.fontSize;
                obj["textColor"] = text.color.ToString();
                AttachCustomFields(obj, text);
            }
            else
            {
                foreach (var c in go.GetComponents<Component>())
                {
                    if (c == null) continue;
                    var p = c.GetType().GetProperty("text");
                    if (p == null || p.PropertyType != typeof(string)) continue;
                    obj["text"] = p.GetValue(c) as string ?? "";
                    var fs = c.GetType().GetProperty("fontSize");
                    if (fs != null) obj["fontSize"] = Convert.ToInt32(fs.GetValue(c) ?? 0);
                    AttachCustomFields(obj, c);
                    break;
                }
            }
            nodes.Add(obj);
            for (int i = 0; i < t.childCount; i++)
            {
                var child = t.GetChild(i);
                CollectDigest(child, path + "/" + child.name, nodes, depth + 1, maxDepth);
            }
        }

        private static void WalkPrefab(StringBuilder sb, Transform t, int depth, int max)
        {
            if (t == null || depth > max) return;
            sb.AppendLine(new string(' ', depth * 2) + t.name);
            for (int i = 0; i < t.childCount; i++)
                WalkPrefab(sb, t.GetChild(i), depth + 1, max);
        }

        private static GameObject FindByPath(string path)
        {
            if (string.IsNullOrEmpty(path)) return null;
            var parts = path.Split('/');
            GameObject current = GameObject.Find(parts[0]);
            if (current == null) return null;
            for (int i = 1; i < parts.Length; i++)
            {
                var child = current.transform.Find(parts[i]);
                if (child == null) return null;
                current = child.gameObject;
            }
            return current;
        }

        private static void AttachCustomFields(JObject obj, Component c)
        {
            var fields = ComponentHelper.CollectDeclaredSerializedFields(c);
            if (fields.Count == 0) return;

            var cf = new JObject();
            for (int i = 0; i < fields.Count; i++)
                cf[fields[i].Key] = fields[i].Value;
            obj["customFields"] = cf;
        }

        private static string Error(string message)
        {
            return new JObject { ["success"] = false, ["error"] = message }.ToString();
        }
    }
}
