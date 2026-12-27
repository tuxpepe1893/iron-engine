/* clang-format off */
#[modes]

mode_default =

#[specializations]

#[vertex]

layout(location = 0) in vec2 vertex_attrib;

out vec2 uv_interp;

// Source texture coordinates of the destination's lower left corner (xy) and the span over the destination (zw).
// A negative span flips the image.
uniform highp vec4 src_rect;

void main() {
	vec2 uv = vertex_attrib * 0.5 + 0.5;
	gl_Position = vec4(vertex_attrib, 1.0, 1.0);
	uv_interp = src_rect.xy + uv * src_rect.zw;
}

#[fragment]

in highp vec2 uv_interp;
/* clang-format on */

uniform highp sampler2D source; // texunit:0

// Godot's EnvironmentToneMapper: 0 linear, 1 reinhard, 2 filmic, 3 aces, 4 agx.
uniform int tone_mapper;
uniform highp float exposure;
uniform highp float white;
// brightness, contrast, saturation, 1.0 when enabled
uniform highp vec4 adjustments;
// 1: encode sRGB (the render target holds sRGB like the rest of the compatibility renderer), 0: keep linear.
uniform int output_srgb;
uniform highp sampler2D focus_depth; // texunit:3
uniform highp vec4 focus_camera;
uniform highp vec4 focus_planes;
uniform highp vec3 focus_options;

float focus_distance(vec2 uv) {
	float z = textureLod(focus_depth, uv, 0.0).r;
	// Borealis RenderSystem.MainWorldMinZ reserves the lowest 2% for sky.
	z = clamp((z - 0.02) / 0.98, 0.0, 1.0);
	float n = focus_camera.x;
	float f = focus_camera.y;
	return focus_camera.z > 0.5 ? mix(f, n, z) : n * f / max(0.00001, mix(n, f, z));
}

uniform int lut_mode;
uniform highp sampler2D lut_curves; // texunit:6
uniform highp sampler3D lut_volume; // texunit:7

// Match the endpoints to the first and last texel centers, including tiny LUTs.
vec3 adjust_lut(vec3 color) {
	if (lut_mode == 1) {
		float width = float(textureSize(lut_curves, 0).x);
		vec3 t = (color * (width - 1.0) + 0.5) / width;
		return vec3(textureLod(lut_curves, vec2(t.r, 0.5), 0.0).r,
				textureLod(lut_curves, vec2(t.g, 0.5), 0.0).g,
				textureLod(lut_curves, vec2(t.b, 0.5), 0.0).b);
	}
	if (lut_mode == 3) {
		vec3 size = vec3(textureSize(lut_volume, 0));
		return textureLod(lut_volume, (color * (size - 1.0) + 0.5) / size, 0.0).rgb;
	}
	return color;
}

uniform int ao_pass;
uniform highp sampler2D ao_image; // texunit:4
uniform highp vec4 ao_projection;
uniform highp vec4 ao_settings;
uniform highp vec4 ao_filter;
uniform highp vec2 ao_fade;

// Reconstruct in camera space from reverse Z. The mapped image has row zero
// at the top; use the projection offsets for asymmetric camera frusta.
vec3 ao_position(vec2 uv) {
	float d = focus_distance(uv);
	vec2 clip = vec2(uv.x, 1.0 - uv.y) * 2.0 - 1.0;
	vec2 plane = (clip + ao_projection.zw) / ao_projection.xy;
	return vec3(plane * (focus_camera.z > 0.5 ? 1.0 : d), -d);
}

uniform int il_pass;
uniform highp sampler2D il_image; // texunit:5
uniform highp vec4 il_settings;
uniform highp vec4 il_filter;
uniform highp vec2 il_fade;

vec3 screen_normal(vec2 uv, vec3 p) {
	vec2 pixel = 1.0 / vec2(textureSize(focus_depth, 0));
	vec3 left = p - ao_position(uv - vec2(pixel.x, 0.0));
	vec3 right = ao_position(uv + vec2(pixel.x, 0.0)) - p;
	vec3 top = p - ao_position(uv - vec2(0.0, pixel.y));
	vec3 bottom = ao_position(uv + vec2(0.0, pixel.y)) - p;
	vec3 dx = abs(left.z) < abs(right.z) ? left : right;
	vec3 dy = abs(top.z) < abs(bottom.z) ? top : bottom;
	vec3 n = cross(dy, dx);
	return dot(n, n) > 1e-24 ? normalize(n) : vec3(0.0, 0.0, 1.0);
}

