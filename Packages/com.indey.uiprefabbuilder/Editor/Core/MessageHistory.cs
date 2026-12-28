using System;
using System.Collections.Generic;
using System.Linq;

namespace Indey.UIPrefabBuilder.Core
{
    public enum ChatRole { System, User, Assistant, Tool }

    [Serializable]
    public class ContentPart
    {
        public string Type;      // "text" or "image_url"
        public string Text;      // when Type == "text"
        public ImageUrl ImageUrl; // when Type == "image_url"
        public string SourcePath;
    }

    public class ImageArchiveRef
    {
        public string SourcePath;
        public long ByteLength;
        public string Sha256;
        public string Detail;
    }

    [Serializable]
    public class ImageUrl
    {
        public string Url;    // "data:image/png;base64,..." or http URL
        public string Detail;  // "low" | "high" | "auto"
    }

    [Serializable]
    public class ChatMessage
    {
        public ChatRole Role;
        public string Content;
        public List<ContentPart> ContentParts;
        public long Timestamp;
        public string MessageId;
        public string TaskId;
        public string StepId;
        public string ToolCallId;
        public string ToolName;
        public List<ToolCallInfo> ToolCalls;
        public string Thinking;
        public bool ReasoningFieldPresent;
        public string ContinuityJson;
        /// <summary>Full tool result or message text kept for the session file and the audit log.</summary>
        public string ArchiveContent;
        public int PromptTokens;
        public int CompletionTokens;
        public int ReasoningTokens;
        /// <summary>Seconds spent producing <see cref="Thinking"/>. Negative means unknown.</summary>
        public float ThinkingSeconds = -1f;
        /// <summary>Seconds spent producing <see cref="Content"/>. Negative means unknown.</summary>
        public float ContentSeconds = -1f;
        /// <summary>Seconds spent running this tool call. Negative means unknown.</summary>
        public float ToolSeconds = -1f;
        public List<ImageArchiveRef> ImageArchives;
        /// <summary>
        /// When true, images in this message are degraded to low-resolution
        /// instead of being replaced with text placeholders.
        /// Used for design mockup images that need to remain visible throughout the session.
        /// </summary>
        public bool PinImage;
        /// <summary>
        /// User-role text the agent inserted (design meta, search nudges, verification gates).
        /// The model still receives it as a user turn; the chat view draws it as a directive.
        /// </summary>
        public bool Injected;
        /// <summary>Pinned working-memory block (execution plan / measurements). Trim must keep it.</summary>
        public bool WorkingMemory;
        public bool Folded;

        public bool HasMultimodalContent => ContentParts != null && ContentParts.Count > 0;

        public ChatMessage() { }

        public ChatMessage(ChatRole role, string content)
        {
            Role = role;
            Content = content;
            Timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        }
    }

    public class MessageHistory
    {
        private readonly List<ChatMessage> _messages = new List<ChatMessage>();
        private readonly List<ChatMessage> _archive = new List<ChatMessage>();
        private string _taskId;
        private string _stepId;
        private const int MaxMessages = 80;
        private const int SoftLimit = 50;
        private const int MaxToolResultChars = 2000;
        private const int MaxStructuredToolResultChars = 6000;
        private const int ProtectRecentMessages = 18;

        public IReadOnlyList<ChatMessage> Messages => _messages;
        public IReadOnlyList<ChatMessage> ArchivedMessages => _archive;
        public int Count => _messages.Count;
        public string CurrentTaskId => _taskId;
        public string CurrentStepId => _stepId;
        public string ResumeBlockedReason { get; private set; }

        public void BeginTask(string taskId)
        {
            _taskId = taskId;
            _messages.RemoveAll(message => message.WorkingMemory);
        }

        public void SetStep(string stepId) => _stepId = stepId;

        public void Clear()
        {
            _messages.Clear();
            _archive.Clear();
            ResumeBlockedReason = null;
            _taskId = null;
            _stepId = null;
        }

        public void RestoreMessages(List<ChatMessage> messages)
        {
            _messages.Clear();
            _archive.Clear();
            if (messages != null)
            {
                _archive.AddRange(messages);
                foreach (var m in messages)
                    if (m != null && !m.Folded) _messages.Add(m);
            }
            ResumeBlockedReason = EvaluateResume(_messages);
            var lastTask = _archive.LastOrDefault(m => !string.IsNullOrEmpty(m.TaskId));
            _taskId = lastTask?.TaskId;
        }

        public static string EvaluateResume(IReadOnlyList<ChatMessage> messages)
        {
            if (messages == null) return null;
            var ids = new HashSet<string>();
            foreach (var message in messages)
            {
                if (message.ToolCalls == null) continue;
                foreach (var call in message.ToolCalls)
                {
                    if (!string.IsNullOrEmpty(call.Id))
                        ids.Add(call.Id);
                }
            }

            foreach (var message in messages)
            {
                if (message.Role != ChatRole.Tool) continue;
                if (string.IsNullOrEmpty(message.ToolCallId) || !ids.Contains(message.ToolCallId))
                    return "这份会话缺少与工具结果对应的调用参数，只能查看，不能继续任务。";
            }
            return null;
        }

