using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Reflection;
using System.Reflection.Emit;
using System.Reflection.Metadata.Ecma335;

namespace GodotTools.Export
{
    internal sealed class NativeDependencyManifest
    {
        public SortedSet<string> Classes { get; } = new(StringComparer.Ordinal);
        public SortedSet<string> Resources { get; } = new(StringComparer.Ordinal);
        public SortedSet<string> Unresolved { get; } = new(StringComparer.Ordinal);
        public bool IsComplete => Unresolved.Count == 0;

        public static NativeDependencyManifest Read(string assemblyPath)
            => Read(assemblyPath, new HashSet<string>(StringComparer.Ordinal));

        private static NativeDependencyManifest Read(string assemblyPath, HashSet<string> visited)
        {
            var result = new NativeDependencyManifest();
            if (!visited.Add(Path.GetFullPath(assemblyPath))) return result;
            bool supportedManifest = false;
            try
            {
                using var stream = File.OpenRead(assemblyPath);
                using var pe = new PEReader(stream);
                var reader = pe.GetMetadataReader();
                AddCompiledTypeReferences(reader, assemblyPath, result);
                CheckCompiledDynamicReferences(reader, result, FindLiteralDependencyCalls(pe, reader, result));
                CheckIndirectCalls(pe, reader, result);
                foreach (var handle in reader.AssemblyReferences)
                {
                    var reference = reader.GetAssemblyReference(handle);
                    string name = reader.GetString(reference.Name);
                    if (name.IndexOfAny(new[] { '/', '\\' }) >= 0)
                    {
                        result.Unresolved.Add("Invalid dependency assembly identity");
                        continue;
                    }
                    if (name == "GodotSharp" || name == "GodotSharpEditor" || IsFramework(reader, reference)) continue;
                    string dependencyPath = Path.Combine(Path.GetDirectoryName(assemblyPath)!, name + ".dll");
                    var dependency = Read(dependencyPath, visited);
                    result.Classes.UnionWith(dependency.Classes);
                    result.Resources.UnionWith(dependency.Resources);
                    foreach (string reason in dependency.Unresolved) result.Unresolved.Add(name + ": " + reason);
                }
                foreach (var handle in reader.GetAssemblyDefinition().GetCustomAttributes())
                {
                    var attribute = reader.GetCustomAttribute(handle);
                    if (attribute.Constructor.Kind != HandleKind.MemberReference) continue;
                    var constructor = reader.GetMemberReference((MemberReferenceHandle)attribute.Constructor);
                    if (constructor.Parent.Kind != HandleKind.TypeReference) continue;
                    var type = reader.GetTypeReference((TypeReferenceHandle)constructor.Parent);
                    if (reader.GetString(type.Namespace) != "System.Reflection"
                        || reader.GetString(type.Name) != "AssemblyMetadataAttribute") continue;
                    var blob = reader.GetBlobReader(attribute.Value);
                    if (blob.ReadUInt16() != 1) throw new BadImageFormatException("Invalid metadata attribute prologue");
                    string? key = blob.ReadSerializedString();
                    string? value = blob.ReadSerializedString();
                    if (key == null || value == null) continue;
                    switch (key)
                    {
                        case "Iron.NativeDependencies.Version":
                            if (value == "1") supportedManifest = true;
                            else result.Unresolved.Add("Unsupported native dependency manifest version: " + value);
                            break;
                        case "Iron.NativeDependencies.Class": result.Classes.Add(value); break;
                        case "Iron.NativeDependencies.Resource": result.Resources.Add(value); break;
                        case "Iron.NativeDependencies.Unresolved": result.Unresolved.Add(value); break;
                    }
                }
            }
            catch (Exception error) when (error is IOException || error is BadImageFormatException || error is UnauthorizedAccessException)
            {
                result.Unresolved.Add("Could not read native dependency manifest: " + error.Message);
            }
            if (!supportedManifest) result.Unresolved.Add("Rebuild using an Iron SDK with native dependency analysis");
            return result;
        }

