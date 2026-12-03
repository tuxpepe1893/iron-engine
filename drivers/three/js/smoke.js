// Smoke test used by the runtime tests: renders a lit red cube in front of a blue background into the current
// default framebuffer (see ThreeRuntime::set_default_framebuffer).

import * as THREE from "three";
import { canvas, context } from "iron/gl";

export function renderTestScene(width, height) {
	const renderer = new THREE.WebGLRenderer({ canvas, context, antialias: false, alpha: false });
	renderer.setPixelRatio(1);
	renderer.setSize(width, height, false);
	renderer.setClearColor(0x0000ff, 1);

	const scene = new THREE.Scene();
	const camera = new THREE.PerspectiveCamera(45, width / height, 0.1, 100);
	camera.position.set(0, 0, 5);
	camera.lookAt(0, 0, 0);

	const cube = new THREE.Mesh(
		new THREE.BoxGeometry(1.6, 1.6, 1.6),
		new THREE.MeshStandardMaterial({ color: 0xff0000, roughness: 0.55, metalness: 0.0 })
	);
	cube.rotation.set(0.45, 0.65, 0.0);
	scene.add(cube);

	const sun = new THREE.DirectionalLight(0xffffff, 3.0);
	sun.position.set(2.0, 3.0, 4.0);
	scene.add(sun);
	scene.add(new THREE.AmbientLight(0xffffff, 0.35));

	renderer.render(scene, camera);

	// Exercise the delete* paths too: the framebuffer content stays.
	renderer.dispose();
}