        public void UpsertWorkingMemory(string content)
        {
            if (string.IsNullOrWhiteSpace(content)) return;
            for (int i = 0; i < _messages.Count; i++)
            {
                if (!_messages[i].WorkingMemory) continue;
                _messages[i].Content = content;
                _messages[i].ArchiveContent = content;
                Stamp(_messages[i]);
                return;
            }

            var msg = new ChatMessage(ChatRole.User, content)
            {
                ArchiveContent = content,
                Injected = true,
                WorkingMemory = true
            };
            Stamp(msg);
            int insertAt = _messages.Count > 0 && _messages[0].Role == ChatRole.System ? 1 : 0;
            _messages.Insert(insertAt, msg);
        }

        public void SetSystemPrompt(string prompt)
        {
            if (_messages.Count > 0 && _messages[0].Role == ChatRole.System)
            {
                _messages[0].Content = prompt;
                _messages[0].ArchiveContent = prompt;
                Stamp(_messages[0]);
                return;
            }
            var msg = new ChatMessage(ChatRole.System, prompt) { ArchiveContent = prompt };
            Stamp(msg);
            _messages.Insert(0, msg);
            if (_archive.Count > 0 && _archive[0].Role == ChatRole.System) _archive[0] = msg;
            else _archive.Insert(0, msg);
        }

        public ChatMessage AddUser(string content, bool injected = false)
        {
            if (string.IsNullOrWhiteSpace(content)) return null;
            var msg = new ChatMessage(ChatRole.User, content);
            msg.ArchiveContent = content;
            msg.Injected = injected;
            Stamp(msg);
            _messages.Add(msg);
            _archive.Add(msg);
            Trim();
            return msg;
        }

        public void AddUserMultimodal(List<ContentPart> parts, bool pinImage = false, bool injected = false)
        {
            if (parts == null || parts.Count == 0) return;
            var textContent = parts.FirstOrDefault(p => p.Type == "text")?.Text ?? "";
            var msg = new ChatMessage
            {
                Role = ChatRole.User,
                Content = textContent,
                ContentParts = parts,
                PinImage = pinImage,
                Injected = injected,
                Timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds()
            };
            Stamp(msg);
            msg.ArchiveContent = textContent;
            _messages.Add(msg);
            _archive.Add(msg);
            DegradeOldImages();
            Trim();
        }

        public ChatMessage AddAssistant(string content)
        {
            return AddAssistant(content, null);
        }

        public ChatMessage AddAssistant(string content, LLMResponse response)
        {
            if (response == null && string.IsNullOrWhiteSpace(content))
                return null;
            var msg = new ChatMessage(ChatRole.Assistant, content ?? "");
            msg.ArchiveContent = content ?? "";
            CopyTrace(msg, response);
            Stamp(msg);
            _messages.Add(msg);
            _archive.Add(msg);
            Trim();
            return msg;
        }

        public ChatMessage AddArchivedAssistant(string thinking,LLMResponse response=null){if(response==null&&string.IsNullOrWhiteSpace(thinking))return null;var msg=new ChatMessage(ChatRole.Assistant,""){ArchiveContent="",Folded=true};CopyTrace(msg,response);if(!string.IsNullOrWhiteSpace(thinking))msg.Thinking=thinking;Stamp(msg);_archive.Add(msg);return msg;}

        public ChatMessage AddAssistantWithToolCalls(LLMResponse response)
        {
            var msg = new ChatMessage
            {
                Role = ChatRole.Assistant,
                Content = response.Content ?? "",
                ArchiveContent = response.Content ?? "",
                Timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
                ToolCalls = response.ToolCalls
            };
            CopyTrace(msg, response);
            Stamp(msg);
            _messages.Add(msg);
            _archive.Add(msg);
            Trim();
            return msg;
        }

        public ChatMessage AddToolResult(string toolCallId, string toolName, string result)
        {
            var full = result ?? "";
            var truncated = TruncateToolResult(full, MaxToolResultChars);
            var msg = new ChatMessage
            {
                Role = ChatRole.Tool,
                Content = truncated,
                ArchiveContent = full,
                ToolCallId = toolCallId,
                ToolName = toolName,
                Timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds()
            };
            Stamp(msg);
            _messages.Add(msg);
            _archive.Add(msg);
            CompressIfNeeded();
            Trim();
            return msg;
        }

        public void AddToolResultMultimodal(string toolCallId, string toolName, string textContent, List<ContentPart> parts)
        {
            var msg = new ChatMessage
            {
                Role = ChatRole.Tool,
                Content = textContent ?? "",
                ContentParts = parts,
                ToolCallId = toolCallId,
                ToolName = toolName,
                ArchiveContent = textContent ?? "",
                Timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds()
            };
            Stamp(msg);
            _messages.Add(msg);
            _archive.Add(msg);
            CompressIfNeeded();
            Trim();
        }

