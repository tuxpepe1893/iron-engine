// Texture tool extras for the mapping editor: the hotspot rectangle editor, the Fast Texture Tool
// and the material palette.
//
// Ported from s&box, Facepunch/sbox-public game/addons/tools/Code/Editor/RectEditor/ (Window.cs,
// RectView.cs, FastTextureWindow.cs, FastTextureSettings.cs, MeshRectangle.cs, RectAssetData.cs)
// and game/addons/tools/Code/Scene/Mesh/Widgets/ (MaterialPaletteWidget.cs, ActiveMaterialWidget.cs).
// Copyright (c) 2025 Facepunch Studios Ltd. MIT license, see COPYRIGHT.txt.

#include "mapping_texture_tools.h"

#include "core/io/resource_loader.h"
#include "core/object/callable_mp.h"
#include "core/object/class_db.h"
#include "editor/docks/filesystem_dock.h"
#include "editor/editor_string_names.h"
#include "editor/editor_undo_redo_manager.h"
#include "editor/inspector/editor_resource_preview.h"
#include "editor/scene/3d/mapping/mapping_editor_plugin.h"
#include "editor/settings/editor_settings.h"
#include "editor/themes/editor_scale.h"
#include "scene/gui/button.h"
#include "scene/gui/check_box.h"
#include "scene/gui/grid_container.h"
#include "scene/gui/label.h"
#include "scene/gui/line_edit.h"
#include "scene/gui/menu_button.h"
#include "scene/gui/option_button.h"
#include "scene/gui/popup_menu.h"
#include "scene/gui/spin_box.h"
#include "scene/resources/material.h"

// Rectangles and the UV island are edit data, drawn in the same fixed colors as the viewport
// overlays (see mapping_editor_plugin.cpp).
static const Color COLOR_RECT = Color(0.45, 0.75, 1.0, 0.9);
static const Color COLOR_RECT_FILL = Color(0.45, 0.75, 1.0, 0.12);
static const Color COLOR_RECT_SELECTED = Color(1.0, 0.62, 0.12);
static const Color COLOR_RECT_SELECTED_FILL = Color(1.0, 0.55, 0.1, 0.22);
static const Color COLOR_ISLAND = Color(1.0, 1.0, 0.4, 0.95);

Ref<Texture2D> mapping_material_texture(const Ref<Material> &p_material) {
	Ref<BaseMaterial3D> base = p_material;
	if (base.is_valid()) {
		return base->get_texture(BaseMaterial3D::TEXTURE_ALBEDO);
	}
	if (p_material.is_null()) {
		return Ref<Texture2D>();
	}
	// Shader materials: a parameter named like an albedo map, else the first texture parameter.
	List<PropertyInfo> props;
	p_material->get_property_list(&props);
	Ref<Texture2D> first;
	for (const PropertyInfo &pi : props) {
		if (!pi.name.begins_with("shader_parameter/")) {
			continue;
		}
		Ref<Texture2D> tex = p_material->get(pi.name);
		if (tex.is_null()) {
			continue;
		}
		String name = pi.name.to_lower();
		if (name.contains("albedo") || name.contains("diffuse") || name.contains("base_color") || name.contains("main")) {
			return tex;
		}
		if (first.is_null()) {
			first = tex;
		}
	}
	return first;
}

// ---------------------------------------------------------------------------
// MappingRectView

MappingRectView::MappingRectView() {
	set_focus_mode(FOCUS_ALL);
	set_clip_contents(true);
	set_custom_minimum_size(Size2(360, 360) * EDSCALE);
	set_v_size_flags(SIZE_EXPAND_FILL);
	set_h_size_flags(SIZE_EXPAND_FILL);
}

void MappingRectView::_bind_methods() {
	ADD_SIGNAL(MethodInfo("rects_changed"));
	ADD_SIGNAL(MethodInfo("selection_changed"));
	ADD_SIGNAL(MethodInfo("target_changed"));
}

void MappingRectView::set_texture(const Ref<Texture2D> &p_texture) {
	texture = p_texture;
	texture_size = Vector2(PolygonMesh::DEFAULT_TEXTURE_SIZE, PolygonMesh::DEFAULT_TEXTURE_SIZE);
	if (texture.is_valid() && texture->get_width() > 0 && texture->get_height() > 0) {
		texture_size = Vector2(texture->get_width(), texture->get_height());
	}
	queue_redraw();
}

void MappingRectView::set_rects(const Vector<Rect2> &p_rects) {
	rects = p_rects;
	selected = -1;
	queue_redraw();
}

void MappingRectView::delete_selected() {
	if (selected < 0 || selected >= rects.size()) {
		return;
	}
	rects.remove_at(selected);
	selected = -1;
	emit_signal(SNAME("rects_changed"));
	emit_signal(SNAME("selection_changed"));
	queue_redraw();
}

void MappingRectView::set_target(const Rect2 &p_target) {
	target = p_target.abs();
	queue_redraw();
}

void MappingRectView::set_island(const Vector<Vector<Vector2>> &p_island) {
	island = p_island;
	queue_redraw();
}

