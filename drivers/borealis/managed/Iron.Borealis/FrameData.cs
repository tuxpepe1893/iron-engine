using System;
using System.Collections.Generic;

namespace Iron.Borealis;

// The managed model of one frame of the protocol in drivers/borealis/README.md (the frame dictionary of
// drivers/borealis/borealis_backend.h). Plain C# classes, no Godot types, so the renderer is testable without the engine.
// Field names are those of the dictionary RasterizerSceneBorealis builds (see "Frame protocol" in drivers/borealis/README.md).
// Everything is in Godot space (Y up, -Z forward, metres, column-major matrices of 16 floats, colors in the engine's sRGB
// space) unless a doc comment says otherwise: SceneRenderer does the mapping to Borealis (see the README).

/// <summary>Enum values of RenderingServerEnums that appear in the frame.</summary>
public static class FrameEnums
{
	/// <summary>RenderingServer.PrimitiveType.</summary>
	public const int PrimPoints = 0, PrimLines = 1, PrimLineStrip = 2, PrimTriangles = 3, PrimTriangleStrip = 4;

	/// <summary>Light.type.</summary>
	public const int LightDirectional = 0, LightOmni = 1, LightSpot = 2;

	/// <summary>Environment.bg (RenderingServer.EnvironmentBG): CLEAR_COLOR, COLOR, SKY, CANVAS, KEEP, CAMERA_FEED.</summary>
	public const int BgClearColor = 0, BgColor = 1, BgSky = 2, BgCanvas = 3, BgKeep = 4, BgCameraFeed = 5;

	/// <summary>Environment.ambient.source (RenderingServer.EnvironmentAmbientSource): BG, DISABLED, COLOR, SKY.</summary>
	public const int AmbientBg = 0, AmbientDisabled = 1, AmbientColor = 2, AmbientSky = 3;

	/// <summary>Environment.ambient.reflectionSource (RenderingServer.EnvironmentReflectionSource): BG, DISABLED, SKY.</summary>
	public const int ReflectionBg = 0, ReflectionDisabled = 1, ReflectionSky = 2;

	/// <summary>Environment.tone.mapper (RenderingServer.EnvironmentToneMapper): LINEAR, REINHARD, FILMIC, ACES, AGX.</summary>
	public const int ToneLinear = 0, ToneReinhard = 1, ToneFilmic = 2, ToneAces = 3, ToneAgx = 4;

	/// <summary>Environment.fog.mode (RenderingServer.EnvironmentFogMode): EXPONENTIAL, DEPTH.</summary>
	public const int FogExponential = 0, FogDepth = 1;

	/// <summary>Light.skyMode (RenderingServer.LightDirectionalSkyMode): LIGHT_AND_SKY, LIGHT_ONLY, SKY_ONLY.</summary>
	public const int SkyLightAndSky = 0, SkyLightOnly = 1, SkySkyOnly = 2;

	/// <summary>Frame.debug: RenderingServer.VIEWPORT_DEBUG_DRAW_*; 4 is wireframe, 1 unshaded, 2 lighting, 3 overdraw.</summary>
	public const int DebugWireframe = 4;

	/// <summary>Frame.debug: surfaces shown unshaded (no lights).</summary>
	public const int DebugUnshaded = 1;
}

/// <summary>The frame: one rendered viewport. Resources are upserts: sent when they change, kept until freed.</summary>
public sealed class FrameData
{
	/// <summary><c>size</c>: size of the render target in pixels.</summary>
	public int Width, Height;

	/// <summary><c>region</c>: sub rectangle [x, y, w, h] to render into (viewport region); null renders the whole target.</summary>
	public int[] Region;

	/// <summary><c>camera</c>.</summary>
	public CameraData Camera = new();

	/// <summary><c>transparent</c>: transparent background: clear alpha 0, no sky.</summary>
	public bool Transparent;

	/// <summary>Request a packed reverse-Z depth plane after color for the compositor.</summary>
	public bool ReadDepth;

	/// <summary><c>clear</c>: [r, g, b, a] clear color of the render target (sRGB).</summary>
	public float[] Clear = { 0, 0, 0, 1 };

	/// <summary><c>flipY</c>: the engine renders upside down for its render targets. The output of the renderer is always
	/// upright (row 0 is the top), the compositor handles the flip; kept for information.</summary>
	public bool FlipY;

	/// <summary><c>env</c>: null when the viewport has no environment.</summary>
	public EnvironmentData Env;