        public void AddToolResult(string content)
        {
            var text = "[Execution Result]\n" + content;
            var msg = new ChatMessage(ChatRole.User, text) { ArchiveContent = text, Injected = true };
            Stamp(msg);
            _messages.Add(msg);
            _archive.Add(msg);
            Trim();
        }

        private void Stamp(ChatMessage msg)
        {
            if (msg == null) return;
            if (string.IsNullOrEmpty(msg.MessageId))
                msg.MessageId = Guid.NewGuid().ToString("N");
            if (string.IsNullOrEmpty(msg.TaskId))
                msg.TaskId = _taskId;
            if (string.IsNullOrEmpty(msg.StepId))
                msg.StepId = _stepId;
        }

        private static void CopyTrace(ChatMessage msg, LLMResponse response)
        {
            if (response == null) return;
            msg.Thinking = response.Thinking;
            msg.ReasoningFieldPresent = response.ReasoningFieldPresent;
            msg.ContinuityJson = response.ContinuityJson;
            msg.PromptTokens = response.PromptTokens;
            msg.CompletionTokens = response.CompletionTokens;
            msg.ReasoningTokens = response.ReasoningTokens;
        }

        /// <summary>
        /// Drop base64 screenshots from earlier rounds. The pinned design mockup stays,
        /// and so does the newest comparison image. Runs on every history update so a
        /// previous capture does not keep riding along after the next one is attached.
        /// </summary>
        private void DegradeOldImages()
        {
            int latestScreenshot = -1;
            for (int i = _messages.Count - 1; i >= 0; i--)
            {
                if (_messages[i].PinImage || !HasDataImage(_messages[i])) continue;
                latestScreenshot = i;
                break;
            }

            int degraded = 0;
            for (int i = 0; i < _messages.Count; i++)
            {
                if (i == latestScreenshot || _messages[i].PinImage || _messages[i].WorkingMemory) continue;
                if (ReplaceDataImages(_messages[i])) degraded++;
            }

            if (degraded > 0)
                Logging.ConsoleLogger.Log($"[MessageHistory] Replaced {degraded} earlier screenshot message(s) with a text note. The design mockup and the latest capture stay.");
        }

