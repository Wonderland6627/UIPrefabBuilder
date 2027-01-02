using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Indey.UIPrefabBuilder.Async;
using Indey.UIPrefabBuilder.Logging;
using Newtonsoft.Json.Linq;

namespace Indey.UIPrefabBuilder.Core
{
    /// <summary>
    /// OpenAI /v1/responses request builder and response parser.
    /// Used for GPT models that cannot combine function tools with reasoning on Chat Completions.
    /// </summary>
    public static class OpenAIResponsesAdapter
    {
        public static string NormalizeUrl(string baseUrl)
        {
            if (string.IsNullOrWhiteSpace(baseUrl)) return "https://api.openai.com/v1/responses";
            var u = baseUrl.TrimEnd('/');
            if (u.EndsWith("/responses", StringComparison.OrdinalIgnoreCase)) return u;
            if (u.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase))
                return u.Substring(0, u.Length - "/chat/completions".Length) + "/responses";
            if (u.EndsWith("/v1", StringComparison.OrdinalIgnoreCase)) return u + "/responses";
            return u + "/v1/responses";
        }

        public static JObject BuildRequestBody(
            string model,
            IReadOnlyList<ChatMessage> messages,
            JArray tools,
            bool stream,
            bool reasoningEnabled,
            bool includeSummary,
            bool omitReasoning,
            float temperature,
            int maxOutputTokens = 0)
        {
            var instructions = new StringBuilder();
            var input = new JArray();
            if (messages != null)
            {
                foreach (var message in messages)
                    AppendMessage(message, instructions, input);
            }

            var body = new JObject
            {
                ["model"] = model ?? "",
                ["stream"] = stream,
                ["input"] = input
            };

            if (instructions.Length > 0)
                body["instructions"] = instructions.ToString();

            var convertedTools = ConvertTools(tools);
            if (convertedTools != null && convertedTools.Count > 0)
                body["tools"] = convertedTools;

            if (maxOutputTokens > 0)
                body["max_output_tokens"] = maxOutputTokens;

            if (!omitReasoning)
            {
                if (!reasoningEnabled)
                    body["reasoning"] = new JObject { ["effort"] = "none" };
                else if (includeSummary)
                    body["reasoning"] = new JObject { ["summary"] = "auto" };
            }

            if (temperature >= 0)
                body["temperature"] = temperature;

            return body;
        }

        public static JObject BuildProbeBody(string model, string prompt, string imageDataUrl, float temperature)
        {
            var body = new JObject
            {
                ["model"] = model ?? "",
                ["stream"] = false,
                ["max_output_tokens"] = 2048,
                ["input"] = new JArray
                {
                    new JObject
                    {
                        ["role"] = "user",
                        ["content"] = new JArray
                        {
                            new JObject { ["type"] = "input_text", ["text"] = prompt ?? "" },
                            new JObject
                            {
                                ["type"] = "input_image",
                                ["image_url"] = imageDataUrl ?? "",
                                ["detail"] = "low"
                            }
                        }
                    }
                }
            };
            if (temperature >= 0)
                body["temperature"] = 0;
            return body;
        }

        public static JObject BuildTextBody(string model, string systemPrompt, string userPrompt)
        {
            var body = new JObject
            {
                ["model"] = model ?? "",
                ["stream"] = false,
                ["max_output_tokens"] = 512,
                ["input"] = new JArray
                {
                    new JObject { ["role"] = "user", ["content"] = userPrompt ?? "" }
                },
                ["reasoning"] = new JObject { ["effort"] = "none" }
            };
            if (!string.IsNullOrEmpty(systemPrompt))
                body["instructions"] = systemPrompt;
            return body;
        }

        public static string ReadFinishReason(string json)
        {
            try
            {
                var obj = JObject.Parse(json);
                var status = obj["status"]?.ToString() ?? "";
                var reason = obj["incomplete_details"]?["reason"]?.ToString() ?? "";
                if (string.Equals(reason, "max_output_tokens", StringComparison.OrdinalIgnoreCase)
                    || (string.Equals(status, "incomplete", StringComparison.OrdinalIgnoreCase) && string.IsNullOrEmpty(ExtractOutputText(obj))))
                    return "length";
                return status;
            }
            catch
            {
                return "";
            }
        }

        public static LLMResponse ParseNonStreamResponse(string json)
        {
            try
            {
                var obj = JObject.Parse(json);
                if (obj["choices"] is JArray)
                    return ParseChatFallback(obj);

                var result = new LLMResponse
                {
                    Content = ExtractOutputText(obj),
                    Thinking = ExtractThinking(obj),
                    ToolCalls = ExtractToolCalls(obj["output"] as JArray)
                };
                result.ReasoningFieldPresent = !string.IsNullOrEmpty(result.Thinking);
                ReadUsage(obj["usage"] as JObject, result);
                return result;
            }
            catch
            {
                return new LLMResponse { Content = json };
            }
        }

