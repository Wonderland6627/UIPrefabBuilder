using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using Indey.UIPrefabBuilder.Config;
using Indey.UIPrefabBuilder.Indexing;
using Indey.UIPrefabBuilder.Logging;
using Indey.UIPrefabBuilder.Skills;
using Indey.UIPrefabBuilder.Transaction;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;

namespace Indey.UIPrefabBuilder.Core
{
    public class AgentEngine : IDisposable
    {
        private readonly BuilderSettings _settings;
        private readonly MessageHistory _history = new MessageHistory();
        private readonly ToolRegistry _toolRegistry = new ToolRegistry();
        private readonly TransactionManager _txManager = new TransactionManager();
        private LLMClient _llm;
        private AgentLanguage _promptLanguage;

        private AgentState _state = AgentState.Idle;
        private CancellationTokenSource _cts;
        private string _pendingMessage;
        private int _currentStep;
        private int _consecutiveEmptySearches;
        private int _cumulativeEmptySearches;
        private int _totalSearchSteps;
        private int _totalBuildSteps;
        private bool _searchBudgetWarningInjected;
        private int _postBuildSearchSteps;
        private bool _postBuildNudgeInjected;
        // Reminders that only push the agent through the capture → analyze → verdict protocol are
        // budgeted separately from the fix rounds, so protocol chatter can never eat the budget that
        // exists for actually correcting the UI.
        private int _protocolNudgeCount;
        private const int MaxProtocolNudges = 12;
        private int _emptyResponseNudgeCount;
        private const int MaxEmptyResponseNudges = 2;
        // Fix reminders injected since the last tool call. Reset by any tool activity, so this only
        // grows while the model answers with plain text and ignores the instruction.
        private int _consecutiveFixNudges;
        private const int MaxConsecutiveFixNudges = 2;
        private bool _didAnalyzeScreenshot;
        private string _latestScreenshotPath;
        private string _latestCaptureId;
        private string _lastAnalyzedScreenshotPath;
        private bool _screenshotCaptureFailed;
        private string _verdictScreenshotPath;
        private bool _verdictMatches;
        private string _verdictIssues;
        private int _verdictFixRounds;
        private bool _unresolvedSummaryRequested;
        private const int MaxVerdictFixRounds = 3;
        private readonly Dictionary<string, string> _searchCache = new Dictionary<string, string>();
        private const int HardCap = 50;
        private const int MaxConsecutiveEmptySearches = 6;
        private const int MaxCumulativeEmptySearches = 10;
        private const int SearchBudgetSoft = 10;
        private const int SearchBudgetHard = 25;
        private const int PostBuildSearchBudget = 3;
        private const int ResolveAssetsSoftSteps = 8;
        private const int ResolveAssetsHardSteps = 12;
        private const int ResolvePreviewBudget = 8;
        private const int ResolveSubmitGraceSteps = 2;
        private string _designImagePath;
        private string _designImageAssetPath;
        private AgentPhase _phase = AgentPhase.Idle;
        private bool _reviewPlan;
        private string _previousVerdictIssues;
        private int _stallRounds;
        private int _planningNudgeCount;
        private const int MaxPlanningNudges = 1;
        private bool _buildTxBegun;
        private int _resolvePreviewCalls;
        private int _resolveHardAtStep;
        private bool _resolveSoftNudgeInjected;
        private bool _resolveHardNudgeInjected;
        private int _taskPromptTokens;
        private int _taskCompletionTokens;
        private DateTime _phaseStartedAt;
        private int _phaseStartStep;
        private readonly Dictionary<AgentPhase, PhaseStats> _phaseStats = new Dictionary<AgentPhase, PhaseStats>();

        private sealed class PhaseStats
        {
            public int Steps;
            public int PromptTokens;
            public int CompletionTokens;
            public double Seconds;
        }

        // Camera manipulation guard: block execute_code calls that try to modify camera settings
        private int _consecutiveCameraAttempts;
        private static readonly string[] CameraBlockedKeywords = {
            "Camera.main", "clearFlags", "cullingMask",
            "Camera.orthographic", "Camera.depth", "Camera.orthographicSize",
            "camera.clearFlags", "camera.cullingMask", "camera.orthographic",
            "camera.depth", "camera.orthographicSize"
        };

        // Consecutive single-search detection: nudge agent to use batch tools
        private int _consecutiveSingleSearchCalls;
        private const int MaxConsecutiveSingleSearchBeforeNudge = 3;
        private bool _batchSearchNudgeInjected;

        // execute_code dedup: detect repeated similar code submissions
        private readonly List<string> _recentExecuteCodes = new List<string>();
        private int _consecutiveSimilarCodeCount;
        private const int MaxConsecutiveSimilarCode = 3;

        // Post-analyze_screenshot guardrail: detect execute_code spirals after screenshot analysis
        private bool _lastStepWasAnalyzeScreenshot;
        private int _postAnalyzeExecuteCodeCount;
        private const int MaxPostAnalyzeExecuteCode = 5;

        public AgentState State => _state;
        public AgentPhase Phase => _phase;
        public int TaskTokenTotal => _taskPromptTokens + _taskCompletionTokens;
        public string PipelineStatusLine =>
            _phase + "  step=" + _currentStep + "  tokens=" + TaskTokenTotal;
        public bool ReviewPlan
        {
            get => _reviewPlan;
            set
            {
                _reviewPlan = value;
                PlanWorkingMemory.ReviewEnabled = value;
            }
        }
        public string TaskAssetScope
        {
            get => PlanWorkingMemory.TaskAssetScope;
            set => PlanWorkingMemory.TaskAssetScope = value;
        }
        public MessageHistory History => _history;
        public ToolRegistry Tools => _toolRegistry;
        public string LatestCode { get; private set; } = "";
        public string LatestThinking { get; private set; } = "";
        public ContextUsageSnapshot LatestContextUsage { get; private set; }
        private JArray _lastToolDefinitions;

        public event Action<AgentState> OnStateChanged;
        public event Action<string> OnStreamToken;
        public event Action<string> OnThinkingToken;
        public event Action<string> OnThinking;
        public event Action<string> OnComplete;
        public event Action<string> OnError;
        public event Action<ActionResult> OnExecuted;
        public event Action<string, string, string> OnToolCall;
        public event Action<string> OnDirective;
        public event Action<string, UIExecutionPlan, bool> OnPlanSubmitted;

        public AgentEngine(BuilderSettings settings)
        {
            _settings = settings;
            _llm = new LLMClient(settings);
            _toolRegistry.Rebuild();
            RebuildSystemPrompt();
            RecalculateContextUsage();
        }

        public void Refresh()
        {
            _toolRegistry.Rebuild();
            _lastToolDefinitions = null;
            _taskPromptTokens = 0;
            _taskCompletionTokens = 0;
            RebuildSystemPrompt();
            RecalculateContextUsage();
        }

        /// <summary>
        /// Rebuilds the live context-usage snapshot from the current history, last tool
        /// definitions, and the newest assistant <c>prompt_tokens</c> when available.
        /// </summary>
        public void RecalculateContextUsage()
        {
            if (_lastToolDefinitions == null)
                _lastToolDefinitions = _toolRegistry.DefinitionsFor(PrefabWorkflowContext.Mode);
            LatestContextUsage = ContextUsageTracker.Build(
                _history.Messages,
                _lastToolDefinitions,
                _settings,
                _taskPromptTokens,
                _taskCompletionTokens);
        }

        public void StartTask(string msg)
        {
            StartTask(msg, PrefabWorkflowMode.Auto, null);
        }

        public void StartTask(string msg, PrefabWorkflowMode mode, GameObject selected)
        {
            if (string.IsNullOrWhiteSpace(msg)) return;
            if (_state == AgentState.WaitingPlanApproval)
            {
                RevisePlan(msg);
                return;
            }
            if (_state != AgentState.Idle && _state != AgentState.Error
                && _state != AgentState.WaitingConfirmation && _state != AgentState.Completed)
                return;
            if (BlockResume()) return;

            var keptDesign = DesignImageContext.CurrentAssetPath;
            _pendingMessage = msg;
            _history.BeginTask(Guid.NewGuid().ToString("N"));
            ResetStepCounters();
            PrefabWorkflowContext.Begin(mode, msg, selected);
            _toolRegistry.BeginTask();
            DesignImageContext.BeginTextTask();
            if (!string.IsNullOrEmpty(keptDesign))
                DesignImageContext.CurrentAssetPath = keptDesign;
            SessionImageArchive.RestoreDesignContext();
            RebuildSystemPrompt();

            var effectiveMax = EffectiveMaxSteps;
            ConsoleLogger.Log($"=== NEW TASK === task={_history.CurrentTaskId}");
            LogTaskConfig(effectiveMax);
            LogProjectRulesForTask();
            ConsoleLogger.LogBlock("SYSTEM_PROMPT", _history.Messages.Count > 0 && _history.Messages[0].Role == ChatRole.System ? _history.Messages[0].Content : "(none)");
            ConsoleLogger.LogBlock("USER_REQUEST", msg);

            _cts?.Cancel();
            _cts = new CancellationTokenSource();

            LogMessageAudit("user", _history.AddUser(_pendingMessage));
            BeginPipeline(hasDesignImage: false);
            TransitionTo(AgentState.Thinking);
        }

        public void StartTask(string msg, List<string> imagePaths)
        {
            StartTask(msg, imagePaths, PrefabWorkflowMode.Auto, null);
        }

        public void StartTask(string msg, List<string> imagePaths, PrefabWorkflowMode mode, GameObject selected)
        {
            if (imagePaths == null || imagePaths.Count == 0)
            {
                StartTask(msg, mode, selected);
                return;
            }

            if (_state == AgentState.WaitingPlanApproval)
            {
                RevisePlan(string.IsNullOrWhiteSpace(msg) ? "Please revise the current plan." : msg);
                return;
            }
            if (_state != AgentState.Idle && _state != AgentState.Error
                && _state != AgentState.WaitingConfirmation && _state != AgentState.Completed)
                return;
            if (BlockResume()) return;

            var textContent = string.IsNullOrWhiteSpace(msg)
                ? "Please analyze the attached design mockup(s) and build the UI."
                : msg;

            _pendingMessage = textContent;
            _history.BeginTask(Guid.NewGuid().ToString("N"));
            ResetStepCounters();
            PrefabWorkflowContext.Begin(mode, textContent, selected);
            _toolRegistry.BeginTask();
            RebuildSystemPrompt();

            var effectiveMax = EffectiveMaxSteps;
            ConsoleLogger.Log($"=== NEW TASK (with {imagePaths.Count} image(s)) === task={_history.CurrentTaskId}");
            LogTaskConfig(effectiveMax);
            LogProjectRulesForTask();
            ConsoleLogger.LogBlock("USER_REQUEST", textContent + $"\n[Attached: {imagePaths.Count} image(s)]");

            _cts?.Cancel();
            _cts = new CancellationTokenSource();

            var parts = new List<ContentPart>
            {
                new ContentPart { Type = "text", Text = textContent }
            };
            foreach (var path in imagePaths)
            {
                try
                {
                    var bytes = File.ReadAllBytes(path);
                    var archived = SessionImageArchive.Backup("user", path, bytes);
                    var b64 = Convert.ToBase64String(bytes);
                    var mime = GetMimeType(Path.GetExtension(path));
                    parts.Add(new ContentPart
                    {
                        Type = "image_url",
                        SourcePath = string.IsNullOrEmpty(archived) ? path : archived,
                        ImageUrl = new ImageUrl
                        {
                            Url = $"data:{mime};base64,{b64}",
                            Detail = "high"
                        }
                    });
                    ConsoleLogger.Log($"[Agent] Attached image: {Path.GetFileName(path)} ({bytes.Length / 1024}KB)");
                }
                catch (Exception e)
                {
                    ConsoleLogger.Error($"[Agent] Failed to read image {path}: {e.Message}");
                }
            }

            _designImagePath = imagePaths.Count > 0 ? imagePaths[0] : null;
            _designImageAssetPath = EnsureDesignImageAssetPath(_designImagePath);
            RememberDesignArchiveAlias(_designImagePath, _designImageAssetPath);
            DesignImageContext.CurrentAssetPath = _designImageAssetPath;
            DesignImageContext.BeginImageTask();
            TryFillDesignImageSize(_designImagePath, _designImageAssetPath);
            RebuildSystemPrompt(); // refresh with design-mockup-aware Verify / Analysis sections
            ConsoleLogger.LogBlock("SYSTEM_PROMPT", _history.Messages.Count > 0 && _history.Messages[0].Role == ChatRole.System ? _history.Messages[0].Content : "(none)");

            _history.AddUserMultimodal(parts, pinImage: true);
            if (_history.Count > 0)
                LogMessageAudit("user", _history.Messages[_history.Count - 1]);

            var meta = BuildDesignImageMetaBlock();
            if (!string.IsNullOrEmpty(meta))
            {
                ConsoleLogger.LogBlock("DESIGN_META", meta);
                InjectDirective(meta);
            }
            BeginPipeline(hasDesignImage: true);
            TransitionTo(AgentState.Thinking);
        }

