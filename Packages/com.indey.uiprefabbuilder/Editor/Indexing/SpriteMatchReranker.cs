using System;
using System.Collections.Generic;
using Indey.UIPrefabBuilder.Config;
using UnityEditor;
using UnityEngine;

namespace Indey.UIPrefabBuilder.Indexing
{
    public sealed class SpriteRerankQuery
    {
        public string Role;
        public string Label;
        public string PreferredScope;
        public float RegionAspect;
        public int RegionPixelWidth;
        public int RegionPixelHeight;
        public bool PreferSliced;
    }

    public static class SpriteMatchReranker
    {
        public static List<MatchResult> Rerank(List<MatchResult> candidates, SpriteRerankQuery query, int topK)
        {
            if (candidates == null || candidates.Count == 0) return candidates ?? new List<MatchResult>();
            if (query == null) return Trim(candidates, topK);

            bool smallRegion = query.RegionPixelWidth > 0 && query.RegionPixelHeight > 0
                && (query.RegionPixelWidth < 32 || query.RegionPixelHeight < 32);

            var scored = new List<Scored>(candidates.Count);
            foreach (var c in candidates)
            {
                float score = c.score;
                if (smallRegion) score *= 0.82f;
                score += ScopeBonus(c.assetPath, query.PreferredScope);
                score += AspectBonus(c.assetPath, query.RegionAspect);
                score += RoleBonus(c.assetPath, query.Role, query.PreferSliced);
                scored.Add(new Scored { Result = c, Combined = score });
            }

            scored.Sort((a, b) => b.Combined.CompareTo(a.Combined));
            var result = new List<MatchResult>(Math.Min(topK, scored.Count));
            for (int i = 0; i < scored.Count && result.Count < topK; i++)
            {
                var item = scored[i].Result;
                item.score = scored[i].Combined;
                item.confidence = Mathf.Clamp01(scored[i].Combined) * 100f;
                result.Add(item);
            }
            return result;
        }

        public static List<string> FilenameFallback(string label, int limit)
        {
            var hits = new List<string>();
            if (string.IsNullOrWhiteSpace(label) || limit <= 0) return hits;
            var tokens = label.Split(new[] { ' ', '_', '-', '/', '\\' }, StringSplitOptions.RemoveEmptyEntries);
            string pattern = null;
            foreach (var token in tokens)
            {
                if (token.Length < 3) continue;
                pattern = "*" + token + "*";
                break;
            }
            if (pattern == null) return hits;

            var dirs = ProjectConfig.Current?.indexingConfig?.indexDirectories;
            if (dirs == null || dirs.Count == 0)
                dirs = new List<string> { "Assets" };

            foreach (var dir in dirs)
            {
                var found = Skills.AssetFinder.FindByGlob(pattern, dir, ".png,.jpg", limit);
                foreach (var path in found)
                {
                    if (hits.Contains(path)) continue;
                    hits.Add(path);
                    if (hits.Count >= limit) return hits;
                }
            }
            return hits;
        }

        public static void FillMetadata(AssetIndexEntry entry)
        {
            if (entry == null || string.IsNullOrEmpty(entry.assetPath)) return;
            if (entry.width > 0 && entry.height > 0 && entry.aspectRatio > 0f && !string.IsNullOrEmpty(entry.scopeTag))
                return;

            var sprite = AssetDatabase.LoadAssetAtPath<Sprite>(entry.assetPath);
            if (sprite != null)
            {
                var rect = sprite.rect;
                entry.width = Mathf.RoundToInt(rect.width);
                entry.height = Mathf.RoundToInt(rect.height);
                entry.hasBorder = sprite.border != Vector4.zero;
            }
            else
            {
                var tex = AssetDatabase.LoadAssetAtPath<Texture2D>(entry.assetPath);
                if (tex != null)
                {
                    entry.width = tex.width;
                    entry.height = tex.height;
                }
            }

            entry.aspectRatio = entry.height > 0 ? entry.width / (float)entry.height : 0f;
            entry.scopeTag = ResolveScope(entry.assetPath);
        }

