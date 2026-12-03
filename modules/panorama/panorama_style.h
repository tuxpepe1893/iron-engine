/**************************************************************************/
/*  panorama_style.h                                                      */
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

// Panorama UI: CSS parsing, selectors, cascade data and computed styles.

#include "core/error/error_list.h"
#include "core/math/color.h"
#include "core/math/vector2.h"
#include "core/object/ref_counted.h"
#include "core/string/string_name.h"
#include "core/string/ustring.h"
#include "core/templates/hash_map.h"
#include "core/templates/local_vector.h"
#include "core/templates/vector.h"
#include "core/variant/array.h"
#include "core/variant/dictionary.h"
#include "core/variant/variant.h"

// A parse/runtime message with its source location.
struct PanoramaDiagnostic {
	String file;
	int line = 0;
	String message;
	bool warning = false;

	Dictionary to_dict() const;
};

typedef Vector<PanoramaDiagnostic> PanoramaDiagnostics;

enum PanoramaPseudoClass : uint32_t {
	PANORAMA_PSEUDO_HOVER = 1 << 0,
	PANORAMA_PSEUDO_ACTIVE = 1 << 1,
	PANORAMA_PSEUDO_FOCUS = 1 << 2,
	PANORAMA_PSEUDO_SELECTED = 1 << 3,
	PANORAMA_PSEUDO_DISABLED = 1 << 4,
	PANORAMA_PSEUDO_ENABLED = 1 << 5,
	PANORAMA_PSEUDO_DESCENDANTFOCUS = 1 << 6,
	PANORAMA_PSEUDO_FIRST_CHILD = 1 << 7,
	PANORAMA_PSEUDO_LAST_CHILD = 1 << 8,
	PANORAMA_PSEUDO_ROOT = 1 << 9,
	PANORAMA_PSEUDO_EMPTY = 1 << 10,
};

struct PanoramaLength {
	enum Type : uint8_t {
		AUTO, // Not specified: behaves like fit-children (or fills the screen for a view's root panel).
		PX,
		PERCENT,
		FIT_CHILDREN,
		FILL_PARENT_FLOW,
		HEIGHT_PERCENTAGE, // A width that is a percentage of the panel's own height.
		WIDTH_PERCENTAGE, // A height that is a percentage of the panel's own width.
		NONE, // max-width/max-height: no limit.
	};
	Type type = AUTO;
	float value = 0.0;

	PanoramaLength() {}
	PanoramaLength(Type p_type, float p_value = 0.0) :
			type(p_type), value(p_value) {}
	bool operator==(const PanoramaLength &p_other) const { return type == p_other.type && value == p_other.value; }
	bool operator!=(const PanoramaLength &p_other) const { return !(*this == p_other); }
	String to_string() const;
};

struct PanoramaGradient {
	bool valid = false;
	bool radial = false;
	Vector2 from; // Fractions of the panel size.
	Vector2 to;
	Vector<float> offsets;
	Vector<Color> colors;
	bool operator==(const PanoramaGradient &p_other) const;
};

struct PanoramaTransform {
	Vector2 translate;
	bool translate_percent_x = false;
	bool translate_percent_y = false;
	Vector2 scale = Vector2(1, 1);
	float rotation = 0.0; // Degrees, clockwise.
	bool operator==(const PanoramaTransform &p_other) const {
		return translate == p_other.translate && scale == p_other.scale && rotation == p_other.rotation && translate_percent_x == p_other.translate_percent_x && translate_percent_y == p_other.translate_percent_y;
	}
};

struct PanoramaTiming {
	enum Type : uint8_t {
		LINEAR,
		BEZIER,
		STEPS,
	};
	Type type = BEZIER;
	float x1 = 0.25, y1 = 0.1, x2 = 0.25, y2 = 1.0; // "ease"
	int steps = 1;
	bool step_start = false;

	float apply(float p_t) const;
};

struct PanoramaShadow {
	bool active = false;
	bool inset = false;
	bool fill = false;
	Color color = Color(0, 0, 0, 0.5);
	Vector2 offset;
	float blur = 0.0;
	float spread = 0.0;
	bool operator==(const PanoramaShadow &p_other) const {
		return active == p_other.active && inset == p_other.inset && fill == p_other.fill && color == p_other.color && offset == p_other.offset && blur == p_other.blur && spread == p_other.spread;
	}
};

