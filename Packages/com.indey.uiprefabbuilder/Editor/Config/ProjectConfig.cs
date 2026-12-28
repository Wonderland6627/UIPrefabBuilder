using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Indey.UIPrefabBuilder.Core;
using Indey.UIPrefabBuilder.Indexing;
using Indey.UIPrefabBuilder.Logging;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;

namespace Indey.UIPrefabBuilder.Config
{
    [Serializable]
    public class ProjectConfig
    {
        private static ProjectConfigUndoHost _undoHost;
        private static bool _loaded;
        private static bool _hasConfigFile;
        private static string _savedSnapshotJson = "";

        public BasicInfo basicInfo = new BasicInfo();
        public List<SpriteEntry> spriteMapping = new List<SpriteEntry>();
        public List<PrefabEntry> prefabMapping = new List<PrefabEntry>();
        public ComponentOverrides componentOverrides = new ComponentOverrides();
        public TypographyConfig typography = new TypographyConfig();
        public List<string> rules = new List<string>();
        public IndexingConfig indexingConfig = new IndexingConfig();
        public List<AssetDirectoryEntry> assetDirectories = new List<AssetDirectoryEntry>();
        public List<string> referencePrefabs = new List<string>();

        public static string ConfigPath
        {
            get
            {
                var projectRoot = Path.GetDirectoryName(Application.dataPath);
                return Path.Combine(projectRoot, "ProjectSettings", "UIPrefabBuilderConfig.json");
            }
        }

        public static bool HasConfigFile
        {
            get
            {
                if (!_loaded) Load();
                return _hasConfigFile;
            }
        }

        public static ProjectConfig Current
        {
            get
            {
                if (!_loaded) Load();
                return EnsureUndoHost().config;
            }
        }

        private static ProjectConfigUndoHost EnsureUndoHost()
        {
            if (_undoHost == null)
            {
                _undoHost = ScriptableObject.CreateInstance<ProjectConfigUndoHost>();
                _undoHost.hideFlags = HideFlags.HideAndDontSave;
            }
            if (_undoHost.config == null)
                _undoHost.config = new ProjectConfig();
            return _undoHost;
        }

        public static void Load()
        {
            _loaded = true;
            var host = EnsureUndoHost();
            var path = ConfigPath;
            if (!File.Exists(path))
            {
                _hasConfigFile = false;
                host.config = new ProjectConfig();
                _savedSnapshotJson = SerializeSnapshot(host.config);
                return;
            }

            _hasConfigFile = true;
            try
            {
                var json = File.ReadAllText(path, Encoding.UTF8);
                host.config = DeserializeAndMigrate(json);
                _savedSnapshotJson = SerializeSnapshot(host.config);
                ConsoleLogger.LogVolatile("[ProjectConfig] Loaded from " + path);
            }
            catch (Exception e)
            {
                ConsoleLogger.Warning($"[ProjectConfig] Failed to load: {e.Message}");
                host.config = new ProjectConfig();
                _savedSnapshotJson = SerializeSnapshot(host.config);
            }
        }

        public static void Reload()
        {
            _loaded = false;
            if (_undoHost != null)
                Undo.ClearUndo(_undoHost);
            Load();
        }

        public static void Save() => SaveInternal(log: true, normalize: true);

        /// <summary>
        /// Autosave path: writes without normalizing (so in-progress blank rows survive)
        /// and without logging (called on nearly every edit).
        /// </summary>
        public static void SaveQuiet() => SaveInternal(log: false, normalize: false);

        private static void SaveInternal(bool log, bool normalize)
        {
            var cfg = Current;
            if (cfg == null) return;
            try
            {
                if (normalize) Normalize(cfg);
                var dir = Path.GetDirectoryName(ConfigPath);
                if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
                var json = JsonConvert.SerializeObject(cfg, Formatting.Indented);
                File.WriteAllText(ConfigPath, json, Encoding.UTF8);
                _hasConfigFile = true;
                _savedSnapshotJson = SerializeSnapshot(cfg);
                if (log) ConsoleLogger.Log("[ProjectConfig] Saved to " + ConfigPath);
            }
            catch (Exception e)
            {
                ConsoleLogger.Error($"[ProjectConfig] Failed to save: {e.Message}");
            }
        }

        public static void RecordUndo(string actionName)
        {
            if (!_loaded) Load();
            var host = EnsureUndoHost();
            Undo.RecordObject(host, string.IsNullOrEmpty(actionName) ? "Edit Project Config" : actionName);
        }

