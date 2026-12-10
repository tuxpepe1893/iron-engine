using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Iron.Borealis;

/// <summary>
/// Renders one scene (floor, box, sun with shadow, camera) for many frames through <see cref="SceneRenderer"/> without the engine and
/// prints the process memory every 250 frames: native growth that stays with the renderer (Borealis, the Vulkan driver) shows here.
/// Run with <c>--soak FRAMES</c> (a fixed size) or <c>--soak FRAMES --resize</c> (the size changes every frame, as when a window is dragged).
/// The run fails when the resident memory grows by more than 64 MiB between frame 500 and the end.
/// </summary>
static class SoakSuite
{
	public static int Run( SceneRenderer renderer, int frames, bool resize, TimeSpan timeout )
	{
		const int W = 1000, H = 700;
		var camera = FrameBuilders.LookAt( (0, 2, 7), (0, 0.5f, 0) );
		var proj = FrameBuilders.Perspective( 50, (float)W / H, 0.1f, 100 );
		var first = FrameBuilders.Frame( W, H, camera, proj );
		first.Materials.Add( FrameBuilders.Material( 1, 0.5f, 0.5f, 0.5f ) );
		first.Materials.Add( FrameBuilders.Material( 2, 0.8f, 0.2f, 0.2f ) );
		first.Meshes.Add( FrameBuilders.Box( 1, 20, 0.2f, 20, 1 ) );
		first.Meshes.Add( FrameBuilders.Box( 2, 1, 1, 1, 2 ) );
		first.Instances.Add( FrameBuilders.Instance( 1, 1, FrameBuilders.Xform( 0, -0.1f, 0 ), 1 ) );
		first.Instances.Add( FrameBuilders.Instance( 2, 2, FrameBuilders.Xform( 0, 0.5f, 0 ), 2 ) );
		first.Visible = new[] { 1, 2 };
		first.Lights.Add( FrameBuilders.Sun( 1, 50, 1, shadow: true ) );

		var result = renderer.Render( first );
		var bare = FrameBuilders.WithoutUpserts( first );
		var clock = Stopwatch.StartNew();
		while ( result.ShadersPending )
		{
			if ( clock.Elapsed > timeout ) throw new TimeoutException( "shaders did not settle" );
			System.Threading.Thread.Sleep( 30 );
			result = renderer.Render( bare );
		}

		long at500 = 0, last = 0;
		for ( int n = 1; n <= frames; n++ )
		{
			if ( resize ) { bare.Width = W - n % 64; bare.Height = H - n % 48; }
			renderer.Render( bare );
			if ( n % 250 == 0 || n == 500 )
			{
				var (rss, anon) = Memory();
				if ( n == 500 ) at500 = rss;
				last = rss;
				Console.WriteLine( $"frame {n,6}: RSS {rss >> 20} MiB, anonymous {anon >> 20} MiB, managed {GC.GetTotalMemory( false ) >> 20} MiB" );
			}
		}

		var growth = frames > 500 ? last - at500 : 0;
		Console.WriteLine( $"RSS growth from frame 500 to {frames}: {growth >> 20} MiB" );
		var ok = growth <= (64L << 20);
		Console.WriteLine( ok ? "SOAK PASS" : "SOAK FAIL: the resident memory keeps growing" );
		return ok ? 0 : 1;
	}

	static (long Rss, long Anon) Memory()
	{
		long Field( string name ) => File.ReadLines( "/proc/self/status" ).Where( l => l.StartsWith( name ) ).Select( l => long.Parse( l.Split( ':' )[1].Trim().Split( ' ' )[0] ) * 1024 ).FirstOrDefault();
		return (Field( "VmRSS" ), Field( "RssAnon" ));
	}
}
