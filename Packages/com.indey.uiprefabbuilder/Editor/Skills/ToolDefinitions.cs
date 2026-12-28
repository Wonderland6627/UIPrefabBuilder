using System.Collections.Generic;
using Newtonsoft.Json.Linq;

namespace Indey.UIPrefabBuilder.Skills
{
    public static class ToolDefinitions
    {
        public static JArray BuildAll()
        {
            var tools = new JArray();
            foreach (var def in All)
                tools.Add(def);
            return tools;
        }

        public static readonly List<JObject> All = new List<JObject>
        {
            // ── Asset Discovery ──
            Def("search_assets",
                "Search project assets via AssetDatabase. Returns a list of matching asset paths.",
                Props(
                    P("filter", "string", "AssetDatabase search filter, e.g. 't:Sprite', 't:Sprite dialog', 't:Prefab'", true),
                    P("limit", "integer", "Maximum number of results to return", false, 50)
                )),

            Def("search_assets_glob",
                "Search project assets by filename glob pattern. More flexible than search_assets for finding files by name. Supports * (any chars) and ? (single char) wildcards. pattern='*' lists one directory as sprite file names (up to 200 per page) plus offset/nextOffset — page with offset, do not change the pattern.",
                Props(
                    P("pattern", "string", "Glob pattern for filename, e.g. '*popup*', 'btn_*_lg*', '*dialog*.png', or '*' to list a directory", true),
                    P("directory", "string", "Directory to search in, e.g. 'Assets/Sprites'. Default: Assets", false, "Assets"),
                    P("extensions", "string", "Comma-separated file extensions, e.g. '.png,.jpg'. Default: all, or .png when pattern is '*'", false),
                    P("limit", "integer", "Maximum results for a non-'*' pattern", false, 50),
                    P("offset", "integer", "Skip this many matches. For pattern='*' use nextOffset from the previous page. Do not change the pattern between pages.", false, 0)
                )),

            Def("search_assets_glob_batch",
                "Search multiple glob patterns at once. Returns results grouped by pattern. More efficient than multiple search_assets_glob calls.",
                Props(
                    PArray("patterns", "Array of glob patterns, e.g. ['*popup*', '*chest*', '*arrow*']", true,
                        new JObject { ["type"] = "string" }),
                    P("directory", "string", "Directory to search in, e.g. 'Assets/Sprites'. Default: Assets", false, "Assets"),
                    P("extensions", "string", "Comma-separated file extensions, e.g. '.png,.jpg'. Default: all", false),
                    P("limit", "integer", "Maximum results per pattern", false, 20)
                )),

            Def("get_asset_info",
                "Get information about a specific asset at the given path.",
                Props(P("path", "string", "Asset path, e.g. 'Assets/Sprites/UI/btn_green.png'", true))),

            // ── UI Creation (single) ──
            Def("create_canvas",
                "Create a new Canvas with CanvasScaler and GraphicRaycaster.",
                Props(
                    P("name", "string", "Name of the Canvas GameObject", false, "Canvas"),
                    P("renderMode", "string", "Render mode: ScreenSpaceOverlay, ScreenSpaceCamera, or WorldSpace", false, "ScreenSpaceOverlay")
                )),

            Def("create_panel",
                "Create a Panel (Image) that stretches to fill its parent.",
                Props(
                    P("name", "string", "Name of the Panel", true),
                    P("parent", "string", "Name of the parent GameObject to attach to", true),
                    P("r", "number", "Red (0-1)", false, 1),
                    P("g", "number", "Green (0-1)", false, 1),
                    P("b", "number", "Blue (0-1)", false, 1),
                    P("a", "number", "Alpha (0-1)", false, 1)
                )),

            Def("create_button",
                "Create a Button with its background sprite, an optional icon child and a Text label. Icon and label get separate, non-overlapping areas — never drop a loose icon Image on top of a label that fills the button, the glyphs will collide. Pass text=\"\" for an icon-only button (no label child is created, so nothing later demands text on artwork that already shows the glyph).",
                Props(
                    P("name", "string", "Name of the Button", true),
                    P("parent", "string", "Name of the parent GameObject", true),
                    P("text", "string", "Button label text. Empty string = icon-only button with no label child.", false, "Button"),
                    P("width", "number", "Width in pixels", false, 160),
                    P("height", "number", "Height in pixels", false, 40),
                    P("fontSize", "integer", "Label font size", false, 18),
                    P("backgroundSpritePath", "string", "Asset path of the button background sprite (applied as Sliced)", false),
                    P("iconSpritePath", "string", "Asset path of an icon drawn inside the button (e.g. the coin next to a price)", false),
                    P("iconWidth", "number", "Icon width (defaults to half the button height)", false),
                    P("iconHeight", "number", "Icon height (defaults to half the button height)", false),
                    P("iconPosition", "string", "Where the icon sits and which side the label is inset from: Left, Right, Top, Bottom, Center", false, "Left")
                )),

            Def("create_text",
                "Create a Text element (auto-detects TextMeshPro if available).",
                Props(
                    P("name", "string", "Name of the Text element", true),
                    P("parent", "string", "Name of the parent GameObject", true),
                    P("content", "string", "Text content to display", true),
                    P("fontSize", "integer", "Font size", false, 18),
                    P("r", "number", "Text color Red (0-1)", false, 1),
                    P("g", "number", "Text color Green (0-1)", false, 1),
                    P("b", "number", "Text color Blue (0-1)", false, 1),
                    P("a", "number", "Text color Alpha (0-1)", false, 1)
                )),

            Def("create_image",
                "Create an Image element with optional sprite from a project asset path.",
                Props(
                    P("name", "string", "Name of the Image element", true),
                    P("parent", "string", "Name of the parent GameObject", true),
                    P("spritePath", "string", "Asset path to a Sprite, e.g. 'Assets/Sprites/UI/dialog.png'. Leave empty for no sprite.", false, ""),
                    P("width", "number", "Width in pixels", false, 100),
                    P("height", "number", "Height in pixels", false, 100)
                )),

            Def("create_inputfield",
                "Create a complete, wired InputField (TMP_InputField when TextMeshPro is available): Background Image + Text Area (RectMask2D) + Placeholder + Text. Use this for any editable/name field in a mockup — a bare Image is not an input box.",
                Props(
                    P("name", "string", "Name of the InputField", true),
                    P("parent", "string", "Name of the parent GameObject", true),
                    P("placeholder", "string", "Placeholder (hint) text shown while empty", false, "Enter text..."),
                    P("text", "string", "Initial text content shown in the field", false, ""),
                    P("width", "number", "Width", false, 200),
                    P("height", "number", "Height", false, 30),
                    P("fontSize", "integer", "Font size for both the text and the placeholder", false, 24),
                    P("backgroundSpritePath", "string", "Asset path of the field's background/frame sprite (applied as Sliced)", false),
                    P("r", "number", "Text color Red (0-1)", false),
                    P("g", "number", "Text color Green (0-1)", false),
                    P("b", "number", "Text color Blue (0-1)", false),
                    P("a", "number", "Text color Alpha (0-1)", false)
                )),

            Def("create_slider",
                "Create a complete, wired Slider: Background (track) + Fill Area/Fill (Slider.fillRect) + Handle Slide Area/Handle (Slider.handleRect). Use this for every bar/quantity slider in a mockup and pass the three sprites here — a Slider without Fill and Handle renders as empty space, which is how a slider row goes missing while the hierarchy still shows the node.",
                Props(
                    P("name", "string", "Name of the Slider", true),
                    P("parent", "string", "Name of the parent GameObject", true),
                    P("min", "number", "Minimum value", false, 0),
                    P("max", "number", "Maximum value", false, 1),
                    P("value", "number", "Current value (decides where Fill ends and the Handle sits)", false, 0.5),
                    P("width", "number", "Width in pixels", false, 320),
                    P("height", "number", "Height in pixels", false, 40),
                    P("backgroundSpritePath", "string", "Sprite of the unfilled track (applied as Sliced)", false),
                    P("fillSpritePath", "string", "Sprite of the filled portion (applied as Sliced)", false),
                    P("handleSpritePath", "string", "Sprite of the draggable knob", false),
                    P("handleWidth", "number", "Knob width (defaults to the bar's cross-axis size)", false),
                    P("vertical", "boolean", "Bottom-to-top slider instead of left-to-right", false, false),
                    P("backgroundR", "number", "Track tint Red (0-1)", false),
                    P("backgroundG", "number", "Track tint Green (0-1)", false),
                    P("backgroundB", "number", "Track tint Blue (0-1)", false),
                    P("backgroundA", "number", "Track tint Alpha (0-1)", false),
                    P("fillR", "number", "Fill tint Red (0-1)", false),
                    P("fillG", "number", "Fill tint Green (0-1)", false),
                    P("fillB", "number", "Fill tint Blue (0-1)", false),
                    P("fillA", "number", "Fill tint Alpha (0-1)", false),
                    P("handleR", "number", "Knob tint Red (0-1)", false),
                    P("handleG", "number", "Knob tint Green (0-1)", false),
                    P("handleB", "number", "Knob tint Blue (0-1)", false),
                    P("handleA", "number", "Knob tint Alpha (0-1)", false)
                )),

            Def("create_toggle",
                "Create a fully wired Toggle: Background (targetGraphic) + Background/Checkmark (Toggle.graphic = the SELECTED-state highlight) + optional Label. Use this for any grid cell / option that can be selected in the mockup, so the highlight is a real state instead of a static overlay image.",
                Props(
                    P("name", "string", "Name of the Toggle", true),
                    P("parent", "string", "Name of the parent GameObject", true),
                    P("label", "string", "Optional label text. Leave empty for icon-only cells.", false),
                    P("isOn", "boolean", "Whether this option starts selected", false, true),
                    P("width", "number", "Width", false, 160),
                    P("height", "number", "Height", false, 160),
                    P("backgroundSpritePath", "string", "Asset path of the normal (unselected) background sprite", false),
                    P("checkmarkSpritePath", "string", "Asset path of the selected-state sprite (e.g. the yellow selection frame)", false),
                    P("fontSize", "integer", "Label font size", false, 20),
                    P("r", "number", "Label color Red (0-1)", false),
                    P("g", "number", "Label color Green (0-1)", false),
                    P("b", "number", "Label color Blue (0-1)", false),
                    P("a", "number", "Label color Alpha (0-1)", false)
                )),

            Def("create_tab_bar",
                "Create a real tab bar: one Toggle per tab inside a shared ToggleGroup, each with an unselected background Image (targetGraphic), a 'Selected' child Image (Toggle.graphic) and a 'Label'. ALWAYS use this for the tab strip of a mockup instead of hand-building plain buttons — plain buttons cannot express the selected/unselected difference the design shows.",
                Props(
                    P("name", "string", "Name of the tab bar root (tabs are named <name>_0, <name>_1, ...)", true),
                    P("parent", "string", "Name of the parent GameObject", true),
                    PArray("labels", "One label per tab, in left-to-right order, e.g. [\"Bookmark\", \"Alliance\"]", true,
                        new JObject { ["type"] = "string" }),
                    P("selectedIndex", "integer", "Index of the tab that starts selected", false, 0),
                    P("tabWidth", "number", "Width of each tab", false, 240),
                    P("tabHeight", "number", "Height of each tab", false, 80),
                    P("spacing", "number", "Gap between tabs in pixels", false, 0),
                    P("unselectedSpritePath", "string", "Sprite for the unselected tab background (applied as Sliced)", false),
                    P("selectedSpritePath", "string", "Sprite for the selected tab (applied as Sliced) — in most designs this is DIFFERENT artwork, not just a tint", false),
                    P("fontSize", "integer", "Label font size", false, 30),
                    P("selectedTextR", "number", "Selected label color Red (0-1)", false),
                    P("selectedTextG", "number", "Selected label color Green (0-1)", false),
                    P("selectedTextB", "number", "Selected label color Blue (0-1)", false),
                    P("selectedTextA", "number", "Selected label color Alpha (0-1)", false),
                    P("unselectedTextR", "number", "Unselected label color Red (0-1)", false),
                    P("unselectedTextG", "number", "Unselected label color Green (0-1)", false),
                    P("unselectedTextB", "number", "Unselected label color Blue (0-1)", false),
                    P("unselectedTextA", "number", "Unselected label color Alpha (0-1)", false)
                )),

            Def("create_scrollview",
                "Create a complete ScrollRect with Viewport (Mask) and Content (ContentSizeFitter) children.",
                Props(
                    P("name", "string", "Name of the ScrollView", true),
                    P("parent", "string", "Name of the parent GameObject", true),
                    P("width", "number", "Width", false, 300),
                    P("height", "number", "Height", false, 200)
                )),

            Def("create_dropdown",
                "Create a Dropdown element with predefined options.",
                Props(
                    P("name", "string", "Name of the Dropdown", true),
                    P("parent", "string", "Name of the parent GameObject", true),
                    P("options", "string", "Comma-separated list of option labels", false, "Option A,Option B,Option C"),
                    P("width", "number", "Width", false, 160),
                    P("height", "number", "Height", false, 30)
                )),

            // ── Batch Creation ──
            Def("create_batch",
                "Create multiple UI elements in a single call. PREFERRED over individual create calls when creating 2+ elements. The 'items' parameter is a JSON string array. Each item: {type, name, parent, text?, placeholder?, spritePath?, checkmarkSpritePath?, iconSpritePath?, iconWidth?, iconHeight?, iconPosition?, fillSpritePath?, handleSpritePath?, handleWidth?, min?, max?, value?, vertical?, width?, height?, fontSize?, alignment?, isOn?, r?, g?, b?, a?}. Supported types: canvas, panel, button, text, image, inputfield, slider, toggle, dropdown, scrollview. `spritePath` is the background for button/inputfield/toggle/slider, `alignment` (Left/Center/Right/Top/Bottom) applies to text, `isOn`/`checkmarkSpritePath` to toggles, `placeholder`/`r,g,b,a` (text colour) to inputfields, `iconSpritePath`/`iconPosition` to buttons, `fillSpritePath`/`handleSpritePath`/`value` to sliders. Pass the sprites HERE instead of creating bare elements and styling them afterwards. When a design mockup is attached this call is REJECTED until you have measured regions with map_design_rect_batch.",
                Props(P("items", "string", "JSON array string of UI element descriptors", true))),

            // ── RectTransform (combined) ──
            Def("set_rect_transform",
                "Set multiple RectTransform properties in one call. All fields optional — only provided fields are modified. PREFERRED over separate set_anchor/set_size/set_position calls. Supports both preset strings and raw anchor floats (raw values take priority over preset).",
                Props(
                    P("target", "string", "Name of the target GameObject", true),
                    P("anchor", "string", "Anchor preset: TopLeft, TopCenter, TopRight, MiddleLeft, MiddleCenter, MiddleRight, BottomLeft, BottomCenter, BottomRight, StretchAll, StretchTop, StretchBottom, StretchLeft, StretchRight", false),
                    P("anchorMinX", "number", "Raw anchor min X (0-1). Takes priority over anchor preset when any anchorMin/Max is set.", false),
                    P("anchorMinY", "number", "Raw anchor min Y (0-1)", false),
                    P("anchorMaxX", "number", "Raw anchor max X (0-1)", false),
                    P("anchorMaxY", "number", "Raw anchor max Y (0-1)", false),
                    P("width", "number", "Width (sizeDelta.x)", false),
                    P("height", "number", "Height (sizeDelta.y)", false),
                    P("x", "number", "Anchored position X", false),
                    P("y", "number", "Anchored position Y", false),
                    P("pivotX", "number", "Pivot X (0-1)", false),
                    P("pivotY", "number", "Pivot Y (0-1)", false)
                )),

            Def("set_rect_transform_batch",
                "Set RectTransform properties for multiple elements in one call. ALWAYS use this when positioning 2+ elements. The 'items' parameter is a JSON string array. Each item: {target, anchor?, anchorMinX?, anchorMinY?, anchorMaxX?, anchorMaxY?, width?, height?, x?, y?, pivotX?, pivotY?}.",
                Props(P("items", "string", "JSON array string of rect transform configs", true))),

            // ── Legacy single-property tools (kept for backward compatibility) ──
            Def("set_anchor",
                "Set anchor preset on a UI element. Presets: TopLeft, TopCenter, TopRight, MiddleLeft, MiddleCenter, MiddleRight, BottomLeft, BottomCenter, BottomRight, StretchAll, StretchTop, StretchBottom, StretchLeft, StretchRight.",
                Props(
                    P("target", "string", "Name of the target GameObject", true),
                    P("preset", "string", "Anchor preset name", true)
                )),

            Def("set_size",
                "Set the size (sizeDelta) of a UI element's RectTransform.",
                Props(
                    P("target", "string", "Name of the target GameObject", true),
                    P("width", "number", "Width in pixels", true),
                    P("height", "number", "Height in pixels", true)
                )),

            Def("set_position",
                "Set the anchored position of a UI element's RectTransform.",
                Props(
                    P("target", "string", "Name of the target GameObject", true),
                    P("x", "number", "X position", true),
                    P("y", "number", "Y position", true)
                )),

            // ── Image Properties (Batch) ──
            Def("set_image_batch",
                "Set Image component properties for multiple elements in one call. ALWAYS use this when styling 2+ Image elements. Each item: {target (required), spritePath, type, fillMethod, fillAmount, preserveAspect, r/g/b/a}. Omit spritePath to keep the current artwork; pass spritePath=\"\" to CLEAR it so the element becomes a flat colour (a tint alone does NOT remove a wrong sprite). If the target has no Image the item fails and names the child that does.",
                Props(P("items", "string", "JSON array string of image property configs", true))),

            // ── Image Properties ──
            Def("set_image",
                "Set Image component properties: sprite, type (Simple/Sliced/Tiled/Filled), fill, and preserveAspect. All fields optional except target.",
                Props(
                    P("target", "string", "Name of the target GameObject with Image component", true),
                    P("spritePath", "string", "Asset path to a sprite. Omit to keep the current artwork; pass an empty string to CLEAR the sprite so the element renders as a flat colour — tinting alone leaves a wrong sprite visible.", false),
                    P("type", "string", "Image type: Simple, Sliced, Tiled, Filled", false),
                    P("fillMethod", "string", "Fill method (for Filled type): Horizontal, Vertical, Radial90, Radial180, Radial360", false),
                    P("fillAmount", "number", "Fill amount 0-1 (for Filled type)", false),
                    P("preserveAspect", "boolean", "Preserve sprite aspect ratio", false),
                    P("r", "number", "Color Red (0-1)", false),
                    P("g", "number", "Color Green (0-1)", false),
                    P("b", "number", "Color Blue (0-1)", false),
                    P("a", "number", "Color Alpha (0-1)", false)
                )),

            Def("set_image_sprite",
                "Set or change the sprite of an Image component.",
                Props(
                    P("target", "string", "Name of the target GameObject with Image component", true),
                    P("spritePath", "string", "Asset path to sprite", true)
                )),

            Def("set_image_color",
                "Set the color of an Image component.",
                Props(
                    P("target", "string", "Name of the target GameObject with Image component", true),
                    P("r", "number", "Red (0-1)", true),
                    P("g", "number", "Green (0-1)", true),
                    P("b", "number", "Blue (0-1)", true),
                    P("a", "number", "Alpha (0-1)", false, 1)
                )),

            // ── Text Properties (Batch) ──
            Def("set_text_properties_batch",
                "Set text properties for multiple elements in one call. ALWAYS use this when styling 2+ Text/TMP elements. Each item accepts every field of set_text_properties: {target (required), text, stylePreset, fontRole, customFields, fontSize, alignment, fontStyle, r/g/b/a, overflow, fontAssetPath, outlineWidth, outlineR/G/B/A, characterSpacing, lineSpacing, enableAutoSizing, fontSizeMin, fontSizeMax, enableWordWrapping}. Items whose target has no Text/TMP component FAIL — read the per-item errors instead of assuming success.",
                Props(P("items", "string", "JSON array string of text property configs", true))),

            // ── Text Properties ──
            Def("set_text_properties",
                "Set text content and styling. Works with Legacy Text, TextMeshPro, and custom text subclasses. FAILS (success=false) when the target has no text component, and reports a `warning` if it had to fall back to the target's only text child — never assume a call succeeded without reading the result. Targeting an InputField (or its Text child) is supported: the content is written to the InputField component, because its own `text` overwrites the label.",
                Props(
                    P("target", "string", "Name of the target GameObject with Text or TMP component. For a Button/Tab, target its 'Text'/'Label' CHILD, not the root.", true),
                    P("text", "string", "Text content", false),
                    P("stylePreset", "string", "Name of a Style Preset defined in ProjectConfig Typography. Applies its default fontRole, standard text properties, and customFields; explicit arguments override preset defaults.", false),
                    P("fontRole", "string", "Role key defined in ProjectConfig Typography Font Mapping (resolved to fontAssetPath when fontAssetPath is omitted).", false),
                    P("customFields", "string", "Optional JSON object string of custom serialized field name/value pairs on a custom Text subclass (e.g. '{\"FieldA\":\"1\",\"FlagB\":\"true\"}'). Applied via SerializedObject + OnValidate.", false),
                    P("fontSize", "number", "Font size", false),
                    P("alignment", "string", "Text alignment: Left, Center, Right, Justified (TMP only)", false),
                    P("fontStyle", "string", "Font style: Normal, Bold, Italic, BoldAndItalic", false),
                    P("r", "number", "Text color Red (0-1)", false),
                    P("g", "number", "Text color Green (0-1)", false),
                    P("b", "number", "Text color Blue (0-1)", false),
                    P("a", "number", "Text color Alpha (0-1)", false),
                    P("overflow", "string", "Text overflow: Overflow, Ellipsis, Truncate", false),
                    P("fontAssetPath", "string", "Asset path of the font to use (TMP_FontAsset for TMP, Font for legacy Text). Use this to match the mockup's typeface instead of the default font.", false),
                    P("outlineWidth", "number", "TMP outline thickness 0-1 (a material outline; use this for the outlined title/label style common in game UI)", false),
                    P("outlineR", "number", "TMP outline color Red (0-1)", false),
                    P("outlineG", "number", "TMP outline color Green (0-1)", false),
                    P("outlineB", "number", "TMP outline color Blue (0-1)", false),
                    P("outlineA", "number", "TMP outline color Alpha (0-1)", false),
                    P("characterSpacing", "number", "TMP character spacing", false),
                    P("lineSpacing", "number", "Line spacing", false),
                    P("enableAutoSizing", "boolean", "TMP auto-size the font to fit the rect", false),
                    P("fontSizeMin", "number", "TMP minimum font size when auto-sizing", false),
                    P("fontSizeMax", "number", "TMP maximum font size when auto-sizing", false),
                    P("enableWordWrapping", "boolean", "Whether the text wraps. Set false for single-line labels that must not break.", false)
                )),

            Def("set_text",
                "Set the text content of a Text or TextMeshProUGUI component.",
                Props(
                    P("target", "string", "Name of the target GameObject with Text component", true),
                    P("text", "string", "New text content", true)
                )),

            // ── Layout ──
            Def("add_canvas_group",
                "Add or configure a CanvasGroup on a GameObject.",
                Props(
                    P("target", "string", "Name of the target GameObject", true),
                    P("alpha", "number", "Alpha (0-1)", false, 1),
                    P("interactable", "boolean", "Is interactable", false, true),
                    P("blocksRaycasts", "boolean", "Blocks raycasts", false, true)
                )),

            Def("add_vertical_layout",
                "Add a VerticalLayoutGroup to a GameObject for automatic child arrangement.",
                Props(
                    P("target", "string", "Name of the target GameObject", true),
                    P("spacing", "number", "Spacing between children in pixels", false, 8),
                    P("childAlignment", "string", "Alignment: UpperLeft, UpperCenter, UpperRight, MiddleLeft, MiddleCenter, MiddleRight, LowerLeft, LowerCenter, LowerRight", false, "UpperCenter"),
                    P("padLeft", "integer", "Left padding", false, 0),
                    P("padRight", "integer", "Right padding", false, 0),
                    P("padTop", "integer", "Top padding", false, 0),
                    P("padBottom", "integer", "Bottom padding", false, 0),
                    P("childControlWidth", "boolean", "Whether the layout group controls child widths", false, true),
                    P("childControlHeight", "boolean", "Whether the layout group controls child heights", false, true),
                    P("childForceExpandWidth", "boolean", "Whether children are forced to expand to fill available width. Default false — keep false for design-mockup fidelity.", false, false),
                    P("childForceExpandHeight", "boolean", "Whether children are forced to expand to fill available height. Default false — keep false for design-mockup fidelity.", false, false)
                )),

            Def("add_horizontal_layout",
                "Add a HorizontalLayoutGroup to a GameObject for automatic child arrangement.",
                Props(
                    P("target", "string", "Name of the target GameObject", true),
                    P("spacing", "number", "Spacing between children in pixels", false, 8),
                    P("childAlignment", "string", "Alignment: UpperLeft, UpperCenter, UpperRight, MiddleLeft, MiddleCenter, MiddleRight, LowerLeft, LowerCenter, LowerRight", false, "MiddleCenter"),
                    P("padLeft", "integer", "Left padding", false, 0),
                    P("padRight", "integer", "Right padding", false, 0),
                    P("padTop", "integer", "Top padding", false, 0),
                    P("padBottom", "integer", "Bottom padding", false, 0),
                    P("childControlWidth", "boolean", "Whether the layout group controls child widths", false, true),
                    P("childControlHeight", "boolean", "Whether the layout group controls child heights", false, true),
                    P("childForceExpandWidth", "boolean", "Whether children are forced to expand to fill available width. Default false — keep false for design-mockup fidelity.", false, false),
                    P("childForceExpandHeight", "boolean", "Whether children are forced to expand to fill available height. Default false — keep false for design-mockup fidelity.", false, false)
                )),

            Def("add_grid_layout",
                "Add a GridLayoutGroup to a GameObject.",
                Props(
                    P("target", "string", "Name of the target GameObject", true),
                    P("cellWidth", "number", "Cell width", true),
                    P("cellHeight", "number", "Cell height", true),
                    P("spacingX", "number", "Horizontal spacing", false, 0),
                    P("spacingY", "number", "Vertical spacing", false, 0)
                )),

            Def("add_layout_element_batch",
                "Add LayoutElement to multiple GameObjects in one call. ALWAYS use this when configuring 2+ layout children. Each item: {target (required), minWidth, minHeight, preferredWidth, preferredHeight, flexibleWidth, flexibleHeight}.",
                Props(P("items", "string", "JSON array string of layout element configs", true))),

            Def("add_layout_element",
                "Add a LayoutElement to control how a child behaves in a layout group.",
                Props(
                    P("target", "string", "Name of the target GameObject", true),
                    P("minWidth", "number", "Minimum width", false),
                    P("minHeight", "number", "Minimum height", false),
                    P("preferredWidth", "number", "Preferred width", false),
                    P("preferredHeight", "number", "Preferred height", false),
                    P("flexibleWidth", "number", "Flexible width weight (e.g. 1 to fill remaining space)", false),
                    P("flexibleHeight", "number", "Flexible height weight (e.g. 1 to fill remaining space)", false)
                )),

            // ── UI Effects & Components ──
            Def("add_mask",
                "Add a Mask or RectMask2D to a GameObject.",
                Props(
                    P("target", "string", "Name of the target GameObject", true),
                    P("maskType", "string", "Mask type: Mask or RectMask2D", false, "RectMask2D"),
                    P("showMaskGraphic", "boolean", "Show the mask graphic (only for Mask type)", false, false)
                )),

            Def("add_outline_batch",
                "Add Outline or Shadow effects to multiple UI elements in one call. ALWAYS use this when adding effects to 2+ elements. Each item: {target (required), effectType, r/g/b/a, distanceX, distanceY}.",
                Props(P("items", "string", "JSON array string of outline/shadow configs", true))),

            Def("add_outline",
                "Add an Outline or Shadow effect to a UI element.",
                Props(
                    P("target", "string", "Name of the target GameObject", true),
                    P("effectType", "string", "Effect type: Outline or Shadow", false, "Outline"),
                    P("r", "number", "Effect color Red (0-1)", false, 0),
                    P("g", "number", "Effect color Green (0-1)", false, 0),
                    P("b", "number", "Effect color Blue (0-1)", false, 0),
                    P("a", "number", "Effect color Alpha (0-1)", false, 0.5),
                    P("distanceX", "number", "Effect distance X", false, 1),
                    P("distanceY", "number", "Effect distance Y", false, -1)
                )),

            Def("configure_selectable",
                "Configure Button/Toggle/Slider transition and navigation. Fails when the target has no Selectable. To give a tab or option a real selected/highlighted LOOK, use configure_selectable_states instead.",
                Props(
                    P("target", "string", "Name of the target GameObject with Selectable", true),
                    P("transition", "string", "Transition: ColorTint, SpriteSwap, Animation, None", false, "ColorTint"),
                    P("navigationMode", "string", "Navigation: None, Horizontal, Vertical, Automatic, Explicit", false, "Automatic"),
                    P("interactable", "boolean", "Is interactable", false, true)
                )),

            Def("configure_selectable_states",
                "Set the per-state LOOK of a Button/Toggle/Tab: normal/highlighted/pressed/selected/disabled tint colors and/or state sprites. This is the only way to reproduce a mockup's selected-vs-unselected tab or highlighted option — plain colors on the base Image cannot. Providing any state sprite switches transition to SpriteSwap automatically.",
                Props(
                    P("target", "string", "Name of the target GameObject with a Selectable component", true),
                    P("transition", "string", "Transition: ColorTint, SpriteSwap, Animation, None. Leave empty to let the tool pick based on what you supplied.", false),
                    P("targetGraphic", "string", "Which graphic the states apply to: 'self' or a child path like 'Background'. Defaults to the object's own Image.", false),
                    P("normalR", "number", "Normal tint Red (0-1)", false),
                    P("normalG", "number", "Normal tint Green (0-1)", false),
                    P("normalB", "number", "Normal tint Blue (0-1)", false),
                    P("normalA", "number", "Normal tint Alpha (0-1)", false),
                    P("highlightedR", "number", "Highlighted tint Red (0-1)", false),
                    P("highlightedG", "number", "Highlighted tint Green (0-1)", false),
                    P("highlightedB", "number", "Highlighted tint Blue (0-1)", false),
                    P("highlightedA", "number", "Highlighted tint Alpha (0-1)", false),
                    P("pressedR", "number", "Pressed tint Red (0-1)", false),
                    P("pressedG", "number", "Pressed tint Green (0-1)", false),
                    P("pressedB", "number", "Pressed tint Blue (0-1)", false),
                    P("pressedA", "number", "Pressed tint Alpha (0-1)", false),
                    P("selectedR", "number", "Selected tint Red (0-1)", false),
                    P("selectedG", "number", "Selected tint Green (0-1)", false),
                    P("selectedB", "number", "Selected tint Blue (0-1)", false),
                    P("selectedA", "number", "Selected tint Alpha (0-1)", false),
                    P("disabledR", "number", "Disabled tint Red (0-1)", false),
                    P("disabledG", "number", "Disabled tint Green (0-1)", false),
                    P("disabledB", "number", "Disabled tint Blue (0-1)", false),
                    P("disabledA", "number", "Disabled tint Alpha (0-1)", false),
                    P("colorMultiplier", "number", "Color multiplier (1-5)", false),
                    P("fadeDuration", "number", "State fade duration in seconds", false),
                    P("highlightedSpritePath", "string", "Asset path of the highlighted-state sprite", false),
                    P("pressedSpritePath", "string", "Asset path of the pressed-state sprite", false),
                    P("selectedSpritePath", "string", "Asset path of the selected-state sprite (the mockup's active tab / chosen option artwork)", false),
                    P("disabledSpritePath", "string", "Asset path of the disabled-state sprite", false),
                    P("interactable", "boolean", "Is interactable", false)
                )),

            Def("configure_selectable_states_batch",
                "Set per-state colors/sprites on multiple Selectables in one call. ALWAYS use this when styling 2+ tabs or selectable options. Each item accepts every field of configure_selectable_states, plus the required 'target'.",
                Props(P("items", "string", "JSON array string of selectable state configs", true))),

            Def("wire_toggle_graphics",
                "Point an existing Toggle at its background and selected-state graphics. Use this when a selection highlight already exists as a child Image but does not follow the selected state (a static overlay instead of a real highlight).",
                Props(
                    P("target", "string", "Name of the GameObject with the Toggle component", true),
                    P("backgroundTarget", "string", "Child path (or 'self') of the normal background Graphic → Toggle.targetGraphic", false),
                    P("selectedGraphicTarget", "string", "Child path of the highlight Graphic shown while selected → Toggle.graphic", false)
                )),

            // ── Generic Component ──
            Def("add_component",
                "Add any Unity component to a GameObject by type name. Supports UnityEngine.UI.*, TMPro.*, UnityEngine.* namespaces.",
                Props(
                    P("target", "string", "Name of the target GameObject", true),
                    P("componentType", "string", "Component type name, e.g. 'Button', 'Outline', 'Shadow', 'ContentSizeFitter', 'CanvasGroup'", true)
                )),

            Def("set_component_property_batch",
                "Set component properties on multiple GameObjects in one call. ALWAYS use this when setting properties on 2+ elements. Each item: {target (required), componentType, propertyName, value, assetPath?}.",
                Props(P("items", "string", "JSON array string of component property configs", true))),

            Def("set_component_property",
                "Set a property or field on any component via reflection. Supports primitives, enums, Color, Vector2/3, and asset references.",
                Props(
                    P("target", "string", "Name of the target GameObject", true),
                    P("componentType", "string", "Component type name, e.g. 'Image', 'Text', 'Button'", true),
                    P("propertyName", "string", "Name of the property or field to set", true),
                    P("value", "string", "Value to set (primitives, enum names, or 'r,g,b,a' for Color)", true),
                    P("assetPath", "string", "If the property is an asset reference (Sprite, Material, etc.), provide the asset path here", false)
                )),

            // ── Sibling Order ──
            Def("set_sibling_index",
                "Set the sibling index of a GameObject in its parent's children list, controlling rendering and layout order.",
                Props(
                    P("target", "string", "Name of the target GameObject", true),
                    P("index", "integer", "Sibling index (0 = first child)", true)
                )),

            // ── GameObject Management ──
            Def("destroy_object",
                "Delete a GameObject from the scene. Supports undo. REFUSES to delete a prefab instance root or a populated root Canvas — never tear down an instantiated prefab to rebuild it from scratch; adjust it in place instead.",
                Props(
                    P("target", "string", "Name of the target GameObject to destroy", true),
                    P("force", "boolean", "Override the prefab-instance / root-Canvas guard. Only use when the user explicitly asked for removal.", false, false)
                )),

            Def("destroy_object_batch",
                "Delete multiple GameObjects from the scene in one call. ALWAYS use this when destroying 2+ objects (e.g. cleaning up multiple temporary reference prefabs) instead of separate destroy_object calls. Same prefab-instance / root-Canvas guard as destroy_object.",
                Props(
                    PArray("targets", "Array of GameObject names to destroy", true,
                        new JObject { ["type"] = "string" }),
                    P("force", "boolean", "Override the prefab-instance / root-Canvas guard. Only use when the user explicitly asked for removal.", false, false)
                )),

            Def("set_parent",
                "Reparent a GameObject under a new parent.",
                Props(
                    P("target", "string", "Name of the target GameObject to move", true),
                    P("parent", "string", "Name of the new parent GameObject", true),
                    P("worldPositionStays", "boolean", "Keep world position (false for UI elements)", false, false)
                )),

            Def("rename_object",
                "Rename a GameObject.",
                Props(
                    P("target", "string", "Current name of the target GameObject", true),
                    P("newName", "string", "New name for the GameObject", true)
                )),

            // ── Inspection & Query ──
            Def("inspect_hierarchy",
                "Describe the hierarchy tree of a GameObject and its children.",
                Props(
                    P("target", "string", "Name of the root GameObject to inspect", true),
                    P("maxDepth", "integer", "Maximum depth to traverse", false, 4)
                )),

            Def("inspect_hierarchy_batch",
                "Describe the hierarchy tree of multiple GameObjects in one call. ALWAYS use this when inspecting 2+ roots instead of separate inspect_hierarchy calls.",
                Props(
                    PArray("targets", "Array of root GameObject names to inspect", true,
                        new JObject { ["type"] = "string" }),
                    P("maxDepth", "integer", "Maximum depth to traverse (applies to all targets)", false, 4)
                )),

            Def("inspect_components",
                "Describe all components on a specific GameObject.",
                Props(P("target", "string", "Name of the GameObject to inspect", true))),

            Def("inspect_components_batch",
                "Describe all components on multiple GameObjects in one call. ALWAYS use this when inspecting 2+ objects instead of separate inspect_components calls.",
                Props(
                    PArray("targets", "Array of GameObject names to inspect", true,
                        new JObject { ["type"] = "string" })
                )),

            Def("get_scene_overview",
                "Get an overview of all Canvas objects in the current scene.",
                Props()),

            Def("get_scene_info",
                "Get current scene name and path.",
                Props()),

            Def("find_by_name",
                "Find GameObjects in the scene by exact name.",
                Props(P("name", "string", "Exact name to search for", true))),

            Def("find_by_tag",
                "Find GameObjects in the scene by tag.",
                Props(P("tag", "string", "Tag to search for", true))),

            Def("find_ui_elements",
                "Find all UI elements of a specific type in the scene.",
                Props(
                    P("uiType", "string", "UI type: Button, Text, Image, Toggle, Slider, InputField, ScrollRect, Dropdown, or empty for all", false, ""),
                    P("limit", "integer", "Maximum results", false, 50)
                )),

            // ── Scene & Prefab ──
            Def("save_scene",
                "Save the current scene.",
                Props()),

            Def("save_as_prefab",
                "Save a scene GameObject as a Prefab asset under Assets. A path that does not exist is created. An existing prefab is refused unless New mode already received user confirmation via request_prefab_edit for that exact path. Do not delete an existing prefab to make this succeed.",
                Props(
                    P("target", "string", "Name of the source GameObject in the scene", true),
                    P("path", "string", "Asset path, e.g. 'Assets/Prefabs/MyDialog.prefab'. Must not already exist unless the user confirmed that exact path.", true)
                )),

            Def("request_prefab_edit",
                "Ask the user before modifying one existing prefab. New mode only. Does not write the asset. Call this when the right prefab already exists and should be updated, then stop and wait for Confirm or Undo. Do not delete the asset or pick another path to get around the refusal.",
                Props(
                    P("path", "string", "Existing prefab asset path, e.g. 'Assets/Prefabs/MyDialog.prefab'", true),
                    P("reason", "string", "What would change on that prefab, shown to the user", true)
                )),

            Def("instantiate_prefab",
                "Instantiate a prefab from an asset path into the scene.",
                Props(
                    P("path", "string", "Asset path to the prefab", true),
                    P("parent", "string", "Name of the parent GameObject (optional)", false),
                    P("name", "string", "Override name for the instance (optional)", false)
                )),

            Def("apply_prefab",
                "Write one prefab instance's overrides back to its existing prefab asset. Only available in Modify mode, and only when that instance's source asset is the confirmed target for this task. This changes the project prefab file directly. Do not use it to save a new prefab.",
                Props(
                    P("target", "string", "Name, hierarchy path, or #instanceId of the prefab instance to apply", true)
                )),

            Def("find_prefab_instances",
                "Find all instances of a prefab in the current scene.",
                Props(P("path", "string", "Asset path to the prefab", true))),

            // ── Screenshot & Visual Analysis ──
            Def("take_screenshot",
                "Capture a screenshot of the built UI and save it to Assets/Screenshots/. Uses a temporary ScreenSpaceCamera render so Overlay canvases are included. Only writes the file when the capture is non-uniform (validCapture=true). Set analyze=true to immediately deliver the screenshot (and design mockup) for visual verification in the same turn, skipping a separate analyze_screenshot call. On failure, no usable file is produced — do NOT analyze a previous gray image at the same path; retake until success.",
                Props(
                    P("filename", "string", "Filename without extension", false, "screenshot"),
                    P("width", "integer", "Screenshot width in pixels (default: scaled design width)", false),
                    P("height", "integer", "Screenshot height in pixels (default: scaled design height)", false),
                    P("analyze", "boolean", "If true, immediately attach the screenshot (and design mockup) for visual comparison so you can call report_visual_verdict next without calling analyze_screenshot", false),
                    P("referenceImagePath", "string", "Optional asset path to the design mockup when analyze=true (auto-injected when omitted)", false)
                )),

            Def("analyze_screenshot",
                "Send a screenshot to the LLM for visual analysis. Rejects blank/nearly-uniform images (success=false). The image is injected as multimodal content so the model can see layout issues. Use only after take_screenshot returns success=true. IMPORTANT: When reproducing a design mockup, ALWAYS pass referenceImagePath. success=true only means the image was delivered — it is NOT a passing verdict; you must follow up with report_visual_verdict.",
                Props(
                    P("screenshotPath", "string", "Asset path to screenshot file, e.g. 'Assets/Screenshots/screenshot.png'", true),
                    P("prompt", "string", "Optional custom prompt. If omitted, a comparison prompt is auto-generated (with reference comparison if referenceImagePath is set)", false),
                    P("referenceImagePath", "string", "Asset path to the original design mockup image for comparison. STRONGLY RECOMMENDED when reproducing a design — enables structured diff analysis.", false)
                )),

            Def("report_visual_verdict",
                "Record the structured outcome of comparing a screenshot against the design mockup. Call this right after you have looked at the images returned by analyze_screenshot. Check each part that was measured on this mockup; a parent region does not stand in for the parts inside it, and the parts inside a frame do not stand in for the frame. matches=true is rejected when a measured part or a measured frame has no box of its own. Judge a frame's edge, fill and corners. Every entry in visibleElements must carry the bounding box where you SEE it; the tool samples those pixels and rejects claims about regions that are indistinguishable from their surroundings. An element you created but cannot see is `missing`, not `visible`. matches=true is additionally rejected while the scene still shows factory defaults: icon-sized Images without a sprite, empty text, a single font size across every label, untextured button backgrounds, unwired InputFields, or tabs/options with no selected-state difference. The next pass still walks every measured part, not only the items from your previous verdict. A verdict is also rejected when the scene was edited after the screenshot was taken — every fix requires a fresh take_screenshot before analyzing and reporting again. The task cannot be finished until the latest screenshot has an accepted verdict.",
                Props(
                    P("screenshotPath", "string", "Asset path of the screenshot you just analyzed", true),
                    P("matches", "boolean", "true only when the build has no significant visual difference from the mockup", true),
                    PArray("visibleElements", "Elements you can actually SEE, each located on the screenshot: {label, x, y, width, height} with the box normalized 0-1, top-left origin", true,
                        new JObject
                        {
                            ["type"] = "object",
                            ["properties"] = new JObject
                            {
                                ["label"] = new JObject { ["type"] = "string", ["description"] = "What the element is, e.g. 'green check mark on first option'" },
                                ["x"] = new JObject { ["type"] = "number", ["description"] = "Left edge, 0-1" },
                                ["y"] = new JObject { ["type"] = "number", ["description"] = "Top edge, 0-1 (top-left origin)" },
                                ["width"] = new JObject { ["type"] = "number", ["description"] = "Width, 0-1" },
                                ["height"] = new JObject { ["type"] = "number", ["description"] = "Height, 0-1" }
                            },
                            ["required"] = new JArray { "label", "x", "y", "width", "height" }
                        }),
                    PArray("missingElements", "Elements present in the mockup but NOT visible in the screenshot, e.g. ['green check marks', 'gender icons']", false,
                        new JObject { ["type"] = "string" }),
                    PArray("mismatches", "Elements that are visible but visually wrong (size, color, sprite, position), each with the fix needed", false,
                        new JObject { ["type"] = "string" }),
                    P("notes", "string", "Optional extra observations", false)
                )),

            // ── Project Config ──
            Def("get_project_config",
                "Get the project-specific configuration including design basics (orientation, resolution), sprite mapping (role→asset path), prefab mapping (role→prefab path), component overrides, and project rules. Use this to understand project conventions before building UI.",
                Props()),

            // ── Progress Tracking ──
            Def("update_progress",
                "Track your progress on the current task. Use this to record completed steps, remaining work, and known issues. Helps maintain direction in long tasks.",
                Props(
                    P("completed", "string", "Comma-separated list of completed steps", false, ""),
                    P("remaining", "string", "Comma-separated list of remaining steps", false, ""),
                    P("issues", "string", "Any known issues to fix", false, "")
                )),

            // ── Code Execution ──
            Def("execute_code",
                "Execute arbitrary C# code implementing IAgentAction. Use for complex batch operations or when other tools cannot achieve the desired result. Destroy / DestroyImmediate / RemoveComponent calls are REJECTED — never delete or rebuild UI here; adjust the existing objects, or use destroy_object which enforces the prefab-instance guard.",
                Props(P("code", "string", "Complete C# source code implementing IAgentAction interface", true))),

            // ── Asset Indexing & Visual Match ──
            Def("match_sprite_by_image",
                "Match a cropped design mockup region against indexed project sprites using visual similarity (CLIP embedding + cosine similarity). Returns Top-K matching sprite asset paths ranked by confidence. Requires asset indexing to be enabled and index built. NOTE: this requires you to supply real cropped image bytes as base64, which you generally CANNOT produce yourself — prefer `match_sprite_by_region` / `match_sprite_by_region_batch` instead, which crop the attached design mockup for you from a bounding box.",
                Props(
                    P("imageBase64", "string", "Base64-encoded PNG/JPG image bytes of the cropped region from the design mockup", true),
                    P("topK", "integer", "Number of top matches to return", false, 5),
                    P("minConfidence", "number", "Minimum confidence threshold (0-1). Results below this score are filtered out. Matches above the filter but below ~0.72 come back flagged lowConfidence.", false, 0.55)
                )),

            Def("crop_design_image",
                "Crop a rectangular region out of the design mockup image attached to this task and return it as a preview image, so you can visually confirm a bounding box before using it with match_sprite_by_region. Coordinates are normalized (0-1), origin at the top-left of the image. Purely for inspection — does not touch the scene.",
                Props(
                    P("x", "number", "Left edge, normalized 0-1 (0 = left edge of image)", true),
                    P("y", "number", "Top edge, normalized 0-1 (0 = top edge of image)", true),
                    P("width", "number", "Width of the region, normalized 0-1", true),
                    P("height", "number", "Height of the region, normalized 0-1", true),
                    P("label", "string", "Optional label for the crop (used in the saved filename)", false, "crop")
                )),

            Def("map_design_rect",
                "Convert a normalized design-mockup bbox (0-1, top-left origin) into Canvas RectTransform values (anchoredPosition + sizeDelta) for center anchor (0.5,0.5). Uses the attached design image pixel size fitted into ProjectConfig design resolution. ALWAYS call this (or the batch variant) before set_rect_transform when reproducing a design mockup — do not guess pixel sizes.",
                Props(
                    P("x", "number", "Left edge, normalized 0-1", true),
                    P("y", "number", "Top edge, normalized 0-1", true),
                    P("width", "number", "Width, normalized 0-1", true),
                    P("height", "number", "Height, normalized 0-1", true),
                    P("label", "string", "Optional label returned in the result", false)
                )),

            Def("map_design_rect_batch",
                "Convert MULTIPLE normalized design-mockup bboxes into Canvas RectTransform values in one call. ALWAYS prefer this over multiple map_design_rect calls.",
                Props(
                    PArray("regions", "Array of regions. Example: [{\"x\":0.1,\"y\":0.05,\"width\":0.8,\"height\":0.1,\"label\":\"header\"}]", true,
                        new JObject
                        {
                            ["type"] = "object",
                            ["properties"] = new JObject
                            {
                                ["x"] = new JObject { ["type"] = "number", ["description"] = "Left edge, normalized 0-1" },
                                ["y"] = new JObject { ["type"] = "number", ["description"] = "Top edge, normalized 0-1" },
                                ["width"] = new JObject { ["type"] = "number", ["description"] = "Width, normalized 0-1" },
                                ["height"] = new JObject { ["type"] = "number", ["description"] = "Height, normalized 0-1" },
                                ["label"] = new JObject { ["type"] = "string", ["description"] = "Optional label" }
                            },
                            ["required"] = new JArray { "x", "y", "width", "height" }
                        })
                )),

            Def("match_sprite_by_region",
                "Match a region of the design mockup (given as a normalized bounding box) against indexed project sprites using real visual similarity (CLIP image embedding + cosine similarity) — NO need to crop or encode images yourself, the region is cropped server-side from the mockup attached to this task. This is the PREFERRED way to find the best-matching sprite for a specific visual element (icon, button, frame edge, etc.) seen in a design mockup. A box that contains regions already measured with map_design_rect returns no matches: that crop is the parts inside, not a sprite. Do not 9-slice and tint a sprite onto it. Requires asset indexing enabled and index built.",
                Props(
                    P("x", "number", "Left edge of the element's bounding box, normalized 0-1 (0 = left edge of image)", true),
                    P("y", "number", "Top edge of the element's bounding box, normalized 0-1 (0 = top edge of image)", true),
                    P("width", "number", "Width of the bounding box, normalized 0-1", true),
                    P("height", "number", "Height of the bounding box, normalized 0-1", true),
                    P("topK", "integer", "Number of top matches to return", false, 5),
                    P("minConfidence", "number", "Minimum confidence threshold (0-1). Results below this score are filtered out. Matches above the filter but below ~0.72 come back flagged lowConfidence.", false, 0.55),
                    P("role", "string", "Optional role hint: bg/header/button/icon/frame/bar", false),
                    P("preferredScope", "string", "Optional Assets directory to prefer", false)
                )),

            Def("match_sprite_by_region_batch",
                "Match MULTIPLE regions of the design mockup against indexed project sprites in a single call. ALWAYS prefer this over multiple match_sprite_by_region calls when matching 2+ elements from the same mockup. Each region is a normalized bounding box (x, y, width, height in 0-1, top-left origin). A region that contains other regions in this call, or regions already measured, returns usableAsSprite=false and no matches. Match the parts inside, or a box that is only the frame edge. Do not 9-slice and tint a sprite onto a region that returned no sprite.",
                Props(
                    PArray("regions", "Array of regions to match. Example: [{\"x\":0.1,\"y\":0.05,\"width\":0.3,\"height\":0.08,\"label\":\"title banner\"},{\"x\":0.4,\"y\":0.5,\"width\":0.2,\"height\":0.1,\"label\":\"use button\"}]", true,
                        new JObject
                        {
                            ["type"] = "object",
                            ["properties"] = new JObject
                            {
                                ["x"] = new JObject { ["type"] = "number", ["description"] = "Left edge, normalized 0-1" },
                                ["y"] = new JObject { ["type"] = "number", ["description"] = "Top edge, normalized 0-1" },
                                ["width"] = new JObject { ["type"] = "number", ["description"] = "Width, normalized 0-1" },
                                ["height"] = new JObject { ["type"] = "number", ["description"] = "Height, normalized 0-1" },
                                ["label"] = new JObject { ["type"] = "string", ["description"] = "Optional label to identify this region in the results" },
                                ["role"] = new JObject { ["type"] = "string", ["description"] = "Optional role: bg/header/button/icon/frame/bar" },
                                ["topK"] = new JObject { ["type"] = "integer", ["description"] = "Number of top matches to return for this region (default 5)" }
                            },
                            ["required"] = new JArray("x", "y", "width", "height")
                        }),
                    P("minConfidence", "number", "Minimum confidence threshold (0-1) applied to all regions. Results below this score are filtered out. Matches above the filter but below ~0.72 come back flagged lowConfidence.", false, 0.55),
                    P("preferredScope", "string", "Optional Assets directory to prefer when reranking", false)
                )),

            Def("search_sprites_by_text",
                "Search indexed sprites by text description using CLIP text-image matching. Finds sprites that visually match a natural language query (e.g. 'treasure chest', 'red button', 'cat icon', 'gold coin'). Requires asset indexing enabled, index built, and CLIP text model downloaded. More powerful than filename search — understands visual semantics.",
                Props(
                    P("query", "string", "Natural language description of the sprite to find, e.g. 'treasure chest', 'blue button', 'sword icon'", true),
                    P("topK", "integer", "Number of top matches to return", false, 10),
                    P("minConfidence", "number", "Minimum confidence threshold (0-100). Results below this score are filtered out.", false, 15)
                )),

            Def("search_sprites_by_text_batch",
                "Search indexed sprites by multiple text descriptions in one call. Each query uses CLIP text-image matching independently. Much more efficient than calling search_sprites_by_text multiple times — use this when you need to find 2+ different sprites.",
                Props(
                    PArray("queries", "Array of search queries. Example: [{\"query\":\"gold coin\"},{\"query\":\"red button\",\"topK\":3}]", true,
                        new JObject
                        {
                            ["type"] = "object",
                            ["properties"] = new JObject
                            {
                                ["query"] = new JObject { ["type"] = "string", ["description"] = "Natural language description of the sprite to find" },
                                ["topK"] = new JObject { ["type"] = "integer", ["description"] = "Number of top matches to return (default 5)" }
                            },
                            ["required"] = new JArray("query")
                        }),
                    P("minConfidence", "number", "Minimum confidence threshold (0-100) applied to all queries. Results below this score are filtered out.", false, 15)
                )),

            Def("rebuild_asset_index",
                "Trigger a full rebuild of the asset visual index. Scans configured sprite directories, computes CLIP embeddings for each sprite, and stores them for fast visual matching. Use when sprites have been bulk-imported or index appears stale. Runs asynchronously in the background.",
                Props()),

            Def("get_index_status",
                "Get the current status of the asset visual index: whether it is ready, the number of indexed entries, whether indexing is in progress, and the last build timestamp.",
                Props()),

            Def("inspect_prefab_summary",
                "Read-only summary of a prefab: compact hierarchy, sprite asset paths, and font asset paths. Use during planning on reference prefabs and reusable sub-components.",
                Props(P("path", "string", "Assets-relative prefab path", true))),

            Def("preview_sprites_sheet",
                "Build a numbered contact sheet of candidate sprites so you can visually pick the right artwork. Pass paths[] or slots[{candidates:[{assetPath}]}]. Look at the returned image before committing a sprite.",
                Props(
                    PArray("paths", "Sprite asset paths to preview, up to 24", false, new JObject { ["type"] = "string" }),
                    PArray("slots", "Optional slot groups with candidates", false, new JObject { ["type"] = "object" })
                )),

            Def("submit_ui_plan",
                "Submit one human-readable plan with matching execution details before building. For modifications include only the affected subtree and necessary ancestors.",
                Props(
                    P("summary", "string", "Markdown plan in the user's output language. Start with a short title, explain the intended result, ordered changes and how to verify them. Include tradeoffs, missing assets or questions only when relevant. Do not dump the node tree or JSON here.", true),
                    P("targetPrefabPath", "string", "Prefab path to create or modify", false),
                    P("workflowAction", "string", "new / modify / auto", false),
                    PArray("reusedSubPrefabs", "Reusable sub-prefab paths", false, new JObject { ["type"] = "string" }),
                    PArray("referencePrefabs", "Reference prefab paths", false, new JObject { ["type"] = "string" }),
                    PArray("hierarchyNodes", "Named UI nodes in build order, including the root. Use parent-local anchored x/y (+y up), width/height in design pixels, #RRGGBB or #RRGGBBAA colors. Give each graphic layer its own node and spriteSlot, including missing icons inside prefabs. Intentional solid fills have no slot.", true, new JObject
                    {
                        ["type"] = "object",
                        ["properties"] = new JObject
                        {
                            ["name"] = new JObject { ["type"] = "string" },
                            ["parent"] = new JObject { ["type"] = "string" },
                            ["controlType"] = new JObject { ["type"] = "string" },
                            ["siblingOrder"] = new JObject { ["type"] = "integer" },
                            ["anchor"] = new JObject { ["type"] = "string" },
                            ["width"] = new JObject { ["type"] = "number" },
                            ["height"] = new JObject { ["type"] = "number" },
                            ["x"] = new JObject { ["type"] = "number" },
                            ["y"] = new JObject { ["type"] = "number" },
                            ["text"] = new JObject { ["type"] = "string" },
                            ["fontSize"] = new JObject { ["type"] = "integer" },
                            ["color"] = new JObject { ["type"] = "string" },
                            ["stylePreset"] = new JObject { ["type"] = "string", ["description"] = "Optional Typography Style Preset name from ProjectConfig." },
                            ["fontRole"] = new JObject { ["type"] = "string", ["description"] = "Optional Typography Font Role key from ProjectConfig." },
                            ["fontAssetPath"] = new JObject { ["type"] = "string", ["description"] = "Optional font asset path (Font or TMP_FontAsset)." },
                            ["fontStyle"] = new JObject { ["type"] = "string", ["description"] = "Optional font style: Normal, Bold, Italic, BoldAndItalic." },
                            ["alignment"] = new JObject { ["type"] = "string", ["description"] = "Optional text alignment: Left, Center, Right, TopLeft, MiddleCenter, etc." },
                            ["outlineWidth"] = new JObject { ["type"] = "number", ["description"] = "Optional outline thickness (0-1) for preview and build." },
                            ["outlineColor"] = new JObject { ["type"] = "string", ["description"] = "Optional outline color (#RRGGBB or #RRGGBBAA)." },
                            ["shadow"] = new JObject { ["type"] = "boolean", ["description"] = "Optional drop shadow / underlay flag for preview and build." },
                            ["shadowColor"] = new JObject { ["type"] = "string", ["description"] = "Optional shadow color (#RRGGBB or #RRGGBBAA)." },
                            ["customFields"] = new JObject { ["type"] = "object", ["description"] = "Optional key/value serialized fields for custom Text subclasses." },
                            ["spriteSlot"] = new JObject { ["type"] = "string" },
                            ["notes"] = new JObject { ["type"] = "string" }
                        }
                    }),
                    PArray("spriteBindings", "Include every slot. When artwork is unavailable use missing=true, assetPath='' and analysis; never invent substitute art.", false, new JObject
                    {
                        ["type"] = "object",
                        ["properties"] = new JObject
                        {
                            ["slot"] = new JObject { ["type"] = "string" },
                            ["nodeName"] = new JObject { ["type"] = "string" },
                            ["assetPath"] = new JObject { ["type"] = "string" },
                            ["imageType"] = new JObject { ["type"] = "string", ["enum"] = new JArray("Simple", "Sliced", "Tiled", "Filled") },
                            ["source"] = new JObject { ["type"] = "string" },
                            ["analysis"] = new JObject { ["type"] = "string", ["description"] = "For a missing sprite: describe the expected graphic, distinguishing visual features, where it is used and why no candidate matched. Use the output language." },
                            ["confidence"] = new JObject { ["type"] = "number" },
                            ["missing"] = new JObject { ["type"] = "boolean" }
                        }
                    })
                )),

            Def("get_ui_state_digest",
                "Compact snapshot of a UI root: path, sibling index, RectTransform, sprite, image type/color, and text/fontSize. Prefer this over many inspect_components calls.",
                Props(P("target", "string", "Root GameObject name or path. Defaults to the first Canvas.", false))),
        };

