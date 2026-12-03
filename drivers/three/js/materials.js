/**************************************************************************/
/*  materials.js                                                          */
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

// Engine materials (shader code, render modes and parameter values sent by the C++ side, see "materials" in
// bridge.js) mapped to three.js materials.
//
// BaseMaterial3D (StandardMaterial3D / ORMMaterial3D) shaders are recognized and translated property by property.
// Other shaders cannot be translated: they fall back to a material driven by their color / albedo parameter, their
// first texture and the vertex colors, so editor gizmos, grids and selection boxes still show up.

import * as THREE from "three";
import { makeTexture } from "iron/textures";

// The Godot exponential fog is exp(-d * density); three.js squares the exponent.
THREE.ShaderChunk.fog_fragment = THREE.ShaderChunk.fog_fragment.replace(
	"1.0 - exp( - fogDensity * fogDensity * vFogDepth * vFogDepth )",
	"1.0 - exp( - fogDensity * vFogDepth )"
);

const COLOR_PARAMS = ["albedo", "albedo_color", "base_color", "color", "modulate", "tint", "fill_color", "line_color", "main_color"];
const TEXTURE_PARAMS = ["texture_albedo", "albedo_texture", "base_texture", "main_texture", "albedo_tex", "tex", "texture", "tex_albedo", "main_tex"];

function srgbColor(c, alphaOut) {
	const color = new THREE.Color().setRGB(c[0], c[1], c[2], THREE.SRGBColorSpace);
	if (alphaOut) {
		alphaOut.value = c.length > 3 ? c[3] : 1;
	}
	return color;
}

function linearColor(c) {
	return new THREE.Color().setRGB(c[0], c[1], c[2], THREE.LinearSRGBColorSpace);
}

function isColorArray(v) {
	return Array.isArray(v) && (v.length === 3 || v.length === 4);
}

// Parses what the generated BaseMaterial3D code encodes outside of the parameters.
function analyze(desc) {
	const code = desc.code || "";
	const params = desc.params || {};
	const info = {
		base: /'s (StandardMaterial3D|ORMMaterial3D)\./.test(code) || (params.albedo !== undefined && code.includes("texture_albedo")),
		orm: code.includes("'s ORMMaterial3D.") || (desc.textures && desc.textures.texture_orm !== undefined),
		billboard: 0,
		keepScale: code.includes("// Billboard Keep Scale: Enabled"),
		roughnessMask: null,
		aoUv2: code.includes("texture_ambient_occlusion, base_uv2"),
		triplanar: code.includes("triplanar_texture"),
		shadowsDisabled: /render_mode[^;]*shadows_disabled/.test(code),
		pointSize: code.includes("POINT_SIZE"),
	};
	if (code.includes("// Billboard Mode: Enabled") || code.includes("// Billboard Mode: Particles")) {
		info.billboard = 1;
	} else if (code.includes("// Billboard Mode: Y-Billboard")) {
		info.billboard = 2;
	}
	const rm = /vec4 roughness_texture_channel = vec4\(([^)]*)\)/.exec(code);
	if (rm) {
		info.roughnessMask = rm[1];
	}
	return info;
}

