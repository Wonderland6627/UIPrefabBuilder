using System;
using System.Collections.Generic;
using Indey.UIPrefabBuilder.Config;
using Indey.UIPrefabBuilder.Core;
using UnityEditor;
using UnityEngine;
using UnityEngine.UI;

namespace Indey.UIPrefabBuilder.UI
{
    public sealed class PlanReviewPanel : EditorWindow
    {
        private const float MinEditorWidth = 500f;
        private const float MinPreviewWidth = 280f;
        private const float SplitterWidth = 4f;
        private const double HighlightDuration = 1.0;
        private SplitView _split;
        private Vector2 _scroll;
        private UIExecutionPlan _draft;
        private string _boundJson;
        private PlanCard _card;
        private Func<bool> _canEdit;
        private Action<UIExecutionPlan> _onSaved;
        private int _tab;
        private string _error;
        private bool _pickerOpen;
        private GUIStyle _prose, _editor, _locateButtonStyle;
        private List<MarkdownBlock> _markdown;
        private readonly PlanEditHistory _history = new PlanEditHistory();
        private double _lastTypingTime;
        private readonly HashSet<PlanHierarchyNode> _hiddenNodes = new HashSet<PlanHierarchyNode>();
        private readonly HashSet<PlanHierarchyNode> _highlightedNodes = new HashSet<PlanHierarchyNode>();
        private double _highlightUntil;
        private bool _highlightTicking;
        private PlanHierarchyNode _pendingScrollNode;
        private PlanSpriteBinding _pendingScrollBinding;
        private readonly HashSet<PlanSpriteBinding> _missing = new HashSet<PlanSpriteBinding>();
        private readonly Dictionary<string, bool> _fold = new Dictionary<string, bool>();
        private readonly Dictionary<string, Sprite> _spriteCache = new Dictionary<string, Sprite>();

        public static PlanReviewPanel Open(PlanCard card, Func<bool> canEdit, Action<UIExecutionPlan> onSaved)
        {
            var plan = card.Read();
            var window = CreateInstance<PlanReviewPanel>();
            window._card = card;
            window._draft = plan;
            window._history.Reset(plan, window._hiddenNodes);
            window._boundJson = window._history.CurrentJson;
            window._canEdit = canEdit;
            window._onSaved = onSaved;
            window.titleContent = new GUIContent("UI Plan");
            window.minSize = new Vector2(MinEditorWidth + SplitterWidth + MinPreviewWidth, 420);
            var host = EditorGUIUtility.GetMainWindowPosition();
            var size = new Vector2(Mathf.Clamp(host.width * .8f, window.minSize.x, 1080),
                Mathf.Clamp(host.height * .8f, window.minSize.y, 760));
            window.position = new Rect(host.center - size * .5f, size);
            window._split = new SplitView("UIPrefabBuilder_PlanPreviewWidth", SplitDirection.Horizontal,
                380f, MinPreviewWidth, splitterThickness: SplitterWidth);
            window.saveChangesMessage = "Save changes to this plan?";
            window.ShowUtility();
            return window;
        }

        public bool IsShowing(PlanCard card) => _card == card;
        private bool Editable => _draft?.locked == false && _card?.Status == PlanCard.Draft && _canEdit?.Invoke() == true;

        public bool TrySave()
        {
            if (!hasUnsavedChanges) return true;
            SaveChanges();
            return !hasUnsavedChanges;
        }

        public override void SaveChanges()
        {
            if (!Editable) return;
            try
            {
                var saved = _card.SaveDraft(_draft, _boundJson);
                _boundJson = saved.ToJson();
                _draft.summary = saved.summary;
                _history.MarkSaved(_boundJson);
                _markdown = null;
                _error = null;
                hasUnsavedChanges = false;
                base.SaveChanges();
                _onSaved(saved);
            }
            catch (Exception e)
            {
                _error = e.Message;
                Focus();
                Repaint();
            }
        }

        public void RefreshAccess(UIExecutionPlan locked = null)
        {
            if (locked != null)
            {
                _draft = UIExecutionPlan.FromJson(locked.ToJson());
                _hiddenNodes.Clear();
                _markdown = null;
            }
            ClearHighlight();
            _history.Reset(_draft, _hiddenNodes);
            _tab = 0;
            _scroll = Vector2.zero;
            Repaint();
        }

        private void OnDisable()
        {
            StopHighlightTicker();
        }

        private void OnGUI()
        {
            if (_card == null || _draft == null || _canEdit == null)
            {
                EditorGUILayout.HelpBox("Reopen this plan from its chat card.", MessageType.Info);
                return;
            }
            var editable = Editable;
            HandleHistoryShortcuts();
            // A picker sends several updates while browsing. Don't move its row
            // to another section (and reassign its control ID) until it closes.
            if (Event.current.commandName == "ObjectSelectorUpdated") _pickerOpen = true;
            if (Event.current.commandName == "ObjectSelectorClosed") _pickerOpen = false;
            if (Event.current.type == EventType.Layout && !_pickerOpen)
            {
                _missing.Clear();
                foreach (var binding in _draft.spriteBindings)
                    if (binding != null && (binding.missing || LoadSprite(binding.assetPath) == null))
                        _missing.Add(binding);
            }
            if (_prose == null)
            {
                _prose = new GUIStyle(EditorStyles.wordWrappedLabel) { richText = true, fontSize = 13 };
                _editor = new GUIStyle(EditorStyles.textArea) { wordWrap = true, fontSize = 13 };
            }

            var body = new Rect(Vector2.zero, position.size);
            float previewWidth = Mathf.Clamp(_split.SplitPosition, MinPreviewWidth, body.width - MinEditorWidth - SplitterWidth);
            float editorWidth = body.width - previewWidth - SplitterWidth;
            var divider = new Rect(editorWidth, 0, SplitterWidth, body.height);
            _split.HandleReverseHorizontalSplitter(divider, body, MinEditorWidth + SplitterWidth);
            if (_split.IsDragging) Repaint();

            using (new GUILayout.AreaScope(new Rect(0, 0, editorWidth, body.height)))
                DrawEditor(editable, editorWidth);
            using (new GUILayout.AreaScope(new Rect(divider.xMax, 0, previewWidth, body.height)))
                PlanPreview.Draw(_draft, LoadSprite, _hiddenNodes, _highlightedNodes, HighlightStrength(), LocateFromPreview);
        }

