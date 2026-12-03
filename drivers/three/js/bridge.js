/**************************************************************************/
/*  bridge.js                                                             */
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

// iron/bridge: the entry point of the three.js scene renderer (drivers/three/scene/rasterizer_scene_three.cpp).
//
// The C++ side is a thin data pump: once per rendered viewport it calls `render(frame)` with plain objects, typed
// arrays and integer ids. Everything else (materials, lights, shadows, sky, tone mapping, the render loop) lives in
// JavaScript. The protocol has no version: both sides are built from the same sources.
//
// Conventions: matrices are column-major 16 float arrays (Matrix4.fromArray), colors are [r, g, b(, a)] in the
// engine's sRGB (non linear) space unless noted, ids are positive integers chosen by the C++ side (0 or -1: none).
// Resources are upserts: they are sent when they change and kept here until they are freed.
//
// frame = {
//   size: [w, h],                   Size of the render target in pixels.
//   region: [x, y, w, h] | null,    Sub rectangle to render into (viewport region), else the whole target.
//   camera: { world: mat, proj: mat, ortho: bool, near, far },   Godot projection (OpenGL clip space, y up).
//   transparent: bool,              Transparent background: clear alpha 0, no sky.
//   clear: [r, g, b, a],            Clear color of the render target.
//   flipY: bool,                    Render upside down like the engine does for its render targets.
//   env: Environment | null,
//   visible: Int32Array,            Ids of the instances to draw.
//   lights: [Light],                Light instances affecting this render.
//   directionalShadowSize: int,     Shadow map size of directional lights (project setting).
//   settings: { shadowFilter, maxDirectionalShadows, pmremSize },   Restart-required project settings, constant for the
//                                   whole run: rendering/three/shadow_filter (0 basic, 1 PCF, 2 VSM; read when the renderer is
//                                   created), rendering/three/max_shadowed_directional_lights and
//                                   rendering/three/pmrem_resolution.
//   shadowCasters: { "<lightId>": Int32Array },   Instances casting shadows for a light (only when they changed).
//   skies: [{ id, version, material: Material }],
//   time, debug,
//   meshes: [Mesh], materials: [Material], multimeshes: [MultiMesh], skeletons: [Skeleton], instances: [Instance],
//   moved: { ids: Int32Array, xforms: Float32Array },   New transforms of instances, 16 floats each.
//   freed: { instances, meshes, materials, multimeshes, skeletons, skies, lights: Int32Array }
// }
//
// render(frame) returns the statistics of the render, which the C++ side copies to RenderingServer.viewport_get_render_info:
//   { calls, primitives, shadowObjects, shadowCalls, shadowPrimitives }
// calls and primitives (triangles, lines and points) count the main pass; the shadow passes are counted apart.
// shadowObjects is the number of objects that cast a shadow, once per shadow casting light (a cube map counts once).
//
// Mesh        = { id, bsRelative: bool, surfaces: [{ prim, pos, nrm?, tan?, col?, uv?, uv2?, bones?, weights?, idx?,
//                 aabb: [x, y, z, sx, sy, sz], mat: id, morph?: [{ pos, nrm? }] }] }
//               prim is RenderingServer.PrimitiveType; arrays are Float32Array (Int32Array for bones and idx).
//               Blend shapes are full shapes (not deltas); bsRelative tells how the engine combines them.
// Material    = { id, valid, code, priority, next: id, flags: { blend, depthDraw, depthTest, cull, unshaded, alpha,
//                 alphaClip, color, fogDisabled, ... }, params: { name: value }, hints: { name: "source_color" },
//                 textures: { name: { h: handle, w, ht, srgb } } }
// MultiMesh   = { id, mesh: id, count, capacity, stride, hasColor, colorOffset, data: Float32Array }
// Skeleton    = { id, bones: Float32Array }       12 floats per bone: the rows of a 3x4 matrix.
// Instance    = { id, mesh: id, mm: id, mats: Int32Array, override: id, overlay: id, skel: id, alpha, layers,
//                 xform: mat, bw: Float32Array }
// Light       = { id, type: 0 directional | 1 omni | 2 spot, xform: mat, color, energy, range, attenuation,
//                 spotAngle, spotAttenuation, size, shadow: bool, shadowOpacity, shadowBias, shadowNormalBias,
//                 shadowBlur, shadowMaxDistance, skyMode }
// Environment = { bg, color, bgEnergy, sky: id, skyBasis: mat3, ambient: { source, color, energy, skyContribution },
//                 tone: { mapper, exposure, white }, fog: { enabled, mode, color, energy, density, begin, end } }
//
// To change how something looks, edit the module that owns it: materials.js (materials), lights.js (lights and
// shadows), environment.js (sky, ambient, fog, tone mapping), meshes.js (geometry); this file only keeps the tables
// of resources and composes the scene for each render.