// Vertex shader patch: Godot billboards (modes Enabled, Y-Billboard, Particles).
function patchBillboard(shader, mode, keepScale) {
	const scale = keepScale ? "vec3(length(bbModel[0].xyz), length(bbModel[1].xyz), length(bbModel[2].xyz))" : "vec3(1.0)";
	const right = mode === 2 ? "normalize(cross(vec3(0.0, 1.0, 0.0), bbBack))" : "bbRight";
	const up = mode === 2 ? "vec3(0.0, 1.0, 0.0)" : "bbUp";
	const back = mode === 2 ? "normalize(cross(bbRight, vec3(0.0, 1.0, 0.0)))" : "bbBack";
	shader.vertexShader = shader.vertexShader.replace(
		"#include <project_vertex>",
		`
		vec4 mvPosition = vec4( transformed, 1.0 );
		mat4 bbModel = modelMatrix;
		#ifdef USE_INSTANCING
			bbModel = modelMatrix * instanceMatrix;
		#endif
		vec3 bbRight = vec3( viewMatrix[0][0], viewMatrix[1][0], viewMatrix[2][0] );
		vec3 bbUp = vec3( viewMatrix[0][1], viewMatrix[1][1], viewMatrix[2][1] );
		vec3 bbBack = vec3( viewMatrix[0][2], viewMatrix[1][2], viewMatrix[2][2] );
		vec3 bbScale = ${scale};
		mat4 bbWorld = mat4( vec4( ${right} * bbScale.x, 0.0 ), vec4( ${up} * bbScale.y, 0.0 ), vec4( ${back} * bbScale.z, 0.0 ), bbModel[3] );
		mvPosition = viewMatrix * bbWorld * mvPosition;
		gl_Position = projectionMatrix * mvPosition;
		`
	);
}

// Fragment shader patch: Godot samples single channels with a vec4 mask, three.js has fixed channels.
function patchChannels(shader, roughnessMask, metalMask, aoMask) {
	let src = shader.fragmentShader;
	if (roughnessMask) {
		src = src.replace("#include <roughnessmap_fragment>", THREE.ShaderChunk.roughnessmap_fragment.replace("texelRoughness.g", `dot( texelRoughness, vec4( ${roughnessMask} ) )`));
	}
	if (metalMask) {
		src = src.replace("#include <metalnessmap_fragment>", THREE.ShaderChunk.metalnessmap_fragment.replace("texelMetalness.b", `dot( texelMetalness, vec4( ${metalMask} ) )`));
	}
	if (aoMask) {
		src = src.replace("#include <aomap_fragment>", THREE.ShaderChunk.aomap_fragment.replace("texture2D( aoMap, vAoMapUv ).r", `dot( texture2D( aoMap, vAoMapUv ), vec4( ${aoMask} ) )`));
	}
	shader.fragmentShader = src;
}

function maskString(v) {
	return Array.isArray(v) && v.length === 4 ? v.map((x) => Number(x).toFixed(4)).join(", ") : null;
}

const CULL_SIDE = { back: THREE.FrontSide, front: THREE.BackSide, disabled: THREE.DoubleSide };

// Wraps one engine material. Variants of the three.js material exist per primitive kind and per "has vertex color
// attribute" because three.js materials are tied to the attributes of the geometry they draw.
export class IronMaterial {
	constructor(id) {
		this.id = id;
		this.desc = null;
		this.info = null;
		this.variants = new Map();
		this.users = new Set(); // Objects drawn with this material: { object, kind, hasColor }.
		this.renderOrder = 0;
	}

	update(desc) {
		this.desc = desc;
		this.info = analyze(desc);
		this.renderOrder = desc.priority || 0;
		for (const m of this.variants.values()) {
			m.dispose();
		}
		this.variants.clear();
	}

	// kind: "mesh" | "line" | "points". alpha: the transparency of the instance (GeometryInstance3D.transparency).
	get(kind, hasColor, hasTangent, alpha = 1) {
		const a = Math.round(alpha * 100);
		const key = kind + (hasColor ? "c" : "") + (hasTangent ? "t" : "") + (a < 100 ? "a" + a : "");
		let m = this.variants.get(key);
		if (!m) {
			m = this._build(kind, hasColor, hasTangent);
			if (a < 100) {
				m.opacity *= a / 100;
				m.transparent = true;
				m.depthWrite = false;
			}
			this.variants.set(key, m);
		}
		return m;
	}

	// Shaders that write POSITION (screen space effects like the editor's origin lines) cannot be translated at all.
	get hidden() {
		return !!(this.desc && this.info && !this.info.base && this.desc.flags && this.desc.flags.usesPosition);
	}

	get usesColor() {
		return !!(this.desc && this.desc.flags && this.desc.flags.color);
	}

