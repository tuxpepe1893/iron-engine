/**************************************************************************/
/*  panorama_view.h                                                       */
/**************************************************************************/
/*                         This file is part of:                          */
/*                              IRON ENGINE                               */
/*               https://github.com/tuxpepe1893/iron-engine               */
/**************************************************************************/
/* Copyright (c) 2026-present David Tatikashvili and                      */
/*                           Iron Engine contributors (see AUTHORS.md).   */
/*                                                                        */
/* Permission is hereby granted, free of charge, to any person obtaining  */
/* a copy of this software and associated documentation files (the        */
/* "Software"), to deal in the Software without restriction, including    */
/* without limitation the rights to use, copy, modify, merge, publish,    */
/* distribute, sublicense, and/or sell copies of the Software, and to     */
/* permit persons to whom the Software is furnished to do so, subject to  */
/* the following conditions:                                              */
/*                                                                        */
/* The above copyright notice and this permission notice shall be         */
/* included in all copies or substantial portions of the Software.        */
/*                                                                        */
/* THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND,        */
/* EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF     */
/* MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. */
/* IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY   */
/* CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT,   */
/* TORT OR OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE      */
/* SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.                 */
/**************************************************************************/

#pragma once

// Panorama UI: the PanoramaView node, which owns a tree of panels, styles, lays them out and draws them.

#include "panorama_style.h"

#include "core/math/rect2.h"
#include "core/math/transform_2d.h"
#include "core/math/vector2i.h"
#include "core/object/ref_counted.h"
#include "core/templates/hash_map.h"
#include "core/templates/hash_set.h"
#include "core/templates/local_vector.h"
#include "core/templates/pair.h"
#include "core/templates/rid.h"
#include "scene/main/canvas_layer.h"

class Font;
class Image;
class InputEvent;
class PanoramaPanel;
class PanoramaScriptHost;
class PanoramaView;
class TextParagraph;
class Texture2D;
struct PanoramaScriptContext;

// A parsed XML element of a layout file.
struct PanoramaXMLNode {
	String tag;
	Vector<Pair<String, String>> attributes;
	Vector<PanoramaXMLNode> children;
	String text; // Text and CDATA content.
	int line = 0;
	String html_tag; // HTML layouts: the element's tag name ("button" for a TextButton).

	bool has_attribute(const String &p_name) const;
	String get_attribute(const String &p_name, const String &p_default = String()) const;
};

class PanoramaLayoutDocument : public RefCounted {
	GDSOFTCLASS(PanoramaLayoutDocument, RefCounted);

public:
	struct InlineSource {
		String source;
		int line = 0;
	};

	String path;
	Vector<String> style_paths;
	Vector<InlineSource> inline_styles;
	Vector<String> script_paths;
	Vector<InlineSource> inline_scripts;
	// Every script (external or inline) in document order, which is the order they run in.
	struct ScriptEntry {
		bool is_inline = false;
		String path; // External scripts.
		String source; // Inline scripts.
		int line = 0;
	};
	Vector<ScriptEntry> scripts;
	bool is_html = false; // Parsed from an HTML file (<body> is the root panel, DOM prelude is loaded).
	HashMap<String, PanoramaXMLNode> snippets;
	PanoramaXMLNode root_panel;
	bool has_root_panel = false;
	PanoramaDiagnostics diagnostics;

	// Parses XML, or HTML when p_path ends in .html/.htm.
	static Ref<PanoramaLayoutDocument> parse(const String &p_source, const String &p_path);
	static Ref<PanoramaLayoutDocument> load(const String &p_path);
	static bool is_html_path(const String &p_path);

