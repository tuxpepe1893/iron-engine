/**************************************************************************/
/*  lights.js                                                             */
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

// Lights: engine light instances (see "lights" in bridge.js) mapped to three.js lights, with shadow maps.
//
// Godot energy 1 on a white diffuse surface facing the light gives radiance 1, which is a three.js intensity of PI
// (the Lambert BRDF of three.js divides by PI).

import * as THREE from "three";

const LIGHT_DIRECTIONAL = 0;
const LIGHT_OMNI = 1;
const LIGHT_SPOT = 2;

const SKY_MODE_SKY_ONLY = 2;

const MAX_POSITIONAL_SHADOWS = 4;
let maxDirectionalShadows = 2;
let directionalShadowSize = 2048;
const POSITIONAL_SHADOW_SIZE = 1024;

const _v = new THREE.Vector3();
const _m = new THREE.Matrix4();
const _corners = [];
for (let i = 0; i < 8; i++) {
	_corners.push(new THREE.Vector3());
}

function setPosition(object, x, y, z) {
	object.matrixWorld.makeTranslation(x, y, z);
}

// The eight corners of the camera frustum between the view space depths n and f.
function frustumCorners(camera, n, f, out) {
	const p = camera.projectionMatrix.elements;
	const ortho = p[15] !== 0;
	let i = 0;
	for (const d of [n, f]) {
		let ndcZ;
		if (ortho) {
			ndcZ = p[10] * -d + p[14];
		} else {
			ndcZ = (p[10] * -d + p[14]) / (p[11] * -d + p[15]);
		}
		for (const sy of [-1, 1]) {
			for (const sx of [-1, 1]) {
				out[i++].set(sx, sy, ndcZ).applyMatrix4(camera.projectionMatrixInverse).applyMatrix4(camera.matrixWorld);
			}
		}
	}
}

export class Lights {
	constructor() {
		this.lights = new Map(); // id -> { type, light, helper? }
		this.active = [];
		this.sunDirections = [];
	}

	_create(type) {
		let light;
		if (type === LIGHT_DIRECTIONAL) {
			light = new THREE.DirectionalLight(0xffffff, 1);
			light.target.matrixAutoUpdate = false;
			light.target.matrixWorldAutoUpdate = false;
		} else if (type === LIGHT_OMNI) {
			light = new THREE.PointLight(0xffffff, 1);
		} else {
			light = new THREE.SpotLight(0xffffff, 1);
			light.target.matrixAutoUpdate = false;
			light.target.matrixWorldAutoUpdate = false;
		}
		light.matrixAutoUpdate = false;
		light.matrixWorldAutoUpdate = false;
		light.shadow.mapSize.set(type === LIGHT_DIRECTIONAL ? directionalShadowSize : POSITIONAL_SHADOW_SIZE, type === LIGHT_DIRECTIONAL ? directionalShadowSize : POSITIONAL_SHADOW_SIZE);
		return light;
	}

	free(id) {
		const entry = this.lights.get(id);
		if (entry) {
			entry.light.dispose();
			this.lights.delete(id);
		}
	}

	// Size of the shadow map of directional lights (the project setting).
	setDirectionalShadowSize(size) {
		const clamped = Math.min(4096, Math.max(512, size || 2048));
		if (clamped !== directionalShadowSize) {
			directionalShadowSize = clamped;
			for (const entry of this.lights.values()) {
				if (entry.type === LIGHT_DIRECTIONAL) {
					entry.light.shadow.mapSize.set(clamped, clamped);
					entry.light.shadow.map?.dispose();
					entry.light.shadow.map = null;
				}
			}
		}
	}

	// Number of directional lights that cast shadows (rendering/three/max_shadowed_directional_lights).
	setMaxDirectionalShadows(count) {
		maxDirectionalShadows = Math.min(4, Math.max(1, count || 2));
	}

