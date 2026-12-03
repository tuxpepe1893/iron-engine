// Extra coverage for the WebGL2 binding, run by the standalone harness (main.cpp --test). Each case renders
// something that exercises a family of WebGL2 entry points and checks pixels or values. run() returns the list of
// failures (an empty array means everything passed).

import * as THREE from "three";
import { canvas, context } from "iron/gl";

const gl = context;
const failures = [];

function check(name, condition, detail) {
	if (!condition) {
		failures.push(name + (detail !== undefined ? ": " + detail : ""));
	}
}

function near(a, b, tolerance) {
	return Math.abs(a - b) <= tolerance;
}

function pixel(x, y) {
	const data = new Uint8Array(4);
	gl.bindFramebuffer(gl.FRAMEBUFFER, null);
	gl.readPixels(x, y, 1, 1, gl.RGBA, gl.UNSIGNED_BYTE, data);
	return Array.from(data);
}

function checkPixel(name, x, y, expected, tolerance = 3) {
	const p = pixel(x, y);
	check(name, expected.every((v, i) => near(p[i], v, tolerance)), "got [" + p + "], expected [" + expected + "]");
}

function checkNoGLError(name) {
	const error = gl.getError();
	check(name + " (glGetError)", error === 0, "0x" + error.toString(16));
}

function fullscreenQuad(material) {
	const scene = new THREE.Scene();
	scene.add(new THREE.Mesh(new THREE.PlaneGeometry(2, 2), material));
	return scene;
}

const ortho = new THREE.OrthographicCamera(-1, 1, 1, -1, 0, 10);
ortho.position.z = 1;

function checkShims() {
	check("TextDecoder utf-8", new TextDecoder().decode(new Uint8Array([0xe2, 0x82, 0xac, 0x41, 0xf0, 0x9f, 0x98, 0x80])) === "\u20acA\u{1f600}");
	check("TextEncoder round trip", new TextDecoder().decode(new TextEncoder().encode("h\u00e9llo \u20ac \u{1f600}")) === "h\u00e9llo \u20ac \u{1f600}");
	check("performance.now", typeof performance.now() === "number" && performance.now() >= 0);
	check("self and window", self === globalThis && window === globalThis);
	check("fake canvas size", canvas.width === 128 && canvas.height === 128);
	canvas.width = 64;
	check("canvas.width setter reaches the drawing buffer", context.drawingBufferWidth === 64);
	canvas.width = 128;
	check("getContext('webgl2')", canvas.getContext("webgl2") === context && canvas.getContext("2d") === null);
	console.log("console.log from JS works", { a: 1 });
}