        private static void TryFillDesignImageSize(string rawPath, string assetPath)
        {
            DesignImageContext.Width = 0;
            DesignImageContext.Height = 0;

            string fullPath = null;
            try
            {
                if (!string.IsNullOrEmpty(assetPath))
                {
                    var projectRoot = Path.GetDirectoryName(Application.dataPath);
                    fullPath = Path.Combine(projectRoot, assetPath);
                }
                if ((fullPath == null || !File.Exists(fullPath)) && !string.IsNullOrEmpty(rawPath) && File.Exists(rawPath))
                    fullPath = rawPath;

                if (fullPath == null || !File.Exists(fullPath)) return;

                var bytes = File.ReadAllBytes(fullPath);
                var tex = new Texture2D(2, 2, TextureFormat.RGBA32, false);
                if (ImageConversion.LoadImage(tex, bytes, false))
                {
                    DesignImageContext.Width = tex.width;
                    DesignImageContext.Height = tex.height;
                }
                UnityEngine.Object.DestroyImmediate(tex);
            }
            catch (Exception e)
            {
                ConsoleLogger.Error($"[Agent] Failed to read design image size: {e.Message}");
            }
        }

        private static string BuildDesignImageMetaBlock()
        {
            var cfg = ProjectConfig.Current;
            int dw = cfg?.basicInfo?.designWidth > 0 ? cfg.basicInfo.designWidth : 1920;
            int dh = cfg?.basicInfo?.designHeight > 0 ? cfg.basicInfo.designHeight : 1080;
            var sb = new StringBuilder();
            sb.AppendLine("[DesignImageMeta]");
            if (!string.IsNullOrEmpty(DesignImageContext.CurrentAssetPath))
                sb.AppendLine($"assetPath={DesignImageContext.CurrentAssetPath}");
            if (DesignImageContext.HasSize)
                sb.AppendLine($"pixelSize={DesignImageContext.Width}x{DesignImageContext.Height}");
            else
                sb.AppendLine("pixelSize=unknown");
            sb.AppendLine($"canvasDesignResolution={dw}x{dh}");
            sb.AppendLine("coordHint=normalized(0-1,top-left) -> canvas pixels via map_design_rect / map_design_rect_batch");
            sb.Append("Do NOT guess approximate positions — call map_design_rect(_batch) before set_rect_transform_batch.");
            return sb.ToString();
        }

        /// <summary>
        /// The Assets copy and the original attachment are the same bytes. Record the Assets
        /// path against the archive so tools can still open the mockup after that copy is deleted.
        /// </summary>
        private static void RememberDesignArchiveAlias(string rawPath, string assetPath)
        {
            if (string.IsNullOrEmpty(assetPath)) return;
            try
            {
                var full = SessionImageArchive.Resolve(rawPath) ?? SessionImageArchive.Resolve(assetPath);
                if (string.IsNullOrEmpty(full)) return;
                SessionImageArchive.Backup("reference", assetPath, File.ReadAllBytes(full));
            }
            catch (Exception e)
            {
                ConsoleLogger.Error("[Archive] Failed to alias design image: " + e.Message);
            }
        }

        /// <summary>
        /// Ensures the raw design mockup image (which may live outside Assets/, e.g. a temp
        /// clipboard/attachment path) is copied into Assets/Screenshots/ so it has a stable
        /// Assets-relative path that both `analyze_screenshot` (referenceImagePath) and the
        /// new region-based visual matching tools (crop_design_image, match_sprite_by_region)
        /// can read from. Returns the Assets-relative path, or null if there is no image.
        /// </summary>
        private string EnsureDesignImageAssetPath(string rawImagePath)
        {
            if (string.IsNullOrEmpty(rawImagePath)) return null;

            try
            {
                var projectRoot = Path.GetDirectoryName(Application.dataPath);
                var normalized = rawImagePath.Replace("\\", "/");
                var normalizedRoot = projectRoot?.Replace("\\", "/") ?? "";

                if (normalized.StartsWith(normalizedRoot) && normalized.Contains("/Assets/"))
                {
                    var assetsIdx = normalized.IndexOf("/Assets/", StringComparison.Ordinal);
                    return normalized.Substring(assetsIdx + 1);
                }

                var screenshotDir = "Assets/Screenshots";
                var destName = "design_reference_" + Path.GetFileName(rawImagePath);
                var destPath = Path.Combine(projectRoot, screenshotDir, destName);
                if (!File.Exists(destPath) && File.Exists(rawImagePath))
                {
                    var dir = Path.GetDirectoryName(destPath);
                    if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
                    File.Copy(rawImagePath, destPath, true);
                    AssetDatabase.Refresh();
                }
                return screenshotDir + "/" + destName;
            }
            catch (Exception e)
            {
                ConsoleLogger.Error($"[Agent] Failed to stage design reference image: {e.Message}");
                return null;
            }
        }

        private static string GetMimeType(string ext)
        {
            switch (ext?.ToLowerInvariant())
            {
                case ".png": return "image/png";
                case ".jpg": case ".jpeg": return "image/jpeg";
                case ".webp": return "image/webp";
                case ".bmp": return "image/bmp";
                default: return "image/png";
            }
        }

        public void Cancel()
        {
            bool running = _state == AgentState.Thinking || _state == AgentState.CallingTool
                || _state == AgentState.WaitingForLLM || _state == AgentState.BuildingContext
                || _state == AgentState.Compiling || _state == AgentState.Executing
                || _state == AgentState.ObservingResult || _state == AgentState.ExtractingCode
                || _state == AgentState.WaitingConfirmation
                || _state == AgentState.WaitingPlanApproval;
            _cts?.Cancel();
            if (running)
                ConsoleLogger.Log("Task stopped by user");
            PrefabWorkflowContext.ClearPendingEdit();
            TransitionTo(AgentState.Idle);
        }

        public void Confirm()
        {
            if (_state != AgentState.WaitingConfirmation || !PrefabWorkflowContext.HasPendingEdit)
            {
                TransitionTo(AgentState.Idle);
                return;
            }

            var path = PrefabWorkflowContext.GrantPendingEdit();
            InjectDirective(
                "The user confirmed. You may now save_as_prefab over the existing prefab '" + path +
                "' only. Do not modify any other existing prefab.");
            ConsoleLogger.Log("[Agent] User allowed prefab edit: " + path);
            TransitionTo(AgentState.Thinking);
        }

        public void Rollback()
        {
            if (_state == AgentState.WaitingConfirmation && PrefabWorkflowContext.HasPendingEdit)
            {
                var path = PrefabWorkflowContext.PendingEditPath;
                PrefabWorkflowContext.ClearPendingEdit();
                InjectDirective(
                    "The user refused editing '" + path + "'. Do not modify that prefab. " +
                    "Save the UI with save_as_prefab at a path that does not already exist.");
                ConsoleLogger.Log("[Agent] User refused prefab edit: " + path);
                TransitionTo(AgentState.Thinking);
                return;
            }

            _txManager.RollbackLast();
            TransitionTo(AgentState.Idle);
        }

        private void BeginPipeline(bool hasDesignImage)
        {
            PlanWorkingMemory.ReviewEnabled = _reviewPlan;
            SetPhase(hasDesignImage ? AgentPhase.PlanStructure : AgentPhase.ResolveAssets);
            RebuildSystemPrompt();
            ConsoleLogger.Log($"[Pipeline] start phase={_phase}, reviewPlan={_reviewPlan}, scope={PlanWorkingMemory.TaskAssetScope ?? "(none)"}");
        }

        private void SetPhase(AgentPhase phase)
        {
            if (_phase != AgentPhase.Idle && _phase != phase)
            {
                ClosePhaseStats();
                _history.FoldCompletedPhase(
                    "[PHASE FOLDED] " + _phase + " finished. Continue in " + phase +
                    ". Use the pinned working memory (measurements, project config, prefab summaries, latest sprite matches/preview legend, and UIExecutionPlan). Do not repeat earlier searches.");
            }
            _phase = phase;
            _phaseStartedAt = DateTime.Now;
            _phaseStartStep = _currentStep;
            if (phase == AgentPhase.ResolveAssets)
            {
                _resolvePreviewCalls = 0;
                _resolveHardAtStep = 0;
                _resolveSoftNudgeInjected = false;
                _resolveHardNudgeInjected = false;
            }
            if (!_phaseStats.ContainsKey(phase))
                _phaseStats[phase] = new PhaseStats();
            RebuildSystemPrompt();
            ConsoleLogger.Log($"[Pipeline] phase={_phase}");
        }

        private void ClosePhaseStats()
        {
            if (!_phaseStats.TryGetValue(_phase, out var stats)) return;
            stats.Seconds += Math.Max(0, (DateTime.Now - _phaseStartedAt).TotalSeconds);
            stats.Steps += Math.Max(0, _currentStep - _phaseStartStep);
            ConsoleLogger.Log($"[Pipeline] phase={_phase} steps={stats.Steps} seconds={stats.Seconds:0.0} promptTokens={stats.PromptTokens} completionTokens={stats.CompletionTokens}");
        }

        private void LogPhaseTotals()
        {
            foreach (var pair in _phaseStats)
            {
                var stats = pair.Value;
                ConsoleLogger.Log($"[Pipeline] total phase={pair.Key} steps={stats.Steps} seconds={stats.Seconds:0.0} promptTokens={stats.PromptTokens} completionTokens={stats.CompletionTokens}");
            }
        }

        private void AccumulatePhaseTokens(int prompt, int completion)
        {
            if (!_phaseStats.TryGetValue(_phase, out var stats))
            {
                stats = new PhaseStats();
                _phaseStats[_phase] = stats;
            }
            stats.PromptTokens += Math.Max(0, prompt);
            stats.CompletionTokens += Math.Max(0, completion);
        }

        private void AppendPipelinePrompt(StringBuilder sb)
        {
            sb.AppendLine("## PIPELINE PHASE (MANDATORY)");
            sb.AppendLine("Current phase: " + _phase);
            sb.AppendLine("Do not skip phases. Planning is read-only: do not create or modify scene objects until the Build phase.");
            switch (_phase)
            {
                case AgentPhase.PlanStructure:
                    sb.AppendLine("- Measure every distinct mockup region with map_design_rect_batch.");
                    sb.AppendLine("- Read project config and inspect reference prefabs with inspect_prefab_summary.");
                    sb.AppendLine("- Then stop calling PlanStructure tools. The system will move you to ResolveAssets.");
                    break;
                case AgentPhase.ResolveAssets:
                    sb.AppendLine("- If the user is only greeting, asking who you are or what you can do, asking a conceptual question, or requesting read-only analysis, reply in text and do not call tools. Do not call submit_ui_plan and do not invent an empty plan.");
                    sb.AppendLine("- Match sprites with match_sprite_by_region_batch first, then search_sprites_by_text_batch if needed.");
                    sb.AppendLine("- Call preview_sprites_sheet and LOOK at the contact sheet before choosing a sprite.");
                    sb.AppendLine("- After a few search/preview rounds, call submit_ui_plan once. Every sprite slot needs a path or a missing binding with analysis for manual assignment. Keep human intent in summary, precise execution data in hierarchyNodes and spriteBindings.");
                    break;
                case AgentPhase.Build:
                    sb.AppendLine("- Build exactly the locked UIExecutionPlan. Do not invent a different hierarchy.");
                    sb.AppendLine("- Use create_batch / set_rect_transform_batch / set_image_batch / set_text_properties_batch.");
                    sb.AppendLine("- Use get_ui_state_digest on the root once instead of repeated inspect_components or child digest calls.");
                    sb.AppendLine("- After the first complete build, call take_screenshot(analyze=true) to enter verification.");
                    break;
                case AgentPhase.VerifyAndFix:
                    sb.AppendLine("- Chain: take_screenshot(analyze=true) → report_visual_verdict (skip separate analyze_screenshot).");
                    sb.AppendLine("- get_ui_state_digest on the root already returns all descendant nodes; do not re-query child subtrees.");
                    sb.AppendLine("- Fix only named mismatches. At most 3 fix rounds. If a sprite is wrong, preview_sprites_sheet once.");
                    break;
                case AgentPhase.Finalize:
                    sb.AppendLine("- Stop editing. Call save_as_prefab / apply_prefab directly (no extra get_ui_state_digest needed), then summarize remaining differences honestly.");
                    break;
            }
            sb.AppendLine();
        }

        public void ResetSession()
        {
            _cts?.Cancel();
            ResetStepCounters();
            _pendingMessage = null;
            _lastToolDefinitions = null;
            PrefabWorkflowContext.Begin(PrefabWorkflowMode.Auto, null, null);
            TransitionTo(AgentState.Idle);
        }

