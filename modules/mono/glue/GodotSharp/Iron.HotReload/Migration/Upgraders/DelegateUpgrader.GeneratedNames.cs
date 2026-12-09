// Portions Copyright (c) 2025 Facepunch Studios Ltd. MIT License.
// Derived from Facepunch/sbox-public engine/Sandbox.Hotload/Upgraders/DelegateUpgrader.GeneratedNames.cs @ d8a8c6ce.
// Adapted for Iron Engine's transactional object-graph migration.

#nullable disable


using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;

namespace Iron.HotReload
{
    public partial class DelegateUpgrader
    {
        internal enum LambdaCaptureMode
        {
            Unknown = 0,

            /// <summary>
            /// The lambda captures nothing local.
            /// Method is declared in a nested "&lt;&gt;c" class in the context's declaring type.
            /// Method is named like "&lt;{ContextName:ident}&gt;b__{ContextIndex:int}_{LambdaIndex:int}".
            /// </summary>
            None = 1,

            /// <summary>
            /// The lambda captures only an instance of the context's declaring type.
            /// Method is declared in the context's declaring type itself.
            /// Method is named like "&lt;{ContextName:ident}&gt;b__{ContextIndex:int}_{LambdaIndex:int}".
            /// </summary>
            TargetInstance = 2,

            /// <summary>
            /// The lambda captures other local values from the context.
            /// Method is declared in a nested "&lt;&gt;__DisplayClass{ContextIndex:int}_{DisplayClassIndex:int}" class.
            /// Method is named like "&lt;{ContextName:ident}&gt;b__{LambdaIndex:int}".
            /// </summary>
            DisplayClass = 3,

            /// <summary>
            /// A static local function emitted directly on the type containing the scope method.
            /// </summary>
            StaticLocalFunction
        }

        public static bool IsCompilerGenerated(string methodName)
        {
            return methodName.StartsWith("<");
        }


        public static bool IsCompilerGenerated(MethodInfo method)
        {
            return IsCompilerGenerated(method.Name);
        }

        public static bool IsCompilerGenerated(Type type)
        {
            return type.GetTypeInfo().GetCustomAttribute<CompilerGeneratedAttribute>() != null;
        }

        private static Regex NonCapturingDisplayClassName { get; } =
            new(@"^<>c(?:__(?<smo>[0-9]+)(?:`(?<argCount>[0-9]+)|<(?<args>[^>]+)>))?$");

        /// <summary>The capture mode a generated method's name and declaring type describe, or Unknown.</summary>
        private static LambdaCaptureMode GetLambdaCaptureMode(MethodInfo lambda)
            => GetLambdaMethodInfo(lambda, out _, out var captureMode, out _) ? captureMode : LambdaCaptureMode.Unknown;

        internal record struct LambdaMethodName(string ScopeMethodName,
            int ScopeMethodOrdinal,
            int LambdaMethodOrdinal,
            string LocalFunctionName);

        internal static bool GetLambdaMethodInfo(MethodInfo lambda, out Type declaringType,
            out LambdaCaptureMode captureMode, out LambdaMethodName nameInfo)
        {
            declaringType = null;
            captureMode = LambdaCaptureMode.Unknown;
            nameInfo = default;

            if (lambda.DeclaringType is null || !IsCompilerGenerated(lambda))
            {
                return false;
            }

            if (!GetLambdaMethodInfo(lambda.Name, lambda.DeclaringType.Name, lambda.IsStatic, out captureMode, out nameInfo))
            {
                return false;
            }

            switch (captureMode)
            {
                case LambdaCaptureMode.DisplayClass:
                case LambdaCaptureMode.None:
                    // A static local function lives directly in the scope's type; lambdas live in a nested "<>c" or display class.
                    declaringType = IsCompilerGenerated(lambda.DeclaringType) ? lambda.DeclaringType.DeclaringType : lambda.DeclaringType;

                    if (!lambda.DeclaringType.IsConstructedGenericType || !(declaringType?.IsGenericTypeDefinition ?? false))
                    {
                        break;
                    }

                    // If the scope method is in a generic declaring type, the display class
                    // for this lambda is generic with its own copy of the type parameters.

                    // A display class also carries the type parameters of its generic scope method after
                    // the owner's, so only the owner's arguments are applied.

                    var ownerArity = declaringType.GetGenericArguments().Length;
                    if (lambda.DeclaringType.GenericTypeArguments.Length < ownerArity)
                    {
                        break;
                    }

                    declaringType = declaringType.MakeGenericType(lambda.DeclaringType.GenericTypeArguments[..ownerArity]);

                    break;

                case LambdaCaptureMode.TargetInstance:
                case LambdaCaptureMode.StaticLocalFunction:
                    declaringType = lambda.DeclaringType;
                    break;

                default:
                    throw new NotImplementedException();
            }

            return true;
        }


