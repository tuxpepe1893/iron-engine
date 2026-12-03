using Godot;
using Godot.NativeInterop;

partial class RpcMethods
{
#pragma warning disable CS0109 // Disable warning about redundant 'new' keyword
    /// <summary>
    /// Cached StringNames for the methods contained in this class, for fast lookup.
    /// </summary>
    public new class MethodName : global::Godot.GodotObject.MethodName {
        /// <summary>
        /// Cached name for the 'Shout' method.
        /// </summary>
        public new static readonly global::Godot.StringName @Shout = "Shout";
        /// <summary>
        /// Cached name for the 'Report' method.
        /// </summary>
        public new static readonly global::Godot.StringName @Report = "Report";
        /// <summary>
        /// Cached name for the 'NotAnRpc' method.
        /// </summary>
        public new static readonly global::Godot.StringName @NotAnRpc = "NotAnRpc";
    }
    /// <summary>
    /// Get the method information for all the methods declared in this class.
    /// This method is used by Godot to register the available methods in the editor.
    /// Do not call this method.
    /// </summary>
    [global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)]
    internal new static global::System.Collections.Generic.List<global::Godot.Bridge.MethodInfo> GetGodotMethodList()
    {
        var methods = new global::System.Collections.Generic.List<global::Godot.Bridge.MethodInfo>(3);
        methods.Add(new(name: MethodName.@Shout, returnVal: new(type: (global::Godot.Variant.Type)0, name: "", hint: (global::Godot.PropertyHint)0, hintString: "", usage: (global::Godot.PropertyUsageFlags)6, exported: false), flags: (global::Godot.MethodFlags)1, arguments: new() { new(type: (global::Godot.Variant.Type)4, name: "text", hint: (global::Godot.PropertyHint)0, hintString: "", usage: (global::Godot.PropertyUsageFlags)6, exported: false),  }, defaultArguments: null));
        methods.Add(new(name: MethodName.@Report, returnVal: new(type: (global::Godot.Variant.Type)0, name: "", hint: (global::Godot.PropertyHint)0, hintString: "", usage: (global::Godot.PropertyUsageFlags)6, exported: false), flags: (global::Godot.MethodFlags)33, arguments: new() { new(type: (global::Godot.Variant.Type)2, name: "value", hint: (global::Godot.PropertyHint)0, hintString: "", usage: (global::Godot.PropertyUsageFlags)6, exported: false), new(type: (global::Godot.Variant.Type)9, name: "where", hint: (global::Godot.PropertyHint)0, hintString: "", usage: (global::Godot.PropertyUsageFlags)6, exported: false),  }, defaultArguments: null));
        methods.Add(new(name: MethodName.@NotAnRpc, returnVal: new(type: (global::Godot.Variant.Type)0, name: "", hint: (global::Godot.PropertyHint)0, hintString: "", usage: (global::Godot.PropertyUsageFlags)6, exported: false), flags: (global::Godot.MethodFlags)1, arguments: new() { new(type: (global::Godot.Variant.Type)2, name: "value", hint: (global::Godot.PropertyHint)0, hintString: "", usage: (global::Godot.PropertyUsageFlags)6, exported: false),  }, defaultArguments: null));
        return methods;
    }
    protected internal new static partial class GodotInternal
    {
        public static void GetGodotMethodTrampolines(global::Godot.Bridge.MethodTrampolineCollector collector)
        {
            static godot_variant trampoline_1_Shout(object godotObject, NativeVariantPtrArgs args, ref godot_variant_call_error callError)
            {
                if (args.Count != 1) {
                    callError = godot_variant_call_error.CreateInvalidArgumentCountError(expected: 1, provided: args.Count);
                    return default;
                }
                var arg0 = global::Godot.NativeInterop.VariantUtils.ConvertTo<string>(args[0]);
                if (!global::Iron.Networking.RpcRuntime.TryCall(godotObject, 772675797, new object[] { arg0 }))
                    ((global::RpcMethods)godotObject).@Shout(arg0);
                return default;
            }
            var aux_delegate_1_Shout = trampoline_1_Shout;
            collector.TryAdd(new(MethodName.@Shout, 1), new(aux_delegate_1_Shout.Method.MethodHandle.GetFunctionPointer(), isStatic: false));
            static godot_variant trampoline_2_Report(object godotObject, NativeVariantPtrArgs args, ref godot_variant_call_error callError)
            {
                if (args.Count != 2) {
                    callError = godot_variant_call_error.CreateInvalidArgumentCountError(expected: 2, provided: args.Count);
                    return default;
                }
                var arg0 = global::Godot.NativeInterop.VariantUtils.ConvertTo<int>(args[0]);
                var arg1 = global::Godot.NativeInterop.VariantUtils.ConvertTo<global::Godot.Vector3>(args[1]);
                if (!global::Iron.Networking.RpcRuntime.TryCall(null, -328026801, new object[] { arg0, arg1 }))
                    @Report(arg0, arg1);
                return default;
            }
            var aux_delegate_2_Report = trampoline_2_Report;
            collector.TryAdd(new(MethodName.@Report, 2), new(aux_delegate_2_Report.Method.MethodHandle.GetFunctionPointer(), isStatic: true));
            static godot_variant trampoline_1_NotAnRpc(object godotObject, NativeVariantPtrArgs args, ref godot_variant_call_error callError)
            {
                if (args.Count != 1) {
                    callError = godot_variant_call_error.CreateInvalidArgumentCountError(expected: 1, provided: args.Count);
                    return default;
                }
                ((global::RpcMethods)godotObject).@NotAnRpc(global::Godot.NativeInterop.VariantUtils.ConvertTo<int>(args[0]));
                return default;
            }
            var aux_delegate_1_NotAnRpc = trampoline_1_NotAnRpc;
            collector.TryAdd(new(MethodName.@NotAnRpc, 1), new(aux_delegate_1_NotAnRpc.Method.MethodHandle.GetFunctionPointer(), isStatic: false));
        }
    }
#pragma warning restore CS0109
}