        public void RestoreDraft(UIExecutionPlan plan, PrefabWorkflowMode mode, string applyTarget, string originalHierarchyPath, string scope)
        {
            if (plan == null || plan.locked || !string.IsNullOrEmpty(_history.ResumeBlockedReason)) return;
            _cts = new CancellationTokenSource();
            _designImageAssetPath = DesignImageContext.CurrentAssetPath;
            PrefabWorkflowContext.Restore(mode, applyTarget, originalHierarchyPath);
            TaskAssetScope = scope;
            ReviewPlan = true;
            _toolRegistry.BeginTask();
            PlanWorkingMemory.Restore(plan);
            SetPhase(AgentPhase.PlanApproval);
            TransitionTo(AgentState.WaitingPlanApproval);
        }

        public void ApprovePlan(UIExecutionPlan lockedPlan)
        {
            if (_state != AgentState.WaitingPlanApproval || PlanWorkingMemory.Current?.locked != false) return;
            if (lockedPlan?.locked != true || lockedPlan.Validate() != null || BlockResume()) return;
            PlanWorkingMemory.Restore(lockedPlan);
            EnsureBuildTransaction();
            InjectDirective("The user clicked Build. Use the approved plan in working memory, including any manual edits, instead of the earlier draft.");
            SetPhase(AgentPhase.Build);
            ConsoleLogger.Log("[Pipeline] User approved plan.");
            TransitionTo(AgentState.Thinking);
        }

        public void CancelPlan()
        {
            if (_state != AgentState.WaitingPlanApproval) return;
            PlanWorkingMemory.Reset();
            _phase = AgentPhase.Idle;
            ConsoleLogger.Log("[Pipeline] User cancelled plan.");
            TransitionTo(AgentState.Idle);
        }

        public void RevisePlan(string message)
        {
            if (_state != AgentState.WaitingPlanApproval) return;
            if (string.IsNullOrWhiteSpace(message)) return;
            ReviewPlan = true;
            LogMessageAudit("user", _history.AddUser(message));
            InjectDirective("The user asked to revise the plan. Stay read-only. Update the plan and call submit_ui_plan again. User note: " + message);
            SetPhase(AgentPhase.ResolveAssets);
            TransitionTo(AgentState.Thinking);
        }

        private void RebuildSystemPrompt()
        {
            var sb = new StringBuilder();

            // ── Identity ──
            sb.AppendLine("You are **UIPrefabBuilder**, a Unity Editor AI agent specialized in UGUI and UI Prefab workflows.");
            sb.AppendLine("You think step-by-step, verify your work visually, and self-correct when issues are found.");
            sb.AppendLine();
            sb.AppendLine("## OUTPUT LANGUAGE");
            sb.AppendLine($"Use {_settings.OutputLanguageName} for all user-facing prose, including replies, questions, progress updates, any visible thinking summaries and final reports, regardless of the input or conversation language.");
            sb.AppendLine("This also applies to the Markdown brief in submit_ui_plan.summary and hierarchyNodes.notes.");
            sb.AppendLine("Do not translate tool names, JSON keys, enum values, identifiers, paths or code. Preserve UI text from the request or mockup unless the user asks to translate it.");
            sb.AppendLine();
            AppendPrefabWorkflowPrompt(sb);
            AppendPipelinePrompt(sb);
            AppendCoreRules(sb);
            AppendPhaseGuide(sb);

            // ── Project Config ──
            var projectConfig = Config.ProjectConfig.Current;
            if (projectConfig != null && projectConfig.HasAnyConfig())
            {
                sb.AppendLine();
                sb.Append(projectConfig.BuildPromptSection());
            }

            if (PrefabWorkflowContext.Mode != PrefabWorkflowMode.Auto)
            {
                sb.AppendLine();
                sb.AppendLine("PREFAB WORKFLOW MODE overrides Prefab Mapping. Do not instantiate a mapped prefab unless the mode section above explicitly allows that exact asset.");
            }

            _history.SetSystemPrompt(sb.ToString());
            _promptLanguage = _settings.OutputLanguage;
            ConsoleLogger.Log($"[Pipeline] systemPromptChars={sb.Length} phase={_phase}");
            RecalculateContextUsage();
        }

        private void AppendCoreRules(StringBuilder sb)
        {
            sb.AppendLine("## CORE RULES");
            sb.AppendLine("- Use only the tools provided for the current phase. Planning is read-only.");
            sb.AppendLine("- Prefer batch tools. Do not repeat an identical search.");
            sb.AppendLine("- Never delete files or assets. Never quit Unity.");
            sb.AppendLine("- save_as_prefab creates a new prefab and refuses an existing path. New mode must request_prefab_edit before overwrite.");
            sb.AppendLine("- apply_prefab is Modify-only and only for the confirmed prefab.");
            sb.AppendLine("- If the user only asked for analysis, stay read-only and answer; do not build.");
            sb.AppendLine("- If the user is greeting, asking about identity/capabilities, asking a conceptual question, or requesting read-only analysis, answer in text. Do not call submit_ui_plan and do not create an empty plan.");
            sb.AppendLine("- Target objects by name, path Canvas/Panel/Title, or instanceId #12345.");
            sb.AppendLine();
        }

        private void AppendPhaseGuide(StringBuilder sb)
        {
            sb.AppendLine("## PHASE GUIDE");
            switch (_phase)
            {
                case AgentPhase.PlanStructure:
                    sb.AppendLine("- Inventory every visual part on the mockup: backgrounds, header, icons, texts, buttons, overlay.");
                    sb.AppendLine("- Measure each part with map_design_rect_batch. Do not guess pixel sizes.");
                    sb.AppendLine("- Call get_project_config and inspect_prefab_summary on reference/sub-component prefabs.");
                    sb.AppendLine("- Stay read-only. After measuring, the system moves you to ResolveAssets.");
                    break;
                case AgentPhase.ResolveAssets:
                    sb.AppendLine("- If the request is not a UI build or edit, answer in text. Do not search, preview, or submit a plan.");
                    sb.AppendLine("- Match every distinct sprite with match_sprite_by_region_batch. Pass role=bg/header/button/icon/frame/bar.");
                    sb.AppendLine("- A box that contains other measured parts is not a sprite. Match the parts, or a frame-edge box.");
                    sb.AppendLine("- Call preview_sprites_sheet and look at the numbered contact sheet before choosing.");
                    sb.AppendLine("- Never leave a missing graphic only in prose. Submit each distinct missing asset with slot, nodeName, missing=true, assetPath='', and analysis describing its appearance, usage and why matching failed. Separate icon and background nodes, including inside reused prefabs. Share slots only for identical art.");
                    sb.AppendLine("- Use #RRGGBB or #RRGGBBAA for colors in prose and nodes. Do not give intentional flat fills or masks a missing sprite slot.");
                    sb.AppendLine("- Write summary as a concise Markdown plan for a person to review and edit. Start with a descriptive heading. Explain the user's intended outcome, what will change and what must stay intact. Outline concrete steps by UI region, reuse decisions and observable acceptance checks.");
                    sb.AppendLine("- Adapt the length to the task. Mention real ambiguities, assumptions and visible fallback effects only when relevant. Avoid templates, tool logs and repeating node data. For edits, describe only the affected subtree.");
                    sb.AppendLine("- After the preview budget, submit even if some slots are still missing.");
                    break;
                case AgentPhase.Build:
                    sb.AppendLine("- Build exactly the locked UIExecutionPlan. Keep sibling order so later panels do not cover the header.");
                    sb.AppendLine("- create_batch, then set_rect_transform_batch using measured canvas sizes.");
                    sb.AppendLine("- set_image_batch: type=Sliced for 9-slice frames. Empty spritePath clears a sprite.");
                    sb.AppendLine("- set_text_properties_batch: always pass text, alignment, fontSize. Titles are usually Center.");
                    sb.AppendLine("- Tabs use create_tab_bar, choosable cells use create_toggle, name rows use create_inputfield, bars use create_slider.");
                    sb.AppendLine("- instantiate_prefab only when the mode allows that SubComponent.");
                    sb.AppendLine("- Inspect with get_ui_state_digest, not repeated inspect_components.");
                    sb.AppendLine("- After the first complete build, call take_screenshot(analyze=true).");
                    break;
                case AgentPhase.VerifyAndFix:
                    sb.AppendLine("- Chain: take_screenshot(analyze=true) → report_visual_verdict on the SAME latest capture (no separate analyze_screenshot needed).");
                    sb.AppendLine("- Keep explicitly missing bindings as default Images with no sprite; report them honestly, never try to replace them. Check for accidental missing sprites, empty text, one shared font size, untextured buttons or factory defaults elsewhere.");
                    sb.AppendLine("- If you already called get_ui_state_digest on the root, do not call it again on child nodes.");
                    sb.AppendLine("- Fix only named mismatches in place. Do not rebuild from scratch. At most 3 fix rounds.");
                    sb.AppendLine("- If a sprite looks wrong, preview_sprites_sheet once, then set_image_batch.");
                    sb.AppendLine("- Any scene edit invalidates the capture. Retake with take_screenshot(analyze=true) after every fix.");
                    break;
                case AgentPhase.Finalize:
                    sb.AppendLine("- Stop editing. Call save_as_prefab or apply_prefab directly without calling get_ui_state_digest again.");
                    sb.AppendLine("- Summarize honestly: what matches, which sprites are still missing, and remaining visual differences.");
                    break;
                default:
                    sb.AppendLine("- Wait for the user. Do not call tools.");
                    break;
            }
            sb.AppendLine();
        }

        private static void AppendPrefabWorkflowPrompt(StringBuilder sb)
        {
            sb.AppendLine("## PREFAB WORKFLOW MODE (MANDATORY)");
            switch (PrefabWorkflowContext.Mode)
            {
                case PrefabWorkflowMode.New:
                    sb.AppendLine("Mode: NEW. Build a new UI root. Do not start from an existing page prefab.");
                    sb.AppendLine("- You MAY `instantiate_prefab` only for sub-component prefabs listed in Project Config Prefab Mapping (item slots, red dots, resource bars).");
                    sb.AppendLine("- Do NOT instantiate a whole page prefab or overwrite an existing page prefab. Do NOT call `apply_prefab`.");
                    sb.AppendLine("- You MAY `save_as_prefab` to an Assets path that does not already exist, including at the end of the build without a separate save request.");
                    sb.AppendLine("- Do NOT modify an existing prefab. To update one, call `request_prefab_edit` with its path and a reason, then stop and wait. Confirm allows `save_as_prefab` to overwrite that exact path. Undo means save a new prefab elsewhere.");
                    break;
                case PrefabWorkflowMode.Modify:
                    sb.AppendLine("Mode: MODIFY. Change the confirmed prefab instance, including its children, then write that same prefab asset with `apply_prefab`.");
                    if (PrefabWorkflowContext.HasApplyTarget)
                    {
                        sb.AppendLine("- Confirmed prefab: `" + PrefabWorkflowContext.ApplyTargetPath + "`.");
                        var selectionMatches = PrefabWorkflowContext.PathsMatch(
                            PrefabWorkflowContext.SelectedAssetPath, PrefabWorkflowContext.ApplyTargetPath);
                        if (selectionMatches)
                            sb.AppendLine("- Selected instance: `" + PrefabWorkflowContext.SelectedHierarchyPath + "` (instanceId " + PrefabWorkflowContext.SelectedInstanceId + "). Edit this instance in place.");
                        else
                            sb.AppendLine("- The Hierarchy selection is not that prefab. Instantiate ONLY `" + PrefabWorkflowContext.ApplyTargetPath + "`, edit that instance, then `apply_prefab` it.");
                        sb.AppendLine("- When the scene edits are finished, call `apply_prefab` on that instance. It writes directly to the confirmed prefab. Do not apply any other prefab.");
                    }
                    else
                    {
                        sb.AppendLine("- Confirmed prefab: NONE.");
                        sb.AppendLine("- Ask the user for an `Assets/...prefab` path, or to select a prefab instance in the Hierarchy. Do not search for a best match, do not instantiate another prefab, and do not call `apply_prefab` until a target is confirmed.");
                    }
                    sb.AppendLine("- Do not use `save_as_prefab` to replace the confirmed asset, and do not apply through `execute_code`.");
                    break;
                default:
                    sb.AppendLine("Mode: AUTO. Decide whether to reuse an existing prefab or build a new one.");
                    sb.AppendLine("- If search finds a highly related UI prefab, `instantiate_prefab` and adjust that scene instance.");
                    sb.AppendLine("- Do NOT call `apply_prefab` and do NOT overwrite an existing prefab asset.");
                    sb.AppendLine("- `save_as_prefab` only when the user wants a new prefab at an unused path.");
                    break;
            }
            sb.AppendLine();
        }