        private void HandleHistoryShortcuts()
        {
            var ev = Event.current;
            if (ev.type == EventType.MouseDown || ev.type == EventType.DragPerform)
                _history.EndGroup();

            bool redo;
            if (ev.type == EventType.KeyDown && (ev.control || ev.command) && !ev.alt &&
                (ev.keyCode == KeyCode.Z || ev.keyCode == KeyCode.Y))
                redo = ev.keyCode == KeyCode.Y || ev.shift;
            else if ((ev.type == EventType.ValidateCommand || ev.type == EventType.ExecuteCommand) &&
                     (ev.commandName == "Undo" || ev.commandName == "Redo"))
                redo = ev.commandName == "Redo";
            else return;

            bool execute = ev.type != EventType.ValidateCommand;
            ev.Use();
            if (execute) MoveHistory(redo);
        }

        private void MoveHistory(bool redo)
        {
            if (!_history.Move(redo, Editable, ref _draft, _hiddenNodes)) return;
            ClearHighlight();
            GUI.FocusControl(null);
            GUIUtility.keyboardControl = 0;
            EditorGUIUtility.editingTextField = false;
            _pickerOpen = false;
            _markdown = null;
            _error = null;
            hasUnsavedChanges = Editable && _history.CurrentJson != _boundJson;
            Repaint();
            // Restoring a snapshot may change the list sizes and control IDs.
            GUIUtility.ExitGUI();
        }

        private string ChangeGroup()
        {
            var ev = Event.current;
            if (_pickerOpen || ev.commandName == "ObjectSelectorClosed") return "sprite";
            if (ev.commandName == "ColorPickerChanged") return "color";
            if (ev.rawType == EventType.MouseDrag) return "drag:" + GUIUtility.hotControl;
            if (ev.rawType != EventType.KeyDown || GUIUtility.keyboardControl == 0) return null;
            var now = EditorApplication.timeSinceStartup;
            if (now - _lastTypingTime > .8) _history.EndGroup();
            _lastTypingTime = now;
            return "typing:" + GUIUtility.keyboardControl;
        }

        private void DrawEditor(bool editable, float width)
        {
            EditorGUILayout.BeginHorizontal(EditorStyles.toolbar);
            GUILayout.Label(editable ? "Draft" : "Read only", EditorStyles.boldLabel);
            using (new EditorGUI.DisabledScope(!_history.CanUndo))
                if (BuilderStyles.IconTextButton("icon_undo", "Undo", "Ctrl/Cmd+Z", style: BuilderStyles.IconToolbarButtonStyle)) MoveHistory(false);
            using (new EditorGUI.DisabledScope(!_history.CanRedo))
                if (BuilderStyles.IconTextButton("icon_redo", "Redo", "Ctrl+Y or Ctrl/Cmd+Shift+Z", style: BuilderStyles.IconToolbarButtonStyle)) MoveHistory(true);
            GUILayout.FlexibleSpace();
            if (BuilderStyles.IconTextButton("icon_folder", "Open", "Show plan file in folder", style: BuilderStyles.IconToolbarButtonStyle)) EditorUtility.RevealInFinder(_card.FilePath);
            if (BuilderStyles.IconTextButton("icon_copy", "Copy Markdown", "Copy plan markdown to clipboard", style: BuilderStyles.IconToolbarButtonStyle)) EditorGUIUtility.systemCopyBuffer = _draft.summary;
            if (editable)
            {
                using (new EditorGUI.DisabledScope(!hasUnsavedChanges))
                    if (BuilderStyles.IconTextButton("icon_save", "Save", "Save plan (Ctrl/Cmd+S)", style: BuilderStyles.IconToolbarButtonStyle)) TrySave();
                var ev = Event.current;
                if (ev.type == EventType.KeyDown && ev.keyCode == KeyCode.S && (ev.control || ev.command))
                {
                    TrySave();
                    ev.Use();
                }
            }
            EditorGUILayout.EndHorizontal();
            GUILayout.Space(8);
            var tabs = editable ? new[] { "Plan", "Execution details", "Edit Markdown" } : new[] { "Plan", "Execution details" };
            int tab = GUILayout.Toolbar(Mathf.Min(_tab, tabs.Length - 1), tabs);
            if (_tab != tab)
            {
                GUI.FocusControl(null);
                _tab = tab;
                _scroll = Vector2.zero;
            }
            if (!string.IsNullOrEmpty(_error)) EditorGUILayout.HelpBox(_error, MessageType.Error);
            _scroll = EditorGUILayout.BeginScrollView(_scroll);
            EditorGUILayout.BeginVertical(GUILayout.Width(width - 28));
            GUILayout.Space(8);
            EditorGUI.BeginChangeCheck();
            if (_tab == 0)
            {
                if (_markdown == null)
                {
                    _markdown = MarkdownView.Parse(_draft.summary, MarkdownView.Theme.ForEditorSkin(EditorGUIUtility.isProSkin));
                    for (int i = 0; i < _markdown.Count; i++)
                    {
                        var block = _markdown[i];
                        if (block.Kind == MarkdownBlockKind.Text)
                            _markdown[i] = new MarkdownBlock(block.Kind, PlanPreview.WithSwatches(block.Text), block.Language);
                    }
                }
                foreach (var block in _markdown)
                    GUILayout.Label(block.Text, block.Kind == MarkdownBlockKind.Text ? _prose : EditorStyles.wordWrappedLabel);
                GUILayout.Space(12);
                GUILayout.Label($"{_draft.hierarchyNodes.Count} nodes   ·   {_draft.spriteBindings.Count} sprites   ·   {_missing.Count} missing", EditorStyles.miniBoldLabel);
                if (!string.IsNullOrEmpty(_draft.targetPrefabPath))
                    GUILayout.Label(_draft.targetPrefabPath, EditorStyles.wordWrappedMiniLabel);
                DrawMissing(editable);
            }
            else if (_tab == 2 && editable)
            {
                var height = _editor.CalcHeight(new GUIContent(_draft.summary), width - 36);
                _draft.summary = EditorGUILayout.TextArea(_draft.summary, _editor, GUILayout.MinHeight(Mathf.Max(position.height - 100, height + 24)));
            }
            else
            {
                DrawDetails(editable);
            }
            if (EditorGUI.EndChangeCheck())
            {
                _history.Record(_draft, _hiddenNodes, ChangeGroup());
                _markdown = null;
                hasUnsavedChanges = editable && _history.CurrentJson != _boundJson;
                Repaint();
            }
            EditorGUILayout.EndVertical();
            EditorGUILayout.EndScrollView();
        }