	dispose() {
		for (const m of this.variants.values()) {
			m.dispose();
		}
		this.variants.clear();
	}

	_param(name) {
		return this.desc.params ? this.desc.params[name] : undefined;
	}

	_tex(name, srgb) {
		const t = this.desc.textures ? this.desc.textures[name] : undefined;
		return t ? makeTexture(t, srgb) : null;
	}

	_applyUv(tex, scale, offset) {
		if (tex) {
			if (scale) {
				tex.repeat.set(scale[0], scale[1]);
			}
			if (offset) {
				tex.offset.set(offset[0], offset[1]);
			}
		}
	}

	_common(mat, flags, alpha, kind) {
		const info = this.info;
		const f = flags || {};
		const blend = f.blend || "mix";
		let transparent = !!f.alpha && !f.alphaClip;
		if (blend !== "mix") {
			transparent = true;
		}
		if (alpha < 1) {
			transparent = true;
		}
		mat.side = CULL_SIDE[f.cull || "back"] || THREE.FrontSide;
		if (kind !== "mesh") {
			mat.side = THREE.FrontSide;
		}
		switch (blend) {
			case "add":
				mat.blending = THREE.AdditiveBlending;
				break;
			case "sub":
				mat.blending = THREE.CustomBlending;
				mat.blendEquation = THREE.ReverseSubtractEquation;
				mat.blendSrc = THREE.SrcAlphaFactor;
				mat.blendDst = THREE.OneFactor;
				break;
			case "mul":
				mat.blending = THREE.CustomBlending;
				mat.blendEquation = THREE.AddEquation;
				mat.blendSrc = THREE.DstColorFactor;
				mat.blendDst = THREE.ZeroFactor;
				break;
			case "premul":
				mat.blending = THREE.NormalBlending;
				mat.premultipliedAlpha = true;
				break;
			default:
				mat.blending = THREE.NormalBlending;
		}
		mat.transparent = transparent;
		mat.opacity = Math.min(1, Math.max(0, alpha));
		const depthDraw = f.depthDraw || "opaque";
		mat.depthWrite = depthDraw === "always" || (depthDraw === "opaque" && !transparent);
		const depthTest = f.depthTest || "enabled";
		mat.depthTest = depthTest !== "disabled";
		if (depthTest === "inverted") {
			mat.depthFunc = THREE.GreaterEqualDepth;
		}
		if (f.alphaClip) {
			const threshold = this._param("alpha_scissor_threshold");
			if (threshold !== undefined) {
				mat.alphaTest = Math.max(0.001, threshold);
			} else {
				mat.alphaHash = true;
			}
		}
		mat.name = "iron_material_" + this.id;
		mat.userData.shadowsDisabled = info.shadowsDisabled;
	}

	_build(kind, hasColor, hasTangent) {
		const desc = this.desc;
		if (desc && desc.isDefault) {
			// The material of surfaces without one: the engine's default spatial shader.
			let mat;
			if (kind === "mesh") {
				mat = new THREE.MeshStandardMaterial({ color: new THREE.Color(0.6, 0.6, 0.6), roughness: 0.8, metalness: 0.2, vertexColors: false });
			} else if (kind === "line") {
				mat = new THREE.LineBasicMaterial({ color: 0xffffff, vertexColors: hasColor });
			} else {
				mat = new THREE.PointsMaterial({ color: 0xffffff, vertexColors: hasColor, sizeAttenuation: false });
			}
			mat.name = "iron_default_material";
			return mat;
		}
		if (!desc || desc.valid === false) {
			return this._buildFallback(kind, hasColor, true);
		}
		if (this.info.base) {
			return this._buildBase(kind, hasColor, hasTangent);
		}
		return this._buildFallback(kind, hasColor, false);
	}

