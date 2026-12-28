using System;
using Indey.UIPrefabBuilder.Config;
using Indey.UIPrefabBuilder.Core;
using Indey.UIPrefabBuilder.Indexing;
using Indey.UIPrefabBuilder.Logging;
using UnityEditor;
using UnityEngine;

namespace Indey.UIPrefabBuilder.UI
{
    public class SettingsPanel : IDisposable
    {
        private static SettingsApiKeyUndoHost _apiKeyUndoHost;
        private bool _showKey;
        private bool _keyLoaded;
        private bool _clearFocusNextDraw;
        private bool _foldLlm = true;
        private bool _foldAgent = true;
        private bool _foldIndexing = true;
        private bool _foldIndexDirs = true;
        private bool _foldIgnorePatterns;
        private Vector2 _scroll;
        private bool _repaintSubscribed;
        private bool _visionProbeInProgress;
        private string _visionProbeStatus = "";
        private bool _fileStatusDirty = true;
        private double _fileStatusTime = -1;
        private bool _visionPresent;
        private bool _textPresent;
        private long _visionSize;
        private long _textSize;
        private long _indexMetaSize;
        private long _indexVectorSize;
        private bool _pendingSave;
        private double _pendingSince;

        private const double SaveDebounceSeconds = 0.4;

        public SettingsPanel()
        {
            Undo.undoRedoPerformed += OnUndoRedoPerformed;
        }

        public void Dispose()
        {
            FlushPendingSave();
            Undo.undoRedoPerformed -= OnUndoRedoPerformed;
        }

        private static SettingsApiKeyUndoHost EnsureApiKeyUndoHost()
        {
            if (_apiKeyUndoHost == null)
            {
                _apiKeyUndoHost = ScriptableObject.CreateInstance<SettingsApiKeyUndoHost>();
                _apiKeyUndoHost.hideFlags = HideFlags.HideAndDontSave;
            }
            return _apiKeyUndoHost;
        }

        private string ApiKeyValue
        {
            get => EnsureApiKeyUndoHost().apiKey ?? "";
            set => EnsureApiKeyUndoHost().apiKey = value ?? "";
        }

        private void OnUndoRedoPerformed()
        {
            _clearFocusNextDraw = true;
            VisionCapabilityProbe.InvalidateCache();
            MarkPendingSave();
            RequestRepaint();
        }

        private void RecordSettingsUndo(BuilderSettings settings, string actionName)
        {
            if (settings == null) return;
            Undo.RecordObject(settings, actionName);
            MarkPendingSave();
        }

        private void RecordApiKeyUndo(string actionName)
        {
            Undo.RecordObject(EnsureApiKeyUndoHost(), actionName);
            MarkPendingSave();
        }

        private void RecordProjectConfigUndo(string actionName)
        {
            ProjectConfig.RecordUndo(actionName);
            MarkPendingSave();
        }

        private void EnsureKeyLoaded()
        {
            if (_keyLoaded) return;
            _keyLoaded = true;
            ApiKeyValue = SecureKeyStore.LoadApiKey();
        }

        private void EnsureRepaintOnDownload()
        {
            if (_repaintSubscribed) return;
            _repaintSubscribed = true;
            ModelDownloadManager.Instance.OnStateChanged += OnDownloadStateChanged;
        }

        private void OnDownloadStateChanged()
        {
            _fileStatusDirty = true;
            RequestRepaint();
        }

        private static void RequestRepaint()
        {
            foreach (var w in Resources.FindObjectsOfTypeAll<EditorWindow>())
            {
                if (w.GetType().Name.Contains("BuilderWindow"))
                    w.Repaint();
            }
        }

        #region LLM Configuration