        private static bool IsFramework(MetadataReader reader, AssemblyReference assembly)
        {
            string name = reader.GetString(assembly.Name);
            if (!(name == "netstandard" || name == "mscorlib" || name == "System" || name.StartsWith("System.", StringComparison.Ordinal)
                  || name == "Microsoft.CSharp" || name == "WindowsBase" || name.StartsWith("Microsoft.Win32.", StringComparison.Ordinal)
                  || name.StartsWith("Microsoft.VisualBasic", StringComparison.Ordinal))) return false;
            string token = Convert.ToHexString(reader.GetBlobBytes(assembly.PublicKeyOrToken)).ToLowerInvariant();
            return token == "b03f5f7f11d50a3a" || token == "b77a5c561934e089" || token == "7cec85d7bea7798e"
                || token == "cc7b13ffcd2ddd51" || token == "31bf3856ad364e35";
        }

        private static void AddCompiledTypeReferences(MetadataReader reader, string assemblyPath, NativeDependencyManifest result)
        {
            var importedTypes = new SortedSet<string>(StringComparer.Ordinal);
            foreach (var handle in reader.TypeReferences)
            {
                var type = reader.GetTypeReference(handle);
                if (type.ResolutionScope.Kind != HandleKind.AssemblyReference
                    || reader.GetString(type.Namespace) != "Godot") continue;
                var assembly = reader.GetAssemblyReference((AssemblyReferenceHandle)type.ResolutionScope);
                if (reader.GetString(assembly.Name) == "GodotSharp") importedTypes.Add(reader.GetString(type.Name));
            }
            if (importedTypes.Count == 0) return;
            // Include references introduced by other source generators, which Roslyn generators
            // cannot see in one another's output. Read aliases from the matching API assembly.
            string apiPath = Path.Combine(Path.GetDirectoryName(assemblyPath)!, "GodotSharp.dll");
            using var stream = File.OpenRead(apiPath);
            using var pe = new PEReader(stream);
            var api = pe.GetMetadataReader();
            bool IsNativeWrapper(TypeDefinitionHandle candidate)
            {
                var visited = new HashSet<TypeDefinitionHandle>();
                while (!candidate.IsNil && visited.Add(candidate))
                {
                    var definition = api.GetTypeDefinition(candidate);
                    if (api.GetString(definition.Namespace) == "Godot" && api.GetString(definition.Name) == "GodotObject")
                        return true;
                    if (definition.GetFields().Any(field => api.GetString(api.GetFieldDefinition(field).Name) == "NativeName"))
                        return true;
                    if (definition.BaseType.Kind != HandleKind.TypeDefinition) return false;
                    candidate = (TypeDefinitionHandle)definition.BaseType;
                }
                return false;
            }
            foreach (var handle in api.TypeDefinitions)
            {
                var type = api.GetTypeDefinition(handle);
                if (api.GetString(type.Namespace) != "Godot") continue;
                string name = api.GetString(type.Name);
                if (!importedTypes.Remove(name)) continue;
                if (!IsNativeWrapper(handle)) continue;
                string nativeName = name;
                foreach (var attributeHandle in type.GetCustomAttributes())
                {
                    var attribute = api.GetCustomAttribute(attributeHandle);
                    if (attribute.Constructor.Kind != HandleKind.MethodDefinition) continue;
                    var method = api.GetMethodDefinition((MethodDefinitionHandle)attribute.Constructor);
                    var attributeType = api.GetTypeDefinition(method.GetDeclaringType());
                    if (api.GetString(attributeType.Namespace) != "Godot"
                        || api.GetString(attributeType.Name) != "GodotClassNameAttribute") continue;
                    var blob = api.GetBlobReader(attribute.Value);
                    if (blob.ReadUInt16() != 1) throw new BadImageFormatException("Invalid native class alias");
                    nativeName = blob.ReadSerializedString() ?? name;
                }
                result.Classes.Add(nativeName);
            }
            foreach (string name in importedTypes)
                result.Unresolved.Add("Compiled type missing from the matching GodotSharp API: " + name);
        }