uniform int ssr_pass;
uniform highp vec2 ssr_size;
uniform highp sampler2D ssr_image; // texunit:8
uniform highp vec4 ssr_settings;

// Follow a reflected camera ray in screen space. Perspective projections
// interpolate reciprocal distance along the projected line, orthographic
// projections interpolate distance directly. Store receiver depth in alpha.
vec4 trace_reflection(vec2 uv) {
	vec3 p = ao_position(uv);
	float depth = -p.z;
	vec4 miss = vec4(0.0, 0.0, 0.0, min(depth, 65504.0));
	if (depth >= focus_camera.y * 0.99999) {
		return miss;
	}
	bool ortho = focus_camera.z > 0.5;
	vec3 normal = screen_normal(uv, p);
	vec3 view = ortho ? vec3(0.0, 0.0, -1.0) : normalize(p);
	float facing = clamp(-dot(normal, view), 0.0, 1.0);
	if (facing <= 0.0) {
		return miss;
	}
	vec3 ray = reflect(view, normal);
	vec2 size = ssr_size;
	vec2 slope = ray.xy;
	if (!ortho) {
		slope = (slope + p.xy * ray.z / depth) / depth;
	}
	vec2 projected = slope * ao_projection.xy * vec2(0.5, -0.5);
	float speed = length(projected * size);
	if (speed < 0.0001) {
		return miss;
	}
	vec2 stride = projected / speed;
	float last_gap = 0.0;
	float inv_speed = 1.0 / speed;
	for (int i = 1; i <= 512; i++) {
		float step_index = float(i);
		if (step_index > ssr_settings.x) {
			break;
		}
		vec2 q = uv + stride * step_index;
		vec2 border = min(q, 1.0 - q);
		if (min(border.x, border.y) <= 0.0) {
			break;
		}
		float advance = step_index * inv_speed;
		float divisor = ortho ? 1.0 : 1.0 + advance * ray.z / depth;
		if (divisor <= 0.0) {
			break;
		}
		float ray_depth = depth - advance * ray.z / divisor;
		if (ray_depth < focus_camera.x || ray_depth > focus_camera.y) {
			break;
		}
		float gap = ray_depth - focus_distance(q);
		if (gap >= 0.0 && last_gap < 0.0 && i > 1) {
			// Refine the depth crossing so steep rays do not skip thin objects.
			float lo = step_index - 1.0;
			float hi = step_index;
			for (int j = 0; j < 4; j++) {
				float mid = (lo + hi) * 0.5;
				float t = mid * inv_speed;
				float d = depth - t * ray.z / (ortho ? 1.0 : 1.0 + t * ray.z / depth);
				float delta = d - focus_distance(uv + stride * mid);
				if (delta >= 0.0) {
					hi = mid;
					gap = delta;
				} else {
					lo = mid;
				}
			}
			if (gap > ssr_settings.y) {
				return miss;
			}
			q = uv + stride * hi;
			float fraction = hi / ssr_settings.x;
			float fade = pow(max(0.0001, fraction), max(0.0, ssr_settings.z));
			fade *= pow(max(0.0001, 1.0 - fraction), max(0.0, ssr_settings.w));
			fade *= smoothstep(0.0, 0.05, min(border.x, border.y));
			float fresnel = 0.04 + 0.96 * pow(1.0 - facing, 5.0);
			return vec4(max(textureLod(source, q, 0.0).rgb, vec3(0.0)) * (fade * fresnel), depth);
		}
		last_gap = gap;
	}
	return miss;
}

