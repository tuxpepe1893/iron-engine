using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using Borealis;
using Borealis.Backend;
using Iron.Borealis;
using Sandbox;

// Renders the phase 1 scene (ground, boxes, spheres, a sun with cascaded shadows, a point light, the atmosphere sky)
// offscreen through BorealisDevice, writes a PNG and asserts on pixels.
//
//   dotnet run -c Release --project drivers/borealis/tests/Iron.Borealis.Harness -- [contentDir] [slangDir] [options]
//
// Defaults, relative to the repository root: contentDir thirdparty/borealis/game, slangDir thirdparty/slang/linux-x86_64
// (the folder for the host platform), cache bin/borealis-harness/cache, png bin/borealis-harness/harness.png.
//   --cache DIR      shader cache folder (use a fresh one to see a cold run)
//   --png FILE       output image
//   --validation     enable the Vulkan validation layer
//   --shaders        run the shader suite (ShaderSuite.cs): every shader the renderer draws with
//   --materials      run the material scenes (MaterialSuite.cs): BaseMaterial3D properties onto the Borealis surface
//   --geometry       run the geometry suite (GeometrySuite.cs): lines, points, vertex colours, multimesh, skinning, blend shapes, alpha
//   --frames         run the FrameData scenes (FrameSuite.cs) instead of the phase 1 scene
//   --environment    run the environment scenes (EnvironmentSuite.cs): background, skies, ambient, fog
//   --soak FRAMES    render one scene for FRAMES frames without the engine and print the process memory (SoakSuite.cs); --resize changes the size every frame
//   --timeout SEC    how long to wait for shader compiles (default 600)
const int W = 800, H = 500;

var positional = new List<string>();
string cacheArg = null, pngArg = null;
var validation = false;
var timeout = 600;
var framesSuite = false;
var shadersSuite = false;
var materialsSuite = false;
var environmentSuite = false;
var geometrySuite = false;
var soakFrames = 0;
var soakResize = false;
for ( int i = 0; i < args.Length; i++ )
{
	switch ( args[i] )
	{
		case "--frames": framesSuite = true; break;
		case "--shaders": shadersSuite = true; break;
		case "--materials": materialsSuite = true; break;
		case "--environment": environmentSuite = true; break;
		case "--geometry": geometrySuite = true; break;
		case "--soak": soakFrames = int.Parse( args[++i] ); break;
		case "--resize": soakResize = true; break;
		case "--cache": cacheArg = args[++i]; break;
		case "--png": pngArg = args[++i]; break;
		case "--validation": validation = true; break;
		case "--timeout": timeout = int.Parse( args[++i] ); break;
		default: positional.Add( args[i] ); break;
	}
}

// The renderer keeps device-bound resources in process-wide caches. Run each selected suite
// as a standalone harness invocation so no suite can inherit another's materials or textures.
string[] suites = ["--frames", "--materials", "--geometry", "--environment", "--shaders", "--soak"];
var selected = suites.Where( args.Contains ).ToArray();
if ( selected.Length > 1 )
{
	var exitCode = 0;
	foreach ( var suite in selected )
	{
		var start = new ProcessStartInfo( Environment.ProcessPath ) { UseShellExecute = false };
		if ( Path.GetFileNameWithoutExtension( Environment.ProcessPath ).Equals( "dotnet", StringComparison.OrdinalIgnoreCase ) )
			start.ArgumentList.Add( typeof( ShaderSuite ).Assembly.Location );
		for ( int i = 0; i < args.Length; i++ )
		{
			var arg = args[i];
			if ( suites.Contains( arg ) && arg != suite )
			{
				if ( arg == "--soak" ) i++;
				continue;
			}
			start.ArgumentList.Add( arg );
		}
		using var child = Process.Start( start );
		child.WaitForExit();
		if ( child.ExitCode != 0 ) exitCode = 1;
	}
	return exitCode;
}