	// HTML (panorama_html.cpp).
	static Ref<PanoramaLayoutDocument> parse_html(const String &p_source, const String &p_path);
	// Parses a fragment (innerHTML) into panel nodes; <script>, <style> and <link> are dropped.
	static Vector<PanoramaXMLNode> parse_html_fragment(const String &p_html, const String &p_path, PanoramaDiagnostics *r_diagnostics);
	// Builds the panel node for a single HTML element, as document.createElement does.
	static PanoramaXMLNode make_html_element(const String &p_tag, const Vector<Pair<String, String>> &p_attributes);
};

// The embedded menu kit (panorama://menu_kit/..., see panorama_read_text in panorama_style.h).
// The embedded menu kit files (name, content), including the DOM prelude.
struct PanoramaKitFile {
	const char *name;
	const unsigned char *data;
	int size;
};
const PanoramaKitFile *panorama_get_kit_files(int &r_count);
String panorama_get_kit_text(const String &p_name, bool *r_found = nullptr);
extern const char *PANORAMA_KIT_PREFIX; // "panorama://menu_kit/"
String panorama_get_dom_prelude();

// Every built-in panel type (unknown tags are created as Panel).
PackedStringArray panorama_get_panel_types();

struct PanoramaTransitionState {
	StringName property;
	Variant from;
	Variant to;
	double start = 0.0;
	double duration = 0.0;
	PanoramaTiming timing;
};

struct PanoramaAnimationState {
	String name;
	double start = 0.0;
	bool finished = false;
};

struct PanoramaPanelData {
	uint64_t uid = 0;
	PanoramaView *view = nullptr;
	PanoramaPanelData *parent = nullptr;
	LocalVector<PanoramaPanelData *> children;
	StringName type;
	String id;
	StringName html_tag; // Set on panels created from HTML elements (lowercase tag name).
	LocalVector<StringName> classes;
	HashMap<String, String> attributes;
	String text_source;
	HashMap<String, Variant> dialog_variables;
	Vector<PanoramaDeclaration> inline_style;
	HashMap<String, String> event_sources; // "onactivate" -> JavaScript source.
	PanoramaScriptContext *script_context = nullptr; // Context that runs this panel's event strings.
	Ref<PanoramaLayoutDocument> document; // Set on panels that loaded a layout file.
	Vector<Ref<PanoramaStyleSheet>> stylesheets; // Style sheets scoped to this layout root's subtree.
	String layout_file;
	bool internal = false; // Created by a widget (tick boxes, slider parts, ...).
	bool deleted = false;

	bool hover = false;
	bool active = false;
	bool focus = false;
	bool descendant_focus = false;
	bool selected = false;
	bool enabled = true;
	bool visible = true;
	int hittest = -1; // -1 default, 0 false, 1 true.
	bool hittest_children = true;
	int tabindex = -1;
	bool accepts_focus = false;
	double value = 0.0;
	double min_value = 0.0;
	double max_value = 1.0;
	bool vertical = false;
	int caret = 0;
	int max_chars = 0;
	bool password = false;
	bool open = false;
	String selected_option;

	bool style_dirty = true;
	bool has_style = false;
	PanoramaComputedStyle base_style;
	PanoramaComputedStyle style;
	Vector<PanoramaTransitionState> transitions;
	Vector<PanoramaAnimationState> animations;

	Rect2 rect; // Border box in the parent's coordinates (layout pixels), before scrolling and transforms.
	Size2 content_size;
	Vector2 scroll_offset;
	Transform2D global_transform; // Panel local -> view layout space.
	float scale = 1.0; // Accumulated ui-scale.
	bool laid_out = false;

	RID canvas_item;
	RID overlay_item;
	Ref<TextParagraph> paragraph;
	String paragraph_key;
	Ref<Texture2D> image;
	String image_path;
	Ref<Texture2D> gradient_texture;

	bool has_class(const StringName &p_class) const;
	bool is_effectively_visible() const;
	bool is_effectively_enabled() const;
};

// The theme's default font and size, which Panorama text uses unless font-family or font-size is set.
Ref<Font> panorama_theme_default_font();
int panorama_theme_default_font_size();