        private void DrawDetails(bool editable)
        {
            DrawSection("files", "Files & Prefabs", editable, () =>
            {
                if (_card.Mode == PrefabWorkflowMode.Modify)
                    EditorGUILayout.LabelField("Confirmed prefab", _card.ApplyTarget ?? "(not confirmed)");
                else
                    _draft.targetPrefabPath = EditorGUILayout.TextField("Target Prefab", _draft.targetPrefabPath ?? "");
                EditorGUILayout.LabelField("Workflow", _card.Mode.ToString());
                DrawStringList("Reused Sub Prefabs", _draft.reusedSubPrefabs);
                DrawStringList("Reference Prefabs", _draft.referencePrefabs);
            });

            DrawSection("tree", $"UI Hierarchy ({_draft.hierarchyNodes.Count})", true, () => DrawHierarchy(editable));
            DrawSection("sprites", $"Sprite Bindings ({_draft.spriteBindings.Count - _missing.Count})", true, () => DrawSprites(false, editable));
            DrawMissing(editable);
        }

        private void DrawHierarchy(bool editable)
        {
            EditorGUILayout.BeginHorizontal();
            GUILayout.Label("SetActive · Preview only", EditorStyles.miniLabel);
            if (editable) GUILayout.Label("Drop a Sprite onto an Image row", EditorStyles.miniLabel);
            using (new EditorGUI.DisabledScope(_hiddenNodes.Count == 0))
            {
                if (GUILayout.Button("Show All", EditorStyles.miniButton, GUILayout.Width(68)))
                {
                    _hiddenNodes.Clear();
                    GUI.changed = true;
                    Repaint();
                }
            }
            EditorGUILayout.EndHorizontal();

            float highlightStrength = HighlightStrength();
            for (int i = 0; i < _draft.hierarchyNodes.Count; i++)
            {
                var node = _draft.hierarchyNodes[i];
                if (node == null) continue;
                var key = "node" + i;
                _fold.TryGetValue(key, out var expanded);
                var row = EditorGUILayout.BeginHorizontal();
                if (Event.current.type == EventType.Repaint)
                {
                    if (_pendingScrollNode == node)
                    {
                        _scroll.y = Mathf.Max(0f, row.y - 80f);
                        _pendingScrollNode = null;
                        Repaint();
                    }
                    if (highlightStrength > 0f && _highlightedNodes.Contains(node))
                        DrawRowHighlight(row, highlightStrength);
                }
                bool isImage = node.controlType?.IndexOf("Image", StringComparison.OrdinalIgnoreCase) >= 0;
                bool isText = node.IsTextNode();
                if (isImage && editable) HandleSpriteDrop(row, node);
                GUILayout.Space(16 + HierarchyDepth(node) * 14);
                bool active = !_hiddenNodes.Contains(node);
                if (GUILayout.Toggle(active, GUIContent.none, GUILayout.Width(18)) != active)
                {
                    if (active) _hiddenNodes.Add(node);
                    else _hiddenNodes.Remove(node);
                    GUI.changed = true;
                    Repaint();
                }
                var label = BuildNodeRowLabel(node, isText, out var textSwatch);
                bool nextExpanded = EditorGUILayout.Foldout(expanded, label, true);
                _fold[key] = nextExpanded;
                if (!expanded && nextExpanded) HighlightNode(node);
                if (isText)
                    DrawColorSwatch(textSwatch);
                _locateButtonStyle ??= new GUIStyle(EditorStyles.miniButton)
                {
                    alignment = TextAnchor.MiddleCenter,
                    padding = new RectOffset(4, 4, 3, 3),
                };
                var prevContentColor = GUI.contentColor;
                GUI.contentColor = new Color(0.68f, 0.68f, 0.68f, 1f);
                bool locateClicked = BuilderStyles.IconButton("icon_locate", "Highlight in Preview", "Locate", width: 22f, fallbackWidth: 48f, style: _locateButtonStyle);
                bool copyClicked = BuilderStyles.IconButton("icon_copy", "Copy node full path", "Copy", width: 22f, fallbackWidth: 44f, style: _locateButtonStyle);
                GUI.contentColor = prevContentColor;
                if (locateClicked)
                    HighlightNode(node);
                if (copyClicked)
                    CopyWithToast(BuildNodeFullPath(node), "node path");
                if (isImage)
                {
                    using (new EditorGUI.DisabledScope(!editable))
                    {
                        var binding = _draft.BindingFor(node);
                        var sprite = binding?.missing == false ? LoadSprite(binding.assetPath) : null;
                        var selected = (Sprite)EditorGUILayout.ObjectField(sprite, typeof(Sprite), false, GUILayout.Width(128));
                        if (editable && selected != sprite) AssignSprite(binding, selected, node);
                    }
                }
                EditorGUILayout.EndHorizontal();
                if (!_fold[key]) continue;
                DrawSectionBody(editable, () =>
                {
                    var name = EditorGUILayout.DelayedTextField("Name", node.name);
                    if (!string.IsNullOrWhiteSpace(name) && name != node.name)
                    {
                        foreach (var child in _draft.hierarchyNodes)
                            if (child != null && child.parent == node.name) child.parent = name;
                        foreach (var binding in _draft.spriteBindings)
                            if (binding != null && binding.nodeName == node.name) binding.nodeName = name;
                        node.name = name;
                    }
                    node.parent = EditorGUILayout.TextField("Parent", node.parent ?? "");
                    node.controlType = EditorGUILayout.TextField("Control", node.controlType ?? "");
                    node.siblingOrder = EditorGUILayout.IntField("Sibling order", node.siblingOrder);
                    node.anchor = EditorGUILayout.TextField("Anchor", node.anchor ?? "");
                    var size = EditorGUILayout.Vector2Field("Size", new Vector2(node.width, node.height));
                    node.width = size.x;
                    node.height = size.y;
                    var pos = EditorGUILayout.Vector2Field("Position", new Vector2(node.x, node.y));
                    node.x = pos.x;
                    node.y = pos.y;
                    if (isText)
                    {
                        DrawTextNodeInspector(node, editable);
                    }
                    else
                    {
                        DrawColorRow("Color", ref node.color, Color.white, editable);
                    }
                    var slot = EditorGUILayout.DelayedTextField("Sprite slot", node.spriteSlot ?? "");
                    if (slot != node.spriteSlot && editable)
                    {
                        node.spriteSlot = slot;
                        _draft.EnsureSpriteSlots();
                    }
                    node.notes = EditorGUILayout.TextField("Notes", node.notes ?? "");
                });
            }
        }

