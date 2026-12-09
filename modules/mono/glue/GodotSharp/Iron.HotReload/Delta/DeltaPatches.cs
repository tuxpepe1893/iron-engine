using System.Reflection;
using System.Runtime.CompilerServices;

namespace Iron.HotReload;

/// <summary>
/// Remembers which method bodies Edit and Continue deltas replaced in a loaded assembly. The assembly's generated
/// <see cref="ReloadLambdaOwnerAttribute"/> and <see cref="ReloadStateMachineLayoutAttribute"/> fingerprints hash the
/// body they were generated from; a delta changes the body but cannot change those attributes, so for a patched method they
/// no longer prove anything about the code that is running and strict reloads must not trust them.
/// </summary>
public static class DeltaPatches
{
    private sealed class State
    {
        public readonly HashSet<(string Type, string Method)> Methods = new();
        public bool Unknown;
        public int Epoch;
    }

    private static readonly ConditionalWeakTable<Assembly, State> Table = new();

    /// <summary>Records the methods a delta that was just applied to <paramref name="assembly"/> replaced.</summary>
    public static void Record(Assembly assembly, IEnumerable<int> methodTokens)
    {
        var state = Table.GetOrCreateValue(assembly);
        lock (state)
        {
            state.Epoch++;
            foreach (var token in methodTokens)
            {
                MethodBase? method;
                try { method = assembly.ManifestModule.ResolveMethod(token); }
                catch (Exception e) when (e is ArgumentException or BadImageFormatException) { method = null; }
                if (method?.DeclaringType == null) { state.Unknown = true; continue; }
                state.Methods.Add(Owner(method));
            }
        }
    }

    /// <summary>True when at least one delta was applied to an assembly that is still loaded in this process (a swapped-out generation counts until it unloads).</summary>
    public static bool AnyApplied
    {
        get
        {
            foreach (var pair in Table)
                lock (pair.Value) if (pair.Value.Epoch > 0) return true;
            return false;
        }
    }

    /// <summary>
    /// How many deltas were applied to <paramref name="assembly"/>. What was worked out from the original image of a generation
    /// (validation, generic static references, static roots) is out of date once this changes.
    /// </summary>
    public static int Epoch(Assembly assembly)
    {
        if (!Table.TryGetValue(assembly, out var state)) return 0;
        lock (state) return state.Epoch;
    }

    /// <summary>
    /// True when a delta replaced the body of <paramref name="method"/> (as named by the generated metadata: the method that declares
    /// the lambda or the async state machine) in <paramref name="type"/>, or when a replaced method could not be identified.
    /// </summary>
    public static bool IsPatched(Type type, string method)
    {
        if (!Table.TryGetValue(type.Assembly, out var state)) return false;
        lock (state) return state.Unknown || state.Methods.Contains((type.FullName ?? type.Name, method));
    }

    // Maps a replaced method to the key the generated metadata uses: the outermost type that is not compiler generated and the name of
    // the source method. A lambda body is <Owner>b__0_0 (in a display class or the owner), a state machine's MoveNext is in <Owner>d__0.
    private static (string Type, string Method) Owner(MethodBase method)
    {
        var type = method.DeclaringType!;
        var name = method.Name;
        if (method.Name == "MoveNext" && type.Name.StartsWith('<')) name = type.Name;
        var end = name.IndexOf('>');
        if (name.StartsWith('<') && end > 1) name = name.Substring(1, end - 1);
        while (type.DeclaringType != null && (type.Name.StartsWith('<') || type.IsDefined(typeof(CompilerGeneratedAttribute), false))) type = type.DeclaringType;
        return (type.FullName ?? type.Name, name);
    }
}