        private static JObject Def(string name, string description, JObject parameters)
        {
            return new JObject
            {
                ["type"] = "function",
                ["function"] = new JObject
                {
                    ["name"] = name,
                    ["description"] = description,
                    ["parameters"] = parameters
                }
            };
        }

        private static JObject Props(params JProperty[] properties)
        {
            var props = new JObject();
            var required = new JArray();
            foreach (var p in properties)
            {
                if (p == null) continue;
                var propObj = (JObject)p.Value;
                props[p.Name] = propObj;
                if ((bool)(propObj["_required"] ?? false))
                    required.Add(p.Name);
                propObj.Remove("_required");
            }
            return new JObject
            {
                ["type"] = "object",
                ["properties"] = props,
                ["required"] = required
            };
        }

        private static JProperty P(string name, string type, string description, bool required, object defaultVal = null)
        {
            var obj = new JObject
            {
                ["type"] = type,
                ["description"] = description,
                ["_required"] = required
            };
            if (defaultVal != null)
                obj["default"] = JToken.FromObject(defaultVal);
            return new JProperty(name, obj);
        }

        private static JProperty P(string name, string type, string description, bool required)
        {
            var obj = new JObject
            {
                ["type"] = type,
                ["description"] = description,
                ["_required"] = required
            };
            return new JProperty(name, obj);
        }

        private static JProperty PArray(string name, string description, bool required, JObject items)
        {
            var obj = new JObject
            {
                ["type"] = "array",
                ["description"] = description,
                ["items"] = items,
                ["_required"] = required
            };
            return new JProperty(name, obj);
        }
    }
}