enum PanoramaFlow : uint8_t {
	PANORAMA_FLOW_NONE,
	PANORAMA_FLOW_DOWN,
	PANORAMA_FLOW_RIGHT,
	PANORAMA_FLOW_UP,
	PANORAMA_FLOW_LEFT,
	PANORAMA_FLOW_DOWN_WRAP,
	PANORAMA_FLOW_RIGHT_WRAP,
};

enum PanoramaOverflow : uint8_t {
	PANORAMA_OVERFLOW_SQUISH,
	PANORAMA_OVERFLOW_NOCLIP,
	PANORAMA_OVERFLOW_CLIP,
	PANORAMA_OVERFLOW_SCROLL,
};

// CSS display, flex and positioning values, mapped onto Panorama's flow-based layout (see panorama_layout.cpp).
enum PanoramaDisplay : uint8_t {
	PANORAMA_DISPLAY_DEFAULT, // Panorama layout: whatever flow-children says (XML layouts).
	PANORAMA_DISPLAY_BLOCK,
	PANORAMA_DISPLAY_INLINE,
	PANORAMA_DISPLAY_INLINE_BLOCK,
	PANORAMA_DISPLAY_FLEX,
	PANORAMA_DISPLAY_INLINE_FLEX,
	PANORAMA_DISPLAY_NONE,
};

enum PanoramaAlign : int8_t {
	PANORAMA_ALIGN_AUTO = -1,
	PANORAMA_ALIGN_STRETCH = 0,
	PANORAMA_ALIGN_START,
	PANORAMA_ALIGN_CENTER,
	PANORAMA_ALIGN_END,
};

enum PanoramaJustify : uint8_t {
	PANORAMA_JUSTIFY_START,
	PANORAMA_JUSTIFY_CENTER,
	PANORAMA_JUSTIFY_END,
	PANORAMA_JUSTIFY_SPACE_BETWEEN,
	PANORAMA_JUSTIFY_SPACE_AROUND,
	PANORAMA_JUSTIFY_SPACE_EVENLY,
};

// CSS custom properties (--name) of a panel, shared between a panel and the descendants that do not set their own.
class PanoramaCustomProperties : public RefCounted {
	GDSOFTCLASS(PanoramaCustomProperties, RefCounted);

public:
	HashMap<String, String> values;
};

enum PanoramaSide {
	PANORAMA_TOP,
	PANORAMA_RIGHT,
	PANORAMA_BOTTOM,
	PANORAMA_LEFT,
};

struct PanoramaComputedStyle {
	PanoramaLength width, height;
	PanoramaLength min_width, min_height;
	PanoramaLength max_width = PanoramaLength(PanoramaLength::NONE), max_height = PanoramaLength(PanoramaLength::NONE);
	PanoramaLength margin[4] = { PanoramaLength(PanoramaLength::PX), PanoramaLength(PanoramaLength::PX), PanoramaLength(PanoramaLength::PX), PanoramaLength(PanoramaLength::PX) };
	PanoramaLength padding[4] = { PanoramaLength(PanoramaLength::PX), PanoramaLength(PanoramaLength::PX), PanoramaLength(PanoramaLength::PX), PanoramaLength(PanoramaLength::PX) };
	PanoramaLength x = PanoramaLength(PanoramaLength::PX), y = PanoramaLength(PanoramaLength::PX);
	PanoramaFlow flow = PANORAMA_FLOW_NONE;
	int horizontal_align = -1; // -1 unset (left), 0 left, 1 center, 2 right.
	int vertical_align = -1; // -1 unset (top), 0 top, 1 center, 2 bottom.

	Color background_color = Color(0, 0, 0, 0);
	PanoramaGradient background_gradient;
	String background_image;
	String background_size = "auto"; // auto | cover | contain | "<w> <h>"
	Vector2 background_position = Vector2(0.5, 0.5); // Fractions.
	bool background_repeat = false;

	float border_width[4] = { 0, 0, 0, 0 };
	Color border_color[4] = { Color(0, 0, 0, 0), Color(0, 0, 0, 0), Color(0, 0, 0, 0), Color(0, 0, 0, 0) };
	bool border_solid[4] = { false, false, false, false };
	PanoramaLength border_radius[4]; // top-left, top-right, bottom-right, bottom-left; AUTO = 0.