        public static async Task<LLMResponse> ReadResponsesSSE(
            HttpResponseMessage resp,
            Action<string> onToken,
            Action<string> onThinkingToken,
            CancellationToken ct,
            TimeSpan idleBudget)
        {
            var contentBuf = new StringBuilder();
            var thinkingBuf = new StringBuilder();
            var toolCalls = new List<ToolCallInfo>();
            var toolIndex = new Dictionary<string, ToolCallInfo>(StringComparer.Ordinal);
            int promptTokens = 0, completionTokens = 0, reasoningTokens = 0;
            int sseParseErrors = 0;
            bool receivedCompleted = false;
            var maxTotalBudget = TimeSpan.FromSeconds(Math.Max(idleBudget.TotalSeconds * 4, 600));
            var totalDeadline = DateTime.UtcNow + maxTotalBudget;

            using var stream = await resp.Content.ReadAsStreamAsync();
            using var reader = new StreamReader(stream);
            string currentEvent = null;
            while (!reader.EndOfStream && !ct.IsCancellationRequested)
            {
                var totalRemaining = totalDeadline - DateTime.UtcNow;
                if (totalRemaining <= TimeSpan.Zero)
                    throw new TimeoutException($"Model response exceeded max total duration of {maxTotalBudget.TotalSeconds:0}s.");

                var hitTotalCap = totalRemaining <= idleBudget;
                var waitBudget = hitTotalCap ? totalRemaining : idleBudget;

                var lineTask = reader.ReadLineAsync();
                using var delayCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                var timeoutTask = Task.Delay(waitBudget, delayCts.Token);
                var completed = await Task.WhenAny(lineTask, timeoutTask);
                if (completed != lineTask)
                {
                    try { stream.Close(); } catch { }
                    ObserveAbandoned(lineTask);
                    ct.ThrowIfCancellationRequested();
                    throw new TimeoutException(hitTotalCap
                        ? $"Model response exceeded max total duration of {maxTotalBudget.TotalSeconds:0}s."
                        : $"Model stream stalled for {idleBudget.TotalSeconds:0}s without new data.");
                }
                delayCts.Cancel();

                var line = await lineTask;
                if (string.IsNullOrEmpty(line))
                {
                    currentEvent = null;
                    continue;
                }
                if (line.StartsWith("event:"))
                {
                    currentEvent = line.Substring(line.IndexOf(':') + 1).Trim();
                    continue;
                }
                if (!line.StartsWith("data:")) continue;
                var data = line.Substring(line.IndexOf(':') + 1).Trim();
                if (data == "[DONE]")
                {
                    receivedCompleted = true;
                    break;
                }

                try
                {
                    var json = JObject.Parse(data);
                    var type = json["type"]?.ToString();
                    if (string.IsNullOrEmpty(type)) type = currentEvent ?? "";
                    if (type == "error" || type == "response.failed")
                        throw new InvalidOperationException(ReadErrorMessage(json));

                    if (type == "response.output_text.delta")
                    {
                        AppendDelta(contentBuf, json["delta"]?.ToString(), onToken);
                        continue;
                    }

                    if (type == "response.reasoning_summary_text.delta"
                        || type == "response.reasoning_text.delta"
                        || type == "response.reasoning.delta")
                    {
                        AppendDelta(thinkingBuf, ReadReasoningDelta(json), onThinkingToken);
                        continue;
                    }

                    if (type == "response.output_item.added" || type == "response.output_item.done")
                    {
                        RememberFunctionCall(json["item"] as JObject, toolCalls, toolIndex);
                        continue;
                    }

                    if (type == "response.function_call_arguments.delta")
                    {
                        var call = GetOrCreateCall(json, toolCalls, toolIndex);
                        var delta = json["delta"]?.ToString();
                        if (!string.IsNullOrEmpty(delta))
                            call.Arguments = (call.Arguments ?? "") + delta;
                        continue;
                    }

                    if (type == "response.function_call_arguments.done")
                    {
                        var call = GetOrCreateCall(json, toolCalls, toolIndex);
                        var args = json["arguments"]?.ToString();
                        if (!string.IsNullOrEmpty(args))
                            call.Arguments = args;
                        continue;
                    }

                    if (type == "response.completed" || type == "response.incomplete")
                    {
                        receivedCompleted = true;
                        var response = json["response"] as JObject ?? json;
                        ReadUsage(response["usage"] as JObject, ref promptTokens, ref completionTokens, ref reasoningTokens);
                        if (contentBuf.Length == 0)
                        {
                            var text = ExtractOutputText(response);
                            if (!string.IsNullOrEmpty(text)) contentBuf.Append(text);
                        }
                        if (thinkingBuf.Length == 0)
                        {
                            var thinking = ExtractThinking(response);
                            if (!string.IsNullOrEmpty(thinking)) thinkingBuf.Append(thinking);
                        }
                        MergeCompletedToolCalls(response["output"] as JArray, toolCalls, toolIndex);
                        if (type == "response.incomplete"
                            && contentBuf.Length == 0 && thinkingBuf.Length == 0 && toolCalls.Count == 0)
                        {
                            throw new InvalidOperationException("Responses API returned an incomplete response with no output.");
                        }
                    }
                }
                catch (InvalidOperationException)
                {
                    throw;
                }
                catch (Exception e)
                {
                    if (++sseParseErrors <= 3)
                        ConsoleLogger.Warning($"[LLM] Failed to parse Responses SSE chunk (#{sseParseErrors}): {e.Message} | data={Truncate(data, 200)}");
                }
            }

            if (sseParseErrors > 3)
                ConsoleLogger.Warning($"[LLM] Total Responses SSE chunk parse errors in stream: {sseParseErrors}");

            if (!receivedCompleted && !ct.IsCancellationRequested
                && contentBuf.Length == 0 && thinkingBuf.Length == 0 && toolCalls.Count == 0)
            {
                ConsoleLogger.Warning("[LLM] Responses SSE stream ended without completion and produced no content, thinking, or tool calls.");
            }

            var result = new LLMResponse
            {
                Content = contentBuf.ToString(),
                Thinking = thinkingBuf.ToString(),
                ReasoningFieldPresent = thinkingBuf.Length > 0,
                PromptTokens = promptTokens,
                CompletionTokens = completionTokens,
                ReasoningTokens = reasoningTokens
            };
            if (toolCalls.Count > 0)
                result.ToolCalls = toolCalls;
            return result;
        }

