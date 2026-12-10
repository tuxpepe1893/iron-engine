#nullable enable

using System;
using Godot;
using Godot.NativeInterop;
using Iron.Mounting;

namespace GodotPlugins
{
    /// <summary>
    /// Serves <c>mount://ident/path</c> to <c>ResourceLoader</c>: recognizes the paths, says whether they exist and what
    /// they are, and loads them through the mounts (<see cref="Mounts"/>).
    /// </summary>
    /// <remarks>
    /// This class is in GodotPlugins and not in GodotSharp on purpose. Godot attaches a script to a managed subclass of an
    /// engine class so the engine can call its overrides, and it treats every class in GodotSharp.dll as an engine class
    /// (<c>GodotObject.IsNativeClass</c>), so a subclass there never gets a script. There are no source generators for
    /// this assembly either, so the two methods below are what they would write: they tell the engine which virtual
    /// methods this class has. The base class (generated) does the rest, calling <c>_Load</c> and the other overrides.
    /// </remarks>
    [Tool] // the editor must call the overrides too
    internal sealed class MountResourceFormatLoader : ResourceFormatLoader
    {
        private static readonly StringName RecognizePathName = "_recognize_path";
        private static readonly StringName ExistsName = "_exists";
        private static readonly StringName GetResourceTypeName = "_get_resource_type";
        private static readonly StringName LoadName = "_load";
        private static readonly StringName RecognizePathMethod = "_RecognizePath";
        private static readonly StringName ExistsMethod = "_Exists";
        private static readonly StringName GetResourceTypeMethod = "_GetResourceType";
        private static readonly StringName LoadMethod = "_Load";

        private static MountResourceFormatLoader? _installed;

        /// <summary>Register the loader with the engine, before the loaders of other formats. Once.</summary>
        public static void Install()
        {
            if (_installed is not null)
                return;

            var loader = new MountResourceFormatLoader();
            // In front, so that a mount://.../x.png is ours and not the Image loader's.
            ResourceLoader.AddResourceFormatLoader(loader, atFront: true);
            _installed = loader;
        }

        /// <inheritdoc />
        public override bool _RecognizePath(string path, StringName type) => Mounts.IsMountPath(path);

        /// <inheritdoc />
        public override bool _Exists(string path) => Mounts.Exists(path);

        /// <inheritdoc />
        public override string _GetResourceType(string path) => Mounts.GetResourceType(path);

        /// <inheritdoc />
        public override Variant _Load(string path, string originalPath, bool useSubThreads, int cacheMode)
        {
            var resource = Mounts.LoadOrFallback(path, out var error);
            if (resource is not null)
                return Variant.From(resource);

            // A returned Error code is how a loader says no.
            return Variant.From((long)(error == Error.Ok ? Error.Failed : error));
        }

        /// <summary>Tells the engine this class implements the virtual methods above (it asks with their C# and native names).</summary>
        protected override bool HasGodotClassMethod(in godot_string_name method)
        {
            // A C# script instance is asked with the C# names (_RecognizePath); the generated dispatch asks again with the
            // native ones (_recognize_path) before it calls the override.
            return method == RecognizePathMethod || method == RecognizePathName
                || method == ExistsMethod || method == ExistsName
                || method == GetResourceTypeMethod || method == GetResourceTypeName
                || method == LoadMethod || method == LoadName
                || base.HasGodotClassMethod(method);
        }

        /// <summary>
        /// Declared so the engine uses these two methods for this class: it only asks a script class that declares
        /// <c>InvokeGodotClassMethod</c> about methods that no generated code described.
        /// </summary>
        protected override bool InvokeGodotClassMethod(in godot_string_name method, NativeVariantPtrArgs args, out godot_variant ret)
        {
            return base.InvokeGodotClassMethod(method, args, out ret);
        }
    }
}