        private static void CheckCompiledDynamicReferences(MetadataReader reader, NativeDependencyManifest result,
            Dictionary<MemberReferenceHandle, bool> literalCalls)
        {
            foreach (var handle in reader.MemberReferences)
            {
                var member = reader.GetMemberReference(handle);
                if (member.Parent.Kind != HandleKind.TypeReference) continue;
                var type = reader.GetTypeReference((TypeReferenceHandle)member.Parent);
                string ns = reader.GetString(type.Namespace);
                string owner = reader.GetString(type.Name);
                string method = reader.GetString(member.Name);
                bool reflection = (ns.StartsWith("System.Reflection", StringComparison.Ordinal)
                                   || (ns == "System" && (owner == "Type" || owner == "Activator")))
                                  && (method == "GetTypes" || method == "GetType" || method == "GetMethod"
                                      || method == "GetMethods" || method == "GetField" || method == "GetFields"
                                      || method == "GetProperty" || method == "GetProperties" || method == "GetConstructor"
                                      || method == "GetConstructors" || method == "CreateInstance" || method == "Load"
                                      || method == "LoadFrom" || method == "LoadFile" || method == "MakeGenericType"
                                      || method == "MakeGenericMethod" || method == "InvokeMember");
                bool nativeDynamic = ns == "Godot" &&
                    ((owner == "ClassDB" && method == "Instantiate")
                     || (owner == "GodotObject" && (method == "Call" || method == "CallDeferred"))
                     || (owner == "ResourceLoader" && method.StartsWith("Load", StringComparison.Ordinal))
                     || (owner == "ResourceResidencyGroup" && method == "LoadAsync")
                     || (owner == "GD" && method == "Load")
                     || (owner == "SceneTree" && method == "ChangeSceneToFile"));
                if (reflection || (nativeDynamic && !literalCalls.GetValueOrDefault(handle)) || ns == "Microsoft.CSharp.RuntimeBinder"
                    // Registering a resolver does not invoke it or load a library.
                    // Imports, library loads and indirect calls in its body are
                    // checked separately, including the SDK's startup resolver.
                    || (ns == "System.Runtime.InteropServices" && owner == "NativeLibrary" && method != "SetDllImportResolver")
                    || (ns == "System.Linq.Expressions" && method == "Compile"))
                    result.Unresolved.Add("Compiled dynamic dependency (including generated code): " + ns + "." + owner + "." + method);
            }
        }