        static void AppendMessage(ChatMessage message, StringBuilder instructions, JArray input)
        {
            if (message == null) return;

            if (message.Role == ChatRole.System)
            {
                if (string.IsNullOrEmpty(message.Content)) return;
                if (instructions.Length > 0) instructions.Append("\n\n");
                instructions.Append(message.Content);
                return;
            }

            if (message.Role == ChatRole.Tool || !string.IsNullOrEmpty(message.ToolCallId))
            {
                input.Add(new JObject
                {
                    ["type"] = "function_call_output",
                    ["call_id"] = message.ToolCallId ?? "",
                    ["output"] = message.Content ?? ""
                });
                if (message.HasMultimodalContent)
                    input.Add(BuildUserItem(message));
                return;
            }

            if (message.Role == ChatRole.Assistant)
            {
                if (!string.IsNullOrEmpty(message.Content) || message.HasMultimodalContent)
                    input.Add(BuildAssistantItem(message));

                if (message.ToolCalls == null) return;
                foreach (var call in message.ToolCalls)
                {
                    if (call == null) continue;
                    var callId = call.Id ?? "";
                    var item = new JObject
                    {
                        ["type"] = "function_call",
                        ["call_id"] = callId,
                        ["name"] = call.Name ?? "",
                        ["arguments"] = string.IsNullOrEmpty(call.Arguments) ? "{}" : call.Arguments
                    };
                    if (!string.IsNullOrEmpty(callId) && callId.StartsWith("fc", StringComparison.OrdinalIgnoreCase))
                        item["id"] = callId;
                    input.Add(item);
                }
                return;
            }

            input.Add(BuildUserItem(message));
        }

        static JObject BuildUserItem(ChatMessage message)
        {
            var item = new JObject { ["role"] = "user" };
            if (message.HasMultimodalContent)
                item["content"] = BuildInputContent(message, assistant: false);
            else
                item["content"] = message.Content ?? "";
            return item;
        }

        static JObject BuildAssistantItem(ChatMessage message)
        {
            var item = new JObject { ["role"] = "assistant" };
            if (message.HasMultimodalContent)
                item["content"] = BuildInputContent(message, assistant: true);
            else
                item["content"] = message.Content ?? "";
            return item;
        }

