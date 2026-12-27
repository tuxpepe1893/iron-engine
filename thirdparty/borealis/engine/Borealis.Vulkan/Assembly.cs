global using System;
global using System.Collections.Generic;

using System.Runtime.CompilerServices;

[assembly: InternalsVisibleTo( "Borealis.Vulkan.Test" )]
// Iron Engine: the scene renderer and its tests (drivers/borealis) need skinning from raw data, custom vertex layouts and mesh disposal.
[assembly: InternalsVisibleTo( "Iron.Borealis" )]
[assembly: InternalsVisibleTo( "Iron.Borealis.Tests" )]

[assembly: InternalsVisibleTo( "Borealis.Drawing" )]