        private static readonly string[] FontStyleOptions = { "(Default)", "Normal", "Bold", "Italic", "BoldAndItalic" };
        private static readonly string[] AlignmentOptions =
        {
            "(Default)", "Left", "Center", "Right",
            "TopLeft", "TopCenter", "TopRight",
            "BottomLeft", "BottomCenter", "BottomRight"
        };

        private static string BuildNodeRowLabel(PlanHierarchyNode node, bool isText, out Color swatch)
        {
            swatch = Color.white;
            var baseLabel = $"{node.name}   ·   {node.controlType}   {node.width:0}×{node.height:0}";
            if (!isText) return string.IsNullOrEmpty(node.text) ? baseLabel : $"{baseLabel}   {node.text}";

            var visual = PlanPreview.ResolveTextVisual(node);
            swatch = visual.Color;

            var parts = new List<string> { baseLabel };
            if (!string.IsNullOrEmpty(node.text))
            {
                var snippet = node.text.Length > 24 ? node.text.Substring(0, 24) + "…" : node.text;
                parts.Add($"\"{snippet}\"");
            }

            parts.Add($"{visual.FontSize:0}pt");

            if (!string.IsNullOrWhiteSpace(visual.PresetName))
                parts.Add($"[{visual.PresetName}]");
            else if (!string.IsNullOrWhiteSpace(visual.FontDisplayName))
                parts.Add(visual.FontDisplayName);
            else if (!string.IsNullOrWhiteSpace(visual.FontRole))
                parts.Add($"role:{visual.FontRole}");

            if (visual.FontStyle != FontStyle.Normal)
                parts.Add(visual.FontStyle.ToString());
            if (visual.OutlineWidth > 0f)
                parts.Add("Outline");
            if (visual.Shadow)
                parts.Add("Shadow");

            return string.Join("   ·   ", parts);
        }

        private static void DrawColorSwatch(Color color)
        {
            var r = GUILayoutUtility.GetRect(14f, 14f, GUILayout.Width(14f), GUILayout.Height(14f));
            r.y += 2f;
            if (Event.current.type != EventType.Repaint) return;
            EditorGUI.DrawRect(r, new Color(0.1f, 0.1f, 0.1f, 0.9f));
            EditorGUI.DrawRect(new Rect(r.x + 1f, r.y + 1f, r.width - 2f, r.height - 2f), color);
        }