	// records: the lights of this render. Returns the three.js lights to add to the scene and sets `this.suns`.
	update(records, camera, shadowOk) {
		const out = [];
		this.suns = [];
		let directionalShadows = 0;
		let positionalShadows = 0;
		const seen = new Set();
		for (const r of records) {
			if (r.energy < 0 || r.type < 0 || r.type > LIGHT_SPOT) {
				continue; // Negative and area lights are not supported.
			}
			const x = r.xform;
			if (r.type === LIGHT_DIRECTIONAL) {
				// Godot lights shine along -Z.
				const dir = [-x[8], -x[9], -x[10]];
				if (r.skyMode !== 1) {
					this.suns.push({ dir: [-dir[0], -dir[1], -dir[2]], color: r.color, energy: r.energy, size: r.size });
				}
				if (r.skyMode === SKY_MODE_SKY_ONLY) {
					continue;
				}
			}
			let entry = this.lights.get(r.id);
			if (!entry || entry.type !== r.type) {
				if (entry) {
					entry.light.dispose();
				}
				entry = { type: r.type, light: this._create(r.type) };
				this.lights.set(r.id, entry);
			}
			seen.add(r.id);
			const light = entry.light;
			light.color.setRGB(r.color[0], r.color[1], r.color[2], THREE.SRGBColorSpace);
			light.intensity = r.energy * Math.PI;
			let wantShadow = r.shadow && shadowOk;
			if (r.type === LIGHT_DIRECTIONAL) {
				wantShadow = wantShadow && directionalShadows < maxDirectionalShadows;
				this._directional(light, r, camera, wantShadow);
				directionalShadows += wantShadow ? 1 : 0;
			} else {
				wantShadow = wantShadow && positionalShadows < MAX_POSITIONAL_SHADOWS;
				positionalShadows += wantShadow ? 1 : 0;
				light.matrixWorld.makeTranslation(x[12], x[13], x[14]);
				light.distance = r.range;
				light.decay = r.attenuation;
				if (r.type === LIGHT_SPOT) {
					light.angle = (r.spotAngle * Math.PI) / 180;
					light.penumbra = Math.min(1, Math.max(0.1, 1 / Math.max(r.spotAttenuation, 0.001)));
					light.target.matrixWorld.makeTranslation(x[12] - x[8], x[13] - x[9], x[14] - x[10]);
				}
				this._positionalShadow(light, r, wantShadow);
			}
			out.push(light);
			if (r.type !== LIGHT_DIRECTIONAL) {
				light.position.set(x[12], x[13], x[14]);
			}
		}
		for (const id of this.lights.keys()) {
			if (!seen.has(id)) {
				this.free(id);
			}
		}
		return out;
	}

	_directional(light, r, camera, wantShadow) {
		const x = r.xform;
		const toLight = _v.set(x[8], x[9], x[10]).normalize().clone();
		light.castShadow = wantShadow;
		if (!wantShadow) {
			setPosition(light, toLight.x, toLight.y, toLight.z);
			light.target.matrixWorld.identity();
			return;
		}
		const maxDist = Math.min(camera.far, r.shadowMaxDistance > 0 ? r.shadowMaxDistance : camera.far);
		const near = Math.max(camera.near, 0.001);
		frustumCorners(camera, near, Math.max(maxDist, near + 0.01), _corners);
		const center = new THREE.Vector3();
		for (const c of _corners) {
			center.add(c);
		}
		center.multiplyScalar(1 / 8);
		let radius = 0;
		for (const c of _corners) {
			radius = Math.max(radius, c.distanceTo(center));
		}
		radius = Math.max(radius, 1);

		// Light space basis, snap the center to texels to avoid shimmering while the camera moves.
		const texel = (2 * radius) / directionalShadowSize;
		const up = Math.abs(toLight.y) > 0.99 ? new THREE.Vector3(1, 0, 0) : new THREE.Vector3(0, 1, 0);
		const right = new THREE.Vector3().crossVectors(up, toLight).normalize();
		const realUp = new THREE.Vector3().crossVectors(toLight, right).normalize();
		const cx = Math.round(center.dot(right) / texel) * texel;
		const cy = Math.round(center.dot(realUp) / texel) * texel;
		const cz = center.dot(toLight);
		center.copy(right).multiplyScalar(cx).addScaledVector(realUp, cy).addScaledVector(toLight, cz);

		const margin = Math.max(radius * 2, 100);
		const lp = center.clone().addScaledVector(toLight, radius + margin);
		setPosition(light, lp.x, lp.y, lp.z);
		light.target.matrixWorld.makeTranslation(center.x, center.y, center.z);
		const cam = light.shadow.camera;
		cam.left = -radius;
		cam.right = radius;
		cam.top = radius;
		cam.bottom = -radius;
		cam.near = 0.1;
		cam.far = radius * 2 + margin + 10;
		cam.updateProjectionMatrix();
		this._shadowParams(light, r, texel);
	}

	_positionalShadow(light, r, wantShadow) {
		light.castShadow = wantShadow;
		if (!wantShadow) {
			return;
		}
		// The shadow camera range and field of view follow the light distance and angle.
		light.shadow.camera.near = 0.05;
		this._shadowParams(light, r, (2 * Math.max(r.range, 1)) / POSITIONAL_SHADOW_SIZE);
	}

	_shadowParams(light, r, texel) {
		light.shadow.intensity = r.shadowOpacity;
		light.shadow.bias = -Math.max(0.00005, r.shadowBias * 0.0005);
		light.shadow.normalBias = Math.max(0.02, r.shadowNormalBias * texel);
		light.shadow.radius = 1 + r.shadowBlur;
	}
}
