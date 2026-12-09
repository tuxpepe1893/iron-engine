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
	vec4 c = texture(source, uv_interp);
	vec3 color = max(c.rgb, vec3(0.0)) * exposure;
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
		color = clamp(color, vec3(0.0), vec3(1.0));
	}

	if (output_srgb != 0) {
		color = linear_to_srgb(color);
	}

	frag_color = vec4(color, c.a);
}