import * as THREE from "three";
import { canvas, context } from "iron/gl";
import { buildGeometry, makeObject, fillInstanced, PRIM_POINTS, PRIM_LINES, PRIM_LINE_STRIP } from "iron/meshes";
import { IronMaterial } from "iron/materials";
import { Lights } from "iron/lights";
import { Environment } from "iron/environment";

// RenderingServer.VIEWPORT_DEBUG_DRAW_WIREFRAME: frame.debug carries the debug draw mode of the viewport.
const DEBUG_DRAW_WIREFRAME = 4;

let renderer = null;
let scene = null;
let camera = null;
let cameraOrtho = false;
let perspectiveCamera = null;
let orthographicCamera = null;
let environment = null;
let lights = null;

// three.js shadow map types by the value of rendering/three/shadow_filter (PCFSoftShadowMap does not exist any more).
const SHADOW_FILTERS = [THREE.BasicShadowMap, THREE.PCFShadowMap, THREE.VSMShadowMap];

// Statistics of the shadow passes of the current render (renderer.info counts the whole render).
const shadowStats = { calls: 0, primitives: 0 };

function primitiveCount(render) {
	return render.triangles + render.lines + render.points;
}

const meshes = new Map();
const materials = new Map();
const multimeshes = new Map();
const skeletons = new Map();
const instances = new Map();
const casterLists = new Map(); // light id -> Set of instance ids
let casterUnion = new Set();

const defaultMaterial = new IronMaterial(0);
defaultMaterial.update({ valid: true, code: "", params: {}, flags: {}, isDefault: true });

function init(settings) {
	renderer = new THREE.WebGLRenderer({ canvas, context, antialias: false, alpha: true, depth: true, stencil: true, preserveDrawingBuffer: true });
	renderer.setPixelRatio(1);
	renderer.autoClear = false;
	renderer.shadowMap.enabled = true;
	renderer.shadowMap.type = SHADOW_FILTERS[settings && settings.shadowFilter] ?? THREE.PCFShadowMap;
	renderer.outputColorSpace = THREE.SRGBColorSpace;
	renderer.info.autoReset = true;

	// Godot meshes have clockwise front faces, three.js expects counter clockwise ones: the winding is flipped for the
	// cameras that are not flipped. The engine renders upside down (the projection of the main pass is flipped), which
	// swaps the winding again: the main pass of an upside down render needs no flip. The shadow passes use their own,
	// not flipped, cameras.
	let flipWinding = true;
	const setMaterial = renderer.state.setMaterial;
	renderer.state.setMaterial = (material, frontFaceCW) => setMaterial(material, flipWinding ? !frontFaceCW : frontFaceCW);
	const shadowRender = renderer.shadowMap.render.bind(renderer.shadowMap);
	renderer.shadowMap.render = (...args) => {
		const saved = flipWinding;
		flipWinding = true;
		const info = renderer.info.render;
		const calls = info.calls;
		const primitives = primitiveCount(info);
		shadowRender(...args);
		shadowStats.calls += info.calls - calls;
		shadowStats.primitives += primitiveCount(info) - primitives;
		flipWinding = saved;
	};
	renderer.ironSetFlip = (flip) => {
		flipWinding = flip;
	};

	scene = new THREE.Scene();
	scene.matrixAutoUpdate = false;
	scene.matrixWorldAutoUpdate = false;
	perspectiveCamera = new THREE.PerspectiveCamera();
	orthographicCamera = new THREE.OrthographicCamera();
	for (const c of [perspectiveCamera, orthographicCamera]) {
		c.matrixAutoUpdate = false;
		c.matrixWorldAutoUpdate = false;
	}
	environment = new Environment(renderer, scene);
	lights = new Lights();
}

// ---------------------------------------------------------------------------------------------------------------------
// Resources.
// ---------------------------------------------------------------------------------------------------------------------