export function run() {
	failures.length = 0;
	checkShims();
	const renderer = new THREE.WebGLRenderer({ canvas, context, antialias: false, alpha: false });
	renderer.setPixelRatio(1);
	renderer.setSize(128, 128, false);
	renderer.setClearColor(0x000000, 1);
	checkNoGLError("renderer creation");

	// Context basics.
	check("VERSION string", String(gl.getParameter(gl.VERSION)).startsWith("WebGL 2.0"), gl.getParameter(gl.VERSION));
	check("drawing buffer size", gl.drawingBufferWidth === 128 && gl.drawingBufferHeight === 128);
	check("getSupportedExtensions", gl.getSupportedExtensions().includes("EXT_color_buffer_float"));
	check("getExtension unknown", gl.getExtension("WEBGL_does_not_exist") === null);
	check("getExtension lose_context", typeof gl.getExtension("WEBGL_lose_context").loseContext === "function");
	check("MAX_TEXTURE_SIZE", gl.getParameter(gl.MAX_TEXTURE_SIZE) >= 2048);
	check("MAX_VARYING_VECTORS", gl.getParameter(gl.MAX_VARYING_VECTORS) >= 8);
	check("shader precision", gl.getShaderPrecisionFormat(gl.FRAGMENT_SHADER, gl.HIGH_FLOAT).precision > 0);

	// 1. DataTexture upload (texStorage2D + texSubImage2D), nearest filtering, four quadrants.
	{
		const data = new Uint8Array([255, 0, 0, 255, 0, 255, 0, 255, 0, 0, 255, 255, 255, 255, 0, 255]);
		const texture = new THREE.DataTexture(data, 2, 2, THREE.RGBAFormat);
		texture.magFilter = THREE.NearestFilter;
		texture.minFilter = THREE.NearestFilter;
		texture.generateMipmaps = false;
		texture.needsUpdate = true;
		renderer.setRenderTarget(null);
		renderer.render(fullscreenQuad(new THREE.MeshBasicMaterial({ map: texture, toneMapped: false })), ortho);
		checkPixel("DataTexture bottom-left", 32, 32, [255, 0, 0, 255]);
		checkPixel("DataTexture bottom-right", 96, 32, [0, 255, 0, 255]);
		checkPixel("DataTexture top-left", 32, 96, [0, 0, 255, 255]);
		checkPixel("DataTexture top-right", 96, 96, [255, 255, 0, 255]);
		texture.dispose();
		checkNoGLError("DataTexture");
	}

	// 2. Mipmapped texture (generateMipmap) with trilinear filtering.
	{
		const size = 64;
		const data = new Uint8Array(size * size * 4);
		for (let i = 0; i < size * size; i++) {
			data.set([200, 100, 50, 255], i * 4);
		}
		const texture = new THREE.DataTexture(data, size, size, THREE.RGBAFormat);
		texture.minFilter = THREE.LinearMipmapLinearFilter;
		texture.generateMipmaps = true;
		texture.needsUpdate = true;
		renderer.render(fullscreenQuad(new THREE.MeshBasicMaterial({ map: texture, toneMapped: false })), ortho);
		checkPixel("mipmapped texture", 64, 64, [229, 168, 122, 255], 3); // sRGB encoded output
		texture.dispose();
		checkNoGLError("mipmaps");
	}

	// 3. Float render target (EXT_color_buffer_float) and readRenderTargetPixels with floats.
	{
		const target = new THREE.WebGLRenderTarget(16, 16, { type: THREE.FloatType, format: THREE.RGBAFormat, depthBuffer: false });
		const color = new THREE.Color().setRGB(0.5, 0.25, 2.0, THREE.LinearSRGBColorSpace);
		renderer.setRenderTarget(target);
		renderer.render(fullscreenQuad(new THREE.MeshBasicMaterial({ color, toneMapped: false })), ortho);
		const out = new Float32Array(4);
		renderer.readRenderTargetPixels(target, 8, 8, 1, 1, out);
		check("float render target", near(out[0], 0.5, 0.01) && near(out[1], 0.25, 0.01) && near(out[2], 2.0, 0.01), "got [" + Array.from(out) + "]");
		renderer.setRenderTarget(null);
		target.dispose();
		checkNoGLError("float render target");
	}

	// 4. Multisampled render target (renderbufferStorageMultisample + blitFramebuffer resolve).
	{
		const target = new THREE.WebGLRenderTarget(32, 32, { samples: 4 });
		renderer.setRenderTarget(target);
		renderer.setClearColor(0x00ff00, 1);
		renderer.clear();
		renderer.render(fullscreenQuad(new THREE.MeshBasicMaterial({ color: 0xff0000, toneMapped: false })), ortho);
		const out = new Uint8Array(4);
		renderer.readRenderTargetPixels(target, 16, 16, 1, 1, out);
		check("MSAA render target", out[0] > 240 && out[1] < 15 && out[2] < 15, "got [" + Array.from(out) + "]");
		renderer.setRenderTarget(null);
		renderer.setClearColor(0x000000, 1);
		target.dispose();
		checkNoGLError("MSAA render target");
	}

	// 5. Depth texture render target + shadow map (depth textures, PCF sampler2DShadow, comparison mode).
	{
		renderer.shadowMap.enabled = true;
		const scene = new THREE.Scene();
		const floor = new THREE.Mesh(new THREE.PlaneGeometry(10, 10), new THREE.MeshStandardMaterial({ color: 0xffffff }));
		floor.rotation.x = -Math.PI / 2;
		floor.receiveShadow = true;
		scene.add(floor);
		const box = new THREE.Mesh(new THREE.BoxGeometry(1, 1, 1), new THREE.MeshStandardMaterial({ color: 0xffffff }));
		box.position.y = 1.5;
		box.castShadow = true;
		scene.add(box);
		const light = new THREE.DirectionalLight(0xffffff, 3);
		light.position.set(6, 6, 0);
		light.castShadow = true;
		light.shadow.mapSize.set(256, 256);
		scene.add(light);
		const camera = new THREE.PerspectiveCamera(40, 1, 0.1, 100);
		camera.position.set(0, 12, 0.5);
		camera.lookAt(0, 0, 0);
		renderer.render(scene, camera);
		const shadowed = pixel(35, 64);
		const lit = pixel(110, 64);
		check("shadow map", shadowed[0] < lit[0] * 0.8, "shadowed [" + shadowed + "], lit [" + lit + "]");
		renderer.shadowMap.enabled = false;
		checkNoGLError("shadow map");
	}

	// 6. Instancing, points (gl_PointSize) and lines.
	{
		const scene = new THREE.Scene();
		const instanced = new THREE.InstancedMesh(new THREE.PlaneGeometry(0.5, 0.5), new THREE.MeshBasicMaterial({ color: 0xff00ff, toneMapped: false }), 2);
		const m = new THREE.Matrix4();
		instanced.setMatrixAt(0, m.makeTranslation(-0.5, -0.5, 0));
		instanced.setMatrixAt(1, m.makeTranslation(0.5, 0.5, 0));
		scene.add(instanced);
		const points = new THREE.Points(
			new THREE.BufferGeometry().setAttribute("position", new THREE.Float32BufferAttribute([0.5, -0.5, 0], 3)),
			new THREE.PointsMaterial({ color: 0x00ffff, size: 16, sizeAttenuation: false, toneMapped: false })
		);
		scene.add(points);
		renderer.render(scene, ortho);
		checkPixel("instanced mesh 0", 32, 32, [255, 0, 255, 255]);
		checkPixel("instanced mesh 1", 96, 96, [255, 0, 255, 255]);
		checkPixel("point sprite", 96, 32, [0, 255, 255, 255]);
		checkNoGLError("instancing and points");
	}

	// 7. Uniform buffer objects (getUniformBlockIndex, uniformBlockBinding, bindBufferBase, bufferData).
	{
		const group = new THREE.UniformsGroup();
		group.setName("ColorBlock");
		group.add(new THREE.Uniform(new THREE.Vector4(0.0, 1.0, 0.0, 1.0)));
		const material = new THREE.ShaderMaterial({
			uniformsGroups: [group],
			vertexShader: "void main() { gl_Position = vec4(position, 1.0); }",
			fragmentShader: "uniform ColorBlock { vec4 blockColor; };\nvoid main() { gl_FragColor = blockColor; }",
		});
		renderer.render(fullscreenQuad(material), ortho);
		checkPixel("uniform buffer object", 64, 64, [0, 255, 0, 255]);
		checkNoGLError("uniform buffer object");
	}

	// 8. 2D array texture (texStorage3D + texSubImage3D) and 3D texture.
	{
		const layers = 2;
		const data = new Uint8Array(2 * 2 * layers * 4);
		for (let l = 0; l < layers; l++) {
			for (let i = 0; i < 4; i++) {
				data.set(l === 0 ? [255, 0, 0, 255] : [0, 0, 255, 255], (l * 4 + i) * 4);
			}
		}
		const array = new THREE.DataArrayTexture(data, 2, 2, layers);
		array.format = THREE.RGBAFormat;
		array.minFilter = THREE.NearestFilter;
		array.magFilter = THREE.NearestFilter;
		array.generateMipmaps = false;
		array.needsUpdate = true;
		const material = new THREE.ShaderMaterial({
			uniforms: { tex: { value: array }, layer: { value: 1 } },
			vertexShader: "varying vec2 vUv;\nvoid main() { vUv = uv; gl_Position = vec4(position, 1.0); }",
			fragmentShader: "precision highp sampler2DArray;\nuniform sampler2DArray tex;\nuniform int layer;\nvarying vec2 vUv;\nvoid main() { gl_FragColor = texture(tex, vec3(vUv, float(layer))); }",
		});
		renderer.render(fullscreenQuad(material), ortho);
		checkPixel("2D array texture layer 1", 64, 64, [0, 0, 255, 255]);
		material.uniforms.layer.value = 0;
		renderer.render(fullscreenQuad(material), ortho);
		checkPixel("2D array texture layer 0", 64, 64, [255, 0, 0, 255]);
		array.dispose();

		const volume = new THREE.Data3DTexture(new Uint8Array([10, 20, 30, 40, 50, 60, 70, 80]), 2, 2, 2);
		volume.format = THREE.RedFormat;
		volume.type = THREE.UnsignedByteType;
		volume.minFilter = THREE.NearestFilter;
		volume.magFilter = THREE.NearestFilter;
		volume.unpackAlignment = 1;
		volume.needsUpdate = true;
		const volumeMaterial = new THREE.ShaderMaterial({
			uniforms: { tex: { value: volume } },
			vertexShader: "varying vec2 vUv;\nvoid main() { vUv = uv; gl_Position = vec4(position, 1.0); }",
			fragmentShader: "precision highp sampler3D;\nuniform sampler3D tex;\nvarying vec2 vUv;\nvoid main() { gl_FragColor = vec4(texture(tex, vec3(0.9, 0.9, 0.9)).r * 255.0 / 100.0, 0.0, 0.0, 1.0); }",
		});
		renderer.render(fullscreenQuad(volumeMaterial), ortho);
		checkPixel("3D texture", 64, 64, [Math.round(255 * 0.8), 0, 0, 255], 4);
		volume.dispose();
		checkNoGLError("array and 3D textures");
	}

	// 9. Cube render target (framebufferTexture2D on cube faces) and a PMREM-style environment.
	{
		const cubeTarget = new THREE.WebGLCubeRenderTarget(16);
		const cubeCamera = new THREE.CubeCamera(0.1, 10, cubeTarget);
		const scene = new THREE.Scene();
		scene.background = new THREE.Color(0xff8000);
		cubeCamera.update(renderer, scene);
		check("cube render target texture", cubeTarget.texture.isCubeTexture === true);
		const material = new THREE.MeshBasicMaterial({ envMap: cubeTarget.texture, toneMapped: false });
		const mesh = new THREE.Mesh(new THREE.SphereGeometry(0.5, 16, 16), material);
		const reflect = new THREE.Scene();
		reflect.add(mesh);
		const camera = new THREE.PerspectiveCamera(40, 1, 0.1, 100);
		camera.position.z = 3;
		renderer.render(reflect, camera);
		checkPixel("cube map reflection", 64, 64, [255, 128, 0, 255], 4);
		cubeTarget.dispose();
		checkNoGLError("cube render target");
	}

	// 10. Compile errors surface through getShaderInfoLog.
	{
		const shader = gl.createShader(gl.FRAGMENT_SHADER);
		gl.shaderSource(shader, "#version 300 es\nprecision highp float;\nout vec4 c;\nvoid main() { c = nonsense; }\n");
		gl.compileShader(shader);
		check("compile error status", gl.getShaderParameter(shader, gl.COMPILE_STATUS) === false);
		check("compile error log", gl.getShaderInfoLog(shader).length > 0);
		check("getShaderSource", gl.getShaderSource(shader).includes("nonsense"));
		gl.deleteShader(shader);
		check("wrong object type throws", (() => {
			try {
				gl.bindBuffer(gl.ARRAY_BUFFER, shader);
				return false;
			} catch (e) {
				return e instanceof TypeError;
			}
		})());
		check("null buffer is accepted", (() => {
			gl.bindBuffer(gl.ARRAY_BUFFER, null);
			return true;
		})());
		gl.getError();
	}

	renderer.dispose();
	return failures.slice();
}