	/// <summary><c>visible</c>: ids of the instances to draw.</summary>
	public int[] Visible = Array.Empty<int>();

	/// <summary><c>lights</c>: light instances affecting this render.</summary>
	public List<LightData> Lights = new();

	/// <summary>Visible decal projectors for this view, replaced each frame.</summary>
	public List<DecalData> Decals = new();

	/// <summary><c>directionalShadowSize</c>: shadow map size of directional lights (project setting).</summary>
	public int DirectionalShadowSize = 4096;

	/// <summary><c>settings</c>: constant for the whole run.</summary>
	public FrameSettings Settings = new();

	/// <summary><c>shadowCasters</c>: light id to the instances casting a shadow for it; sent only when the list changed
	/// (an absent light keeps its previous list).</summary>
	public Dictionary<int, int[]> ShadowCasters = new();

	/// <summary><c>skies</c>: sky materials, sent when their version changes.</summary>
	public List<SkyData> Skies = new();

	/// <summary><c>textures</c> (new in the Borealis protocol): texture uploads for textures first used or whose version
	/// changed.</summary>
	public List<TextureData> Textures = new();

	/// <summary><c>time</c>: seconds since the engine started (for animated materials).</summary>
	public float Time;

	/// <summary><c>debug</c>: viewport debug draw mode, see <see cref="FrameEnums.DebugWireframe"/>.</summary>
	public int Debug;

	/// <summary><c>meshes</c> (upserts).</summary>
	public List<MeshData> Meshes = new();

	/// <summary><c>materials</c> (upserts).</summary>
	public List<MaterialData> Materials = new();

	/// <summary><c>multimeshes</c> (upserts).</summary>
	public List<MultiMeshData> MultiMeshes = new();

	/// <summary><c>skeletons</c> (upserts).</summary>
	public List<SkeletonData> Skeletons = new();

	/// <summary><c>instances</c> (upserts).</summary>
	public List<InstanceData> Instances = new();

	/// <summary><c>moved</c>: new transforms of instances: <c>ids</c> and <c>xforms</c> (16 floats per id).</summary>
	public int[] MovedIds = Array.Empty<int>();

	/// <inheritdoc cref="MovedIds"/>
	public float[] MovedTransforms = Array.Empty<float>();

	/// <summary><c>freed</c>: resources to release.</summary>
	public FreedData Freed = new();
}

/// <summary><c>settings</c>: the rendering/borealis/* project settings (restart required). Names without the prefix.</summary>
public sealed class FrameSettings
{
	/// <summary>Replaces three's <c>shadowFilter</c>: 0 hard, 1 PCF (default), 2 soft.</summary>
	public int ShadowFilter = 1;

	/// <summary><c>maxDirectionalShadows</c>: directional lights that cast shadows (1 to 4).</summary>
	public int MaxDirectionalShadows = 2;

	/// <summary><c>pmremSize</c> (reflection probe resolution of the sky; the native track defines the Borealis setting).</summary>
	public int PmremSize = 256;
}

/// <summary><c>camera</c>: { world, proj, ortho, near, far }.</summary>
public sealed class CameraData
{
	/// <summary>Camera transform in world space (Godot), column-major 4x4.</summary>
	public float[] World = Identity();

	/// <summary>Godot projection (OpenGL clip space, y up, depth -1..1), column-major 4x4.</summary>
	public float[] Proj = Identity();

	/// <summary>Orthogonal projection.</summary>
	public bool Ortho;

	/// <summary>Near and far plane in metres.</summary>
	public float Near = 0.05f, Far = 4000;

	/// <summary>The identity matrix.</summary>
	public static float[] Identity() => new float[] { 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1 };
}

/// <summary><c>env</c>: Environment.</summary>
public sealed class EnvironmentData
{
	/// <summary><c>bg</c>: <see cref="FrameEnums.BgClearColor"/> etc.</summary>
	public int Bg;

	/// <summary><c>color</c>: background color (sRGB) for the color / clear color modes.</summary>
	public float[] Color = { 0, 0, 0, 1 };

	/// <summary><c>bgEnergy</c>: background energy multiplier times intensity.</summary>
	public float BgEnergy = 1;

	/// <summary><c>sky</c>: id of a <see cref="SkyData"/>, 0 none.</summary>
	public int Sky;