        private static void AppendMockupPrefabRule(StringBuilder sb)
        {
            switch (PrefabWorkflowContext.Mode)
            {
                case PrefabWorkflowMode.New:
                    sb.AppendLine("   - **NEW PREFAB MODE**: build a new root. You may instantiate mapped SubComponent prefabs (item cells, red dots), but never a whole page template.");
                    break;
                case PrefabWorkflowMode.Modify:
                    sb.AppendLine("   - **MODIFY PREFAB MODE**: edit only the confirmed prefab instance, then `apply_prefab`. Do not rebuild or instantiate a different prefab.");
                    break;
                default:
                    sb.AppendLine("   - **EXISTING PREFAB FIRST**: if search finds a highly name-related UI prefab (e.g. `UIChangeNameGender`, `*ChangeName*`, `*Share*`), prefer `instantiate_prefab` then adjust layout/sprites to the mockup. Do NOT ignore a near-exact prefab and rebuild from scratch.");
                    sb.AppendLine("   - Once instantiated, KEEP it: adjust the instance in place. Deleting the prefab instance (or the Canvas) to hand-build a replacement throws away authored art you cannot reproduce, and `destroy_object` will refuse it.");
                    break;
            }
        }

        private void LogTaskConfig(int effectiveMax)
        {
            ConsoleLogger.Log($"[Config] model={_settings.ModelName}, baseUrl={_settings.BaseUrl}, timeout={_settings.RequestTimeoutSeconds}s, maxSteps={(_settings.MaxAgentSteps <= 0 ? "unlimited" : _settings.MaxAgentSteps.ToString())} (effective={effectiveMax})");
            ConsoleLogger.Log($"[Config] tools={_toolRegistry.DefinitionsFor(PrefabWorkflowContext.Mode, _phase).Count}");
            ConsoleLogger.Log($"[Workflow] mode={PrefabWorkflowContext.Mode}, phase={_phase}, reviewPlan={_reviewPlan}, target={PrefabWorkflowContext.ApplyTargetPath ?? "(none)"}, selected={PrefabWorkflowContext.SelectedHierarchyPath ?? "(none)"}");
        }

        private static void LogProjectRulesForTask()
        {
            var cfg = ProjectConfig.Current;
            if (cfg == null)
            {
                ConsoleLogger.Log("[PROJECT_RULES] (no project config)");
                return;
            }

            var text = cfg.BuildRulesLogText();
            if (text == "(none)")
                ConsoleLogger.Log("[PROJECT_RULES] (none)");
            else
                ConsoleLogger.LogBlock("PROJECT_RULES", text);
        }

        private void ResetStepCounters()
        {
            _currentStep = 0;
            _consecutiveEmptySearches = 0;
            _cumulativeEmptySearches = 0;
            _totalSearchSteps = 0;
            _totalBuildSteps = 0;
            _searchBudgetWarningInjected = false;
            _postBuildSearchSteps = 0;
            _postBuildNudgeInjected = false;
            _protocolNudgeCount = 0;
            _consecutiveFixNudges = 0;
            _emptyResponseNudgeCount = 0;
            _didAnalyzeScreenshot = false;
            _latestScreenshotPath = null;
            _latestCaptureId = null;
            _lastAnalyzedScreenshotPath = null;
            _screenshotCaptureFailed = false;
            _verdictScreenshotPath = null;
            _verdictMatches = false;
            _verdictIssues = null;
            _verdictFixRounds = 0;
            _unresolvedSummaryRequested = false;
            _searchCache.Clear();
            _consecutiveCameraAttempts = 0;
            _consecutiveSingleSearchCalls = 0;
            _batchSearchNudgeInjected = false;
            _recentExecuteCodes.Clear();
            _consecutiveSimilarCodeCount = 0;
            _lastStepWasAnalyzeScreenshot = false;
            _postAnalyzeExecuteCodeCount = 0;
            // Design mockup reference is scoped to a single task/turn: it is set (if images are
            // attached) in StartTask(msg, imagePaths) right after this reset, so clearing it here
            // means a follow-up turn that doesn't re-attach an image simply has no reference image.
            _designImagePath = null;
            _designImageAssetPath = null;
            _phase = AgentPhase.Idle;
            _previousVerdictIssues = null;
            _stallRounds = 0;
            _planningNudgeCount = 0;
            _buildTxBegun = false;
            _resolvePreviewCalls = 0;
            _resolveHardAtStep = 0;
            _resolveSoftNudgeInjected = false;
            _resolveHardNudgeInjected = false;
            _taskPromptTokens = 0;
            _taskCompletionTokens = 0;
            _phaseStats.Clear();
            PlanWorkingMemory.Reset();
            LatestCode = "";
            LatestThinking = "";
        }

        private static bool IsReadOnlyAnalysisRequest(string message)
        {
            if (string.IsNullOrWhiteSpace(message)) return false;
            var text = message.ToLowerInvariant();
            if (HasExplicitBuildIntent(text)) return false;
            return text.Contains("分析") || text.Contains("什么结构") || text.Contains("analyze")
                || text.Contains("analysis") || text.Contains("只看") || text.Contains("不要搭建");
        }

        private static bool HasExplicitBuildIntent(string message){if(string.IsNullOrWhiteSpace(message))return false;var text=message.ToLowerInvariant();return text.Contains("实现")||text.Contains("搭建")||text.Contains("还原")||text.Contains("摆布")||text.Contains("创建")||text.Contains("修改")||text.Contains("调整")||text.Contains("做个")||text.Contains("做一个")||text.Contains("build")||text.Contains("create")||text.Contains("implement")||text.Contains("modify");}
        private bool ShouldForcePlanningContinuation(){if(IsReadOnlyAnalysisRequest(_pendingMessage))return false;if(_planningNudgeCount>=MaxPlanningNudges)return false;if(_phase==AgentPhase.PlanStructure)return true;if(_phase!=AgentPhase.ResolveAssets)return false;if(!string.IsNullOrEmpty(_designImagePath))return true;if(_totalSearchSteps>0)return true;if(DesignImageContext.RequiresMeasurement&&DesignImageContext.MappedRegionCount>0)return true;return HasExplicitBuildIntent(_pendingMessage);}
        private void EnsureBuildTransaction(){if(_buildTxBegun)return;_txManager.Begin(_reviewPlan?"Build UI Plan":"AI Agent Task");_buildTxBegun=true;}

        private static bool IsCameraManipulation(string code)
        {
            if (string.IsNullOrEmpty(code)) return false;
            foreach (var kw in CameraBlockedKeywords)
                if (code.IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;
            return false;
        }

        private static bool IsSingleSearchTool(string name)
        {
            return name == "search_assets" || name == "search_assets_glob"
                || name == "search_sprites_by_text" || name == "get_asset_info";
        }

        /// <summary>
        /// Rough similarity check: ratio of shared characters (order-independent) to max length.
        /// Good enough to detect repeated camera/debug snippets without pulling in a full edit-distance lib.
        /// </summary>
        private static float RoughSimilarity(string a, string b)
        {
            if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b)) return 0f;
            int matched = 0;
            var pool = new List<char>(b);
            foreach (var c in a)
            {
                int idx = pool.IndexOf(c);
                if (idx >= 0) { matched++; pool.RemoveAt(idx); }
            }
            return (float)matched / Math.Max(a.Length, b.Length);
        }

        private static bool IsSearchOnlyTool(string name)
        {
            return name == "search_assets" || name == "search_assets_glob" || name == "search_assets_glob_batch"
                || name == "search_sprites_by_text" || name == "search_sprites_by_text_batch"
                || name == "match_sprite_by_image" || name == "match_sprite_by_region" || name == "match_sprite_by_region_batch"
                || name == "crop_design_image" || name == "map_design_rect" || name == "map_design_rect_batch"
                || name == "get_project_config" || name == "get_scene_overview"
                || name == "get_index_status" || name == "inspect_hierarchy" || name == "inspect_hierarchy_batch"
                || name == "inspect_components" || name == "inspect_components_batch"
                || name == "inspect_prefab_summary" || name == "preview_sprites_sheet"
                || name == "submit_ui_plan" || name == "get_ui_state_digest";
        }

        private static bool IsBuildTool(string name)
        {
            return name == "create_batch" || name == "create_element"
                || name == "set_rect_transform" || name == "set_rect_transform_batch"
                || name == "set_image" || name == "set_image_batch"
                || name == "set_text_properties" || name == "set_text_properties_batch"
                || name == "set_text" || name == "add_horizontal_layout"
                || name == "add_vertical_layout" || name == "instantiate_prefab"
                || name == "set_component_property" || name == "set_component_property_batch"
                || name == "add_outline" || name == "add_outline_batch"
                || name == "add_layout_element" || name == "add_layout_element_batch"
                || name == "create_tab_bar" || name == "create_toggle" || name == "create_inputfield"
                || name == "configure_selectable_states" || name == "configure_selectable_states_batch"
                || name == "wire_toggle_graphics"
                || name == "execute_code" || name == "save_as_prefab";
        }

        private void TransitionTo(AgentState s)
        {
            _state = s;
            OnStateChanged?.Invoke(s);
            if (s == AgentState.Thinking) DoThink();
        }

        private int EffectiveMaxSteps => _settings.MaxAgentSteps <= 0 ? HardCap : _settings.MaxAgentSteps;

        private void DoThink()
        {
            var max = EffectiveMaxSteps;
            if (_currentStep >= max)
            {
                HandleError($"Agent stopped: reached maximum {max} steps.");
                return;
            }
            if (ShouldAbortUnresolvedPlan())
            {
                HandleError("Agent stopped: ResolveAssets budget exhausted and submit_ui_plan was not called. Record missing sprites with analysis and submit the plan.");
                return;
            }
            _currentStep++;

            if (_promptLanguage != _settings.OutputLanguage)
                RebuildSystemPrompt();
            _llm.RefreshApiKey();
            var stepId = (_history.CurrentTaskId ?? "task") + "-s" + _currentStep;
            _history.SetStep(stepId);
            ConsoleLogger.Log($"[Agent] Step {_currentStep}/{(_settings.MaxAgentSteps <= 0 ? "∞" : max.ToString())}, task={_history.CurrentTaskId}, step={stepId}, messages={_history.Count}");

            var memory = PlanWorkingMemory.PromptBlock();
            if (!string.IsNullOrEmpty(memory))
                _history.UpsertWorkingMemory(memory);
            if (IsResolveBudgetExhausted() && _resolveHardAtStep == 0)
                _resolveHardAtStep = _currentStep;
            var restrict = IsResolveBudgetExhausted() ? AgentPhaseTools.ResolveAssetsSubmitOnly : null;
            var toolDefs = _toolRegistry.DefinitionsFor(PrefabWorkflowContext.Mode, _phase, restrict);
            _lastToolDefinitions = toolDefs;
            RecalculateContextUsage();
            _llm.ChatWithToolsAsync(
                _history.Messages,
                toolDefs,
                t => OnStreamToken?.Invoke(t),
                t => { OnThinkingToken?.Invoke(t); },
                response => HandleLLMResponse(response),
                e => HandleError(e.Message),
                _cts.Token,
                _history.CurrentTaskId,
                stepId);
        }

