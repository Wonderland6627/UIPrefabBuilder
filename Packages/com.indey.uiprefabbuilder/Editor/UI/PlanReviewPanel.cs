using System;
using System.Collections.Generic;
using Indey.UIPrefabBuilder.Core;
using UnityEditor;
using UnityEngine;

namespace Indey.UIPrefabBuilder.UI
{
    public sealed class PlanReviewPanel
    {
        private Vector2 _scroll;
        private UIExecutionPlan _draft;
        private string _boundJson;
        private readonly Dictionary<string, bool> _fold = new Dictionary<string, bool>();
        private readonly Dictionary<string, Sprite> _spriteCache = new Dictionary<string, Sprite>();

        public UIExecutionPlan Draft => _draft;

        public void Bind(UIExecutionPlan plan)
        {
            if (plan == null)
            {
                _draft = null;
                _boundJson = null;
                return;
            }
            var json = plan.ToJson();
            if (_draft != null && string.Equals(_boundJson, json, StringComparison.Ordinal))
                return;
            _boundJson = json;
            _draft = UIExecutionPlan.FromJson(json) ?? plan;
            _spriteCache.Clear();
        }

        public void Draw(Action onBuild, Action onCancel)
        {
            if (_draft == null) return;

            EditorGUILayout.BeginVertical(EditorStyles.helpBox);
            EditorGUILayout.LabelField("Plan Review", EditorStyles.boldLabel);
            _scroll = EditorGUILayout.BeginScrollView(_scroll, GUILayout.MinHeight(220), GUILayout.MaxHeight(420));

            DrawSection("summary", "Requirement", () =>
            {
                _draft.summary = EditorGUILayout.TextArea(_draft.summary ?? "", GUILayout.MinHeight(48));
            });

            DrawSection("files", "Files & Prefabs", () =>
            {
                _draft.targetPrefabPath = EditorGUILayout.TextField("Target Prefab", _draft.targetPrefabPath ?? "");
                EditorGUILayout.LabelField("Workflow", string.IsNullOrEmpty(_draft.workflowAction) ? "(from Mode)" : _draft.workflowAction);
                DrawStringList("Reused Sub Prefabs", _draft.reusedSubPrefabs);
                DrawStringList("Reference Prefabs", _draft.referencePrefabs);
            });

            DrawSection("tree", "UI Hierarchy", DrawHierarchy);
            DrawSection("sprites", "Sprite Bindings", DrawSprites);
            DrawSection("risks", "Changes, Risks & Questions", () =>
            {
                DrawStringList("Planned Changes", _draft.plannedChanges);
                DrawStringList("Risks", _draft.risks);
                DrawStringList("Open Questions", _draft.openQuestions);
            });

            EditorGUILayout.EndScrollView();

            EditorGUILayout.BeginHorizontal();
            if (GUILayout.Button("Build", GUILayout.Height(24)))
                onBuild?.Invoke();
            if (GUILayout.Button("Cancel", GUILayout.Width(70), GUILayout.Height(24)))
                onCancel?.Invoke();
            GUILayout.FlexibleSpace();
            EditorGUILayout.LabelField("Send a chat message to revise this plan.", EditorStyles.miniLabel);
            EditorGUILayout.EndHorizontal();
            EditorGUILayout.EndVertical();
        }

        private void DrawHierarchy()
        {
            if (_draft.hierarchyNodes == null) _draft.hierarchyNodes = new List<PlanHierarchyNode>();
            for (int i = 0; i < _draft.hierarchyNodes.Count; i++)
            {
                var node = _draft.hierarchyNodes[i];
                if (node == null) continue;
                int indent = HierarchyDepth(node);
                EditorGUILayout.BeginHorizontal();
                GUILayout.Space(indent * 16);
                node.name = EditorGUILayout.TextField(node.name ?? "", GUILayout.Width(140));
                GUILayout.Label(node.controlType ?? "Image", EditorStyles.miniButton, GUILayout.Width(80));
                node.text = EditorGUILayout.TextField(node.text ?? "");
                GUILayout.Label($"{node.width:0}x{node.height:0}", EditorStyles.miniLabel, GUILayout.Width(70));
                EditorGUILayout.EndHorizontal();
            }
        }

        private void DrawSprites()
        {
            if (_draft.spriteBindings == null) _draft.spriteBindings = new List<PlanSpriteBinding>();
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
                EditorGUILayout.LabelField((bind.slot ?? bind.nodeName ?? "slot") + (bind.missing ? "  [missing]" : ""), EditorStyles.miniBoldLabel);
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
                }
                EditorGUILayout.EndHorizontal();
            }
        }

        private void DrawSection(string key, string title, Action body)
        {
            if (!_fold.ContainsKey(key)) _fold[key] = true;
            _fold[key] = EditorGUILayout.Foldout(_fold[key], title, true);
            if (!_fold[key]) return;
            EditorGUI.indentLevel++;
            body();
            EditorGUI.indentLevel--;
            GUILayout.Space(4);
        }

        private static void DrawStringList(string label, List<string> list)
        {
            if (list == null) return;
            EditorGUILayout.LabelField(label, EditorStyles.miniBoldLabel);
            for (int i = 0; i < list.Count; i++)
                list[i] = EditorGUILayout.TextField(list[i] ?? "");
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