	/// <summary><c>skyBasis</c>: sky orientation, 3x3 column-major (9 floats).</summary>
	public float[] SkyBasis = { 1, 0, 0, 0, 1, 0, 0, 0, 1 };

	/// <summary><c>ambient</c>.</summary>
	public int AmbientSource;

	/// <inheritdoc cref="AmbientSource"/>
	public float[] AmbientColor = { 0, 0, 0, 1 };

	/// <inheritdoc cref="AmbientSource"/>
	public float AmbientEnergy = 1, AmbientSkyContribution = 1;

	/// <summary>Where the reflections come from (<see cref="FrameEnums.ReflectionBg"/>: the sky when the background is the sky).</summary>
	public int ReflectionSource;

	/// <summary><c>tone</c>: applied by the composite pass, not by the renderer.</summary>
	public int ToneMapper;

	/// <inheritdoc cref="ToneMapper"/>
	public float Exposure = 1, White = 1;

	/// <summary><c>fog</c>: distances in metres.</summary>
	public bool FogEnabled;

	/// <inheritdoc cref="FogEnabled"/>
	public int FogMode;

	/// <inheritdoc cref="FogEnabled"/>
	public float[] FogColor = { 0.5f, 0.6f, 0.7f, 1 };

	/// <inheritdoc cref="FogEnabled"/>
	public float FogEnergy = 1, FogDensity = 0.01f, FogBegin = 0, FogEnd = 100;
}

/// <summary><c>skies[]</c> entry: { id, version, material }.</summary>
public sealed class SkyData
{
	/// <summary>Id the environment refers to.</summary>
	public int Id;

	/// <summary>Changes whenever the sky material or its resources changed.</summary>
	public long Version;

	/// <summary>The sky shader material (Godot sky shader code in <see cref="MaterialData.Code"/>).</summary>
	public MaterialData Material;
}

/// <summary><c>lights[]</c> entry. Ranges are in metres, angles in degrees (as Godot).</summary>
public sealed class LightData
{
	/// <summary>Stable id; shadowCasters and freed.lights use it.</summary>
	public int Id;

	/// <summary><see cref="FrameEnums.LightDirectional"/>, Omni, Spot.</summary>
	public int Type;

	/// <summary><c>xform</c>: world transform, column-major 4x4; lights shine along -Z.</summary>
	public float[] Xform = CameraData.Identity();

	/// <summary><c>color</c> (sRGB) and <c>energy</c> (negative for negative lights, already includes physical units).</summary>
	public float[] Color = { 1, 1, 1, 1 };

	/// <inheritdoc cref="Color"/>
	public float Energy = 1;

	/// <summary>Range and attenuation exponent (positional), spot cone angle (degrees) and spot attenuation, light size.</summary>
	public float Range = 5, Attenuation = 1, SpotAngle = 45, SpotAttenuation = 1, Size;

	/// <summary><c>shadow</c>: casts shadows (already false for positional lights if the viewport disabled them).</summary>
	public bool Shadow;

	/// <summary>Shadow parameters of RenderingServer.LightParam.</summary>
	public float ShadowOpacity = 1, ShadowBias = 0.1f, ShadowNormalBias = 1, ShadowBlur = 1, ShadowMaxDistance;

	/// <summary><c>skyMode</c> (directional only): <see cref="FrameEnums.SkyLightAndSky"/> etc.</summary>
	public int SkyMode;
}

/// <summary>One surface of a mesh.</summary>
public sealed class SurfaceData
{
	/// <summary><c>prim</c>: RenderingServer.PrimitiveType.</summary>
	public int Prim;

	/// <summary><c>pos</c>: xyz per vertex.</summary>
	public float[] Pos = Array.Empty<float>();

	/// <summary>Optional attributes (null when absent): <c>nrm</c> xyz, <c>tan</c> xyzw, <c>col</c> rgba (linear, as stored),
	/// <c>uv</c> and <c>uv2</c> xy.</summary>
	public float[] Nrm, Tan, Col, Uv, Uv2;

	/// <summary><c>bones</c> and <c>weights</c>: 4 or 8 per vertex (a multiple of the vertex count).</summary>
	public int[] Bones;

	/// <inheritdoc cref="Bones"/>
	public float[] Weights;

	/// <summary><c>idx</c>: indices, null for non indexed.</summary>
	public int[] Idx;

	/// <summary><c>aabb</c>: [x, y, z, sx, sy, sz].</summary>
	public float[] Aabb = new float[6];