	_buildBase(kind, hasColor, hasTangent) {
		const desc = this.desc;
		const info = this.info;
		const flags = desc.flags || {};
		const albedoAlpha = { value: 1 };
		const albedo = this._param("albedo") ? srgbColor(this._param("albedo"), albedoAlpha) : new THREE.Color(1, 1, 1);
		const albedoTex = this._tex("texture_albedo", true);
		const uv1Scale = this._param("uv1_scale");
		const uv1Offset = this._param("uv1_offset");
		this._applyUv(albedoTex, uv1Scale, uv1Offset);
		const vertexColors = hasColor && flags.color;

		if (kind === "points") {
			const mat = new THREE.PointsMaterial({ color: albedo, map: albedoTex, vertexColors, sizeAttenuation: false });
			mat.size = this._param("point_size") || 1;
			this._common(mat, flags, albedoAlpha.value, kind);
			return mat;
		}
		if (kind === "line") {
			const mat = new THREE.LineBasicMaterial({ color: albedo, vertexColors, fog: !flags.fogDisabled });
			this._common(mat, flags, albedoAlpha.value, kind);
			return mat;
		}

		if (flags.unshaded) {
			const mat = new THREE.MeshBasicMaterial({ color: albedo, map: albedoTex, vertexColors });
			this._common(mat, flags, albedoAlpha.value, kind);
			mat.fog = !flags.fogDisabled;
			if (info.billboard) {
				mat.onBeforeCompile = (shader) => patchBillboard(shader, info.billboard, info.keepScale);
				mat.customProgramCacheKey = () => "bb" + info.billboard + info.keepScale;
			}
			return mat;
		}

		const params = desc.params;
		const p = (n, d) => (params[n] !== undefined ? params[n] : d);
		const clearcoat = p("clearcoat", 0);
		const needsPhysical =
			(params.clearcoat !== undefined && clearcoat > 0) ||
			params.sheen_color !== undefined ||
			params.iridescence_factor !== undefined ||
			params.transmission_factor !== undefined ||
			Math.abs(p("specular", 0.5) - 0.5) > 1e-3;
		const mat = needsPhysical ? new THREE.MeshPhysicalMaterial() : new THREE.MeshStandardMaterial();
		mat.color.copy(albedo);
		mat.map = albedoTex;
		mat.vertexColors = vertexColors;
		mat.metalness = p("metallic", 0);
		mat.roughness = p("roughness", 1);

		let roughMask = null;
		let metalMask = null;
		let aoMask = null;
		if (info.orm) {
			const orm = this._tex("texture_orm", false);
			this._applyUv(orm, uv1Scale, uv1Offset);
			mat.roughnessMap = orm;
			mat.metalnessMap = orm;
		} else {
			const metalTex = this._tex("texture_metallic", false);
			const roughTex = this._tex("texture_roughness", false);
			this._applyUv(metalTex, uv1Scale, uv1Offset);
			this._applyUv(roughTex, uv1Scale, uv1Offset);
			mat.metalnessMap = metalTex;
			mat.roughnessMap = roughTex;
			metalMask = maskString(p("metallic_texture_channel"));
			roughMask = info.roughnessMask;
		}
		const aoTex = this._tex(info.orm ? "texture_orm" : "texture_ambient_occlusion", false);
		if (aoTex) {
			this._applyUv(aoTex, info.aoUv2 ? p("uv2_scale") : uv1Scale, info.aoUv2 ? p("uv2_offset") : uv1Offset);
			if (info.aoUv2) {
				aoTex.channel = 1;
			}
			mat.aoMap = aoTex;
			mat.aoMapIntensity = 1;
			if (!info.orm) {
				aoMask = maskString(p("ao_texture_channel"));
			}
		}

		const normalTex = this._tex("texture_normal", false);
		if (normalTex) {
			this._applyUv(normalTex, uv1Scale, uv1Offset);
			mat.normalMap = normalTex;
			const ns = p("normal_scale", 1);
			mat.normalScale.set(ns, ns);
		}

		if (params.emission !== undefined) {
			const emSrgb = srgbColor(params.emission);
			mat.emissive.copy(emSrgb);
			mat.emissiveIntensity = p("emission_energy", 1);
			const emTex = this._tex("texture_emission", true);
			if (emTex) {
				this._applyUv(emTex, uv1Scale, uv1Offset);
				mat.emissiveMap = emTex;
				if (emSrgb.r + emSrgb.g + emSrgb.b === 0) {
					mat.emissive.setRGB(1, 1, 1);
				}
			}
		}

		if (needsPhysical) {
			mat.specularIntensity = Math.min(1, p("specular", 0.5) * 2);
			if (params.clearcoat !== undefined) {
				mat.clearcoat = clearcoat;
				mat.clearcoatRoughness = p("clearcoat_roughness", 0.5);
			}
			if (params.sheen_color !== undefined) {
				mat.sheenColor = srgbColor(params.sheen_color);
				mat.sheenRoughness = p("sheen_roughness", 1);
				mat.sheen = 1;
			}
			if (params.iridescence_factor !== undefined) {
				mat.iridescence = params.iridescence_factor;
				mat.iridescenceIOR = p("iridescence_ior", 1.3);
				mat.iridescenceThicknessRange = [p("iridescence_thickness_min", 100), p("iridescence_thickness_max", 400)];
			}
			if (params.transmission_factor !== undefined) {
				mat.transmission = params.transmission_factor;
				mat.thickness = p("volume_thickness", 0);
			}
		}

		this._common(mat, flags, albedoAlpha.value, kind);
		mat.fog = !flags.fogDisabled;
		if (!flags.envLight && flags.ambientDisabled) {
			mat.envMapIntensity = 0;
		}

		const billboard = info.billboard;
		const keepScale = info.keepScale;
		if (billboard || roughMask || metalMask || aoMask) {
			mat.onBeforeCompile = (shader) => {
				if (billboard) {
					patchBillboard(shader, billboard, keepScale);
				}
				patchChannels(shader, roughMask, metalMask, aoMask);
			};
			mat.customProgramCacheKey = () => `b${billboard}${keepScale}|${roughMask}|${metalMask}|${aoMask}`;
		}
		return mat;
	}

