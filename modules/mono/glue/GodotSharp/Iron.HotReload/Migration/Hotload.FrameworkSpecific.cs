// Portions Copyright (c) 2025 Facepunch Studios Ltd. MIT License.
// Derived from Facepunch/sbox-public engine/Sandbox.Hotload/FrameworkSpecific.cs @ d8a8c6ce.
// Adapted for Iron Engine: scope-method ordinals are read from the method's IL with System.Reflection instead of
// Mono.Cecil. The matching rules (state machines, display classes, anonymous and read-only list types are mapped
// by the ordinals Roslyn embeds in generated names) are unchanged.

using System.Collections.Immutable;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;

namespace Iron.HotReload;

public sealed partial class Hotload
{
    private Dictionary<MethodBase, int> ScopeMethodOrdinals { get; } = new();

    private static IEnumerable<MethodBase> GetMethods(Type type, string? methodName)
    {
        var flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
        switch (methodName)
        {
            case null:
                return type.GetConstructors(flags | BindingFlags.Instance | BindingFlags.Static)
                    .Cast<MethodBase>()
                    .Union(type.GetMethods(flags | BindingFlags.Instance | BindingFlags.Static));
            case ".ctor":
                return type.GetConstructors(flags | BindingFlags.Instance);
            case ".cctor":
                return type.GetConstructors(flags | BindingFlags.Static);
            default:
                return type.GetMethods(flags | BindingFlags.Static | BindingFlags.Instance).Where(x => x.Name == methodName);
        }
    }

    internal MethodBase? FindScopeMethod(Type declaringType, string? scopeMethodName, int scopeMethodOrdinal)
    {
        Assert.True(scopeMethodOrdinal >= 0);
        foreach (var method in GetMethods(declaringType, scopeMethodName))
            if (GetScopeMethodOrdinal(method) == scopeMethodOrdinal)
                return method;
        Log(HotloadEntryType.Warning, $"Unable to find scope method (Name: {scopeMethodName}, Ordinal: {scopeMethodOrdinal})", declaringType);
        return null;
    }

    private static readonly Dictionary<ushort, OpCode> OpCodeTable = typeof(System.Reflection.Emit.OpCodes)
        .GetFields(BindingFlags.Public | BindingFlags.Static)
        .Where(f => f.FieldType == typeof(OpCode))
        .Select(f => (OpCode)f.GetValue(null)!)
        .ToDictionary(c => unchecked((ushort)c.Value));