        static JArray BuildInputContent(ChatMessage message, bool assistant)
        {
            var content = new JArray();
            foreach (var part in message.ContentParts)
            {
                if (part == null) continue;
                if (part.Type == "text")
                {
                    content.Add(new JObject
                    {
                        ["type"] = assistant ? "output_text" : "input_text",
                        ["text"] = part.Text ?? ""
                    });
                    continue;
                }

                if (part.Type != "image_url" || part.ImageUrl == null) continue;
                content.Add(new JObject
                {
                    ["type"] = "input_image",
                    ["image_url"] = part.ImageUrl.Url ?? "",
                    ["detail"] = part.ImageUrl.Detail ?? "low"
                });
            }
            return content;
        }

        static JArray ConvertTools(JArray tools)
        {
            if (tools == null || tools.Count == 0) return null;
            var converted = new JArray();
            foreach (var token in tools)
            {
                var tool = token as JObject;
                if (tool == null) continue;
                var fn = tool["function"] as JObject;
                converted.Add(new JObject
                {
                    ["type"] = "function",
                    ["name"] = fn?["name"] ?? tool["name"],
                    ["description"] = fn?["description"] ?? tool["description"],
                    ["parameters"] = fn?["parameters"] ?? tool["parameters"] ?? new JObject()
                });
            }
            return converted;
        }

        static string ExtractOutputText(JObject obj)
        {
            if (obj == null) return "";
            var convenience = obj["output_text"]?.ToString();
            if (!string.IsNullOrEmpty(convenience)) return convenience;

            var output = obj["output"] as JArray;
            if (output == null) return "";
            var text = new StringBuilder();
            foreach (var item in output)
            {
                if (item?["type"]?.ToString() != "message") continue;
                var content = item["content"] as JArray;
                if (content == null) continue;
                foreach (var part in content)
                {
                    var partType = part?["type"]?.ToString();
                    if (partType != "output_text" && partType != "text") continue;
                    var value = part["text"]?.ToString();
                    if (!string.IsNullOrEmpty(value)) text.Append(value);
                }
            }
            return text.ToString();
        }

        static string ExtractThinking(JObject obj)
        {
            var output = obj?["output"] as JArray;
            if (output == null) return "";
            var thinking = new StringBuilder();
            foreach (var item in output)
            {
                if (item?["type"]?.ToString() != "reasoning") continue;
                AppendSummary(thinking, item["summary"] as JArray);
                var reasoningText = item["content"] as JArray;
                if (reasoningText == null) continue;
                foreach (var part in reasoningText)
                {
                    var value = part?["text"]?.ToString();
                    if (!string.IsNullOrEmpty(value)) thinking.Append(value);
                }
            }
            return thinking.ToString();
        }

        static void AppendSummary(StringBuilder thinking, JArray summary)
        {
            if (summary == null) return;
            foreach (var part in summary)
            {
                var value = part?["text"]?.ToString();
                if (!string.IsNullOrEmpty(value)) thinking.Append(value);
            }
        }

        static List<ToolCallInfo> ExtractToolCalls(JArray output)
        {
            if (output == null) return null;
            List<ToolCallInfo> calls = null;
            foreach (var item in output)
            {
                if (item?["type"]?.ToString() != "function_call") continue;
                if (calls == null) calls = new List<ToolCallInfo>();
                calls.Add(ToToolCall(item as JObject));
            }
            return calls;
        }

        static void RememberFunctionCall(JObject item, List<ToolCallInfo> toolCalls, Dictionary<string, ToolCallInfo> toolIndex)
        {
            if (item == null || item["type"]?.ToString() != "function_call") return;
            var key = ItemKey(item);
            if (toolIndex.TryGetValue(key, out var existing))
            {
                ApplyCallFields(existing, item);
                return;
            }

            var call = ToToolCall(item);
            toolCalls.Add(call);
            IndexCall(toolIndex, item, call);
        }

        static ToolCallInfo GetOrCreateCall(JObject json, List<ToolCallInfo> toolCalls, Dictionary<string, ToolCallInfo> toolIndex)
        {
            var key = json["item_id"]?.ToString()
                ?? json["call_id"]?.ToString()
                ?? json["output_index"]?.ToString()
                ?? toolCalls.Count.ToString();
            if (toolIndex.TryGetValue(key, out var existing))
                return existing;

            var call = new ToolCallInfo
            {
                Id = json["call_id"]?.ToString() ?? json["item_id"]?.ToString(),
                Name = json["name"]?.ToString(),
                Arguments = ""
            };
            toolCalls.Add(call);
            toolIndex[key] = call;
            return call;
        }

