/**************************************************************************/
/*  environment.js                                                        */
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

// Environment: background (clear color, sky), ambient light, reflections from the sky (PMREM), fog and tone mapping.
//
// Sky materials (ProceduralSkyMaterial, PhysicalSkyMaterial, PanoramaSkyMaterial) are recognized by their parameters
// and rendered with GLSL ports of their shaders. Other sky shaders cannot be translated and render as the clear color.

import * as THREE from "three";
import { makeTexture } from "iron/textures";

// RenderingServer.EnvironmentBG
const BG_CLEAR_COLOR = 0;
const BG_COLOR = 1;
const BG_SKY = 2;
const BG_CANVAS = 3;
const BG_KEEP = 4;

// RenderingServer.EnvironmentAmbientSource
const AMBIENT_BG = 0;
const AMBIENT_DISABLED = 1;
const AMBIENT_COLOR = 2;
const AMBIENT_SKY = 3;

const TONE_MAPPERS = [THREE.LinearToneMapping, THREE.ReinhardToneMapping, THREE.CineonToneMapping, THREE.ACESFilmicToneMapping, THREE.AgXToneMapping];

const MAX_SUNS = 4;

const SKY_VERTEX = /* glsl */ `
	varying vec3 vDir;
	uniform mat3 ironSkyBasis;
	void main() {
		vDir = ironSkyBasis * position;
		vec4 p = projectionMatrix * vec4( mat3( viewMatrix ) * position, 1.0 );
		gl_Position = p.xyww;
	}
`;

const SKY_COMMON = /* glsl */ `
	varying vec3 vDir;
	uniform float ironEnergy;
	uniform float ironExposure;
	uniform int ironSunCount;
	uniform vec3 ironSunDir[${MAX_SUNS}];
	uniform vec3 ironSunColor[${MAX_SUNS}];
	uniform float ironSunSize[${MAX_SUNS}];
	const float PI_ = 3.14159265359;
`;

const SKY_TAIL = /* glsl */ `
	void main() {
		vec3 c = ironSky( normalize( vDir ) ) * ironEnergy;
		gl_FragColor = vec4( c, 1.0 );
		#ifdef IRON_OUTPUT
			#include <tonemapping_fragment>
			#include <colorspace_fragment>
		#endif
	}
`;

const SKY_PROCEDURAL = /* glsl */ `
	uniform vec3 skyTop; uniform vec3 skyHorizon; uniform float invSkyCurve;
	uniform vec3 groundBottom; uniform vec3 groundHorizon; uniform float invGroundCurve;
	uniform float sunAngleMax; uniform float invSunCurve;
	uniform sampler2D skyCover; uniform vec4 skyCoverModulate; uniform bool hasSkyCover;
	vec3 ironSky( vec3 eye ) {
		float vAngle = clamp( eye.y, -1.0, 1.0 );
		vec3 sky = mix( skyTop, skyHorizon, clamp( pow( 1.0 - vAngle, invSkyCurve ), 0.0, 1.0 ) );
		for ( int i = 0; i < ${MAX_SUNS}; i++ ) {
			if ( i >= ironSunCount ) break;
			float sunAngle = dot( ironSunDir[i], eye );
			float sunSize = cos( ironSunSize[i] );
			if ( sunAngle > sunSize ) {
				sky = ironSunColor[i];
			} else if ( sunAngle > sunAngleMax ) {
				float c2 = ( sunSize - sunAngle ) / ( sunSize - sunAngleMax );
				sky = mix( sky, ironSunColor[i], clamp( pow( 1.0 - c2, invSunCurve ), 0.0, 1.0 ) );
			}
		}
		if ( hasSkyCover ) {
			vec2 uv = vec2( atan( eye.x, -eye.z ), acos( clamp( eye.y, -1.0, 1.0 ) ) );
			if ( uv.x < 0.0 ) uv.x += 2.0 * PI_;
			uv /= vec2( 2.0 * PI_, PI_ );
			vec4 cover = texture2D( skyCover, uv );
			sky += cover.rgb * skyCoverModulate.rgb * cover.a * skyCoverModulate.a;
		}
		vec3 ground = mix( groundBottom, groundHorizon, clamp( pow( 1.0 + vAngle, invGroundCurve ), 0.0, 1.0 ) );
		return mix( ground, sky, step( 0.0, eye.y ) ) * ironExposure;
	}
`;

