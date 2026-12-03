// Exercises iron/bridge (the three.js scene renderer) with synthetic frames, run by the standalone harness
// (main.cpp --test bridge_test.js): lit and shadowed geometry, sky, transparent background, flipped output.
// run() returns the list of failures (an empty array means everything passed).

import * as THREE from "three";
import { context } from "iron/gl";
import { render } from "iron/bridge";

const gl = context;
const failures = [];
const SIZE = 128;

function check(name, condition, detail) {
	if (!condition) {
		failures.push(name + (detail !== undefined ? ": " + detail : ""));
	}
}

function pixels() {
	const data = new Uint8Array(SIZE * SIZE * 4);
	gl.bindFramebuffer(gl.FRAMEBUFFER, null);
	gl.readPixels(0, 0, SIZE, SIZE, gl.RGBA, gl.UNSIGNED_BYTE, data);
	return data;
}

// y is measured from the top of the image (readPixels starts at the bottom row).
function px(data, x, y) {
	const i = ((SIZE - 1 - y) * SIZE + x) * 4;
	return [data[i], data[i + 1], data[i + 2], data[i + 3]];
}

function lum(p) {
	return (p[0] + p[1] + p[2]) / 3;
}

function surfaceFrom(geometry, material) {
	// Godot meshes have clockwise front faces.
	const index = geometry.index ? Int32Array.from(geometry.index.array) : undefined;
	for (let i = 0; i + 2 < index.length; i += 3) {
		const t = index[i + 1];
		index[i + 1] = index[i + 2];
		index[i + 2] = t;
	}
	geometry.computeBoundingBox();
	const b = geometry.boundingBox;
	return {
		prim: 3,
		pos: Float32Array.from(geometry.attributes.position.array),
		nrm: Float32Array.from(geometry.attributes.normal.array),
		uv: Float32Array.from(geometry.attributes.uv.array),
		idx: index,
		aabb: [b.min.x, b.min.y, b.min.z, b.max.x - b.min.x, b.max.y - b.min.y, b.max.z - b.min.z],
		mat: material,
	};
}

function standardMaterial(id, color, extra) {
	return Object.assign(
		{
			id,
			valid: true,
			code: "// NOTE: Shader automatically converted from Iron's StandardMaterial3D.\nshader_type spatial;",
			priority: 0,
			next: -1,
			flags: { blend: "mix", depthDraw: "opaque", depthTest: "enabled", cull: "back", unshaded: false, alpha: false, alphaClip: false, color: false },
			params: { albedo: color, roughness: 0.8, metallic: 0 },
			hints: { albedo: "source_color" },
			textures: {},
		},
		extra || {}
	);
}

const camera = new THREE.PerspectiveCamera(50, 1, 0.1, 100);
camera.position.set(0, 3, 9);
camera.lookAt(0, 1.4, 0);
camera.updateMatrixWorld();

function sunTransform() {
	const m = new THREE.Matrix4();
	m.lookAt(new THREE.Vector3(0, 0, 0), new THREE.Vector3(-0.35, -1, -0.25).normalize(), new THREE.Vector3(0, 1, 0));
	m.setPosition(0, 10, 0);
	return Array.from(m.elements);
}

function baseFrame() {
	return {
		size: [SIZE, SIZE],
		region: null,
		camera: { world: Array.from(camera.matrixWorld.elements), proj: Array.from(camera.projectionMatrix.elements), ortho: false, near: 0.1, far: 100 },
		transparent: false,
		clear: [0.1, 0.1, 0.1, 1],
		flipY: false,
		env: null,
		visible: Int32Array.of(1, 2),
		lights: [],
		directionalShadowSize: 2048,
		shadowCasters: {},
		skies: [],
		time: 0,
		debug: 0,
		meshes: [],
		materials: [],
		multimeshes: [],
		skeletons: [],
		instances: [],
		moved: { ids: new Int32Array(0), xforms: new Float32Array(0) },
		freed: { instances: new Int32Array(0), meshes: new Int32Array(0), materials: new Int32Array(0), multimeshes: new Int32Array(0), skeletons: new Int32Array(0), skies: new Int32Array(0), lights: new Int32Array(0) },
	};
}