        private void HandleLLMResponse(LLMResponse response)
        {
            var toolCount = response.ToolCalls?.Count ?? 0;
            var toolNames = toolCount > 0
                ? string.Join(", ", response.ToolCalls.ConvertAll(tc => tc.Name))
                : "none";
            _taskPromptTokens += Math.Max(0, response.PromptTokens);
            _taskCompletionTokens += Math.Max(0, response.CompletionTokens);
            AccumulatePhaseTokens(response.PromptTokens, response.CompletionTokens);
            ConsoleLogger.Log($"[Agent] Step {_currentStep} response: task={_history.CurrentTaskId}, step={_history.CurrentStepId}, phase={_phase}, provider={response.Provider}, tools=[{toolNames}], content={response.Content?.Length ?? 0}c, thinking={response.Thinking?.Length ?? 0}c, promptTokens={response.PromptTokens}, completionTokens={response.CompletionTokens}, reasoningTokens={response.ReasoningTokens}, taskTokens={_taskPromptTokens + _taskCompletionTokens}");

            if (!string.IsNullOrEmpty(response.Thinking))
                ConsoleLogger.LogBlock($"LLM_THINKING_STEP_{_currentStep}", response.Thinking);
            if (!string.IsNullOrEmpty(response.Content) && toolCount == 0)
                ConsoleLogger.LogBlock($"LLM_CONTENT_STEP_{_currentStep}", response.Content);

            if (!string.IsNullOrEmpty(response.Thinking))
            {
                LatestThinking = response.Thinking;
                OnThinking?.Invoke(response.Thinking);
            }

            if (response.HasToolCalls)
            {
                LogMessageAudit("assistant", _history.AddAssistantWithToolCalls(response));
                RecalculateContextUsage();

                TransitionTo(AgentState.CallingTool);
                ExecuteToolCalls(response.ToolCalls);
            }
            else
            {
                // Force visual verification before allowing completion on design-mockup builds
                var gateNudge = BuildVisualGateNudge(out var isProtocolNudge);
                if (gateNudge != null)
                {
                    if (isProtocolNudge) _protocolNudgeCount++;
                    else _consecutiveFixNudges++;
                    LogMessageAudit("assistant", _history.AddAssistant(response.Content, response));
                    InjectDirective(gateNudge);
                    RecalculateContextUsage();
                    ConsoleLogger.Log($"[Agent] Visual gate ({(isProtocolNudge ? $"protocol {_protocolNudgeCount}/{MaxProtocolNudges}" : $"fix round {_verdictFixRounds}/{MaxVerdictFixRounds}")}): {gateNudge}");
                    TransitionTo(AgentState.Thinking);
                    return;
                }

                // An empty response (no tool calls AND no text) is a model hiccup, not a real
                // completion signal — Gemini occasionally emits it mid-build. Nudge it to continue
                // or produce a proper summary instead of silently ending the task.
                if (string.IsNullOrWhiteSpace(response.Content) && _emptyResponseNudgeCount < MaxEmptyResponseNudges)
                {
                    if (!string.IsNullOrWhiteSpace(response.Thinking))
                        LogMessageAudit("assistant", _history.AddArchivedAssistant(response.Thinking, response));
                    _emptyResponseNudgeCount++;
                    InjectDirective(
                        "Your last message was EMPTY (no tool calls, no text). This is not a valid way to finish. " +
                        "If the task is NOT complete, continue with the next tool call now. " +
                        "If it IS complete, reply with a brief text summary of what you built and any known issues.");
                    RecalculateContextUsage();
                    ConsoleLogger.Log($"[Agent] Empty response nudge #{_emptyResponseNudgeCount} (no tools, no content).");
                    TransitionTo(AgentState.Thinking);
                    return;
                }

                LogMessageAudit("assistant", _history.AddAssistant(response.Content, response));
                RecalculateContextUsage();

                // NOTE: We intentionally do NOT force the model to start building just because it
                // searched first and then replied with text only. Not every task is a "build" task —
                // e.g. "分析此UI设计稿的结构" is a read-only analysis request, and forcing a build in
                // that case caused the agent to fabricate unwanted scene changes and even overwrite an
                // existing prefab asset. Trust the model's own judgement about whether the task is done.
                if (_phase == AgentPhase.PlanStructure
                    && !IsReadOnlyAnalysisRequest(_pendingMessage)
                    && DesignImageContext.MappedRegionCount > 0)
                {
                    SetPhase(AgentPhase.ResolveAssets);
                    InjectDirective("Measurements are recorded. Resolve sprites, preview candidates with preview_sprites_sheet, then call submit_ui_plan. Do not build yet.");
                    TransitionTo(AgentState.Thinking);
                    return;
                }
                if (ShouldForcePlanningContinuation())
                {
                    if (_phase == AgentPhase.PlanStructure)
                    {
                        _planningNudgeCount++;
                        InjectDirective("Planning is not finished. Measure the mockup with map_design_rect_batch, then resolve sprites. Do not build yet.");
                        TransitionTo(AgentState.Thinking);
                        return;
                    }
                    if (_phase == AgentPhase.ResolveAssets)
                    {
                        _planningNudgeCount++;
                        InjectDirective(IsResolveBudgetExhausted()
                            ? "ResolveAssets budget is exhausted. Call submit_ui_plan now. Use the sprites already confirmed, and set missing=true with analysis for anything still unresolved."
                            : "Planning is not finished. Stay read-only and call submit_ui_plan with the full UIExecutionPlan before building.");
                        TransitionTo(AgentState.Thinking);
                        return;
                    }
                }
                else if (_phase == AgentPhase.PlanStructure || _phase == AgentPhase.ResolveAssets)
                    ConsoleLogger.Log($"[Agent] Direct reply accepted in phase {_phase}; skip planning nudge.");

                ClosePhaseStats();
                OnComplete?.Invoke(response.Content);
                ConsoleLogger.Log($"[Agent] Task completed in {_currentStep} steps. (search={_totalSearchSteps}, build={_totalBuildSteps}, tokens={_taskPromptTokens + _taskCompletionTokens})");
                LogPhaseTotals();
                _phase = AgentPhase.Idle;
                TransitionTo(AgentState.Completed);
            }
        }

        /// <summary>
        /// Stores a verdict that covers the latest capture. Returns false when the verdict is about an
        /// older screenshot, so the caller can turn the tool result into a visible rejection.
        /// </summary>
        private bool RecordVisualVerdict(JObject resultObj)
        {
            var path = resultObj["screenshotPath"]?.ToString();
            var matches = resultObj["matches"]?.Value<bool>() ?? false;

            // Only a verdict about the latest capture can clear the gate; an older path proves nothing
            // about the current scene.
            if (string.IsNullOrEmpty(_latestScreenshotPath)
                || !string.Equals(path, _latestScreenshotPath, StringComparison.OrdinalIgnoreCase))
            {
                _verdictScreenshotPath = null;
                _verdictMatches = false;
                return false;
            }

            _verdictScreenshotPath = path;
            _verdictMatches = matches;

            var issues = new List<string>();
            foreach (var key in new[] { "missingElements", "mismatches" })
            {
                if (!(resultObj[key] is JArray arr)) continue;
                foreach (var token in arr)
                {
                    var s = token?.ToString();
                    if (!string.IsNullOrWhiteSpace(s)) issues.Add(s);
                }
            }

            if (!matches)
            {
                _verdictFixRounds++;
                _verdictIssues = issues.Count > 0 ? string.Join("; ", issues) : null;
                if (IsVerdictStalled(_verdictIssues, issues.Count))
                    _stallRounds++;
                else
                    _stallRounds = 0;
                _previousVerdictIssues = _verdictIssues;

                if (_verdictFixRounds >= MaxVerdictFixRounds || _stallRounds >= 2)
                {
                    SetPhase(AgentPhase.Finalize);
                    InjectDirective(BuildHonestSummaryDemand(
                        _stallRounds >= 2
                            ? "visual fix rounds stalled with the same mismatches"
                            : $"you have used all {MaxVerdictFixRounds} fix rounds and the build still does not match"));
                }
                else if (_phase != AgentPhase.VerifyAndFix)
                {
                    SetPhase(AgentPhase.VerifyAndFix);
                }
            }
            else
            {
                SetPhase(AgentPhase.Finalize);
            }

            ConsoleLogger.Log($"[Agent] Visual verdict: matches={matches}, issues={issues.Count}, round={_verdictFixRounds}, stall={_stallRounds}.");
            return true;
        }

        private bool IsVerdictStalled(string currentIssues, int issueCount)
        {
            if (string.IsNullOrEmpty(_previousVerdictIssues) || string.IsNullOrEmpty(currentIssues))
                return false;
            if (issueCount > 0 && _previousVerdictIssues.Split(';').Length <= issueCount
                && RoughSimilarity(_previousVerdictIssues, currentIssues) >= 0.7f)
                return true;
            return RoughSimilarity(_previousVerdictIssues, currentIssues) >= 0.82f;
        }

        /// <summary>Reads a single string argument out of a tool-call payload, or null when unavailable.</summary>
        private static string ReadArgument(string argumentsJson, string key)
        {
            try { return JObject.Parse(argumentsJson ?? "{}")[key]?.ToString(); }
            catch { return null; }
        }

        private static string FallbackImageSource(string argumentsJson, int index)
        {
            if (index == 0) return ReadArgument(argumentsJson, "screenshotPath");
            if (index == 1) return ReadArgument(argumentsJson, "referenceImagePath");
            return null;
        }

        private static string ImageArchiveRole(string toolName, int index)
        {
            if (toolName == "crop_design_image") return "crop";
            if (toolName == "analyze_screenshot" || toolName == "take_screenshot") return index == 0 ? "screenshot" : "reference";
            return index == 0 ? "screenshot" : "image";
        }

        /// <summary>
        /// Returns the message to inject instead of completing, or null when the build may finish.
        /// The gate walks the chain capture → analyze → verdict, because a successful analyze_screenshot
        /// only proves an image was delivered, not that the result actually resembles the mockup.
        /// </summary>
        private string BuildVisualGateNudge(out bool isProtocolNudge)
        {
            isProtocolNudge = true;
            if (!_settings.SupportsVision || !_settings.EnableVisualVerification) return null;
            if (string.IsNullOrEmpty(_designImageAssetPath)) return null;
            if (_totalBuildSteps <= 0) return null;

            var protocolGap = DescribeProtocolGap();
            if (protocolGap != null)
            {
                if (_protocolNudgeCount < MaxProtocolNudges) return protocolGap;
                return BuildHonestSummaryDemand(
                    $"the verification chain never completed after {MaxProtocolNudges} reminders");
            }

            isProtocolNudge = false;

            if (!_verdictMatches && _verdictFixRounds < MaxVerdictFixRounds && _stallRounds < 2 && _phase != AgentPhase.Finalize)
            {
                // Fix rounds only advance when a new verdict arrives, so without this the same
                // instruction is re-injected forever whenever the model keeps answering with plain
                // text. Give up after a couple of ignored attempts instead of spinning to the step cap.
                if (_consecutiveFixNudges >= MaxConsecutiveFixNudges)
                    return BuildHonestSummaryDemand("you stopped again without re-running the verification chain after the fix instructions");

                return "Your own verdict says the build does NOT match the design yet: " + (_verdictIssues ?? "see previous verdict") + ". " +
                    "Fix those items in place with set_image_batch / set_rect_transform_batch / set_text_properties_batch / configure_selectable_states_batch — " +
                    "do NOT rebuild the UI from scratch, earlier rebuilds made the result worse. " +
                    "Touch ONLY the nodes named in the issue list: reverting a change you made deliberately (e.g. re-assigning a sprite you had cleared) " +
                    "or restyling elements that already matched is how a good intermediate build gets ruined. " +
                    "On the next pass, walk every measured part again, not only this list. A parent region does not stand in for the parts inside it, and the parts inside a frame do not stand in for the frame. " +
                    "Missing icons usually mean the sprite failed to load, the element has zero size, or it is behind another element. " +
                    "Then `take_screenshot` → `analyze_screenshot` → `report_visual_verdict` again.";
            }

            if (!_verdictMatches)
                return BuildHonestSummaryDemand($"you have used all {MaxVerdictFixRounds} fix rounds and the build still does not match");

            return null;
        }

        /// <summary>Missing link in the capture → analyze → verdict chain, or null when it is complete.</summary>
        private string DescribeProtocolGap()
        {
            if (_screenshotCaptureFailed || string.IsNullOrEmpty(_latestScreenshotPath))
            {
                return "VISUAL VERIFICATION REQUIRED before finishing: you have no valid capture. " +
                    "Call `take_screenshot` until it returns success=true / validCapture=true. " +
                    "Gray/blank captures do NOT count and must never be analyzed.";
            }

            bool analyzedLatest = _didAnalyzeScreenshot
                && string.Equals(_latestScreenshotPath, _lastAnalyzedScreenshotPath, StringComparison.OrdinalIgnoreCase);
            if (!analyzedLatest)
            {
                return $"VISUAL VERIFICATION REQUIRED before finishing: call `analyze_screenshot` on '{_latestScreenshotPath}' " +
                    "(your latest capture) with referenceImagePath set to the design mockup.";
            }

            if (!string.Equals(_latestScreenshotPath, _verdictScreenshotPath, StringComparison.OrdinalIgnoreCase))
            {
                return $"VISUAL VERIFICATION INCOMPLETE: you analyzed '{_latestScreenshotPath}' but never recorded an accepted verdict. " +
                    "Call `report_visual_verdict` for that exact path, giving each visible part its own bounding box on the screenshot. " +
                    "A box that covers several measured parts does not count as those parts being checked, and a box on the parts inside a frame does not count as the frame being checked. " +
                    "An element you created but cannot see in the image is MISSING, not visible.";
            }

            return null;
        }

        /// <summary>
        /// Last resort when the gate has to let the task end unverified: demand a summary that admits
        /// it, so an unverified build is never reported as a finished one.
        /// </summary>
        private string BuildHonestSummaryDemand(string reason)
        {
            if (_unresolvedSummaryRequested) return null;
            _unresolvedSummaryRequested = true;
            ConsoleLogger.Warning($"[Agent] Visual gate giving up: {reason}. Task will finish unverified.");
            return $"Stop building: {reason}. Finish now with a summary that states plainly that the build is NOT verified " +
                "against the mockup and lists the known unresolved differences" +
                (string.IsNullOrEmpty(_verdictIssues) ? "" : ": " + _verdictIssues) + ". " +
                "Describe only what is visible in the last screenshot — never claim an element you could not see.";
        }