void MappingRectView::set_snap(int p_texels) {
	snap_texels = MAX(0, p_texels);
}

Rect2 MappingRectView::get_view_rect() const {
	const real_t margin = 8 * EDSCALE;
	Size2 available = get_size() - Size2(margin, margin) * 2;
	if (available.x <= 0 || available.y <= 0) {
		return Rect2(margin, margin, 1, 1);
	}
	real_t aspect = texture_size.x / MAX(texture_size.y, real_t(1));
	Size2 size = available;
	if (available.x / available.y > aspect) {
		size.x = available.y * aspect;
	} else {
		size.y = available.x / aspect;
	}
	return Rect2(Vector2(margin, margin) + (available - size) * 0.5, size);
}

Vector2 MappingRectView::uv_to_view(const Vector2 &p_uv) const {
	Rect2 r = get_view_rect();
	return r.position + p_uv * r.size;
}

Vector2 MappingRectView::view_to_uv(const Vector2 &p_point) const {
	Rect2 r = get_view_rect();
	return (p_point - r.position) / r.size;
}

// Rectangles snap to a texel grid (s&box RectView grid snapping).
Vector2 MappingRectView::snap_uv(const Vector2 &p_uv) const {
	Vector2 uv = p_uv.clamp(Vector2(), Vector2(1, 1));
	if (snap_texels <= 0) {
		return uv;
	}
	Vector2 step = Vector2(snap_texels, snap_texels) / texture_size;
	return (uv / step).round() * step;
}

int MappingRectView::rect_at(const Vector2 &p_uv) const {
	// Later rectangles are drawn on top, so they win.
	for (int i = rects.size() - 1; i >= 0; i--) {
		if (rects[i].has_point(p_uv)) {
			return i;
		}
	}
	return -1;
}

void MappingRectView::gui_input(const Ref<InputEvent> &p_event) {
	Ref<InputEventMouseButton> mb = p_event;
	if (mb.is_valid()) {
		Vector2 uv = view_to_uv(mb->get_position());
		if (mb->get_button_index() == MouseButton::LEFT && mb->is_pressed()) {
			grab_focus();
			drag_moved = false;
			int hit = rect_at(uv);
			if (mode == MODE_EDIT_RECTS && hit >= 0) {
				selected = hit;
				drag = DRAG_MOVE;
				drag_from = uv;
				drag_start_rect = rects[hit];
			} else {
				if (mode == MODE_EDIT_RECTS) {
					selected = -1;
				}
				drag = DRAG_CREATE;
				drag_from = snap_uv(uv);
				drag_to = drag_from;
			}
			emit_signal(SNAME("selection_changed"));
			queue_redraw();
			accept_event();
		} else if (mb->get_button_index() == MouseButton::LEFT && !mb->is_pressed() && drag != DRAG_NONE) {
			if (drag == DRAG_CREATE) {
				Rect2 r = Rect2(drag_from, drag_to - drag_from).abs();
				bool valid = r.size.x > real_t(1e-4) && r.size.y > real_t(1e-4);
				if (mode == MODE_EDIT_RECTS && valid) {
					rects.push_back(r);
					selected = rects.size() - 1;
					emit_signal(SNAME("rects_changed"));
					emit_signal(SNAME("selection_changed"));
				} else if (mode == MODE_PICK_RECT) {
					if (valid) {
						target = r;
						emit_signal(SNAME("target_changed"));
					} else {
						// A click picks the hotspot rectangle under it (s&box FastTextureWindow).
						int hit = rect_at(uv);
						if (hit >= 0) {
							target = rects[hit];
							emit_signal(SNAME("target_changed"));
						}
					}
				}
			} else if (drag == DRAG_MOVE && drag_moved) {
				emit_signal(SNAME("rects_changed"));
			}
			drag = DRAG_NONE;
			queue_redraw();
			accept_event();
		} else if (mb->get_button_index() == MouseButton::RIGHT && mb->is_pressed() && mode == MODE_EDIT_RECTS) {
			int hit = rect_at(uv);
			if (hit >= 0) {
				selected = hit;
				delete_selected();
			}
			accept_event();
		}
		return;
	}
	Ref<InputEventMouseMotion> mm = p_event;
	if (mm.is_valid() && drag != DRAG_NONE) {
		Vector2 uv = view_to_uv(mm->get_position());
		if (drag == DRAG_CREATE) {
			drag_to = snap_uv(uv);
		} else if (selected >= 0 && selected < rects.size()) {
			Vector2 size = drag_start_rect.size;
			Vector2 position = snap_uv(drag_start_rect.position + (uv - drag_from));
			position = position.clamp(Vector2(), (Vector2(1, 1) - size).max(Vector2()));
			rects.write[selected].position = position;
		}
		drag_moved = true;
		queue_redraw();
		accept_event();
		return;
	}
	Ref<InputEventKey> k = p_event;
	if (k.is_valid() && k->is_pressed() && mode == MODE_EDIT_RECTS && (k->get_keycode() == Key::KEY_DELETE || k->get_keycode() == Key::BACKSPACE)) {
		delete_selected();
		accept_event();
	}
}