var root = FindRepoRoot();
var contentDir = positional.Count > 0 ? positional[0] : Path.Combine( root, "thirdparty", "borealis", "game" );
var slangDir = positional.Count > 1 ? positional[1] : Path.Combine( root, "thirdparty", "slang", HostPlatform() );
var cacheDir = cacheArg ?? Path.Combine( root, "bin", "borealis-harness", "cache" );
var pngPath = pngArg ?? Path.Combine( root, "bin", "borealis-harness", "harness.png" );
Directory.CreateDirectory( Path.GetDirectoryName( Path.GetFullPath( pngPath ) ) );
Console.WriteLine( $"content {contentDir}\nslang   {slangDir}\ncache   {cacheDir} ({(Directory.Exists( cacheDir ) && Directory.EnumerateFileSystemEntries( cacheDir ).Any() ? "warm" : "cold")})" );

if ( !BorealisDevice.IsSupported ) { Console.WriteLine( "FAIL: no Vulkan device" ); return 2; }

var total = Stopwatch.StartNew();
var messages = new List<string>();
var clock = Stopwatch.StartNew();
using var device = new BorealisDevice( new BorealisDeviceOptions
{
	ContentDir = contentDir, SlangDir = slangDir, CacheDir = cacheDir, Validation = validation,
	// A packaged game already carries the Iron shaders and their matching archives.
	ExtraContentDirs = Directory.Exists( Path.Combine( contentDir, "iron", "shaders" ) ) ? [] : [Path.Combine( root, "drivers", "borealis" )],
	Message = m => { lock ( messages ) messages.Add( m ); if ( m.StartsWith( "surface:" ) ) Console.WriteLine( "  " + m ); },
} );
Console.WriteLine( $"device: {device.Description} (created in {clock.Elapsed.TotalSeconds:F2} s)" );

if ( shadersSuite )
{
	var code = new ShaderSuite( device, Path.GetDirectoryName( Path.GetFullPath( pngPath ) ), TimeSpan.FromSeconds( timeout ) ).Run();
	lock ( messages ) { Console.WriteLine( $"driver messages: {messages.Count}" + string.Concat( messages.Take( 5 ).Select( m => "\n      " + m ) ) ); }
	return code;
}

if ( soakFrames > 0 )
{
	var renderer = new SceneRenderer( device, new RendererSettings { Validation = validation, Message = m => { lock ( messages ) messages.Add( m ); Console.WriteLine( "  message: " + m ); } } );
	return SoakSuite.Run( renderer, soakFrames, soakResize, TimeSpan.FromSeconds( timeout ) );
}

if ( geometrySuite )
{
	var renderer = new SceneRenderer( device, new RendererSettings { Validation = validation, Message = m => { lock ( messages ) messages.Add( m ); Console.WriteLine( "  message: " + m ); } } );
	return new GeometrySuite( device, renderer, Path.GetDirectoryName( Path.GetFullPath( pngPath ) ), TimeSpan.FromSeconds( timeout ) ).Run();
}

if ( environmentSuite )
{
	var suite = new EnvironmentSuite( device, new SceneRenderer( device, new RendererSettings { Validation = validation, Message = m => { lock ( messages ) messages.Add( m ); Console.WriteLine( "  message: " + m ); } } ), Path.GetDirectoryName( Path.GetFullPath( pngPath ) ), TimeSpan.FromSeconds( timeout ) );
	return suite.Run();
}

if ( framesSuite || materialsSuite )
{
	// FrameData driven scenes through SceneRenderer (FrameSuite.cs) instead of the phase 1 scene below.
	var suite = new FrameSuite( device, new SceneRenderer( device, new RendererSettings { Validation = validation, Message = m => { lock ( messages ) messages.Add( m ); Console.WriteLine( "  message: " + m ); } } ), Path.GetDirectoryName( Path.GetFullPath( pngPath ) ), TimeSpan.FromSeconds( timeout ) );
	var code = materialsSuite ? suite.RunMaterials() : suite.Run();
	if ( validation ) lock ( messages ) { Console.WriteLine( $"validation/driver messages: {messages.Count}" ); }
	return code;
}

