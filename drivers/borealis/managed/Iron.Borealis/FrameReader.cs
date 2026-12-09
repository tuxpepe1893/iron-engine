#if IRON_GODOT
using System;
using Godot.Collections;

namespace Iron.Borealis;

/// <summary>
/// Converts the frame Dictionary the engine builds (drivers/borealis/scene) into <see cref="FrameData"/>. Keys and value
/// types are those of drivers/borealis/README.md. Missing optional keys give the defaults of <see cref="FrameData"/>.
/// </summary>
public static class FrameReader
{
	/// <summary>Reads a whole frame.</summary>
	public static FrameData Read( Dictionary frame )
	{
		throw new NotImplementedException();
	}

	/// <summary>Reads the "freed" dictionary (frame["freed"], or the argument of free_resources).</summary>
	public static FreedData ReadFreed( Dictionary freed )
	{
		throw new NotImplementedException();
	}
}
#endif