class PanoramaView : public CanvasLayer {
	GDCLASS(PanoramaView, CanvasLayer);

	friend class PanoramaScriptHost;
	friend class PanoramaPanel;
	friend struct PanoramaScriptHostData;

	String layout_path;
	bool hot_reload = true;
	Vector2i design_size;

	HashMap<uint64_t, PanoramaPanelData *> panels;
	PanoramaPanelData *root = nullptr;
	PanoramaScriptHost *script_host = nullptr;
	PanoramaDiagnostics errors;
	RID root_item;
	HashMap<String, uint64_t> watched_files;
	double hot_reload_timer = 0.0;
	double time = 0.0;
	bool structure_dirty = true;
	bool layout_dirty = true;
	bool render_dirty = true;
	bool loading = false;
	bool run_scripts_in_editor = false;
	Size2 layout_size;
	float view_scale = 1.0;
	Vector2i forced_viewport_size;
	String ime_text;

	uint64_t hover_uid = 0;
	uint64_t pressed_uid = 0;
	uint64_t focus_uid = 0;
	uint64_t drag_slider_uid = 0;
	uint64_t pointer_target_uid = 0; // The panel under the pointer when the last click started (DOM event.target).
	HashMap<String, Ref<Texture2D>> texture_cache;
	HashMap<String, Ref<Font>> font_cache;
	HashSet<String> warned_sounds;

	// Loading.
	void _clear();
	void _delete_uid(uint64_t p_uid);
	Error _load_root(const String &p_path);
	PanoramaPanelData *_build_panel(const PanoramaXMLNode &p_node, PanoramaPanelData *p_parent, const Ref<PanoramaLayoutDocument> &p_document, PanoramaScriptContext *p_context);
	void _apply_xml_attributes(PanoramaPanelData *p_panel, const PanoramaXMLNode &p_node, const String &p_file);
	bool _load_layout_into(PanoramaPanelData *p_panel, const String &p_path, bool p_run_scripts);
	void _load_layout_resources(PanoramaPanelData *p_root, const Ref<PanoramaLayoutDocument> &p_document);
	void _setup_widget(PanoramaPanelData *p_panel);
	void _watch_file(const String &p_path);
	void _check_hot_reload();

	// Styles.
	void _mark_style_dirty(PanoramaPanelData *p_panel);
	void _update_styles(PanoramaPanelData *p_panel, const PanoramaComputedStyle *p_parent_style, float p_parent_scale, bool p_force);
	void _compute_base_style(PanoramaPanelData *p_panel, const PanoramaComputedStyle *p_parent_style, PanoramaComputedStyle &r_style);
	bool _selector_matches(const PanoramaSelector &p_selector, const PanoramaPanelData *p_panel) const;
	bool _simple_matches(const PanoramaSimpleSelector &p_simple, const PanoramaPanelData *p_panel) const;
	void _start_transitions(PanoramaPanelData *p_panel, const PanoramaComputedStyle &p_old, const PanoramaComputedStyle &p_new);
	void _update_animation_states(PanoramaPanelData *p_panel, const PanoramaComputedStyle &p_old);
	bool _apply_dynamic_style(PanoramaPanelData *p_panel);
	const PanoramaKeyframes *_find_keyframes(const PanoramaPanelData *p_panel, const String &p_name) const;
	void _play_sound(const String &p_sound);

	// Layout (panorama_layout.cpp).
	Size2 _compute_size(PanoramaPanelData *p_panel, const Size2 &p_available, float p_fixed_w = -1, float p_fixed_h = -1);
	Size2 _measure_content(PanoramaPanelData *p_panel, const Size2 &p_inner_available, bool p_width_known);
	void _arrange(PanoramaPanelData *p_panel, const Rect2 &p_rect);
	void _arrange_widget_parts(PanoramaPanelData *p_panel, const Size2 &p_inner, const Vector2 &p_origin);
	Ref<TextParagraph> _get_paragraph(PanoramaPanelData *p_panel, float p_width);
	Ref<Font> _get_font(const PanoramaComputedStyle &p_style);
	Vector2 _padding_origin(const PanoramaPanelData *p_panel) const;
	Size2 _padding_size(const PanoramaPanelData *p_panel) const;
	bool _in_flow(const PanoramaPanelData *p_child) const;