var world = new RenderWorld();
world.Lighting.SunDirection = new Vector3( 0.5f, 0.35f, -0.8f ).Normal;
world.Lighting.SunColor = new Color( 1.25f, 1.15f, 1.0f );
world.Lighting.AmbientColor = new Color( 0.12f, 0.15f, 0.2f, 1 );
world.Lighting.SunShadowCascades = 3;
world.Lighting.SkyMaterial = device.CreateShaderMaterial( "shaders/atmosphere_sky.shader" );

var ground = device.CreateLitMaterial( "Ground", new Color( 0.55f, 0.55f, 0.5f ) );
var stone = device.CreateLitMaterial( "Stone", new Color( 0.8f, 0.75f, 0.68f ) );
var red = device.CreateLitMaterial( "Red", new Color( 0.85f, 0.2f, 0.15f ) );
var blue = device.CreateLitMaterial( "Blue", new Color( 0.2f, 0.4f, 0.9f ) );

world.Add( new MeshObject( Box( new Vector3( 2400, 2400, 8 ), ground, "Ground" ), new Transform( new Vector3( 0, 0, -4 ) ) ) );
var box = Box( new Vector3( 40, 40, 40 ), stone, "Box" );
var sphere = Sphere( 24, red, "Sphere" );
var tower = Box( new Vector3( 30, 30, 160 ), blue, "Tower" );
for ( int i = 0; i < 12; i++ )
{
	var a = i / 12f * MathF.Tau;
	world.Add( new MeshObject( i % 2 == 0 ? box : sphere, new Transform( new Vector3( MathF.Cos( a ) * 260, MathF.Sin( a ) * 260, i % 2 == 0 ? 20 : 24 ), Rotation.FromYaw( i * 20 ) ) ) );
}
world.Add( new MeshObject( tower, new Transform( new Vector3( 0, 0, 80 ) ) ) );
world.Add( new LightObject( LightObject.LightKind.Point, new Transform( new Vector3( 150, 150, 40 ) ) ) { Color = new Color( 1, 0.4f, 0.1f ) * 4, Radius = 250, CastShadows = false } );

var view = new RenderView { Name = "harness", FieldOfView = 70, ZNear = 4, ZFar = 4000, ClearColor = new Color( 0.32f, 0.42f, 0.55f ), Viewport = new Rect( 0, 0, W, H ) };
view.Position = new Vector3( 700, 300, 330 );
view.Rotation = Rotation.LookAt( -view.Position.WithZ( view.Position.z - 40 ) );
using var target = device.CreateTarget( W, H );

clock.Restart();
var frames = device.RenderUntilSettled( world, view, target, TimeSpan.FromSeconds( timeout ) );
var settle = clock.Elapsed.TotalSeconds;
var half = device.ReadRgba16F( target, out var w, out var h );
Console.WriteLine( $"rendered {frames} frames; shaders settled in {settle:F2} s; total {total.Elapsed.TotalSeconds:F2} s" );
Console.WriteLine( $"TIMING settle={settle:F2}s total={total.Elapsed.TotalSeconds:F2}s" );

// Linear HDR -> 8-bit sRGB for the PNG; checks work on the linear values.
var rgba = new byte[w * h * 4];
for ( int i = 0; i < w * h; i++ )
{
	for ( int c = 0; c < 3; c++ ) rgba[i * 4 + c] = (byte)MathF.Round( Srgb( (float)half[i * 4 + c] ) * 255 );
	rgba[i * 4 + 3] = 255;
}
File.WriteAllBytes( pngPath, Png( rgba, w, h ) );
Console.WriteLine( $"wrote {pngPath}" );

// ---- Assertions ----
var failures = new List<string>();
void Check( string what, bool ok, string measured )
{
	Console.WriteLine( $"  [{(ok ? "ok" : "FAIL")}] {what}: {measured}" );
	if ( !ok ) failures.Add( what );
}

