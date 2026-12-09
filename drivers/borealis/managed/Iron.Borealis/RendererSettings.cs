namespace Iron.Borealis;

/// <summary>
/// Settings of <see cref="SceneRenderer"/> that are fixed for the lifetime of the renderer: the rendering/borealis/*
/// project settings passed to initialize() (drivers/borealis/README.md lists them), plus device options.
/// </summary>
public sealed class RendererSettings
{
	/// <summary>rendering/borealis/shadow_filter: 0 hard, 1 PCF, 2 soft.</summary>
	public int ShadowFilter { get; init; } = 1;

	/// <summary>rendering/borealis/max_shadowed_directional_lights: 1 to 4.</summary>
	public int MaxShadowedDirectionalLights { get; init; } = 2;

	/// <summary>rendering/borealis/reflection_resolution: size of the sky reflection cube map.</summary>
	public int ReflectionResolution { get; init; } = 256;

	/// <summary>
	/// Bytes of texture pixels kept on the CPU for the material conversions (normal map with roughness, metalness, occlusion
	/// channels); over it the largest colour textures lose theirs and their materials use the other inputs only. Not a project
	/// setting: the default (512 MB) is meant to hold every texture of a typical scene.
	/// </summary>
	public long TextureRetainBytes { get; init; } = 512L << 20;

	/// <summary>
	/// How long one frame may wait for the shaders it needs (<see cref="RenderResult.ShadersPending"/>) before it is returned with
	/// stand-ins; zero (the default) never waits. For captures and tests, which must not record stand-ins. The wait of all frames
	/// together is bounded by <see cref="ShaderWaitTotal"/>.
	/// </summary>
	public System.TimeSpan ShaderWait { get; init; }

	/// <summary>Total time frames may spend in the <see cref="ShaderWait"/>; once it is used up the renderer stops waiting and says so once.</summary>
	public System.TimeSpan ShaderWaitTotal { get; init; } = System.TimeSpan.FromMinutes( 5 );

	/// <summary>Only this many first frames wait (<see cref="ShaderWait"/>): the editor waits for its first frames, never later.</summary>
	public int ShaderWaitFrames { get; init; } = int.MaxValue;

	/// <summary>Enable the Vulkan validation layer when installed (rendering/borealis/validation).</summary>
	public bool Validation { get; init; }

	/// <summary>Called with Vulkan validation and diagnostic messages.</summary>
	public System.Action<string> Message { get; init; }
}
