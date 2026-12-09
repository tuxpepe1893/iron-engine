// Portions Copyright (c) 2025 Facepunch Studios Ltd. MIT License.
// Behavior derived from Facepunch/sbox-public engine/Sandbox.Hotload/CecilHelpers.cs (TryGetDefaultValue) @ d8a8c6ce,
// reimplemented without Mono.Cecil: the constructor IL is read with System.Reflection and only the shapes that are
// side-effect free for the host to replay are accepted (constants and parameterless constructors).

using System.Reflection;
using System.Reflection.Emit;

namespace Iron.HotReload;

public sealed partial class Hotload
{
    private readonly Dictionary<Type, Dictionary<FieldInfo, Func<object?>>> _initializers = new();

    /// <summary>
    /// Finds the value a field added by the new assembly must start with: the value recorded by the
    /// ReloadFieldDefault metadata, or the field initializer found in the type's parameterless constructor.
    /// </summary>
    internal bool TryGetDefaultValue(FieldInfo field, out object? value)
    {
        var declaring = field.DeclaringType!;
        var definition = declaring.IsConstructedGenericType ? declaring.GetGenericTypeDefinition() : declaring;
        var recorded = declaring.Assembly.GetCustomAttributes<ReloadFieldDefaultAttribute>()
            .Where(a => a.DeclaringType == definition.FullName && a.Field == field.Name).ToArray();
        if (recorded.Length == 1)
        {
            value = recorded[0].Value;
            if (value != null && !field.FieldType.IsInstanceOfType(value))
            {
                value = null;
                if (Options.Strict) throw Reject($"generated initializer for {field.Name} is incompatible with the field type");
                Log(HotloadEntryType.Warning, $"Generated initializer is incompatible with the field type", field);
                return false;
            }
            return true;
        }

        if (!Options.Strict)
        {
            if (GetInitializer(declaring, field) is { } initializer)
            {
                value = initializer();
                return true;
            }
            Log(HotloadEntryType.Information, $"New field has no recognized initializer and starts with its default value", field);
            value = null;
            return false;
        }

        throw Reject($"new field {field.Name} requires a supported generated initializer or adapter");
    }

    private Func<object?>? GetInitializer(Type type, FieldInfo field)
    {
        if (!_initializers.TryGetValue(type, out var map))
            _initializers.Add(type, map = ReadConstructorInitializers(type));
        return map.GetValueOrDefault(field);
    }

