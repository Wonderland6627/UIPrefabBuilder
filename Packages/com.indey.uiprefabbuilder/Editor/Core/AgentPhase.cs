using System;
using System.Collections.Generic;

namespace Indey.UIPrefabBuilder.Core
{
    /// <summary>
    /// Pipeline phases. Planning stays read-only until an execution plan is locked.
    /// </summary>
    public enum AgentPhase
    {
        Idle,
        PlanStructure,
        ResolveAssets,
        PlanApproval,
        Build,
        VerifyAndFix,
        Finalize
    }

    public static class AgentPhaseTools
    {
        private static readonly HashSet<string> PlanStructure = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "map_design_rect", "map_design_rect_batch", "crop_design_image",
            "get_project_config", "inspect_prefab_summary", "get_scene_overview",
            "get_index_status", "inspect_hierarchy", "inspect_hierarchy_batch",
            "find_prefab_instances"
        };

        private static readonly HashSet<string> ResolveAssets = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "match_sprite_by_region", "match_sprite_by_region_batch",
            "search_sprites_by_text", "search_sprites_by_text_batch",
            "search_assets_glob_batch", "preview_sprites_sheet",
            "get_project_config", "get_index_status", "crop_design_image",
            "submit_ui_plan", "map_design_rect_batch", "inspect_prefab_summary"
        };

        private static readonly HashSet<string> Build = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "create_batch", "create_canvas", "create_panel", "create_button", "create_text",
            "create_image", "create_inputfield", "create_slider", "create_toggle",
            "create_scrollview", "create_dropdown", "create_tab_bar",
            "set_rect_transform", "set_rect_transform_batch",
            "set_image", "set_image_batch", "set_text_properties", "set_text_properties_batch",
            "set_text", "add_canvas_group", "add_vertical_layout", "add_horizontal_layout",
            "add_grid_layout", "add_layout_element", "add_layout_element_batch",
            "add_mask", "add_outline", "add_outline_batch",
            "configure_selectable", "configure_selectable_states", "configure_selectable_states_batch",
            "wire_toggle_graphics", "add_component", "set_component_property", "set_component_property_batch",
            "set_sibling_index", "destroy_object", "destroy_object_batch", "set_parent", "rename_object",
            "instantiate_prefab", "get_ui_state_digest", "get_scene_overview", "get_project_config",
            "update_progress", "request_prefab_edit", "save_as_prefab", "apply_prefab",
            "set_anchor", "set_size", "set_position", "set_image_sprite", "set_image_color",
            "take_screenshot"
        };

        private static readonly HashSet<string> Verify = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "take_screenshot", "analyze_screenshot", "report_visual_verdict",
            "set_image", "set_image_batch", "set_text_properties", "set_text_properties_batch",
            "set_rect_transform", "set_rect_transform_batch", "set_sibling_index",
            "configure_selectable_states", "configure_selectable_states_batch",
            "add_outline", "add_outline_batch", "get_ui_state_digest",
            "preview_sprites_sheet", "save_as_prefab", "apply_prefab", "request_prefab_edit",
            "destroy_object", "set_parent", "rename_object", "create_batch"
        };

        private static readonly HashSet<string> Finalize = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "save_as_prefab", "apply_prefab", "get_ui_state_digest", "take_screenshot"
        };

        public static readonly HashSet<string> ResolveAssetsSubmitOnly = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "submit_ui_plan", "get_project_config", "map_design_rect_batch"
        };

        public static bool IsAllowed(AgentPhase phase, string toolName)
        {
            if (string.IsNullOrEmpty(toolName)) return false;
            if (phase == AgentPhase.Idle || phase == AgentPhase.PlanApproval) return false;
            switch (phase)
            {
                case AgentPhase.PlanStructure: return PlanStructure.Contains(toolName);
                case AgentPhase.ResolveAssets: return ResolveAssets.Contains(toolName);
                case AgentPhase.Build: return Build.Contains(toolName);
                case AgentPhase.VerifyAndFix: return Verify.Contains(toolName);
                case AgentPhase.Finalize: return Finalize.Contains(toolName);
                default: return true;
            }
        }

        public static IEnumerable<string> Allowed(AgentPhase phase)
        {
            switch (phase)
            {
                case AgentPhase.PlanStructure: return PlanStructure;
                case AgentPhase.ResolveAssets: return ResolveAssets;
                case AgentPhase.Build: return Build;
                case AgentPhase.VerifyAndFix: return Verify;
                case AgentPhase.Finalize: return Finalize;
                default: return Array.Empty<string>();
            }
        }
    }
}