void MappingRectView::_notification(int p_what) {
	if (p_what != NOTIFICATION_DRAW) {
		return;
	}
	Rect2 view = get_view_rect();
	draw_rect(Rect2(Vector2(), get_size()), get_theme_color(SNAME("dark_color_2"), EditorStringName(Editor)));
	if (texture.is_valid()) {
		draw_texture_rect(texture, view, false);
	} else {
		draw_rect(view, get_theme_color(SNAME("dark_color_3"), EditorStringName(Editor)));
		Ref<Font> font = get_theme_font(SceneStringName(font), SNAME("Label"));
		int font_size = get_theme_font_size(SceneStringName(font_size), SNAME("Label"));
		draw_string(font, view.position + Vector2(8, font_size + 8) * EDSCALE, TTR("The material has no albedo texture."), HORIZONTAL_ALIGNMENT_LEFT, view.size.x - 16 * EDSCALE, font_size, get_theme_color(SceneStringName(font_color), SNAME("Label")));
	}
	draw_rect(view, get_theme_color(SNAME("contrast_color_1"), EditorStringName(Editor)), false, 1);

	auto view_rect = [&](const Rect2 &p_uv_rect) {
		return Rect2(uv_to_view(p_uv_rect.position), p_uv_rect.size * view.size);
	};
	for (int i = 0; i < rects.size(); i++) {
		bool sel = mode == MODE_EDIT_RECTS && i == selected;
		Rect2 r = view_rect(rects[i]);
		Color fill = sel ? COLOR_RECT_SELECTED_FILL : COLOR_RECT_FILL;
		Color line = sel ? COLOR_RECT_SELECTED : COLOR_RECT;
		if (mode == MODE_PICK_RECT) {
			fill.a *= 0.5;
			line.a *= 0.5;
		}
		draw_rect(r, fill);
		draw_rect(r, line, false, (sel ? 2 : 1) * EDSCALE);
	}
	if (mode == MODE_PICK_RECT) {
		Rect2 r = view_rect(target);
		draw_rect(r, COLOR_RECT_SELECTED_FILL);
		draw_rect(r, COLOR_RECT_SELECTED, false, 2 * EDSCALE);
		for (const Vector<Vector2> &outline : island) {
			for (int i = 0; i < outline.size(); i++) {
				draw_line(uv_to_view(outline[i]), uv_to_view(outline[(i + 1) % outline.size()]), COLOR_ISLAND, 1 * EDSCALE, true);
			}
		}
	}
	if (drag == DRAG_CREATE) {
		Rect2 r = view_rect(Rect2(drag_from, drag_to - drag_from).abs());
		draw_rect(r, COLOR_RECT_SELECTED, false, 1 * EDSCALE);
	}
}

// ---------------------------------------------------------------------------
// MappingHotspotEditor

static SpinBox *_labeled_spin(HBoxContainer *p_row, const String &p_label, const String &p_tooltip, double p_value, double p_min, double p_max) {
	Label *l = memnew(Label);
	l->set_text(p_label);
	p_row->add_child(l);
	SpinBox *s = memnew(SpinBox);
	s->set_min(p_min);
	s->set_max(p_max);
	s->set_step(1);
	s->set_value(p_value);
	s->set_accessibility_name(p_label);
	s->get_line_edit()->set_tooltip_text(p_tooltip);
	p_row->add_child(s);
	return s;
}

MappingHotspotEditor::MappingHotspotEditor() {
	set_title(TTR("Hotspot Rectangles"));
	set_ok_button_text(TTR("Save"));
	VBoxContainer *vb = memnew(VBoxContainer);
	add_child(vb);

	info = memnew(Label);
	info->set_autowrap_mode(TextServer::AUTOWRAP_WORD_SMART);
	vb->add_child(info);

	HBoxContainer *row = memnew(HBoxContainer);
	vb->add_child(row);
	snap = _labeled_spin(row, TTR("Snap"), TTR("Rectangle edges snap to this many texels. Zero turns snapping off."), 16, 0, 1024);
	snap->connect(SceneStringName(value_changed), callable_mp(this, &MappingHotspotEditor::_update_info).unbind(1));
	columns = _labeled_spin(row, TTR("Columns"), TTR("Columns of the grid that Fill Grid creates."), 4, 1, 64);
	rows = _labeled_spin(row, TTR("Rows"), TTR("Rows of the grid that Fill Grid creates."), 4, 1, 64);
	Button *fill = memnew(Button);
	fill->set_text(TTR("Fill Grid"));
	fill->set_tooltip_text(TTR("Replace the rectangles with a uniform grid."));
	fill->connect(SceneStringName(pressed), callable_mp(this, &MappingHotspotEditor::_fill_grid));
	row->add_child(fill);
	delete_button = memnew(Button);
	delete_button->set_text(TTR("Delete"));
	delete_button->set_tooltip_text(TTR("Delete the selected rectangle. Delete or right-click does the same."));
	row->add_child(delete_button);
	Button *clear = memnew(Button);
	clear->set_text(TTR("Clear"));
	clear->set_tooltip_text(TTR("Remove every rectangle."));
	clear->connect(SceneStringName(pressed), callable_mp(this, &MappingHotspotEditor::_clear));
	row->add_child(clear);

	view = memnew(MappingRectView);
	view->set_mode(MappingRectView::MODE_EDIT_RECTS);
	vb->add_child(view);
	delete_button->connect(SceneStringName(pressed), callable_mp(view, &MappingRectView::delete_selected));
	view->connect(SNAME("rects_changed"), callable_mp(this, &MappingHotspotEditor::_update_info));
	view->connect(SNAME("selection_changed"), callable_mp(this, &MappingHotspotEditor::_update_info));

	Label *help = memnew(Label);
	help->set_text(TTR("Drag on the texture to draw a rectangle. Click a rectangle to select it and drag to move it. Hotspot mapping picks the rectangle whose shape best fits each face."));
	help->set_autowrap_mode(TextServer::AUTOWRAP_WORD_SMART);
	vb->add_child(help);
}

