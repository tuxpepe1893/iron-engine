// Texture tool extras for the mapping editor: the hotspot rectangle editor, the Fast Texture Tool
// and the material palette.
//
// Ported from s&box, Facepunch/sbox-public game/addons/tools/Code/Editor/RectEditor/ (Window.cs,
// RectView.cs, FastTextureWindow.cs, FastTextureSettings.cs, MeshRectangle.cs, RectAssetData.cs)
// and game/addons/tools/Code/Scene/Mesh/Widgets/ (MaterialPaletteWidget.cs, ActiveMaterialWidget.cs).
// Copyright (c) 2025 Facepunch Studios Ltd. MIT license, see COPYRIGHT.txt.

#pragma once

#include "core/templates/hash_map.h"
#include "scene/gui/box_container.h"
#include "scene/gui/dialogs.h"
#include "scene/resources/3d/polygon_mesh.h"

class Button;
class CheckBox;
class ConfirmationDialog;
class Label;
class LineEdit;
class MappingEditorPlugin;
class MenuButton;
class OptionButton;
class PopupMenu;
class SpinBox;
class Texture2D;

// The texture a material shows in the rectangle editors (albedo, or the first texture parameter).
Ref<Texture2D> mapping_material_texture(const Ref<Material> &p_material);

// A texture with rectangles over it, in UV space (s&box RectEditor.RectView).
class MappingRectView : public Control {
	GDCLASS(MappingRectView, Control);

public:
	enum Mode {
		MODE_EDIT_RECTS, // Draw, select, move and delete rectangles.
		MODE_PICK_RECT, // Draw a target rectangle, or click a rectangle to target it.
	};

private:
	Mode mode = MODE_EDIT_RECTS;
	Ref<Texture2D> texture;
	Vector2 texture_size = Vector2(PolygonMesh::DEFAULT_TEXTURE_SIZE, PolygonMesh::DEFAULT_TEXTURE_SIZE);
	Vector<Rect2> rects;
	int selected = -1;
	Rect2 target = Rect2(0, 0, 1, 1); // MODE_PICK_RECT.
	Vector<Vector<Vector2>> island; // Face outlines in UV space, MODE_PICK_RECT preview.
	int snap_texels = 16;

	enum Drag {
		DRAG_NONE,
		DRAG_CREATE,
		DRAG_MOVE,
	} drag = DRAG_NONE;
	Vector2 drag_from; // UV.
	Vector2 drag_to;
	Rect2 drag_start_rect;
	bool drag_moved = false;

	Rect2 get_view_rect() const; // Where the 0-1 UV square is drawn.
	Vector2 uv_to_view(const Vector2 &p_uv) const;
	Vector2 view_to_uv(const Vector2 &p_point) const;
	Vector2 snap_uv(const Vector2 &p_uv) const;
	int rect_at(const Vector2 &p_uv) const;

protected:
	static void _bind_methods();
	void _notification(int p_what);

public:
	virtual void gui_input(const Ref<InputEvent> &p_event) override;

	void set_mode(Mode p_mode) { mode = p_mode; }
	void set_texture(const Ref<Texture2D> &p_texture);
	Vector2 get_texture_size() const { return texture_size; }
	void set_rects(const Vector<Rect2> &p_rects);
	const Vector<Rect2> &get_rects() const { return rects; }
	int get_selected() const { return selected; }
	void delete_selected();
	void set_target(const Rect2 &p_target);
	Rect2 get_target() const { return target; }
	void set_island(const Vector<Vector<Vector2>> &p_island);
	void set_snap(int p_texels);
	int get_snap() const { return snap_texels; }

	MappingRectView();
};

// Hotspot rectangles of a material (s&box RectEditor.Window). They are saved on the material as
// metadata, PolygonMesh::HOTSPOT_RECTS_META.
class MappingHotspotEditor : public ConfirmationDialog {
	GDCLASS(MappingHotspotEditor, ConfirmationDialog);

	Ref<Material> material;
	MappingRectView *view = nullptr;
	Label *info = nullptr;
	SpinBox *snap = nullptr;
	SpinBox *columns = nullptr;
	SpinBox *rows = nullptr;
	Button *delete_button = nullptr;