        public void DrawLLMSettings()
        {
            EnsureKeyLoaded();

            if (!BuilderStyles.BeginSectionFoldout(ref _foldLlm, "LLM Configuration"))
                return;

            EditorGUILayout.BeginVertical(EditorStyles.helpBox);
            GUILayout.Space(BuilderStyles.SubGap);

            var settings = BuilderSettings.Get();

            EditorGUI.BeginChangeCheck();
            var newBaseUrl = EditorGUILayout.TextField("Base URL", settings.BaseUrl);
            var newModel = EditorGUILayout.TextField("Model", settings.ModelName);
            if (EditorGUI.EndChangeCheck())
            {
                RecordSettingsUndo(settings, "Edit LLM Endpoint");
                if (newBaseUrl != settings.BaseUrl || newModel != settings.ModelName)
                    VisionCapabilityProbe.InvalidateCache();
                settings.BaseUrl = newBaseUrl;
                settings.ModelName = newModel;
            }

            EditorGUILayout.BeginHorizontal();
            GUILayout.Label("API Key", GUILayout.Width(60));
            EditorGUI.BeginChangeCheck();
            var currentKey = ApiKeyValue;
            var newKey = _showKey
                ? EditorGUILayout.TextField(currentKey)
                : EditorGUILayout.PasswordField(currentKey, GUILayout.ExpandWidth(true));
            if (EditorGUI.EndChangeCheck() && !string.Equals(newKey, currentKey, StringComparison.Ordinal))
            {
                RecordApiKeyUndo("Edit API Key");
                ApiKeyValue = newKey;
            }
            if (BuilderStyles.IconButton(_showKey ? "icon_hide" : "icon_show", _showKey ? "Hide API Key" : "Show API Key", _showKey ? "Hide" : "Show", fallbackWidth: 40f))
                _showKey = !_showKey;
            EditorGUILayout.EndHorizontal();

            EditorGUI.BeginChangeCheck();
            var newTemperature = EditorGUILayout.FloatField("Temperature (-1=default)", settings.Temperature);
            var contextWindow = EditorGUILayout.IntField("Context Window (0 = Auto)", settings.ContextWindowTokens);
            var clampedWindow = contextWindow < 0 ? 0 : contextWindow;
            if (EditorGUI.EndChangeCheck() && (!Mathf.Approximately(newTemperature, settings.Temperature) || clampedWindow != settings.ContextWindowTokens))
            {
                RecordSettingsUndo(settings, "Edit LLM Parameters");
                settings.Temperature = newTemperature;
                settings.ContextWindowTokens = clampedWindow;
            }
            var resolvedWindow = ContextUsageTracker.ResolveContextWindow(settings);
            EditorGUILayout.HelpBox(
                settings.ContextWindowTokens <= 0
                    ? $"Auto: {resolvedWindow:N0} tokens for the current model."
                    : $"Using {resolvedWindow:N0} tokens as the context limit.",
                MessageType.None);

            EditorGUI.BeginDisabledGroup(_visionProbeInProgress);
            var wantVision = EditorGUILayout.Toggle("Supports Vision", settings.SupportsVision);
            EditorGUI.EndDisabledGroup();

            if (wantVision != settings.SupportsVision)
            {
                if (wantVision)
                    BeginVisionProbe(settings);
                else
                {
                    RecordSettingsUndo(settings, "Toggle Supports Vision");
                    settings.SupportsVision = false;
                    settings.AutoDisableVisualVerification();
                    _visionProbeStatus = "";
                    VisionCapabilityProbe.InvalidateCache();
                    PersistKeyAndSettings(settings);
                }
            }

            EditorGUILayout.HelpBox(
                "On: probes the API with a tiny test image (required for design mockups).\n" +
                "Off: text-only UI building; design images cannot be attached.",
                MessageType.None);

            if (_visionProbeInProgress)
                EditorGUILayout.HelpBox("Checking vision support…", MessageType.Info);
            else if (!string.IsNullOrEmpty(_visionProbeStatus))
                EditorGUILayout.HelpBox(_visionProbeStatus, settings.SupportsVision ? MessageType.Info : MessageType.Warning);

            EditorGUILayout.EndVertical();
        }