        private bool BlockResume()
        {
            if (string.IsNullOrEmpty(_history.ResumeBlockedReason)) return false;
            HandleError(_history.ResumeBlockedReason);
            return true;
        }

        private void LogMessageAudit(string kind, ChatMessage message)
        {
            if (message == null) return;
            var tools = message.ToolCalls == null || message.ToolCalls.Count == 0
                ? ""
                : " tools=[" + string.Join(", ", message.ToolCalls.ConvertAll(call => call.Name)) + "]";
            ConsoleLogger.Log(
                "[Message] " + kind
                + " task=" + message.TaskId
                + " step=" + message.StepId
                + " message=" + message.MessageId
                + " tool=" + (message.ToolCallId ?? message.ToolName)
                + " role=" + message.Role
                + " content=" + (message.ArchiveContent ?? message.Content ?? "").Length + "c"
                + " thinking=" + (message.Thinking?.Length ?? 0) + "c"
                + tools
                + DescribeLoggedImages(message));
        }

        private static string DescribeLoggedImages(ChatMessage message)
        {
            if (message?.ContentParts == null) return "";
            var names = new List<string>();
            foreach (var part in message.ContentParts)
            {
                if (part == null || part.Type != "image_url") continue;
                names.Add(string.IsNullOrEmpty(part.SourcePath) ? "image" : Path.GetFileName(part.SourcePath));
            }
            if (names.Count == 0) return "";
            return " images=[" + string.Join(", ", names) + "]";
        }

        private void RecordToolResult(ToolCallInfo call, string result)
        {
            var stored = _history.AddToolResult(call.Id, call.Name, result);
            RememberPlanningEvidence(call.Name, stored?.ArchiveContent ?? result);
            ConsoleLogger.LogToolCall(
                call.Name,
                call.Arguments,
                stored?.ArchiveContent ?? result,
                stored?.TaskId,
                stored?.StepId,
                stored?.MessageId,
                call.Id);
            RecalculateContextUsage();
        }