	void _update_info();
	void _fill_grid();
	void _clear();
	void _confirmed();

protected:
	// The dialogs are not registered with ClassDB, so OK is handled here rather than through the
	// "confirmed" signal.
	virtual void ok_pressed() override { _confirmed(); }

public:
	void edit(const Ref<Material> &p_material);
	MappingRectView *get_view() const { return view; }

	MappingHotspotEditor();
};

// Map the selected faces into a rectangle of the active material (s&box FastTextureWindow).
class MappingFastTextureDialog : public ConfirmationDialog {
	GDCLASS(MappingFastTextureDialog, ConfirmationDialog);

	MappingEditorPlugin *editor = nullptr;
	MappingRectView *view = nullptr;
	OptionButton *mapping = nullptr;
	CheckBox *align_v = nullptr;
	CheckBox *flip_h = nullptr;
	CheckBox *flip_v = nullptr;
	SpinBox *repeat_u = nullptr;
	SpinBox *repeat_v = nullptr;
	SpinBox *snap = nullptr;
	Label *info = nullptr;
	bool updating = false;

	int get_flags() const;
	void _changed_value(double) { update_preview(); }
	void _changed_toggle(bool) { update_preview(); }
	void _changed_index(int) { update_preview(); }
	void _reset_rect();
	void _confirmed();

protected:
	virtual void ok_pressed() override { _confirmed(); }

public:
	void open(MappingEditorPlugin *p_editor);
	void update_preview();
	MappingRectView *get_view() const { return view; }
	PolygonMesh::FastTextureMapping get_mapping() const;
	Vector2 get_repeat() const;

	MappingFastTextureDialog();
};

// Material palettes: named sets of material slots kept in the project's editor metadata
// (s&box MaterialPaletteWidget). Clicking a slot makes its material active, Ctrl+click also applies
// it, clicking an empty slot stores the active material, and materials can be dropped on slots.
class MappingMaterialPalette : public VBoxContainer {
	GDCLASS(MappingMaterialPalette, VBoxContainer);

public:
	static constexpr int SLOT_COUNT = 12;

private:
	MappingEditorPlugin *editor = nullptr;
	OptionButton *palette_list = nullptr;
	MenuButton *palette_menu = nullptr;
	Button *slots[SLOT_COUNT] = {};
	PopupMenu *slot_menu = nullptr;
	ConfirmationDialog *name_dialog = nullptr;
	LineEdit *name_edit = nullptr;
	bool renaming = false;
	int menu_slot = -1;

	// Palettes in order, each SLOT_COUNT materials. Materials saved to files persist by path in the
	// project metadata; built-in ones last for the session.
	Vector<String> palette_names;
	HashMap<String, Vector<Ref<Material>>> palettes;
	String active_palette;
	bool loaded = false;

	Vector<Ref<Material>> &get_active_slots();
	void _load();
	void _save();
	void _update_list();
	void _update_slots();
	void _preview_ready(const String &p_path, const Ref<Texture2D> &p_preview, const Ref<Texture2D> &p_small_preview, int p_slot);
	void _slot_input(const Ref<InputEvent> &p_event, int p_slot);
	void _slot_menu_id(int p_id);
	void _palette_selected(int p_index);
	void _palette_menu_id(int p_id);
	void _name_confirmed();
	bool _can_drop(const Point2 &p_point, const Variant &p_data, int p_slot) const;
	void _drop(const Point2 &p_point, const Variant &p_data, int p_slot);
	static Ref<Material> _dropped_material(const Variant &p_data);

protected:
	void _notification(int p_what);

public:
	void set_slot(int p_slot, const Ref<Material> &p_material);
	Ref<Material> get_slot(int p_slot) const;
	void click_slot(int p_slot, bool p_apply);
	String get_active_palette() const { return active_palette; }
	Vector<String> get_palette_names() const { return palette_names; }
	void create_palette(const String &p_name);
	void rename_palette(const String &p_new_name);
	void delete_palette();
	void select_palette(const String &p_name);

	MappingMaterialPalette(MappingEditorPlugin *p_editor = nullptr);
};