        private void BeginVisionProbe(BuilderSettings settings)
        {
            if (_visionProbeInProgress) return;

            SecureKeyStore.SaveApiKey(ApiKeyValue);
            settings.Save();

            _visionProbeInProgress = true;
            _visionProbeStatus = "Checking…";
            RequestRepaint();

            VisionCapabilityProbe.ProbeAsync(settings, result =>
            {
                _visionProbeInProgress = false;
                if (result != null && result.Supported)
                {
                    settings.SupportsVision = true;
                    settings.RestoreAutoDisabledVisualVerification();
                    _visionProbeStatus = "Vision verified.";
                    PersistKeyAndSettings(settings);
                }
                else
                {
                    var reason = result?.Reason ?? "Unknown failure.";
                    var inconclusive = result != null && result.IsAuthOrNetworkError;
                    settings.SupportsVision = false;
                    if (!inconclusive)
                        settings.AutoDisableVisualVerification();
                    _visionProbeStatus = inconclusive ? "Vision probe inconclusive." : "Vision not available.";
                    PersistKeyAndSettings(settings);
                    EditorUtility.DisplayDialog(
                        inconclusive ? "Vision Probe Inconclusive" : "Vision Not Supported",
                        inconclusive
                            ? "Supports Vision was not enabled because the probe could not be completed (auth/network/probe error).\nCheck the API Key, network and endpoint, then try again.\n\n" + reason +
                              "\n\nYou can still build UI with text-only prompts."
                            : "Supports Vision was turned off because the probe failed.\n\n" + reason +
                              "\n\nYou can still build UI with text-only prompts.",
                        "OK");
                }
                RequestRepaint();
            }, force: true);
        }

        private void PersistKeyAndSettings(BuilderSettings settings)
        {
            SecureKeyStore.SaveApiKey(ApiKeyValue);
            settings.Save();
        }

        #endregion

        #region Agent Configuration

        public void DrawAgentSettings()
        {
            if (!BuilderStyles.BeginSectionFoldout(ref _foldAgent, "Agent Configuration"))
                return;

            EditorGUILayout.BeginVertical(EditorStyles.helpBox);
            GUILayout.Space(BuilderStyles.SubGap);

            var settings = BuilderSettings.Get();

            EditorGUI.BeginChangeCheck();
            var newOutputLanguage = (AgentLanguage)EditorGUILayout.EnumPopup(
                new GUIContent("Output Language", "Language for replies, plans, and session titles. Thinking summaries depend on model support."),
                settings.OutputLanguage);
            var newRequestTimeout = EditorGUILayout.IntField("Timeout (s)", settings.RequestTimeoutSeconds);
            var newMaxSteps = EditorGUILayout.IntField("Max Steps (0=\u221e)", settings.MaxAgentSteps);
            var newMaxRetries = EditorGUILayout.IntField("Max Retries", settings.MaxRetryCount);
            var newExecTimeout = EditorGUILayout.IntField("Exec Timeout (s)", settings.ExecuteTimeoutSeconds);
            var newAutoExecute = EditorGUILayout.Toggle("Auto Execute", settings.AutoExecute);

            GUILayout.Space(BuilderStyles.SubGap);
            GUILayout.Label("Thinking", BuilderStyles.SectionLabel);
            var newEnableReasoning = EditorGUILayout.Toggle("Enable Deep Thinking", settings.EnableReasoning);
            if (EditorGUI.EndChangeCheck())
            {
                RecordSettingsUndo(settings, "Edit Agent Settings");
                settings.OutputLanguage = newOutputLanguage;
                settings.RequestTimeoutSeconds = newRequestTimeout;
                settings.MaxAgentSteps = newMaxSteps;
                settings.MaxRetryCount = newMaxRetries;
                settings.ExecuteTimeoutSeconds = newExecTimeout;
                settings.AutoExecute = newAutoExecute;
                settings.EnableReasoning = newEnableReasoning;
            }
            EditorGUILayout.HelpBox("When enabled, the model uses its own default thinking mode and the client records any returned thinking summary. Applies to multimodal models that support thinking, including OpenAI, Gemini, DeepSeek, Grok, and Qwen.", MessageType.None);

            GUILayout.Space(BuilderStyles.SubGap);
            GUILayout.Label("Vision", BuilderStyles.SectionLabel);
            EditorGUI.BeginDisabledGroup(!settings.SupportsVision);
            var currentVer = settings.EnableVisualVerification && settings.SupportsVision;
            var ver = EditorGUILayout.Toggle("Visual Verification", currentVer);
            if (settings.SupportsVision && ver != currentVer)
            {
                RecordSettingsUndo(settings, "Toggle Visual Verification");
                settings.SetVisualVerificationByUser(ver);
            }
            else if (!settings.SupportsVision)
                settings.AutoDisableVisualVerification();
            EditorGUI.EndDisabledGroup();
            if (!settings.SupportsVision)
                EditorGUILayout.HelpBox("Requires Supports Vision.", MessageType.None);

            EditorGUILayout.EndVertical();
        }