    private static Dictionary<FieldInfo, Func<object?>> ReadConstructorInitializers(Type type)
    {
        var result = new Dictionary<FieldInfo, Func<object?>>();
        if (type.IsValueType) return result;
        var ctor = type.GetConstructor(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, Type.EmptyTypes, null);
        byte[]? il;
        try { il = ctor?.GetMethodBody()?.GetILAsByteArray(); }
        catch (Exception) { return result; }
        if (ctor == null || il == null) return result;

        // Field initializers are emitted first as:  ldarg.0, <constant | newobj .ctor()>, stfld.
        // The first call (the base constructor) ends the initializer prologue.
        var module = ctor.Module;
        var typeArgs = type.IsGenericType ? type.GetGenericArguments() : null;
        var items = new List<(OpCode Op, int Offset, long Operand)>();
        for (var offset = 0; offset < il.Length;)
        {
            var start = offset;
            ushort code = il[offset++];
            if (code == 0xfe && offset < il.Length) code = (ushort)(0xfe00 | il[offset++]);
            if (!OpCodeTable.TryGetValue(code, out var op)) return result;
            long operand = 0;
            int size;
            switch (op.OperandType)
            {
                case OperandType.InlineNone: size = 0; break;
                case OperandType.ShortInlineBrTarget: case OperandType.ShortInlineI: case OperandType.ShortInlineVar: size = 1; operand = (sbyte)il[offset]; break;
                case OperandType.InlineVar: size = 2; break;
                case OperandType.InlineI8: size = 8; operand = BitConverter.ToInt64(il, offset); break;
                case OperandType.InlineR: size = 8; operand = BitConverter.DoubleToInt64Bits(BitConverter.ToDouble(il, offset)); break;
                case OperandType.ShortInlineR: size = 4; operand = BitConverter.SingleToInt32Bits(BitConverter.ToSingle(il, offset)); break;
                case OperandType.InlineSwitch: size = 4 + 4 * BitConverter.ToInt32(il, offset); break;
                default: size = 4; operand = BitConverter.ToInt32(il, offset); break;
            }
            items.Add((op, start, operand));
            offset += size;
        }

        for (var i = 0; i + 2 < items.Count; i++)
        {
            if (items[i].Op == System.Reflection.Emit.OpCodes.Call || items[i].Op == System.Reflection.Emit.OpCodes.Callvirt) break;
            if (items[i].Op != System.Reflection.Emit.OpCodes.Ldarg_0) continue;
            var value = items[i + 1];
            var store = items[i + 2];
            if (store.Op != System.Reflection.Emit.OpCodes.Stfld) continue;
            FieldInfo target;
            try { target = module.ResolveField((int)store.Operand, typeArgs, null)!; }
            catch (Exception) { continue; }
            if (target.DeclaringType != type) continue;
            Func<object?>? produce = null;
            var op = value.Op;
            if (op == System.Reflection.Emit.OpCodes.Ldnull) produce = () => null;
            else if (op == System.Reflection.Emit.OpCodes.Ldc_I4_M1) produce = () => Convert(-1, target.FieldType);
            else if (op.Value >= System.Reflection.Emit.OpCodes.Ldc_I4_0.Value && op.Value <= System.Reflection.Emit.OpCodes.Ldc_I4_8.Value)
            {
                int constant = op.Value - System.Reflection.Emit.OpCodes.Ldc_I4_0.Value;
                produce = () => Convert(constant, target.FieldType);
            }
            else if (op == System.Reflection.Emit.OpCodes.Ldc_I4_S || op == System.Reflection.Emit.OpCodes.Ldc_I4)
            {
                var constant = (int)value.Operand;
                produce = () => Convert(constant, target.FieldType);
            }
            else if (op == System.Reflection.Emit.OpCodes.Ldc_I8) { var constant = value.Operand; produce = () => Convert(constant, target.FieldType); }
            else if (op == System.Reflection.Emit.OpCodes.Ldc_R4) { var constant = BitConverter.Int32BitsToSingle((int)value.Operand); produce = () => Convert(constant, target.FieldType); }
            else if (op == System.Reflection.Emit.OpCodes.Ldc_R8) { var constant = BitConverter.Int64BitsToDouble(value.Operand); produce = () => Convert(constant, target.FieldType); }
            else if (op == System.Reflection.Emit.OpCodes.Ldstr)
            {
                string constant;
                try { constant = module.ResolveString((int)value.Operand); } catch (Exception) { continue; }
                produce = () => constant;
            }
            else if (op == System.Reflection.Emit.OpCodes.Newobj)
            {
                ConstructorInfo? created;
                try { created = module.ResolveMethod((int)value.Operand, typeArgs, null) as ConstructorInfo; }
                catch (Exception) { continue; }
                if (created == null || created.GetParameters().Length != 0 || created.DeclaringType == null || created.DeclaringType.IsAbstract) continue;
                produce = () => created.Invoke(null);
            }
            if (produce != null) result[target] = produce;
        }
        return result;
    }

    private static object? Convert(object value, Type fieldType)
    {
        var type = Nullable.GetUnderlyingType(fieldType) ?? fieldType;
        if (type.IsEnum) return Enum.ToObject(type, value);
        if (type == typeof(bool)) return System.Convert.ToInt64(value) != 0;
        return System.Convert.ChangeType(value, type, System.Globalization.CultureInfo.InvariantCulture);
    }
}