	/// <summary><c>mat</c>: default material id of the surface, 0 or -1 none.</summary>
	public int Mat;

	/// <summary><c>morph</c>: blend shapes of the surface (full shapes, not deltas).</summary>
	public List<MorphData> Morph;
}

/// <summary>A blend shape of a surface: <c>{ pos, nrm? }</c>.</summary>
public sealed class MorphData
{
	/// <summary>Positions (xyz per vertex).</summary>
	public float[] Pos;

	/// <summary>Normals, optional.</summary>
	public float[] Nrm;
}

/// <summary><c>meshes[]</c> entry.</summary>
public sealed class MeshData
{
	/// <summary>Id.</summary>
	public int Id;

	/// <summary><c>bsRelative</c>: blend shapes are relative (weight blends towards the shape) rather than normalized.</summary>
	public bool BsRelative;

	/// <summary>Surfaces.</summary>
	public List<SurfaceData> Surfaces = new();
}

/// <summary>A texture parameter of a material: <c>textures: { name: { id, srgb } }</c>.</summary>
public struct TextureRef
{
	/// <summary>Id of a <see cref="TextureData"/> of this or an earlier frame; replaces three's GL handle.</summary>
	public int Id;

	/// <summary>The uniform has <c>source_color</c>: the data is sRGB (see also <see cref="TextureData.Srgb"/>).</summary>
	public bool Srgb;

	/// <summary><c>ShaderLanguage::TextureFilter</c> of the uniform: 0 nearest, 1 linear, 2 nearest mipmap, 3 linear mipmap, 4 and 5 anisotropic, 6 or -1 the project default.</summary>
	public int Filter;

	/// <summary><c>ShaderLanguage::TextureRepeat</c> of the uniform: 0 clamp, 1 repeat, 2 the project default (repeat); shaders have no mirrored repeat.</summary>
	public int Repeat;

	/// <summary>No sampler state given: the project default filter and repeat.</summary>
	public TextureRef() { Filter = -1; Repeat = 2; }
}

/// <summary><c>materials[]</c> entry (Godot shader materials, flattened to the data the renderer needs).</summary>
public sealed class MaterialData
{
	/// <summary>Id.</summary>
	public int Id;

	/// <summary><c>valid</c>.</summary>
	public bool Valid;

	/// <summary><c>code</c>: the Godot shader source (the renderer recognises the built-in StandardMaterial3D/ORM
	/// shaders by their parameters, see the README).</summary>
	public string Code = "";

	/// <summary><c>priority</c>: render priority.</summary>
	public int Priority;

	/// <summary><c>next</c>: next pass material id, -1 none.</summary>
	public int Next = -1;

	/// <summary><c>flags</c>: strings "blend" (mix|add|sub|mul|premul_alpha, as blend_mode_name), "depthDraw" (never|always|opaque),
	/// "depthTest" (disabled|inverted|enabled), "cull" (disabled|front|back); bools unshaded, alpha, alphaClip, color,
	/// pointSize, usesPosition, wireframe, screenTexture, fogDisabled. Absent keys are false/default.</summary>
	public Dictionary<string, object> Flags = new();

	/// <summary><c>params</c>: uniform name to value (bool, int, float, Vector2/3/4 and Color as float[], Vector*i as int[]).</summary>
	public Dictionary<string, object> Params = new();

	/// <summary>
	/// <c>hints</c>: uniform name to its hints, comma separated: "source_color" for a colour (vector) uniform, for a texture uniform
	/// every hint it declares ("source_color,hint_default_black", "hint_normal", ...). Only uniforms that have one are listed.
	/// </summary>
	public Dictionary<string, string> Hints = new();

	/// <summary>Whether uniform <paramref name="name"/> declares <paramref name="hint"/> (an entry of <see cref="Hints"/>).</summary>
	public bool HasHint( string name, string hint )
		=> Hints.TryGetValue( name, out var list ) && Array.IndexOf( list.Split( ',', StringSplitOptions.TrimEntries ), hint ) >= 0;

	/// <summary>
	/// Whether the texture bound to <paramref name="name"/> is sRGB encoded: the engine's flag (<see cref="TextureRef.Srgb"/>) or
	/// the uniform's <c>source_color</c> hint, whichever says so. A uniform has any number of hints, so the flag alone is not
	/// the whole answer for a source that lists them.
	/// </summary>
	public bool TextureIsSrgb( string name ) => HasHint( name, "source_color" ) || (Textures.TryGetValue( name, out var t ) && t.Srgb);