        #endregion

        #region Asset Indexing

        public void DrawAssetIndexing()
        {
            EnsureRepaintOnDownload();

            if (!BuilderStyles.BeginSectionFoldout(ref _foldIndexing, "Asset Indexing"))
                return;

            EditorGUILayout.BeginVertical(EditorStyles.helpBox);
            GUILayout.Space(BuilderStyles.SubGap);

            var settings = BuilderSettings.Get();
            var newEnableIndexing = EditorGUILayout.Toggle("Enable Asset Indexing", settings.EnableAssetIndexing);
            if (newEnableIndexing != settings.EnableAssetIndexing)
            {
                RecordSettingsUndo(settings, "Toggle Asset Indexing");
                settings.EnableAssetIndexing = newEnableIndexing;
            }

            if (!settings.EnableAssetIndexing)
            {
                EditorGUILayout.EndVertical();
                return;
            }

            GUILayout.Space(BuilderStyles.SubGap);
            DrawDependencies(settings);
            GUILayout.Space(BuilderStyles.SubGap);
            DrawIndexDirectories();
            GUILayout.Space(BuilderStyles.SubGap);
            DrawIgnorePatterns();
            GUILayout.Space(BuilderStyles.SubGap);
            DrawSearchParameters();
            GUILayout.Space(BuilderStyles.SubGap);
            DrawIndexActions();

            EditorGUILayout.EndVertical();
        }

        private void DrawDependencies(BuilderSettings settings)
        {
            GUILayout.Label("Dependencies", BuilderStyles.SectionLabel);

            var dm = ModelDownloadManager.Instance;
            var sentisOk = IndexingSetupWizard.IsSentisInstalled();
            EnsureFileStatus();
            var visionOk = _visionPresent;
            var textOk = _textPresent;

            EditorGUILayout.BeginHorizontal();
            BuilderStyles.StatusIcon(sentisOk);
            GUILayout.Label("Unity Sentis", EditorStyles.miniLabel, GUILayout.Width(90));
            GUILayout.Label(sentisOk ? "Installed" : "Not installed", EditorStyles.miniLabel);
            GUILayout.FlexibleSpace();
            if (sentisOk)
            {
                if (GUILayout.Button("Remove", EditorStyles.miniButton, GUILayout.Width(55)))
                    IndexingSetupWizard.RemoveSentis();
            }
            else
            {
                if (GUILayout.Button("Install", EditorStyles.miniButton, GUILayout.Width(55)))
                    IndexingSetupWizard.InstallSentis();
            }
            EditorGUILayout.EndHorizontal();

            DrawModelRow(
                "CLIP Vision",
                visionOk,
                dm.IsDownloading && dm.CurrentTask == DownloadTaskType.VisionModel,
                _visionSize,
                () => dm.EnqueueVisionModel(),
                () => dm.CancelCurrent(),
                () => IndexingSetupWizard.RemoveVisionModel());

            DrawModelRow(
                "CLIP Text",
                textOk,
                dm.IsDownloading && dm.CurrentTask == DownloadTaskType.TextModel,
                _textSize,
                () => dm.EnqueueTextModel(),
                () => dm.CancelCurrent(),
                () => IndexingSetupWizard.RemoveTextModel());

            if (dm.IsDownloading)
            {
                GUILayout.Space(2);
                EditorGUILayout.BeginHorizontal();
                GUILayout.Space(16);
                var rect = EditorGUILayout.GetControlRect(false, 18);
                EditorGUI.ProgressBar(rect, dm.Progress, BuildProgressLabel(dm));
                EditorGUILayout.EndHorizontal();

                if (dm.QueueCount > 0)
                {
                    EditorGUILayout.BeginHorizontal();
                    GUILayout.Space(16);
                    GUILayout.Label($"{dm.QueueCount} task(s) queued", EditorStyles.miniLabel);
                    if (GUILayout.Button("Cancel All", EditorStyles.miniButton, GUILayout.Width(65)))
                        dm.CancelAll();
                    EditorGUILayout.EndHorizontal();
                }
            }

            if (dm.State == DownloadState.Failed && !string.IsNullOrEmpty(dm.LastError))
            {
                EditorGUILayout.BeginHorizontal();
                GUILayout.Space(16);
                GUILayout.Label($"Last error: {dm.LastError}", BuilderStyles.ErrorLabel);
                EditorGUILayout.EndHorizontal();
            }

            EditorGUILayout.BeginHorizontal();
            GUILayout.Space(16);
            GUILayout.Label("Path:", EditorStyles.miniLabel, GUILayout.Width(30));
            var newModelPath = EditorGUILayout.TextField(settings.EmbeddingModelPath);
            if (!string.Equals(newModelPath, settings.EmbeddingModelPath, StringComparison.Ordinal))
            {
                RecordSettingsUndo(settings, "Edit Embedding Model Path");
                settings.EmbeddingModelPath = newModelPath;
            }
            EditorGUILayout.EndHorizontal();
        }