function sceneFrame(overrides) {
	const frame = baseFrame();
	const plane = new THREE.PlaneGeometry(12, 12);
	plane.rotateX(-Math.PI / 2);
	const box = new THREE.BoxGeometry(1.5, 1.5, 1.5);
	frame.materials = [standardMaterial(1, [0.5, 0.6, 0.4, 1]), standardMaterial(2, [0.8, 0.15, 0.15, 1])];
	frame.meshes = [
		{ id: 1, bsRelative: false, surfaces: [surfaceFrom(plane, 1)] },
		{ id: 2, bsRelative: false, surfaces: [surfaceFrom(box, 2)] },
	];
	const identity = Array.from(new THREE.Matrix4().elements);
	const boxPos = Array.from(new THREE.Matrix4().makeTranslation(0, 0.75, 0).elements);
	frame.instances = [
		{ id: 1, mesh: 1, mm: 0, mats: new Int32Array(0), override: -1, overlay: -1, skel: 0, alpha: 1, layers: 1, xform: identity },
		{ id: 2, mesh: 2, mm: 0, mats: new Int32Array(0), override: -1, overlay: -1, skel: 0, alpha: 1, layers: 1, xform: boxPos },
	];
	return Object.assign(frame, overrides || {});
}

function sun(shadow) {
	return {
		id: 1,
		type: 0,
		xform: sunTransform(),
		color: [1, 1, 1, 1],
		energy: 1,
		range: 0,
		attenuation: 1,
		spotAngle: 0,
		spotAttenuation: 1,
		size: 0.5,
		shadow,
		shadowOpacity: 1,
		shadowBias: 0.1,
		shadowNormalBias: 1,
		shadowBlur: 1,
		shadowMaxDistance: 100,
		skyMode: 0,
	};
}

function skyEnv() {
	return {
		bg: 2,
		color: [0.3, 0.3, 0.3, 1],
		bgEnergy: 1,
		sky: 1,
		skyBasis: [1, 0, 0, 0, 1, 0, 0, 0, 1],
		ambient: { source: 0, color: [0, 0, 0, 1], energy: 1, skyContribution: 1 },
		tone: { mapper: 3, exposure: 1, white: 1 },
		fog: { enabled: false, mode: 0, color: [1, 1, 1, 1], energy: 1, density: 0, begin: 0, end: 100 },
	};
}

const skyDesc = {
	id: 1,
	version: 1,
	material: {
		valid: true,
		code: "shader_type sky; uniform vec4 sky_top_color : source_color;",
		params: { sky_top_color: [0.2, 0.4, 0.9, 1], sky_horizon_color: [0.7, 0.8, 0.9, 1], inv_sky_curve: 4, ground_bottom_color: [0.2, 0.17, 0.13, 1], ground_horizon_color: [0.6, 0.6, 0.6, 1], inv_ground_curve: 30, sun_angle_max: 0.877, inv_sun_curve: 22.78, exposure: 1 },
		hints: {},
		textures: {},
	},
};

function checkNoGLError(name) {
	const error = gl.getError();
	check(name + " (glGetError)", error === 0, "0x" + error.toString(16));
}

function countPixels(data, predicate) {
	let n = 0;
	for (let i = 0; i < data.length; i += 4) {
		if (predicate(data[i], data[i + 1], data[i + 2], data[i + 3])) {
			n++;
		}
	}
	return n;
}

function omni(x, y, z, color, energy) {
	return {
		id: 2,
		type: 1,
		xform: Array.from(new THREE.Matrix4().makeTranslation(x, y, z).elements),
		color,
		energy,
		range: 8,
		attenuation: 1,
		spotAngle: 0,
		spotAttenuation: 1,
		size: 0,
		shadow: false,
		shadowOpacity: 1,
		shadowBias: 0.1,
		shadowNormalBias: 1,
		shadowBlur: 1,
		shadowMaxDistance: 0,
		skyMode: 0,
	};
}