vec4 screen_estimate(vec2 uv, bool indirect) {
	vec4 settings = indirect ? il_settings : ao_settings;
	vec4 kernel = indirect ? il_filter : ao_filter;
	vec2 fade = indirect ? il_fade : ao_fade;
	vec3 p = ao_position(uv);
	float d = -p.z;
	float radius = settings.x;
	if (d >= min(fade.y, focus_camera.y * 0.99999) || radius <= 0.0 || settings.y <= 0.0) {
		return vec4(indirect ? vec3(0.0) : vec3(1.0), min(d, 65504.0));
	}
	vec3 normal = screen_normal(uv, p);
	vec2 extent = 0.5 * radius * abs(ao_projection.xy) / (focus_camera.z > 0.5 ? 1.0 : max(d, 0.0001));
	float phase = 6.283185 * fract(52.982 * fract(dot(gl_FragCoord.xy, vec2(0.06711, 0.005837))));
	vec3 sum = vec3(0.0);
	for (int i = 0; i < 40; i++) {
		if (float(i) >= kernel.z) {
			break;
		}
		float angle = phase + 2.399963 * float(i);
		float r = (float(i) + 0.5) / kernel.z;
		vec2 q = uv + extent * vec2(cos(angle), sin(angle)) * r;
		if (any(lessThan(q, vec2(0.0))) || any(greaterThanEqual(q, vec2(1.0)))) {
			continue;
		}
		vec3 delta = ao_position(q) - p;
		float dist = length(delta);
		if (dist < 0.00001 || dist >= radius) {
			continue;
		}
		float above = max(0.0, dot(normal, delta) / dist - settings.w);
		float weight = above * (1.0 - dist * dist / (radius * radius));
		if (indirect) {
			if (weight > 0.0) {
				float parallel = max(0.0, dot(normal, screen_normal(q, p + delta)));
				vec3 incoming = max(textureLod(source, q, 0.0).rgb, vec3(0.0));
				sum += incoming * (weight * (1.0 - settings.z * parallel));
			}
		} else {
			sum += vec3(weight * (1.0 + kernel.x * (1.0 - r)));
		}
	}
	sum *= settings.y / kernel.z;
	float attenuation = smoothstep(fade.x, fade.y, d);
	if (indirect) {
		return vec4(min(sum * (1.0 - attenuation), vec3(65504.0)), d);
	}
	float visibility = pow(clamp(1.0 - sum.x, 0.0, 1.0), max(0.001, settings.z));
	return vec4(vec3(mix(visibility, 1.0, attenuation)), d);
}

vec3 screen_resolve(vec2 uv, highp sampler2D buffer_image, vec4 kernel, float extent, float fallback) {
	float d = focus_distance(uv);
	vec2 size = vec2(textureSize(buffer_image, 0));
	vec2 p = uv * size - 0.5;
	vec2 nearest = floor(p + 0.5);
	float total = 0.0;
	vec3 sum = vec3(0.0);
	int radius = int(min(3.0, ceil(kernel.w * 0.5)));
	float limit = max(0.002 * d, extent * mix(0.5, 0.02, kernel.y));
	for (int y = -radius; y <= radius; y++) {
		for (int x = -radius; x <= radius; x++) {
			vec2 q = nearest + vec2(float(x), float(y));
			vec4 tap = textureLod(buffer_image, (q + 0.5) / size, 0.0);
			float dz = (tap.a - d) / max(limit, 0.0001);
			float weight = exp2(-dz * dz - dot(p - q, p - q) / (0.5 + kernel.w * 0.35));
			sum += tap.rgb * weight;
			total += weight;
		}
	}
	return total > 0.0001 ? sum / total : vec3(fallback);
}

float defocus(float delta, float transition, float distance_m) {
	if (delta <= 0.0) {
		return 0.0;
	}
	// Negative transitions select the thin-lens distance falloff.
	float scale = transition < 0.0 ? distance_m : transition;
	return clamp(delta / max(scale, 0.0001), 0.0, 1.0);
}

