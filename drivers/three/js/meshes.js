/**************************************************************************/
/*  meshes.js                                                             */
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

// Geometry of engine meshes: one THREE.BufferGeometry per mesh surface, built once from the typed arrays sent by the
// C++ side (see "meshes" in bridge.js) and shared by all instances of the mesh.

import * as THREE from "three";

// RenderingServer.PrimitiveType
export const PRIM_POINTS = 0;
export const PRIM_LINES = 1;
export const PRIM_LINE_STRIP = 2;
export const PRIM_TRIANGLES = 3;
export const PRIM_TRIANGLE_STRIP = 4;

function asUint32(idx) {
	return new Uint32Array(idx.buffer, idx.byteOffset, idx.length);
}

// Triangle strips become triangle lists (three.js has no strip draw mode any more).
function stripToTriangles(idx) {
	const n = idx.length;
	if (n < 3) {
		return new Uint32Array(0);
	}
	const out = new Uint32Array((n - 2) * 3);
	let o = 0;
	for (let i = 0; i < n - 2; i++) {
		const a = idx[i];
		const b = idx[i + 1];
		const c = idx[i + 2];
		if (a === b || b === c || a === c) {
			continue; // Degenerate triangle (strip restart).
		}
		if (i & 1) {
			out[o++] = b;
			out[o++] = a;
			out[o++] = c;
		} else {
			out[o++] = a;
			out[o++] = b;
			out[o++] = c;
		}
	}
	return out.subarray(0, o);
}

function maxIndex(idx) {
	let m = 0;
	for (let i = 0; i < idx.length; i++) {
		if (idx[i] > m) {
			m = idx[i];
		}
	}
	return m;
}

// Surface: { prim, pos, nrm?, tan?, col?, uv?, uv2?, bones?, weights?, idx?, aabb: [x, y, z, sx, sy, sz],
//            morph?: [{ pos, nrm? }] (deltas), bsRelative }
export function buildGeometry(surf) {
	const g = new THREE.BufferGeometry();
	const vertexCount = surf.pos.length / 3;
	g.setAttribute("position", new THREE.BufferAttribute(surf.pos, 3));
	if (surf.nrm) {
		g.setAttribute("normal", new THREE.BufferAttribute(surf.nrm, 3));
	}
	if (surf.tan) {
		g.setAttribute("tangent", new THREE.BufferAttribute(surf.tan, 4));
	}
	if (surf.col) {
		g.setAttribute("color", new THREE.BufferAttribute(surf.col, 4));
	}
	if (surf.uv) {
		g.setAttribute("uv", new THREE.BufferAttribute(surf.uv, 2));
	}
	if (surf.uv2) {
		g.setAttribute("uv1", new THREE.BufferAttribute(surf.uv2, 2));
	}
	if (surf.bones && surf.weights) {
		g.setAttribute("skinIndex", new THREE.BufferAttribute(surf.bones, 4));
		g.setAttribute("skinWeight", new THREE.BufferAttribute(surf.weights, 4));
	}

	let idx = null;
	if (surf.idx && surf.idx.length) {
		idx = asUint32(surf.idx);
	}
	if (surf.prim === PRIM_TRIANGLE_STRIP) {
		idx = stripToTriangles(idx || Uint32Array.from({ length: vertexCount }, (_, i) => i));
	}
	if (idx) {
		const attr = maxIndex(idx) < 65536 ? new THREE.BufferAttribute(Uint16Array.from(idx), 1) : new THREE.BufferAttribute(idx, 1);
		g.setIndex(attr);
	}

	if (surf.prim === PRIM_TRIANGLES || surf.prim === PRIM_TRIANGLE_STRIP) {
		if (!surf.nrm) {
			g.computeVertexNormals();
		}
	}

	if (surf.morph && surf.morph.length) {
		const positions = [];
		const normals = [];
		for (const shape of surf.morph) {
			positions.push(new THREE.BufferAttribute(shape.pos, 3));
			if (shape.nrm) {
				normals.push(new THREE.BufferAttribute(shape.nrm, 3));
			}
		}
		g.morphAttributes.position = positions;
		if (normals.length === positions.length) {
			g.morphAttributes.normal = normals;
		}
		g.morphTargetsRelative = true;
	}

	const a = surf.aabb;
	g.boundingBox = new THREE.Box3(new THREE.Vector3(a[0], a[1], a[2]), new THREE.Vector3(a[0] + a[3], a[1] + a[4], a[2] + a[5]));
	g.boundingSphere = g.boundingBox.getBoundingSphere(new THREE.Sphere());
	return g;
}

// Creates the three.js object that draws `geometry` of surface `surf` with `material`.
export function makeObject(surf, geometry, material, options) {
	let obj;
	if (options.instanceCount > 0 && surf.prim !== PRIM_POINTS && surf.prim !== PRIM_LINES && surf.prim !== PRIM_LINE_STRIP) {
		obj = new THREE.InstancedMesh(geometry, material, options.instanceCount);
	} else if (surf.prim === PRIM_POINTS) {
		obj = new THREE.Points(geometry, material);
	} else if (surf.prim === PRIM_LINES) {
		obj = new THREE.LineSegments(geometry, material);
	} else if (surf.prim === PRIM_LINE_STRIP) {
		obj = new THREE.Line(geometry, material);
	} else if (options.skeleton && surf.bones && surf.weights) {
		obj = new THREE.SkinnedMesh(geometry, material);
		obj.bindMode = THREE.DetachedBindMode;
		obj.bind(options.skeleton, new THREE.Matrix4());
		obj.bindMatrixInverse.identity();
	} else {
		obj = new THREE.Mesh(geometry, material);
	}
	obj.matrixAutoUpdate = false;
	obj.matrixWorldAutoUpdate = false;
	obj.frustumCulled = false;
	return obj;
}

// Writes the instance data of a multimesh (rows of a 3x4 transform, then optional color and custom data) into an
// InstancedMesh: count = number of instances drawn, stride = floats per instance.
export function fillInstanced(obj, data, count, stride, hasColor, colorOffset) {
	if (count > obj.instanceMatrix.count) {
		return false;
	}
	const m = obj.instanceMatrix.array;
	for (let i = 0; i < count; i++) {
		const s = i * stride;
		const d = i * 16;
		m[d + 0] = data[s + 0];
		m[d + 1] = data[s + 4];
		m[d + 2] = data[s + 8];
		m[d + 3] = 0;
		m[d + 4] = data[s + 1];
		m[d + 5] = data[s + 5];
		m[d + 6] = data[s + 9];
		m[d + 7] = 0;
		m[d + 8] = data[s + 2];
		m[d + 9] = data[s + 6];
		m[d + 10] = data[s + 10];
		m[d + 11] = 0;
		m[d + 12] = data[s + 3];
		m[d + 13] = data[s + 7];
		m[d + 14] = data[s + 11];
		m[d + 15] = 1;
	}
	obj.instanceMatrix.needsUpdate = true;
	obj.count = count;
	if (hasColor) {
		if (!obj.instanceColor) {
			obj.instanceColor = new THREE.InstancedBufferAttribute(new Float32Array(obj.instanceMatrix.count * 3), 3);
		}
		const c = obj.instanceColor.array;
		for (let i = 0; i < count; i++) {
			const s = i * stride + colorOffset;
			c[i * 3 + 0] = data[s];
			c[i * 3 + 1] = data[s + 1];
			c[i * 3 + 2] = data[s + 2];
		}
		obj.instanceColor.needsUpdate = true;
	}
	return true;
}
