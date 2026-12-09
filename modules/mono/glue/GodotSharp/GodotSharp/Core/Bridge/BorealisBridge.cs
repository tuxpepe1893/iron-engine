using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using Godot.NativeInterop;

#nullable enable

namespace Godot.Bridge
{
    /// <summary>
    /// Loads the managed Borealis 3D renderer (Iron.Borealis.dll) into the default AssemblyLoadContext, so that it shares
    /// GodotSharp, and lets it fill the native BorealisBackendFunctions table (drivers/borealis/borealis_backend.h).
    /// Called once by the engine after .NET started (editor and exported games).
    /// </summary>
    internal static class BorealisBridge
    {
        // Where Borealis looks for the native Slang libraries below its "game" folder.
        private static string NativeFolderName()
        {
            if (OperatingSystem.IsWindows())
                return "win64";
            if (OperatingSystem.IsMacOS())
                return "osxarm64";
            return "linuxsteamrt64";
        }

        [UnmanagedCallersOnly]
        internal static unsafe godot_bool Initialize(IntPtr functionTable, godot_string* borealisDir)
        {
            try
            {
                string directory = Marshaling.ConvertStringToManaged(*borealisDir);
                string assemblyPath = Path.Combine(directory, "Iron.Borealis.dll");
                if (!File.Exists(assemblyPath))
                    return godot_bool.False;

                // Iron.Borealis must share this GodotSharp instance (its native callback table is the initialized one), so it is
                // loaded into the context GodotSharp lives in: the default context in the editor, but the isolated context of
                // the game assembly in an exported game, where the default context would load a second, uninitialized copy.
                // The vendored Borealis assemblies sit next to Iron.Borealis.dll, which no context probes. GodotSharp itself
                // was loaded by path (not by name), so it is handed out from here.
                Assembly godotSharp = typeof(BorealisBridge).Assembly;
                AssemblyLoadContext context = AssemblyLoadContext.GetLoadContext(godotSharp) ?? AssemblyLoadContext.Default;
                context.Resolving += (_, name) =>
                {
                    if (name.Name == godotSharp.GetName().Name)
                        return godotSharp;
                    string candidate = Path.Combine(directory, name.Name + ".dll");
                    return File.Exists(candidate) ? context.LoadFromAssemblyPath(candidate) : null;
                };

                Assembly assembly = context.LoadFromAssemblyPath(assemblyPath);
                Type? host = assembly.GetType("Iron.Borealis.Host");
                System.Reflection.MethodInfo? register = host?.GetMethod("Register", BindingFlags.Public | BindingFlags.Static);
                if (register == null)
                {
                    Console.Error.WriteLine("Borealis: Iron.Borealis.Host.Register was not found in " + assemblyPath);
                    return godot_bool.False;
                }

                string contentRoot = Path.Combine(directory, "game");
                string nativeDir = Path.Combine(contentRoot, "bin", NativeFolderName());
                register.Invoke(null, new object[] { functionTable, contentRoot, nativeDir });
                return godot_bool.True;
            }
            catch (Exception e)
            {
                Console.Error.WriteLine(e);
                return godot_bool.False;
            }
        }
    }
}