vec4 focus_color(vec4 center) {
	float d = focus_distance(uv_interp);
	float near_blur = defocus(focus_planes.x - d, focus_planes.y, d);
	float far_blur = focus_planes.z < 0.0 ? 0.0 : defocus(d - focus_planes.z, focus_planes.w, d);
	float radius = focus_camera.w * max(near_blur, far_blur);
	if (radius < 0.5) {
		return center;
	}
	vec2 texel = 1.0 / vec2(textureSize(source, 0));
	float phase = 0.0;
	if (focus_options.z > 0.5) {
		phase = fract(52.982 * fract(dot(gl_FragCoord.xy, vec2(0.06711, 0.005837)))) * 6.283185;
	}
	vec4 sum = center;
	float total = 1.0;
	// Spiral samples cover equal areas. Reject nearer, sharp surfaces to
	// keep a blurred background from copying a foreground silhouette.
	for (int i = 0; i < 32; i++) {
		if (float(i) >= focus_options.x) {
			break;
		}
		float angle = phase + float(i) * 2.399963;
		vec2 dir = vec2(cos(angle), sin(angle));
		if (focus_options.y < 0.5) {
			dir /= max(abs(dir.x), abs(dir.y));
		} else if (focus_options.y < 1.5) {
			dir *= 0.8660254 / cos(mod(angle, 1.04719755) - 0.52359878);
		}
		vec2 uv = uv_interp + texel * dir * radius * sqrt((float(i) + 0.5) / focus_options.x);
		float sample_d = focus_distance(uv);
		if (sample_d < d * 0.99 && sample_d < focus_planes.z && far_blur > 0.0) {
			continue;
		}
		sum += textureLod(source, uv, 0.0);
		total += 1.0;
	}
	return sum / total;
}
uniform highp sampler2D glow_image; // texunit:1
// 0 off, 1 extract highlights, 2 composite.
uniform int glow_pass;
uniform highp sampler2D glow_mask; // texunit:2
uniform highp float mask_strength;
uniform int glow_bicubic;
uniform int glow_mode;
uniform highp vec4 glow_threshold;
uniform highp vec4 glow_weights_a;
// The last component holds the last available mip.
uniform highp vec4 glow_weights_b;
// Strength, intensity and mix.
uniform highp vec3 glow_gain;

// Cubic B-spline reconstruction combines the sixteen neighboring texels
// into four bilinear reads. Each pair is sampled at its weighted center.
vec3 cubic_glow(vec2 size, float mip) {
	vec2 p = uv_interp * size - 0.5;
	vec2 f = fract(p);
	vec2 s = 1.0 - f;
	vec2 w0 = s * s * s / 6.0;
	vec2 w1 = (4.0 - 6.0 * f * f + 3.0 * f * f * f) / 6.0;
	vec2 w3 = f * f * f / 6.0;
	vec2 a = w0 + w1;
	vec2 b = 1.0 - a;
	vec2 lo = (floor(p) - 0.5 + w1 / a) / size;
	vec2 hi = (floor(p) + 1.5 + w3 / b) / size;
	vec3 top = mix(textureLod(glow_image, lo, mip).rgb, textureLod(glow_image, vec2(hi.x, lo.y), mip).rgb, b.x);
	vec3 bottom = mix(textureLod(glow_image, vec2(lo.x, hi.y), mip).rgb, textureLod(glow_image, hi, mip).rgb, b.x);
	return mix(top, bottom, b.y);
}

vec3 glow_level(int level, float weight) {
	if (weight <= 0.0) {
		return vec3(0.0);
	}
	int mip = min(level, int(glow_weights_b.w));
	vec2 size = vec2(textureSize(glow_image, mip));
	if (glow_bicubic != 0) {
		return weight * cubic_glow(size, float(mip));
	}
	vec2 d = 0.75 / size;
	vec3 sum = textureLod(glow_image, uv_interp, float(mip)).rgb * 4.0;
	sum += textureLod(glow_image, uv_interp + d, float(mip)).rgb;
	sum += textureLod(glow_image, uv_interp - d, float(mip)).rgb;
	sum += textureLod(glow_image, uv_interp + vec2(d.x, -d.y), float(mip)).rgb;
	sum += textureLod(glow_image, uv_interp + vec2(-d.x, d.y), float(mip)).rgb;
	return sum * (weight * 0.125);
}

