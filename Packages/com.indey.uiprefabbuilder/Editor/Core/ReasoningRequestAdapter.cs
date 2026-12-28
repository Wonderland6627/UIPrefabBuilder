using System;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;

namespace Indey.UIPrefabBuilder.Core
{
    public enum ReasoningProviderKind
    {
        Unknown,
        Gemini,
        OpenAI,
        DeepSeek,
        Xai,
        Qwen
    }

    /// <summary>
    /// Maps the single "enable reasoning" setting onto each vendor's chat-completions fields.
    /// Effort stays at the model's own default. The user does not pick a level.
    /// </summary>
    public static class ReasoningRequestAdapter
    {
        public static ReasoningProviderKind Detect(string baseUrl, string model)
        {
            var m = model ?? "";
            var u = baseUrl ?? "";
            if (Contains(m, "gemini") || Contains(u, "generativelanguage.googleapis.com"))
                return ReasoningProviderKind.Gemini;
            if (Contains(m, "deepseek") || Contains(u, "api.deepseek.com"))
                return ReasoningProviderKind.DeepSeek;
            if (Contains(m, "grok") || Contains(u, "api.x.ai"))
                return ReasoningProviderKind.Xai;
            if (Contains(m, "qwen") || Contains(u, "dashscope"))
                return ReasoningProviderKind.Qwen;
            if (Contains(u, "api.openai.com") || StartsOpenAIModel(m))
                return ReasoningProviderKind.OpenAI;
            return ReasoningProviderKind.Unknown;
        }

        /// <summary>
        /// Returns a user-facing reason when this client cannot safely enable reasoning, otherwise null.
        /// OpenAI models that need /v1/responses are routed there by <see cref="UseResponsesApi"/>.
        /// </summary>
        public static string RejectionReason(string baseUrl, string model, bool enabled, bool hasTools)
        {
            return null;
        }

        public static bool UseResponsesApi(string baseUrl, string model)
        {
            return RequiresResponsesApi(model);
        }

        public static void Apply(JObject body, string baseUrl, string model, bool enabled)
        {
            if (body == null || !enabled) return;
            switch (Detect(baseUrl, model))
            {
                case ReasoningProviderKind.Gemini:
                    body["extra_body"] = new JObject
                    {
                        ["google"] = new JObject
                        {
                            ["thinking_config"] = new JObject
                            {
                                ["include_thoughts"] = true
                            }
                        }
                    };
                    break;
                case ReasoningProviderKind.DeepSeek:
                    body["thinking"] = new JObject { ["type"] = "enabled" };
                    break;
                case ReasoningProviderKind.Qwen:
                    body["enable_thinking"] = true;
                    break;
                case ReasoningProviderKind.OpenAI:
                case ReasoningProviderKind.Xai:
                case ReasoningProviderKind.Unknown:
                    break;
            }
        }

        public static bool IsUnsupportedReasoningField(string errorBody)
        {
            if (string.IsNullOrEmpty(errorBody)) return false;
            var text = errorBody.ToLowerInvariant();
            return text.Contains("thinking_config")
                || text.Contains("include_thoughts")
                || text.Contains("extra_body")
                || text.Contains("budget_tokens")
                || text.Contains("reasoning_effort")
                || text.Contains("enable_thinking")
                || text.Contains("reasoning.summary")
                || text.Contains("\"reasoning\"")
                || text.Contains("\"thinking\"")
                || text.Contains("thinking.type")
                || (text.Contains("adaptive") && text.Contains("not supported"))
                || (text.Contains("enabled") && text.Contains("not supported") && text.Contains("thinking"))
                || (text.Contains("summary") && text.Contains("reasoning") && (text.Contains("not supported") || text.Contains("unknown") || text.Contains("invalid")));
        }

        public static bool RequiresReasoningEffortNone(string errorBody)
        {
            if (string.IsNullOrEmpty(errorBody)) return false;
            var text = errorBody.ToLowerInvariant();
            return text.Contains("reasoning_effort") && text.Contains("none");
        }

        public static bool IsUnsupportedUsageField(string errorBody)
        {
            if (string.IsNullOrEmpty(errorBody)) return false;
            var text = errorBody.ToLowerInvariant();
            return text.Contains("stream_options") || text.Contains("include_usage");
        }

        public static bool EchoReasoningContent(ReasoningProviderKind kind)
        {
            return kind == ReasoningProviderKind.DeepSeek
                || kind == ReasoningProviderKind.Xai
                || kind == ReasoningProviderKind.Gemini
                || kind == ReasoningProviderKind.OpenAI
                || kind == ReasoningProviderKind.Qwen
                || kind == ReasoningProviderKind.Unknown;
        }

        static bool RequiresResponsesApi(string model)
        {
            var m = (model ?? "").ToLowerInvariant();
            return Regex.IsMatch(m, @"gpt-(5[.-][4-9]|5[.-]\d{2,}|6)");
        }

        static bool StartsOpenAIModel(string model)
        {
            var m = (model ?? "").ToLowerInvariant();
            return m.StartsWith("gpt-") || m.StartsWith("o1") || m.StartsWith("o3") || m.StartsWith("o4") || m.StartsWith("chatgpt");
        }

        static bool Contains(string text, string value)
        {
            return !string.IsNullOrEmpty(text)
                && text.IndexOf(value, StringComparison.OrdinalIgnoreCase) >= 0;
        }
    }
}