        private void DrawModelRow(string label, bool isReady, bool isDownloading, long fileSize,
            Action onDownload, Action onCancel, Action onRemove)
        {
            var dm = ModelDownloadManager.Instance;

            EditorGUILayout.BeginHorizontal();

            if (isDownloading)
                BuilderStyles.ColoredLabel("\u21bb", BuilderStyles.InfoBlue, EditorStyles.label, GUILayout.Width(16));
            else
                BuilderStyles.StatusIcon(isReady);

            GUILayout.Label(label, EditorStyles.miniLabel, GUILayout.Width(90));

            if (isDownloading)
                GUILayout.Label("Downloading...", EditorStyles.miniLabel);
            else if (isReady)
                GUILayout.Label($"Ready ({FormatFileSize(fileSize)})", EditorStyles.miniLabel);
            else
                GUILayout.Label("Not found", EditorStyles.miniLabel);

            GUILayout.FlexibleSpace();

            if (isDownloading)
            {
                if (GUILayout.Button("Cancel", EditorStyles.miniButton, GUILayout.Width(55)))
                    onCancel?.Invoke();
            }
            else if (isReady)
            {
                GUI.enabled = !dm.IsDownloading;
                if (GUILayout.Button("Remove", EditorStyles.miniButton, GUILayout.Width(55)))
                    onRemove?.Invoke();
                GUI.enabled = true;
            }
            else
            {
                GUI.enabled = !dm.IsDownloading;
                if (GUILayout.Button("Download", EditorStyles.miniButton, GUILayout.Width(65)))
                    onDownload?.Invoke();
                GUI.enabled = true;
            }

            EditorGUILayout.EndHorizontal();
        }

        private static string BuildProgressLabel(ModelDownloadManager dm)
        {
            var pct = (dm.Progress * 100f).ToString("F1") + "%";
            if (dm.SpeedMBps > 0.01f)
                return $"{dm.ProgressText}  ({pct} - {dm.SpeedMBps:F1} MB/s)";
            return $"{dm.ProgressText}  ({pct})";
        }

