using System;
using System.Collections.Generic;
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
        private GUIStyle _prose, _editor;
        private List<MarkdownBlock> _markdown;
        private readonly PlanEditHistory _history = new PlanEditHistory();
        private double _lastTypingTime;
        private readonly HashSet<PlanHierarchyNode> _hiddenNodes = new HashSet<PlanHierarchyNode>();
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
            _history.Reset(_draft, _hiddenNodes);
            _tab = 0;
            _scroll = Vector2.zero;
            Repaint();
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
                PlanPreview.Draw(_draft, LoadSprite, _hiddenNodes);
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
                if (GUILayout.Button(new GUIContent("Undo", "Ctrl/Cmd+Z"), EditorStyles.toolbarButton)) MoveHistory(false);
            using (new EditorGUI.DisabledScope(!_history.CanRedo))
                if (GUILayout.Button(new GUIContent("Redo", "Ctrl+Y or Ctrl/Cmd+Shift+Z"), EditorStyles.toolbarButton)) MoveHistory(true);
            GUILayout.FlexibleSpace();
            if (GUILayout.Button(new GUIContent("Open", "Show plan file in folder"), EditorStyles.toolbarButton)) EditorUtility.RevealInFinder(_card.FilePath);
            if (GUILayout.Button("Copy Markdown", EditorStyles.toolbarButton)) EditorGUIUtility.systemCopyBuffer = _draft.summary;
            if (editable)
            {
                using (new EditorGUI.DisabledScope(!hasUnsavedChanges))
                    if (GUILayout.Button("Save", EditorStyles.toolbarButton)) TrySave();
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
            DrawSection("sprites", $"Sprite Bindings ({_draft.spriteBindings.Count - _missing.Count})", editable, () => DrawSprites(false));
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

            for (int i = 0; i < _draft.hierarchyNodes.Count; i++)
            {
                var node = _draft.hierarchyNodes[i];
                if (node == null) continue;
                var key = "node" + i;
                _fold.TryGetValue(key, out var expanded);
                var row = EditorGUILayout.BeginHorizontal();
                bool isImage = node.controlType?.IndexOf("Image", StringComparison.OrdinalIgnoreCase) >= 0;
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
                var label = $"{node.name}   ·   {node.controlType}   {node.width:0}×{node.height:0}   {node.text}";
                _fold[key] = EditorGUILayout.Foldout(expanded, label, true);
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
                    node.text = EditorGUILayout.TextField("Text", node.text ?? "");
                    node.fontSize = EditorGUILayout.IntField("Font size", node.fontSize);
                    EditorGUILayout.BeginHorizontal();
                    node.color = EditorGUILayout.TextField("Color", node.color ?? "");
                    var tint = PlanPreview.TryColor(node.color, out var parsed) ? parsed : Color.white;
                    EditorGUI.BeginChangeCheck();
                    var picked = EditorGUILayout.ColorField(GUIContent.none, tint, true, true, false, GUILayout.Width(112));
                    if (EditorGUI.EndChangeCheck() && editable)
                        node.color = "#" + ColorUtility.ToHtmlStringRGBA(picked);
                    EditorGUILayout.EndHorizontal();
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
            DrawSection("missing", $"Missing sprites ({_missing.Count})", editable, () =>
            {
                EditorGUILayout.HelpBox(editable
                    ? "Assign a Sprite below. Unassigned slots build as default Images (Source Image: None)."
                    : "Unassigned slots use default Images (Source Image: None).", MessageType.Info);
                DrawSprites(true);
            });
        }

        private void DrawSprites(bool missing)
        {
            for (int i = 0; i < _draft.spriteBindings.Count; i++)
            {
                var bind = _draft.spriteBindings[i];
                if (bind == null || _missing.Contains(bind) != missing) continue;
                EditorGUILayout.BeginHorizontal(EditorStyles.helpBox);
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
                var node = _draft.hierarchyNodes.Find(n => n != null && n.name == bind.nodeName)
                    ?? _draft.hierarchyNodes.Find(n => n != null && !string.IsNullOrEmpty(bind.slot) && n.spriteSlot == bind.slot);
                var name = node?.name ?? bind.nodeName;
                var title = string.IsNullOrEmpty(bind.slot) ? name : string.IsNullOrEmpty(name) ? bind.slot : bind.slot + "   ·   " + name;
                EditorGUILayout.LabelField(title, EditorStyles.miniBoldLabel);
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
                var picked = (Sprite)EditorGUILayout.ObjectField(sprite, typeof(Sprite), false);
                if (picked != sprite) AssignSprite(bind, picked);
                if (!Enum.TryParse<Image.Type>(bind.imageType, true, out var type) || !Enum.IsDefined(typeof(Image.Type), type))
                    type = Image.Type.Simple;
                var selected = (Image.Type)EditorGUILayout.EnumPopup("Image.Type", type);
                if (selected != type) bind.imageType = selected.ToString();
                EditorGUILayout.EndVertical();
                EditorGUILayout.EndHorizontal();
            }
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