	// Rendering (panorama_render.cpp).
	void _render_panel(PanoramaPanelData *p_panel, const Transform2D &p_parent_global, int p_draw_index);
	void _draw_panel_content(PanoramaPanelData *p_panel);
	void _free_render(PanoramaPanelData *p_panel);
	Ref<Texture2D> _load_texture(const String &p_path);
	Transform2D _panel_local_transform(const PanoramaPanelData *p_panel) const;
	Transform2D _get_screen_transform() const;

	// Input (panorama_input.cpp).
	PanoramaPanelData *_hit_test(PanoramaPanelData *p_panel, const Vector2 &p_point, bool p_clipped) const;
	PanoramaPanelData *_hit_test_top(const Vector2 &p_point) const;
	bool _is_interactive(const PanoramaPanelData *p_panel) const;
	PanoramaPanelData *_find_activatable(PanoramaPanelData *p_panel) const;
	void _set_hover(PanoramaPanelData *p_panel);
	void _set_pressed(PanoramaPanelData *p_panel, bool p_pressed);
	bool _handle_input(const Ref<InputEvent> &p_event);
	bool _handle_text_entry_key(PanoramaPanelData *p_entry, const Ref<InputEvent> &p_event);
	void _move_focus(int p_direction);
	void _move_focus_spatial(const Vector2 &p_direction);
	void _collect_focusable(PanoramaPanelData *p_panel, LocalVector<PanoramaPanelData *> &r_list) const;
	void _update_slider_from_point(PanoramaPanelData *p_slider, const Vector2 &p_view_point);
	void _text_entry_insert(PanoramaPanelData *p_entry, const String &p_text);
	void _update_ime(PanoramaPanelData *p_entry);
	PanoramaPanelData *_get_focus() const;

protected:
	void _notification(int p_what);
	static void _bind_methods();
	virtual void input(const Ref<InputEvent> &p_event) override;

public:
	// Internal API (used by the JavaScript host, PanoramaPanel handles and the editor).
	PanoramaPanelData *get_panel_data(uint64_t p_uid) const;
	PanoramaPanelData *get_root_data() const { return root; }
	PanoramaScriptHost *get_script_host() const { return script_host; }
	uint64_t get_focus_uid() const { return focus_uid; }
	uint64_t get_pointer_target_uid() const { return pointer_target_uid; }
	PanoramaPanelData *create_panel_data(const StringName &p_type, PanoramaPanelData *p_parent, const String &p_id);
	void delete_panel_data(PanoramaPanelData *p_panel);
	void delete_panel_deferred(uint64_t p_uid);
	PanoramaPanelData *find_panel_data(const String &p_id, PanoramaPanelData *p_from = nullptr) const;
	void query_data(const String &p_selector, PanoramaPanelData *p_from, LocalVector<PanoramaPanelData *> &r_out, String *r_error = nullptr) const;
	Ref<PanoramaPanel> make_handle(PanoramaPanelData *p_panel) const;