        private void DrawIndexDirectories()
        {
            var dirs = ProjectConfig.Current?.assetDirectories;
            int count = 0;
            if (dirs != null)
            {
                for (int i = 0; i < dirs.Count; i++)
                {
                    if (dirs[i] != null && !string.IsNullOrWhiteSpace(dirs[i].path))
                        count++;
                }
            }

            if (!BuilderStyles.BeginSectionFoldout(ref _foldIndexDirs, $"Index Directories ({count})"))
                return;

            EditorGUILayout.HelpBox(
                "Configure these directories in Project Config -> Asset Directories. They are used for both asset indexing and AI search.",
                MessageType.Info);

            EditorGUI.indentLevel++;
            if (count == 0)
            {
                EditorGUILayout.LabelField("No asset directories configured.", EditorStyles.miniLabel);
            }
            else
            {
                for (int i = 0; i < dirs.Count; i++)
                {
                    var entry = dirs[i];
                    if (entry == null || string.IsNullOrWhiteSpace(entry.path)) continue;
                    EditorGUILayout.LabelField(entry.path + "  [" + entry.role + "]", EditorStyles.miniLabel);
                }
            }
            EditorGUI.indentLevel--;
        }

        private void DrawIgnorePatterns()
        {
            var ic = GetOrCreateIndexingConfig();
            if (ic == null) return;

            if (!BuilderStyles.BeginSectionFoldout(ref _foldIgnorePatterns,
                    $"Ignore Patterns ({ic.ignorePatterns.Count})"))
                return;

            EditorGUI.indentLevel++;

            int removeIdx = -1;
            for (int i = 0; i < ic.ignorePatterns.Count; i++)
            {
                EditorGUILayout.BeginHorizontal();
                var newPattern = EditorGUILayout.TextField(ic.ignorePatterns[i]);
                if (!string.Equals(newPattern, ic.ignorePatterns[i], StringComparison.Ordinal))
                {
                    RecordProjectConfigUndo("Edit Ignore Pattern");
                    ic.ignorePatterns[i] = newPattern;
                }
                if (GUILayout.Button("\u00d7", EditorStyles.miniButton, GUILayout.Width(BuilderStyles.RemoveIconWidth)))
                    removeIdx = i;
                EditorGUILayout.EndHorizontal();
            }

            if (removeIdx >= 0)
            {
                RecordProjectConfigUndo("Remove Ignore Pattern");
                ic.ignorePatterns.RemoveAt(removeIdx);
            }

            EditorGUILayout.BeginHorizontal();
            GUILayout.FlexibleSpace();
            if (GUILayout.Button("+ Add Pattern", EditorStyles.miniButton, GUILayout.Width(BuilderStyles.AddLabeledWidth)))
            {
                RecordProjectConfigUndo("Add Ignore Pattern");
                ic.ignorePatterns.Add("*.png");
            }
            EditorGUILayout.EndHorizontal();

            EditorGUI.indentLevel--;
        }

        private void DrawSearchParameters()
        {
            var ic = GetOrCreateIndexingConfig();
            if (ic == null) return;

            GUILayout.Label("Search Parameters", BuilderStyles.SectionLabel);

            EditorGUI.BeginChangeCheck();
            var newTopK = EditorGUILayout.IntField("Top K Results", ic.topKDefault);
            var newMinConf = EditorGUILayout.Slider("Min Confidence", ic.minConfidenceThreshold, 0f, 1f);
            if (EditorGUI.EndChangeCheck())
            {
                RecordProjectConfigUndo("Edit Search Parameters");
                ic.topKDefault = newTopK;
                ic.minConfidenceThreshold = newMinConf;
            }
        }

