using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Emit;
using System.Reflection.PortableExecutable;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;

namespace Iron.HotReload;

public sealed class Generation : IDisposable
{
    private sealed class Context : AssemblyLoadContext
    {
        private readonly Dictionary<string, (byte[] Dll, byte[]? Pdb)> _images = new(StringComparer.OrdinalIgnoreCase);
        private readonly IReadOnlyDictionary<string, Assembly> _shared;

        internal Context(string name, IReadOnlyDictionary<string, byte[]> files, IReadOnlyDictionary<string, Assembly> shared)
            : base(name, isCollectible: true)
        {
            _shared = shared;
            foreach (var (path, bytes) in files.Where(f => f.Key.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)))
            {
                using var reader = new PEReader(new MemoryStream(bytes, writable: false));
                if (!reader.HasMetadata) continue;
                var metadata = reader.GetMetadataReader();
                if (!metadata.IsAssembly) continue;
                var definition = metadata.GetAssemblyDefinition();
                var simpleName = metadata.GetString(definition.Name);
                if (_shared.ContainsKey(simpleName) || IsFramework(simpleName)) continue;
                if (!_images.TryAdd(simpleName, (bytes, files.GetValueOrDefault(Path.ChangeExtension(path, ".pdb")))))
                    throw new InvalidDataException($"Duplicate assembly identity: {simpleName}");
            }
        }

        protected override Assembly? Load(AssemblyName name)
        {
            if (name.Name == null) return null;
            if (_shared.TryGetValue(name.Name, out var shared)) return shared;
            if (_images.TryGetValue(name.Name, out var image))
            {
                using (var pe = new PEReader(new MemoryStream(image.Dll, writable: false)))
                {
                    var metadata = pe.GetMetadataReader();
                    foreach (var handle in metadata.TypeDefinitions)
                    {
                        var type = metadata.GetTypeDefinition(handle);
                        if (metadata.GetString(type.Name) == "<Module>" && type.GetMethods().Any(m =>
                            metadata.GetString(metadata.GetMethodDefinition(m).Name) == ".cctor"))
                            throw new ReloadRejectedException(name.Name, "module initializer cannot run during transactional staging");
                    }
                }
                using var dll = new MemoryStream(image.Dll, writable: false);
                using var pdb = image.Pdb == null ? null : new MemoryStream(image.Pdb, writable: false);
                return LoadFromStream(dll, pdb);
            }
            // Only runtime framework dependencies may escape the generation.
            if (IsFramework(name.Name)) return Default.LoadFromAssemblyName(name);
            throw new FileNotFoundException($"Dependency {name} is absent from the completed generation.");
        }

        private static bool IsFramework(string name)
        {
            var path = Path.Combine(Path.GetDirectoryName(typeof(object).Assembly.Location)!, name + ".dll");
            if (!File.Exists(path)) return false;
            // A self-contained export puts game DLLs next to CoreLib. Directory
            // membership alone must never promote them into shared contracts.
            var token = AssemblyName.GetAssemblyName(path).GetPublicKeyToken();
            return token != null && Convert.ToHexString(token) is
                "B03F5F7F11D50A3A" or "7CEC85D7BEA7798E" or "B77A5C561934E089" or "CC7B13FFCD2DDD51";
        }

        protected override IntPtr LoadUnmanagedDll(string unmanagedDllName)
            => throw new ReloadRejectedException(unmanagedDllName, "native libraries must be owned by a persistent host adapter");

        internal void ValidateWorkerReferences(bool strict, List<string> warnings)
        {
            foreach (var assembly in Assemblies)
            {
                var bytes = _images[assembly.GetName().Name!].Dll;
                using var pe = new PEReader(new MemoryStream(bytes, writable: false));
                var metadata = pe.GetMetadataReader();
                foreach (var handle in metadata.MemberReferences)
                {
                    var member = metadata.GetMemberReference(handle);
                    if (member.Parent.Kind != HandleKind.TypeReference) continue;
                    var type = metadata.GetTypeReference((TypeReferenceHandle)member.Parent);
                    var ns = metadata.GetString(type.Namespace);
                    var name = metadata.GetString(type.Name);
                    var method = metadata.GetString(member.Name);
                    if (ns.StartsWith("System.Reflection.Emit", StringComparison.Ordinal) ||
                        (ns == "System" && name == "Type" && method == "MakeGenericType"))
                    {
                        var reason = "dynamic type creation requires development instrumentation to track static state";
                        if (strict) throw new ReloadRejectedException($"{assembly.GetName().Name}: {ns}.{name}.{method}", reason);
                        warnings.Add($"{assembly.GetName().Name} uses {ns}.{name}.{method}: types created at runtime keep their old static state");
                    }
                    if ((ns == "System.Threading" && name is "Thread" or "ThreadPool" or "Timer") ||
                        (ns == "System.Threading.Tasks" && method is "Run" or "StartNew" or "ContinueWith"))
                    {
                        var reason = "external scheduling requires a cooperative persistent host adapter";
                        if (strict) throw new ReloadRejectedException($"{assembly.GetName().Name}: {ns}.{name}.{method}", reason);
                        warnings.Add($"{assembly.GetName().Name} uses {ns}.{name}.{method}: work already queued on other threads keeps running the old code");
                    }
                }
            }
        }