void MappingHotspotEditor::edit(const Ref<Material> &p_material) {
	material = p_material;
	view->set_texture(mapping_material_texture(material));
	view->set_rects(PolygonMesh::get_material_hotspot_rects(material));
	view->set_snap(int(snap->get_value()));
	_update_info();
	popup_centered_clamped(Size2(760, 720) * EDSCALE, 0.9);
}

void MappingHotspotEditor::_update_info() {
	view->set_snap(int(snap->get_value()));
	String name = material.is_valid() ? (material->get_path().is_empty() ? material->get_name() : material->get_path().get_file()) : String();
	Vector2 tex_size = view->get_texture_size();
	info->set_text(vformat(TTR("%s (%d x %d texels): %d rectangles."), name.is_empty() ? TTR("Material") : name, int(tex_size.x), int(tex_size.y), view->get_rects().size()));
	delete_button->set_disabled(view->get_selected() < 0);
	get_ok_button()->set_disabled(material.is_null());
}

void MappingHotspotEditor::_fill_grid() {
	view->set_rects(PolygonMesh::make_hotspot_grid(int(columns->get_value()), int(rows->get_value())));
	_update_info();
}

void MappingHotspotEditor::_clear() {
	view->set_rects(Vector<Rect2>());
	_update_info();
}

void MappingHotspotEditor::_confirmed() {
	if (material.is_null()) {
		return;
	}
	const StringName meta = PolygonMesh::HOTSPOT_RECTS_META;
	Array rects;
	for (const Rect2 &r : view->get_rects()) {
		rects.push_back(r.abs());
	}
	EditorUndoRedoManager *ur = EditorUndoRedoManager::get_singleton();
	ur->create_action(TTR("Edit Hotspot Rectangles"));
	if (rects.is_empty()) {
		ur->add_do_method(material.ptr(), "remove_meta", meta);
	} else {
		ur->add_do_method(material.ptr(), "set_meta", meta, rects);
	}
	if (material->has_meta(meta)) {
		ur->add_undo_method(material.ptr(), "set_meta", meta, material->get_meta(meta));
	} else {
		ur->add_undo_method(material.ptr(), "remove_meta", meta);
	}
	ur->commit_action();
	// Saved with the scene, like a property edit in the inspector.
	material->set_edited(true);
}

// ---------------------------------------------------------------------------
// MappingFastTextureDialog