        private static float ScopeBonus(string assetPath, string preferredScope)
        {
            if (string.IsNullOrEmpty(assetPath)) return 0f;
            var cfg = ProjectConfig.Current;
            if (!string.IsNullOrEmpty(preferredScope)
                && assetPath.StartsWith(preferredScope.Replace('\\', '/'), StringComparison.OrdinalIgnoreCase))
                return 0.08f;

            if (cfg?.assetScopes != null)
            {
                if (StartsWithAny(assetPath, cfg.assetScopes.commonUiDirectories)) return 0.05f;
                if (StartsWithAny(assetPath, cfg.assetScopes.commonIconDirectories)) return 0.04f;
                if (StartsWithAny(assetPath, cfg.assetScopes.moduleRootDirectories)) return 0.03f;
            }

            if (assetPath.IndexOf("/Common/", StringComparison.OrdinalIgnoreCase) >= 0) return 0.02f;
            return 0f;
        }

        private static float AspectBonus(string assetPath, float regionAspect)
        {
            if (regionAspect <= 0.01f) return 0f;
            float aspect = 0f;
            var entry = AssetIndexer.Instance?.FindEntry(assetPath);
            if (entry != null && entry.aspectRatio > 0.01f)
                aspect = entry.aspectRatio;
            else
            {
                var sprite = AssetDatabase.LoadAssetAtPath<Sprite>(assetPath);
                if (sprite == null || sprite.rect.height <= 0.01f) return 0f;
                aspect = sprite.rect.width / sprite.rect.height;
            }
            float delta = Mathf.Abs(aspect - regionAspect) / Mathf.Max(regionAspect, 0.01f);
            if (delta < 0.25f) return 0.04f;
            if (delta > 1.2f) return -0.05f;
            return 0f;
        }

        private static float RoleBonus(string assetPath, string role, bool preferSliced)
        {
            if (string.IsNullOrEmpty(assetPath)) return 0f;
            var name = System.IO.Path.GetFileNameWithoutExtension(assetPath) ?? "";
            float bonus = 0f;
            var entry = AssetIndexer.Instance?.FindEntry(assetPath);
            bool sliced = entry != null && entry.hasBorder;
            if (!sliced)
            {
                var sprite = AssetDatabase.LoadAssetAtPath<Sprite>(assetPath);
                sliced = sprite != null && sprite.border != Vector4.zero;
            }
            if (preferSliced && sliced) bonus += 0.03f;
            if (!string.IsNullOrEmpty(role))
            {
                var r = role.ToLowerInvariant();
                if ((r == "button" || r == "btn") && name.IndexOf("btn", StringComparison.OrdinalIgnoreCase) >= 0)
                    bonus += 0.03f;
                if ((r == "icon") && name.IndexOf("icon", StringComparison.OrdinalIgnoreCase) >= 0)
                    bonus += 0.03f;
                if ((r == "bg" || r == "header" || r == "frame") && sliced)
                    bonus += 0.02f;
            }
            return bonus;
        }

        private static string ResolveScope(string assetPath)
        {
            var cfg = ProjectConfig.Current;
            if (cfg?.assetScopes != null)
            {
                if (StartsWithAny(assetPath, cfg.assetScopes.commonUiDirectories)) return "common";
                if (StartsWithAny(assetPath, cfg.assetScopes.commonIconDirectories)) return "icon";
                if (StartsWithAny(assetPath, cfg.assetScopes.moduleRootDirectories)) return "module";
            }
            return "other";
        }

        private static bool StartsWithAny(string path, List<string> dirs)
        {
            if (dirs == null || string.IsNullOrEmpty(path)) return false;
            foreach (var dir in dirs)
            {
                if (string.IsNullOrEmpty(dir)) continue;
                if (path.StartsWith(dir.Replace('\\', '/'), StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        private static List<MatchResult> Trim(List<MatchResult> candidates, int topK)
        {
            if (candidates.Count <= topK) return candidates;
            return candidates.GetRange(0, topK);
        }

        private struct Scored
        {
            public MatchResult Result;
            public float Combined;
        }
    }
}