	// Inherited text properties.
	Color color = Color(1, 1, 1);
	String font_family; // Empty: the engine's default theme font.
	float font_size = 16.0;
	int font_weight = 400;
	bool font_italic = false;
	int text_align = 0; // 0 left, 1 center, 2 right, 3 justify.
	int text_transform = 0; // 0 none, 1 uppercase, 2 lowercase, 3 capitalize.
	float letter_spacing = 0.0;
	float line_height = 0.0; // 0 = normal.
	bool white_space_nowrap = false;
	// CSS layout (HTML layouts; DISPLAY_DEFAULT leaves Panorama's own layout alone).
	PanoramaDisplay display = PANORAMA_DISPLAY_DEFAULT;
	uint8_t flex_direction = 0; // 0 row, 1 row-reverse, 2 column, 3 column-reverse.
	bool flex_wrap = false;
	PanoramaJustify justify_content = PANORAMA_JUSTIFY_START;
	PanoramaAlign align_items = PANORAMA_ALIGN_STRETCH;
	PanoramaAlign align_self = PANORAMA_ALIGN_AUTO;
	float flex_grow = 0.0;
	float flex_shrink = 1.0;
	bool flex_basis_zero = false; // flex: 1 (a zero flex-basis).
	float row_gap = 0.0;
	float column_gap = 0.0;
	bool position_absolute = false; // position: absolute | fixed.
	PanoramaLength inset[4] = { PanoramaLength(PanoramaLength::AUTO), PanoramaLength(PanoramaLength::AUTO), PanoramaLength(PanoramaLength::AUTO), PanoramaLength(PanoramaLength::AUTO) }; // top, right, bottom, left.
	bool pointer_events_none = false;
	Ref<PanoramaCustomProperties> custom_properties; // Inherited.
	// Not inherited.
	int text_overflow = 0; // 0 clip, 1 ellipsis, 2 shrink.
	int text_decoration = 0; // 0 none, 1 underline, 2 line-through.

	float opacity = 1.0;
	bool visible = true; // visibility: collapse removes the panel from layout and rendering.
	PanoramaOverflow overflow_x = PANORAMA_OVERFLOW_SQUISH;
	PanoramaOverflow overflow_y = PANORAMA_OVERFLOW_SQUISH;
	int z_index = 0;
	PanoramaTransform transform;
	Vector2 transform_origin = Vector2(0.5, 0.5);
	Vector2 pre_transform_scale = Vector2(1, 1);
	Color wash_color = Color(1, 1, 1, 0);
	PanoramaShadow box_shadow;

	Vector<StringName> transition_property;
	Vector<float> transition_duration;
	Vector<PanoramaTiming> transition_timing;
	Vector<float> transition_delay;

	Vector<String> animation_name;
	Vector<float> animation_duration;
	Vector<PanoramaTiming> animation_timing;
	Vector<float> animation_iteration_count; // < 0: infinite.
	Vector<int> animation_direction; // 0 normal, 1 reverse, 2 alternate, 3 alternate-reverse.
	Vector<float> animation_delay;

	float ui_scale = 1.0;
	String sound;
	String sound_out;

	void inherit_from(const PanoramaComputedStyle &p_parent);
};

// Returns false and sets r_error when the value is not valid for the property.
bool panorama_apply_property(PanoramaComputedStyle &r_style, const StringName &p_property, const String &p_value, String *r_error = nullptr);
// Serializes one property of a computed style back to CSS text (used by dump_tree and get_computed_style).
String panorama_get_property_text(const PanoramaComputedStyle &p_style, const StringName &p_property);
Dictionary panorama_style_to_dict(const PanoramaComputedStyle &p_style);

// Animatable values as Variants (float, Color, Vector2, Array for transforms).
bool panorama_is_animatable(const StringName &p_property);
Variant panorama_get_anim_value(const PanoramaComputedStyle &p_style, const StringName &p_property);
void panorama_set_anim_value(PanoramaComputedStyle &r_style, const StringName &p_property, const Variant &p_value);
Variant panorama_interpolate(const Variant &p_from, const Variant &p_to, float p_t);

// Value helpers, also used by the view (attributes) and tests.
bool panorama_parse_color(const String &p_text, Color &r_color);
bool panorama_parse_length(const String &p_text, PanoramaLength &r_length, bool p_allow_special = true);
bool panorama_parse_time(const String &p_text, float &r_seconds);
bool panorama_parse_timing(const String &p_text, PanoramaTiming &r_timing);
bool panorama_parse_gradient(const String &p_text, PanoramaGradient &r_gradient);
Vector<String> panorama_split_values(const String &p_text, char32_t p_separator = ' ');
String panorama_css_url(const String &p_value); // url("x") -> x