        private static Dictionary<MemberReferenceHandle, bool> FindLiteralDependencyCalls(PEReader pe,
            MetadataReader reader, NativeDependencyManifest result)
        {
            var proven = new Dictionary<MemberReferenceHandle, bool>();
            var opcodes = typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static)
                .Select(field => field.GetValue(null)).OfType<OpCode>()
                .ToDictionary(op => unchecked((ushort)op.Value));
            MemberReferenceHandle Resolve(int token)
            {
                var handle = MetadataTokens.EntityHandle(token);
                if (handle.Kind == HandleKind.MethodSpecification)
                    handle = reader.GetMethodSpecification((MethodSpecificationHandle)handle).Method;
                return handle.Kind == HandleKind.MemberReference ? (MemberReferenceHandle)handle : default;
            }
            bool IsApiMember(MemberReferenceHandle handle, out string owner, out string name)
            {
                owner = name = "";
                if (handle.IsNil) return false;
                var member = reader.GetMemberReference(handle);
                if (member.Parent.Kind != HandleKind.TypeReference) return false;
                var type = reader.GetTypeReference((TypeReferenceHandle)member.Parent);
                if (reader.GetString(type.Namespace) != "Godot" || type.ResolutionScope.Kind != HandleKind.AssemblyReference
                    || reader.GetString(reader.GetAssemblyReference((AssemblyReferenceHandle)type.ResolutionScope).Name) != "GodotSharp")
                    return false;
                owner = reader.GetString(type.Name);
                name = reader.GetString(member.Name);
                return true;
            }
            foreach (var methodHandle in reader.MethodDefinitions)
            {
                var method = reader.GetMethodDefinition(methodHandle);
                if (method.RelativeVirtualAddress == 0) continue;
                var body = pe.GetMethodBody(method.RelativeVirtualAddress);
                var il = body.GetILReader();
                var instructions = new List<(int Offset, OpCode Op, int Operand)>();
                var entries = new HashSet<int>();
                foreach (var region in body.ExceptionRegions)
                {
                    entries.Add(region.TryOffset);
                    entries.Add(region.HandlerOffset);
                    if (region.Kind == ExceptionRegionKind.Filter) entries.Add(region.FilterOffset);
                }
                while (il.RemainingBytes > 0)
                {
                    int offset = il.Offset;
                    ushort code = il.ReadByte();
                    if (code == 0xfe) code = (ushort)(0xfe00 | il.ReadByte());
                    if (!opcodes.TryGetValue(code, out var op)) throw new BadImageFormatException("Unknown IL opcode");
                    int operand = 0;
                    switch (op.OperandType)
                    {
                        case OperandType.InlineNone: break;
                        case OperandType.ShortInlineBrTarget:
                            operand = il.ReadSByte(); entries.Add(il.Offset + operand); break;
                        case OperandType.InlineBrTarget:
                            operand = il.ReadInt32(); entries.Add(il.Offset + operand); break;
                        case OperandType.ShortInlineI:
                        case OperandType.ShortInlineVar: operand = il.ReadByte(); break;
                        case OperandType.InlineVar: operand = il.ReadUInt16(); break;
                        case OperandType.InlineI8:
                        case OperandType.InlineR: il.ReadInt64(); break;
                        case OperandType.InlineSwitch:
                            int count = il.ReadInt32();
                            if (count < 0 || count > il.RemainingBytes / 4) throw new BadImageFormatException("Invalid IL switch");
                            int end = il.Offset + count * 4;
                            for (int i = 0; i < count; i++) entries.Add(end + il.ReadInt32());
                            break;
                        default: operand = il.ReadInt32(); break;
                    }
                    instructions.Add((offset, op, operand));
                }
                for (int index = 0; index < instructions.Count; index++)
                {
                    var instruction = instructions[index];
                    if (instruction.Op.OperandType != OperandType.InlineMethod && instruction.Op.OperandType != OperandType.InlineTok)
                        continue;
                    var handle = Resolve(instruction.Operand);
                    if (!IsApiMember(handle, out string owner, out string name)) continue;
                    bool construction = owner == "ClassDB" && name == "Instantiate";
                    bool resource = (owner == "GD" && name == "Load")
                        || (owner == "ResourceLoader" && (name == "Load" || name == "LoadThreadedRequest"))
                        || (owner == "ResourceResidencyGroup" && name == "LoadAsync")
                        || (owner == "SceneTree" && name == "ChangeSceneToFile");
                    if (!construction && !resource) continue;
                    bool safe = instruction.Op == OpCodes.Call || instruction.Op == OpCodes.Callvirt;
                    var signature = reader.GetBlobReader(reader.GetMemberReference(handle).Signature);
                    var header = signature.ReadSignatureHeader();
                    if (header.IsGeneric) signature.ReadCompressedInteger();
                    int parameters = signature.ReadCompressedInteger();
                    safe &= parameters > 0 && parameters <= 16;
                    int cursor = index - 1;
                    string? target = null;
                    for (int argument = parameters - 1; safe && argument >= 0; argument--)
                    {
                        while (cursor >= 0 && instructions[cursor].Op == OpCodes.Nop) cursor--;
                        if (cursor < 0) { safe = false; break; }
                        var producer = instructions[cursor];
                        // The only accepted conversion is the engine's literal StringName wrapper.
                        if (argument == 0 && construction && producer.Op == OpCodes.Call
                            && IsApiMember(Resolve(producer.Operand), out var conversionOwner, out var conversionName)
                            && conversionOwner == "StringName" && conversionName == "op_Implicit")
                        {
                            cursor--;
                            while (cursor >= 0 && instructions[cursor].Op == OpCodes.Nop) cursor--;
                            if (cursor < 0) { safe = false; break; }
                            producer = instructions[cursor];
                        }
                        bool constant = producer.Op == OpCodes.Ldstr || producer.Op == OpCodes.Ldnull
                            || producer.Op.Name?.StartsWith("ldc.", StringComparison.Ordinal) == true;
                        safe &= constant;
                        if (argument == 0)
                        {
                            safe &= producer.Op == OpCodes.Ldstr;
                            if (safe)
                            {
                                if ((producer.Operand & 0xFF000000) != 0x70000000)
                                    throw new BadImageFormatException("Invalid IL string token");
                                target = reader.GetUserString(MetadataTokens.UserStringHandle(producer.Operand & 0x00FFFFFF));
                            }
                        }
                        cursor--;
                    }
                    // An incoming branch or handler may bypass the apparent literal producer.
                    if (safe) safe = !entries.Any(entry => entry > instructions[cursor + 1].Offset && entry <= instruction.Offset);
                    safe &= target != null && (construction || target.StartsWith("res://", StringComparison.Ordinal));
                    proven[handle] = safe && (!proven.TryGetValue(handle, out bool previous) || previous);
                    if (safe)
                    {
                        if (construction) result.Classes.Add(target!);
                        else result.Resources.Add(target!);
                    }
                }
            }
            return proven;
        }