        public static bool IsModifiedFromDisk()
        {
            if (!_loaded) Load();
            if (!_hasConfigFile) return false;
            return !string.Equals(SerializeSnapshot(EnsureUndoHost().config), _savedSnapshotJson, StringComparison.Ordinal);
        }

        private static string SerializeSnapshot(ProjectConfig cfg)
        {
            if (cfg == null) return "";
            return JsonConvert.SerializeObject(cfg, Formatting.None);
        }

        private static ProjectConfig DeserializeAndMigrate(string json)
        {
            var cfg = JsonConvert.DeserializeObject<ProjectConfig>(json) ?? new ProjectConfig();
            try
            {
                var root = JObject.Parse(json);
                MigrateLegacyAssetDirectories(cfg, root);
            }
            catch (Exception e)
            {
                ConsoleLogger.Warning($"[ProjectConfig] Legacy directory migration skipped: {e.Message}");
            }
            Normalize(cfg);
            return cfg;
        }

        /// <summary>
        /// Merge legacy <c>assetScopes</c> and <c>indexingConfig.indexDirectories</c> into
        /// <see cref="assetDirectories"/>. More specific roles win when the same path appears twice.
        /// </summary>
        private static void MigrateLegacyAssetDirectories(ProjectConfig cfg, JObject root)
        {
            if (cfg == null || root == null) return;
            if (cfg.assetDirectories == null) cfg.assetDirectories = new List<AssetDirectoryEntry>();

            var merged = new Dictionary<string, AssetDirectoryRole>(StringComparer.OrdinalIgnoreCase);

            void Consider(string path, AssetDirectoryRole role)
            {
                var normalized = NormalizeAssetPath(path);
                if (string.IsNullOrEmpty(normalized)) return;
                if (!merged.TryGetValue(normalized, out var existing)
                    || RoleSpecificity(role) > RoleSpecificity(existing))
                    merged[normalized] = role;
            }

            foreach (var entry in cfg.assetDirectories)
            {
                if (entry == null) continue;
                Consider(entry.path, entry.role);
            }

            if (root["assetScopes"] is JObject scopes)
            {
                AddPathArray(scopes["commonUiDirectories"], AssetDirectoryRole.CommonUI, Consider);
                AddPathArray(scopes["commonIconDirectories"], AssetDirectoryRole.CommonIcon, Consider);
                AddPathArray(scopes["moduleRootDirectories"], AssetDirectoryRole.ModuleRoot, Consider);
            }

            if (root["indexingConfig"] is JObject indexing)
                AddPathArray(indexing["indexDirectories"], AssetDirectoryRole.General, Consider);

            var rebuilt = new List<AssetDirectoryEntry>(merged.Count);
            foreach (var pair in merged)
            {
                rebuilt.Add(new AssetDirectoryEntry { path = pair.Key, role = pair.Value });
            }
            cfg.assetDirectories = rebuilt;
        }

        private static void AddPathArray(JToken token, AssetDirectoryRole role, Action<string, AssetDirectoryRole> consider)
        {
            if (!(token is JArray arr)) return;
            foreach (var item in arr)
                consider(item?.ToString(), role);
        }

        private static int RoleSpecificity(AssetDirectoryRole role)
        {
            switch (role)
            {
                case AssetDirectoryRole.CommonUI: return 4;
                case AssetDirectoryRole.CommonIcon: return 3;
                case AssetDirectoryRole.ModuleRoot: return 2;
                default: return 1;
            }
        }

        private static void Normalize(ProjectConfig cfg)
        {
            if (cfg == null) return;
            if (cfg.basicInfo == null) cfg.basicInfo = new BasicInfo();
            if (cfg.spriteMapping == null) cfg.spriteMapping = new List<SpriteEntry>();
            if (cfg.prefabMapping == null) cfg.prefabMapping = new List<PrefabEntry>();
            if (cfg.componentOverrides == null) cfg.componentOverrides = new ComponentOverrides();
            if (cfg.typography == null) cfg.typography = new TypographyConfig();
            cfg.typography.Normalize();
            if (cfg.rules == null) cfg.rules = new List<string>();
            if (cfg.indexingConfig == null) cfg.indexingConfig = new IndexingConfig();
            if (cfg.assetDirectories == null) cfg.assetDirectories = new List<AssetDirectoryEntry>();
            if (cfg.referencePrefabs == null) cfg.referencePrefabs = new List<string>();
            cfg.referencePrefabs = SanitizePathList(cfg.referencePrefabs);
            cfg.assetDirectories = SanitizeAssetDirectories(cfg.assetDirectories);
        }