        private static void DrawColorRow(string label, ref string colorText, Color fallback, bool editable)
        {
            EditorGUILayout.BeginHorizontal();
            colorText = EditorGUILayout.TextField(label, colorText ?? "");
            var tint = PlanPreview.TryColor(colorText, out var parsed) ? parsed : fallback;
            EditorGUI.BeginChangeCheck();
            var picked = EditorGUILayout.ColorField(GUIContent.none, tint, true, true, false, GUILayout.Width(112));
            if (EditorGUI.EndChangeCheck() && editable)
                colorText = "#" + ColorUtility.ToHtmlStringRGBA(picked);
            EditorGUILayout.EndHorizontal();
        }

        private void DrawTextNodeInspector(PlanHierarchyNode node, bool editable)
        {
            var typo = ProjectConfig.Current?.typography;

            node.text = EditorGUILayout.TextField("Text", node.text ?? "");

            // Style Preset (dropdown when configured, fallback to text field)
            if (typo?.stylePresets != null && typo.stylePresets.Count > 0)
            {
                var names = new List<string> { "(None)" };
                foreach (var p in typo.stylePresets)
                    if (p != null && !string.IsNullOrWhiteSpace(p.name)) names.Add(p.name);
                int cur = string.IsNullOrWhiteSpace(node.stylePreset)
                    ? 0
                    : names.FindIndex(n => string.Equals(n, node.stylePreset, StringComparison.OrdinalIgnoreCase));
                if (cur < 0) { names.Add(node.stylePreset); cur = names.Count - 1; }
                int next = EditorGUILayout.Popup("Style preset", cur, names.ToArray());
                if (editable && next != cur)
                    node.stylePreset = next == 0 ? "" : names[next];
            }
            else
            {
                node.stylePreset = EditorGUILayout.TextField("Style preset", node.stylePreset ?? "");
            }

            // Font Role (dropdown when configured)
            if (typo?.fontMapping != null && typo.fontMapping.Count > 0)
            {
                var roles = new List<string> { "(None)" };
                foreach (var f in typo.fontMapping)
                    if (f != null && !string.IsNullOrWhiteSpace(f.role)) roles.Add(f.role);
                int cur = string.IsNullOrWhiteSpace(node.fontRole)
                    ? 0
                    : roles.FindIndex(r => string.Equals(r, node.fontRole, StringComparison.OrdinalIgnoreCase));
                if (cur < 0) { roles.Add(node.fontRole); cur = roles.Count - 1; }
                int next = EditorGUILayout.Popup("Font role", cur, roles.ToArray());
                if (editable && next != cur)
                    node.fontRole = next == 0 ? "" : roles[next];
            }
            else
            {
                node.fontRole = EditorGUILayout.TextField("Font role", node.fontRole ?? "");
            }

            // Font Asset (accepts Font or TMP_FontAsset without hard TMPro dependency)
            var currentFontObj = !string.IsNullOrWhiteSpace(node.fontAssetPath)
                ? AssetDatabase.LoadMainAssetAtPath(node.fontAssetPath)
                : null;
            var pickedFontObj = EditorGUILayout.ObjectField("Font asset", currentFontObj, typeof(UnityEngine.Object), false);
            if (editable && pickedFontObj != currentFontObj)
                node.fontAssetPath = pickedFontObj != null ? AssetDatabase.GetAssetPath(pickedFontObj).Replace('\\', '/') : "";
            node.fontAssetPath = EditorGUILayout.TextField("Font path", node.fontAssetPath ?? "");

            node.fontSize = EditorGUILayout.IntField("Font size", node.fontSize);
            DrawColorRow("Color", ref node.color, Color.white, editable);

            // Font Style
            int styleIdx = FindOptionIndex(FontStyleOptions, node.fontStyle);
            int nextStyleIdx = EditorGUILayout.Popup("Font style", styleIdx, FontStyleOptions);
            if (editable && nextStyleIdx != styleIdx)
                node.fontStyle = nextStyleIdx == 0 ? "" : FontStyleOptions[nextStyleIdx];

            // Alignment
            int alignIdx = FindOptionIndex(AlignmentOptions, node.alignment);
            int nextAlignIdx = EditorGUILayout.Popup("Alignment", alignIdx, AlignmentOptions);
            if (editable && nextAlignIdx != alignIdx)
                node.alignment = nextAlignIdx == 0 ? "" : AlignmentOptions[nextAlignIdx];

            // Outline
            node.outlineWidth = Mathf.Max(0f, EditorGUILayout.FloatField("Outline width", node.outlineWidth));
            if (node.outlineWidth > 0f || !string.IsNullOrEmpty(node.outlineColor))
                DrawColorRow("Outline color", ref node.outlineColor, new Color(0f, 0f, 0f, 0.85f), editable);

            // Shadow
            node.shadow = EditorGUILayout.Toggle("Shadow", node.shadow);
            if (node.shadow || !string.IsNullOrEmpty(node.shadowColor))
                DrawColorRow("Shadow color", ref node.shadowColor, new Color(0f, 0f, 0f, 0.65f), editable);

            // Custom serialized fields (generic key/value pairs for any custom Text subclass)
            DrawCustomFieldsEditor(node, editable);
        }

        private static int FindOptionIndex(string[] options, string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return 0;
            for (int i = 1; i < options.Length; i++)
                if (string.Equals(options[i], value.Trim(), StringComparison.OrdinalIgnoreCase))
                    return i;
            return 0;
        }

