using System;
using System.Collections.Generic;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Indey.UIPrefabBuilder.Core
{
    [Serializable]
    public class UIExecutionPlan
    {
        public const string ArchivedArguments = "{\"summary\":\"[Plan stored separately; use the current working memory.]\"}";

        public string summary = "";
        public string targetPrefabPath = "";
        public string workflowAction = "";
        public int canvasWidth;
        public int canvasHeight;
        public List<string> reusedSubPrefabs = new List<string>();
        public List<string> referencePrefabs = new List<string>();
        public List<PlanHierarchyNode> hierarchyNodes = new List<PlanHierarchyNode>();
        public List<PlanSpriteBinding> spriteBindings = new List<PlanSpriteBinding>();
        public bool locked;

        public static UIExecutionPlan FromJson(string json)
        {
            if (string.IsNullOrWhiteSpace(json)) return null;
            try
            {
                return FromToken(JObject.Parse(json));
            }
            catch (JsonException)
            {
                return null;
            }
        }

        public static UIExecutionPlan FromToken(JObject obj)
        {
            if (obj == null) return null;
            if (obj["plan"] is JObject nested) obj = nested;
            var plan = obj.ToObject<UIExecutionPlan>() ?? new UIExecutionPlan();
            if (plan.hierarchyNodes == null) plan.hierarchyNodes = new List<PlanHierarchyNode>();
            if (plan.spriteBindings == null) plan.spriteBindings = new List<PlanSpriteBinding>();
            if (plan.reusedSubPrefabs == null) plan.reusedSubPrefabs = new List<string>();
            if (plan.referencePrefabs == null) plan.referencePrefabs = new List<string>();
            // Older plans split the human-facing brief across several fixed lists.
            AppendLegacySection(plan, obj["plannedChanges"], "Planned changes");
            AppendLegacySection(plan, obj["risks"], "Risks");
            AppendLegacySection(plan, obj["openQuestions"], "Open questions");
            plan.EnsureSpriteSlots();
            return plan;
        }

        public void EnsureSpriteSlots()
        {
            foreach (var node in hierarchyNodes)
            {
                if (string.IsNullOrWhiteSpace(node?.spriteSlot) || BindingFor(node) != null) continue;
                spriteBindings.Add(new PlanSpriteBinding
                {
                    slot = node.spriteSlot, nodeName = node.name, missing = true, analysis = node.notes
                });
            }
        }

        public PlanSpriteBinding BindingFor(PlanHierarchyNode node)
        {
            if (node == null) return null;
            if (string.IsNullOrWhiteSpace(node.spriteSlot))
                return spriteBindings.Find(b => b != null && b.nodeName == node.name);
            // Multiple nodes may share a slot. A secondary icon on a prefab must not
            // replace the primary background just because their nodeName is the same.
            return spriteBindings.Find(b => b != null && b.slot == node.spriteSlot && b.nodeName == node.name)
                ?? spriteBindings.Find(b => b != null && b.slot == node.spriteSlot);
        }

        // Hierarchy edits are local to one node. Editing the binding list still
        // changes every node using that slot.
        internal PlanSpriteBinding GetNodeBindingForEdit(PlanHierarchyNode node)
        {
            var current = BindingFor(node);
            if (current != null)
            {
                var other = hierarchyNodes.Find(n => n != null && n != node && BindingFor(n) == current);
                if (other == null) return current;
                if (current.nodeName == node.name) current.nodeName = other.name;
            }

            var stem = node.name + "_sprite";
            var slot = stem;
            for (int suffix = 2; spriteBindings.Exists(b => b != null && b.slot == slot); suffix++)
                slot = stem + "_" + suffix;
            node.spriteSlot = slot;
            var binding = new PlanSpriteBinding
            {
                slot = slot, nodeName = node.name, imageType = current?.imageType ?? "Simple"
            };
            spriteBindings.Add(binding);
            return binding;
        }

        public void PrepareForBuild(Func<string, bool> hasSprite)
        {
            EnsureSpriteSlots();
            foreach (var binding in spriteBindings)
            {
                if (binding == null) continue;
                if (!binding.missing && !string.IsNullOrWhiteSpace(binding.assetPath) && hasSprite(binding.assetPath)) continue;
                if (!string.IsNullOrWhiteSpace(binding.assetPath) && string.IsNullOrWhiteSpace(binding.analysis))
                    binding.analysis = "Unavailable sprite: " + binding.assetPath;
                binding.missing = true;
                binding.assetPath = "";
                binding.imageType = "Simple";
                binding.source = "None";
            }
        }

        public bool UsesDefaultImage(string hierarchyPath)
        {
            if (!locked || string.IsNullOrEmpty(hierarchyPath)) return false;
            var name = hierarchyPath.Substring(hierarchyPath.LastIndexOf('/') + 1);
            foreach (var node in hierarchyNodes)
            {
                if (node?.name != name || BindingFor(node)?.missing != true) continue;
                var path = name;
                var parent = node.parent;
                while (!string.IsNullOrEmpty(parent) && path.Length < hierarchyPath.Length)
                {
                    path = parent + "/" + path;
                    parent = hierarchyNodes.Find(n => n != null && n.name == parent)?.parent;
                }
                if (string.IsNullOrEmpty(parent) && (path == hierarchyPath || hierarchyPath.EndsWith("/" + path, StringComparison.Ordinal)))
                    return true;
            }
            return false;
        }

        private static void AppendLegacySection(UIExecutionPlan plan, JToken items, string heading)
        {
            if (!(items is JArray list) || list.Count == 0) return;
            plan.summary += "\n\n## " + heading + "\n- " + string.Join("\n- ", list);
        }

        public string ToJson(bool indented = false)
        {
            return JsonConvert.SerializeObject(this, indented ? Formatting.Indented : Formatting.None);
        }

        public string Validate()
        {
            if (hierarchyNodes == null || hierarchyNodes.Count == 0)
                return "UIExecutionPlan is missing hierarchyNodes. Submit at least the root UI node.";
            if (hierarchyNodes.Exists(n => n == null || string.IsNullOrWhiteSpace(n.name)))
                return "Every UI node needs a name.";
            if (string.IsNullOrWhiteSpace(summary))
                return "UIExecutionPlan is missing summary (requirement understanding).";
            return null;
        }

        public string BuildCompactSummary()
        {
            var sb = new StringBuilder();
            sb.Append("UIExecutionPlan locked=").Append(locked);
            sb.Append(" nodes=").Append(hierarchyNodes?.Count ?? 0);
            sb.Append(" sprites=").Append(spriteBindings?.Count ?? 0);
            if (!string.IsNullOrEmpty(targetPrefabPath))
                sb.Append(" target=").Append(targetPrefabPath);
            if (!string.IsNullOrEmpty(summary))
            {
                sb.AppendLine();
                sb.Append(summary.Length > 240 ? summary.Substring(0, 240) + "..." : summary);
            }
            return sb.ToString();
        }

        public string BuildWorkingMemory()
        {
            var sb = new StringBuilder();
            sb.AppendLine(locked ? "[WORKING MEMORY — locked UI execution plan]" : "[WORKING MEMORY — draft UI execution plan]");
            sb.AppendLine(locked
                ? "Follow the approved brief and its acceptance checks. Keep the confirmed hierarchy and sprites. If edits conflict, ask rather than guessing."
                : "Revise this draft only. Preserve manual decisions unless the user changes them. Keep the brief and execution details consistent.");
            sb.AppendLine("Current spriteBindings override older notes, analysis and summary. Use User selections exactly. For missing=true keep a default Image (spritePath=\"\", Simple, white); no tint, substitutions, dummy text or further search. Preserve intentional solid colors on nodes without sprite slots.");
            sb.AppendLine(ToJson());
            return sb.ToString();
        }
    }

    [Serializable]
    public class PlanHierarchyNode
    {
        public string name = "";
        public string parent = "";
        public string controlType = "Image";
        public int siblingOrder;
        public string anchor = "MiddleCenter";
        public float width;
        public float height;
        public float x;
        public float y;
        public string text = "";
        public int fontSize;
        public string color = "";
        public string stylePreset = "";
        public string fontRole = "";
        public string fontAssetPath = "";
        public string fontStyle = "";
        public string alignment = "";
        public float outlineWidth;
        public string outlineColor = "";
        public bool shadow;
        public string shadowColor = "";
        public Dictionary<string, string> customFields;
        public string spriteSlot = "";
        public string notes = "";

        public bool IsTextNode()
        {
            if (!string.IsNullOrEmpty(text) || !string.IsNullOrEmpty(stylePreset)
                || !string.IsNullOrEmpty(fontRole) || !string.IsNullOrEmpty(fontAssetPath))
                return true;
            var type = controlType ?? "";
            return type.IndexOf("text", StringComparison.OrdinalIgnoreCase) >= 0
                || type.IndexOf("tmp", StringComparison.OrdinalIgnoreCase) >= 0
                || type.IndexOf("label", StringComparison.OrdinalIgnoreCase) >= 0;
        }
    }

    [Serializable]
    public class PlanSpriteBinding
    {
        public string slot = "";
        public string nodeName = "";
        public string assetPath = "";
        public string imageType = "Simple";
        public string source = "";
        public string analysis = "";
        public float confidence;
        public bool missing;
        public List<string> alternatives = new List<string>();
    }

    /// <summary>
    /// Engine-owned plan state that survives message-history trimming.
    /// </summary>
    public static class PlanWorkingMemory
    {
        public static UIExecutionPlan Current { get; private set; }
        public static bool ReviewEnabled { get; set; }
        public static string TaskAssetScope { get; set; }
        public static string ConfigDigest { get; private set; }
        public static string PrefabDigest { get; private set; }
        public static string MatchDigest { get; private set; }
        public static string PreviewDigest { get; private set; }
        private static readonly List<string> PreviewSheets = new List<string>();
        private const int MaxPreviewDigestChars = 6000;

        public static event Action PlanChanged;

        public static void Reset()
        {
            Current = null;
            ConfigDigest = null;
            PrefabDigest = null;
            MatchDigest = null;
            PreviewDigest = null;
            PreviewSheets.Clear();
            PlanChanged?.Invoke();
        }

        public static void RememberConfig(string digest)
        {
            if (!string.IsNullOrWhiteSpace(digest)) ConfigDigest = digest;
        }

        public static void RememberPrefab(string digest)
        {
            if (string.IsNullOrWhiteSpace(digest)) return;
            if (string.IsNullOrEmpty(PrefabDigest))
            {
                PrefabDigest = digest;
                return;
            }
            if (PrefabDigest.IndexOf(digest, StringComparison.Ordinal) >= 0) return;
            PrefabDigest = PrefabDigest + "\n" + digest;
            if (PrefabDigest.Length > 1800)
                PrefabDigest = PrefabDigest.Substring(PrefabDigest.Length - 1800);
        }

        public static void RememberMatch(string digest)
        {
            if (!string.IsNullOrWhiteSpace(digest)) MatchDigest = digest;
        }

        public static void RememberPreview(string digest)
        {
            if (string.IsNullOrWhiteSpace(digest)) return;
            var trimmed = digest.Trim();
            if (PreviewSheets.Contains(trimmed)) return;
            PreviewSheets.Add(trimmed);
            RebuildPreviewDigest();
        }

        private static void RebuildPreviewDigest()
        {
            while (PreviewSheets.Count > 1 && EstimatePreviewChars() > MaxPreviewDigestChars)
                PreviewSheets.RemoveAt(0);

            if (PreviewSheets.Count == 0)
            {
                PreviewDigest = null;
                return;
            }

            var sb = new StringBuilder();
            sb.AppendLine("[WORKING MEMORY — preview legends]");
            for (int i = 0; i < PreviewSheets.Count; i++)
            {
                if (PreviewSheets.Count > 1)
                    sb.Append("--- Sheet #").Append(i + 1).AppendLine(" ---");
                sb.AppendLine(PreviewSheets[i]);
            }
            PreviewDigest = sb.ToString().TrimEnd();
        }

        private static int EstimatePreviewChars()
        {
            int total = 40;
            for (int i = 0; i < PreviewSheets.Count; i++)
                total += PreviewSheets[i].Length + 20;
            return total;
        }

        public static void Set(UIExecutionPlan plan, bool locked)
        {
            Current = plan;
            if (Current != null) Current.locked = locked;
            PlanChanged?.Invoke();
        }

        public static void Restore(UIExecutionPlan plan)
        {
            Current = plan;
            PlanChanged?.Invoke();
        }

        public static string PromptBlock()
        {
            var sb = new StringBuilder();
            var measurements = DesignImageContext.BuildWorkingMemoryBlock();
            if (!string.IsNullOrEmpty(measurements)) sb.Append(measurements);
            AppendDigest(sb, ConfigDigest);
            AppendDigest(sb, PrefabDigest);
            AppendDigest(sb, MatchDigest);
            AppendDigest(sb, PreviewDigest);
            if (Current != null)
            {
                if (sb.Length > 0) sb.AppendLine();
                sb.Append(Current.BuildWorkingMemory());
            }
            return sb.Length == 0 ? null : sb.ToString();
        }

        private static void AppendDigest(StringBuilder sb, string digest)
        {
            if (string.IsNullOrWhiteSpace(digest)) return;
            if (sb.Length > 0) sb.AppendLine();
            sb.Append(digest.TrimEnd());
            sb.AppendLine();
        }
    }
}