function topWeights(bones, weights, vertexCount) {
	const per = Math.floor(bones.length / vertexCount);
	const idx = new Uint16Array(vertexCount * 4);
	const w = new Float32Array(vertexCount * 4);
	if (per === 4) {
		for (let i = 0; i < idx.length; i++) {
			idx[i] = bones[i];
			w[i] = weights[i];
		}
		return [idx, w];
	}
	for (let v = 0; v < vertexCount; v++) {
		const order = [];
		for (let k = 0; k < per; k++) {
			order.push(k);
		}
		order.sort((a, b) => weights[v * per + b] - weights[v * per + a]);
		let sum = 0;
		for (let k = 0; k < 4; k++) {
			idx[v * 4 + k] = bones[v * per + order[k]];
			w[v * 4 + k] = weights[v * per + order[k]];
			sum += w[v * 4 + k];
		}
		if (sum > 0) {
			for (let k = 0; k < 4; k++) {
				w[v * 4 + k] /= sum;
			}
		}
	}
	return [idx, w];
}

function setMesh(rec) {
	freeMesh(rec.id);
	const surfaces = [];
	for (const s of rec.surfaces) {
		if (!s) {
			surfaces.push(null);
			continue;
		}
		const vertexCount = s.pos.length / 3;
		if (s.bones && s.weights) {
			[s.bones, s.weights] = topWeights(s.bones, s.weights, vertexCount);
		}
		if (s.morph) {
			// Deltas: the engine blends normalized shapes as base + sum(w * (shape - base)), relative ones as base + sum(w * shape).
			s.morph = s.morph.map((shape) => {
				if (rec.bsRelative) {
					return shape;
				}
				const dp = new Float32Array(shape.pos.length);
				for (let i = 0; i < dp.length; i++) {
					dp[i] = shape.pos[i] - s.pos[i];
				}
				let dn = null;
				if (shape.nrm && s.nrm) {
					dn = new Float32Array(shape.nrm.length);
					for (let i = 0; i < dn.length; i++) {
						dn[i] = shape.nrm[i] - s.nrm[i];
					}
				}
				return { pos: dp, nrm: dn };
			});
		}
		const geometry = buildGeometry(s);
		surfaces.push({
			prim: s.prim,
			geometry,
			mat: s.mat,
			hasColor: !!s.col,
			hasTangent: !!s.tan,
			hasBones: !!(s.bones && s.weights),
			hasMorph: !!(s.morph && s.morph.length),
			surf: { prim: s.prim, bones: s.bones, weights: s.weights },
		});
	}
	meshes.set(rec.id, { id: rec.id, surfaces });
	// Instances of this mesh have to be built again.
	for (const inst of instances.values()) {
		if (inst.meshId === rec.id) {
			inst.rebuild = true;
		}
	}
}

function freeMesh(id) {
	const mesh = meshes.get(id);
	if (mesh) {
		for (const s of mesh.surfaces) {
			if (s) {
				s.geometry.dispose();
			}
		}
		meshes.delete(id);
	}
}

function setMaterial(rec) {
	let m = materials.get(rec.id);
	if (!m) {
		m = new IronMaterial(rec.id);
		materials.set(rec.id, m);
	}
	m.update(rec);
	for (const user of m.users) {
		applyMaterial(user);
	}
}

function freeMaterial(id) {
	const m = materials.get(id);
	if (m) {
		m.dispose();
		materials.delete(id);
	}
}

function setMultiMesh(rec) {
	let mm = multimeshes.get(rec.id);
	const resized = !mm || mm.capacity !== rec.capacity || mm.hasColor !== rec.hasColor || mm.meshId !== rec.mesh;
	mm = Object.assign(mm || {}, rec, { meshId: rec.mesh });
	multimeshes.set(rec.id, mm);
	if (resized) {
		for (const inst of instances.values()) {
			if (inst.mmId === rec.id) {
				inst.rebuild = true;
			}
		}
	} else {
		for (const inst of instances.values()) {
			if (inst.mmId === rec.id) {
				updateMultiMesh(inst);
			}
		}
	}
}

function updateMultiMesh(inst) {
	const mm = multimeshes.get(inst.mmId);
	if (!mm) {
		return;
	}
	for (const user of inst.users) {
		if (user.object.isInstancedMesh) {
			const usesColor = mm.hasColor && user.material && user.material.usesColor;
			fillInstanced(user.object, mm.data, mm.count, mm.stride, usesColor, mm.colorOffset);
		}
	}
}