        private static void DrawCustomFieldsEditor(PlanHierarchyNode node, bool editable)
        {
            int count = node.customFields?.Count ?? 0;
            EditorGUILayout.BeginHorizontal();
            GUILayout.Label($"Custom fields ({count})", EditorStyles.miniLabel);
            GUILayout.FlexibleSpace();
            using (new EditorGUI.DisabledScope(!editable))
            {
                if (GUILayout.Button("+ Field", EditorStyles.miniButton, GUILayout.Width(56)))
                {
                    node.customFields ??= new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    var key = "Field";
                    for (int n = 2; node.customFields.ContainsKey(key); n++)
                        key = "Field" + n;
                    node.customFields[key] = "";
                    GUI.changed = true;
                }
            }
            EditorGUILayout.EndHorizontal();

            if (node.customFields == null || node.customFields.Count == 0) return;

            var keys = new List<string>(node.customFields.Keys);
            string removeKey = null;
            string renameFrom = null, renameTo = null;

            foreach (var k in keys)
            {
                var val = node.customFields[k] ?? "";
                EditorGUILayout.BeginHorizontal();
                var newKey = EditorGUILayout.DelayedTextField(k);
                var newVal = EditorGUILayout.TextField(val);
                if (editable)
                {
                    if (!string.IsNullOrWhiteSpace(newKey) && newKey != k && !node.customFields.ContainsKey(newKey))
                    {
                        renameFrom = k;
                        renameTo = newKey;
                    }
                    if (newVal != val)
                        node.customFields[k] = newVal;
                }
                using (new EditorGUI.DisabledScope(!editable))
                {
                    if (GUILayout.Button("x", EditorStyles.miniButton, GUILayout.Width(20)))
                        removeKey = k;
                }
                EditorGUILayout.EndHorizontal();
            }

            if (renameFrom != null && renameTo != null)
            {
                var v = node.customFields[renameFrom];
                node.customFields.Remove(renameFrom);
                node.customFields[renameTo] = v;
                GUI.changed = true;
            }
            if (removeKey != null)
            {
                node.customFields.Remove(removeKey);
                if (node.customFields.Count == 0) node.customFields = null;
                GUI.changed = true;
            }
        }

        private void HandleSpriteDrop(Rect row, PlanHierarchyNode node)
        {
            var evt = Event.current;
            if (evt.type != EventType.DragUpdated && evt.type != EventType.DragPerform) return;
            if (!row.Contains(evt.mousePosition)) return;

            var assets = DragAndDrop.objectReferences;
            var asset = assets.Length == 1 ? assets[0] : null;
            var sprite = asset as Sprite;
            if (asset is Texture2D) sprite = LoadSprite(AssetDatabase.GetAssetPath(asset));
            bool valid = sprite != null && EditorUtility.IsPersistent(sprite);
            DragAndDrop.visualMode = valid ? DragAndDropVisualMode.Copy : DragAndDropVisualMode.Rejected;
            if (valid && evt.type == EventType.DragPerform)
            {
                DragAndDrop.AcceptDrag();
                AssignSprite(_draft.BindingFor(node), sprite, node);
            }
            evt.Use();
        }

        private void AssignSprite(PlanSpriteBinding binding, Sprite sprite, PlanHierarchyNode node = null)
        {
            if (!Editable) return;
            var path = sprite != null ? AssetDatabase.GetAssetPath(sprite) : "";
            // Plans and build tools resolve a sprite by asset path only.
            if (sprite != null && LoadSprite(path) != sprite)
            {
                ShowNotification(new GUIContent("This sprite cannot be resolved by asset path. Use a standalone Sprite."));
                return;
            }
            if (binding != null && !binding.missing && sprite != null && binding.assetPath == path) return;
            if (node != null) binding = _draft.GetNodeBindingForEdit(node);
            binding.assetPath = path;
            binding.missing = sprite == null;
            binding.source = sprite == null ? "None" : "User";
            binding.confidence = sprite == null ? 0f : 1f;
            GUI.changed = true;
        }

        private void DrawMissing(bool editable)
        {
            if (_missing.Count == 0) return;
            GUILayout.Space(8);
            DrawSection("missing", $"Missing sprites ({_missing.Count})", true, () =>
            {
                EditorGUILayout.HelpBox(editable
                    ? "Click a card to highlight it in Preview. Assign a Sprite below; unassigned slots build as default Images (Source Image: None)."
                    : "Click a card to highlight it in Preview. Unassigned slots use default Images (Source Image: None).", MessageType.Info);
                DrawSprites(true, editable);
            });
        }