(float r, float g, float b) Mean( int x0, int y0, int x1, int y1 )
{
	double r = 0, g = 0, b = 0; int n = 0;
	for ( int y = y0; y < y1; y++ )
		for ( int x = x0; x < x1; x++ )
		{
			var p = (y * w + x) * 4;
			r += (float)half[p]; g += (float)half[p + 1]; b += (float)half[p + 2]; n++;
		}
	return ((float)(r / n), (float)(g / n), (float)(b / n));
}

string Fmt( (float r, float g, float b) c ) => $"linear ({c.r:F3}, {c.g:F3}, {c.b:F3})";
float Luma( (float r, float g, float b) c ) => 0.2126f * c.r + 0.7152f * c.g + 0.0722f * c.b;

var distinct = new HashSet<uint>();
int nonFinite = 0;
for ( int i = 0; i < w * h; i++ )
{
	distinct.Add( (uint)(rgba[i * 4] << 16 | rgba[i * 4 + 1] << 8 | rgba[i * 4 + 2]) );
	for ( int c = 0; c < 3; c++ ) if ( !float.IsFinite( (float)half[i * 4 + c] ) ) nonFinite++;
}

Console.WriteLine( "pixel checks:" );
Check( "image is not uniform", distinct.Count > 500, $"{distinct.Count} distinct 8-bit colours" );
Check( "all values finite", nonFinite == 0, $"{nonFinite} NaN/Inf channels" );
Regions.Run( Check, Mean, Fmt, Luma );
// Without --validation the layer is not requested, so nothing is claimed about it; with --validation the layer must
// really be active (the device silently skips it when VK_LAYER_KHRONOS_validation is not installed), else this fails.
if ( validation ) Check( "Vulkan validation layer active", device.Gpu.ValidationEnabled, device.Gpu.ValidationEnabled ? "VK_LAYER_KHRONOS_validation" : "requested but VK_LAYER_KHRONOS_validation is not installed" );
else Console.WriteLine( "  validation layer: not run (pass --validation; it only runs if VK_LAYER_KHRONOS_validation is installed)" );
lock ( messages ) Check( validation ? "no Vulkan validation/driver messages" : "no Vulkan driver messages (validation layer off)", messages.Count == 0, $"{messages.Count} messages" + string.Concat( messages.Take( 5 ).Select( m => "\n      " + m ) ) );

Console.WriteLine( failures.Count == 0 ? "PASS" : $"FAIL: {failures.Count} check(s) failed" );
return failures.Count == 0 ? 0 : 1;

RenderMesh Box( Vector3 size, GpuMaterial material, string name )
{
	Vector3[] normals = [Vector3.Forward, Vector3.Backward, Vector3.Left, Vector3.Right, Vector3.Up, Vector3.Down];
	var vertices = new List<MeshVertex>();
	var indices = new List<uint>();
	foreach ( var n in normals )
	{
		var u = MathF.Abs( n.z ) > 0.5f ? Vector3.Forward : Vector3.Cross( Vector3.Up, n );
		var v = Vector3.Cross( n, u );
		var first = (uint)vertices.Count;
		vertices.Add( new MeshVertex( (n - u - v) * 0.5f * size, n, new Vector2( 0, 1 ) ) );
		vertices.Add( new MeshVertex( (n + u - v) * 0.5f * size, n, new Vector2( 1, 1 ) ) );
		vertices.Add( new MeshVertex( (n + u + v) * 0.5f * size, n, new Vector2( 1, 0 ) ) );
		vertices.Add( new MeshVertex( (n - u + v) * 0.5f * size, n, new Vector2( 0, 0 ) ) );
		indices.AddRange( [first, first + 1, first + 2, first, first + 2, first + 3] );
	}

	return device.CreateMesh( vertices.ToArray(), indices.ToArray(), material, name );
}