const SKY_PHYSICAL = /* glsl */ `
	uniform float rayleigh; uniform vec3 rayleighColor; uniform float mie; uniform float mieEccentricity; uniform vec3 mieColor;
	uniform float turbidity; uniform float sunDiskScale; uniform vec3 groundColor;
	const vec3 UP = vec3( 0.0, 1.0, 0.0 );
	const float rayleighZenithSize = 8.4e3;
	const float mieZenithSize = 1.25e3;
	float hg( float cosTheta, float g ) {
		const float k = 0.0795774715459;
		return k * ( 1.0 - g * g ) / ( pow( 1.0 + g * g - 2.0 * g * cosTheta, 1.5 ) );
	}
	vec3 ironSky( vec3 eye ) {
		if ( ironSunCount == 0 ) return vec3( 0.0 );
		vec3 L0Dir = normalize( ironSunDir[0] );
		vec3 L0Color = ironSunColor[0];
		float L0Energy = 1.0;
		float zenithAngle = clamp( dot( UP, L0Dir ), -1.0, 1.0 );
		float sunEnergy = max( 0.0, 0.757 * zenithAngle ) * L0Energy;
		float sunFade = 1.0 - clamp( 1.0 - exp( L0Dir.y ), 0.0, 1.0 );
		float rayleighCoefficient = rayleigh - ( 1.0 * ( 1.0 - sunFade ) );
		vec3 rayleighBeta = rayleighCoefficient * rayleighColor * 0.0001;
		vec3 mieBeta = turbidity * mie * mieColor * 0.000434;
		float zenith = max( 0.0, dot( UP, eye ) );
		float opticalMass = 1.0 / ( zenith + 0.15 * pow( 3.885 + 54.5 * zenith, -1.253 ) );
		vec3 extinction = exp( -( rayleighBeta * rayleighZenithSize * opticalMass + mieBeta * mieZenithSize * opticalMass ) );
		float cosTheta = dot( eye, L0Dir );
		float rayleighPhase = ( 3.0 / ( 16.0 * PI_ ) ) * ( 1.0 + pow( cosTheta * 0.5 + 0.5, 2.0 ) );
		vec3 betaRTheta = rayleighBeta * rayleighPhase;
		vec3 betaMTheta = mieBeta * hg( cosTheta, mieEccentricity );
		vec3 Lin = pow( sunEnergy * ( ( betaRTheta + betaMTheta ) / ( rayleighBeta + mieBeta ) ) * ( 1.0 - extinction ), vec3( 1.5 ) );
		Lin *= mix( vec3( 1.0 ), pow( sunEnergy * ( ( betaRTheta + betaMTheta ) / ( rayleighBeta + mieBeta ) ) * extinction, vec3( 0.5 ) ), clamp( pow( 1.0 - zenithAngle, 5.0 ), 0.0, 1.0 ) );
		Lin *= mix( groundColor, vec3( 1.0 ), smoothstep( -0.1, 0.1, dot( UP, eye ) ) );
		float c1 = cos( ironSunSize[0] * sunDiskScale );
		float c2 = cos( ironSunSize[0] * sunDiskScale * 0.5 );
		float sundisk = smoothstep( c1, c2, cosTheta );
		vec3 L0 = ( sunEnergy * extinction ) * sundisk * L0Color;
		vec3 color = Lin + L0;
		return pow( color, vec3( 1.0 / ( 1.2 + ( 1.2 * sunFade ) ) ) ) * ironExposure;
	}
`;

const SKY_PANORAMA = /* glsl */ `
	uniform sampler2D panorama;
	vec3 ironSky( vec3 eye ) {
		vec2 uv = vec2( atan( eye.x, -eye.z ), acos( clamp( eye.y, -1.0, 1.0 ) ) );
		if ( uv.x < 0.0 ) uv.x += 2.0 * PI_;
		uv /= vec2( 2.0 * PI_, PI_ );
		vec3 c = texture2D( panorama, uv ).rgb;
		c = mix( pow( ( c + vec3( 0.055 ) ) * ( 1.0 / 1.055 ), vec3( 2.4 ) ), c * ( 1.0 / 12.92 ), lessThan( c, vec3( 0.04045 ) ) );
		return c * ironExposure;
	}
`;

function srgbToLinear(c, mul) {
	const col = new THREE.Color().setRGB(c[0], c[1], c[2], THREE.SRGBColorSpace);
	return new THREE.Vector3(col.r * mul, col.g * mul, col.b * mul);
}