vec3 apply_glow(vec3 base) {
	vec3 light = glow_level(0, glow_weights_a.x) + glow_level(1, glow_weights_a.y) +
			glow_level(2, glow_weights_a.z) + glow_level(3, glow_weights_a.w) +
			glow_level(4, glow_weights_b.x) + glow_level(5, glow_weights_b.y) + glow_level(6, glow_weights_b.z);
	light *= glow_gain.x;
	if (mask_strength > 0.0) {
		light *= mix(vec3(1.0), texture(glow_mask, uv_interp).rgb, mask_strength);
	}
	if (glow_mode == 4) {
		return mix(base, light, glow_gain.z);
	}
	light *= glow_gain.y;
	if (glow_mode == 3) {
		return light;
	}
	if (glow_mode == 2) {
		vec3 a = min(base, vec3(1.0));
		vec3 g = min(light, vec3(1.0));
		return base + g * (sqrt(a) - a);
	}
	if (glow_mode == 1) {
		return base + light * max(vec3(1.0) - base, vec3(0.0));
	}
	return base + light;
}

layout(location = 0) out vec4 frag_color;

// Reinhard, filmic and ACES follow Godot's tonemap shader (the white point comes from
// RendererEnvironmentStorage::environment_get_white()). AgX is not Godot's current curve, see the README.

// Extended Reinhard, equation 4 of https://doi.org/cjbgrt: color * (1 + color / white^2) / (1 + color).
vec3 tonemap_reinhard(vec3 color, float p_white) {
	float white_squared = p_white * p_white;
	return (white_squared * color + color * color) / (white_squared + white_squared * color);
}

vec3 tonemap_filmic(vec3 color, float p_white) {
	// Exposure bias baked into the constants.
	const float exposure_bias = 2.0;
	const float A = 0.22 * exposure_bias * exposure_bias;
	const float B = 0.30 * exposure_bias;
	const float C = 0.10;
	const float D = 0.20;
	const float E = 0.01;
	const float F = 0.30;

	vec3 color_tonemapped = ((color * (A * color + C * B) + D * E) / (color * (A * color + B) + D * F)) - E / F;
	float p_white_tonemapped = ((p_white * (A * p_white + C * B) + D * E) / (p_white * (A * p_white + B) + D * F)) - E / F;
	return color_tonemapped / p_white_tonemapped;
}

vec3 tonemap_aces(vec3 color, float p_white) {
	const float exposure_bias = 1.8;
	const float A = 0.0245786;
	const float B = 0.000090537;
	const float C = 0.983729;
	const float D = 0.432951;
	const float E = 0.238081;

	const mat3 rgb_to_rrt = mat3(
			vec3(0.59719 * exposure_bias, 0.35458 * exposure_bias, 0.04823 * exposure_bias),
			vec3(0.07600 * exposure_bias, 0.90834 * exposure_bias, 0.01566 * exposure_bias),
			vec3(0.02840 * exposure_bias, 0.13383 * exposure_bias, 0.83777 * exposure_bias));

	const mat3 odt_to_rgb = mat3(
			vec3(1.60475, -0.53108, -0.07367),
			vec3(-0.10208, 1.10813, -0.00605),
			vec3(-0.00327, -0.07276, 1.07602));

	color *= rgb_to_rrt;
	vec3 color_tonemapped = (color * (color + A) - B) / (color * (C * color + D) + E);
	color_tonemapped *= odt_to_rgb;

	p_white *= exposure_bias;
	float p_white_tonemapped = (p_white * (p_white + A) - B) / (p_white * (C * p_white + D) + E);
	return color_tonemapped / p_white_tonemapped;
}

// AgX (Troy Sobotka, Blender's default view transform), polynomial contrast approximation.
vec3 agx_contrast_approx(vec3 x) {
	vec3 x2 = x * x;
	vec3 x4 = x2 * x2;
	return +15.5 * x4 * x2 - 40.14 * x4 * x + 31.96 * x4 - 6.868 * x2 * x + 0.4298 * x2 + 0.1191 * x - 0.00232;
}