        private void DrawSprites(bool missing, bool editable)
        {
            float highlightStrength = HighlightStrength();
            for (int i = 0; i < _draft.spriteBindings.Count; i++)
            {
                var bind = _draft.spriteBindings[i];
                if (bind == null || _missing.Contains(bind) != missing) continue;
                var nodes = FindNodesForBinding(bind);
                var node = nodes.Count > 0 ? nodes[0] : null;
                var cardRect = EditorGUILayout.BeginHorizontal(EditorStyles.helpBox);
                if (Event.current.type == EventType.Repaint)
                {
                    if (_pendingScrollBinding == bind)
                    {
                        _scroll.y = Mathf.Max(0f, cardRect.y - 80f);
                        _pendingScrollBinding = null;
                        Repaint();
                    }
                    if (highlightStrength > 0f && IsAnyHighlighted(nodes))
                        DrawRowHighlight(cardRect, highlightStrength);
                }
                var sprite = bind.missing ? null : LoadSprite(bind.assetPath);
                var preview = GUILayoutUtility.GetRect(40, 40, GUILayout.Width(40), GUILayout.Height(40));
                if (sprite != null && sprite.texture != null)
                {
                    var uv = UnityEngine.Sprites.DataUtility.GetOuterUV(sprite);
                    var scale = 40f / Mathf.Max(1, Mathf.Max(sprite.rect.width, sprite.rect.height));
                    var size = sprite.rect.size * scale;
                    GUI.DrawTextureWithTexCoords(new Rect(preview.center - size * .5f, size), sprite.texture,
                        Rect.MinMaxRect(uv.x, uv.y, uv.z, uv.w));
                }
                else
                    GUI.Label(preview, "None", EditorStyles.centeredGreyMiniLabel);

                EditorGUILayout.BeginVertical();
                var name = node?.name ?? bind.nodeName;
                var title = string.IsNullOrEmpty(bind.slot) ? name : string.IsNullOrEmpty(name) ? bind.slot : bind.slot + "   ·   " + name;
                EditorGUILayout.BeginHorizontal();
                EditorGUILayout.LabelField(title, EditorStyles.miniBoldLabel);
                if (nodes.Count > 0 && BuilderStyles.IconButton("icon_hierarchy", "Jump to UI Hierarchy & highlight in Preview", "Hierarchy", fallbackWidth: 66f))
                    HighlightNodes(nodes, jumpToHierarchy: true);
                if (!string.IsNullOrEmpty(bind.assetPath) && BuilderStyles.IconButton("icon_copy", "Copy asset path", "Copy", fallbackWidth: 44f))
                    CopyWithToast(bind.assetPath, "asset path");
                EditorGUILayout.EndHorizontal();
                if (missing)
                {
                    var analysis = string.IsNullOrWhiteSpace(bind.analysis) ? node?.notes : bind.analysis;
                    GUILayout.Label(string.IsNullOrWhiteSpace(analysis) ? "No matching sprite recorded." : analysis,
                        EditorStyles.wordWrappedLabel);
                    if (!bind.missing && sprite == null && !string.IsNullOrEmpty(bind.assetPath))
                        GUILayout.Label("Cannot load a Sprite at this path:", EditorStyles.miniBoldLabel);
                }
                if (!string.IsNullOrEmpty(bind.assetPath))
                    GUILayout.Label(bind.assetPath, EditorStyles.wordWrappedMiniLabel);
                using (new EditorGUI.DisabledScope(!editable))
                {
                    var picked = (Sprite)EditorGUILayout.ObjectField(sprite, typeof(Sprite), false);
                    if (editable && picked != sprite) AssignSprite(bind, picked);
                    if (!Enum.TryParse<Image.Type>(bind.imageType, true, out var type) || !Enum.IsDefined(typeof(Image.Type), type))
                        type = Image.Type.Simple;
                    var selected = (Image.Type)EditorGUILayout.EnumPopup("Image.Type", type);
                    if (editable && selected != type) bind.imageType = selected.ToString();
                }
                EditorGUILayout.EndVertical();
                EditorGUILayout.EndHorizontal();

                if (nodes.Count == 0) continue;
                var ev = Event.current;
                if (ev.type == EventType.MouseDown && ev.button == 0 && cardRect.Contains(ev.mousePosition))
                {
                    HighlightNodes(nodes);
                    ev.Use();
                }
            }
        }

        private List<PlanHierarchyNode> FindNodesForBinding(PlanSpriteBinding bind)
        {
            var matches = new List<PlanHierarchyNode>();
            if (bind == null || _draft?.hierarchyNodes == null) return matches;
            foreach (var n in _draft.hierarchyNodes)
            {
                if (n == null) continue;
                if (_draft.BindingFor(n) == bind
                    || (!string.IsNullOrEmpty(bind.nodeName) && string.Equals(n.name, bind.nodeName, StringComparison.OrdinalIgnoreCase))
                    || (!string.IsNullOrEmpty(bind.slot) && string.Equals(n.spriteSlot, bind.slot, StringComparison.OrdinalIgnoreCase)))
                    matches.Add(n);
            }
            return matches;
        }

        private bool IsAnyHighlighted(List<PlanHierarchyNode> nodes)
        {
            if (_highlightedNodes.Count == 0 || nodes == null) return false;
            for (int i = 0; i < nodes.Count; i++)
                if (_highlightedNodes.Contains(nodes[i])) return true;
            return false;
        }

        private void HighlightNode(PlanHierarchyNode node)
        {
            if (node == null) return;
            HighlightNodes(new[] { node });
        }

        private void HighlightNodes(IEnumerable<PlanHierarchyNode> nodes, bool jumpToHierarchy = false)
        {
            _highlightedNodes.Clear();
            PlanHierarchyNode first = null;
            if (nodes != null)
            {
                foreach (var n in nodes)
                {
                    if (n == null) continue;
                    if (first == null) first = n;
                    _highlightedNodes.Add(n);
                }
            }
            if (_highlightedNodes.Count == 0)
            {
                ClearHighlight();
                return;
            }
            _highlightUntil = EditorApplication.timeSinceStartup + HighlightDuration;
            StartHighlightTicker();
            if (jumpToHierarchy && first != null)
            {
                GUI.FocusControl(null);
                _tab = 1;
                _fold["tree"] = true;
                _pendingScrollNode = first;
            }
            Repaint();
        }