	// Arbitrary shaders: color / texture / vertex color driven.
	_buildFallback(kind, hasColor, invalid) {
		const desc = this.desc || {};
		const flags = desc.flags || {};
		const params = desc.params || {};
		const hints = desc.hints || {};
		let colorName = COLOR_PARAMS.find((n) => isColorArray(params[n]));
		if (!colorName) {
			colorName = Object.keys(params).find((n) => isColorArray(params[n]) && params[n].length === 4);
		}
		const alphaOut = { value: 1 };
		let color = new THREE.Color(1, 1, 1);
		if (colorName) {
			const c = params[colorName];
			color = hints[colorName] === "source_color" ? srgbColor(c, alphaOut) : linearColor(c);
			if (hints[colorName] !== "source_color") {
				alphaOut.value = c.length > 3 ? c[3] : 1;
			}
		} else if (!hasColor || invalid) {
			color = new THREE.Color(0.8, 0.8, 0.8);
		}
		let texName = TEXTURE_PARAMS.find((n) => desc.textures && desc.textures[n]);
		if (!texName && desc.textures) {
			texName = Object.keys(desc.textures)[0];
		}
		const tex = texName ? makeTexture(desc.textures[texName], hints[texName] === "source_color") : null;
		const vertexColors = hasColor;

		let mat;
		if (kind === "points") {
			mat = new THREE.PointsMaterial({ color, map: tex, vertexColors, sizeAttenuation: false });
			mat.size = params.point_size || 1;
		} else if (kind === "line") {
			mat = new THREE.LineBasicMaterial({ color, vertexColors });
		} else if (flags.unshaded || invalid) {
			mat = new THREE.MeshBasicMaterial({ color, map: tex, vertexColors });
		} else {
			mat = new THREE.MeshStandardMaterial({ color, map: tex, vertexColors, roughness: 0.8, metalness: 0 });
		}
		this._common(mat, Object.assign({}, flags, { alphaClip: false }), alphaOut.value, kind);
		return mat;
	}
}
