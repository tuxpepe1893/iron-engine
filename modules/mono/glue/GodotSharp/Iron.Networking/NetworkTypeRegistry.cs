using System.Collections.Concurrent;
using System.ComponentModel;

namespace Iron.Networking;

/// <summary>
/// One synchronized member of a networked type. Instances are created by generated code (or by the engine for
/// built-in members such as transforms) and give the network system typed, reflection-free access.
/// </summary>
public abstract class SyncMemberInfo
{
    /// <summary>Create a member description.</summary>
    protected SyncMemberInfo(string name, int hash, SyncFlags flags, Type valueType)
    {
        Name = name;
        Hash = hash;
        Flags = flags;
        ValueType = valueType;
    }

    /// <summary>Member name.</summary>
    public string Name { get; }

    /// <summary>Stable hash of the declaring type and member name, identical on every peer running the same build.</summary>
    public int Hash { get; }

    /// <summary>Synchronization flags.</summary>
    public SyncFlags Flags { get; }

    /// <summary>The member's value type.</summary>
    public Type ValueType { get; }

    /// <summary>Whether the host authors this member regardless of ownership.</summary>
    public bool IsFromHost => (Flags & SyncFlags.FromHost) != 0;

    /// <summary>Write the current value of the member on <paramref name="component"/>.</summary>
    public abstract void Write(object component, NetWriter writer);

    /// <summary>Read a value and assign it to the member on <paramref name="component"/>.</summary>
    public abstract void Read(object component, NetReader reader);

    /// <summary>Create receive-side interpolation state, or <c>null</c> when the member is not interpolated.</summary>
    internal abstract ISyncInterpolation? CreateInterpolation();
}

/// <summary>
/// Typed <see cref="SyncMemberInfo"/> backed by accessor delegates.
/// </summary>
/// <typeparam name="TOwner">Declaring type.</typeparam>
/// <typeparam name="TValue">Value type.</typeparam>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class SyncMember<TOwner, TValue> : SyncMemberInfo where TOwner : class
{
    private readonly Func<TOwner, TValue> _get;
    private readonly Action<TOwner, TValue> _set;
    private readonly Action<NetWriter, TValue>? _write;
    private readonly Func<NetReader, TValue>? _read;

    /// <summary>Create a member from accessors.</summary>
    public SyncMember(string name, int hash, SyncFlags flags, Func<TOwner, TValue> get, Action<TOwner, TValue> set)
        : base(name, hash, flags, typeof(TValue))
    {
        _get = get;
        _set = set;
    }

    /// <summary>
    /// Create a member that encodes its value with <paramref name="write"/> and <paramref name="read"/> instead of the
    /// serializer registered for <typeparamref name="TValue"/> (see <see cref="NetQuantize"/>). The reader holds exactly
    /// the bytes of one value.
    /// </summary>
    public SyncMember(string name, int hash, SyncFlags flags, Func<TOwner, TValue> get, Action<TOwner, TValue> set, Action<NetWriter, TValue> write, Func<NetReader, TValue> read)
        : this(name, hash, flags, get, set)
    {
        _write = write;
        _read = read;
    }

    /// <inheritdoc />
    public override void Write(object component, NetWriter writer)
    {
        var value = _get((TOwner)component);
        if (_write != null)
            _write(writer, value);
        else
            NetSerializer<TValue>.Write(writer, value);
    }

    /// <inheritdoc />
    public override void Read(object component, NetReader reader)
    {
        var owner = (TOwner)component;
        var value = _read != null ? _read(reader) : NetSerializer<TValue>.Read(reader);
        // Synchronized collections update in place so references held by game code stay valid.
        if (value is INetCollection incoming && _get(owner) is INetCollection current)
        {
            current.ReplaceFrom(incoming);
            return;
        }
        _set(owner, value);
    }

    internal override ISyncInterpolation? CreateInterpolation()
    {
        if ((Flags & SyncFlags.Interpolate) == 0)
            return null;
        var interpolator = NetInterpolators.Get<TValue>();
        return interpolator == null ? null : new SyncInterpolationState<TOwner, TValue>(interpolator, _set, _read);
    }
}