        private static List<AssetDirectoryEntry> SanitizeAssetDirectories(List<AssetDirectoryEntry> entries)
        {
            var cleaned = new List<AssetDirectoryEntry>();
            if (entries == null) return cleaned;
            var indexByPath = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in entries)
            {
                if (entry == null) continue;
                var path = NormalizeAssetPath(entry.path);
                if (string.IsNullOrEmpty(path)) continue;
                if (indexByPath.TryGetValue(path, out var existingIndex))
                {
                    if (RoleSpecificity(entry.role) > RoleSpecificity(cleaned[existingIndex].role))
                        cleaned[existingIndex].role = entry.role;
                    continue;
                }
                indexByPath[path] = cleaned.Count;
                cleaned.Add(new AssetDirectoryEntry { path = path, role = entry.role });
            }
            return cleaned;
        }

        private static List<string> SanitizePathList(List<string> paths)
        {
            var cleaned = new List<string>();
            if (paths == null) return cleaned;
            foreach (var path in paths)
            {
                if (string.IsNullOrWhiteSpace(path)) continue;
                var trimmed = path.Trim();
                if (cleaned.Exists(v => string.Equals(v, trimmed, StringComparison.OrdinalIgnoreCase)))
                    continue;
                cleaned.Add(trimmed);
            }
            return cleaned;
        }

        public bool HasAnyConfig()
        {
            return spriteMapping.Count > 0
                || prefabMapping.Count > 0
                || componentOverrides.HasOverrides()
                || (typography != null && typography.HasAny())
                || rules.Count > 0
                || !string.IsNullOrEmpty(basicInfo.projectNotes)
                || (assetDirectories != null && assetDirectories.Count > 0)
                || HasReferencePrefabs();
        }

        public List<string> GetAssetDirectoryPaths()
        {
            var paths = new List<string>();
            if (assetDirectories == null) return paths;
            foreach (var entry in assetDirectories)
            {
                if (entry == null) continue;
                var path = NormalizeAssetPath(entry.path);
                if (string.IsNullOrEmpty(path)) continue;
                if (paths.Exists(v => string.Equals(v, path, StringComparison.OrdinalIgnoreCase)))
                    continue;
                paths.Add(path);
            }
            return paths;
        }

        public List<string> GetAssetDirectoriesByRole(AssetDirectoryRole role)
        {
            var paths = new List<string>();
            if (assetDirectories == null) return paths;
            foreach (var entry in assetDirectories)
            {
                if (entry == null || entry.role != role) continue;
                var path = NormalizeAssetPath(entry.path);
                if (string.IsNullOrEmpty(path)) continue;
                if (paths.Exists(v => string.Equals(v, path, StringComparison.OrdinalIgnoreCase)))
                    continue;
                paths.Add(path);
            }
            return paths;
        }

        public AssetDirectoryEntry FindBestAssetDirectory(string assetPath)
        {
            if (assetDirectories == null || string.IsNullOrEmpty(assetPath)) return null;
            var normalized = NormalizeAssetPath(assetPath);
            AssetDirectoryEntry best = null;
            int bestLen = -1;
            foreach (var entry in assetDirectories)
            {
                if (entry == null) continue;
                var dir = NormalizeAssetPath(entry.path);
                if (string.IsNullOrEmpty(dir)) continue;
                if (!normalized.StartsWith(dir, StringComparison.OrdinalIgnoreCase)) continue;
                if (dir.Length <= bestLen) continue;
                best = entry;
                bestLen = dir.Length;
            }
            return best;
        }