function setSkeleton(rec) {
	let sk = skeletons.get(rec.id);
	const n = rec.bones.length / 12;
	if (!sk || sk.count !== n) {
		const bones = [];
		const inverses = [];
		for (let i = 0; i < n; i++) {
			const bone = new THREE.Bone();
			bone.matrixAutoUpdate = false;
			bone.matrixWorldAutoUpdate = false;
			bones.push(bone);
			inverses.push(new THREE.Matrix4());
		}
		if (sk && sk.skeleton) {
			sk.skeleton.dispose();
		}
		sk = { id: rec.id, count: n, bones, skeleton: new THREE.Skeleton(bones, inverses) };
		skeletons.set(rec.id, sk);
		for (const inst of instances.values()) {
			if (inst.skelId === rec.id) {
				inst.rebuild = true;
			}
		}
	}
	const d = rec.bones;
	for (let i = 0; i < n; i++) {
		const e = sk.bones[i].matrixWorld.elements;
		const s = i * 12;
		e[0] = d[s + 0];
		e[1] = d[s + 4];
		e[2] = d[s + 8];
		e[3] = 0;
		e[4] = d[s + 1];
		e[5] = d[s + 5];
		e[6] = d[s + 9];
		e[7] = 0;
		e[8] = d[s + 2];
		e[9] = d[s + 6];
		e[10] = d[s + 10];
		e[11] = 0;
		e[12] = d[s + 3];
		e[13] = d[s + 7];
		e[14] = d[s + 11];
		e[15] = 1;
	}
	sk.skeleton.frame = -1;
}

function freeSkeleton(id) {
	const sk = skeletons.get(id);
	if (sk) {
		sk.skeleton.dispose();
		skeletons.delete(id);
	}
}

// ---------------------------------------------------------------------------------------------------------------------
// Instances.
// ---------------------------------------------------------------------------------------------------------------------

function applyMaterial(user) {
	const m = user.material || defaultMaterial;
	user.object.material = m.get(user.kind, user.hasColor, user.hasTangent, user.instance.alpha);
	user.object.renderOrder = m.renderOrder;
	if (user.object.isInstancedMesh) {
		const inst = user.instance;
		const mm = multimeshes.get(inst.mmId);
		if (mm) {
			const usesColor = mm.hasColor && m.usesColor;
			if (!usesColor) {
				user.object.instanceColor = null;
			} else if (mm.data) {
				fillInstanced(user.object, mm.data, mm.count, mm.stride, true, mm.colorOffset);
			}
		}
	}
	user.object.receiveShadow = !(m.info && m.info.shadowsDisabled);
}

// Draws the triangles of a mesh as lines (the wireframe debug draw mode). Materials that cannot draw lines are left alone.
function setWireframe(object, wire) {
	const mat = object.material;
	if (mat && mat.wireframe !== undefined && mat.wireframe !== wire) {
		mat.wireframe = wire;
	}
}

function releaseInstanceObjects(inst) {
	for (const user of inst.users) {
		if (user.material) {
			user.material.users.delete(user);
		}
		if (user.object.isInstancedMesh) {
			user.object.dispose();
		}
	}
	inst.users = [];
}

function materialFor(id) {
	if (id === undefined || id < 0) {
		return null;
	}
	return materials.get(id) || null;
}

function buildInstance(inst) {
	releaseInstanceObjects(inst);
	inst.rebuild = false;
	const mesh = meshes.get(inst.meshId);
	if (!mesh) {
		return;
	}
	const mm = inst.mmId > 0 ? multimeshes.get(inst.mmId) : null;
	const sk = inst.skelId > 0 ? skeletons.get(inst.skelId) : null;
	for (let s = 0; s < mesh.surfaces.length; s++) {
		const surf = mesh.surfaces[s];
		if (!surf) {
			continue;
		}
		let id = inst.override >= 0 ? inst.override : inst.mats && inst.mats[s] >= 0 ? inst.mats[s] : surf.mat;
		// The material, its chain of next passes, then the overlay.
		const chain = [];
		let guard = 0;
		while (id !== undefined && id >= 0 && guard++ < 8) {
			chain.push(id);
			const m = materials.get(id);
			id = m && m.desc ? m.desc.next : -1;
		}
		if (chain.length === 0) {
			chain.push(-1);
		}
		if (inst.overlay >= 0) {
			chain.push(inst.overlay);
		}
		const kind = surf.prim === PRIM_POINTS ? "points" : surf.prim === PRIM_LINES || surf.prim === PRIM_LINE_STRIP ? "line" : "mesh";
		for (const matId of chain) {
			const object = makeObject(surf.surf, surf.geometry, null, {
				instanceCount: mm ? mm.capacity : 0,
				skeleton: sk ? sk.skeleton : null,
			});
			if (object.isMesh && surf.hasMorph) {
				object.updateMorphTargets();
			}
			const user = { object, instance: inst, material: materialFor(matId), kind, hasColor: surf.hasColor, hasTangent: surf.hasTangent };
			if (user.material) {
				user.material.users.add(user);
			}
			object.matrixWorld.fromArray(inst.xform);
			applyMaterial(user);
			inst.users.push(user);
		}
	}
	if (mm) {
		updateMultiMesh(inst);
	}
	applyBlendWeights(inst);
}