vec3 tonemap_agx(vec3 color) {
	const mat3 srgb_to_rec2020 = mat3(
			vec3(0.6274, 0.0691, 0.0164),
			vec3(0.3293, 0.9195, 0.0880),
			vec3(0.0433, 0.0113, 0.8956));
	const mat3 rec2020_to_srgb = mat3(
			vec3(1.6605, -0.1246, -0.0182),
			vec3(-0.5876, 1.1329, -0.1006),
			vec3(-0.0728, -0.0083, 1.1187));
	const mat3 agx_inset = mat3(
			vec3(0.856627153315983, 0.137318972929847, 0.11189821299995),
			vec3(0.0951212405381588, 0.761241990602591, 0.0767994186031903),
			vec3(0.0482516061458583, 0.101439036467562, 0.811302368396859));
	const mat3 agx_outset = mat3(
			vec3(1.1271005818144368, -0.1413297634984383, -0.14132976349843826),
			vec3(-0.11060664309660323, 1.157823702216272, -0.11060664309660294),
			vec3(-0.016493938717834573, -0.016493938717834257, 1.2519364065950405));
	const float min_ev = -12.47393;
	const float max_ev = 4.026069;

	color = srgb_to_rec2020 * color;
	color = agx_inset * color;
	color = max(color, 1e-10);
	color = log2(color);
	color = (color - min_ev) / (max_ev - min_ev);
	color = clamp(color, 0.0, 1.0);
	color = agx_contrast_approx(color);
	color = agx_outset * color;
	color = pow(max(vec3(0.0), color), vec3(2.2));
	color = rec2020_to_srgb * color;
	return clamp(color, 0.0, 1.0);
}

vec3 linear_to_srgb(vec3 color) {
	color = clamp(color, vec3(0.0), vec3(1.0));
	// Exact sRGB transfer function.
	vec3 low = color * 12.92;
	vec3 high = 1.055 * pow(color, vec3(1.0 / 2.4)) - 0.055;
	return mix(high, low, vec3(lessThanEqual(color, vec3(0.0031308))));
}

void main() {
	if (ao_pass == 5) {
		frag_color = trace_reflection(uv_interp);
		return;
	}
	if (ao_pass == 1 || ao_pass == 4) {
		frag_color = screen_estimate(uv_interp, ao_pass == 4);
		return;
	}
	vec4 c = texture(source, uv_interp);
	if (focus_camera.w > 0.0) {
		c = focus_color(c);
	}
	if (ao_pass >= 2) {
		float visibility = screen_resolve(uv_interp, ao_image, ao_filter, ao_settings.x, 1.0).r;
		if (ao_pass == 3) {
			frag_color = vec4(vec3(visibility), 1.0);
			return;
		}
		c.rgb *= visibility;
	}
	if (il_pass != 0) {
		vec3 bounce = screen_resolve(uv_interp, il_image, il_filter, il_settings.x, 0.0);
		if (il_pass == 2) {
			frag_color = vec4(bounce, 1.0);
			return;
		}
		c.rgb += bounce;
	}
	if (ssr_pass != 0) {
		c.rgb += screen_resolve(uv_interp, ssr_image, vec4(0.0, 0.98, 0.0, 1.0), 1.0, 0.0);
	}
	vec3 color = max(c.rgb, vec3(0.0)) * exposure;
	if (glow_pass == 1) {
		float luminance = dot(color, vec3(0.2126, 0.7152, 0.0722));
		float contribution = smoothstep(glow_threshold.x, glow_threshold.x + max(0.0001, glow_threshold.y), luminance);
		color *= max(contribution, glow_threshold.z);
		frag_color = vec4(min(color, vec3(glow_threshold.w)), 1.0);
		return;
	}
	if (glow_pass == 2) {
		color = apply_glow(color);
	}
	float w = max(white, 0.0001);

	if (tone_mapper == 1) {
		color = tonemap_reinhard(color, w);
	} else if (tone_mapper == 2) {
		color = tonemap_filmic(color, w);
	} else if (tone_mapper == 3) {
		color = tonemap_aces(color, w);
	} else if (tone_mapper == 4) {
		color = tonemap_agx(color);
	}
	color = clamp(color, vec3(0.0), vec3(1.0));

	// Environment adjustments on the linear color (the brightness is already converted with the sRGB transfer function by
	// the environment storage, so it is perceptually uniform).
	if (adjustments.w > 0.5) {
		color = mix(vec3(0.0), color, adjustments.x);
		color = mix(vec3(0.5), color, adjustments.y);
		color = mix(vec3(dot(vec3(1.0), color) * 0.33333), color, adjustments.z);
		color = adjust_lut(clamp(color, vec3(0.0), vec3(1.0)));
	}

	if (output_srgb != 0) {
		color = linear_to_srgb(color);
	}

	frag_color = vec4(color, c.a);
}
