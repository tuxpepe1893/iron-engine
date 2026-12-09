/**************************************************************************/
/*  borealis_backend.cpp                                                  */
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

#include "borealis_backend.h"

#include <atomic>

// Written once by modules/mono (main thread) after .NET started, read by the rendering thread: the flag publishes the struct.
static BorealisBackendFunctions registered_functions;
static std::atomic<bool> registered{ false };

static BorealisBackendPaths backend_paths;

void borealis_backend_set_paths(const BorealisBackendPaths &p_paths) {
	backend_paths = p_paths;
}

const BorealisBackendPaths &borealis_backend_get_paths() {
	return backend_paths;
}

void borealis_backend_register(const BorealisBackendFunctions *p_functions) {
	registered.store(false, std::memory_order_release);
	if (!p_functions) {
		return;
	}
	registered_functions = *p_functions;
	registered.store(true, std::memory_order_release);
}

const BorealisBackendFunctions *borealis_backend_get() {
	if (!registered.load(std::memory_order_acquire) || registered_functions.abi_version != BOREALIS_BACKEND_ABI_VERSION) {
		return nullptr;
	}
	return &registered_functions;
}