function applyBlendWeights(inst) {
	if (!inst.bw) {
		return;
	}
	for (const user of inst.users) {
		const o = user.object;
		if (o.morphTargetInfluences) {
			for (let i = 0; i < o.morphTargetInfluences.length && i < inst.bw.length; i++) {
				o.morphTargetInfluences[i] = inst.bw[i];
			}
		}
	}
}

function setInstance(rec) {
	let inst = instances.get(rec.id);
	if (!inst) {
		inst = { id: rec.id, users: [], xform: rec.xform };
		instances.set(rec.id, inst);
	}
	inst.meshId = rec.mesh;
	inst.mmId = rec.mm;
	inst.skelId = rec.skel;
	inst.mats = rec.mats;
	inst.override = rec.override;
	inst.overlay = rec.overlay;
	inst.xform = rec.xform;
	inst.alpha = rec.alpha;
	inst.layers = rec.layers;
	inst.bw = rec.bw;
	inst.rebuild = true;
}

function setInstanceTransform(id, array, offset) {
	const inst = instances.get(id);
	if (!inst) {
		return;
	}
	for (const user of inst.users) {
		user.object.matrixWorld.fromArray(array, offset);
	}
	if (!inst.xformArray) {
		inst.xformArray = new Array(16);
	}
	for (let i = 0; i < 16; i++) {
		inst.xformArray[i] = array[offset + i];
	}
	inst.xform = inst.xformArray;
}

function freeInstance(id) {
	const inst = instances.get(id);
	if (inst) {
		releaseInstanceObjects(inst);
		instances.delete(id);
	}
}

// ---------------------------------------------------------------------------------------------------------------------
// Render.
// ---------------------------------------------------------------------------------------------------------------------

function applyUpdates(frame) {
	const freed = frame.freed;
	if (freed) {
		for (const id of freed.instances) freeInstance(id);
		for (const id of freed.meshes) freeMesh(id);
		for (const id of freed.materials) freeMaterial(id);
		for (const id of freed.multimeshes) multimeshes.delete(id);
		for (const id of freed.skeletons) freeSkeleton(id);
		for (const id of freed.skies) environment.freeSky(id);
		for (const id of freed.lights) {
			lights.free(id);
			casterLists.delete(id);
		}
	}
	for (const s of frame.skies) environment.setSkyDescription(s.id, s.version, s.material);
	for (const m of frame.materials) setMaterial(m);
	for (const m of frame.meshes) setMesh(m);
	for (const m of frame.multimeshes) setMultiMesh(m);
	for (const s of frame.skeletons) setSkeleton(s);
	for (const i of frame.instances) setInstance(i);
	const moved = frame.moved;
	if (moved) {
		for (let i = 0; i < moved.ids.length; i++) {
			setInstanceTransform(moved.ids[i], moved.xforms, i * 16);
		}
	}
	let castersChanged = false;
	for (const key of Object.keys(frame.shadowCasters)) {
		casterLists.set(Number(key), new Set(frame.shadowCasters[key]));
		castersChanged = true;
	}
	if (castersChanged || (freed && freed.lights.length)) {
		casterUnion = new Set();
		for (const list of casterLists.values()) {
			for (const id of list) {
				casterUnion.add(id);
			}
		}
	}
}

let errorCount = 0;

// Renders one viewport. Exceptions are reported once and then every 600th time: a broken frame must not flood the log.
export function render(frame) {
	try {
		return renderFrame(frame);
	} catch (e) {
		if (errorCount++ % 600 === 0) {
			console.error("iron/bridge render failed (" + errorCount + " time(s)): " + (e && e.stack ? e.stack : e));
		}
		if (renderer) {
			renderer.ironSetFlip(true);
		}
		scene.children.length = 0;
	}
	return { calls: 0, primitives: 0, shadowObjects: 0, shadowCalls: 0, shadowPrimitives: 0 };
}