        internal static bool GetLambdaMethodInfo(string lambdaName, string declaringTypeName, bool isStatic,
            out LambdaCaptureMode captureMode, out LambdaMethodName nameInfo)
        {
            captureMode = LambdaCaptureMode.Unknown;
            nameInfo = default;

            if (declaringTypeName == null)
            {
                return false;
            }

            if (!IsCompilerGenerated(lambdaName))
            {
                return false;
            }

            GeneratedName methodName;

            var nonCapturingDisplayClass = NonCapturingDisplayClassName.IsMatch(declaringTypeName);

            // Case 3

            if (!nonCapturingDisplayClass
                && GeneratedName.TryParse(declaringTypeName, out var displayClassName)
                && displayClassName.Suffix == "DisplayClass")
            {
                Assert.AreEqual(GeneratedNameKind.LambdaDisplayClass, displayClassName.Kind);
                Assert.True(displayClassName.Ordinal1 >= 0);
                Assert.True(displayClassName.Ordinal2 >= 0);

                if (!GeneratedName.TryParse(lambdaName, out methodName))
                {
                    return false;
                }

                Assert.True(methodName.Kind == GeneratedNameKind.LambdaMethod || methodName.Kind == GeneratedNameKind.LocalFunction);
                Assert.True(methodName.Ordinal1 >= 0);
                Assert.AreEqual(-1, methodName.Ordinal2);

                captureMode = LambdaCaptureMode.DisplayClass;

                nameInfo = new LambdaMethodName(methodName.ScopeName,
                    displayClassName.Ordinal1,
                    methodName.Ordinal1,
                    methodName.Suffix);

                return true;
            }

            // Case 1 or 2

            if (!GeneratedName.TryParse(lambdaName, out methodName))
            {
                return false;
            }

            switch (methodName.Kind)
            {
                case GeneratedNameKind.LambdaMethod:
                    Assert.True(nonCapturingDisplayClass || !isStatic);
                    break;

                case GeneratedNameKind.LocalFunction:
                    break;

                default:
                    return false;
            }

            captureMode = nonCapturingDisplayClass
                ? LambdaCaptureMode.None
                : isStatic ? LambdaCaptureMode.StaticLocalFunction : LambdaCaptureMode.TargetInstance;

            Assert.True(methodName.Ordinal1 >= 0);
            Assert.True(methodName.Ordinal2 >= 0);

            nameInfo = new LambdaMethodName(methodName.ScopeName,
                methodName.Ordinal1,
                methodName.Ordinal2,
                methodName.Suffix);

            return true;
        }

        private static object GetCachedTarget(MethodInfo lambda)
        {
            Assert.True(NonCapturingDisplayClassName.IsMatch(lambda.DeclaringType!.Name));

            foreach (var field in lambda.DeclaringType.GetFields(BindingFlags.Public | BindingFlags.Static))
            {
                if (field.FieldType != lambda.DeclaringType) continue;

                return field.GetValue(null);
            }

            return null;
        }

        private object GetCapturedThis(object displayClassInst)
        {
            Assert.NotNull(displayClassInst);

            var displayClassType = displayClassInst.GetType();

            Assert.True(displayClassType.Name.StartsWith("<>c__DisplayClass"));

            var thisType = displayClassType.DeclaringType;