        private void DrawIndexActions()
        {
            GUILayout.Label("Index Status", BuilderStyles.SectionLabel);

            var indexer = AssetIndexer.Instance;
            EnsureFileStatus();
            var indexDir = System.IO.Path.Combine(
                System.IO.Path.GetDirectoryName(Application.dataPath),
                "Library", "UIPrefabBuilder", "Index");
            var metaFile = System.IO.Path.Combine(indexDir, "AssetIndexMeta.json");
            var vecFile = System.IO.Path.Combine(indexDir, "AssetVectors.bytes");

            EditorGUILayout.BeginHorizontal();
            if (indexer.IsReady)
            {
                BuilderStyles.StatusIcon(true);
                GUILayout.Label($"Indexed: {indexer.IndexedCount} assets", EditorStyles.miniLabel);
            }
            else
            {
                BuilderStyles.StatusIcon(false, warning: true);
                GUILayout.Label("Not initialized", EditorStyles.miniLabel);
            }
            EditorGUILayout.EndHorizontal();

            long metaSize = _indexMetaSize;
            long vecSize = _indexVectorSize;
            long totalSize = metaSize + vecSize;

            EditorGUILayout.BeginHorizontal();
            GUILayout.Space(16);
            GUILayout.Label($"Storage: {FormatFileSize(totalSize)}", EditorStyles.miniLabel);
            GUILayout.Label($"(Meta: {FormatFileSize(metaSize)}, Vectors: {FormatFileSize(vecSize)})",
                EditorStyles.miniLabel);
            EditorGUILayout.EndHorizontal();

            if (indexer.LastBuildTimestamp > 0)
            {
                var buildTime = DateTimeOffset.FromUnixTimeSeconds(indexer.LastBuildTimestamp).LocalDateTime;
                EditorGUILayout.BeginHorizontal();
                GUILayout.Space(16);
                GUILayout.Label($"Last built: {buildTime:yyyy-MM-dd HH:mm:ss}", EditorStyles.miniLabel);
                EditorGUILayout.EndHorizontal();
            }

            GUILayout.Space(BuilderStyles.SubGap);

            EditorGUILayout.BeginHorizontal();

            if (indexer.IsIndexing)
            {
                GUI.enabled = false;
                GUILayout.Button("Building...", EditorStyles.miniButton);
                GUI.enabled = true;
                if (GUILayout.Button("Cancel", EditorStyles.miniButton, GUILayout.Width(55)))
                    indexer.Cancel();
            }
            else
            {
                if (GUILayout.Button(indexer.IndexedCount > 0 ? "Rebuild Index" : "Build Index",
                    EditorStyles.miniButton))
                {
                    indexer.EnsureInitialized();
                    indexer.RebuildFullIndex();
                    _fileStatusDirty = true;
                }
            }

            if (BuilderStyles.IconTextButton("icon_folder", "Open", "Open index folder"))
            {
                if (!System.IO.Directory.Exists(indexDir))
                    System.IO.Directory.CreateDirectory(indexDir);
                EditorUtility.RevealInFinder(indexDir);
            }

            GUI.enabled = indexer.IndexedCount > 0 && !indexer.IsIndexing;
            if (BuilderStyles.IconButton("icon_clear", "Clear Index", "Clear", fallbackWidth: 50f))
            {
                if (EditorUtility.DisplayDialog("Clear Index",
                    $"Delete all {indexer.IndexedCount} indexed entries?\n\n" +
                    $"This will free {FormatFileSize(totalSize)} of storage.",
                    "Clear", "Cancel"))
                {
                    if (System.IO.File.Exists(metaFile)) System.IO.File.Delete(metaFile);
                    if (System.IO.File.Exists(vecFile)) System.IO.File.Delete(vecFile);
                    indexer.Dispose();
                    _fileStatusDirty = true;
                    ConsoleLogger.Log("[AssetIndexer] Index cleared.");
                }
            }
            GUI.enabled = true;

            EditorGUILayout.EndHorizontal();
        }

        private static string FormatFileSize(long bytes)
        {
            if (bytes < 1024) return $"{bytes} B";
            if (bytes < 1024 * 1024) return $"{bytes / 1024f:F1} KB";
            if (bytes < 1024 * 1024 * 1024) return $"{bytes / (1024f * 1024f):F1} MB";
            return $"{bytes / (1024f * 1024f * 1024f):F2} GB";
        }

        #endregion

        #region Helpers

        private void DrawSettingsToolbar()
        {
            BuilderStyles.DrawPanelToolbar("Settings", () =>
            {
                GUILayout.FlexibleSpace();

                if (BuilderStyles.IconTextButton("icon_folder", "Open", "Open settings folder", style: BuilderStyles.IconToolbarButtonStyle))
                    OpenBuilderSettingsFolder();
                if (BuilderStyles.IconTextButton("icon_refresh", "Refresh", "Refresh", style: BuilderStyles.IconToolbarButtonStyle))
                    RefreshFromDisk();
            }, 55f);
        }