        internal void LoadDependencyClosure(Assembly entry)
        {
            var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var pending = new Queue<Assembly>();
            pending.Enqueue(entry);
            while (pending.TryDequeue(out var assembly))
            {
                if (!visited.Add(assembly.GetName().Name!)) continue;
                foreach (var reference in assembly.GetReferencedAssemblies())
                    if (reference.Name != null && _images.ContainsKey(reference.Name) && !_shared.ContainsKey(reference.Name))
                        pending.Enqueue(LoadFromAssemblyName(reference));
            }
        }
    }

    private Context? _context;
    private Assembly? _entry;
    public string Id { get; }
    public WeakReference Lifetime { get; }
    public Assembly Entry => _entry ?? throw new ObjectDisposedException(nameof(Generation));
    public Assembly[] Assemblies => _context?.Assemblies.ToArray() ?? throw new ObjectDisposedException(nameof(Generation));

    private Generation(GenerationManifest manifest, Context context, Assembly entry)
    {
        Id = manifest.Id;
        _context = context;
        _entry = entry;
        Lifetime = new WeakReference(context, trackResurrection: true);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static Generation Load(string directory, params Assembly[] sharedAssemblies)
    {
        var (manifest, files) = GenerationArtifact.Read(directory);
        var shared = sharedAssemblies.Append(typeof(Generation).Assembly).Distinct()
            .ToDictionary(a => a.GetName().Name!, StringComparer.OrdinalIgnoreCase);
        var context = new Context(manifest.Id, files, shared);
        try
        {
            var entry = context.LoadFromAssemblyName(new AssemblyName(Path.GetFileNameWithoutExtension(manifest.EntryAssembly)));
            context.LoadDependencyClosure(entry);
            return new Generation(manifest, context, entry);
        }
        catch { context.Unload(); throw; }
    }

    public Dictionary<Assembly, Assembly> ReplacementsFor(Generation outgoing)
    {
        var byName = Assemblies.ToDictionary(a => a.GetName().Name!);
        var replacements = new Dictionary<Assembly, Assembly>();
        foreach (var assembly in outgoing.Assemblies)
        {
            if (!byName.TryGetValue(assembly.GetName().Name!, out var replacement))
                throw new ReloadRejectedException(assembly.FullName!, "loaded dependency was removed");
            replacements.Add(assembly, replacement);
        }
        return replacements;
    }

    public IEnumerable<Type> ReferencedGenericStatics()
    {
        var assemblies = Assemblies.ToHashSet();
        var codes = typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(f => f.FieldType == typeof(OpCode)).Select(f => (OpCode)f.GetValue(null)!)
            .ToDictionary(c => unchecked((ushort)c.Value));
        var result = new HashSet<Type>();
        foreach (var assembly in assemblies)
        foreach (var owner in assembly.GetTypes())
        foreach (var method in owner.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Cast<MethodBase>().Concat(owner.GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance)))
        {
            var il = method.GetMethodBody()?.GetILAsByteArray();
            if (il == null) continue;
            for (var offset = 0; offset < il.Length;)
            {
                ushort code = il[offset++];
                if (code == 0xfe) code = (ushort)(0xfe00 | il[offset++]);
                var operand = codes[code].OperandType;
                if (operand is OperandType.InlineField or OperandType.InlineTok or OperandType.InlineType)
                {
                    var member = method.Module.ResolveMember(BitConverter.ToInt32(il, offset), owner.GetGenericArguments(),
                        method.IsGenericMethod ? method.GetGenericArguments() : null);
                    Type? type = member is FieldInfo { IsStatic: true } field ? field.DeclaringType : member as Type;
                    if (type != null && type.IsGenericType && assemblies.Contains(type.Assembly) &&
                        type.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static).Any(f => !f.IsLiteral))
                    {
                        if (type.ContainsGenericParameters)
                            throw new ReloadRejectedException($"{owner}.{method.Name}", "open generic static access requires development instrumentation");
                        result.Add(type);
                    }
                }
                offset += operand switch
                {
                    OperandType.InlineNone => 0,
                    OperandType.ShortInlineBrTarget or OperandType.ShortInlineI or OperandType.ShortInlineVar => 1,
                    OperandType.InlineVar => 2,
                    OperandType.InlineI8 or OperandType.InlineR => 8,
                    OperandType.InlineSwitch => 4 + 4 * BitConverter.ToInt32(il, offset),
                    _ => 4,
                };
            }
        }
        return result;
    }

    /// <summary>
    /// Checks what cannot be migrated at all (native entry points) and, for a strict reload, everything that can
    /// only be migrated with cooperative metadata. Lenient reloads map async state machines, lambdas and closures
    /// by their generated names, so what is merely risky (threads, timers, dynamic types) is reported as a warning.
    /// </summary>
    public IReadOnlyList<string> ValidateCooperativeExecution(MigrationOptions? options = null)
    {
        var strict = options?.Strict ?? false;
        var warnings = new List<string>();
        foreach (var assembly in Assemblies)
        {
            foreach (var type in assembly.GetTypes())
            foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
            {
                if (strict && method.IsDefined(typeof(AsyncStateMachineAttribute), false) && method.ReturnType != typeof(ReloadTask))
                    throw new ReloadRejectedException($"{type}.{method.Name}", "async work must use ReloadTask for transactional reload");
                if ((method.Attributes & MethodAttributes.PinvokeImpl) != 0)
                    throw new ReloadRejectedException($"{type}.{method.Name}", "native entry points require a persistent ownership adapter");
            }
        }
        _context!.ValidateWorkerReferences(strict, warnings);
        return warnings;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public void Dispose()
    {
        _entry = null;
        var context = _context;
        _context = null;
        context?.Unload();
    }
}