        public string BuildPromptSection()
        {
            var sb = new StringBuilder();
            sb.AppendLine("## PROJECT CONFIGURATION (MUST FOLLOW)");
            sb.AppendLine();

            // Basic Info
            sb.AppendLine("### Design Basics");
            sb.AppendLine($"- Orientation: {basicInfo.orientation}");
            sb.AppendLine($"- Design Resolution: {basicInfo.designWidth}x{basicInfo.designHeight}");
            sb.AppendLine($"- CanvasScaler Screen Match Mode: {basicInfo.screenMatchMode}");
            if (basicInfo.screenMatchMode == BasicInfo.CanvasMatchMode.MatchWidthOrHeight)
                sb.AppendLine($"- CanvasScaler matchWidthOrHeight: {basicInfo.canvasMatchMode}");
            if (!string.IsNullOrEmpty(basicInfo.projectNotes))
                sb.AppendLine($"- Project Notes: {basicInfo.projectNotes}");
            sb.AppendLine();

            // Sprite Mapping
            var validSprites = spriteMapping.FindAll(e => !string.IsNullOrEmpty(e.role) && !string.IsNullOrEmpty(e.assetPath));
            if (validSprites.Count > 0)
            {
                sb.AppendLine("### Sprite Mapping (USE THESE instead of searching)");
                sb.AppendLine("When building UI, ALWAYS check this mapping first. Use the specified asset path directly instead of calling search_assets.");
                sb.AppendLine("These mappings cover common UI roles — if the design has an element matching a role below, use the mapped asset directly.");
                foreach (var entry in validSprites)
                {
                    sb.Append($"- {entry.role} → {entry.assetPath}");
                    if (!string.IsNullOrEmpty(entry.description))
                        sb.Append($" ({entry.description})");
                    if (!string.IsNullOrEmpty(entry.imageType))
                        sb.Append($" [Image.Type={entry.imageType}]");
                    sb.AppendLine();
                }
                sb.AppendLine();
            }

            // Prefab Mapping
            if (prefabMapping.Count > 0)
            {
                sb.AppendLine("### Prefab Mapping (INSTANTIATE instead of creating from scratch)");
                sb.AppendLine("All entries below are reusable sub-component prefabs. When encountering these UI elements, use `instantiate_prefab` with the specified path instead of building from scratch (allowed in New mode too).");
                foreach (var entry in prefabMapping)
                {
                    sb.Append($"- {entry.role} → {entry.prefabPath}");
                    if (!string.IsNullOrEmpty(entry.description))
                        sb.Append($" ({entry.description})");
                    sb.AppendLine();
                }
                sb.AppendLine();
            }

            var hasDirectories = assetDirectories != null && assetDirectories.Exists(e => e != null && !string.IsNullOrWhiteSpace(e.path));
            var taskScope = PlanWorkingMemory.TaskAssetScope;
            if (hasDirectories || !string.IsNullOrEmpty(taskScope))
            {
                sb.AppendLine("### Asset Directories (search these first)");
                if (hasDirectories)
                {
                    AppendScopeList(sb, "Common UI", GetAssetDirectoriesByRole(AssetDirectoryRole.CommonUI));
                    AppendScopeList(sb, "Common Icons", GetAssetDirectoriesByRole(AssetDirectoryRole.CommonIcon));
                    AppendScopeList(sb, "Module Roots", GetAssetDirectoriesByRole(AssetDirectoryRole.ModuleRoot));
                    AppendScopeList(sb, "General", GetAssetDirectoriesByRole(AssetDirectoryRole.General));
                }
                if (!string.IsNullOrEmpty(taskScope))
                    sb.AppendLine("- This task's module directory: " + taskScope);
                sb.AppendLine();
            }

            if (HasReferencePrefabs())
            {
                sb.AppendLine("### Reference Prefabs (match this project's visual language)");
                foreach (var path in referencePrefabs)
                {
                    if (!string.IsNullOrWhiteSpace(path))
                        sb.AppendLine("- " + path);
                }
                sb.AppendLine("Call inspect_prefab_summary on these during planning.");
                sb.AppendLine();
            }

            // Component Overrides
            if (componentOverrides.HasOverrides())
            {
                sb.AppendLine("### Component Overrides (USE THESE component types)");
                if (!string.IsNullOrEmpty(componentOverrides.textComponent))
                    sb.AppendLine($"- When creating Text, use component type: {componentOverrides.textComponent} (NOT UnityEngine.UI.Text)");
                if (!string.IsNullOrEmpty(componentOverrides.buttonComponent))
                    sb.AppendLine($"- When creating Button, use component type: {componentOverrides.buttonComponent} (NOT UnityEngine.UI.Button)");
                if (!string.IsNullOrEmpty(componentOverrides.imageComponent))
                    sb.AppendLine($"- When creating Image, use component type: {componentOverrides.imageComponent} (NOT UnityEngine.UI.Image)");
                if (!string.IsNullOrEmpty(componentOverrides.inputFieldComponent))
                    sb.AppendLine($"- When creating InputField, use component type: {componentOverrides.inputFieldComponent} (NOT UnityEngine.UI.InputField)");
                foreach (var c in componentOverrides.customComponents)
                {
                    sb.Append($"- {c.role}: use component type {c.typeName}");
                    if (!string.IsNullOrEmpty(c.description))
                        sb.Append($" ({c.description})");
                    sb.AppendLine();
                }
                sb.AppendLine();
            }

            // Typography
            if (typography != null && typography.HasAny())
                typography.AppendPromptSection(sb);

            // Rules
            var activeRules = GetActiveRules();
            if (activeRules.Count > 0)
            {
                sb.AppendLine("### PROJECT RULES (MUST FOLLOW — these are user-defined conventions for this project)");
                sb.AppendLine("PRIORITY: these rules OVERRIDE `map_design_rect` sizes and any later visual polish.");
                sb.AppendLine("If a rule specifies an exact width / height / font size, create the element with those values and do NOT change them in a later `set_rect_transform(_batch)` / `set_text_properties(_batch)` call to 'match the screenshot' — only reposition.");
                sb.AppendLine("Before your final verdict, re-read these rules and confirm every value they mandate is still what the scene has.");
                for (int i = 0; i < activeRules.Count; i++)
                {
                    sb.AppendLine($"- {activeRules[i]}");
                }
                sb.AppendLine();
            }

            return sb.ToString();
        }