        private void MarkPendingSave()
        {
            _pendingSave = true;
            _pendingSince = EditorApplication.timeSinceStartup;
        }

        private void TryFlushPendingSave()
        {
            if (!_pendingSave) return;
            if (EditorApplication.timeSinceStartup - _pendingSince < SaveDebounceSeconds) return;
            FlushPendingSave();
        }

        public void FlushPendingSave()
        {
            if (!_pendingSave) return;
            _pendingSave = false;
            SaveAllSettings();
        }

        private void SaveAllSettings()
        {
            EnsureKeyLoaded();
            SecureKeyStore.SaveApiKey(ApiKeyValue);
            BuilderSettings.Get().Save();
            ProjectConfig.SaveQuiet();
            _fileStatusDirty = true;
        }

        private void EnsureFileStatus()
        {
            if (!_fileStatusDirty && EditorApplication.timeSinceStartup - _fileStatusTime < 1.0)
                return;

            _visionPresent = ModelDownloadManager.IsVisionModelPresent();
            _textPresent = ModelDownloadManager.IsTextModelPresent();
            _visionSize = ModelDownloadManager.GetVisionModelSize();
            _textSize = ModelDownloadManager.GetTextModelSize();

            var indexDir = System.IO.Path.Combine(
                System.IO.Path.GetDirectoryName(Application.dataPath),
                "Library", "UIPrefabBuilder", "Index");
            var metaFile = System.IO.Path.Combine(indexDir, "AssetIndexMeta.json");
            var vecFile = System.IO.Path.Combine(indexDir, "AssetVectors.bytes");
            _indexMetaSize = System.IO.File.Exists(metaFile) ? new System.IO.FileInfo(metaFile).Length : 0;
            _indexVectorSize = System.IO.File.Exists(vecFile) ? new System.IO.FileInfo(vecFile).Length : 0;
            _fileStatusTime = EditorApplication.timeSinceStartup;
            _fileStatusDirty = false;
        }

        private void OpenBuilderSettingsFolder()
        {
            FlushPendingSave();
            BuilderSettings.Get().Save();
            var dir = BuilderSettings.SettingsFolder;
            if (string.IsNullOrEmpty(dir)) return;
            if (!System.IO.Directory.Exists(dir))
                System.IO.Directory.CreateDirectory(dir);
            EditorUtility.RevealInFinder(dir);
        }

        private void RefreshFromDisk() 
        { 
            FlushPendingSave(); 
            _keyLoaded = false; 
            EnsureKeyLoaded(); 
            ProjectConfig.Reload(); 
            VisionCapabilityProbe.InvalidateCache(); 
            _fileStatusDirty = true; 
            _clearFocusNextDraw = true; 
            RequestRepaint(); 
        }

        private static IndexingConfig GetOrCreateIndexingConfig()
        {
            var config = ProjectConfig.Current;
            if (config == null) return null;

            if (config.indexingConfig == null)
                config.indexingConfig = new IndexingConfig();
            return config.indexingConfig;
        }

        #endregion

        #region Draw Entry Points

        public void Draw(Rect rect)
        {
            if (_clearFocusNextDraw)
            {
                _clearFocusNextDraw = false;
                GUI.FocusControl(null);
                EditorGUIUtility.editingTextField = false;
            }

            BuilderStyles.EnsureStyles();
            GUILayout.BeginArea(rect);
            DrawSettingsToolbar();
            _scroll = EditorGUILayout.BeginScrollView(_scroll);

            EditorGUI.BeginChangeCheck();
            DrawLLMSettings();
            GUILayout.Space(BuilderStyles.SectionGap);
            DrawAgentSettings();
            GUILayout.Space(BuilderStyles.SectionGap);
            DrawAssetIndexing();
            if (EditorGUI.EndChangeCheck())
                MarkPendingSave();

            TryFlushPendingSave();
            EditorGUILayout.EndScrollView();
            GUILayout.EndArea();
        }

        #endregion
    }

    internal sealed class SettingsApiKeyUndoHost : ScriptableObject
    {
        public string apiKey = "";
    }
}