        private static bool HasDataImage(ChatMessage msg)
        {
            if (msg?.ContentParts == null) return false;
            foreach (var part in msg.ContentParts)
            {
                if (part.Type == "image_url" && part.ImageUrl?.Url != null
                    && part.ImageUrl.Url.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        private static bool ReplaceDataImages(ChatMessage msg)
        {
            if (msg?.ContentParts == null) return false;
            var replaced = false;
            var newParts = new List<ContentPart>();
            foreach (var part in msg.ContentParts)
            {
                if (part.Type == "image_url" && part.ImageUrl?.Url != null
                    && part.ImageUrl.Url.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
                {
                    newParts.Add(new ContentPart
                    {
                        Type = "text",
                        Text = "[Image was provided earlier and has been analyzed. Refer to your earlier analysis for design details.]"
                    });
                    replaced = true;
                }
                else
                {
                    newParts.Add(part);
                }
            }
            if (replaced) msg.ContentParts = newParts;
            return replaced;
        }

        #region Context Compression

        private static string TruncateToolResult(string result, int maxChars)
        {
            if (result.Length <= maxChars) return result;

            try
            {
                var obj = Newtonsoft.Json.Linq.JObject.Parse(result);
                StripLargeStringFields(obj);

                var compactVisualResult = CompactVisualSearchResult(obj, MaxStructuredToolResultChars);
                if (compactVisualResult != null)
                    return compactVisualResult;

                var compactPreview = CompactPreviewLegend(obj);
                if (compactPreview != null)
                    return compactPreview;

                var compactConfig = CompactProjectConfig(obj);
                if (compactConfig != null)
                    return compactConfig;

                var compactGlob = CompactGlobBatchResult(obj);
                if (compactGlob != null)
                    return compactGlob;

                TrimJsonArray(obj, "assets", 20);
                TrimJsonArray(obj, "elements", 20);
                TrimJsonArray(obj, "names", 200);
                TrimJsonArray(obj, "sprites", 24);
                TrimJsonArray(obj, "legend", 24);

                var hierarchy = obj["hierarchy"]?.ToString();
                if (hierarchy != null && hierarchy.Length > maxChars / 2)
                    obj["hierarchy"] = hierarchy.Substring(0, maxChars / 2) + "\n... (truncated)";

                var json = obj.ToString(Newtonsoft.Json.Formatting.None);
                if (json.Length <= maxChars) return json;
                if (json.Length <= MaxStructuredToolResultChars && IsStructuredPlanningPayload(obj))
                    return json;

                var preserved = PreserveStructuredPayload(obj);
                if (preserved != null) return preserved;

                return SummarizeOversized(obj);
            }
            catch
            {
                return "{\"_truncated\":true,\"message\":\"Tool result was not valid JSON and was too long to keep.\"}";
            }
        }

        /// <summary>
        /// Drops base64 and other oversized string fields so a later compact step still emits valid JSON.
        /// A raw Substring cut used to hide filePath and every region after the first few.
        /// </summary>
        private static void StripLargeStringFields(Newtonsoft.Json.Linq.JObject obj)
        {
            var drop = new List<string>();
            foreach (var prop in obj.Properties())
            {
                if (prop.Value.Type != Newtonsoft.Json.Linq.JTokenType.String) continue;
                var text = prop.Value.ToString();
                if (text.Length < 400) continue;
                var name = prop.Name;
                var looksEncoded = name.IndexOf("base64", StringComparison.OrdinalIgnoreCase) >= 0
                    || name == "_images"
                    || name == "imageBase64"
                    || (text.Length > 1500 && text.IndexOf(' ') < 0 && text.IndexOf('\n') < 0);
                if (looksEncoded) drop.Add(name);
            }
            if (drop.Count == 0) return;
            foreach (var name in drop) obj.Remove(name);
            obj["_stripped"] = "Removed oversized field(s): " + string.Join(", ", drop);
        }

        private static void TrimJsonArray(Newtonsoft.Json.Linq.JObject obj, string name, int keep)
        {
            var arr = obj[name] as Newtonsoft.Json.Linq.JArray;
            if (arr == null || arr.Count <= keep) return;
            int totalCount = arr.Count;
            var trimmed = new Newtonsoft.Json.Linq.JArray();
            for (int i = 0; i < keep; i++) trimmed.Add(arr[i]);
            obj[name] = trimmed;
            obj["_truncated"] = $"Showing {keep} of {totalCount} {name}";
            if (obj["count"] != null && name != "names") obj["count"] = totalCount;
            if (obj["total"] == null) obj["total"] = totalCount;
        }

        /// <summary>
        /// Directory name pages and mapped rects are the payload. Dropping them left the model
        /// with a summary and no coordinates, which made it call the same tool again.
        /// </summary>
        private static string PreserveStructuredPayload(Newtonsoft.Json.Linq.JObject obj)
        {
            if (obj["names"] is Newtonsoft.Json.Linq.JArray names && names.Count > 0)
            {
                var listing = new Newtonsoft.Json.Linq.JObject();
                CopyJsonField(listing, obj, "success");
                CopyJsonField(listing, obj, "count");
                CopyJsonField(listing, obj, "total");
                CopyJsonField(listing, obj, "offset");
                CopyJsonField(listing, obj, "nextOffset");
                CopyJsonField(listing, obj, "directory");
                CopyJsonField(listing, obj, "_hint");
                listing["names"] = names;
                return listing.ToString(Newtonsoft.Json.Formatting.None);
            }

            if (obj["results"] is Newtonsoft.Json.Linq.JArray results && HasMappedRects(results))
            {
                var mapped = new Newtonsoft.Json.Linq.JObject();
                CopyJsonField(mapped, obj, "success");
                CopyJsonField(mapped, obj, "total");
                CopyJsonField(mapped, obj, "mapped");
                CopyJsonField(mapped, obj, "failed");
                CopyJsonField(mapped, obj, "scale");
                CopyJsonField(mapped, obj, "imagePixelSize");
                CopyJsonField(mapped, obj, "canvasDesignResolution");
                CopyJsonField(mapped, obj, "hint");
                CopyJsonField(mapped, obj, "_hint");
                mapped["results"] = results;
                return mapped.ToString(Newtonsoft.Json.Formatting.None);
            }

            var preview = CompactPreviewLegend(obj);
            if (preview != null) return preview;

            var config = CompactProjectConfig(obj);
            if (config != null) return config;

            var glob = CompactGlobBatchResult(obj);
            if (glob != null) return glob;

            if (obj["path"] != null && obj["sprites"] is Newtonsoft.Json.Linq.JArray)
            {
                var prefab = new Newtonsoft.Json.Linq.JObject();
                CopyJsonField(prefab, obj, "success");
                CopyJsonField(prefab, obj, "path");
                CopyJsonField(prefab, obj, "hierarchy");
                CopyJsonField(prefab, obj, "sprites");
                CopyJsonField(prefab, obj, "fonts");
                var prefabJson = prefab.ToString(Newtonsoft.Json.Formatting.None);
                if (prefabJson.Length <= MaxStructuredToolResultChars) return prefabJson;
            }

            return null;
        }

        private static bool IsStructuredPlanningPayload(Newtonsoft.Json.Linq.JObject obj)
        {
            if (obj == null) return false;
            if (obj["legend"] is Newtonsoft.Json.Linq.JArray) return true;
            if (obj["config"] is Newtonsoft.Json.Linq.JObject) return true;
            if (obj["results"] is Newtonsoft.Json.Linq.JObject) return true;
            if (obj["path"] != null && obj["sprites"] is Newtonsoft.Json.Linq.JArray) return true;
            if (obj["results"] is Newtonsoft.Json.Linq.JArray results && results.Any(IsVisualSearchResultItem))
                return true;
            return false;
        }

        /// <summary>
        /// Contact-sheet legends are the index-to-path map. Dropping them left the model
        /// looking at a numbered image with no asset paths, so it previewed again.
        /// </summary>
        private static string CompactPreviewLegend(Newtonsoft.Json.Linq.JObject obj)
        {
            if (!(obj["legend"] is Newtonsoft.Json.Linq.JArray legend) || legend.Count == 0)
                return null;

            var compactLegend = new Newtonsoft.Json.Linq.JArray();
            foreach (var token in legend)
            {
                if (!(token is Newtonsoft.Json.Linq.JObject item)) continue;
                var row = new Newtonsoft.Json.Linq.JObject();
                CopyJsonField(row, item, "index");
                CopyJsonField(row, item, "assetPath");
                if (item["sliced"] != null && item["sliced"].Type == Newtonsoft.Json.Linq.JTokenType.Boolean
                    && (bool)item["sliced"])
                    row["sliced"] = true;
                if (item["missing"] != null && item["missing"].Type == Newtonsoft.Json.Linq.JTokenType.Boolean
                    && (bool)item["missing"])
                    row["missing"] = true;
                compactLegend.Add(row);
            }

            var compact = new Newtonsoft.Json.Linq.JObject
            {
                ["success"] = obj["success"] ?? true,
                ["count"] = obj["count"] ?? compactLegend.Count,
                ["legend"] = compactLegend
            };
            CopyJsonField(compact, obj, "message");
            var json = compact.ToString(Newtonsoft.Json.Formatting.None);
            if (json.Length <= MaxStructuredToolResultChars) return json;

            var lines = new Newtonsoft.Json.Linq.JArray();
            foreach (var token in compactLegend)
            {
                if (!(token is Newtonsoft.Json.Linq.JObject item)) continue;
                lines.Add((item["index"]?.ToString() ?? "?") + "=" + (item["assetPath"]?.ToString() ?? ""));
            }
            compact["legend"] = lines;
            compact.Remove("message");
            return compact.ToString(Newtonsoft.Json.Formatting.None);
        }

        private static string CompactProjectConfig(Newtonsoft.Json.Linq.JObject obj)
        {
            if (!(obj["config"] is Newtonsoft.Json.Linq.JObject config)) return null;

            var compactConfig = (Newtonsoft.Json.Linq.JObject)config.DeepClone();
            if (compactConfig["referencePrefabs"] is Newtonsoft.Json.Linq.JArray refs)
            {
                var kept = new Newtonsoft.Json.Linq.JArray();
                foreach (var item in refs)
                {
                    var path = item?.ToString();
                    if (!string.IsNullOrWhiteSpace(path)) kept.Add(path);
                }
                compactConfig["referencePrefabs"] = kept;
            }

            StripEmptyConfigFields(compactConfig);
            var compact = new Newtonsoft.Json.Linq.JObject
            {
                ["success"] = obj["success"] ?? true,
                ["config"] = compactConfig
            };
            var json = compact.ToString(Newtonsoft.Json.Formatting.None);
            if (json.Length <= MaxStructuredToolResultChars) return json;

            TrimMappingDescriptions(compactConfig["spriteMapping"] as Newtonsoft.Json.Linq.JArray);
            TrimMappingDescriptions(compactConfig["prefabMapping"] as Newtonsoft.Json.Linq.JArray);
            json = compact.ToString(Newtonsoft.Json.Formatting.None);
            if (json.Length <= MaxStructuredToolResultChars) return json;

            compactConfig.Remove("assetDirectories");
            return compact.ToString(Newtonsoft.Json.Formatting.None);
        }

        private static void StripEmptyConfigFields(Newtonsoft.Json.Linq.JObject config)
        {
            if (config["assetDirectories"] is Newtonsoft.Json.Linq.JArray dirs)
            {
                var kept = new Newtonsoft.Json.Linq.JArray();
                foreach (var item in dirs)
                {
                    if (item is Newtonsoft.Json.Linq.JObject entry)
                    {
                        if (!string.IsNullOrWhiteSpace(entry["path"]?.ToString()))
                            kept.Add(entry);
                    }
                    else if (!string.IsNullOrWhiteSpace(item?.ToString()))
                    {
                        kept.Add(item);
                    }
                }
                if (kept.Count == 0) config.Remove("assetDirectories");
                else config["assetDirectories"] = kept;
            }
        }

        private static void TrimMappingDescriptions(Newtonsoft.Json.Linq.JArray mapping)
        {
            if (mapping == null) return;
            foreach (var token in mapping)
            {
                if (token is Newtonsoft.Json.Linq.JObject item)
                    item.Remove("description");
            }
        }

        private static string CompactGlobBatchResult(Newtonsoft.Json.Linq.JObject obj)
        {
            if (!(obj["results"] is Newtonsoft.Json.Linq.JObject results)) return null;

            string last = null;
            for (int keep = 8; keep >= 3; keep--)
            {
                var compactResults = new Newtonsoft.Json.Linq.JObject();
                foreach (var prop in results.Properties())
                {
                    if (!(prop.Value is Newtonsoft.Json.Linq.JArray paths))
                    {
                        compactResults[prop.Name] = prop.Value.DeepClone();
                        continue;
                    }
                    var kept = new Newtonsoft.Json.Linq.JArray();
                    int limit = Math.Min(keep, paths.Count);
                    for (int i = 0; i < limit; i++) kept.Add(paths[i]);
                    compactResults[prop.Name] = kept;
                    if (paths.Count > limit)
                        compactResults[prop.Name + "_total"] = paths.Count;
                }

                var compact = new Newtonsoft.Json.Linq.JObject
                {
                    ["success"] = obj["success"] ?? true,
                    ["results"] = compactResults
                };
                CopyJsonField(compact, obj, "count");
                var json = compact.ToString(Newtonsoft.Json.Formatting.None);
                if (json.Length <= MaxStructuredToolResultChars) return json;
                last = json;
            }

            return last;
        }

        private static bool HasMappedRects(Newtonsoft.Json.Linq.JArray results)
        {
            foreach (var token in results)
            {
                if (token is Newtonsoft.Json.Linq.JObject item && item["anchoredPosition"] != null)
                    return true;
            }
            return false;
        }

        private static string SummarizeOversized(Newtonsoft.Json.Linq.JObject obj)
        {
            var summary = new Newtonsoft.Json.Linq.JObject();
            CopyJsonField(summary, obj, "success");
            CopyJsonField(summary, obj, "error");
            CopyJsonField(summary, obj, "message");
            CopyJsonField(summary, obj, "filePath");
            CopyJsonField(summary, obj, "width");
            CopyJsonField(summary, obj, "height");
            CopyJsonField(summary, obj, "captureId");
            CopyJsonField(summary, obj, "validCapture");
            CopyJsonField(summary, obj, "count");
            CopyJsonField(summary, obj, "total");
            CopyJsonField(summary, obj, "offset");
            CopyJsonField(summary, obj, "nextOffset");
            CopyJsonField(summary, obj, "_hint");
            CopyJsonField(summary, obj, "_stripped");
            summary["_truncated"] = "Result exceeded the context limit. Large fields were removed; the fields above are intact.";
            var message = summary["message"]?.ToString();
            if (message != null && message.Length > 500)
                summary["message"] = message.Substring(0, 500);
            return summary.ToString(Newtonsoft.Json.Formatting.None);
        }

        private static void CopyJsonField(Newtonsoft.Json.Linq.JObject dest, Newtonsoft.Json.Linq.JObject source, string name)
        {
            if (source[name] != null) dest[name] = source[name].DeepClone();
        }

        /// <summary>
        /// Keeps every visual-search query/region while retaining only the most useful matches.
        /// This avoids cutting the JSON in the middle and hiding later regions from the model.
        /// </summary>
        private static string CompactVisualSearchResult(Newtonsoft.Json.Linq.JObject source, int maxChars)
        {
            if (!(source["results"] is Newtonsoft.Json.Linq.JArray results)) return null;
            if (!results.Any(IsVisualSearchResultItem)) return null;

            for (int matchesPerItem = 3; matchesPerItem >= 1; matchesPerItem--)
            {
                var compact = new Newtonsoft.Json.Linq.JObject
                {
                    ["success"] = source["success"] ?? true
                };
                if (source["totalRegions"] != null) compact["totalRegions"] = source["totalRegions"];
                if (source["totalQueries"] != null) compact["totalQueries"] = source["totalQueries"];

                var compactResults = new Newtonsoft.Json.Linq.JArray();
                foreach (var token in results)
                {
                    if (!(token is Newtonsoft.Json.Linq.JObject item)) continue;
                    compactResults.Add(CompactVisualSearchItem(item, matchesPerItem));
                }

                compact["results"] = compactResults;
                bool lowConfidence = results.OfType<Newtonsoft.Json.Linq.JObject>().Any(
                    item => item["lowConfidence"] != null && (bool)item["lowConfidence"]);
                bool blockedSprite = results.OfType<Newtonsoft.Json.Linq.JObject>().Any(
                    item => item["usableAsSprite"] != null && !(bool)item["usableAsSprite"]);
                if (lowConfidence && blockedSprite)
                    compact["_hint"] = "One or more best matches have low confidence. One or more regions contain other regions and returned no sprite — do not tint a sliced sprite onto those.";
                else if (lowConfidence)
                    compact["_hint"] = "One or more best matches have low confidence; do not apply them as reliable visual matches.";
                else if (blockedSprite)
                    compact["_hint"] = "One or more regions contain other regions and returned no sprite. Do not tint a sliced sprite onto those.";
                compact["_compacted"] = $"Preserved all {compactResults.Count} results with top {matchesPerItem} match(es) each.";
                var json = compact.ToString(Newtonsoft.Json.Formatting.None);
                if (json.Length <= maxChars) return json;
            }

            var minimalResults = new Newtonsoft.Json.Linq.JArray();
            foreach (var token in results)
            {
                if (!(token is Newtonsoft.Json.Linq.JObject item)) continue;
                var row = new Newtonsoft.Json.Linq.JObject();
                if (item["label"] != null) row["label"] = item["label"];
                if (item["query"] != null) row["query"] = item["query"];
                if (item["usableAsSprite"] != null) row["usableAsSprite"] = item["usableAsSprite"];
                string bestPath = null;
                if (item["matches"] is Newtonsoft.Json.Linq.JArray matches && matches.Count > 0
                    && matches[0] is Newtonsoft.Json.Linq.JObject best)
                    bestPath = best["assetPath"]?.ToString();
                if (string.IsNullOrEmpty(bestPath) && item["filenameCandidates"] is Newtonsoft.Json.Linq.JArray names
                    && names.Count > 0)
                    bestPath = names[0]?.ToString();
                if (!string.IsNullOrEmpty(bestPath)) row["assetPath"] = bestPath;
                minimalResults.Add(row);
            }

            var minimal = new Newtonsoft.Json.Linq.JObject
            {
                ["success"] = source["success"] ?? true,
                ["results"] = minimalResults,
                ["_compacted"] = "Kept each region label and its best asset path."
            };
            return minimal.ToString(Newtonsoft.Json.Formatting.None);
        }

        private static bool IsVisualSearchResultItem(Newtonsoft.Json.Linq.JToken token)
        {
            if (!(token is Newtonsoft.Json.Linq.JObject item)) return false;
            return item["matches"] is Newtonsoft.Json.Linq.JArray
                && (item["label"] != null || item["query"] != null);
        }

        private static Newtonsoft.Json.Linq.JObject CompactVisualSearchItem(
            Newtonsoft.Json.Linq.JObject item, int matchesPerItem)
        {
            var compact = new Newtonsoft.Json.Linq.JObject();
            if (item["label"] != null) compact["label"] = item["label"];
            if (item["query"] != null) compact["query"] = item["query"];
            if (item["error"] != null) compact["error"] = item["error"];
            if (item["lowConfidence"] != null) compact["lowConfidence"] = item["lowConfidence"];
            if (item["usableAsSprite"] != null) compact["usableAsSprite"] = item["usableAsSprite"];
            if (item["contains"] != null) compact["contains"] = item["contains"].DeepClone();
            if (item["message"] != null)
            {
                var message = item["message"].ToString();
                compact["message"] = message.Length > 400 ? message.Substring(0, 400) : message;
            }

            var matches = new Newtonsoft.Json.Linq.JArray();
            if (item["matches"] is Newtonsoft.Json.Linq.JArray sourceMatches)
            {
                foreach (var matchToken in sourceMatches.Take(matchesPerItem))
                {
                    if (!(matchToken is Newtonsoft.Json.Linq.JObject match)) continue;
                    var compactMatch = new Newtonsoft.Json.Linq.JObject();
                    if (match["assetPath"] != null) compactMatch["assetPath"] = match["assetPath"];
                    if (match["score"] != null) compactMatch["score"] = match["score"];
                    if (match["confidence"] != null) compactMatch["confidence"] = match["confidence"];
                    if (match["lowConfidence"] != null) compactMatch["lowConfidence"] = match["lowConfidence"];
                    matches.Add(compactMatch);
                }
            }

            compact["count"] = matches.Count;
            compact["matches"] = matches;
            return compact;
        }

        private void CompressIfNeeded()
        {
            DegradeOldImages();

            if (_messages.Count <= SoftLimit) return;

            int protectFrom = _messages.Count - ProtectRecentMessages;
            for (int i = 2; i < protectFrom; i++)
            {
                if (_messages[i].Role != ChatRole.Tool) continue;
                if (_messages[i].WorkingMemory) continue;
                if (_messages[i].Content.Length <= 200) continue;
                if (_messages[i].HasMultimodalContent) continue;
                if (IsCompactVisualSearchResult(_messages[i].Content)) continue;
                if (IsPreservedPlanningResult(_messages[i].Content)) continue;

                _messages[i].Content = SummarizeToolResult(_messages[i].Content);
                _messages[i].ContentParts = null;

                if (_messages.Count <= SoftLimit) return;
            }
        }

        private static bool IsCompactVisualSearchResult(string result)
        {
            try
            {
                var obj = Newtonsoft.Json.Linq.JObject.Parse(result);
                if (!(obj["results"] is Newtonsoft.Json.Linq.JArray results)) return false;
                return results.Any(IsVisualSearchResultItem) || obj["_compacted"] != null;
            }
            catch
            {
                return false;
            }
        }

        private static bool IsPreservedPlanningResult(string result)
        {
            try
            {
                var obj = Newtonsoft.Json.Linq.JObject.Parse(result);
                return IsStructuredPlanningPayload(obj);
            }
            catch
            {
                return false;
            }
        }

        private static string SummarizeToolResult(string result)
        {
            try
            {
                var obj = Newtonsoft.Json.Linq.JObject.Parse(result);
                var summary = new Newtonsoft.Json.Linq.JObject();
                summary["success"] = obj["success"] ?? true;

                if (obj["count"] != null)
                    summary["summary"] = $"Returned {obj["count"]} items";
                else if (obj["message"] != null)
                    summary["summary"] = obj["message"].ToString().Length > 100
                        ? obj["message"].ToString().Substring(0, 100) + "..."
                        : obj["message"];
                else if (obj["error"] != null)
                    summary["summary"] = "Error: " + obj["error"];
                else
                    summary["summary"] = "(compressed)";

                return summary.ToString(Newtonsoft.Json.Formatting.None);
            }
            catch
            {
                if (result.Length > 100)
                    return "{\"summary\":\"" + result.Substring(0, 80).Replace("\"", "'") + "...\"}";
                return result;
            }
        }

        #endregion

        private void Trim()
        {
            while (_messages.Count > MaxMessages && _messages.Count > 1)
            {
                int removeIdx = FindRemovableGroupStart();
                if (removeIdx < 0) break;
                RemoveMessageGroup(removeIdx);
            }
        }

        /// <summary>
        /// Drop completed-phase chatter so the next phase does not resend long search JSON.
        /// System prompt, the original user request, pinned mockup, working memory and the
        /// newest screenshot stay. Full traces remain in the session archive via ArchiveContent
        /// only until this fold; the model no longer needs the raw tool payloads.
        /// </summary>
        public void FoldCompletedPhase(string summary)
        {
            const int keepRecent = 4;
            int folded = 0;
            while (_messages.Count > keepRecent + 2)
            {
                int removeIdx = FindRemovableGroupStart();
                if (removeIdx < 0) break;
                if (removeIdx >= _messages.Count - keepRecent) break;
                RemoveMessageGroup(removeIdx);
                folded++;
            }

            if (!string.IsNullOrWhiteSpace(summary))
            {
                var note = new ChatMessage(ChatRole.User, summary)
                {
                    ArchiveContent = summary,
                    Injected = true
                };
                Stamp(note);
                int insertAt = _messages.Count > 0 && _messages[0].Role == ChatRole.System ? 1 : 0;
                while (insertAt < _messages.Count && (_messages[insertAt].WorkingMemory || _messages[insertAt].PinImage))
                    insertAt++;
                int archiveAt = insertAt < _messages.Count ? _archive.IndexOf(_messages[insertAt]) : -1;
                _messages.Insert(insertAt, note);
                if (archiveAt >= 0) _archive.Insert(archiveAt, note);
                else _archive.Add(note);
            }

            DegradeOldImages();
            if (folded > 0)
                Logging.ConsoleLogger.Log($"[MessageHistory] Folded {folded} completed-phase message group(s).");
        }

        /// <summary>
        /// Finds the start index of the earliest removable message group.
        /// Never removes index 0 (system prompt) or index 1 (first user message).
        /// </summary>
        private int FindRemovableGroupStart()
        {
            bool keptFirstUser = false;
            for (int i = 1; i < _messages.Count; i++)
            {
                var msg = _messages[i];
                if (msg.Role == ChatRole.System) continue;
                if (msg.WorkingMemory || msg.PinImage) continue;
                if (!keptFirstUser && msg.Role == ChatRole.User && !msg.Injected)
                {
                    keptFirstUser = true;
                    continue;
                }
                if (msg.Role == ChatRole.Tool) continue;
                return i;
            }
            return -1;
        }

        /// <summary>
        /// Removes a message at the given index. If it's an assistant message with tool_calls,
        /// also removes all immediately following tool result messages that belong to it.
        /// </summary>
        private void RemoveMessageGroup(int startIdx)
        {
            var msg = _messages[startIdx];
            msg.Folded = true;
            _messages.RemoveAt(startIdx);

            if (msg.Role != ChatRole.Assistant || msg.ToolCalls == null || msg.ToolCalls.Count == 0)
                return;

            var toolCallIds = new HashSet<string>();
            foreach (var tc in msg.ToolCalls)
            {
                if (!string.IsNullOrEmpty(tc.Id))
                    toolCallIds.Add(tc.Id);
            }

            while (startIdx < _messages.Count
                   && _messages[startIdx].Role == ChatRole.Tool
                   && toolCallIds.Contains(_messages[startIdx].ToolCallId))
            {
                _messages[startIdx].Folded = true;
                _messages.RemoveAt(startIdx);
            }
        }
    }
}
