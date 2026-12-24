using System;
using System.Collections.Generic;
using Indey.UIPrefabBuilder.Config;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Indey.UIPrefabBuilder.Core
{
    public enum ContextUsageKind
    {
        SystemPrompt,
        ToolDefinitions,
        ProjectRules,
        Conversation,
        ToolResults,
        Images
    }

    public class ContextUsageCategory
    {
        public ContextUsageKind Kind;
        public string Name;
        public int Tokens;
    }

    public class ContextUsageSnapshot
    {
        public int UsedTokens;
        public int LimitTokens;
        public bool FromApi;
        public bool CategoriesScaled;
        public int TaskPromptTokens;
        public int TaskCompletionTokens;
        public int TaskTotalTokens => TaskPromptTokens + TaskCompletionTokens;
        public List<ContextUsageCategory> Categories = new List<ContextUsageCategory>();

        public float FillRatio
        {
            get
            {
                if (LimitTokens <= 0) return 0f;
                return (float)UsedTokens / LimitTokens;
            }
        }

        public int FillPercent
        {
            get
            {
                if (LimitTokens <= 0) return 0;
                var percent = (int)Math.Round(FillRatio * 100f);
                if (percent < 0) return 0;
                if (UsedTokens > 0 && percent == 0) return 1;
                return percent;
            }
        }

        public string FormatCompact()
        {
            var prefix = FromApi ? "" : "~";
            return $"{prefix}{FillPercent}% · {FormatTokens(UsedTokens)}";
        }

        public string FormatUsedOverLimit()
        {
            var prefix = FromApi ? "" : "~";
            return $"{prefix}{FormatTokens(UsedTokens)} / {FormatTokens(LimitTokens)} Tokens";
        }

        public static string FormatTokens(int tokens)
        {
            if (tokens < 0) tokens = 0;
            if (tokens < 1000) return tokens.ToString();
            if (tokens < 1000000) return (tokens / 1000f).ToString("0.#") + "K";
            return (tokens / 1000000f).ToString("0.#") + "M";
        }
    }

    /// <summary>
    /// Estimates the live prompt occupancy of a UIPrefabBuilder session.
    /// The total prefers the provider's <c>prompt_tokens</c>; per-category counts are local
    /// heuristics scaled so they add up to that total.
    /// </summary>
    public static class ContextUsageTracker
    {
        private const string WorkflowMarker = "## PREFAB WORKFLOW MODE (MANDATORY)";
        private const string ProjectConfigMarker = "## PROJECT CONFIGURATION (MUST FOLLOW)";
        private const string WorkflowOverrideMarker = "PREFAB WORKFLOW MODE overrides Prefab Mapping.";
        private const int MessageOverheadTokens = 4;
        private const int LowDetailImageTokens = 85;
        private const int HighDetailImageTokens = 765;
        private const int FallbackContextWindow = 128000;

        public static int ResolveContextWindow(BuilderSettings settings)
        {
            if (settings != null && settings.ContextWindowTokens > 0)
                return settings.ContextWindowTokens;
            return InferContextWindow(settings != null ? settings.ModelName : null);
        }

        public static int InferContextWindow(string modelName)
        {
            if (string.IsNullOrEmpty(modelName)) return FallbackContextWindow;
            var name = modelName.ToLowerInvariant();

            if (ContainsAny(name, "gemini-1.5", "gemini-2", "gemini-3", "gemini-flash", "gemini-pro"))
                return 1000000;
            if (name.IndexOf("gemini", StringComparison.Ordinal) >= 0)
                return 1000000;
            if (name.IndexOf("claude", StringComparison.Ordinal) >= 0)
                return 200000;
            if (ContainsAny(name, "gpt-4.1", "gpt-4o", "gpt-4-turbo", "gpt-4-1106", "gpt-4-0125", "o1", "o3", "o4", "gpt-5"))
                return 128000;
            if (name.IndexOf("gpt-4", StringComparison.Ordinal) >= 0)
                return 8192;
            if (name.IndexOf("gpt-3.5", StringComparison.Ordinal) >= 0)
                return 16385;
            if (ContainsAny(name, "deepseek-v3", "deepseek-r1", "deepseek-chat", "deepseek-reasoner"))
                return 128000;
            if (name.IndexOf("deepseek", StringComparison.Ordinal) >= 0)
                return 65536;
            if (ContainsAny(name, "qwen", "grok", "moonshot", "kimi", "glm-4", "yi-"))
                return 128000;
            return FallbackContextWindow;
        }

        public static int FindLastPromptTokens(IReadOnlyList<ChatMessage> messages, out int messageIndex)
        {
            messageIndex = -1;
            if (messages == null) return 0;
            for (int i = messages.Count - 1; i >= 0; i--)
            {
                var message = messages[i];
                if (message == null || message.Role != ChatRole.Assistant) continue;
                if (message.PromptTokens <= 0) continue;
                messageIndex = i;
                return message.PromptTokens;
            }
            return 0;
        }

        public static ContextUsageSnapshot Build(
            IReadOnlyList<ChatMessage> messages,
            JArray tools,
            BuilderSettings settings,
            int taskPromptTokens = 0,
            int taskCompletionTokens = 0)
        {
            var snapshot = new ContextUsageSnapshot
            {
                LimitTokens = ResolveContextWindow(settings),
                TaskPromptTokens = Math.Max(0, taskPromptTokens),
                TaskCompletionTokens = Math.Max(0, taskCompletionTokens)
            };

            if (snapshot.TaskTotalTokens == 0 && messages != null)
            {
                for (int i = 0; i < messages.Count; i++)
                {
                    var msg = messages[i];
                    if (msg == null || msg.Role != ChatRole.Assistant) continue;
                    if (msg.PromptTokens > 0) snapshot.TaskPromptTokens += msg.PromptTokens;
                    if (msg.CompletionTokens > 0) snapshot.TaskCompletionTokens += msg.CompletionTokens;
                }
            }

            var buckets = new int[6];
            EstimateMessages(messages, buckets);
            buckets[(int)ContextUsageKind.ToolDefinitions] += EstimateToolTokens(tools);

            int estimated = 0;
            for (int i = 0; i < buckets.Length; i++)
                estimated += buckets[i];

            int lastApiIndex;
            int lastApi = FindLastPromptTokens(messages, out lastApiIndex);
            bool trailingAfterApi = lastApiIndex >= 0 && messages != null && lastApiIndex < messages.Count - 1;

            if (lastApi > 0 && !trailingAfterApi)
            {
                snapshot.UsedTokens = lastApi;
                snapshot.FromApi = true;
            }
            else if (lastApi > 0)
            {
                snapshot.UsedTokens = lastApi + EstimateMessagesFrom(messages, lastApiIndex + 1);
                snapshot.FromApi = false;
            }
            else
            {
                snapshot.UsedTokens = estimated;
                snapshot.FromApi = false;
            }

            if (estimated > 0 && snapshot.UsedTokens > 0 && estimated != snapshot.UsedTokens)
            {
                ScaleBuckets(buckets, estimated, snapshot.UsedTokens);
                snapshot.CategoriesScaled = true;
            }
            else if (estimated <= 0 && snapshot.UsedTokens > 0)
            {
                buckets[(int)ContextUsageKind.Conversation] = snapshot.UsedTokens;
                snapshot.CategoriesScaled = true;
            }

            AddCategory(snapshot, ContextUsageKind.SystemPrompt, "System prompt", buckets);
            AddCategory(snapshot, ContextUsageKind.ToolDefinitions, "Tool definitions", buckets);
            AddCategory(snapshot, ContextUsageKind.ProjectRules, "Project & rules", buckets);
            AddCategory(snapshot, ContextUsageKind.Conversation, "Conversation", buckets);
            AddCategory(snapshot, ContextUsageKind.ToolResults, "Tool results", buckets);
            AddCategory(snapshot, ContextUsageKind.Images, "Images", buckets);
            return snapshot;
        }

        private static void AddCategory(
            ContextUsageSnapshot snapshot,
            ContextUsageKind kind,
            string name,
            int[] buckets)
        {
            snapshot.Categories.Add(new ContextUsageCategory
            {
                Kind = kind,
                Name = name,
                Tokens = buckets[(int)kind]
            });
        }

        private static void EstimateMessages(IReadOnlyList<ChatMessage> messages, int[] buckets)
        {
            if (messages == null) return;
            for (int i = 0; i < messages.Count; i++)
                EstimateMessage(messages[i], buckets);
        }

        private static int EstimateMessagesFrom(IReadOnlyList<ChatMessage> messages, int startIndex)
        {
            if (messages == null || startIndex >= messages.Count) return 0;
            var buckets = new int[6];
            for (int i = startIndex; i < messages.Count; i++)
                EstimateMessage(messages[i], buckets);
            int total = 0;
            for (int i = 0; i < buckets.Length; i++)
                total += buckets[i];
            return total;
        }

        private static void EstimateMessage(ChatMessage message, int[] buckets)
        {
            if (message == null) return;

            if (message.Role == ChatRole.System)
            {
                SplitSystemPrompt(message.Content ?? message.ArchiveContent, buckets);
                buckets[(int)ContextUsageKind.SystemPrompt] += MessageOverheadTokens;
                return;
            }

            int textTokens = EstimateMessageText(message);
            int imageTokens = EstimateMessageImages(message);
            buckets[(int)ContextUsageKind.Images] += imageTokens;

            if (message.Role == ChatRole.Tool)
            {
                buckets[(int)ContextUsageKind.ToolResults] += textTokens + MessageOverheadTokens;
                return;
            }

            if (message.Injected)
            {
                buckets[(int)ContextUsageKind.ProjectRules] += textTokens + MessageOverheadTokens;
                return;
            }

            buckets[(int)ContextUsageKind.Conversation] += textTokens + MessageOverheadTokens;
        }

        private static int EstimateMessageText(ChatMessage message)
        {
            int tokens = 0;
            if (message.HasMultimodalContent)
            {
                foreach (var part in message.ContentParts)
                {
                    if (part == null || part.Type != "text") continue;
                    tokens += EstimateTextTokens(part.Text);
                }
            }
            else
            {
                tokens += EstimateTextTokens(message.Content);
            }

            if (message.ToolCalls != null)
            {
                foreach (var call in message.ToolCalls)
                {
                    if (call == null) continue;
                    tokens += EstimateTextTokens(call.Name);
                    tokens += EstimateTextTokens(call.Arguments);
                    tokens += EstimateTextTokens(call.ContinuityJson);
                    tokens += 8;
                }
            }

            if (message.ReasoningFieldPresent)
                tokens += EstimateTextTokens(message.Thinking);
            tokens += EstimateTextTokens(message.ContinuityJson);
            tokens += EstimateTextTokens(message.ToolCallId);
            tokens += EstimateTextTokens(message.ToolName);
            return tokens;
        }

        private static int EstimateMessageImages(ChatMessage message)
        {
            int tokens = 0;
            if (message.ContentParts != null)
            {
                foreach (var part in message.ContentParts)
                {
                    if (part == null || part.Type != "image_url") continue;
                    tokens += ImageTokens(part.ImageUrl != null ? part.ImageUrl.Detail : null);
                }
            }

            // Degraded screenshots keep ContentParts but replace image_url with text.
            // Only fall back to archives when the live parts were never restored.
            if (tokens > 0 || message.HasMultimodalContent || message.ImageArchives == null)
                return tokens;
            foreach (var archive in message.ImageArchives)
            {
                if (archive == null) continue;
                tokens += ImageTokens(archive.Detail);
            }
            return tokens;
        }

        private static int ImageTokens(string detail)
        {
            if (string.Equals(detail, "high", StringComparison.OrdinalIgnoreCase)
                || string.Equals(detail, "auto", StringComparison.OrdinalIgnoreCase))
                return HighDetailImageTokens;
            return LowDetailImageTokens;
        }

        private static void SplitSystemPrompt(string prompt, int[] buckets)
        {
            if (string.IsNullOrEmpty(prompt)) return;

            int workflowAt = prompt.IndexOf(WorkflowMarker, StringComparison.Ordinal);
            int projectAt = prompt.IndexOf(ProjectConfigMarker, StringComparison.Ordinal);
            int overrideAt = prompt.IndexOf(WorkflowOverrideMarker, StringComparison.Ordinal);
            int workflowEnd = FindSectionEnd(prompt, workflowAt, WorkflowMarker.Length);
            int projectEnd = projectAt >= 0
                ? (overrideAt > projectAt ? overrideAt : prompt.Length)
                : -1;

            if (workflowAt < 0 && projectAt < 0 && overrideAt < 0)
            {
                buckets[(int)ContextUsageKind.SystemPrompt] += EstimateTextTokens(prompt);
                return;
            }

            AddSystemSlice(buckets, prompt, 0, FirstPositive(workflowAt, projectAt, overrideAt, prompt.Length), false);
            if (workflowAt >= 0)
            {
                AddSystemSlice(buckets, prompt, workflowAt, workflowEnd, true);
                int systemTailEnd = FirstPositive(
                    projectAt >= workflowEnd ? projectAt : -1,
                    overrideAt >= workflowEnd ? overrideAt : -1,
                    prompt.Length);
                AddSystemSlice(buckets, prompt, workflowEnd, systemTailEnd, false);
            }
            if (projectAt >= 0)
                AddSystemSlice(buckets, prompt, projectAt, projectEnd, true);
            if (overrideAt >= 0)
                AddSystemSlice(buckets, prompt, overrideAt, prompt.Length, true);
        }

        private static int FindSectionEnd(string prompt, int start, int markerLength)
        {
            if (start < 0) return -1;
            int searchFrom = Math.Min(prompt.Length, start + markerLength);
            int nextHeading = prompt.IndexOf("\n## ", searchFrom, StringComparison.Ordinal);
            if (nextHeading >= 0) return nextHeading + 1;
            return prompt.Length;
        }

        private static int FirstPositive(params int[] values)
        {
            int best = int.MaxValue;
            for (int i = 0; i < values.Length; i++)
            {
                if (values[i] < 0) continue;
                if (values[i] < best) best = values[i];
            }
            return best == int.MaxValue ? 0 : best;
        }

        private static void AddSystemSlice(int[] buckets, string prompt, int start, int end, bool rules)
        {
            if (start < 0 || end <= start || start >= prompt.Length) return;
            if (end > prompt.Length) end = prompt.Length;
            var slice = prompt.Substring(start, end - start);
            buckets[rules ? (int)ContextUsageKind.ProjectRules : (int)ContextUsageKind.SystemPrompt]
                += EstimateTextTokens(slice);
        }

        private static int EstimateToolTokens(JArray tools)
        {
            if (tools == null || tools.Count == 0) return 0;
            var json = tools.ToString(Formatting.None);
            return EstimateTextTokens(json) + tools.Count * 4;
        }

        public static int EstimateTextTokens(string text)
        {
            if (string.IsNullOrEmpty(text)) return 0;
            int ascii = 0;
            int other = 0;
            for (int i = 0; i < text.Length; i++)
            {
                if (text[i] <= 127) ascii++;
                else other++;
            }
            var tokens = (int)Math.Ceiling(ascii / 4.0 + other / 1.5);
            return tokens < 1 ? 1 : tokens;
        }

        private static void ScaleBuckets(int[] buckets, int estimated, int target)
        {
            if (estimated <= 0 || target <= 0) return;
            int assigned = 0;
            int largest = 0;
            for (int i = 0; i < buckets.Length; i++)
            {
                buckets[i] = (int)Math.Round(buckets[i] * (double)target / estimated);
                assigned += buckets[i];
                if (buckets[i] > buckets[largest]) largest = i;
            }

            int delta = target - assigned;
            buckets[largest] += delta;
            if (buckets[largest] < 0) buckets[largest] = 0;
        }

        private static bool ContainsAny(string name, params string[] needles)
        {
            for (int i = 0; i < needles.Length; i++)
            {
                if (name.IndexOf(needles[i], StringComparison.Ordinal) >= 0)
                    return true;
            }
            return false;
        }
    }
}
