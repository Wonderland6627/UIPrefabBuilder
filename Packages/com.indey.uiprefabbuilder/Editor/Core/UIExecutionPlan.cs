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
        public string summary = "";
        public string targetPrefabPath = "";
        public string workflowAction = "";
        public List<string> reusedSubPrefabs = new List<string>();
        public List<string> referencePrefabs = new List<string>();
        public List<PlanHierarchyNode> hierarchyNodes = new List<PlanHierarchyNode>();
        public List<PlanSpriteBinding> spriteBindings = new List<PlanSpriteBinding>();
        public List<string> plannedChanges = new List<string>();
        public List<string> risks = new List<string>();
        public List<string> openQuestions = new List<string>();
        public bool locked;

        public static UIExecutionPlan FromJson(string json)
        {
            if (string.IsNullOrWhiteSpace(json)) return null;
            try
            {
                var plan = JsonConvert.DeserializeObject<UIExecutionPlan>(json);
                return plan ?? new UIExecutionPlan();
            }
            catch
            {
                try
                {
                    return FromToken(JObject.Parse(json));
                }
                catch
                {
                    return null;
                }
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
            if (plan.plannedChanges == null) plan.plannedChanges = new List<string>();
            if (plan.risks == null) plan.risks = new List<string>();
            if (plan.openQuestions == null) plan.openQuestions = new List<string>();
            return plan;
        }

        public string ToJson(bool indented = false)
        {
            return JsonConvert.SerializeObject(this, indented ? Formatting.Indented : Formatting.None);
        }

        public string Validate()
        {
            if (hierarchyNodes == null || hierarchyNodes.Count == 0)
                return "UIExecutionPlan is missing hierarchyNodes. Submit at least the root UI node.";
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
            sb.AppendLine("[WORKING MEMORY — locked UI execution plan]");
            sb.AppendLine("Follow this plan. Do not rebuild a different hierarchy or swap sprites the user already confirmed.");
            sb.AppendLine(ToJson(true));
            return sb.ToString();
        }

        public string DiffAgainst(UIExecutionPlan previous)
        {
            if (previous == null) return "User confirmed the plan without a prior version.";
            var sb = new StringBuilder();
            if (!string.Equals(previous.targetPrefabPath, targetPrefabPath, StringComparison.OrdinalIgnoreCase))
                sb.AppendLine($"targetPrefabPath: '{previous.targetPrefabPath}' -> '{targetPrefabPath}'");
            int prevSprites = previous.spriteBindings?.Count ?? 0;
            int nowSprites = spriteBindings?.Count ?? 0;
            var max = Math.Max(prevSprites, nowSprites);
            for (int i = 0; i < max; i++)
            {
                var a = i < prevSprites ? previous.spriteBindings[i] : null;
                var b = i < nowSprites ? spriteBindings[i] : null;
                var slot = b?.slot ?? a?.slot ?? ("#" + i);
                var oldPath = a?.assetPath ?? "";
                var newPath = b?.assetPath ?? "";
                if (!string.Equals(oldPath, newPath, StringComparison.OrdinalIgnoreCase))
                    sb.AppendLine($"sprite '{slot}': '{oldPath}' -> '{newPath}'");
            }
            return sb.Length == 0 ? "No manual plan edits." : sb.ToString().TrimEnd();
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
        public string spriteSlot = "";
        public string notes = "";
    }

    [Serializable]
    public class PlanSpriteBinding
    {
        public string slot = "";
        public string nodeName = "";
        public string assetPath = "";
        public string imageType = "Simple";
        public string source = "";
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

        public static event Action PlanChanged;

        public static void Reset()
        {
            Current = null;
            ConfigDigest = null;
            PrefabDigest = null;
            MatchDigest = null;
            PreviewDigest = null;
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
            if (!string.IsNullOrWhiteSpace(digest)) PreviewDigest = digest;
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