function makeBoxGeometry() {
	return new THREE.BoxGeometry(2, 2, 2);
}

// A sky drawn as a box around the camera (rotation only), so it works for the camera and the PMREM cube cameras.
class Sky {
	constructor(kind, desc) {
		this.kind = kind;
		this.uniforms = {
			ironSkyBasis: { value: new THREE.Matrix3() },
			ironEnergy: { value: 1 },
			ironExposure: { value: 1 },
			ironSunCount: { value: 0 },
			ironSunDir: { value: Array.from({ length: MAX_SUNS }, () => new THREE.Vector3(0, 1, 0)) },
			ironSunColor: { value: Array.from({ length: MAX_SUNS }, () => new THREE.Vector3()) },
			ironSunSize: { value: new Array(MAX_SUNS).fill(0.01) },
		};
		const params = desc.params || {};
		const hints = desc.hints || {};
		let body = SKY_PROCEDURAL;
		const u = this.uniforms;
		const col = (name, def) => srgbToLinear(params[name] || def, 1);
		if (kind === "procedural") {
			Object.assign(u, {
				skyTop: { value: col("sky_top_color", [0.385, 0.454, 0.55]) },
				skyHorizon: { value: col("sky_horizon_color", [0.646, 0.656, 0.67]) },
				invSkyCurve: { value: params.inv_sky_curve !== undefined ? params.inv_sky_curve : 4 },
				groundBottom: { value: col("ground_bottom_color", [0.2, 0.169, 0.133]) },
				groundHorizon: { value: col("ground_horizon_color", [0.646, 0.656, 0.67]) },
				invGroundCurve: { value: params.inv_ground_curve !== undefined ? params.inv_ground_curve : 30 },
				sunAngleMax: { value: params.sun_angle_max !== undefined ? params.sun_angle_max : 0.877 },
				invSunCurve: { value: params.inv_sun_curve !== undefined ? params.inv_sun_curve : 22.78 },
				skyCover: { value: null },
				skyCoverModulate: { value: new THREE.Vector4(1, 1, 1, 1) },
				hasSkyCover: { value: false },
			});
			const cover = desc.textures && desc.textures.sky_cover ? makeTexture(desc.textures.sky_cover, false) : null;
			if (cover) {
				u.skyCover.value = cover;
				u.hasSkyCover.value = true;
				const m = params.sky_cover_modulate || [1, 1, 1, 1];
				const lin = srgbToLinear(m, 1);
				u.skyCoverModulate.value.set(lin.x, lin.y, lin.z, m[3]);
			}
			u.ironExposure.value = params.exposure !== undefined ? params.exposure : 1;
		} else if (kind === "physical") {
			Object.assign(u, {
				rayleigh: { value: params.rayleigh !== undefined ? params.rayleigh : 2 },
				rayleighColor: { value: col("rayleigh_color", [0.3, 0.405, 0.6]) },
				mie: { value: params.mie !== undefined ? params.mie : 0.005 },
				mieEccentricity: { value: params.mie_eccentricity !== undefined ? params.mie_eccentricity : 0.8 },
				mieColor: { value: col("mie_color", [0.69, 0.729, 0.812]) },
				turbidity: { value: params.turbidity !== undefined ? params.turbidity : 10 },
				sunDiskScale: { value: params.sun_disk_scale !== undefined ? params.sun_disk_scale : 1 },
				groundColor: { value: col("ground_color", [0.1, 0.07, 0.034]) },
			});
			u.ironExposure.value = params.exposure !== undefined ? params.exposure : 1;
			body = SKY_PHYSICAL;
		} else {
			const tex = desc.textures && desc.textures.source_panorama ? makeTexture(desc.textures.source_panorama, false) : null;
			Object.assign(u, { panorama: { value: tex } });
			u.ironExposure.value = params.exposure !== undefined ? params.exposure : 1;
			body = SKY_PANORAMA;
		}
		this.material = new THREE.ShaderMaterial({
			uniforms: u,
			vertexShader: SKY_VERTEX,
			fragmentShader: SKY_COMMON + body + SKY_TAIL,
			side: THREE.DoubleSide,
			depthTest: false,
			depthWrite: false,
			fog: false,
		});
		this.material.defines = { IRON_OUTPUT: "" };
		this.mesh = new THREE.Mesh(makeBoxGeometry(), this.material);
		this.mesh.frustumCulled = false;
		this.mesh.renderOrder = -1e6;
		this.mesh.matrixAutoUpdate = false;
		this.mesh.matrixWorldAutoUpdate = false;
		this.hash = "";
	}