	/// <summary><c>textures</c>: uniform name to texture reference.</summary>
	public Dictionary<string, TextureRef> Textures = new();
}

/// <summary><c>textures[]</c> (new): a texture upload, sent when first used or when <see cref="Version"/> changes.</summary>
public sealed class TextureData
{
	/// <summary>Id referenced by <see cref="TextureRef.Id"/>.</summary>
	public int Id;

	/// <summary>Increases when the content changed; an upload replaces the previous one.</summary>
	public long Version;

	/// <summary>"2d", "cube", "array" or "3d".</summary>
	public string Type = "2d";

	/// <summary>Size of mip 0 in pixels.</summary>
	public int Width, Height;

	/// <summary>Layers of an array, depth of a 3d texture, 6 for a cube, else 1.</summary>
	public int Layers = 1;

	/// <summary>"rgba8" (4 bytes per pixel) or "rgba16f" (8 bytes).</summary>
	public string Format = "rgba8";

	/// <summary>The rgba8 bytes are sRGB encoded (use an sRGB format); false: linear data.</summary>
	public bool Srgb;

	/// <summary>Number of mip levels in <see cref="Data"/> (1: only mip 0).</summary>
	public int Mipmaps = 1;

	/// <summary>All mips of all layers/faces, tightly packed: for each layer (or cube face), mip 0 first, rows top to bottom.</summary>
	public byte[] Data = Array.Empty<byte>();
}

/// <summary><c>multimeshes[]</c> entry.</summary>
public sealed class MultiMeshData
{
	/// <summary>Id.</summary>
	public int Id;

	/// <summary><c>mesh</c>: mesh id.</summary>
	public int Mesh;

	/// <summary><c>count</c> visible instances and <c>capacity</c> (allocated) instances.</summary>
	public int Count, Capacity;

	/// <summary><c>stride</c>: floats per instance in <see cref="Data"/>.</summary>
	public int Stride;

	/// <summary><c>hasColor</c> and <c>colorOffset</c> (float index of the rgba color inside an instance).</summary>
	public bool HasColor;

	/// <inheritdoc cref="HasColor"/>
	public int ColorOffset;

	/// <summary><c>data</c>: per instance the 3x4 transform (as Godot's MultiMesh buffer) followed by optional color/custom data.</summary>
	public float[] Data = Array.Empty<float>();
}

/// <summary><c>skeletons[]</c> entry.</summary>
public sealed class SkeletonData
{
	/// <summary>Id.</summary>
	public int Id;

	/// <summary><c>bones</c>: 12 floats per bone, the rows of a 3x4 matrix.</summary>
	public float[] Bones = Array.Empty<float>();
}

/// <summary><c>instances[]</c> entry.</summary>
public sealed class InstanceData
{
	/// <summary>Id.</summary>
	public int Id;

	/// <summary><c>mesh</c> id (0 none) or <c>mm</c> multimesh id (0 none).</summary>
	public int Mesh, MultiMesh;

	/// <summary><c>mats</c>: surface material override ids (0 or -1: use the mesh's).</summary>
	public int[] Mats = Array.Empty<int>();

	/// <summary><c>override</c> and <c>overlay</c> material ids (0 or -1 none).</summary>
	public int Override, Overlay;

	/// <summary><c>skel</c>: skeleton id, 0 none.</summary>
	public int Skeleton;

	/// <summary><c>alpha</c>: instance opacity (1 fully visible, from fade and transparency).</summary>
	public float Alpha = 1;

	/// <summary><c>layers</c>: visibility layer mask.</summary>
	public uint Layers = 1;

	/// <summary><c>xform</c>: world transform, column-major 4x4 (Godot).</summary>
	public float[] Xform = CameraData.Identity();

	/// <summary><c>bw</c>: blend shape weights, null when none.</summary>
	public float[] BlendWeights;
}

/// <summary><c>freed</c>: ids of resources to release.</summary>
public sealed class FreedData
{
	/// <summary>Per kind.</summary>
	public int[] Instances = Array.Empty<int>(), Meshes = Array.Empty<int>(), Materials = Array.Empty<int>(), MultiMeshes = Array.Empty<int>(),
		Skeletons = Array.Empty<int>(), Skies = Array.Empty<int>(), Lights = Array.Empty<int>();

	/// <summary><c>textures</c> (new).</summary>
	public int[] Textures = Array.Empty<int>();
}