/// <summary>
/// A method callable over the network. Created by generated code.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class RpcMethodInfo
{
    /// <summary>Describe an RPC.</summary>
    public RpcMethodInfo(int id, Type declaringType, string name, RpcMode mode, NetFlags flags, bool isStatic, Action<object?, NetReader> invoke)
        : this(id, declaringType, name, mode, flags, isStatic, invoke, null, null, 0)
    {
    }

    /// <summary>Describe an RPC that can also be called by <see cref="Rpc.Call"/> and from Godot (Callable, signals).</summary>
    /// <param name="id">Stable method id.</param>
    /// <param name="declaringType">Declaring type; the generic type definition for methods of generic types.</param>
    /// <param name="name">Method name.</param>
    /// <param name="mode">Who the RPC runs on.</param>
    /// <param name="flags">Delivery and permission flags.</param>
    /// <param name="isStatic">Whether the method is static.</param>
    /// <param name="invoke">Receive side: reads the arguments and calls the method body.</param>
    /// <param name="call">Send side: makes a networked call with boxed arguments, or <c>null</c>.</param>
    /// <param name="parameterTypes">Parameter types, or <c>null</c> when they involve generic parameters.</param>
    /// <param name="genericArity">Number of the method's own generic parameters.</param>
    public RpcMethodInfo(int id, Type declaringType, string name, RpcMode mode, NetFlags flags, bool isStatic, Action<object?, NetReader> invoke,
        Action<object?, object?[]>? call, Type[]? parameterTypes, int genericArity)
    {
        Id = id;
        DeclaringType = declaringType;
        Name = name;
        Mode = mode;
        Flags = flags;
        IsStatic = isStatic;
        Invoke = invoke;
        Call = call;
        ParameterTypes = parameterTypes;
        GenericArity = genericArity;
    }

    /// <summary>Stable method id.</summary>
    public int Id { get; }

    /// <summary>Declaring type.</summary>
    public Type DeclaringType { get; }

    /// <summary>Method name.</summary>
    public string Name { get; }

    /// <summary>Who the RPC runs on.</summary>
    public RpcMode Mode { get; }

    /// <summary>Delivery and permission flags.</summary>
    public NetFlags Flags { get; }

    /// <summary>Whether the method is static.</summary>
    public bool IsStatic { get; }

    /// <summary>Reads the arguments and calls the method body.</summary>
    public Action<object?, NetReader> Invoke { get; }

    /// <summary>Makes a networked call of the method with boxed arguments, exactly like a direct call from C#.</summary>
    public Action<object?, object?[]>? Call { get; }

    /// <summary>The parameter types, or <c>null</c> when they involve generic parameters.</summary>
    public Type[]? ParameterTypes { get; }

    /// <summary>Number of the method's own generic parameters.</summary>
    public int GenericArity { get; }

    /// <summary>Whether <paramref name="instance"/> has this method (for generic types, any constructed form of it).</summary>
    internal bool IsDeclaredOn(object instance)
    {
        if (!DeclaringType.IsGenericTypeDefinition)
            return DeclaringType.IsInstanceOfType(instance);
        for (var type = instance.GetType(); type != null; type = type.BaseType)
            if (type.IsGenericType && type.GetGenericTypeDefinition() == DeclaringType)
                return true;
        return false;
    }

    internal bool Matches(System.Reflection.MethodInfo method)
    {
        if (method.Name != Name || method.IsStatic != IsStatic || (method.IsGenericMethod ? method.GetGenericArguments().Length : 0) != GenericArity)
            return false;
        var declaring = method.DeclaringType;
        if (declaring == null)
            return false;
        if (declaring != DeclaringType && !(declaring.IsGenericType && declaring.GetGenericTypeDefinition() == DeclaringType))
            return false;
        var parameters = method.GetParameters();
        if (ParameterTypes == null)
            return true;
        if (parameters.Length != ParameterTypes.Length)
            return false;
        for (int i = 0; i < parameters.Length; i++)
        {
            var type = parameters[i].ParameterType;
            if (type.IsByRef) type = type.GetElementType()!;
            if (type != ParameterTypes[i])
                return false;
        }
        return true;
    }
}

