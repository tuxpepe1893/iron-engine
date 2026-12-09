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

	/// <summary>Enable the Vulkan validation layer when installed (rendering/borealis/validation).</summary>
	public bool Validation { get; init; }

	/// <summary>Called with Vulkan validation and diagnostic messages.</summary>
	public System.Action<string> Message { get; init; }
}