        private static void CheckIndirectCalls(PEReader pe, MetadataReader reader, NativeDependencyManifest result)
        {
            // Decode opcodes, not raw byte matches: operands may contain the
            // calli byte value without invoking an unknown function pointer.
            var operands = new Dictionary<ushort, OperandType>();
            foreach (var field in typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static))
                if (field.GetValue(null) is OpCode opcode) operands[unchecked((ushort)opcode.Value)] = opcode.OperandType;
            foreach (var handle in reader.MethodDefinitions)
            {
                var method = reader.GetMethodDefinition(handle);
                if ((method.Attributes & MethodAttributes.PinvokeImpl) != 0)
                    result.Unresolved.Add("Native import requires dependency preservation: " + reader.GetString(method.Name));
                if (method.RelativeVirtualAddress == 0) continue;
                var il = pe.GetMethodBody(method.RelativeVirtualAddress).GetILReader();
                while (il.RemainingBytes > 0)
                {
                    ushort code = il.ReadByte();
                    if (code == 0xfe) code = (ushort)(0xfe00 | il.ReadByte());
                    if (code == unchecked((ushort)OpCodes.Calli.Value))
                        result.Unresolved.Add("Indirect compiled call requires native dependency preservation: " + reader.GetString(method.Name));
                    if (!operands.TryGetValue(code, out var operand)) throw new BadImageFormatException("Unknown IL opcode");
                    int bytes;
                    switch (operand)
                    {
                        case OperandType.InlineNone: bytes = 0; break;
                        case OperandType.ShortInlineBrTarget:
                        case OperandType.ShortInlineI:
                        case OperandType.ShortInlineVar: bytes = 1; break;
                        case OperandType.InlineVar: bytes = 2; break;
                        case OperandType.InlineI8:
                        case OperandType.InlineR: bytes = 8; break;
                        case OperandType.InlineSwitch:
                            uint count = il.ReadUInt32();
                            if (count > (uint)il.RemainingBytes / 4) throw new BadImageFormatException("Invalid IL switch");
                            bytes = (int)count * 4;
                            break;
                        default: bytes = 4; break;
                    }
                    if (bytes > il.RemainingBytes) throw new BadImageFormatException("Invalid IL operand");
                    il.Offset += bytes;
                }
            }
        }
    }
}
