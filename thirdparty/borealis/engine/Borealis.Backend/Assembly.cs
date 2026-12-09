global using Sandbox;
global using System;
global using System.Collections.Generic;

using System.Runtime.CompilerServices;

[assembly: InternalsVisibleTo( "Borealis.Vulkan.Test" )]
[assembly: InternalsVisibleTo( "borealislab" )]
[assembly: InternalsVisibleTo( "Sandbox.Engine" )]
[assembly: InternalsVisibleTo( "Sandbox.Rendering" )]
[assembly: InternalsVisibleTo( "Sandbox.Test.Integration" )]
// Iron Engine: the scene renderer and its tests (drivers/borealis) need skinning from raw data, custom vertex layouts and mesh disposal.
[assembly: InternalsVisibleTo( "Iron.Borealis" )]
[assembly: InternalsVisibleTo( "Iron.Borealis.Tests" )]
