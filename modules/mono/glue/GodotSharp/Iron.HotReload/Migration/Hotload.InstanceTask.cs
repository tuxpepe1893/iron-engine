// Portions Copyright (c) 2025 Facepunch Studios Ltd. MIT License.
// Derived from Facepunch/sbox-public engine/Sandbox.Hotload/Hotload.InstanceTask.cs @ d8a8c6ce.
// Adapted for Iron Engine: reference paths are owned by one migration (no static caches that could retain a
// collectible assembly), may be rooted at a named root such as "static Foo.Bar", and are depth-limited.

using System.Reflection;

namespace Iron.HotReload;

public sealed partial class Hotload
{
    private record struct InstanceTask(IInstanceProcessor Handler, object OldInstance, object NewInstance, FieldInfo? SrcField, FieldInfo? DstField, ReferencePath? Path)
    {
        public override string ToString() => $"{Handler}: {OldInstance}";
    }

    /// <summary>
    /// The chain of fields that leads from a root to an instance, for diagnostics.
    /// </summary>
    public sealed class ReferencePath
    {
        private const int MaxDepth = 64;
        private readonly string? _label;
        private readonly int _depth;
        private Dictionary<MemberInfo, ReferencePath>? _children;

        public ReferencePath? Parent { get; }
        public MemberInfo? Member { get; }
        public ReferencePath Root { get; }
        public bool IsRoot => Parent == null;

        private ReferencePath(ReferencePath? parent, MemberInfo? member, string? label)
        {
            Parent = parent;
            Member = member;
            _label = label;
            _depth = parent == null ? 0 : parent._depth + 1;
            Root = parent?.Root ?? this;
        }

        internal static ReferencePath CreateRoot(string? label, MemberInfo? member) => new(null, member, label);

        public ReferencePath this[MemberInfo member]
        {
            get
            {
                // A linked list of a million nodes would otherwise build a million-node path tree.
                if (_depth >= MaxDepth) return this;
                _children ??= new();
                if (!_children.TryGetValue(member, out var child))
                    _children.Add(member, child = new ReferencePath(this, member, null));
                return child;
            }
        }

        public override string ToString()
        {
            if (Parent == null)
            {
                if (_label != null) return _label;
                return Member switch
                {
                    Type type => $"[Instance {type.ToSimpleString()}]",
                    FieldInfo { IsStatic: true } or PropertyInfo { GetMethod.IsStatic: true } =>
                        $"[({FormatAssemblyName(Member.DeclaringType?.Assembly)}) {Member.DeclaringType?.ToSimpleString()}::{Member.Name}]",
                    _ => "[Unknown]",
                };
            }
            return Member switch
            {
                Type => $"{Parent}[]",
                FieldInfo field when field.TryGetBackedProperty(out var property) => $"{Parent}.{property!.Name}",
                _ => $"{Parent}.{Member!.Name}",
            };
        }
    }
}