MappingFastTextureDialog::MappingFastTextureDialog() {
	set_title(TTR("Fast Texture Tool"));
	set_ok_button_text(TTR("Apply"));
	VBoxContainer *vb = memnew(VBoxContainer);
	add_child(vb);

	info = memnew(Label);
	info->set_autowrap_mode(TextServer::AUTOWRAP_WORD_SMART);
	vb->add_child(info);

	HBoxContainer *row = memnew(HBoxContainer);
	vb->add_child(row);
	Label *l = memnew(Label);
	l->set_text(TTR("Mapping"));
	row->add_child(l);
	mapping = memnew(OptionButton);
	mapping->set_accessibility_name(TTRC("Mapping"));
	mapping->add_item(TTR("Unwrap Square"));
	mapping->set_item_tooltip(0, TTR("Unfold the faces into a grid-like layout; curved strips come out straight."));
	mapping->add_item(TTR("Unwrap Conforming"));
	mapping->set_item_tooltip(1, TTR("Unfold the faces keeping their shapes and angles."));
	mapping->add_item(TTR("Planar (View)"));
	mapping->set_item_tooltip(2, TTR("Project the faces from the 3D view."));
	mapping->add_item(TTR("Use Existing"));
	mapping->set_item_tooltip(3, TTR("Keep the current layout and fit it into the rectangle."));
	mapping->connect(SceneStringName(item_selected), callable_mp(this, &MappingFastTextureDialog::_changed_index));
	row->add_child(mapping);
	align_v = memnew(CheckBox);
	align_v->set_text(TTR("Along V"));
	align_v->set_tooltip_text(TTR("Turn the layout a quarter turn."));
	align_v->connect(SceneStringName(toggled), callable_mp(this, &MappingFastTextureDialog::_changed_toggle));
	row->add_child(align_v);
	flip_h = memnew(CheckBox);
	flip_h->set_text(TTR("Flip H"));
	flip_h->set_tooltip_text(TTR("Mirror the layout horizontally."));
	flip_h->connect(SceneStringName(toggled), callable_mp(this, &MappingFastTextureDialog::_changed_toggle));
	row->add_child(flip_h);
	flip_v = memnew(CheckBox);
	flip_v->set_text(TTR("Flip V"));
	flip_v->set_tooltip_text(TTR("Mirror the layout vertically."));
	flip_v->connect(SceneStringName(toggled), callable_mp(this, &MappingFastTextureDialog::_changed_toggle));
	row->add_child(flip_v);

	row = memnew(HBoxContainer);
	vb->add_child(row);
	repeat_u = _labeled_spin(row, TTR("Repeat U"), TTR("Times the texture repeats across the rectangle. Zero keeps texels square."), 1, 0, 1000);
	repeat_u->set_step(0.25);
	repeat_u->connect(SceneStringName(value_changed), callable_mp(this, &MappingFastTextureDialog::_changed_value));
	repeat_v = _labeled_spin(row, TTR("Repeat V"), TTR("Times the texture repeats down the rectangle. Zero keeps texels square."), 1, 0, 1000);
	repeat_v->set_step(0.25);
	repeat_v->connect(SceneStringName(value_changed), callable_mp(this, &MappingFastTextureDialog::_changed_value));
	snap = _labeled_spin(row, TTR("Snap"), TTR("The rectangle snaps to this many texels. Zero turns snapping off."), 16, 0, 1024);
	snap->connect(SceneStringName(value_changed), callable_mp(this, &MappingFastTextureDialog::_changed_value));
	Button *reset = memnew(Button);
	reset->set_text(TTR("Whole Texture"));
	reset->set_tooltip_text(TTR("Target the whole texture."));
	reset->connect(SceneStringName(pressed), callable_mp(this, &MappingFastTextureDialog::_reset_rect));
	row->add_child(reset);

	view = memnew(MappingRectView);
	view->set_mode(MappingRectView::MODE_PICK_RECT);
	view->connect(SNAME("target_changed"), callable_mp(this, &MappingFastTextureDialog::update_preview));
	vb->add_child(view);

	Label *help = memnew(Label);
	help->set_text(TTR("Drag on the texture to choose the rectangle the selected faces fill, or click one of the material's hotspot rectangles. The yellow outline shows the result."));
	help->set_autowrap_mode(TextServer::AUTOWRAP_WORD_SMART);
	vb->add_child(help);
}

PolygonMesh::FastTextureMapping MappingFastTextureDialog::get_mapping() const {
	return PolygonMesh::FastTextureMapping(mapping->get_selected());
}

Vector2 MappingFastTextureDialog::get_repeat() const {
	return Vector2(repeat_u->get_value(), repeat_v->get_value());
}

int MappingFastTextureDialog::get_flags() const {
	int fast_flags = 0;
	fast_flags |= align_v->is_pressed() ? PolygonMesh::FAST_TEXTURE_ALIGN_V : 0;
	fast_flags |= flip_h->is_pressed() ? PolygonMesh::FAST_TEXTURE_FLIP_HORIZONTAL : 0;
	fast_flags |= flip_v->is_pressed() ? PolygonMesh::FAST_TEXTURE_FLIP_VERTICAL : 0;
	return fast_flags;
}

void MappingFastTextureDialog::open(MappingEditorPlugin *p_editor) {
	editor = p_editor;
	Ref<Material> material = editor->get_fast_texture_material();
	view->set_texture(mapping_material_texture(material));
	view->set_rects(editor->get_hotspot_rects(material));
	update_preview();
	popup_centered_clamped(Size2(760, 760) * EDSCALE, 0.9);
}

void MappingFastTextureDialog::update_preview() {
	if (!editor) {
		return;
	}
	view->set_snap(int(snap->get_value()));
	Vector<Vector<Vector2>> island = editor->preview_fast_texture(view->get_target(), get_mapping(), get_flags(), get_repeat());
	view->set_island(island);
	Rect2 t = view->get_target();
	Vector2 tex_size = view->get_texture_size();
	info->set_text(vformat(TTR("%d faces into the rectangle at %d, %d (%d x %d texels)."), island.size(), int(Math::round(t.position.x * tex_size.x)), int(Math::round(t.position.y * tex_size.y)), int(Math::round(t.size.x * tex_size.x)), int(Math::round(t.size.y * tex_size.y))));
	get_ok_button()->set_disabled(island.is_empty());
}

void MappingFastTextureDialog::_reset_rect() {
	view->set_target(Rect2(0, 0, 1, 1));
	update_preview();
}

void MappingFastTextureDialog::_confirmed() {
	if (editor) {
		editor->apply_fast_texture(view->get_target(), get_mapping(), get_flags(), get_repeat());
	}
}

// ---------------------------------------------------------------------------
// MappingMaterialPalette