	setSuns(suns, kindIsPhysical) {
		const u = this.uniforms;
		const n = Math.min(MAX_SUNS, suns.length);
		u.ironSunCount.value = n;
		for (let i = 0; i < n; i++) {
			const s = suns[i];
			u.ironSunDir.value[i].set(s.dir[0], s.dir[1], s.dir[2]).normalize();
			const c = new THREE.Color().setRGB(s.color[0], s.color[1], s.color[2], THREE.SRGBColorSpace);
			const e = kindIsPhysical ? 1 : s.energy;
			u.ironSunColor.value[i].set(c.r * e, c.g * e, c.b * e);
			u.ironSunSize.value[i] = (s.size * Math.PI) / 180;
		}
	}

	dispose() {
		this.material.dispose();
		this.mesh.geometry.dispose();
	}
}

function skyKind(desc) {
	const p = desc.params || {};
	const code = desc.code || "";
	if (p.sky_top_color !== undefined || code.includes("sky_top_color")) {
		return "procedural";
	}
	if (p.rayleigh !== undefined || code.includes("rayleigh")) {
		return "physical";
	}
	if ((desc.textures && desc.textures.source_panorama) || code.includes("source_panorama")) {
		return "panorama";
	}
	return null;
}

export class Environment {
	constructor(renderer, scene) {
		this.renderer = renderer;
		this.scene = scene;
		this.skies = new Map(); // id -> { version, desc }
		this.current = null; // { id, version, hash, sky }
		this.pmrem = new THREE.PMREMGenerator(renderer);
		this.pmremTarget = null;
		this.pmremScene = new THREE.Scene();
		this.pmremScene.matrixWorldAutoUpdate = false;
		this.pmremKey = "";
		this.pmremSize = 256;
		this.ambient = new THREE.AmbientLight(0xffffff, 0);
		this.ambient.matrixWorldAutoUpdate = false;
		this.ambient.matrixAutoUpdate = false;
		this.fogExp = new THREE.FogExp2(0xffffff, 0);
		this.fogLinear = new THREE.Fog(0xffffff, 1, 100);
		this.hasEnvironmentMap = false;
	}

	// Resolution of the reflection cube map (rendering/three/pmrem_resolution): three.js rounds it down to a power of two
	// and uses at least 256. A new size is used the next time the reflections are regenerated.
	setPmremSize(size) {
		this.pmremSize = Math.min(2048, Math.max(256, size || 256));
	}

	setSkyDescription(id, version, desc) {
		this.skies.set(id, { version, desc });
		if (this.current && this.current.id === id) {
			this._disposeCurrent();
		}
	}

	freeSky(id) {
		this.skies.delete(id);
		if (this.current && this.current.id === id) {
			this._disposeCurrent();
		}
	}

	_disposeCurrent() {
		if (this.current && this.current.sky) {
			this.current.sky.dispose();
		}
		this.current = null;
		this.pmremKey = "";
	}

	_getSky(id) {
		if (!id) {
			return null;
		}
		if (this.current && this.current.id === id) {
			return this.current.sky;
		}
		this._disposeCurrent();
		const entry = this.skies.get(id);
		let sky = null;
		if (entry) {
			const kind = skyKind(entry.desc);
			if (kind) {
				sky = new Sky(kind, entry.desc);
			}
		}
		this.current = { id, sky };
		return sky;
	}

