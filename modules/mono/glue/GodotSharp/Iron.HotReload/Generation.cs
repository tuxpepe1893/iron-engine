using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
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
                            throw new ModuleInitializerException(name.Name);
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

        internal byte[] Image(Assembly assembly) => _images[assembly.GetName().Name!].Dll;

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
    // What the reload coordinator asks about a generation on every swap. A generation never changes, and it is the
    // candidate of one swap and the outgoing generation of the next, so each answer is worked out once.
    private IReadOnlyList<string>? _lenientWarnings, _strictWarnings;
    private Type[]? _genericStatics, _staticRootTypes;
    // An Edit and Continue delta changes method bodies and adds members of the running assembly, so the answers above are
    // only valid for the number of deltas that had been applied when they were worked out.
    private int _cacheEpoch;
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
        catch (Exception exception)
        {
            context.Unload();
            // The runtime wraps what the load context throws while it resolves an assembly.
            if (exception is FileLoadException { InnerException: ReloadRejectedException rejected }) throw rejected;
            throw;
        }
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

    /// <summary>The closed generic types of this generation whose static state is reached from IL. Scans the IL of every method once.</summary>
    public IEnumerable<Type> ReferencedGenericStatics()
    {
        DropStaleCaches();
        return _genericStatics ??= _cacheEpoch == 0 ? ScanGenericStatics() : ScanGenericStaticsLive();
    }

    // Forgets the cached answers when a delta was applied to one of the assemblies since they were worked out.
    private void DropStaleCaches()
    {
        var epoch = 0;
        foreach (var assembly in Assemblies) epoch += DeltaPatches.Epoch(assembly);
        if (epoch == _cacheEpoch) return;
        _cacheEpoch = epoch;
        _lenientWarnings = _strictWarnings = null;
        _genericStatics = _staticRootTypes = null;
    }

    // The same scan through reflection, which sees the bodies that deltas replaced; the assembly image only has the original ones.
    private Type[] ScanGenericStaticsLive()
    {
        var assemblies = Assemblies.ToHashSet();
        const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
        var result = new HashSet<Type>();
        foreach (var assembly in assemblies)
            foreach (var owner in assembly.GetTypes())
                foreach (var method in owner.GetMethods(All | BindingFlags.DeclaredOnly).Cast<MethodBase>().Concat(owner.GetConstructors(All)))
                {
                    var il = method.GetMethodBody()?.GetILAsByteArray();
                    if (il == null) continue;
                    for (var offset = 0; offset < il.Length;)
                    {
                        ushort code = il[offset++];
                        if (code == 0xfe) code = (ushort)(0xfe00 | il[offset++]);
                        var operand = OpCodesByValue[code].OperandType;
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
        return result.ToArray();
    }

    private static readonly Dictionary<ushort, OpCode> OpCodesByValue = typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static)
        .Where(f => f.FieldType == typeof(OpCode)).Select(f => (OpCode)f.GetValue(null)!)
        .ToDictionary(c => unchecked((ushort)c.Value));

    // Reads the IL straight from the assembly image and resolves only the operands that can name a generic type,
    // instead of asking reflection for the body of every method and resolving every operand.
    private Type[] ScanGenericStatics()
    {
        var assemblies = Assemblies.ToHashSet();
        var result = new HashSet<Type>();
        foreach (var assembly in assemblies)
        {
            using var pe = new PEReader(new MemoryStream(_context!.Image(assembly), writable: false), PEStreamOptions.PrefetchEntireImage);
            var metadata = pe.GetMetadataReader();
            var module = assembly.ManifestModule;
            var genericTypes = new Dictionary<TypeDefinitionHandle, bool>();
            bool IsGenericDefinition(TypeDefinitionHandle handle)
            {
                if (!genericTypes.TryGetValue(handle, out var generic))
                    genericTypes[handle] = generic = metadata.GetTypeDefinition(handle).GetGenericParameters().Count > 0;
                return generic;
            }
            // Whether the operand could be a generic type, or a static field of one.
            bool MayNameGenericType(EntityHandle handle)
            {
                switch (handle.Kind)
                {
                    case HandleKind.TypeDefinition: return IsGenericDefinition((TypeDefinitionHandle)handle);
                    case HandleKind.FieldDefinition: return IsGenericDefinition(metadata.GetFieldDefinition((FieldDefinitionHandle)handle).GetDeclaringType());
                    case HandleKind.TypeReference: return metadata.GetString(metadata.GetTypeReference((TypeReferenceHandle)handle).Name).Contains('`');
                    case HandleKind.TypeSpecification: return IsGenericInstance(metadata.GetTypeSpecification((TypeSpecificationHandle)handle));
                    case HandleKind.MemberReference:
                        var member = metadata.GetMemberReference((MemberReferenceHandle)handle);
                        return member.GetKind() == MemberReferenceKind.Field && member.Parent.Kind == HandleKind.TypeSpecification &&
                            IsGenericInstance(metadata.GetTypeSpecification((TypeSpecificationHandle)member.Parent));
                    default: return false;
                }
            }
            bool IsGenericInstance(TypeSpecification spec) => metadata.GetBlobReader(spec.Signature).ReadByte() == (byte)SignatureTypeCode.GenericTypeInstance;

            // Tokens resolve to the same member in every method that is not generic itself and does not belong to a generic type.
            var resolved = new Dictionary<int, Type?>();
            foreach (var typeHandle in metadata.TypeDefinitions)
            {
                var typeDefinition = metadata.GetTypeDefinition(typeHandle);
                var ownerIsGeneric = IsGenericDefinition(typeHandle);
                foreach (var methodHandle in typeDefinition.GetMethods())
                {
                    var definition = metadata.GetMethodDefinition(methodHandle);
                    if (definition.RelativeVirtualAddress == 0) continue;
                    var il = pe.GetMethodBody(definition.RelativeVirtualAddress).GetILBytes();
                    if (il == null) continue;
                    var contextFree = !ownerIsGeneric && definition.GetGenericParameters().Count == 0;
                    for (var offset = 0; offset < il.Length;)
                    {
                        ushort code = il[offset++];
                        if (code == 0xfe) code = (ushort)(0xfe00 | il[offset++]);
                        var operand = OpCodesByValue[code].OperandType;
                        if (operand is OperandType.InlineField or OperandType.InlineTok or OperandType.InlineType)
                        {
                            var token = BitConverter.ToInt32(il, offset);
                            if (MayNameGenericType(MetadataTokens.EntityHandle(token)))
                            {
                                MethodBase? method = null;
                                Type? type;
                                if (!contextFree || !resolved.TryGetValue(token, out type))
                                {
                                    MemberInfo member;
                                    if (contextFree) member = module.ResolveMember(token)!;
                                    else
                                    {
                                        method = module.ResolveMethod(MetadataTokens.GetToken(methodHandle))!;
                                        member = module.ResolveMember(token, method.DeclaringType!.GetGenericArguments(), method.IsGenericMethod ? method.GetGenericArguments() : null)!;
                                    }
                                    type = member is FieldInfo { IsStatic: true } field ? field.DeclaringType : member as Type;
                                    if (type != null && !(type.IsGenericType && assemblies.Contains(type.Assembly) &&
                                        type.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static).Any(f => !f.IsLiteral)))
                                        type = null;
                                    if (contextFree) resolved[token] = type;
                                }
                                if (type != null)
                                {
                                    if (type.ContainsGenericParameters)
                                    {
                                        method ??= module.ResolveMethod(MetadataTokens.GetToken(methodHandle))!;
                                        throw new ReloadRejectedException($"{method.DeclaringType}.{method.Name}", "open generic static access requires development instrumentation");
                                    }
                                    result.Add(type);
                                }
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
            }
        }
        return result.ToArray();
    }

    /// <summary>The static parameterless methods of this generation marked with <typeparamref name="T"/>, in a stable order.</summary>
    internal MethodInfo[] StaticHooks<T>() where T : Attribute
        => Assemblies.SelectMany(a => a.GetTypes()).Where(t => !t.ContainsGenericParameters).OrderBy(t => t.FullName, StringComparer.Ordinal)
            .SelectMany(t => t.GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)
                .Where(m => m.GetParameters().Length == 0 && !m.ContainsGenericParameters && m.IsDefined(typeof(T), false)).OrderBy(m => m.Name, StringComparer.Ordinal))
            .ToArray();

    /// <summary>
    /// The non-generic types of this generation that have static fields to migrate: no compiler-generated or
    /// [SkipHotload] types and no types that only have constants. Worked out once per generation; the host's
    /// ownership of a type is not part of it because that can change between swaps.
    /// </summary>
    public IReadOnlyList<Type> StaticRootTypes()
    {
        DropStaleCaches();
        return _staticRootTypes ??= Assemblies.SelectMany(a => a.GetTypes()).Where(t => !t.ContainsGenericParameters &&
            !t.IsDefined(typeof(CompilerGeneratedAttribute), false) && !t.IsDefined(typeof(SkipHotloadAttribute), false) &&
            t.GetFields(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly).Any(f => !f.IsLiteral)).ToArray();
    }

    /// <summary>
    /// Checks what cannot be migrated at all (native entry points) and, for a strict reload, everything that can
    /// only be migrated with cooperative metadata. Lenient reloads map async state machines, lambdas and closures
    /// by their generated names, so what is merely risky (threads, timers, dynamic types) is reported as a warning.
    /// </summary>
    public IReadOnlyList<string> ValidateCooperativeExecution(MigrationOptions? options = null)
    {
        var strict = options?.Strict ?? false;
        DropStaleCaches();
        // Only a generation that passed is remembered: a rejection is raised again on every attempt.
        return (strict ? _strictWarnings : _lenientWarnings) ?? (strict ? _strictWarnings = ValidateCore(true) : _lenientWarnings = ValidateCore(false));
    }

    private IReadOnlyList<string> ValidateCore(bool strict)
    {
        var warnings = new List<string>();
        // Walking every method through reflection is the slow part. A lenient validation only looks for native entry
        // points, which the metadata answers; the walk then only runs to name the offender (or for the strict async check).
        foreach (var assembly in strict || HasNativeEntryPoint() ? Assemblies : Array.Empty<Assembly>())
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

    private bool HasNativeEntryPoint()
    {
        foreach (var assembly in Assemblies)
        {
            using var pe = new PEReader(new MemoryStream(_context!.Image(assembly), writable: false), PEStreamOptions.PrefetchEntireImage);
            var metadata = pe.GetMetadataReader();
            foreach (var handle in metadata.MethodDefinitions)
                if ((metadata.GetMethodDefinition(handle).Attributes & MethodAttributes.PinvokeImpl) != 0)
                    return true;
        }
        return false;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public void Dispose()
    {
        _entry = null;
        // The cached answers hold types of the context that is about to be unloaded.
        _lenientWarnings = _strictWarnings = null;
        _genericStatics = _staticRootTypes = null;
        var context = _context;
        _context = null;
        context?.Unload();
    }
}