	void panel_set_text(PanoramaPanelData *p_panel, const String &p_text);
	String panel_get_display_text(const PanoramaPanelData *p_panel) const;
	void panel_set_class(PanoramaPanelData *p_panel, const StringName &p_class, bool p_enabled);
	void panel_set_inline_style(PanoramaPanelData *p_panel, const String &p_property, const String &p_value);
	String panel_get_inline_style(const PanoramaPanelData *p_panel, const String &p_property) const;
	void panel_set_attribute(PanoramaPanelData *p_panel, const String &p_name, const String &p_value);
	void panel_set_visible(PanoramaPanelData *p_panel, bool p_visible);
	void panel_set_enabled(PanoramaPanelData *p_panel, bool p_enabled);
	void panel_set_selected(PanoramaPanelData *p_panel, bool p_selected, bool p_fire_events);
	void panel_set_value(PanoramaPanelData *p_panel, double p_value, bool p_fire_events);
	void panel_set_dialog_variable(PanoramaPanelData *p_panel, const String &p_name, const Variant &p_value);
	void panel_set_image(PanoramaPanelData *p_panel, const String &p_path);
	void panel_set_focus(PanoramaPanelData *p_panel);
	void panel_set_scroll(PanoramaPanelData *p_panel, const Vector2 &p_offset);
	void panel_select_option(PanoramaPanelData *p_dropdown, const String &p_option_id, bool p_fire_events);
	bool panel_load_layout(PanoramaPanelData *p_panel, const String &p_path);
	bool panel_load_snippet(PanoramaPanelData *p_panel, const String &p_name);
	bool panel_matches(PanoramaPanelData *p_panel, const String &p_selector);
	void panel_set_inner_html(PanoramaPanelData *p_panel, const String &p_html);
	PanoramaPanelData *panel_create_element(const String &p_tag, const Vector<Pair<String, String>> &p_attributes, PanoramaPanelData *p_parent);
	void panel_set_parent(PanoramaPanelData *p_panel, PanoramaPanelData *p_parent);
	void panel_move_child(PanoramaPanelData *p_parent, PanoramaPanelData *p_child, int p_index);
	Dictionary panel_to_dict(const PanoramaPanelData *p_panel, bool p_styles, int p_depth = 0) const;
	Rect2 panel_get_view_rect(const PanoramaPanelData *p_panel) const;
	PanoramaPanelData *get_context_panel(PanoramaPanelData *p_panel) const;

	bool activate_panel(PanoramaPanelData *p_panel);
	bool fire_panel_event(PanoramaPanelData *p_panel, const String &p_event, const Array &p_args = Array());
	bool dispatch_event_internal(const String &p_event, PanoramaPanelData *p_panel, const Array &p_args);
	void report_error(const String &p_message, const String &p_file, int p_line, bool p_warning = false);
	void report_diagnostics(const PanoramaDiagnostics &p_diagnostics);
	void emit_js_event(const String &p_name, const Variant &p_data);
	void deliver_game_event(const String &p_name, const Variant &p_data);
	bool should_run_scripts() const;
	void set_run_scripts_in_editor(bool p_run) { run_scripts_in_editor = p_run; }
	double get_time() const { return time; }
	Vector<String> get_loaded_files() const;
	void ensure_updated();

	// Bound API.
	void set_layout(const String &p_path);
	String get_layout() const;
	void set_hot_reload(bool p_enabled);
	bool is_hot_reload_enabled() const;
	void set_design_size(const Vector2i &p_size);
	Vector2i get_design_size() const;

	Error load_layout(const String &p_path);
	void reload();
	void unload();
	Variant run_script(const String &p_source);
	Array query(const String &p_selector);
	Ref<PanoramaPanel> find_panel(const String &p_id);
	Ref<PanoramaPanel> get_root_panel();
	Dictionary dump_tree(bool p_include_computed_styles = false);
	void dispatch_event(const String &p_event, const String &p_panel_id, const Array &p_args = Array());
	void send_event(const String &p_name, const Variant &p_data);
	bool simulate_click(const String &p_panel_id);
	void simulate_key(int p_keycode, bool p_pressed);
	void simulate_text(const String &p_text);
	bool handle_input_event(const Ref<InputEvent> &p_event);
	void update_layout(const Vector2i &p_viewport_size = Vector2i());
	Ref<Image> render_to_image(const Vector2i &p_size);
	Array get_errors() const;
	void clear_errors();

	PanoramaView();
	~PanoramaView();
};
