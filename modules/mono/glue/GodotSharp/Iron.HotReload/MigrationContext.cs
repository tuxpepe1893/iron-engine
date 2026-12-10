using System.Reflection;
using System.Runtime.CompilerServices;

namespace Iron.HotReload;

/// <summary>
/// Carries the live object graph of the outgoing assemblies into detached candidates for their replacements. The
/// outgoing graph is never modified; the engine is the object-graph migration ported from s&amp;box's hotload
/// (see Migration/), driven by this host-facing facade.
/// </summary>
public sealed class MigrationContext
{
    private const BindingFlags Declared = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
    private readonly Hotload _hotload;
    private readonly CachedUpgrader _cache;

    public MigrationContext(IReadOnlyDictionary<Assembly, Assembly> assemblies, params IReloadAdapter[] adapters)
        : this(assemblies, null, adapters) { }

    public MigrationContext(IReadOnlyDictionary<Assembly, Assembly> assemblies, MigrationOptions? options, IReadOnlyList<IReloadAdapter> adapters)
    {
        _hotload = new Hotload(assemblies, options, adapters) { Owner = this };
        _cache = _hotload.GetUpgrader<CachedUpgrader>();
    }

    public MigrationOptions Options => _hotload.Options;

    /// <summary>Warnings, timings and flagged types of this migration.</summary>
    public HotloadResult Result => _hotload.Result;

    /// <summary>Candidates created so far, by the object they replace.</summary>
    public IReadOnlyDictionary<object, object> Replacements => _cache.Replacements;

    public void Register(object source, object candidate) => _cache.AddCachedInstance(source, candidate);

    /// <summary>
    /// Records that a live object stays as it is, so an <see cref="IHotloadManaged"/> one gets Persisted once the
    /// reload committed. Does nothing for an object that was already visited.
    /// </summary>
    public void Persist(object instance)
    {
        if (instance is not IHotloadManaged || _cache.Replacements.ContainsKey(instance)) return;
        Register(instance, instance);
        _hotload.GetUpgrader<DefaultUpgrader>().NotifyPersisted(instance);
    }

    /// <summary>Adds an upgrader (see <see cref="Hotload.InstanceUpgrader"/>) in front of the built-in ones it is ordered before.</summary>
    public void AddUpgrader(Hotload.IInstanceUpgrader upgrader) => _hotload.AddUpgrader(upgrader);

    /// <summary>The replacement of a type of an outgoing assembly; null if the type was removed.</summary>
    public Type? TryMapType(Type source) => _hotload.GetNewType(source);

    public Type MapType(Type source)
    {
        if (source.IsByRef || source.IsPointer)
            throw new ReloadRejectedException(source.ToString(), "by-reference and pointer types require a host adapter");
        return _hotload.GetNewType(source) ?? throw new ReloadRejectedException(source.FullName ?? source.ToString(), "live type was removed or its replacement is ambiguous");
    }

    /// <summary>
    /// Returns the replacement for a live object. Referenced objects are populated by the time the outermost call
    /// returns. Adapters call this for children while their parent is still being processed.
    /// </summary>
    public object? Migrate(object? source, string path = "root") => _hotload.MigrateRoot(source, path);

    /// <summary>
    /// Copies the fields of <paramref name="source"/> into a candidate allocated by an adapter, and takes part in
    /// <see cref="IHotloadManaged"/> for the pair like any other replaced instance.
    /// </summary>
    public void MigrateFields(object source, object candidate, string path, Type? stopBefore = null)
    {
        var upgrader = _hotload.GetUpgrader<DefaultUpgrader>();
        var outer = _hotload.CurrentPath;
        _hotload.CurrentPath = _hotload.NamedRoot(path);
        try
        {
            upgrader.ProcessObjectFields(source, candidate, stopBefore);
            upgrader.ProcessManaged(source, candidate);
        }
        finally { _hotload.CurrentPath = outer; }
    }

    /// <summary>Migrates the static state of the given (closed) types of the outgoing assemblies.</summary>
    public IEnumerable<(FieldInfo Field, object? Value)> PrepareStatics(IEnumerable<Type> closedTypes)
    {
        foreach (var type in closedTypes.Distinct())
        {
            if (type.ContainsGenericParameters)
                throw new ReloadRejectedException(type.ToString(), "static roots must identify closed generic types");
            var target = _hotload.GetNewType(type);
            if (target == null)
            {
                if (Options.Strict) throw new ReloadRejectedException(type.ToString(), "live type was removed or its replacement is ambiguous");
                continue;
            }
            if (Options.Strict && (!HasSafeInitializer(type) || !HasSafeInitializer(target)))
                throw new ReloadRejectedException(type.ToString(), "static initialization requires generated reload metadata");
            foreach (var field in type.GetFields(Declared | BindingFlags.Static).Where(f => !f.IsLiteral))
            {
                if (_hotload.MigrateStatic(field, type.ToString()) is { } migrated)
                    yield return migrated;
            }
        }
    }

    /// <summary>Writes to persistent objects that the transaction must apply atomically with the roots.</summary>
    public void StageWrite(IReloadRoot root, object? value) => _hotload.StageWrite(root, value);

    /// <summary>Writes into persistent objects queued by <see cref="StageWrite"/> and by the runtime continuation upgraders.</summary>
    public IReadOnlyList<(IReloadRoot Root, object? Value)> DeferredWrites => _hotload.DeferredWrites;

    /// <summary>Called once the reload committed: runs IHotloadManaged callbacks and finalizes the report.</summary>
    public HotloadResult Complete() => _hotload.Complete();

    /// <summary>Called when the reload did not commit.</summary>
    public void Abandon() => _hotload.Abandon();

    public static bool HasSafeInitializer(Type type)
    {
        if (type.TypeInitializer == null) return true;
        // The compiler's stateless lambda holder initializes only its own singleton.
        // Validate that exact IL shape; do not permit arbitrary generated initializers.
        if (type.Name == "<>c" && type.IsDefined(typeof(CompilerGeneratedAttribute), false))
        {
            var il = type.TypeInitializer.GetMethodBody()?.GetILAsByteArray();
            if (il is { Length: 11 } && il[0] == 0x73 && il[5] == 0x80 && il[10] == 0x2a &&
                type.Module.ResolveMethod(BitConverter.ToInt32(il, 1)) is ConstructorInfo constructor && constructor.DeclaringType == type && constructor.GetParameters().Length == 0 &&
                type.Module.ResolveField(BitConverter.ToInt32(il, 6)) is FieldInfo singleton && singleton.DeclaringType == type && singleton.FieldType == type)
                return true;
        }
        var definition = type.IsConstructedGenericType ? type.GetGenericTypeDefinition() : type;
        return type.Assembly.GetCustomAttributes<ReloadSafeTypeInitializerAttribute>().Any(a => a.TypeName == definition.FullName);
    }
}