RenderMesh Sphere( float radius, GpuMaterial material, string name )
{
	const int rings = 16, segments = 24;
	var vertices = new List<MeshVertex>();
	var indices = new List<uint>();
	for ( int r = 0; r <= rings; r++ )
		for ( int s = 0; s <= segments; s++ )
		{
			var phi = r / (float)rings * MathF.PI;
			var theta = s / (float)segments * MathF.Tau;
			var n = new Vector3( MathF.Sin( phi ) * MathF.Cos( theta ), MathF.Sin( phi ) * MathF.Sin( theta ), MathF.Cos( phi ) );
			vertices.Add( new MeshVertex( n * radius, n, new Vector2( s / (float)segments, r / (float)rings ) ) );
		}

	for ( int r = 0; r < rings; r++ )
		for ( int s = 0; s < segments; s++ )
		{
			var a = (uint)(r * (segments + 1) + s);
			var b = a + segments + 1;
			indices.AddRange( [a, b + 1, a + 1, a, b, b + 1] );
		}

	return device.CreateMesh( vertices.ToArray(), indices.ToArray(), material, name );
}

static float Srgb( float v )
{
	v = Math.Clamp( float.IsNaN( v ) ? 0 : v, 0, 1 );
	return v <= 0.0031308f ? v * 12.92f : 1.055f * MathF.Pow( v, 1 / 2.4f ) - 0.055f;
}

static string FindRepoRoot()
{
	foreach ( var start in new[] { Directory.GetCurrentDirectory(), AppContext.BaseDirectory } )
		for ( var d = new DirectoryInfo( start ); d is not null; d = d.Parent )
			if ( Directory.Exists( Path.Combine( d.FullName, "thirdparty", "borealis", "game" ) ) ) return d.FullName;
	throw new DirectoryNotFoundException( "Run from inside the iron-engine checkout (or pass the content and Slang folders)." );
}

static string HostPlatform()
{
	var os = OperatingSystem.IsWindows() ? "windows" : OperatingSystem.IsMacOS() ? "macos" : "linux";
	var arch = System.Runtime.InteropServices.RuntimeInformation.OSArchitecture == System.Runtime.InteropServices.Architecture.Arm64 ? "aarch64" : "x86_64";
	return $"{os}-{arch}";
}

static byte[] Png( byte[] rgba, int w, int h )
{
	var raw = new MemoryStream();
	for ( int y = 0; y < h; y++ ) { raw.WriteByte( 0 ); raw.Write( rgba, y * w * 4, w * 4 ); }
	var comp = new MemoryStream();
	using ( var z = new ZLibStream( comp, CompressionLevel.Fastest, true ) ) raw.WriteTo( z );
	var png = new MemoryStream();
	png.Write( [137, 80, 78, 71, 13, 10, 26, 10] );
	var header = new byte[13];
	BigEndian( header, 0, (uint)w );
	BigEndian( header, 4, (uint)h );
	header[8] = 8;
	header[9] = 6;
	Chunk( png, "IHDR", header );
	Chunk( png, "IDAT", comp.ToArray() );
	Chunk( png, "IEND", [] );
	return png.ToArray();

	static void BigEndian( byte[] b, int o, uint v ) { b[o] = (byte)(v >> 24); b[o + 1] = (byte)(v >> 16); b[o + 2] = (byte)(v >> 8); b[o + 3] = (byte)v; }

	static void Chunk( Stream s, string type, byte[] data )
	{
		var length = new byte[4];
		BigEndian( length, 0, (uint)data.Length );
		s.Write( length );
		var body = new byte[4 + data.Length];
		for ( int i = 0; i < 4; i++ ) body[i] = (byte)type[i];
		data.CopyTo( body, 4 );
		s.Write( body );
		uint crc = 0xFFFFFFFF;
		foreach ( var b in body )
		{
			crc ^= b;
			for ( int k = 0; k < 8; k++ ) crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320u : crc >> 1;
		}

		var sum = new byte[4];
		BigEndian( sum, 0, ~crc );
		s.Write( sum );
	}
}