function renderFrame(frame) {
	if (!renderer) {
		init(frame.settings);
	}
	const settings = frame.settings;
	if (settings) {
		lights.setMaxDirectionalShadows(settings.maxDirectionalShadows);
		environment.setPmremSize(settings.pmremSize);
	}
	shadowStats.calls = 0;
	shadowStats.primitives = 0;
	applyUpdates(frame);

	// Camera.
	const cam = frame.camera;
	const flip = frame.flipY;
	camera = cam.ortho ? orthographicCamera : perspectiveCamera;
	camera.matrixWorld.fromArray(cam.world);
	camera.matrixWorldInverse.copy(camera.matrixWorld).invert();
	camera.projectionMatrix.fromArray(cam.proj);
	if (flip) {
		const e = camera.projectionMatrix.elements;
		e[1] = -e[1];
		e[5] = -e[5];
		e[9] = -e[9];
		e[13] = -e[13];
	}
	camera.projectionMatrixInverse.copy(camera.projectionMatrix).invert();
	camera.near = cam.near;
	camera.far = cam.far;
	camera.layers.mask = 0xffffffff;

	// Lights and environment.
	lights.setDirectionalShadowSize(frame.directionalShadowSize);
	const sceneLights = lights.update(frame.lights, camera, true);
	const env = environment.apply(frame.env, camera, lights.suns, frame.transparent);

	// Compose the scene: visible instances, shadow casters outside the view, lights, sky.
	const children = scene.children;
	children.length = 0;
	const visible = frame.visible;
	const castAll = frame.lights.some((l) => l.shadow && !casterLists.has(l.id));
	const visibleSet = new Set();
	const wire = frame.debug === DEBUG_DRAW_WIREFRAME;
	for (let i = 0; i < visible.length; i++) {
		const inst = instances.get(visible[i]);
		if (!inst) {
			continue;
		}
		visibleSet.add(inst.id);
		if (inst.rebuild) {
			buildInstance(inst);
		}
		const cast = castAll || casterUnion.has(inst.id);
		for (const user of inst.users) {
			if (user.material && user.material.hidden) {
				continue;
			}
			user.object.castShadow = cast;
			user.object.frustumCulled = false;
			setWireframe(user.object, wire);
			children.push(user.object);
		}
	}
	for (const id of casterUnion) {
		if (visibleSet.has(id)) {
			continue;
		}
		const inst = instances.get(id);
		if (!inst) {
			continue;
		}
		if (inst.rebuild) {
			buildInstance(inst);
		}
		for (const user of inst.users) {
			if (user.material && user.material.hidden) {
				continue;
			}
			// Outside of the view: only drawn by the shadow passes (the camera frustum culls it).
			user.object.castShadow = true;
			user.object.frustumCulled = true;
			children.push(user.object);
		}
	}
	for (const l of sceneLights) {
		children.push(l);
		if (l.target) {
			children.push(l.target);
		}
	}
	if (environment.ambient.intensity > 0) {
		children.push(environment.ambient);
	}
	if (env.sky) {
		children.push(env.sky);
	}

	// Render.
	const [w, h] = frame.size;
	renderer.ironSetFlip(!flip);
	renderer.resetState();
	renderer.setSize(w, h, false);
	const region = frame.region;
	if (region) {
		renderer.setViewport(region[0], region[1], region[2], region[3]);
	} else {
		renderer.setViewport(0, 0, w, h);
	}
	renderer.setScissorTest(false);
	const base = frame.env ? env.clear : frame.clear;
	const clear = frame.transparent ? [base[0], base[1], base[2], 0] : base;
	// The clear color is written as is (three.js converts the color to the output color space).
	renderer.setClearColor(new THREE.Color().setRGB(clear[0], clear[1], clear[2], THREE.SRGBColorSpace), clear[3]);
	if (!env.keepColor) {
		renderer.clear(true, true, true);
	} else {
		renderer.clear(false, true, true);
	}
	renderer.render(scene, camera);
	renderer.ironSetFlip(true);

	const info = renderer.info.render;
	let shadowLights = 0;
	for (const l of sceneLights) {
		shadowLights += l.castShadow ? 1 : 0;
	}
	let casters = 0;
	for (const c of children) {
		casters += c.castShadow && c.isMesh ? 1 : 0;
	}
	children.length = 0;
	return {
		calls: info.calls - shadowStats.calls,
		primitives: primitiveCount(info) - shadowStats.primitives,
		shadowObjects: casters * shadowLights,
		shadowCalls: shadowStats.calls,
		shadowPrimitives: shadowStats.primitives,
	};
}

// Called when the renderer is shut down.
export function dispose() {
	if (renderer) {
		renderer.dispose();
		renderer = null;
	}
}