/// <summary>
/// Registry of networked types, filled by module initializers the networking source generator emits.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class NetworkTypeRegistry
{
    private static readonly ConcurrentDictionary<Type, SyncMemberInfo[]> Declared = new();
    private static readonly ConcurrentDictionary<Type, IReadOnlyList<SyncMemberInfo>> Flattened = new();
    private static readonly ConcurrentDictionary<int, RpcMethodInfo> Rpcs = new();
    private static readonly ConcurrentDictionary<string, Func<object>> Factories = new();
    private static readonly ConcurrentDictionary<Type, bool> NetworkTypes = new();
    private static readonly ConcurrentDictionary<Type, Type?> GenericMembers = new();

    /// <summary>Register the synchronized members declared directly on <paramref name="type"/>.</summary>
    public static void RegisterType(Type type, SyncMemberInfo[] members, Func<object>? factory = null)
    {
        Declared[type] = members;
        Flattened.Clear();
        NetworkTypes.Clear();
        if (factory != null && type.FullName != null)
            Factories[type.FullName] = factory;
    }

    /// <summary>Register how to create <paramref name="type"/> for spawning, for a type without synchronized members or RPCs.</summary>
    public static void RegisterFactory(Type type, Func<object> factory)
    {
        if (type.FullName != null)
            Factories[type.FullName] = factory;
    }

    /// <summary>
    /// Register the synchronized members declared directly on the generic type <paramref name="definition"/>.
    /// <paramref name="membersDefinition"/> is a generated generic class with the same type parameters and a static
    /// <c>Members</c> field of type <see cref="SyncMemberInfo"/>[]; it is closed over each constructed type on first use.
    /// Pass <c>null</c> for a generic type that only declares RPCs.
    /// </summary>
    public static void RegisterGenericType(Type definition, Type? membersDefinition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        if (!definition.IsGenericTypeDefinition)
            throw new ArgumentException("Expected a generic type definition", nameof(definition));
        GenericMembers[definition] = membersDefinition;
        Flattened.Clear();
        NetworkTypes.Clear();
    }

    private static SyncMemberInfo[]? DeclaredMembers(Type type)
    {
        if (Declared.TryGetValue(type, out var members))
            return members;
        if (!type.IsConstructedGenericType || !GenericMembers.TryGetValue(type.GetGenericTypeDefinition(), out var holder))
            return null;
        if (holder == null)
            return Array.Empty<SyncMemberInfo>();
        var field = holder.MakeGenericType(type.GetGenericArguments())
            .GetField("Members", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
        return field?.GetValue(null) as SyncMemberInfo[] ?? Array.Empty<SyncMemberInfo>();
    }

    private static bool IsDeclared(Type type) =>
        Declared.ContainsKey(type) || (type.IsGenericType && GenericMembers.ContainsKey(type.IsGenericTypeDefinition ? type : type.GetGenericTypeDefinition()));

    /// <summary>Register an RPC.</summary>
    public static void RegisterRpc(RpcMethodInfo method)
    {
        Rpcs[method.Id] = method;
        if (method.DeclaringType.IsGenericTypeDefinition)
            GenericMembers.TryAdd(method.DeclaringType, null);
        else
            Declared.TryAdd(method.DeclaringType, Array.Empty<SyncMemberInfo>());
        NetworkTypes.Clear();
    }

    /// <summary>Every synchronized member of <paramref name="type"/>, including inherited ones, base first.</summary>
    public static IReadOnlyList<SyncMemberInfo> GetSyncMembers(Type type) => EnsureAssemblies().GetOrAdd(type, static t =>
    {
        var chain = new List<Type>();
        for (var current = t; current != null; current = current.BaseType)
            chain.Add(current);
        chain.Reverse();
        var result = new List<SyncMemberInfo>();
        foreach (var current in chain)
            if (DeclaredMembers(current) is { } members)
                result.AddRange(members);
        return result;
    });

    /// <summary>Whether <paramref name="type"/> (or a base type) declares synchronized members or RPCs.</summary>
    public static bool IsNetworkType(Type type) => EnsureAssemblies(NetworkTypes).GetOrAdd(type, static t =>
    {
        for (var current = t; current != null; current = current.BaseType)
            if (IsDeclared(current))
                return true;
        return false;
    });

    /// <summary>Find an RPC by id.</summary>
    public static RpcMethodInfo? FindRpc(int id) => EnsureAssemblies(Rpcs).TryGetValue(id, out var method) ? method : null;

    /// <summary>Find the RPC registered for <paramref name="method"/> (any closed form of it), or <c>null</c>.</summary>
    public static RpcMethodInfo? FindRpc(System.Reflection.MethodInfo method)
    {
        ArgumentNullException.ThrowIfNull(method);
        foreach (var rpc in EnsureAssemblies(Rpcs).Values)
            if (rpc.Matches(method))
                return rpc;
        return null;
    }

    /// <summary>Create an instance of a registered type by full name, for spawning objects created from code.</summary>
    public static object? CreateInstance(string fullName) => EnsureAssemblies(Factories).TryGetValue(fullName, out var factory) ? factory() : null;

    /// <summary>Whether a parameterless factory is registered for <paramref name="fullName"/>.</summary>
    public static bool HasFactory(string fullName) => EnsureAssemblies(Factories).ContainsKey(fullName);

    private static readonly object ScanGate = new();
    private static readonly HashSet<System.Reflection.Assembly> Scanned = new();
    private static volatile bool _scanning;

    private static ConcurrentDictionary<Type, IReadOnlyList<SyncMemberInfo>> EnsureAssemblies() => EnsureAssemblies(Flattened);

    /// <summary>
    /// Run the generated registration of every loaded assembly that has one (once per assembly), and of assemblies
    /// loaded later. Registration is discovered through <see cref="NetworkRegistrationAttribute"/> instead of module
    /// initializers so game assemblies stay loadable by hot reload.
    /// </summary>
    private static T EnsureAssemblies<T>(T passthrough)
    {
        if (!_scanning)
        {
            lock (ScanGate)
            {
                if (!_scanning)
                {
                    _scanning = true;
                    AppDomain.CurrentDomain.AssemblyLoad += (_, args) => RegisterAssembly(args.LoadedAssembly);
                    foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
                        RegisterAssembly(assembly);
                }
            }
        }
        return passthrough;
    }

    /// <summary>Run the generated registration of <paramref name="assembly"/>, if it has one and has not run yet.</summary>
    public static void RegisterAssembly(System.Reflection.Assembly assembly)
    {
        if (assembly.IsDynamic || !assembly.IsDefined(typeof(NetworkRegistrationAttribute), false))
            return;
        lock (ScanGate)
        {
            if (!Scanned.Add(assembly))
                return;
        }
        foreach (var attribute in assembly.GetCustomAttributes(typeof(NetworkRegistrationAttribute), false).Cast<NetworkRegistrationAttribute>())
            if (Activator.CreateInstance(attribute.RegistrationType) is INetworkRegistration registration)
                registration.Register();
        var context = System.Runtime.Loader.AssemblyLoadContext.GetLoadContext(assembly);
        if (context is { IsCollectible: true })
            context.Unloading += _ => UnregisterAssembly(assembly);
    }

    /// <summary>
    /// Forget every type and RPC declared in <paramref name="assembly"/>. Generated registration code calls this when a
    /// collectible assembly (for example a reloaded game assembly) unloads, so the registry does not keep it alive.
    /// </summary>
    public static void UnregisterAssembly(System.Reflection.Assembly assembly)
    {
        foreach (var type in Declared.Keys.Where(t => t.Assembly == assembly || (t.IsConstructedGenericType && t.GetGenericArguments().Any(a => a.Assembly == assembly))).ToList())
            Declared.TryRemove(type, out _);
        foreach (var type in GenericMembers.Keys.Where(t => t.Assembly == assembly).ToList())
            GenericMembers.TryRemove(type, out _);
        foreach (var rpc in Rpcs.Where(p => p.Value.DeclaringType.Assembly == assembly).ToList())
            Rpcs.TryRemove(rpc.Key, out _);
        foreach (var factory in Factories.Where(p => p.Value.Method.DeclaringType?.Assembly == assembly || p.Value.Target?.GetType().Assembly == assembly).ToList())
            Factories.TryRemove(factory.Key, out _);
        Flattened.Clear();
        NetworkTypes.Clear();
        lock (ScanGate)
            Scanned.Remove(assembly);
        NetSerializers.UnregisterAssembly(assembly);
        NetworkMessages.UnregisterAssembly(assembly);
        NetTypes.UnregisterAssembly(assembly);
        GenericRpc.UnregisterAssembly(assembly);
    }

    /// <summary>Stable 32-bit FNV-1a hash used for member and method ids. Must match the source generator.</summary>
    public static int StableHash(string text)
    {
        uint hash = 2166136261;
        foreach (char c in text)
        {
            hash ^= c;
            hash *= 16777619;
        }
        return unchecked((int)hash);
    }
}

/// <summary>
/// Points the networking runtime at an assembly's generated registration. Emitted by the networking source generator.
/// </summary>
[AttributeUsage(AttributeTargets.Assembly, AllowMultiple = true)]
[System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
public sealed class NetworkRegistrationAttribute : Attribute
{
    /// <summary>Name the generated registration type, which implements <see cref="INetworkRegistration"/>.</summary>
    public NetworkRegistrationAttribute(Type registrationType) => RegistrationType = registrationType;

    /// <summary>The generated registration type.</summary>
    public Type RegistrationType { get; }
}

/// <summary>Generated per assembly: registers its synchronized members and RPCs.</summary>
[System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
public interface INetworkRegistration
{
    /// <summary>Register every networked type of the assembly with <see cref="NetworkTypeRegistry"/>.</summary>
    public void Register();
}