	// Applies the environment to the renderer and the scene. Returns { clear: [r, g, b, a], keepColor, drawSky }.
	apply(env, camera, suns, transparent) {
		const renderer = this.renderer;
		const scene = this.scene;
		const result = { clear: [0, 0, 0, 1], keepColor: false, sky: null };
		scene.fog = null;
		scene.environment = null;
		scene.environmentIntensity = 1;
		this.ambient.intensity = 0;
		renderer.toneMapping = THREE.NoToneMapping;
		renderer.toneMappingExposure = 1;
		if (!env) {
			return result;
		}

		const energy = env.bgEnergy;
		let bg = env.bg;
		const sky = bg === BG_SKY || env.ambient.source === AMBIENT_SKY || env.ambient.source === AMBIENT_BG ? this._getSky(env.sky) : null;
		const drawSky = bg === BG_SKY && !transparent && sky;

		// Clear color.
		if (bg === BG_COLOR || bg === BG_CLEAR_COLOR || (bg === BG_SKY && !sky)) {
			const c = new THREE.Color().setRGB(env.color[0], env.color[1], env.color[2], THREE.SRGBColorSpace);
			c.multiplyScalar(energy);
			const out = c.clone().convertLinearToSRGB();
			result.clear = [out.r, out.g, out.b, 1];
		} else if (bg === BG_KEEP || bg === BG_CANVAS) {
			result.keepColor = true;
		}

		// Tone mapping.
		renderer.toneMapping = TONE_MAPPERS[env.tone.mapper] !== undefined ? TONE_MAPPERS[env.tone.mapper] : THREE.NoToneMapping;
		renderer.toneMappingExposure = env.tone.exposure;
		if (env.tone.mapper === 0 && env.tone.exposure === 1) {
			renderer.toneMapping = THREE.NoToneMapping;
		}

		// Ambient light and reflections: ambient = mix(color * energy, sky radiance, sky contribution).
		const amb = env.ambient;
		const usesSky = (amb.source === AMBIENT_SKY || (amb.source === AMBIENT_BG && bg === BG_SKY)) && !!sky;
		let ambientColor = null;
		let ambientScale = 0;
		if (usesSky) {
			this._updateEnvironmentMap(sky, suns);
			const mix = Math.min(1, Math.max(0, amb.skyContribution));
			scene.environment = this.pmremTarget ? this.pmremTarget.texture : null;
			scene.environmentIntensity = energy * mix;
			if (mix < 1) {
				ambientColor = amb.color;
				ambientScale = amb.energy * (1 - mix);
			}
		} else if (amb.source === AMBIENT_COLOR) {
			ambientColor = amb.color;
			ambientScale = amb.energy;
		} else if (amb.source === AMBIENT_BG && (bg === BG_COLOR || bg === BG_CLEAR_COLOR)) {
			ambientColor = env.color;
			ambientScale = energy;
		}
		if (ambientColor) {
			this.ambient.color.setRGB(ambientColor[0], ambientColor[1], ambientColor[2], THREE.SRGBColorSpace);
			this.ambient.intensity = ambientScale * Math.PI;
		}

		// Fog.
		const fog = env.fog;
		if (fog && fog.enabled) {
			const c = new THREE.Color().setRGB(fog.color[0], fog.color[1], fog.color[2], THREE.SRGBColorSpace);
			c.multiplyScalar(fog.energy);
			if (fog.mode === 1) {
				this.fogLinear.color.copy(c);
				this.fogLinear.near = fog.begin;
				this.fogLinear.far = Math.max(fog.end, fog.begin + 0.001);
				scene.fog = this.fogLinear;
			} else {
				this.fogExp.color.copy(c);
				this.fogExp.density = fog.density;
				scene.fog = this.fogExp;
			}
		}

		if (drawSky) {
			sky.uniforms.ironEnergy.value = energy;
			sky.uniforms.ironSkyBasis.value.fromArray(env.skyBasis);
			sky.setSuns(suns, sky.kind === "physical");
			sky.mesh.matrixWorld.identity();
			result.sky = sky.mesh;
		}
		return result;
	}

	_updateEnvironmentMap(sky, suns) {
		let key = this.current.id + "|" + suns.map((s) => s.dir.join(",") + s.energy + s.color.join(",") + s.size).join(";");
		if (key === this.pmremKey && this.pmremTarget) {
			return;
		}
		this.pmremKey = key;
		sky.uniforms.ironEnergy.value = 1;
		sky.uniforms.ironSkyBasis.value.identity();
		sky.setSuns(suns, sky.kind === "physical");
		const material = sky.material;
		const mesh = new THREE.Mesh(sky.mesh.geometry, material);
		mesh.frustumCulled = false;
		mesh.matrixAutoUpdate = false;
		mesh.matrixWorldAutoUpdate = false;
		this.pmremScene.children.length = 0;
		this.pmremScene.children.push(mesh);
		if (this.pmremTarget) {
			this.pmremTarget.dispose();
		}
		// The environment is rendered by three.js with its own geometry and cameras: no winding flip.
		this.renderer.ironSetFlip(false);
		this.pmremTarget = this.pmrem.fromScene(this.pmremScene, 0, 0.1, 10, { size: this.pmremSize });
		this.renderer.ironSetFlip(true);
	}
}