        static void MergeCompletedToolCalls(JArray output, List<ToolCallInfo> toolCalls, Dictionary<string, ToolCallInfo> toolIndex)
        {
            if (output == null) return;
            foreach (var token in output)
            {
                var item = token as JObject;
                if (item?["type"]?.ToString() != "function_call") continue;
                var key = ItemKey(item);
                if (toolIndex.TryGetValue(key, out var existing))
                {
                    ApplyCallFields(existing, item);
                    continue;
                }
                RememberFunctionCall(item, toolCalls, toolIndex);
            }
        }

        static ToolCallInfo ToToolCall(JObject item)
        {
            return new ToolCallInfo
            {
                Id = item?["call_id"]?.ToString() ?? item?["id"]?.ToString(),
                Name = item?["name"]?.ToString(),
                Arguments = string.IsNullOrEmpty(item?["arguments"]?.ToString()) ? "{}" : item["arguments"].ToString()
            };
        }

        static void ApplyCallFields(ToolCallInfo call, JObject item)
        {
            var callId = item["call_id"]?.ToString() ?? item["id"]?.ToString();
            if (!string.IsNullOrEmpty(callId)) call.Id = callId;
            var name = item["name"]?.ToString();
            if (!string.IsNullOrEmpty(name)) call.Name = name;
            var args = item["arguments"]?.ToString();
            if (!string.IsNullOrEmpty(args)) call.Arguments = args;
        }

        static void IndexCall(Dictionary<string, ToolCallInfo> toolIndex, JObject item, ToolCallInfo call)
        {
            var id = item["id"]?.ToString();
            var callId = item["call_id"]?.ToString();
            if (!string.IsNullOrEmpty(id)) toolIndex[id] = call;
            if (!string.IsNullOrEmpty(callId)) toolIndex[callId] = call;
        }

        static string ItemKey(JObject item)
        {
            return item["id"]?.ToString()
                ?? item["call_id"]?.ToString()
                ?? item["name"]?.ToString()
                ?? "";
        }

        static void AppendDelta(StringBuilder buffer, string delta, Action<string> callback)
        {
            if (string.IsNullOrEmpty(delta)) return;
            buffer.Append(delta);
            var captured = delta;
            MainThreadDispatcher.Enqueue(() => callback?.Invoke(captured));
        }

        static string ReadReasoningDelta(JObject json)
        {
            var delta = json["delta"];
            if (delta == null) return "";
            if (delta.Type == JTokenType.String) return delta.ToString();
            return delta["text"]?.ToString() ?? "";
        }

        static string ReadErrorMessage(JObject json)
        {
            var response = json["response"] as JObject;
            var error = json["error"] as JObject ?? response?["error"] as JObject;
            var message = error?["message"]?.ToString()
                ?? json["message"]?.ToString()
                ?? response?["status"]?.ToString()
                ?? "Responses API request failed.";
            return message;
        }

        static void ReadUsage(JObject usage, LLMResponse result)
        {
            if (usage == null || result == null) return;
            int prompt = result.PromptTokens, completion = result.CompletionTokens, reasoning = result.ReasoningTokens;
            ReadUsage(usage, ref prompt, ref completion, ref reasoning);
            result.PromptTokens = prompt;
            result.CompletionTokens = completion;
            result.ReasoningTokens = reasoning;
        }

        static void ReadUsage(JObject usage, ref int promptTokens, ref int completionTokens, ref int reasoningTokens)
        {
            if (usage == null) return;
            promptTokens = usage["input_tokens"]?.Value<int>()
                ?? usage["prompt_tokens"]?.Value<int>()
                ?? promptTokens;
            completionTokens = usage["output_tokens"]?.Value<int>()
                ?? usage["completion_tokens"]?.Value<int>()
                ?? completionTokens;
            var details = usage["output_tokens_details"] as JObject
                ?? usage["completion_tokens_details"] as JObject;
            reasoningTokens = details?["reasoning_tokens"]?.Value<int>()
                ?? usage["reasoning_tokens"]?.Value<int>()
                ?? reasoningTokens;
        }

        static LLMResponse ParseChatFallback(JObject obj)
        {
            var message = obj["choices"]?[0]?["message"] as JObject;
            return new LLMResponse
            {
                Content = message?["content"]?.ToString() ?? "",
                Thinking = message?["reasoning_content"]?.ToString() ?? ""
            };
        }

        static void ObserveAbandoned(Task task)
        {
            if (task == null) return;
            task.ContinueWith(finished =>
            {
                try { var _ = finished.Exception; } catch { }
            }, TaskContinuationOptions.ExecuteSynchronously);
        }

        static string Truncate(string s, int max)
        {
            if (string.IsNullOrEmpty(s)) return "";
            return s.Length <= max ? s : s.Substring(0, max) + "...";
        }
    }
}
