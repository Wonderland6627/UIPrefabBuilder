using System;
using System.Collections.Generic;
using Indey.UIPrefabBuilder.Core;
using UnityEditor;
using UnityEngine;

namespace Indey.UIPrefabBuilder.UI
{
    public sealed class PlanReviewPanel : EditorWindow
    {
        private Vector2 _scroll;
        private UIExecutionPlan _draft;
        private string _boundJson;
        private PlanCard _card;
        private Func<bool> _canEdit;
        private Action<UIExecutionPlan> _onSaved;
        private int _tab;
        private string _error;
        private GUIStyle _prose, _editor;
        private List<MarkdownBlock> _preview;
        private readonly Dictionary<string, bool> _fold = new Dictionary<string, bool>();
        private readonly Dictionary<string, Sprite> _spriteCache = new Dictionary<string, Sprite>();

        public static PlanReviewPanel Open(PlanCard card, Func<bool> canEdit, Action<UIExecutionPlan> onSaved)
        {
            var plan = card.Read();
            var window = CreateInstance<PlanReviewPanel>();
            window._card = card;
            window._draft = plan;
            window._boundJson = plan.ToJson();
            window._canEdit = canEdit;
            window._onSaved = onSaved;
            window.titleContent = new GUIContent("UI Plan");
            window.minSize = new Vector2(500, 360);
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
                _preview = null;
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
                _preview = null;
            }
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
            if (_prose == null)
            {
                _prose = new GUIStyle(EditorStyles.wordWrappedLabel) { richText = true, fontSize = 13 };
                _editor = new GUIStyle(EditorStyles.textArea) { wordWrap = true, fontSize = 13 };
            }
            EditorGUILayout.BeginHorizontal(EditorStyles.toolbar);
            GUILayout.Label(editable ? "Draft" : "Read only", EditorStyles.boldLabel);
            GUILayout.FlexibleSpace();
            if (GUILayout.Button("Show file", EditorStyles.toolbarButton)) EditorUtility.RevealInFinder(_card.FilePath);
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
            EditorGUILayout.BeginVertical(GUILayout.Width(Mathf.Max(450, position.width - 28)));
            GUILayout.Space(8);
            EditorGUI.BeginChangeCheck();
            if (_tab == 0)
            {
                if (_preview == null) _preview = MarkdownView.Parse(_draft.summary, MarkdownView.Theme.ForEditorSkin(EditorGUIUtility.isProSkin));
                foreach (var block in _preview)
                    GUILayout.Label(block.Text, block.Kind == MarkdownBlockKind.Text ? _prose : EditorStyles.wordWrappedLabel);
                GUILayout.Space(12);
                GUILayout.Label($"{_draft.hierarchyNodes.Count} nodes   ·   {_draft.spriteBindings.Count} sprites   ·   {_draft.spriteBindings.FindAll(s => s?.missing == true).Count} fallbacks", EditorStyles.miniBoldLabel);
                if (!string.IsNullOrEmpty(_draft.targetPrefabPath))
                    GUILayout.Label(_draft.targetPrefabPath, EditorStyles.wordWrappedMiniLabel);
            }
            else if (_tab == 2 && editable)
            {
                var height = _editor.CalcHeight(new GUIContent(_draft.summary), position.width - 36);
                _draft.summary = EditorGUILayout.TextArea(_draft.summary, _editor, GUILayout.MinHeight(Mathf.Max(position.height - 100, height + 24)));
            }
            else
            {
                DrawDetails(editable);
            }
            if (EditorGUI.EndChangeCheck() && editable)
            {
                _preview = null;
                hasUnsavedChanges = _draft.ToJson() != _boundJson;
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
            DrawSection("sprites", $"Sprite Bindings ({_draft.spriteBindings.Count})", editable, DrawSprites);
        }

        private void DrawHierarchy(bool editable)
        {
            for (int i = 0; i < _draft.hierarchyNodes.Count; i++)
            {
                var node = _draft.hierarchyNodes[i];
                if (node == null) continue;
                var label = new string(' ', HierarchyDepth(node) * 3) + $"{node.name}   ·   {node.controlType}   {node.width:0}×{node.height:0}   {node.text}";
                DrawSection("node" + i, label, editable, () =>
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
                    node.color = EditorGUILayout.TextField("Color", node.color ?? "");
                    node.spriteSlot = EditorGUILayout.TextField("Sprite slot", node.spriteSlot ?? "");
                    node.notes = EditorGUILayout.TextField("Notes", node.notes ?? "");
                }, false);
            }
        }

        private void DrawSprites()
        {
            for (int i = 0; i < _draft.spriteBindings.Count; i++)
            {
                var bind = _draft.spriteBindings[i];
                if (bind == null) continue;
                EditorGUILayout.BeginHorizontal(EditorStyles.helpBox);
                var sprite = LoadSprite(bind.assetPath);
                var preview = GUILayoutUtility.GetRect(40, 40, GUILayout.Width(40), GUILayout.Height(40));
                if (sprite != null && sprite.texture != null)
                    GUI.DrawTexture(preview, sprite.texture, ScaleMode.ScaleToFit);
                else
                    EditorGUI.DrawRect(preview, bind.missing ? new Color(0.5f, 0.2f, 0.2f) : new Color(0.25f, 0.25f, 0.25f));

                EditorGUILayout.BeginVertical();
                var slot = string.IsNullOrEmpty(bind.slot) ? bind.nodeName : bind.slot;
                EditorGUILayout.LabelField(slot + (bind.missing ? "  [missing]" : ""), EditorStyles.miniBoldLabel);
                if (!string.IsNullOrEmpty(bind.assetPath))
                    GUILayout.Label(bind.assetPath, EditorStyles.wordWrappedMiniLabel);
                var picked = (Sprite)EditorGUILayout.ObjectField(sprite, typeof(Sprite), false);
                if (picked != sprite)
                {
                    bind.assetPath = picked != null ? AssetDatabase.GetAssetPath(picked) : "";
                    bind.missing = picked == null;
                    bind.source = "User";
                    _spriteCache.Clear();
                }
                bind.imageType = EditorGUILayout.TextField("Image.Type", bind.imageType ?? "Simple");
                EditorGUILayout.EndVertical();

                if (GUILayout.Button("Fallback", GUILayout.Width(64), GUILayout.Height(40)))
                {
                    bind.assetPath = "";
                    bind.missing = true;
                    bind.source = "Fallback";
                    GUI.changed = true;
                }
                EditorGUILayout.EndHorizontal();
            }
        }

        private void DrawSection(string key, string title, bool editable, Action body, bool expanded = true)
        {
            if (!_fold.ContainsKey(key)) _fold[key] = expanded;
            _fold[key] = EditorGUILayout.Foldout(_fold[key], title, true);
            if (!_fold[key]) return;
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

        private Sprite LoadSprite(string path)
        {
            if (string.IsNullOrEmpty(path)) return null;
            if (_spriteCache.TryGetValue(path, out var cached) && cached != null) return cached;
            var sprite = AssetDatabase.LoadAssetAtPath<Sprite>(path);
            _spriteCache[path] = sprite;
            return sprite;
        }
    }
}
