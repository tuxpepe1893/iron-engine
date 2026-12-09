using System;

// The regions the checks sample, in pixels of the 800x500 image (see bin/borealis-harness/harness.png). Each is the mean of a
// 9x9 patch of the linear RGBA16F target. The thresholds are well inside what was measured (printed with each check).
static class Regions
{
	public static void Run( Action<string, bool, string> check, Func<int, int, int, int, (float r, float g, float b)> mean, Func<(float r, float g, float b), string> fmt, Func<(float r, float g, float b), float> luma )
	{
		(float r, float g, float b) At( int x, int y ) => mean( x - 4, y - 4, x + 5, y + 5 );

		// The atmosphere sky: above the horizon, bright and not the clear colour (0.32, 0.42, 0.55) the view would show if the
		// sky had not drawn; the horizon is darker than the zenith.
		var sky = At( 400, 8 );
		var horizon = At( 400, 80 );
		var clear = (r: 0.32f, g: 0.42f, b: 0.55f);
		var distance = MathF.Abs( sky.r - clear.r ) + MathF.Abs( sky.g - clear.g ) + MathF.Abs( sky.b - clear.b );
		check( "sky is the atmosphere sky, not the clear colour", distance > 1.0f && luma( sky ) > 1.0f, $"{fmt( sky )}, distance to clear colour {distance:F2}" );
		check( "sky is brighter than the sunlit ground", luma( sky ) > 3 * luma( At( 340, 440 ) ), $"sky luma {luma( sky ):F2}, ground luma {luma( At( 340, 440 ) ):F2}" );
		check( "sky is redder toward the horizon than at the top", horizon.r / horizon.b > sky.r / sky.b, $"R/B {horizon.r / horizon.b:F2} at the horizon, {sky.r / sky.b:F2} at the top" );

		// A red sphere (the scene's red material, the one at the right edge of the ring): red dominates.
		var red = At( 585, 288 );
		check( "red sphere is red", red.r > 5 * red.g && red.r > 5 * red.b && red.r > 0.2f, fmt( red ) );

		// The blue tower: blue dominates.
		var blue = At( 400, 230 );
		check( "blue tower is blue", blue.b > 3 * blue.r && blue.b > 3 * blue.g, fmt( blue ) );

		// A shadowed ground patch (under the left box, cast by the sun with cascaded shadows) against lit ground beside it.
		var shadow = At( 304, 386 );
		var lit = (luma( At( 255, 386 ) ) + luma( At( 270, 400 ) )) / 2;
		check( "shadowed ground is darker than lit ground", luma( shadow ) < 0.6f * lit, $"shadow luma {luma( shadow ):F3}, lit luma {lit:F3} (ratio {luma( shadow ) / lit:F2})" );
	}
}