        private void LocateFromPreview(PlanHierarchyNode node)
        {
            if (node == null) return;
            var binding = _draft.BindingFor(node);
            if (_tab == 0 && binding != null && _missing.Contains(binding))
            {
                GUI.FocusControl(null);
                _fold["missing"] = true;
                _pendingScrollNode = null;
                _pendingScrollBinding = binding;
                HighlightNode(node);
                return;
            }
            _pendingScrollBinding = null;
            HighlightNodes(new[] { node }, jumpToHierarchy: true);
        }

        private void ClearHighlight()
        {
            _highlightedNodes.Clear();
            _pendingScrollNode = null;
            _pendingScrollBinding = null;
            _highlightUntil = 0;
            StopHighlightTicker();
        }

        private float HighlightStrength()
        {
            if (_highlightedNodes.Count == 0) return 0f;
            double remaining = _highlightUntil - EditorApplication.timeSinceStartup;
            if (remaining <= 0) return 0f;
            // Hold full brightness for the first 0.65s, then fade smoothly over the last 0.35s.
            const double fadeWindow = 0.35;
            return remaining >= fadeWindow ? 1f : Mathf.Clamp01((float)(remaining / fadeWindow));
        }

        private void StartHighlightTicker()
        {
            if (_highlightTicking) return;
            _highlightTicking = true;
            EditorApplication.update += TickHighlight;
        }

        private void StopHighlightTicker()
        {
            if (!_highlightTicking) return;
            _highlightTicking = false;
            EditorApplication.update -= TickHighlight;
        }

        private void TickHighlight()
        {
            if (_highlightedNodes.Count == 0 || EditorApplication.timeSinceStartup >= _highlightUntil)
            {
                _highlightedNodes.Clear();
                StopHighlightTicker();
            }
            Repaint();
        }

        private static void DrawRowHighlight(Rect rect, float strength)
        {
            float alpha = Mathf.Clamp01(strength);
            EditorGUI.DrawRect(rect, new Color(1f, 0.78f, 0.16f, 0.22f * alpha));
            EditorGUI.DrawRect(new Rect(rect.x, rect.y, 3f, rect.height), new Color(1f, 0.80f, 0.18f, 0.95f * alpha));
        }

        private void CopyWithToast(string text, string label)
        {
            if (string.IsNullOrEmpty(text)) return;
            EditorGUIUtility.systemCopyBuffer = text;
            ShowNotification(new GUIContent($"Copied {label}:\n{text}"), 0.5);
        }

        private string BuildNodeFullPath(PlanHierarchyNode node)
        {
            if (node == null || string.IsNullOrEmpty(node.name)) return "";
            var segments = new List<string> { node.name };
            var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { node.name };
            var parent = node.parent;
            while (!string.IsNullOrEmpty(parent) && segments.Count < 16)
            {
                var parentName = parent.Substring(parent.LastIndexOf('/') + 1);
                if (!visited.Add(parentName)) break;
                PlanHierarchyNode found = null;
                foreach (var candidate in _draft.hierarchyNodes)
                {
                    if (candidate != null && string.Equals(candidate.name, parentName, StringComparison.OrdinalIgnoreCase))
                    {
                        found = candidate;
                        break;
                    }
                }
                if (found == null)
                {
                    segments.Add(parent);
                    break;
                }
                segments.Add(found.name);
                parent = found.parent;
            }
            segments.Reverse();
            return string.Join("/", segments);
        }

        private void DrawSection(string key, string title, bool editable, Action body)
        {
            if (!_fold.ContainsKey(key)) _fold[key] = true;
            _fold[key] = EditorGUILayout.Foldout(_fold[key], title, true);
            if (!_fold[key]) return;
            DrawSectionBody(editable, body);
        }

        private static void DrawSectionBody(bool editable, Action body)
        {
            EditorGUI.indentLevel++;
            using (new EditorGUI.DisabledScope(!editable)) body();
            EditorGUI.indentLevel--;
            GUILayout.Space(4);
        }

        private static void DrawStringList(string label, List<string> list)
        {
            if (list == null) return;
            EditorGUILayout.BeginHorizontal();
            EditorGUILayout.LabelField(label, EditorStyles.miniBoldLabel);
            if (GUILayout.Button("+", EditorStyles.miniButton, GUILayout.Width(28)))
            {
                list.Add("");
                GUI.changed = true;
            }
            EditorGUILayout.EndHorizontal();
            for (int i = 0; i < list.Count; i++)
            {
                EditorGUILayout.BeginHorizontal();
                list[i] = EditorGUILayout.TextField(list[i] ?? "");
                if (GUILayout.Button("−", EditorStyles.miniButton, GUILayout.Width(28)))
                {
                    list.RemoveAt(i--);
                    GUI.changed = true;
                }
                EditorGUILayout.EndHorizontal();
            }
        }

        private int HierarchyDepth(PlanHierarchyNode node)
        {
            int depth = 0;
            var parent = node?.parent;
            while (!string.IsNullOrEmpty(parent) && depth < 8)
            {
                depth++;
                PlanHierarchyNode found = null;
                foreach (var candidate in _draft.hierarchyNodes)
                {
                    if (candidate != null && string.Equals(candidate.name, parent, StringComparison.OrdinalIgnoreCase))
                    {
                        found = candidate;
                        break;
                    }
                }
                parent = found?.parent;
            }
            return depth;
        }

        private void OnProjectChange()
        {
            _spriteCache.Clear();
            Repaint();
        }

        private Sprite LoadSprite(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return null;
            if (_spriteCache.TryGetValue(path, out var cached)) return cached;
            var sprite = AssetDatabase.LoadAssetAtPath<Sprite>(path);
            _spriteCache[path] = sprite;
            return sprite;
        }
    }
}
