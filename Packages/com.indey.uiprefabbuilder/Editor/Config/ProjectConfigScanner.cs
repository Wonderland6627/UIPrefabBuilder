using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace Indey.UIPrefabBuilder.Config
{
    public sealed class ScanSuggestion
    {
        public string Kind;
        public string Path;
        public string Detail;
        public bool Selected = true;
    }

    public static class ProjectConfigScanner
    {
        public static List<ScanSuggestion> Scan()
        {
            var suggestions = new List<ScanSuggestion>();
            AddDirIfExists(suggestions, "scope-common", "Assets/Main/Sprites/UI/Common");
            AddDirIfExists(suggestions, "scope-common", "Assets/Sprites/UI/Common");
            AddDirIfExists(suggestions, "scope-icon", "Assets/Main/Sprites/UI/Common");
            AddDirIfExists(suggestions, "scope-module", "Assets/Main/Sprites/UI");
            AddDirIfExists(suggestions, "scope-module", "Assets/Main/UITexture");

            foreach (var guid in AssetDatabase.FindAssets("t:TMP_FontAsset"))
            {
                var path = AssetDatabase.GUIDToAssetPath(guid);
                if (string.IsNullOrEmpty(path)) continue;
                suggestions.Add(new ScanSuggestion
                {
                    Kind = "font",
                    Path = path,
                    Detail = Path.GetFileNameWithoutExtension(path)
                });
                if (suggestions.FindAll(s => s.Kind == "font").Count >= 4) break;
            }

            foreach (var guid in AssetDatabase.FindAssets("t:Prefab", new[] { "Assets" }))
            {
                var path = AssetDatabase.GUIDToAssetPath(guid);
                if (string.IsNullOrEmpty(path)) continue;
                var name = Path.GetFileNameWithoutExtension(path);
                if (name.IndexOf("Common", StringComparison.OrdinalIgnoreCase) < 0
                    && name.IndexOf("RedDot", StringComparison.OrdinalIgnoreCase) < 0)
                    continue;
                suggestions.Add(new ScanSuggestion
                {
                    Kind = "prefab",
                    Path = path,
                    Detail = name
                });
                if (suggestions.FindAll(s => s.Kind == "prefab").Count >= 12) break;
            }

            foreach (var guid in AssetDatabase.FindAssets("t:Sprite btn_", new[] { "Assets" }))
            {
                var path = AssetDatabase.GUIDToAssetPath(guid);
                var sprite = AssetDatabase.LoadAssetAtPath<Sprite>(path);
                if (sprite == null || sprite.border == Vector4.zero) continue;
                suggestions.Add(new ScanSuggestion
                {
                    Kind = "sprite",
                    Path = path,
                    Detail = Path.GetFileNameWithoutExtension(path)
                });
                if (suggestions.FindAll(s => s.Kind == "sprite").Count >= 12) break;
            }

            return suggestions;
        }

        public static void Apply(ProjectConfig config, List<ScanSuggestion> suggestions)
        {
            if (config == null || suggestions == null) return;
            if (config.assetScopes == null) config.assetScopes = new AssetScopes();
            if (config.styleTokens == null) config.styleTokens = new StyleTokens();

            foreach (var s in suggestions)
            {
                if (s == null || !s.Selected || string.IsNullOrEmpty(s.Path)) continue;
                switch (s.Kind)
                {
                    case "scope-common":
                        AddUnique(config.assetScopes.commonUiDirectories, s.Path);
                        break;
                    case "scope-icon":
                        AddUnique(config.assetScopes.commonIconDirectories, s.Path);
                        break;
                    case "scope-module":
                        AddUnique(config.assetScopes.moduleRootDirectories, s.Path);
                        break;
                    case "font":
                        if (string.IsNullOrEmpty(config.styleTokens.defaultCnFont)
                            && s.Path.IndexOf("CN", StringComparison.OrdinalIgnoreCase) >= 0)
                            config.styleTokens.defaultCnFont = s.Path;
                        else if (string.IsNullOrEmpty(config.styleTokens.defaultEnFont))
                            config.styleTokens.defaultEnFont = s.Path;
                        break;
                    case "prefab":
                        if (config.prefabMapping.Exists(p =>
                            string.Equals(p.prefabPath, s.Path, StringComparison.OrdinalIgnoreCase)))
                            break;
                        config.prefabMapping.Add(new PrefabEntry
                        {
                            role = Path.GetFileNameWithoutExtension(s.Path),
                            prefabPath = s.Path,
                            description = "Auto-scanned common prefab",
                            usageKind = "SubComponent"
                        });
                        break;
                    case "sprite":
                        if (config.spriteMapping.Exists(p =>
                            string.Equals(p.assetPath, s.Path, StringComparison.OrdinalIgnoreCase)))
                            break;
                        config.spriteMapping.Add(new SpriteEntry
                        {
                            role = Path.GetFileNameWithoutExtension(s.Path),
                            assetPath = s.Path,
                            description = "Auto-scanned sliced sprite",
                            imageType = "Sliced"
                        });
                        break;
                }
            }
        }

        private static void AddDirIfExists(List<ScanSuggestion> list, string kind, string dir)
        {
            if (!AssetDatabase.IsValidFolder(dir)) return;
            if (list.Exists(s => s.Kind == kind && s.Path == dir)) return;
            list.Add(new ScanSuggestion { Kind = kind, Path = dir, Detail = dir });
        }

        private static void AddUnique(List<string> list, string value)
        {
            if (list == null || string.IsNullOrEmpty(value)) return;
            if (!list.Exists(v => string.Equals(v, value, StringComparison.OrdinalIgnoreCase)))
                list.Add(value);
        }
    }
}
