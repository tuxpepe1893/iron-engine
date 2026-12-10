var code = Iron.Mounting.Tests.Runner.Run();
if (code == 0)
    Console.WriteLine("IRON_MOUNTING_PASS: discovery, install detection (Steam, GOG and Epic locators, drop-in assemblies, command line), settings round trip, mount lifecycle, failure states, resource indexing and lookup, derived resources, loaders, concurrent mounts, reload replacement");
return code;