            foreach (var field in displayClassType.GetFields(BindingFlags.Instance | BindingFlags.Public))
            {
                if (field.FieldType != thisType) continue;
                if (field.Name.EndsWith("__this"))
                {
                    return field.GetValue(displayClassInst);
                }
            }

            return null;
        }

        private IEnumerable<string[]> GetUnavailableCaptures(object oldClosure, Type newClosure)
        {
            var fields = DefaultUpgrader.GetFieldsToProcess(oldClosure.GetType(), newClosure, canSkip: false);
            foreach (var (source, destination) in fields)
            {
                if (source is null)
                {
                    yield return new[] { destination.Name };
                    continue;
                }

                // A base-typed capture can hold a removed instance. A null that was actually
                // captured is still available to the incoming callback.
                if (source.FieldType.IsValueType || source.GetValue(oldClosure) is not { } value) continue;

                if (GetNewType(value.GetType()) is null)
                {
                    yield return new[] { destination.Name };
                }
                else if (destination.FieldType.Name.StartsWith("<>c__DisplayClass", StringComparison.Ordinal))
                {
                    foreach (var path in GetUnavailableCaptures(value, destination.FieldType))
                    {
                        yield return new[] { destination.Name }.Concat(path).ToArray();
                    }
                }
            }
        }

        /// <summary>
        /// A direct field load can select an available sibling. If the incomplete closure is
        /// used as a whole, the callback may still depend on any field below it.
        /// </summary>
        private static bool UsesUnavailableCapture(IReadOnlyList<(OpCode Op, FieldInfo Field, MethodBase Call)> body, int index, string[] path)
        {
            foreach (var name in path)
            {
                var (op, field, _) = body[index];
                if (field?.Name != name)
                    return false;

                if (op != OpCodes.Ldfld
                    || index + 1 >= body.Count
                    || (body[index + 1].Op != OpCodes.Ldfld && body[index + 1].Op != OpCodes.Ldflda))
                    return true;

                index++;
            }

            return true;
        }

        private static Type Definition(Type type)
        {
            while (type.HasElementType) type = type.GetElementType()!;
            return type.IsConstructedGenericType ? type.GetGenericTypeDefinition() : type;
        }

        /// <summary>
        /// Whether the incoming callback can run on a closure captured by the old code. Several subscribers can
        /// share a display class, so a field the old closure never had only matters to a callback that uses it
        /// or passes the incomplete closure to another method.
        /// </summary>
        private bool HasRequiredCaptures(object oldClosure, MethodInfo newMethod)
        {
            var missing = GetUnavailableCaptures(oldClosure, newMethod.DeclaringType!).ToArray();
            if (missing.Length == 0) return true;

            var body = Hotload.ReadMemberOperands(newMethod);
            if (body == null) return false;

            var closure = Definition(newMethod.DeclaringType!);
            for (var i = 0; i < body.Count; i++)
            {
                var (_, field, call) = body[i];
                if (field != null && Definition(field.DeclaringType!) == closure
                    && missing.Any(path => UsesUnavailableCapture(body, i, path)))
                    return false;

                if (call != null && (Definition(call.DeclaringType!) == closure
                    || call.GetParameters().Any(p => Definition(p.ParameterType) == closure)))
                    return false;
            }

            return true;
        }

        private bool IsMatchingLambdaMethod(MethodBase newScopeMethod, LambdaMethodName oldName, MethodInfo newMethod)
        {
            if (!GetLambdaMethodInfo(newMethod, out var newDeclaringType, out _, out var newName))
            {
                return false;
            }

            if (newName.ScopeMethodName != oldName.ScopeMethodName ||
                newName.LocalFunctionName != oldName.LocalFunctionName ||
                newName.LambdaMethodOrdinal != oldName.LambdaMethodOrdinal)
            {
                return false;
            }

            Assert.AreEqual(newDeclaringType, newScopeMethod.DeclaringType);
            Assert.AreEqual(oldName.ScopeMethodName, newScopeMethod.Name);

            var newScopeOrdinal = GetScopeMethodOrdinal(newScopeMethod);

            return newName.ScopeMethodOrdinal == newScopeOrdinal;
        }
    }
}