enum {
	SLOT_MENU_SET_ACTIVE,
	SLOT_MENU_SHOW_IN_FILESYSTEM,
	SLOT_MENU_CLEAR,
	PALETTE_MENU_NEW,
	PALETTE_MENU_DUPLICATE,
	PALETTE_MENU_RENAME,
	PALETTE_MENU_DELETE,
};

MappingMaterialPalette::MappingMaterialPalette(MappingEditorPlugin *p_editor) {
	editor = p_editor;
	HBoxContainer *top = memnew(HBoxContainer);
	add_child(top);
	palette_list = memnew(OptionButton);
	palette_list->set_h_size_flags(SIZE_EXPAND_FILL);
	palette_list->set_clip_text(true);
	palette_list->set_accessibility_name(TTRC("Material Palette"));
	palette_list->set_tooltip_text(TTR("Material palette. Click a slot to make its material active, Ctrl+click to also apply it. Click an empty slot to store the active material."));
	palette_list->connect(SceneStringName(item_selected), callable_mp(this, &MappingMaterialPalette::_palette_selected));
	top->add_child(palette_list);
	palette_menu = memnew(MenuButton);
	palette_menu->set_text("...");
	palette_menu->set_flat(false);
	palette_menu->set_accessibility_name(TTRC("Palette Options"));
	palette_menu->set_tooltip_text(TTR("Create, duplicate, rename or delete palettes."));
	PopupMenu *pm = palette_menu->get_popup();
	pm->add_item(TTR("New Palette..."), PALETTE_MENU_NEW);
	pm->add_item(TTR("Duplicate Palette"), PALETTE_MENU_DUPLICATE);
	pm->add_item(TTR("Rename Palette..."), PALETTE_MENU_RENAME);
	pm->add_item(TTR("Delete Palette"), PALETTE_MENU_DELETE);
	pm->connect(SceneStringName(id_pressed), callable_mp(this, &MappingMaterialPalette::_palette_menu_id));
	top->add_child(palette_menu);

	GridContainer *grid = memnew(GridContainer);
	grid->set_columns(6);
	add_child(grid);
	for (int i = 0; i < SLOT_COUNT; i++) {
		Button *b = memnew(Button);
		b->set_custom_minimum_size(Size2(36, 36) * EDSCALE);
		b->set_expand_icon(true);
		b->set_icon_alignment(HORIZONTAL_ALIGNMENT_CENTER);
		b->set_accessibility_name(vformat(TTR("Palette Slot %d"), i + 1));
		b->connect(SceneStringName(gui_input), callable_mp(this, &MappingMaterialPalette::_slot_input).bind(i));
		b->set_drag_forwarding(Callable(), callable_mp(this, &MappingMaterialPalette::_can_drop).bind(i), callable_mp(this, &MappingMaterialPalette::_drop).bind(i));
		grid->add_child(b);
		slots[i] = b;
	}

	slot_menu = memnew(PopupMenu);
	slot_menu->add_item(TTR("Store Active Material"), SLOT_MENU_SET_ACTIVE);
	slot_menu->add_item(TTR("Show in FileSystem"), SLOT_MENU_SHOW_IN_FILESYSTEM);
	slot_menu->add_separator();
	slot_menu->add_item(TTR("Clear"), SLOT_MENU_CLEAR);
	slot_menu->connect(SceneStringName(id_pressed), callable_mp(this, &MappingMaterialPalette::_slot_menu_id));
	add_child(slot_menu);

	name_dialog = memnew(ConfirmationDialog);
	name_dialog->set_title(TTR("Palette Name"));
	name_edit = memnew(LineEdit);
	name_edit->set_accessibility_name(TTRC("Palette Name"));
	name_dialog->add_child(name_edit);
	name_dialog->register_text_enter(name_edit);
	name_dialog->connect(SceneStringName(confirmed), callable_mp(this, &MappingMaterialPalette::_name_confirmed));
	add_child(name_dialog);

	active_palette = "Default";
	palette_names.push_back(active_palette);
	get_active_slots();
	_update_list();
	_update_slots();
}

Vector<Ref<Material>> &MappingMaterialPalette::get_active_slots() {
	Vector<Ref<Material>> &s = palettes[active_palette];
	s.resize(SLOT_COUNT);
	return s;
}

void MappingMaterialPalette::_notification(int p_what) {
	if (p_what == NOTIFICATION_ENTER_TREE && !loaded) {
		loaded = true;
		_load();
	}
}

// s&box keeps palettes in ProjectCookie; Iron keeps them in the project's editor metadata.
void MappingMaterialPalette::_load() {
	EditorSettings *es = EditorSettings::get_singleton();
	if (!es) {
		return;
	}
	Dictionary saved = es->get_project_metadata("mapping", "material_palettes", Dictionary());
	Array order = es->get_project_metadata("mapping", "material_palette_order", Array());
	if (saved.is_empty()) {
		return;
	}
	palette_names.clear();
	palettes.clear();
	for (int i = 0; i < order.size(); i++) {
		String name = order[i];
		if (saved.has(name) && !palette_names.has(name)) {
			palette_names.push_back(name);
		}
	}
	for (const KeyValue<Variant, Variant> &kv : saved) {
		if (!palette_names.has(kv.key)) {
			palette_names.push_back(kv.key);
		}
	}
	for (const String &name : palette_names) {
		PackedStringArray paths = saved[name];
		Vector<Ref<Material>> mats;
		mats.resize(SLOT_COUNT);
		for (int i = 0; i < MIN(paths.size(), SLOT_COUNT); i++) {
			if (!paths[i].is_empty() && ResourceLoader::exists(paths[i])) {
				mats.write[i] = ResourceLoader::load(paths[i]);
			}
		}
		palettes[name] = mats;
	}
	String active = es->get_project_metadata("mapping", "material_palette", String());
	active_palette = palette_names.has(active) ? active : palette_names[0];
	_update_list();
	_update_slots();
}