function spot(shadow) {
	const m = new THREE.Matrix4();
	m.lookAt(new THREE.Vector3(0, 0, 0), new THREE.Vector3(0, -1, -0.2).normalize(), new THREE.Vector3(0, 0, -1));
	m.setPosition(2, 6, 1);
	return Object.assign(omni(0, 0, 0, [1, 1, 1, 1], 4), { id: 3, type: 2, xform: Array.from(m.elements), spotAngle: 30, range: 15, shadow });
}

function isRed(r, g, b) {
	return r > g * 2 && r > b * 2 && r > 60;
}

export function runExtra() {
	const identity = Array.from(new THREE.Matrix4().elements);
	const env = skyEnv();
	const common = { lights: [sun(false)], env, skies: [skyDesc] };

	// Lines: unshaded, vertex colored.
	{
		const frame = sceneFrame(common);
		const lines = [];
		const colors = [];
		for (let i = 0; i < 20; i++) {
			lines.push(-3, 0.05 + i * 0.1, 1, 3, 0.05 + i * 0.1, 1);
			colors.push(1, 0, 0, 1, 1, 0, 0, 1);
		}
		frame.materials.push({
			id: 5,
			valid: true,
			code: "// NOTE: Shader automatically converted from Iron's StandardMaterial3D.\nshader_type spatial;\nrender_mode unshaded;",
			priority: 0,
			next: -1,
			flags: { blend: "mix", depthDraw: "opaque", depthTest: "enabled", cull: "back", unshaded: true, alpha: false, color: true },
			params: { albedo: [1, 1, 1, 1] },
			hints: { albedo: "source_color" },
			textures: {},
		});
		frame.meshes.push({ id: 5, bsRelative: false, surfaces: [{ prim: 1, pos: Float32Array.from(lines), col: Float32Array.from(colors), aabb: [-3, 0, 1, 6, 2, 0], mat: 5 }] });
		frame.instances.push({ id: 5, mesh: 5, mm: 0, mats: new Int32Array(0), override: -1, overlay: -1, skel: 0, alpha: 1, layers: 1, xform: identity });
		frame.visible = Int32Array.of(1, 2, 5);
		render(frame);
		const img = pixels();
		const red = countPixels(img, (r, g, b) => r > 200 && g < 50 && b < 50);
		console.log("line pixels: " + red);
		check("lines are drawn with vertex colors", red > 30, red);
		checkNoGLError("lines frame");
	}

	// Multimesh: three boxes.
	{
		const frame = sceneFrame(common);
		const box = new THREE.BoxGeometry(0.8, 0.8, 0.8);
		frame.meshes.push({ id: 6, bsRelative: false, surfaces: [surfaceFrom(box, 2)] });
		const data = new Float32Array(3 * 16);
		for (let i = 0; i < 3; i++) {
			data.set([1, 0, 0, -3 + i * 3, 0, 1, 0, 2.2, 0, 0, 1, 0, 0, 0, 1, 1], i * 16);
		}
		frame.multimeshes.push({ id: 1, mesh: 6, count: 3, capacity: 3, stride: 16, hasColor: true, colorOffset: 12, data });
		frame.instances.push({ id: 6, mesh: 6, mm: 1, mats: new Int32Array(0), override: -1, overlay: -1, skel: 0, alpha: 1, layers: 1, xform: identity });
		frame.visible = Int32Array.of(1, 6);
		render(frame);
		const img = pixels();
		const red = countPixels(img, isRed);
		console.log("multimesh red pixels: " + red);
		check("multimesh draws instances", red > 150, red);
		checkNoGLError("multimesh frame");
	}

	// Skinned mesh: the bone lifts the box out of the view.
	{
		const frame = sceneFrame(common);
		const box = new THREE.BoxGeometry(1.5, 1.5, 1.5);
		const s = surfaceFrom(box, 2);
		const n = s.pos.length / 3;
		s.bones = new Int32Array(n * 4);
		s.weights = new Float32Array(n * 4);
		for (let i = 0; i < n; i++) {
			s.weights[i * 4] = 1;
		}
		frame.meshes[1] = { id: 2, bsRelative: false, surfaces: [s] };
		frame.skeletons.push({ id: 1, bones: Float32Array.of(1, 0, 0, 0, 0, 1, 0, 40, 0, 0, 1, 0) });
		frame.instances[1].skel = 1;
		render(frame);
		const img = pixels();
		const red = countPixels(img, isRed);
		console.log("skinned red pixels: " + red);
		check("skinned mesh follows its bone", red < 20, red);
		checkNoGLError("skinned frame");
	}

	// Omni light tints the floor.
	{
		const frame = sceneFrame({ lights: [sun(false), omni(2.5, 1, 2, [1, 0, 0, 1], 3)], env, skies: [skyDesc] });
		render(frame);
		const img = pixels();
		const red = countPixels(img, (r, g, b) => r > 150 && r > g * 1.6 && r > b * 1.6);
		console.log("omni red pixels: " + red);
		check("omni light reddens the floor", red > 100, red);
		checkNoGLError("omni frame");
	}

	// Spot light with shadow, no ambient.
	{
		const e = skyEnv();
		e.ambient = { source: 1, color: [0, 0, 0, 1], energy: 1, skyContribution: 1 };
		const frame = sceneFrame({ lights: [spot(true)], env: e, skies: [skyDesc] });
		render(frame);
		const img = pixels();
		const lit = countPixels(img, (r, g, b) => g > 80 && g > b);
		console.log("spot lit pixels: " + lit);
		check("spot light lights the scene", lit > 200, lit);
		checkNoGLError("spot frame");
	}

	// Exponential fog whitens the distance.
	{
		const e = skyEnv();
		e.fog = { enabled: true, mode: 0, color: [1, 1, 1, 1], energy: 1, density: 0.15, begin: 0, end: 100 };
		render(sceneFrame({ lights: [sun(false)], env: e, skies: [skyDesc] }));
		const fogged = pixels();
		render(sceneFrame(common));
		const clear = pixels();
		let brighter = 0;
		for (let i = 0; i < fogged.length; i += 4) {
			if (fogged[i] > clear[i] + 40 && fogged[i + 1] > clear[i + 1] + 40) {
				brighter++;
			}
		}
		console.log("fogged pixels: " + brighter);
		check("fog brightens the floor", brighter > 300, brighter);
		checkNoGLError("fog frame");
	}



	// Blend shape: weight 1 moves the box out of the view.
	{
		const frame = sceneFrame(common);
		const box = new THREE.BoxGeometry(1.5, 1.5, 1.5);
		const s = surfaceFrom(box, 2);
		const shifted = Float32Array.from(s.pos);
		for (let i = 1; i < shifted.length; i += 3) {
			shifted[i] += 40;
		}
		s.morph = [{ pos: shifted }];
		frame.meshes[1] = { id: 2, bsRelative: false, surfaces: [s] };
		frame.instances[1].bw = Float32Array.of(1);
		render(frame);
		let red = countPixels(pixels(), isRed);
		check("blend shape weight 1 moves the box", red < 20, red);
		frame.meshes = [];
		frame.materials = [];
		frame.instances[1].bw = Float32Array.of(0);
		render(frame);
		red = countPixels(pixels(), isRed);
		check("blend shape weight 0 keeps the box", red > 200, red);
		checkNoGLError("blend shape frame");
	}

	// Material override: the red box becomes blue.
	{
		const frame = sceneFrame(common);
		frame.materials.push(standardMaterial(9, [0.1, 0.2, 0.9, 1]));
		frame.instances[1].override = 9;
		render(frame);
		const img = pixels();
		const blue = countPixels(img, (r, g, b) => b > r * 2 && b > g * 1.5 && b > 80);
		const red = countPixels(img, isRed);
		check("material override", blue > 200 && red < 20, blue + " blue, " + red + " red");
	}

	// Instance transparency makes the box see through.
	{
		const frame = sceneFrame(common);
		frame.instances[1].alpha = 0.2;
		render(frame);
		const red = countPixels(pixels(), isRed);
		const opaque = (() => {
			render(sceneFrame(common));
			return countPixels(pixels(), isRed);
		})();
		check("instance transparency", red < opaque * 0.6, red + " vs " + opaque);
	}

	// Metallic sphere reflects the sky (PMREM) while the background is black.
	{
		const e = skyEnv();
		e.bg = 1;
		e.color = [0, 0, 0, 1];
		e.ambient.source = 3;
		const frame = sceneFrame({ lights: [], env: e, skies: [skyDesc], flipY: true });
		const sphere = new THREE.SphereGeometry(1.2, 32, 16);
		frame.materials.push(standardMaterial(7, [1, 1, 1, 1], { params: { albedo: [1, 1, 1, 1], roughness: 0.25, metallic: 1 } }));
		frame.meshes.push({ id: 7, bsRelative: false, surfaces: [surfaceFrom(sphere, 7)] });
		frame.instances.push({ id: 7, mesh: 7, mm: 0, mats: new Int32Array(0), override: -1, overlay: -1, skel: 0, alpha: 1, layers: 1, xform: Array.from(new THREE.Matrix4().makeTranslation(0, 1.4, 0).elements) });
		frame.visible = Int32Array.of(7);
		render(frame);
		const img = pixels();
		const bright = countPixels(img, (r, g, b) => r + g + b > 150);
		console.log("metal sphere bright pixels: " + bright);
		check("metal sphere reflects the sky", bright > 300, bright);
		const diffuse = sceneFrame({ lights: [], env: e, skies: [skyDesc] });
		diffuse.visible = Int32Array.of(1, 2);
		render(diffuse);
		const lit = countPixels(pixels(), (r, g, b) => r + g + b > 100);
		console.log("ambient lit pixels: " + lit);
		check("sky ambient lights diffuse surfaces", lit > 1000, lit);
		checkNoGLError("metal frame");
	}

	// Orthographic camera.
	{
		const frame = sceneFrame(common);
		const o = new THREE.OrthographicCamera(-6, 6, 6, -6, 0.1, 100);
		o.position.set(0, 10, 0);
		o.lookAt(0, 0, 0);
		o.updateMatrixWorld();
		frame.camera = { world: Array.from(o.matrixWorld.elements), proj: Array.from(o.projectionMatrix.elements), ortho: true, near: 0.1, far: 100 };
		render(frame);
		const img = pixels();
		const red = countPixels(img, isRed);
		console.log("ortho red pixels: " + red);
		check("orthographic camera sees the box from above", red > 100, red);
		checkNoGLError("ortho frame");
	}
}

