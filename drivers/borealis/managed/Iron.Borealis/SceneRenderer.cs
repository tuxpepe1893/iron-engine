using System;

namespace Iron.Borealis;

/// <summary>The image of a render: RGBA16F, linear, scene referred (no tone mapping).</summary>
public sealed class RenderResult
{
	/// <summary>Size in pixels.</summary>
	public int Width, Height;

	/// <summary>Half floats, 4 per pixel (r, g, b, a), row 0 is the top (see <see cref="BottomUp"/>).</summary>
	public ReadOnlyMemory<byte> Pixels;

	/// <summary>Bytes between two rows.</summary>
	public int RowPitch;

	/// <summary>Rows are bottom-up (row 0 is the bottom of the image).</summary>
	public bool BottomUp;

	/// <summary>Statistics of the render.</summary>
	public RenderStats Stats;
}

/// <summary>Draw statistics (RenderingServer.viewport_get_render_info): main pass, and shadow passes apart.</summary>
public struct RenderStats
{
	/// <summary>Draw calls and primitives (triangles, lines, points) of the main pass; the shadow fields count the shadow passes.</summary>
	public long Calls, Primitives, ShadowObjects, ShadowCalls, ShadowPrimitives;
}

/// <summary>
/// Turns frames of the protocol (<see cref="FrameData"/>) into images with Borealis. Engine independent: owns the
/// resource tables (meshes, materials, textures...), keyed by the ids of the frames. Not thread safe: use it from the
/// rendering thread only.
/// </summary>
public sealed class SceneRenderer : IDisposable
{
	/// <summary>Creates the renderer on a device.</summary>
	public SceneRenderer( BorealisDevice device, RendererSettings settings )
	{
		throw new NotImplementedException();
	}

	/// <summary>
	/// Applies the resource upserts and frees of <paramref name="frame"/> and renders it. The returned pixels stay valid
	/// until the next call to <see cref="Render"/> or <see cref="Dispose"/>.
	/// </summary>
	public RenderResult Render( FrameData frame )
	{
		throw new NotImplementedException();
	}

	/// <summary>Frees resources outside of a render (<see cref="FrameData.Freed"/> semantics).</summary>
	public void Free( FreedData freed )
	{
		throw new NotImplementedException();
	}

	/// <summary>Releases all GPU resources.</summary>
	public void Dispose()
	{
		throw new NotImplementedException();
	}
}