        public List<string> GetActiveRules()
            => rules.FindAll(r => !string.IsNullOrWhiteSpace(r));

        /// <summary>Plain text of active rules for session logs / post-mortems.</summary>
        public string BuildRulesLogText()
        {
            var active = GetActiveRules();
            if (active.Count == 0) return "(none)";
            var sb = new StringBuilder();
            for (int i = 0; i < active.Count; i++)
            {
                if (i > 0) sb.AppendLine().AppendLine();
                sb.Append(active[i].Trim());
            }
            return sb.ToString();
        }

        public string BuildConfigSummaryJson()
        {
            var obj = new Newtonsoft.Json.Linq.JObject
            {
                ["basicInfo"] = new Newtonsoft.Json.Linq.JObject
                {
                    ["orientation"] = basicInfo.orientation.ToString(),
                    ["designResolution"] = $"{basicInfo.designWidth}x{basicInfo.designHeight}",
                    ["screenMatchMode"] = basicInfo.screenMatchMode.ToString(),
                    ["canvasMatchMode"] = basicInfo.canvasMatchMode,
                    ["projectNotes"] = basicInfo.projectNotes ?? ""
                }
            };

            var sprites = new Newtonsoft.Json.Linq.JArray();
            foreach (var s in spriteMapping)
            {
                sprites.Add(new Newtonsoft.Json.Linq.JObject
                {
                    ["role"] = s.role,
                    ["assetPath"] = s.assetPath,
                    ["description"] = s.description ?? "",
                    ["imageType"] = s.imageType ?? "Simple"
                });
            }
            obj["spriteMapping"] = sprites;

            var prefabs = new Newtonsoft.Json.Linq.JArray();
            foreach (var p in prefabMapping)
            {
                prefabs.Add(new Newtonsoft.Json.Linq.JObject
                {
                    ["role"] = p.role,
                    ["prefabPath"] = p.prefabPath,
                    ["description"] = p.description ?? ""
                });
            }
            obj["prefabMapping"] = prefabs;

            var overrides = new Newtonsoft.Json.Linq.JObject();
            if (!string.IsNullOrEmpty(componentOverrides.textComponent))
                overrides["text"] = componentOverrides.textComponent;
            if (!string.IsNullOrEmpty(componentOverrides.buttonComponent))
                overrides["button"] = componentOverrides.buttonComponent;
            if (!string.IsNullOrEmpty(componentOverrides.imageComponent))
                overrides["image"] = componentOverrides.imageComponent;
            if (!string.IsNullOrEmpty(componentOverrides.inputFieldComponent))
                overrides["inputField"] = componentOverrides.inputFieldComponent;
            obj["componentOverrides"] = overrides;
            obj["typography"] = typography != null ? typography.ToSummaryJson() : new JObject();

            var rulesArr = new Newtonsoft.Json.Linq.JArray();
            foreach (var r in rules)
                rulesArr.Add(r);
            obj["rules"] = rulesArr;

            var dirs = new Newtonsoft.Json.Linq.JArray();
            if (assetDirectories != null)
            {
                foreach (var entry in assetDirectories)
                {
                    if (entry == null || string.IsNullOrWhiteSpace(entry.path)) continue;
                    dirs.Add(new Newtonsoft.Json.Linq.JObject
                    {
                        ["path"] = NormalizeAssetPath(entry.path),
                        ["role"] = entry.role.ToString()
                    });
                }
            }
            obj["assetDirectories"] = dirs;
            obj["referencePrefabs"] = new Newtonsoft.Json.Linq.JArray(SanitizePathList(referencePrefabs));

            return obj.ToString();
        }