        private void ExecuteToolCalls(List<ToolCallInfo> toolCalls)
        {
            _consecutiveFixNudges = 0;
            int consecutiveFailures = 0;
            var pendingImageParts = new List<ContentPart>();
            string pendingAnalysisPrompt = null;

            bool stepHasBuildTool = false;
            bool stepHasSearchOnly = true;
            bool pauseForPrefabEdit = false;
            bool pauseForPlanApproval = false;
            bool advanceToResolve = false;
            bool advanceToVerify = false;
            bool advanceToBuild = false;
            ToolCallInfo submittedPlan = null;

            foreach (var call in toolCalls)
            {
                if (_cts.IsCancellationRequested)
                {
                    RecalculateContextUsage();
                    return;
                }

                if (IsBuildTool(call.Name))
                {
                    stepHasBuildTool = true;
                    stepHasSearchOnly = false;
                }
                else if (!IsSearchOnlyTool(call.Name))
                {
                    stepHasSearchOnly = false;
                }

                if (call.Name != "submit_ui_plan")
                    OnToolCall?.Invoke(call.Name, call.Arguments, null);

                if ((_phase != AgentPhase.Idle && !AgentPhaseTools.IsAllowed(_phase, call.Name))
                    || (submittedPlan != null && call.Name == "submit_ui_plan"))
                {
                    var blocked = new JObject
                    {
                        ["success"] = false,
                        ["error"] = $"PHASE BLOCKED: '{call.Name}' is not available in phase {_phase}. Use only the tools provided for this phase."
                    }.ToString();
                    RecordToolResult(call, blocked);
                    OnToolCall?.Invoke(call.Name, call.Arguments, blocked);
                    ReportToolResult(call.Name, blocked);
                    continue;
                }

                if (IsResolveBudgetExhausted() && !AgentPhaseTools.ResolveAssetsSubmitOnly.Contains(call.Name))
                {
                    var blocked = new JObject
                    {
                        ["success"] = false,
                        ["error"] = "RESOLVE BUDGET EXHAUSTED: Stop searching and previewing. Call submit_ui_plan now. Use confirmed sprite paths, and set missing=true with analysis for anything unresolved."
                    }.ToString();
                    ConsoleLogger.Log($"[Agent] ResolveAssets budget blocked '{call.Name}'.");
                    RecordToolResult(call, blocked);
                    OnToolCall?.Invoke(call.Name, call.Arguments, blocked);
                    ReportToolResult(call.Name, blocked);
                    continue;
                }

                if (_phase == AgentPhase.ResolveAssets
                    && string.Equals(call.Name, "preview_sprites_sheet", StringComparison.OrdinalIgnoreCase))
                    _resolvePreviewCalls++;

                string result;
                bool isSearchTool = call.Name == "search_assets" || call.Name == "search_assets_glob" || call.Name == "search_assets_glob_batch"
                    || call.Name == "search_sprites_by_text" || call.Name == "search_sprites_by_text_batch";

                if (isSearchTool)
                {
                    var cacheKey = $"{call.Name}:{call.Arguments}";
                    if (_searchCache.TryGetValue(cacheKey, out var cached))
                    {
                        result = cached;
                        try
                        {
                            var cachedObj = JObject.Parse(result);
                            cachedObj["_hint"] = "DUPLICATE SEARCH: You already searched this exact query earlier and got the same results. Do NOT search again. Use the results you have or move on.";
                            result = cachedObj.ToString();
                        }
                        catch { }
                        ConsoleLogger.Log($"[Agent] Search cache hit: {call.Name}({call.Arguments?.Substring(0, Math.Min(call.Arguments?.Length ?? 0, 60))})");
                        RecordToolResult(call, result);
                        OnToolCall?.Invoke(call.Name, call.Arguments, result);
                        ReportToolResult(call.Name, result);
                        continue;
                    }

                    if (_totalBuildSteps > 0 && _postBuildSearchSteps >= PostBuildSearchBudget)
                    {
                        result = new JObject
                        {
                            ["success"] = false,
                            ["error"] = "SEARCH BLOCKED: Post-build search budget exhausted. You have already built UI elements. " +
                                "Stop searching and continue styling with set_image_batch / set_text_properties_batch. " +
                                "Leave unresolved sprite slots as default Images with no sprite."
                        }.ToString();
                        ConsoleLogger.Log($"[Agent] Search hard-blocked (post-build budget exceeded): {call.Name}");
                        RecordToolResult(call, result);
                        OnToolCall?.Invoke(call.Name, call.Arguments, result);
                        ReportToolResult(call.Name, result);
                        continue;
                    }

                    if (_cumulativeEmptySearches >= MaxCumulativeEmptySearches)
                    {
                        result = new JObject
                        {
                            ["success"] = false,
                            ["error"] = "SEARCH BLOCKED: Too many empty searches (" + _cumulativeEmptySearches + " total). " +
                                "Record unmatched sprites as missing with analysis and move on."
                        }.ToString();
                        ConsoleLogger.Log($"[Agent] Search hard-blocked (cumulative empty limit): {call.Name}");
                        RecordToolResult(call, result);
                        OnToolCall?.Invoke(call.Name, call.Arguments, result);
                        ReportToolResult(call.Name, result);
                        continue;
                    }
                }

                // --- Camera manipulation guard for execute_code ---
                if (call.Name == "execute_code")
                {
                    if (_lastStepWasAnalyzeScreenshot || (_verdictFixRounds > 0 && !_verdictMatches))
                    {
                        _lastStepWasAnalyzeScreenshot = false;
                        result = new JObject
                        {
                            ["success"] = false,
                            ["error"] = "BLOCKED: The design comparison is already done. Do not use execute_code to inspect prefabs, sprites, or pixels. " +
                                "Fix the reported mismatches with set_image_batch, set_rect_transform_batch, and set_text_properties_batch, " +
                                "then take_screenshot → analyze_screenshot → report_visual_verdict again."
                        }.ToString();
                        ConsoleLogger.Log("[Agent] execute_code blocked after visual verification.");
                        RecordToolResult(call, result);
                        OnToolCall?.Invoke(call.Name, call.Arguments, result);
                        ReportToolResult(call.Name, result);
                        continue;
                    }

                    string codeContent = null;
                    try { codeContent = JObject.Parse(call.Arguments ?? "{}")["code"]?.ToString(); }
                    catch { }

                    if (IsCameraManipulation(codeContent))
                    {
                        _consecutiveCameraAttempts++;
                        var blockMsg = "BLOCKED: Modifying Camera settings via execute_code is not allowed. " +
                            "The take_screenshot tool already manages the camera automatically. " +
                            "If the screenshot looks wrong, debug the UI layout instead — use inspect_hierarchy / inspect_components " +
                            "to check RectTransform anchors, sizes, and Canvas Scaler settings.";
                        if (_consecutiveCameraAttempts >= 2)
                            blockMsg += " You have attempted camera manipulation " + _consecutiveCameraAttempts +
                                " times. STOP trying to fix the camera and focus on UI layout issues.";
                        result = new JObject { ["success"] = false, ["error"] = blockMsg }.ToString();
                        ConsoleLogger.Log($"[Agent] Camera manipulation blocked (attempt {_consecutiveCameraAttempts}): {call.Name}");
                        RecordToolResult(call, result);
                        OnToolCall?.Invoke(call.Name, call.Arguments, result);
                        ReportToolResult(call.Name, result);
                        continue;
                    }

                    // --- execute_code dedup: detect repeated similar code ---
                    if (!string.IsNullOrEmpty(codeContent) && _recentExecuteCodes.Count > 0)
                    {
                        var lastCode = _recentExecuteCodes[_recentExecuteCodes.Count - 1];
                        if (RoughSimilarity(codeContent, lastCode) > 0.8f)
                        {
                            _consecutiveSimilarCodeCount++;
                            if (_consecutiveSimilarCodeCount >= MaxConsecutiveSimilarCode)
                            {
                                result = new JObject
                                {
                                    ["success"] = false,
                                    ["error"] = "BLOCKED: You have submitted " + _consecutiveSimilarCodeCount +
                                        " very similar execute_code calls in a row. This approach is not working. " +
                                        "Try a completely different strategy — use set_rect_transform_batch, set_image_batch, " +
                                        "inspect_hierarchy, or other specialized tools instead."
                                }.ToString();
                                ConsoleLogger.Log($"[Agent] Repeated execute_code blocked (similarity={_consecutiveSimilarCodeCount})");
                                RecordToolResult(call, result);
                                OnToolCall?.Invoke(call.Name, call.Arguments, result);
                                ReportToolResult(call.Name, result);
                                continue;
                            }
                        }
                        else
                        {
                            _consecutiveSimilarCodeCount = 0;
                        }
                    }
                    if (!string.IsNullOrEmpty(codeContent))
                        _recentExecuteCodes.Add(codeContent);
                }
                else
                {
                    _consecutiveCameraAttempts = 0;
                    _consecutiveSimilarCodeCount = 0;
                }

                // --- Track consecutive single-search calls (non-batch) ---
                if (IsSingleSearchTool(call.Name))
                {
                    _consecutiveSingleSearchCalls++;
                }
                else
                {
                    _consecutiveSingleSearchCalls = 0;
                }

                var execArgs = call.Arguments;
                if ((call.Name == "analyze_screenshot" || call.Name == "take_screenshot")
                    && !string.IsNullOrEmpty(_designImageAssetPath))
                {
                    try
                    {
                        var argsObj = JObject.Parse(execArgs ?? "{}");
                        var needsRef = call.Name == "analyze_screenshot"
                            || argsObj["analyze"]?.Value<bool>() == true;
                        if (needsRef && string.IsNullOrEmpty(argsObj["referenceImagePath"]?.ToString()))
                        {
                            argsObj["referenceImagePath"] = _designImageAssetPath;
                            execArgs = argsObj.ToString();
                            ConsoleLogger.Log($"[Agent] Auto-injected design reference image: {_designImageAssetPath}");
                        }
                    }
                    catch { }
                }

                try
                {
                    result = _toolRegistry.Execute(call.Name, execArgs);
                }
                catch (Exception e)
                {
                    result = new JObject { ["success"] = false, ["error"] = e.Message }.ToString();
                    ConsoleLogger.Error($"[Agent] Tool exception: {call.Name} -> {e.Message}");
                }

                if (isSearchTool)
                {
                    var cacheKey = $"{call.Name}:{call.Arguments}";
                    _searchCache[cacheKey] = result;
                }

                // Editing the scene invalidates the whole capture → analyze → verdict chain: the
                // existing screenshot no longer shows what was just changed. Batch calls can edit
                // even when they report failure, so this does not depend on success.
                if (ToolExecutor.IsSceneMutatingTool(call.Name))
                {
                    _latestScreenshotPath = null;
                    _latestCaptureId = null;
                    _didAnalyzeScreenshot = false;
                    _lastAnalyzedScreenshotPath = null;
                    _verdictScreenshotPath = null;
                    _verdictMatches = false;
                }

                try
                {
                    var resultObj = JObject.Parse(result);
                    var success = resultObj["success"]?.Value<bool>() ?? true;

                    if (!success)
                    {
                        consecutiveFailures++;
                        if (call.Name == "take_screenshot")
                        {
                            _screenshotCaptureFailed = true;
                            _latestScreenshotPath = null;
                            _latestCaptureId = null;
                            _didAnalyzeScreenshot = false;
                            _lastAnalyzedScreenshotPath = null;
                        }
                        else if (call.Name == "analyze_screenshot")
                        {
                            // Failed analyze (e.g. gray image) must not count as verification — but a
                            // failure on some older path says nothing about an already-verified capture.
                            var failedPath = ReadArgument(execArgs, "screenshotPath");
                            if (string.IsNullOrEmpty(_lastAnalyzedScreenshotPath)
                                || string.Equals(failedPath, _lastAnalyzedScreenshotPath, StringComparison.OrdinalIgnoreCase))
                            {
                                _didAnalyzeScreenshot = false;
                                _lastAnalyzedScreenshotPath = null;
                            }
                        }
                        else if (call.Name == "report_visual_verdict")
                        {
                            // A rejected verdict (contradictory or unsubstantiated) clears the gate flag.
                            _verdictScreenshotPath = null;
                            _verdictMatches = false;
                        }
                        if (consecutiveFailures >= 3)
                        {
                            resultObj["_hint"] = "Multiple consecutive failures. Consider: " +
                                "1) Use inspect_hierarchy to verify element names/paths. " +
                                "2) Try a different approach. " +
                                "3) Use execute_code for complex operations.";
                            result = resultObj.ToString();
                        }
                    }
                    else
                    {
                        consecutiveFailures = 0;
                        if (call.Name == "take_screenshot")
                        {
                            _screenshotCaptureFailed = false;
                            _latestScreenshotPath = resultObj["filePath"]?.ToString();
                            _latestCaptureId = resultObj["captureId"]?.ToString();
                            // A new valid capture invalidates prior analysis/verdict of an older image.
                            var inlineAnalyzed = resultObj["_multimodal"]?.Value<bool>() == true
                                && resultObj["validCapture"]?.Value<bool>() != false;
                            _didAnalyzeScreenshot = inlineAnalyzed;
                            _lastAnalyzedScreenshotPath = inlineAnalyzed ? _latestScreenshotPath : null;
                            _verdictScreenshotPath = null;
                            _verdictMatches = false;
                        }
                        else if (call.Name == "report_visual_verdict")
                        {
                            if (!RecordVisualVerdict(resultObj))
                            {
                                // The tool only checks that the file exists, so a verdict about an
                                // older capture reaches here as success — tell the model it did not count.
                                consecutiveFailures++;
                                resultObj["success"] = false;
                                resultObj["error"] = string.IsNullOrEmpty(_latestScreenshotPath)
                                    ? "Verdict rejected: there is no valid capture yet. Call `take_screenshot` first, then analyze and report on that exact file."
                                    : $"Verdict rejected: it does not cover your latest capture '{_latestScreenshotPath}'. " +
                                      "Analyze that screenshot and report the verdict for that exact path.";
                                result = resultObj.ToString();
                            }
                        }
                        else if (call.Name == "analyze_screenshot")
                        {
                            var analyzedPath = ReadArgument(execArgs, "screenshotPath");
                            var isLatest = !string.IsNullOrEmpty(_latestScreenshotPath)
                                && string.Equals(analyzedPath, _latestScreenshotPath, StringComparison.OrdinalIgnoreCase);
                            if (isLatest && resultObj["validCapture"]?.Value<bool>() != false)
                            {
                                _didAnalyzeScreenshot = true;
                                _lastAnalyzedScreenshotPath = analyzedPath;
                            }
                            else
                            {
                                // Analyzing a stale path proves nothing, but it must not undo an
                                // analysis of the latest capture that already happened.
                                resultObj["_hint"] = "analyze_screenshot only counts toward completion when it targets the latest successful take_screenshot filePath.";
                                result = resultObj.ToString();
                            }
                        }
                    }

                    bool isSearchToolForHint = call.Name == "search_assets" || call.Name == "search_assets_glob" || call.Name == "search_assets_glob_batch"
                        || call.Name == "search_sprites_by_text" || call.Name == "search_sprites_by_text_batch";
                    if (isSearchToolForHint)
                    {
                        int count = resultObj["count"]?.Value<int>() ?? -1;
                        if (count == 0)
                        {
                            _consecutiveEmptySearches++;
                            _cumulativeEmptySearches++;
                            if (_consecutiveEmptySearches >= MaxConsecutiveEmptySearches)
                            {
                                resultObj["_hint"] = "STOP searching. You have made " + _consecutiveEmptySearches +
                                    " consecutive searches with 0 results (total empty: " + _cumulativeEmptySearches + "). " +
                                    "The asset does not exist in this project. " +
                                    "Keep the default Image with no sprite for unresolved slots and move on.";
                                result = resultObj.ToString();
                            }
                        }
                        else if (count > 0)
                        {
                            _consecutiveEmptySearches = 0;
                        }
                    }
                    else
                    {
                        _consecutiveEmptySearches = 0;
                    }

                    if (resultObj["_multimodal"]?.Value<bool>() == true)
                    {
                        var images = resultObj["_images"] as JArray;
                        var declaredPaths = resultObj["_imagePaths"] as JArray;
                        if (images != null)
                        {
                            for (int imageIndex = 0; imageIndex < images.Count; imageIndex++)
                            {
                                var imageUrl = images[imageIndex]?.Type == JTokenType.String
                                    ? images[imageIndex].Value<string>()
                                    : images[imageIndex]?.ToString();
                                if (string.IsNullOrEmpty(imageUrl)) continue;
                                var imagePart = new ContentPart
                                {
                                    Type = "image_url",
                                    ImageUrl = new ImageUrl
                                    {
                                        Url = imageUrl,
                                        Detail = "low"
                                    }
                                };
                                if (!imageUrl.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
                                {
                                    imagePart.SourcePath = imageUrl;
                                }
                                else
                                {
                                    var sourcePath = declaredPaths != null && imageIndex < declaredPaths.Count
                                        ? declaredPaths[imageIndex]?.ToString()
                                        : FallbackImageSource(execArgs, imageIndex);
                                    var archived = SessionImageArchive.BackupDataUrl(
                                        ImageArchiveRole(call.Name, imageIndex), sourcePath, imageUrl);
                                    imagePart.SourcePath = string.IsNullOrEmpty(archived) ? sourcePath : archived;
                                }
                                pendingImageParts.Add(imagePart);
                            }
                        }
                        pendingAnalysisPrompt = BuildVisionPrompt(call.Name, resultObj);

                        resultObj.Remove("_images");
                        resultObj.Remove("_imagePaths");
                        resultObj.Remove("_multimodal");
                        result = resultObj.ToString();
                    }
                }
                catch { }

                if (call.Name == "map_design_rect_batch" || call.Name == "map_design_rect")
                {
                    if (_phase == AgentPhase.PlanStructure)
                        advanceToResolve = true;
                }
                else if (call.Name == "submit_ui_plan")
                {
                    try
                    {
                        var planObj = JObject.Parse(result);
                        if (planObj["success"]?.Value<bool>() == true && PlanWorkingMemory.Current != null)
                        {
                            submittedPlan = call;
                            if (IsReadOnlyAnalysisRequest(_pendingMessage))
                            {
                                PlanWorkingMemory.Set(PlanWorkingMemory.Current, locked: false);
                            }
                            else if (_reviewPlan)
                                pauseForPlanApproval = true;
                            else
                            {
                                PlanWorkingMemory.Set(PlanWorkingMemory.Current, locked: true);
                                advanceToBuild = true;
                            }
                        }
                    }
                    catch { }
                }
                else if (call.Name == "take_screenshot" && _phase == AgentPhase.Build)
                {
                    advanceToVerify = true;
                }

                if (call.Name == "request_prefab_edit")
                {
                    try
                    {
                        var editObj = JObject.Parse(result);
                        if (editObj["awaitingConfirmation"]?.Value<bool>() == true)
                            pauseForPrefabEdit = true;
                    }
                    catch { }
                }

                RecordToolResult(call, result);
                if (call != submittedPlan)
                    OnToolCall?.Invoke(call.Name, call.Arguments, result);
                ReportToolResult(call.Name, result);
            }

            if (stepHasBuildTool)
            {
                _totalBuildSteps++;
            }
            if (stepHasSearchOnly)
            {
                _totalSearchSteps++;
                if (_totalBuildSteps > 0)
                    _postBuildSearchSteps++;
            }

            // --- Post-analyze_screenshot guardrail ---
            bool stepHasAnalyze = false;
            bool stepHasExecuteCode = false;
            bool stepHasUiTool = false;
            foreach (var call in toolCalls)
            {
                if (call.Name == "analyze_screenshot"
                    || (call.Name == "take_screenshot" && _didAnalyzeScreenshot)) stepHasAnalyze = true;
                else if (call.Name == "execute_code") stepHasExecuteCode = true;
                // execute_code is itself a build tool, so the spiral check has to compare against the
                // dedicated UI tools only — otherwise the condition can never be true.
                else if (IsBuildTool(call.Name)) stepHasUiTool = true;
            }
            if (stepHasAnalyze)
            {
                _lastStepWasAnalyzeScreenshot = true;
                _postAnalyzeExecuteCodeCount = 0;
            }
            else if (_lastStepWasAnalyzeScreenshot)
            {
                if (stepHasExecuteCode && !stepHasUiTool)
                    _postAnalyzeExecuteCodeCount++;
                else if (stepHasUiTool)
                    _lastStepWasAnalyzeScreenshot = false;
            }

            if (pendingImageParts.Count > 0 && _settings.SupportsVision)
            {
                var parts = new List<ContentPart>();
                parts.Add(new ContentPart
                {
                    Type = "text",
                    Text = pendingAnalysisPrompt ?? "Please analyze the provided screenshot(s)."
                });
                parts.AddRange(pendingImageParts);
                _history.AddUserMultimodal(parts, injected: true);
                if (_history.Count > 0)
                    LogMessageAudit("vision_prompt", _history.Messages[_history.Count - 1]);
                OnDirective?.Invoke(parts[0].Text);
                ConsoleLogger.Log($"[Agent] Injected vision user message with {pendingImageParts.Count} image(s).");
            }

            if (_cts.IsCancellationRequested)
            {
                RecalculateContextUsage();
                return;
            }

            if (pauseForPrefabEdit && PrefabWorkflowContext.HasPendingEdit)
            {
                var question = PrefabWorkflowContext.PendingEditQuestion;
                if (!string.IsNullOrEmpty(question))
                {
                    _history.AddAssistant(question);
                    OnComplete?.Invoke(question);
                }
                ConsoleLogger.Log("[Agent] Waiting for confirmation to edit " + PrefabWorkflowContext.PendingEditPath);
                RecalculateContextUsage();
                TransitionTo(AgentState.WaitingConfirmation);
                return;
            }

            if (submittedPlan != null)
            {
                try
                {
                    OnPlanSubmitted?.Invoke(submittedPlan.Id, PlanWorkingMemory.Current, pauseForPlanApproval);
                    // The authoritative, possibly edited version is pinned in working memory.
                    // Don't send a second, stale copy in the assistant tool call.
                    submittedPlan.Arguments = UIExecutionPlan.ArchivedArguments;
                }
                catch (Exception e)
                {
                    HandleError("Could not save UI plan: " + e.Message);
                    return;
                }
            }

            if (pauseForPlanApproval)
            {
                SetPhase(AgentPhase.PlanApproval);
                ConsoleLogger.Log("[Pipeline] Waiting for plan approval.");
                TransitionTo(AgentState.WaitingPlanApproval);
                return;
            }

            if (advanceToBuild)
            {
                EnsureBuildTransaction();
                InjectDirective("Plan locked. " + (PlanWorkingMemory.Current?.BuildCompactSummary() ?? "") + " Enter Build and follow the plan.");
                SetPhase(AgentPhase.Build);
            }
            else if (advanceToResolve)
            {
                SetPhase(AgentPhase.ResolveAssets);
            }
            else if (advanceToVerify)
            {
                SetPhase(AgentPhase.VerifyAndFix);
            }

            InjectSearchBudgetNudgeIfNeeded();
            RecalculateContextUsage();
            TransitionTo(AgentState.Thinking);
        }

        private void InjectDirective(string content)
        {
            if (string.IsNullOrWhiteSpace(content)) return;
            LogMessageAudit("directive", _history.AddUser(content, true));
            OnDirective?.Invoke(content);
        }

        private int ResolveAssetsStepsUsed()
        {
            if (_phase != AgentPhase.ResolveAssets) return 0;
            return Math.Max(0, _currentStep - _phaseStartStep);
        }

        private bool IsResolveBudgetExhausted()
        {
            if (_phase != AgentPhase.ResolveAssets) return false;
            return ResolveAssetsStepsUsed() >= ResolveAssetsHardSteps
                || _resolvePreviewCalls >= ResolvePreviewBudget;
        }

        private bool ShouldAbortUnresolvedPlan()
        {
            if (_phase != AgentPhase.ResolveAssets) return false;
            if (IsReadOnlyAnalysisRequest(_pendingMessage)) return false;
            if (_resolveHardAtStep <= 0) return false;
            return _currentStep - _resolveHardAtStep >= ResolveSubmitGraceSteps;
        }

        private void InjectResolveBudgetNudgeIfNeeded()
        {
            if (IsResolveBudgetExhausted())
            {
                if (_resolveHardNudgeInjected) return;
                _resolveHardNudgeInjected = true;
                InjectDirective(
                    "ResolveAssets budget is exhausted. Stop searching and previewing. " +
                    "Call submit_ui_plan now with confirmed sprite paths. " +
                    "For anything still missing, set missing=true with analysis for manual assignment.");
                ConsoleLogger.Log($"[Agent] ResolveAssets hard budget reached (steps={ResolveAssetsStepsUsed()}, previews={_resolvePreviewCalls}).");
                return;
            }

            if (_resolveSoftNudgeInjected) return;
            if (ResolveAssetsStepsUsed() < ResolveAssetsSoftSteps) return;
            _resolveSoftNudgeInjected = true;
            InjectDirective(
                "You have searched and previewed enough to draft the plan. " +
                "Submit submit_ui_plan soon. If a sprite is still missing, record missing=true with analysis instead of searching again.");
            ConsoleLogger.Log($"[Agent] ResolveAssets soft budget reached (steps={ResolveAssetsStepsUsed()}, previews={_resolvePreviewCalls}).");
        }

        private static string BuildVisionPrompt(string toolName, JObject resultObj)
        {
            var message = resultObj?["message"]?.ToString();
            if (string.IsNullOrEmpty(message))
                message = "Please analyze the provided screenshot(s).";
            if (!string.Equals(toolName, "preview_sprites_sheet", StringComparison.OrdinalIgnoreCase))
                return message;
            var legend = FormatPreviewLegend(resultObj);
            if (string.IsNullOrEmpty(legend)) return message;
            return message + "\nLegend:\n" + legend;
        }

        private static string FormatPreviewLegend(JObject resultObj)
        {
            if (!(resultObj?["legend"] is JArray legend) || legend.Count == 0) return null;
            var sb = new StringBuilder();
            foreach (var token in legend)
            {
                if (!(token is JObject item)) continue;
                sb.Append(item["index"]?.ToString() ?? "?");
                sb.Append('=');
                sb.Append(item["assetPath"]?.ToString() ?? "");
                sb.AppendLine();
            }
            return sb.ToString().TrimEnd();
        }

        private void RememberPlanningEvidence(string toolName, string resultJson)
        {
            if (string.IsNullOrWhiteSpace(toolName) || string.IsNullOrWhiteSpace(resultJson)) return;
            try
            {
                var obj = JObject.Parse(resultJson);
                if (obj["success"]?.Value<bool>() == false) return;

                if (string.Equals(toolName, "get_project_config", StringComparison.OrdinalIgnoreCase))
                {
                    PlanWorkingMemory.RememberConfig(BuildConfigDigest(obj));
                    return;
                }
                if (string.Equals(toolName, "inspect_prefab_summary", StringComparison.OrdinalIgnoreCase))
                {
                    PlanWorkingMemory.RememberPrefab(BuildPrefabDigest(obj));
                    return;
                }
                if (string.Equals(toolName, "match_sprite_by_region_batch", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(toolName, "match_sprite_by_region", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(toolName, "search_sprites_by_text_batch", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(toolName, "search_sprites_by_text", StringComparison.OrdinalIgnoreCase))
                {
                    PlanWorkingMemory.RememberMatch(BuildMatchDigest(obj));
                    return;
                }
                if (string.Equals(toolName, "preview_sprites_sheet", StringComparison.OrdinalIgnoreCase))
                    PlanWorkingMemory.RememberPreview(BuildPreviewDigest(obj));
            }
            catch
            {
            }
        }

        private static string BuildConfigDigest(JObject obj)
        {
            var config = obj["config"] as JObject ?? obj;
            var sb = new StringBuilder();
            sb.AppendLine("[WORKING MEMORY — project config]");
            AppendMappingDigest(sb, "sprite", config["spriteMapping"] as JArray, "role", "assetPath");
            AppendMappingDigest(sb, "prefab", config["prefabMapping"] as JArray, "role", "prefabPath");
            if (config["referencePrefabs"] is JArray refs)
            {
                foreach (var item in refs)
                {
                    var path = item?.ToString();
                    if (!string.IsNullOrWhiteSpace(path))
                        sb.Append("reference=").AppendLine(path);
                }
            }
            return sb.ToString();
        }

        private static void AppendMappingDigest(StringBuilder sb, string kind, JArray mapping, string roleKey, string pathKey)
        {
            if (mapping == null) return;
            foreach (var token in mapping)
            {
                if (!(token is JObject item)) continue;
                var role = item[roleKey]?.ToString();
                var path = item[pathKey]?.ToString();
                if (string.IsNullOrWhiteSpace(role) || string.IsNullOrWhiteSpace(path)) continue;
                sb.Append(kind).Append(' ').Append(role).Append(" -> ").AppendLine(path);
            }
        }

        private static string BuildPrefabDigest(JObject obj)
        {
            var path = obj["path"]?.ToString();
            if (string.IsNullOrWhiteSpace(path)) return null;
            var sb = new StringBuilder();
            sb.Append("[WORKING MEMORY — prefab] ").Append(path);
            if (obj["sprites"] is JArray sprites && sprites.Count > 0)
            {
                sb.Append(" sprites=");
                int limit = Math.Min(8, sprites.Count);
                for (int i = 0; i < limit; i++)
                {
                    if (i > 0) sb.Append(", ");
                    sb.Append(sprites[i]?.ToString());
                }
            }
            return sb.ToString();
        }

        private static string BuildMatchDigest(JObject obj)
        {
            if (!(obj["results"] is JArray results) || results.Count == 0) return null;
            var sb = new StringBuilder();
            sb.AppendLine("[WORKING MEMORY — latest sprite matches]");
            foreach (var token in results)
            {
                if (!(token is JObject item)) continue;
                var label = item["label"]?.ToString() ?? item["query"]?.ToString() ?? "region";
                string path = item["assetPath"]?.ToString();
                if (string.IsNullOrEmpty(path) && item["matches"] is JArray matches && matches.Count > 0
                    && matches[0] is JObject best)
                    path = best["assetPath"]?.ToString();
                if (string.IsNullOrEmpty(path) && item["filenameCandidates"] is JArray names && names.Count > 0)
                    path = names[0]?.ToString();
                sb.Append(label).Append(" -> ").Append(string.IsNullOrEmpty(path) ? "(none)" : path);
                if (item["usableAsSprite"]?.Value<bool>() == false)
                    sb.Append(" [not a sprite]");
                sb.AppendLine();
            }
            return sb.ToString();
        }

        private static string BuildPreviewDigest(JObject obj)
        {
            var legend = FormatPreviewLegend(obj);
            if (string.IsNullOrEmpty(legend)) return null;
            return "[WORKING MEMORY — latest preview legend]\n" + legend;
        }

        private void InjectSearchBudgetNudgeIfNeeded()
        {
            if (_totalBuildSteps > 0 && _postBuildSearchSteps >= PostBuildSearchBudget && !_postBuildNudgeInjected)
            {
                _postBuildNudgeInjected = true;
                InjectDirective(
                    "You have been searching for a while after already creating elements. " +
                    "Please continue styling with the assets you have. Keep missing bindings as default Images with no sprite.");
                ConsoleLogger.Log($"[Agent] Post-build search nudge ({_postBuildSearchSteps} search steps after build).");
                return;
            }

            // Batch search nudge: remind agent to use batch tools when making consecutive single searches
            if (_consecutiveSingleSearchCalls >= MaxConsecutiveSingleSearchBeforeNudge && !_batchSearchNudgeInjected)
            {
                _batchSearchNudgeInjected = true;
                InjectDirective(
                    "You are making many individual search calls. Use batch tools instead: " +
                    "`search_assets_glob_batch` for multiple filename patterns, " +
                    "`search_sprites_by_text_batch` for multiple text queries. " +
                    "Batch all remaining searches into ONE call.");
                ConsoleLogger.Log($"[Agent] Batch search nudge injected ({_consecutiveSingleSearchCalls} consecutive single searches).");
                return;
            }

            // Post-analyze_screenshot guardrail: if agent keeps using execute_code after screenshot analysis
            if (_lastStepWasAnalyzeScreenshot && _postAnalyzeExecuteCodeCount >= MaxPostAnalyzeExecuteCode)
            {
                _lastStepWasAnalyzeScreenshot = false;
                InjectDirective(
                    "STOP using execute_code to debug rendering. You have used execute_code " + _postAnalyzeExecuteCodeCount +
                    " times after analyze_screenshot without fixing UI layout. " +
                    "The issue is in UI layout, NOT the camera or render pipeline. " +
                    "Use set_rect_transform_batch to fix positions/sizes, set_image_batch to fix sprites, " +
                    "and inspect_hierarchy/inspect_components to debug element structure.");
                ConsoleLogger.Log($"[Agent] Post-analyze execute_code guardrail triggered ({_postAnalyzeExecuteCodeCount} execute_code calls after analyze_screenshot).");
                return;
            }

            if (_phase == AgentPhase.ResolveAssets)
            {
                InjectResolveBudgetNudgeIfNeeded();
                return;
            }
            if (_phase == AgentPhase.PlanStructure) return;
            if (_totalBuildSteps > 0 || _searchBudgetWarningInjected) return;

            if (_totalSearchSteps >= SearchBudgetHard)
            {
                _searchBudgetWarningInjected = true;
                InjectDirective(
                    "You have spent many steps searching. Please start building now with the assets you found. " +
                    "Use default Images with no sprite for anything missing.");
                ConsoleLogger.Log($"[Agent] Search budget hard limit reached ({_totalSearchSteps} steps).");
            }
            else if (_totalSearchSteps >= SearchBudgetSoft)
            {
                _searchBudgetWarningInjected = true;
                InjectDirective(
                    "You have enough information to start building. " +
                    "Please begin creating UI elements now. Leave missing sprite slots as default Images with no sprite.");
                ConsoleLogger.Log($"[Agent] Search budget soft limit reached ({_totalSearchSteps} steps).");
            }
        }

        private void ReportToolResult(string toolName, string resultJson)
        {
            try
            {
                var obj = JObject.Parse(resultJson);
                var success = (bool)(obj["success"] ?? false);
                var message = obj["message"]?.ToString() ?? obj["error"]?.ToString() ?? resultJson;
                OnExecuted?.Invoke(success ? ActionResult.Ok($"[{toolName}] {message}") : ActionResult.Fail($"[{toolName}] {message}"));
            }
            catch
            {
                OnExecuted?.Invoke(ActionResult.Ok($"[{toolName}] done"));
            }
        }

        private void HandleError(string msg)
        {
            ConsoleLogger.Error(msg);
            DumpRecentContext();
            _state = AgentState.Error;
            OnStateChanged?.Invoke(_state);
            OnError?.Invoke(msg);
        }

        private void DumpRecentContext()
        {
            var sb = new StringBuilder();
            var messages = _history.Messages;
            int start = Math.Max(1, messages.Count - 6);
            for (int i = start; i < messages.Count; i++)
            {
                var m = messages[i];
                var preview = m.ArchiveContent ?? m.Content ?? "";
                sb.AppendLine($"  [{m.Role}] {preview}");
                if (m.ToolCalls != null)
                    foreach (var tc in m.ToolCalls)
                        sb.AppendLine($"    -> tool_call: {tc.Name}({(tc.Arguments?.Length > 120 ? tc.Arguments.Substring(0, 120) + "..." : tc.Arguments)})");
            }
            ConsoleLogger.LogBlock("ERROR_CONTEXT_LAST_MESSAGES", sb.ToString());
        }

        public void RequestPlainCompletion(string systemPrompt, string userPrompt, Action<string> onComplete, Action<string> onError)
        {
            _llm.CompleteTextAsync(systemPrompt, userPrompt, onComplete, e => onError?.Invoke(e.Message));
        }

        public void Dispose()
        {
            _cts?.Cancel();
            _llm?.Dispose();
        }
    }
}