export function run() {
	// 1. No light, no environment: black objects over the clear color.
	render(sceneFrame());
	let img = pixels();
	checkNoGLError("unlit frame");
	const clearPx = px(img, 4, 4);
	check("clear color", Math.abs(clearPx[0] - 26) < 3, clearPx);
	const centerPx = px(img, 64, 60);
	check("unlit objects are dark", lum(centerPx) < 40, centerPx);

	// 2. Sun without shadow, sky ambient.
	const sunStats = render(sceneFrame({ lights: [sun(false)], env: skyEnv(), skies: [skyDesc] }));
	img = pixels();
	checkNoGLError("sun and sky frame");
	check("render info: main pass draw calls", sunStats.calls >= 2, JSON.stringify(sunStats));
	check("render info: main pass primitives", sunStats.primitives >= 24, JSON.stringify(sunStats));
	check("render info: no shadow pass without shadows", sunStats.shadowCalls === 0 && sunStats.shadowObjects === 0, JSON.stringify(sunStats));
	const sky = px(img, 4, 4);
	check("sky is blue", sky[2] > sky[0] && sky[2] > 100, sky);
	const floor = px(img, 20, 110);
	const top = px(img, 64, 72);
	console.log("sun frame sky=" + sky + " floor=" + floor + " box top=" + top);
	check("floor is lit", lum(floor) > 60, floor);
	check("box top is lit red", top[0] > top[1] * 2 && top[0] > 60, top);
	const noShadow = img;

	// 3. Same with the shadow: some pixels get darker.
	const shadowStats = render(sceneFrame({ lights: [sun(true)], env: skyEnv(), skies: [skyDesc] }));
	img = pixels();
	checkNoGLError("shadow frame");
	check("render info: shadow pass draw calls", shadowStats.shadowCalls >= 2 && shadowStats.shadowPrimitives === 14, JSON.stringify(shadowStats));
	check("render info: shadow objects", shadowStats.shadowObjects === 2, JSON.stringify(shadowStats));
	check("render info: main pass excludes the shadow pass", shadowStats.calls === sunStats.calls, JSON.stringify([shadowStats, sunStats]));

	// The number of shadowed directional lights follows frame.settings.maxDirectionalShadows.
	{
		const second = Object.assign(sun(true), { id: 2 });
		const settings = { shadowFilter: 1, maxDirectionalShadows: 1, pmremSize: 256 };
		const one = render(sceneFrame({ lights: [sun(true), second], env: skyEnv(), skies: [skyDesc], settings }));
		check("one shadowed directional light", one.shadowObjects === 2, JSON.stringify(one));
		settings.maxDirectionalShadows = 2;
		const two = render(sceneFrame({ lights: [sun(true), second], env: skyEnv(), skies: [skyDesc], settings }));
		check("two shadowed directional lights", two.shadowObjects === 4, JSON.stringify(two));
		settings.pmremSize = 512;
		render(sceneFrame({ lights: [sun(true), second], env: skyEnv(), skies: [skyDesc], settings }));
		checkNoGLError("pmrem size frame");
		render(sceneFrame({ lights: [sun(true)], env: skyEnv(), skies: [skyDesc], settings: { shadowFilter: 1, maxDirectionalShadows: 2, pmremSize: 256 } }));
	}
	let darker = 0;
	for (let i = 0; i < img.length; i += 4) {
		if (noShadow[i] - img[i] > 20 && noShadow[i + 1] - img[i + 1] > 20) {
			darker++;
		}
	}
	console.log("shadowed pixels: " + darker);
	check("shadow darkens the floor", darker > 30, darker);

	// 4. Transparent background.
	render(sceneFrame({ transparent: true, lights: [sun(false)], env: skyEnv(), skies: [skyDesc] }));
	img = pixels();
	check("transparent background", px(img, 4, 4)[3] === 0, px(img, 4, 4));
	check("objects stay opaque", px(img, 64, 72)[3] === 255, px(img, 64, 72));

	// 5. Flipped output: the sky (top of the image) ends at the bottom.
	render(sceneFrame({ flipY: true, lights: [sun(false)], env: skyEnv(), skies: [skyDesc] }));
	img = pixels();
	const flippedTop = px(img, 4, SIZE - 5);
	check("flipY puts the sky at the bottom", flippedTop[2] > flippedTop[0] && flippedTop[2] > 100, flippedTop);
	const flippedFloor = px(img, 20, SIZE - 111);
	check("flipY keeps the winding (floor visible)", lum(flippedFloor) > 60, flippedFloor);

	// 6. Moving an instance and freeing another.
	const moved = sceneFrame({ lights: [sun(false)], env: skyEnv(), skies: [skyDesc], meshes: [], materials: [], instances: [] });
	moved.moved = { ids: Int32Array.of(2), xforms: Float32Array.from(new THREE.Matrix4().makeTranslation(30, 0.75, 0).elements) };
	render(moved);
	img = pixels();
	check("moved box leaves the center", px(img, 64, 72)[0] < px(img, 20, 110)[0] + 40 && !(px(img, 64, 72)[0] > px(img, 64, 72)[1] * 2), px(img, 64, 72));
	checkNoGLError("moved frame");

	runExtra();
	return failures;
}