void MappingMaterialPalette::_save() {
	EditorSettings *es = EditorSettings::get_singleton();
	if (!es) {
		return;
	}
	Dictionary saved;
	Array order;
	for (const String &name : palette_names) {
		PackedStringArray paths;
		const Vector<Ref<Material>> *mats = palettes.getptr(name);
		for (int i = 0; i < SLOT_COUNT; i++) {
			Ref<Material> m = mats && i < mats->size() ? (*mats)[i] : Ref<Material>();
			// Built-in materials have no path to save; they stay for the session.
			paths.push_back(m.is_valid() && m->get_path().begins_with("res://") && !m->get_path().contains("::") ? m->get_path() : String());
		}
		saved[name] = paths;
		order.push_back(name);
	}
	es->set_project_metadata("mapping", "material_palettes", saved);
	es->set_project_metadata("mapping", "material_palette_order", order);
	es->set_project_metadata("mapping", "material_palette", active_palette);
}

void MappingMaterialPalette::_update_list() {
	palette_list->clear();
	for (int i = 0; i < palette_names.size(); i++) {
		palette_list->add_item(palette_names[i]);
		if (palette_names[i] == active_palette) {
			palette_list->select(i);
		}
	}
	palette_menu->get_popup()->set_item_disabled(palette_menu->get_popup()->get_item_index(PALETTE_MENU_DELETE), palette_names.size() < 2);
}

void MappingMaterialPalette::_update_slots() {
	const Vector<Ref<Material>> &mats = get_active_slots();
	for (int i = 0; i < SLOT_COUNT; i++) {
		Ref<Material> m = mats[i];
		slots[i]->set_button_icon(Ref<Texture2D>());
		if (m.is_null()) {
			slots[i]->set_tooltip_text(TTR("Empty slot. Click to store the active material, or drop a material here."));
			continue;
		}
		String name = m->get_path().is_empty() ? m->get_name() : m->get_path();
		slots[i]->set_tooltip_text(vformat(TTR("%s\nClick to make it active, Ctrl+click to apply it."), name.is_empty() ? m->get_class() : name));
		if (EditorResourcePreview::get_singleton()) {
			EditorResourcePreview::get_singleton()->queue_edited_resource_preview(m, callable_mp(this, &MappingMaterialPalette::_preview_ready).bind(i));
		}
	}
}

void MappingMaterialPalette::_preview_ready(const String &p_path, const Ref<Texture2D> &p_preview, const Ref<Texture2D> &p_small_preview, int p_slot) {
	if (p_slot >= 0 && p_slot < SLOT_COUNT && p_preview.is_valid()) {
		slots[p_slot]->set_button_icon(p_preview);
	}
}

void MappingMaterialPalette::set_slot(int p_slot, const Ref<Material> &p_material) {
	ERR_FAIL_INDEX(p_slot, SLOT_COUNT);
	get_active_slots().write[p_slot] = p_material;
	_update_slots();
	_save();
}

Ref<Material> MappingMaterialPalette::get_slot(int p_slot) const {
	ERR_FAIL_INDEX_V(p_slot, SLOT_COUNT, Ref<Material>());
	const Vector<Ref<Material>> *mats = palettes.getptr(active_palette);
	return mats && p_slot < mats->size() ? (*mats)[p_slot] : Ref<Material>();
}

// s&box PaletteMaterialSlotWidget.OnMouseClick: a filled slot makes its material active, an empty
// slot takes the active material.
void MappingMaterialPalette::click_slot(int p_slot, bool p_apply) {
	Ref<Material> m = get_slot(p_slot);
	if (!editor) {
		return;
	}
	if (m.is_null()) {
		Ref<Material> active = editor->get_active_material();
		if (active.is_valid()) {
			set_slot(p_slot, active);
		}
		return;
	}
	editor->set_active_material(m);
	if (p_apply) {
		editor->run_operation(MappingEditorPlugin::OP_TEXTURE_APPLY);
	}
}

