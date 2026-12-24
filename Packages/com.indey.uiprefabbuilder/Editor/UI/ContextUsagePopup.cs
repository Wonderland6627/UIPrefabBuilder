using System;
using Indey.UIPrefabBuilder.Core;
using UnityEditor;
using UnityEngine;

namespace Indey.UIPrefabBuilder.UI
{
    public class ContextUsagePopup : PopupWindowContent
    {
        private readonly Func<ContextUsageSnapshot> _getSnapshot;
        private const float WindowWidth = 328f;
        private const float RowHeight = 20f;
        private const float BarHeight = 8f;

        private static readonly Color SystemPromptColor = new Color(0.62f, 0.62f, 0.62f);
        private static readonly Color ToolDefinitionsColor = new Color(0.62f, 0.42f, 0.86f);
        private static readonly Color ProjectRulesColor = new Color(0.45f, 0.78f, 0.48f);
        private static readonly Color ConversationColor = new Color(0.95f, 0.55f, 0.22f);
        private static readonly Color ToolResultsColor = new Color(0.35f, 0.62f, 0.95f);
        private static readonly Color ImagesColor = new Color(0.86f, 0.42f, 0.72f);
        private static readonly Color BarTrack = new Color(0.22f, 0.22f, 0.22f, 1f);

        public ContextUsagePopup(Func<ContextUsageSnapshot> getSnapshot)
        {
            _getSnapshot = getSnapshot;
        }

        public override Vector2 GetWindowSize()
        {
            var snapshot = Current();
            int rows = snapshot?.Categories != null ? snapshot.Categories.Count : 6;
            float taskRow = snapshot != null && snapshot.TaskTotalTokens > 0 ? 26f : 0f;
            float height = 16f + 22f + 10f + BarHeight + 12f + rows * RowHeight + taskRow + 36f;
            return new Vector2(WindowWidth, height);
        }

        public override void OnGUI(Rect rect)
        {
            var snapshot = Current() ?? new ContextUsageSnapshot();
            GUILayout.BeginArea(new Rect(10f, 8f, rect.width - 20f, rect.height - 12f));

            EditorGUILayout.BeginHorizontal();
            GUILayout.Label("Context Usage", EditorStyles.boldLabel);
            GUILayout.FlexibleSpace();
            if (GUILayout.Button("x", EditorStyles.label, GUILayout.Width(16f)))
                editorWindow.Close();
            EditorGUILayout.EndHorizontal();

            EditorGUILayout.BeginHorizontal();
            GUILayout.Label(snapshot.FillPercent + "% Full", EditorStyles.label);
            GUILayout.FlexibleSpace();
            GUILayout.Label(snapshot.FormatUsedOverLimit(), EditorStyles.miniLabel);
            EditorGUILayout.EndHorizontal();

            GUILayout.Space(6f);
            var barRect = GUILayoutUtility.GetRect(1f, BarHeight, GUILayout.ExpandWidth(true));
            DrawBar(barRect, snapshot);
            GUILayout.Space(8f);

            if (snapshot.Categories != null)
            {
                foreach (var category in snapshot.Categories)
                    DrawCategoryRow(category);
            }

            if (snapshot.TaskTotalTokens > 0)
            {
                GUILayout.Space(4f);
                var sep = GUILayoutUtility.GetRect(1f, 1f, GUILayout.ExpandWidth(true));
                EditorGUI.DrawRect(sep, BarTrack);
                GUILayout.Space(4f);
                EditorGUILayout.BeginHorizontal();
                GUILayout.Label("Task total", EditorStyles.boldLabel);
                GUILayout.FlexibleSpace();
                var summary = $"{ContextUsageSnapshot.FormatTokens(snapshot.TaskTotalTokens)} (in {ContextUsageSnapshot.FormatTokens(snapshot.TaskPromptTokens)} / out {ContextUsageSnapshot.FormatTokens(snapshot.TaskCompletionTokens)})";
                GUILayout.Label(summary, EditorStyles.miniLabel);
                EditorGUILayout.EndHorizontal();
            }

            GUILayout.Space(4f);
            GUILayout.Label(BuildFootnote(snapshot), EditorStyles.wordWrappedMiniLabel);
            GUILayout.EndArea();
        }

        private ContextUsageSnapshot Current()
        {
            return _getSnapshot != null ? _getSnapshot() : null;
        }

        private static void DrawBar(Rect rect, ContextUsageSnapshot snapshot)
        {
            EditorGUI.DrawRect(rect, BarTrack);
            if (snapshot == null || snapshot.LimitTokens <= 0 || snapshot.Categories == null) return;

            float x = rect.x;
            float usable = rect.width;
            foreach (var category in snapshot.Categories)
            {
                if (category == null || category.Tokens <= 0) continue;
                float width = usable * category.Tokens / snapshot.LimitTokens;
                if (width < 1f) width = 1f;
                if (x + width > rect.xMax) width = rect.xMax - x;
                if (width <= 0f) break;
                EditorGUI.DrawRect(new Rect(x, rect.y, width, rect.height), ColorFor(category.Kind));
                x += width;
            }
        }

        private static void DrawCategoryRow(ContextUsageCategory category)
        {
            if (category == null) return;
            EditorGUILayout.BeginHorizontal();
            var swatch = GUILayoutUtility.GetRect(10f, 10f, GUILayout.Width(10f), GUILayout.Height(10f));
            swatch.y += 4f;
            EditorGUI.DrawRect(swatch, ColorFor(category.Kind));
            GUILayout.Space(6f);
            GUILayout.Label(category.Name, EditorStyles.label);
            GUILayout.FlexibleSpace();
            GUILayout.Label(ContextUsageSnapshot.FormatTokens(category.Tokens), EditorStyles.label);
            EditorGUILayout.EndHorizontal();
        }

        private static string BuildFootnote(ContextUsageSnapshot snapshot)
        {
            if (snapshot == null) return "";
            if (snapshot.FromApi)
            {
                return snapshot.CategoriesScaled
                    ? "Total from API prompt_tokens. Categories are local estimates scaled to that total."
                    : "Total from API prompt_tokens.";
            }

            return snapshot.CategoriesScaled
                ? "Total is estimated (~). Categories are local estimates scaled to that total."
                : "Total is estimated (~) because no API prompt_tokens are available yet.";
        }

        public static Color ColorFor(ContextUsageKind kind)
        {
            switch (kind)
            {
                case ContextUsageKind.SystemPrompt: return SystemPromptColor;
                case ContextUsageKind.ToolDefinitions: return ToolDefinitionsColor;
                case ContextUsageKind.ProjectRules: return ProjectRulesColor;
                case ContextUsageKind.Conversation: return ConversationColor;
                case ContextUsageKind.ToolResults: return ToolResultsColor;
                case ContextUsageKind.Images: return ImagesColor;
                default: return Color.gray;
            }
        }
    }
}