struct PanoramaPropertyInfo {
	const char *name;
	const char *syntax;
	const char *description;
	bool inherited;
	bool animatable;
};
const PanoramaPropertyInfo *panorama_get_property_table(int &r_count);
bool panorama_is_known_property(const StringName &p_property);
// CSS properties that are accepted and ignored without a warning (cursor, user-select, ...).
bool panorama_is_ignored_property(const String &p_property);
bool panorama_is_inherited_property(const StringName &p_property);

struct PanoramaAttributeSelector {
	enum Op : uint8_t {
		EXISTS,
		EQUALS,
		PREFIX, // ^=
		SUFFIX, // $=
		CONTAINS, // *=
		WORD, // ~=
	};
	String name;
	String value;
	Op op = EXISTS;
};

struct PanoramaSimpleSelector {
	StringName type; // Empty: any type. Matches the Panorama type or, in HTML layouts, the HTML tag.
	StringName id;
	LocalVector<StringName> classes;
	LocalVector<PanoramaAttributeSelector> attributes;
	uint32_t pseudo = 0;
	bool never_matches = false; // Unsupported pseudo-class.
};

struct PanoramaSelector {
	LocalVector<PanoramaSimpleSelector> parts; // Left to right.
	LocalVector<uint8_t> combinators; // Between parts[i] and parts[i + 1]: 0 descendant, 1 child, 2 adjacent sibling (+), 3 general sibling (~).
	uint32_t specificity = 0;
	String text;
};

struct PanoramaDeclaration {
	StringName property; // A CSS property or a custom property ("--name").
	String value;
	int line = 0;
	bool has_var = false; // The value uses var(): it is substituted and validated when the style is computed.
	bool is_custom = false; // A custom property (--name).
};

struct PanoramaRule {
	LocalVector<PanoramaSelector> selectors;
	Vector<PanoramaDeclaration> declarations;
	int line = 0;
};

struct PanoramaKeyframe {
	float offset = 0.0;
	Vector<PanoramaDeclaration> declarations;
};

struct PanoramaKeyframes {
	String name;
	Vector<PanoramaKeyframe> frames; // Sorted by offset.
};

class PanoramaStyleSheet : public RefCounted {
	GDSOFTCLASS(PanoramaStyleSheet, RefCounted);

public:
	String path;
	Vector<PanoramaRule> rules;
	HashMap<String, PanoramaKeyframes> keyframes;
	HashMap<String, String> defines;
	PanoramaDiagnostics diagnostics;
	Vector<String> files; // This file and every @import, for hot reload and export.

	// Parses CSS text. @import is resolved through FileAccess relative to p_path.
	static Ref<PanoramaStyleSheet> parse(const String &p_source, const String &p_path, int p_depth = 0);
	static Ref<PanoramaStyleSheet> load(const String &p_path);

	// Parses "prop: value; prop2: value2" (inline style), expanding shorthands.
	static Vector<PanoramaDeclaration> parse_declarations(const String &p_text, const String &p_file, int p_line, PanoramaDiagnostics *r_diagnostics, const HashMap<String, String> *p_defines = nullptr);
	// Expands shorthand properties (margin, padding, border, transition, ...) into longhands.
	static void expand_declaration(const StringName &p_property, const String &p_value, int p_line, Vector<PanoramaDeclaration> &r_out, const String &p_file, PanoramaDiagnostics *r_diagnostics);
	static bool parse_selector(const String &p_text, PanoramaSelector &r_selector, String &r_error);

	// The built-in default styles for the standard panel types.
	static Ref<PanoramaStyleSheet> get_default_stylesheet();
	// The user agent styles for panels created from HTML (block/inline display, headings, buttons, ...).
	static Ref<PanoramaStyleSheet> get_html_default_stylesheet();
	static void free_default_stylesheet();
};

String panorama_resolve_path(const String &p_path, const String &p_base_file);

// Reads layout, style and script files; also reads the embedded menu kit (panorama://menu_kit/...), which
// prefers res://ui/menus/<file> when the project has it.
String panorama_read_text(const String &p_path, Error *r_error = nullptr);
bool panorama_file_exists(const String &p_path);
uint64_t panorama_file_modified_time(const String &p_path);

// Replaces var(--name, fallback) in p_value using p_custom (which may be null). Returns false when a variable
// has neither a value nor a fallback.
bool panorama_substitute_vars(const String &p_value, const PanoramaCustomProperties *p_custom, String &r_result);
// Applies a declaration that uses var() or a custom property to a style: expands shorthands and applies every longhand.
void panorama_apply_declaration(PanoramaComputedStyle &r_style, const PanoramaDeclaration &p_declaration, const PanoramaCustomProperties *p_custom);
