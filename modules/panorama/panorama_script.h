/**************************************************************************/
/*  panorama_script.h                                                     */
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

// Panorama UI: the JavaScript runtime (QuickJS-ng) and the Panorama JS API.

#include "panorama_style.h"

#include "core/string/ustring.h"
#include "core/templates/local_vector.h"
#include "core/variant/array.h"
#include "core/variant/dictionary.h"
#include "core/variant/variant.h"

class PanoramaView;
struct PanoramaPanelData;
struct PanoramaScriptContext;
struct PanoramaScriptHostData;

// One QuickJS runtime per view. Every layout file that has scripts gets its own JS context
// (global scope) whose $.GetContextPanel() is the panel that loaded the layout.
class PanoramaScriptHost {
	PanoramaView *view = nullptr;
	PanoramaScriptHostData *data = nullptr;

public:
	PanoramaView *get_view() const { return view; }
	PanoramaScriptContext *create_context(PanoramaPanelData *p_context_panel, const String &p_file);
	// Runs a script file in a context. Errors are reported to the view.
	bool run_source(PanoramaScriptContext *p_context, const String &p_source, const String &p_file, int p_first_line = 1);
	// Evaluates code and converts the completion value. r_ok is false on exceptions.
	Variant eval(PanoramaScriptContext *p_context, const String &p_source, const String &p_file, bool *r_ok = nullptr);

	bool has_panel_event(const PanoramaPanelData *p_panel, const String &p_event) const;
	// Runs the panel's event handler (XML attribute string and/or SetPanelEvent function).
	bool run_panel_event(PanoramaPanelData *p_panel, const String &p_event, const Array &p_args);
	// $.RegisterEventHandler listeners, bubbling from p_panel to the root. Returns true when handled.
	// r_stopped is set when a handler returned true (stopping propagation).
	bool dispatch_registered(const String &p_event, PanoramaPanelData *p_panel, const Array &p_args, bool *r_stopped = nullptr);
	// True when any live handler is registered for the event, on any panel.
	bool has_registered_event(const String &p_event) const;
	bool has_registered_handler(const String &p_event, const PanoramaPanelData *p_panel) const;
	// $.RegisterForUnhandledEvent listeners.
	bool dispatch_unhandled(const String &p_event, const Array &p_args);
	// GameEvents.Subscribe listeners in every context.
	void deliver_game_event(const String &p_name, const Variant &p_data);

	void process(double p_time);
	void panel_deleted(uint64_t p_uid);
	PanoramaScriptContext *get_default_context();
	// Marks every context dead; they are destroyed now, or once the running script returns.
	void clear();
	// True when p_context was created for the layout loaded into panel p_uid (not inherited from an ancestor).
	bool owns_context(const PanoramaScriptContext *p_context, uint64_t p_uid) const;
	// Retires the contexts created for panel p_uid (before another layout is loaded into it).
	void release_panel_context(uint64_t p_uid);
	// While a scope is open, contexts that die stay allocated, so pointers held by the caller stay valid.
	void begin_scope();
	void end_scope();
	struct Scope {
		PanoramaScriptHost *host;
		explicit Scope(PanoramaScriptHost *p_host) :
				host(p_host) { host->begin_scope(); }
		~Scope() { host->end_scope(); }
	};
	// Live (not dead) contexts and engine objects held for scripts; used by tests and diagnostics.
	int get_context_count() const;
	int get_iron_reference_count() const;

	// Compiles without running; reports syntax errors with file and line.
	static bool compile_check(const String &p_source, const String &p_file, int p_first_line, PanoramaDiagnostics &r_diagnostics);
	static Dictionary get_api_description();

	PanoramaScriptHost(PanoramaView *p_view);
	~PanoramaScriptHost();
};