void MappingMaterialPalette::_slot_input(const Ref<InputEvent> &p_event, int p_slot) {
	Ref<InputEventMouseButton> mb = p_event;
	if (mb.is_null() || !mb->is_pressed()) {
		return;
	}
	if (mb->get_button_index() == MouseButton::LEFT) {
		click_slot(p_slot, mb->is_command_or_control_pressed() || mb->is_double_click());
		slots[p_slot]->accept_event();
	} else if (mb->get_button_index() == MouseButton::RIGHT) {
		menu_slot = p_slot;
		bool has = get_slot(p_slot).is_valid();
		slot_menu->set_item_disabled(slot_menu->get_item_index(SLOT_MENU_SHOW_IN_FILESYSTEM), !has || get_slot(p_slot)->get_path().is_empty());
		slot_menu->set_item_disabled(slot_menu->get_item_index(SLOT_MENU_CLEAR), !has);
		slot_menu->set_position(slots[p_slot]->get_screen_position() + mb->get_position());
		slot_menu->reset_size();
		slot_menu->popup();
		slots[p_slot]->accept_event();
	}
}

void MappingMaterialPalette::_slot_menu_id(int p_id) {
	if (menu_slot < 0) {
		return;
	}
	switch (p_id) {
		case SLOT_MENU_SET_ACTIVE:
			if (editor && editor->get_active_material().is_valid()) {
				set_slot(menu_slot, editor->get_active_material());
			}
			break;
		case SLOT_MENU_SHOW_IN_FILESYSTEM: {
			Ref<Material> m = get_slot(menu_slot);
			if (m.is_valid() && FileSystemDock::get_singleton()) {
				FileSystemDock::get_singleton()->navigate_to_path(m->get_path());
			}
		} break;
		case SLOT_MENU_CLEAR:
			set_slot(menu_slot, Ref<Material>());
			break;
	}
}

Ref<Material> MappingMaterialPalette::_dropped_material(const Variant &p_data) {
	Dictionary d = p_data;
	String type = d.get("type", "");
	if (type == "resource") {
		return Ref<Material>(d["resource"]);
	}
	if (type == "files") {
		Vector<String> files = d["files"];
		if (files.size() == 1 && ResourceLoader::exists(files[0], "Material")) {
			return ResourceLoader::load(files[0]);
		}
	}
	return Ref<Material>();
}

bool MappingMaterialPalette::_can_drop(const Point2 &p_point, const Variant &p_data, int p_slot) const {
	return _dropped_material(p_data).is_valid();
}

void MappingMaterialPalette::_drop(const Point2 &p_point, const Variant &p_data, int p_slot) {
	Ref<Material> m = _dropped_material(p_data);
	if (m.is_valid()) {
		set_slot(p_slot, m);
	}
}

void MappingMaterialPalette::_palette_selected(int p_index) {
	ERR_FAIL_INDEX(p_index, palette_names.size());
	select_palette(palette_names[p_index]);
}

void MappingMaterialPalette::select_palette(const String &p_name) {
	if (!palette_names.has(p_name)) {
		return;
	}
	active_palette = p_name;
	_update_list();
	_update_slots();
	_save();
}

static String _unique_name(const Vector<String> &p_names, const String &p_base) {
	String name = p_base.strip_edges();
	if (name.is_empty()) {
		name = TTR("Palette");
	}
	String candidate = name;
	for (int i = 2; p_names.has(candidate); i++) {
		candidate = vformat("%s %d", name, i);
	}
	return candidate;
}

void MappingMaterialPalette::create_palette(const String &p_name) {
	String name = _unique_name(palette_names, p_name);
	palette_names.push_back(name);
	Vector<Ref<Material>> mats;
	mats.resize(SLOT_COUNT);
	palettes[name] = mats;
	select_palette(name);
}

void MappingMaterialPalette::rename_palette(const String &p_new_name) {
	String name = p_new_name.strip_edges();
	if (name.is_empty() || name == active_palette) {
		return;
	}
	name = _unique_name(palette_names, name);
	int index = palette_names.find(active_palette);
	ERR_FAIL_COND(index < 0);
	palettes[name] = get_active_slots();
	palettes.erase(active_palette);
	palette_names.write[index] = name;
	select_palette(name);
}

void MappingMaterialPalette::delete_palette() {
	if (palette_names.size() < 2) {
		return;
	}
	int index = palette_names.find(active_palette);
	ERR_FAIL_COND(index < 0);
	palettes.erase(active_palette);
	palette_names.remove_at(index);
	select_palette(palette_names[MIN(index, palette_names.size() - 1)]);
}

void MappingMaterialPalette::_palette_menu_id(int p_id) {
	switch (p_id) {
		case PALETTE_MENU_NEW:
		case PALETTE_MENU_RENAME:
			renaming = p_id == PALETTE_MENU_RENAME;
			name_edit->set_text(renaming ? active_palette : TTR("Palette"));
			name_dialog->popup_centered(Size2(280, 0) * EDSCALE);
			name_edit->select_all();
			name_edit->grab_focus();
			break;
		case PALETTE_MENU_DUPLICATE: {
			Vector<Ref<Material>> mats = get_active_slots();
			create_palette(active_palette);
			get_active_slots() = mats;
			_update_slots();
			_save();
		} break;
		case PALETTE_MENU_DELETE:
			delete_palette();
			break;
	}
}

void MappingMaterialPalette::_name_confirmed() {
	if (renaming) {
		rename_palette(name_edit->get_text());
	} else {
		create_palette(name_edit->get_text());
	}
}