    /// <summary>The metadata tokens a method body refers to as methods (call, callvirt, newobj, ldftn, ldvirtftn).</summary>
    internal static IEnumerable<int> MethodTokens(MethodBase method)
    {
        byte[]? il;
        try { il = method.GetMethodBody()?.GetILAsByteArray(); }
        catch (Exception) { yield break; }
        if (il == null) yield break;
        for (var offset = 0; offset < il.Length;)
        {
            ushort code = il[offset++];
            if (code == 0xfe && offset < il.Length) code = (ushort)(0xfe00 | il[offset++]);
            if (!OpCodeTable.TryGetValue(code, out var opcode)) yield break;
            if (opcode.OperandType == OperandType.InlineMethod)
                yield return BitConverter.ToInt32(il, offset);
            offset += opcode.OperandType switch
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

    /// <summary>
    /// The instructions of a method body with their field and method operands resolved, or null if the body can't be read.
    /// Unresolvable operands are left null, so callers that must be conservative should treat the whole body as unknown.
    /// </summary>
    internal static List<(OpCode Op, FieldInfo? Field, MethodBase? Call)>? ReadMemberOperands(MethodBase method)
    {
        byte[]? il;
        try { il = method.GetMethodBody()?.GetILAsByteArray(); }
        catch (Exception) { return null; }
        if (il == null) return null;
        var typeArgs = method.DeclaringType!.IsGenericType ? method.DeclaringType.GetGenericArguments() : null;
        var methodArgs = method.IsGenericMethodDefinition ? method.GetGenericArguments() : null;
        var result = new List<(OpCode, FieldInfo?, MethodBase?)>();
        for (var offset = 0; offset < il.Length;)
        {
            ushort code = il[offset++];
            if (code == 0xfe && offset < il.Length) code = (ushort)(0xfe00 | il[offset++]);
            if (!OpCodeTable.TryGetValue(code, out var opcode)) return null;
            FieldInfo? field = null;
            MethodBase? call = null;
            try
            {
                if (opcode.OperandType == OperandType.InlineField) field = method.Module.ResolveField(BitConverter.ToInt32(il, offset), typeArgs, methodArgs);
                else if (opcode.OperandType == OperandType.InlineMethod) call = method.Module.ResolveMethod(BitConverter.ToInt32(il, offset), typeArgs, methodArgs);
                else if (opcode.OperandType == OperandType.InlineTok)
                {
                    var member = method.Module.ResolveMember(BitConverter.ToInt32(il, offset), typeArgs, methodArgs);
                    field = member as FieldInfo;
                    call = member as MethodBase;
                }
            }
            catch (Exception) { return null; }
            result.Add((opcode, field, call));
            offset += opcode.OperandType switch
            {
                OperandType.InlineNone => 0,
                OperandType.ShortInlineBrTarget or OperandType.ShortInlineI or OperandType.ShortInlineVar => 1,
                OperandType.InlineVar => 2,
                OperandType.InlineI8 or OperandType.InlineR => 8,
                OperandType.InlineSwitch => 4 + 4 * BitConverter.ToInt32(il, offset),
                _ => 4,
            };
        }
        return result;
    }

    internal int GetScopeMethodOrdinal(MethodBase scopeMethod)
    {
        if (ScopeMethodOrdinals.TryGetValue(scopeMethod, out var ordinal)) return ordinal;
        ordinal = -1;
        Assert.NotNull(scopeMethod.DeclaringType);

        if (scopeMethod.GetCustomAttribute<StateMachineAttribute>() is { } stateMachine &&
            GeneratedName.TryParse(stateMachine.StateMachineType.Name, out var stateMachineName))
        {
            Assert.AreEqual(GeneratedNameKind.StateMachineType, stateMachineName.Kind);
            Assert.True(stateMachineName.Ordinal1 >= 0);
            return stateMachineName.Ordinal1;
        }

        foreach (var token in MethodTokens(scopeMethod))
        {
            MethodBase? target;
            try
            {
                var typeArgs = scopeMethod.DeclaringType!.IsGenericType ? scopeMethod.DeclaringType.GetGenericArguments() : null;
                var methodArgs = scopeMethod.IsGenericMethodDefinition ? scopeMethod.GetGenericArguments() : null;
                target = scopeMethod.Module.ResolveMethod(token, typeArgs, methodArgs);
            }
            catch (Exception) { continue; }
            if (target is not MethodInfo lambda || !DelegateUpgrader.GetLambdaMethodInfo(lambda, out _, out _, out var nameInfo)) continue;
            // A method refers to its own lambdas only; lambdas of other scopes can appear in generic instantiations.
            if (nameInfo.ScopeMethodOrdinal < 0) continue;
            ordinal = nameInfo.ScopeMethodOrdinal;
            break;
        }
        return ScopeMethodOrdinals[scopeMethod] = ordinal;
    }

    private Type? GetNewNestedGeneratedType(Type oldType, GeneratedName oldName)
    {
        var oldDeclaringType = oldType.DeclaringType!;
        var newDeclaringType = GetNewType(oldDeclaringType);
        if (newDeclaringType == null) return null;

        if (oldName.Ordinal1 == -1 && oldName.Ordinal2 == -1)
            return newDeclaringType.GetNestedType(oldType.Name, BindingFlags.Public | BindingFlags.NonPublic);

        var oldScopeMethod = FindScopeMethod(oldDeclaringType, null, oldName.Ordinal1);
        if (oldScopeMethod == null) return null;
        var newScopeMethod = GetNewInstance(oldScopeMethod) as MethodBase;
        if (newScopeMethod == null) return null;
        var newScopeOrdinal = GetScopeMethodOrdinal(newScopeMethod);

        return newDeclaringType
            .GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic)
            .FirstOrDefault(x => GeneratedName.TryParse(x.Name, out var newName)
                && newName.Kind == oldName.Kind
                && newName.Suffix == oldName.Suffix
                && newName.Ordinal1 == newScopeOrdinal
                && newName.Ordinal2 == oldName.Ordinal2);
    }

    private Type? GetNewReadOnlyListType(Type oldType)
    {
        if (!Swaps.TryGetValue(oldType.Assembly, out var newAsm)) return oldType;
        if (newAsm is null) return null;
        return oldType.FullName is not { } fullName ? null : newAsm.GetType(fullName);
    }

    private readonly record struct AnonymousTypeInfo(Type Type, ImmutableArray<string> PropertyNames)
    {
        public bool HasMatchingPropertyNames(AnonymousTypeInfo other)
        {
            if (PropertyNames.Length != other.PropertyNames.Length) return false;
            for (var i = 0; i < PropertyNames.Length; ++i)
                if (!PropertyNames[i].Equals(other.PropertyNames[i], StringComparison.Ordinal)) return false;
            return true;
        }
    }

    private static readonly Regex AnonymousTypeParamName = new("^<(?<name>[^>]+)>j__TPar$", RegexOptions.Compiled);

    private AnonymousTypeInfo? GetAnonymousTypeInfo(Type type)
    {
        if (!type.IsGenericTypeDefinition) return null;
        if (!type.Name.StartsWith("<>f__AnonymousType", StringComparison.Ordinal)) return null;
        if (type.GetGenericArguments() is not { Length: > 0 } genericArgs) return null;
        var names = new string[genericArgs.Length];
        for (var i = 0; i < genericArgs.Length; ++i)
        {
            if (AnonymousTypeParamName.Match(genericArgs[i].Name) is not { Success: true } match) return null;
            names[i] = match.Groups["name"].Value;
        }
        return new AnonymousTypeInfo(type, [.. names]);
    }

    private Dictionary<Assembly, ImmutableArray<AnonymousTypeInfo>> AnonymousTypes { get; } = new();

    private ImmutableArray<AnonymousTypeInfo> GetAnonymousTypes(Assembly asm)
    {
        if (AnonymousTypes.TryGetValue(asm, out var types)) return types;
        return AnonymousTypes[asm] = [.. asm.GetTypes().Select(GetAnonymousTypeInfo).Where(x => x is not null).Select(x => x!.Value)];
    }

    private Type? GetNewAnonymousType(Type oldType)
    {
        if (!Swaps.TryGetValue(oldType.Assembly, out var newAsm)) return oldType;
        if (newAsm is null) return null;
        if (GetAnonymousTypeInfo(oldType) is not { } oldInfo) return null;
        foreach (var candidate in GetAnonymousTypes(newAsm))
            if (candidate.HasMatchingPropertyNames(oldInfo))
                return candidate.Type;
        Log(HotloadEntryType.Warning, $"Couldn't find exact replacement for anonymous type {{ {string.Join(", ", oldInfo.PropertyNames)} }}.", oldType);
        return null;
    }
}