        private bool HasReferencePrefabs()
        {
            if (referencePrefabs == null) return false;
            foreach (var path in referencePrefabs)
            {
                if (!string.IsNullOrWhiteSpace(path)) return true;
            }
            return false;
        }

        public bool IsSubComponentPrefab(string path)
        {
            if (string.IsNullOrEmpty(path) || prefabMapping == null) return false;
            foreach (var entry in prefabMapping)
            {
                if (entry == null || string.IsNullOrEmpty(entry.prefabPath)) continue;
                if (string.Equals(NormalizeAssetPath(entry.prefabPath), NormalizeAssetPath(path), StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        internal static string NormalizeAssetPath(string path)
        {
            return (path ?? "").Replace('\\', '/').Trim();
        }

        private static void AppendScopeList(StringBuilder sb, string label, List<string> dirs)
        {
            if (dirs == null || dirs.Count == 0) return;
            sb.Append("- ").Append(label).Append(": ");
            sb.AppendLine(string.Join(", ", dirs));
        }
    }

    [Serializable]
    public class BasicInfo
    {
        public ScreenOrientation orientation = ScreenOrientation.Landscape;
        public int designWidth = 1920;
        public int designHeight = 1080;
        public CanvasMatchMode screenMatchMode = CanvasMatchMode.MatchWidthOrHeight;
        public float canvasMatchMode = 0.5f;
        public string projectNotes = "";

        public enum ScreenOrientation { Landscape, Portrait }
        public enum CanvasMatchMode { MatchWidthOrHeight, Expand, Shrink }
    }

    [Serializable]
    public class SpriteEntry
    {
        public string role = "";
        public string assetPath = "";
        public string description = "";
        public string imageType = "Simple";
    }

    [Serializable]
    public class PrefabEntry
    {
        public string role = "";
        public string prefabPath = "";
        public string description = "";
    }

    public enum AssetDirectoryRole
    {
        General = 0,
        CommonUI = 1,
        CommonIcon = 2,
        ModuleRoot = 3
    }

    [Serializable]
    public class AssetDirectoryEntry
    {
        public string path = "";
        public AssetDirectoryRole role = AssetDirectoryRole.General;
    }

    [Serializable]
    public class ComponentOverrides
    {
        public string textComponent = "";
        public string buttonComponent = "";
        public string imageComponent = "";
        public string inputFieldComponent = "";
        public List<CustomComponentEntry> customComponents = new List<CustomComponentEntry>();

        public bool HasOverrides()
        {
            return !string.IsNullOrEmpty(textComponent)
                || !string.IsNullOrEmpty(buttonComponent)
                || !string.IsNullOrEmpty(imageComponent)
                || !string.IsNullOrEmpty(inputFieldComponent)
                || customComponents.Count > 0;
        }
    }

    [Serializable]
    public class CustomComponentEntry
    {
        public string role = "";
        public string typeName = "";
        public string description = "";
    }

    [Serializable]
    public class TypographyConfig
    {
        public bool manageMaterialByComponent;
        public List<FontRoleEntry> fontMapping = new List<FontRoleEntry>();
        public List<TextStylePreset> stylePresets = new List<TextStylePreset>();

        public void Normalize()
        {
            if (fontMapping == null) fontMapping = new List<FontRoleEntry>();
            if (stylePresets == null) stylePresets = new List<TextStylePreset>();
            for (int i = 0; i < stylePresets.Count; i++)
            {
                if (stylePresets[i] == null) continue;
                if (stylePresets[i].customFields == null)
                    stylePresets[i].customFields = new List<SerializedFieldEntry>();
            }
        }

        public bool HasAny()
        {
            if (manageMaterialByComponent) return true;
            if (fontMapping != null && fontMapping.Exists(e => e != null && !string.IsNullOrWhiteSpace(e.role) && !string.IsNullOrWhiteSpace(e.fontAssetPath)))
                return true;
            if (stylePresets != null && stylePresets.Exists(p => p != null && !string.IsNullOrWhiteSpace(p.name)))
                return true;
            return false;
        }

        public string FindFontAssetPath(string role)
        {
            if (string.IsNullOrWhiteSpace(role) || fontMapping == null) return null;
            var trimmed = role.Trim();
            foreach (var entry in fontMapping)
            {
                if (entry == null || string.IsNullOrWhiteSpace(entry.role) || string.IsNullOrWhiteSpace(entry.fontAssetPath))
                    continue;
                if (string.Equals(entry.role.Trim(), trimmed, StringComparison.OrdinalIgnoreCase))
                    return ProjectConfig.NormalizeAssetPath(entry.fontAssetPath);
            }
            return null;
        }

        public TextStylePreset FindStylePreset(string name)
        {
            if (string.IsNullOrWhiteSpace(name) || stylePresets == null) return null;
            var trimmed = name.Trim();
            foreach (var preset in stylePresets)
            {
                if (preset == null || string.IsNullOrWhiteSpace(preset.name)) continue;
                if (string.Equals(preset.name.Trim(), trimmed, StringComparison.OrdinalIgnoreCase))
                    return preset;
            }
            return null;
        }

        public void AppendPromptSection(StringBuilder sb)
        {
            sb.AppendLine("### Typography & Text Styles (MUST FOLLOW)");
            if (manageMaterialByComponent)
                sb.AppendLine("- Material Management: Text outline/shadow materials are managed by the text component itself. Do NOT pass `outlineWidth`/`outlineR/G/B/A` or manually edit `fontMaterial`; use `stylePreset` or `customFields` in `set_text_properties(_batch)`.");

            var validFonts = fontMapping != null
                ? fontMapping.FindAll(e => e != null && !string.IsNullOrWhiteSpace(e.role) && !string.IsNullOrWhiteSpace(e.fontAssetPath))
                : null;
            if (validFonts != null && validFonts.Count > 0)
            {
                sb.AppendLine("- Font Mapping (pass `fontRole` in `set_text_properties(_batch)`):");
                foreach (var entry in validFonts)
                {
                    sb.Append($"  - `{entry.role}` → {ProjectConfig.NormalizeAssetPath(entry.fontAssetPath)}");
                    if (!string.IsNullOrWhiteSpace(entry.description))
                        sb.Append($" ({entry.description})");
                    sb.AppendLine();
                }
            }

            var validPresets = stylePresets != null
                ? stylePresets.FindAll(p => p != null && !string.IsNullOrWhiteSpace(p.name))
                : null;
            if (validPresets != null && validPresets.Count > 0)
            {
                sb.AppendLine("- Style Presets (pass `stylePreset` in `set_text_properties(_batch)`; explicit args override preset defaults):");
                foreach (var preset in validPresets)
                {
                    sb.Append($"  - `{preset.name}`");
                    if (!string.IsNullOrWhiteSpace(preset.usage))
                        sb.Append($" ({preset.usage})");
                    var details = BuildPresetDetailList(preset);
                    if (details.Count > 0)
                        sb.Append(": ").Append(string.Join(", ", details));
                    sb.AppendLine();
                }
            }
            sb.AppendLine();
        }

        private static List<string> BuildPresetDetailList(TextStylePreset preset)
        {
            var list = new List<string>();
            if (!string.IsNullOrWhiteSpace(preset.fontRole)) list.Add($"fontRole={preset.fontRole}");
            if (preset.fontSize > 0f) list.Add($"fontSize={preset.fontSize:0.##}");
            if (!string.IsNullOrWhiteSpace(preset.colorHex)) list.Add($"color={preset.colorHex}");
            if (!string.IsNullOrWhiteSpace(preset.fontStyle)) list.Add($"fontStyle={preset.fontStyle}");
            if (preset.autoSizing != 0)
            {
                var range = preset.autoSizing > 0 && (preset.fontSizeMin > 0f || preset.fontSizeMax > 0f)
                    ? $"({preset.fontSizeMin:0.##}-{preset.fontSizeMax:0.##})"
                    : "";
                list.Add($"autoSize={(preset.autoSizing > 0 ? "true" : "false")}{range}");
            }
            if (preset.outlineWidth > 0f)
                list.Add(string.IsNullOrWhiteSpace(preset.outlineColor)
                    ? $"outline={preset.outlineWidth:0.##}"
                    : $"outline={preset.outlineWidth:0.##} {preset.outlineColor}");
            if (preset.shadow)
                list.Add(string.IsNullOrWhiteSpace(preset.shadowColor) ? "shadow=true" : $"shadow={preset.shadowColor}");
            if (preset.customFields != null && preset.customFields.Count > 0)
            {
                var cfParts = new List<string>();
                foreach (var cf in preset.customFields)
                {
                    if (cf == null || string.IsNullOrWhiteSpace(cf.key)) continue;
                    cfParts.Add($"{cf.key}={cf.value}");
                }
                if (cfParts.Count > 0)
                    list.Add($"customFields={{{string.Join(", ", cfParts)}}}");
            }
            return list;
        }

        public JObject ToSummaryJson()
        {
            var obj = new JObject
            {
                ["manageMaterialByComponent"] = manageMaterialByComponent
            };

            var fontsArr = new JArray();
            if (fontMapping != null)
            {
                foreach (var f in fontMapping)
                {
                    if (f == null || string.IsNullOrWhiteSpace(f.role)) continue;
                    fontsArr.Add(new JObject
                    {
                        ["role"] = f.role,
                        ["fontAssetPath"] = ProjectConfig.NormalizeAssetPath(f.fontAssetPath),
                        ["description"] = f.description ?? ""
                    });
                }
            }
            obj["fontMapping"] = fontsArr;

            var presetsArr = new JArray();
            if (stylePresets != null)
            {
                foreach (var p in stylePresets)
                {
                    if (p == null || string.IsNullOrWhiteSpace(p.name)) continue;
                    var pObj = new JObject
                    {
                        ["name"] = p.name,
                        ["usage"] = p.usage ?? "",
                        ["fontRole"] = p.fontRole ?? ""
                    };
                    if (p.fontSize > 0f) pObj["fontSize"] = p.fontSize;
                    if (!string.IsNullOrWhiteSpace(p.colorHex)) pObj["colorHex"] = p.colorHex;
                    if (!string.IsNullOrWhiteSpace(p.fontStyle)) pObj["fontStyle"] = p.fontStyle;
                    if (p.autoSizing != 0) pObj["enableAutoSizing"] = p.autoSizing > 0;
                    if (p.fontSizeMin > 0f) pObj["fontSizeMin"] = p.fontSizeMin;
                    if (p.fontSizeMax > 0f) pObj["fontSizeMax"] = p.fontSizeMax;
                    if (p.outlineWidth > 0f) pObj["outlineWidth"] = p.outlineWidth;
                    if (!string.IsNullOrWhiteSpace(p.outlineColor)) pObj["outlineColor"] = p.outlineColor;
                    if (p.shadow) pObj["shadow"] = true;
                    if (!string.IsNullOrWhiteSpace(p.shadowColor)) pObj["shadowColor"] = p.shadowColor;
                    if (p.customFields != null && p.customFields.Count > 0)
                    {
                        var cfObj = new JObject();
                        foreach (var cf in p.customFields)
                        {
                            if (cf == null || string.IsNullOrWhiteSpace(cf.key)) continue;
                            cfObj[cf.key] = cf.value ?? "";
                        }
                        if (cfObj.Count > 0) pObj["customFields"] = cfObj;
                    }
                    presetsArr.Add(pObj);
                }
            }
            obj["stylePresets"] = presetsArr;
            return obj;
        }
    }

    [Serializable]
    public class FontRoleEntry
    {
        public string role = "";
        public string fontAssetPath = "";
        public string description = "";
    }

    [Serializable]
    public class TextStylePreset
    {
        public string name = "";
        public string usage = "";
        public string fontRole = "";
        public float fontSize;
        public string colorHex = "";
        public string fontStyle = "";
        /// <summary>0 = unspecified, 1 = enabled, -1 = disabled (Unity-serializable tri-state).</summary>
        public int autoSizing;
        public float fontSizeMin;
        public float fontSizeMax;
        public float outlineWidth;
        public string outlineColor = "";
        public bool shadow;
        public string shadowColor = "";
        public List<SerializedFieldEntry> customFields = new List<SerializedFieldEntry>();
    }

    [Serializable]
    public class SerializedFieldEntry
    {
        public string key = "";
        public string value = "";
    }

    internal sealed class ProjectConfigUndoHost : ScriptableObject
    {
        public ProjectConfig config = new ProjectConfig();
    }
}
