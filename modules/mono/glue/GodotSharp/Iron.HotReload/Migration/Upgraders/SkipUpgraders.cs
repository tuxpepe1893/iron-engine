// Portions Copyright (c) 2025 Facepunch Studios Ltd. MIT License.
// Derived from Facepunch/sbox-public engine/Sandbox.Hotload/Upgraders/SkipUpgraders.cs @ 28ee824.
// Adapted for Iron Engine's transactional object-graph migration.

#nullable disable

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Linq;
using System.Reflection;

namespace Iron.HotReload
{
    [UpgraderGroup( typeof( ReferenceTypeUpgraderGroup ), GroupOrder.First ), AttemptBefore( typeof( CachedUpgrader ) )]
    public class SkipUpgrader : Hotload.InstanceUpgrader
    {
        /// <summary>
        /// Types that we can safely skip, that we can't add a <see cref="SkipHotloadAttribute"/> to.
        /// </summary>
        private static readonly HashSet<Type> AdditionalSkipableTypes = new HashSet<Type>()
        {
            typeof(string),
            typeof(Guid),
            typeof(Decimal),
            typeof(Dictionary<,>),
            typeof(List<>),
            typeof(Queue<>),
            typeof(Stack<>),
            typeof(LinkedList<>),
            typeof(SortedSet<>),
            typeof(SortedDictionary<,>),
            typeof(SortedList<,>),
            typeof(ConcurrentQueue<>),
            typeof(ConcurrentStack<>),
            typeof(ConcurrentBag<>),
            typeof(HashSet<>),
            typeof(ConcurrentDictionary<,>),
            typeof(ConditionalWeakTable<,>),
            typeof(WeakReference<>)
        };

        private readonly HashSet<Type> SkipableTypes = new HashSet<Type>( AdditionalSkipableTypes );

        private bool IsGenericArgumentSkippable( Type type )
        {
            return type.IsPrimitive || (type.IsValueType || type.IsSealed) && ShouldProcessType( type );
        }

        public void AddSkippedType<T>()
        {
            SkipableTypes.Add( typeof( T ) );
        }

        public void AddSkippedType( Type type )
        {
            SkipableTypes.Add( type );
        }

        /// <summary>
        /// Host services that continuations and awaiters reference but that never hold reloaded objects:
        /// synchronization contexts, schedulers, execution contexts and cancellation.
        /// </summary>
        private static readonly Type[] AssignableSkipTypes =
        {
            typeof(System.Threading.SynchronizationContext),
            typeof(System.Threading.Tasks.TaskScheduler),
            typeof(System.Threading.ExecutionContext),
            typeof(System.Threading.CancellationTokenSource),
            typeof(System.Threading.CancellationToken),
        };

        /// <summary>
        /// Framework namespaces whose objects never hold user objects: shared as they are. (Streams, regular expressions,
        /// cultures, randoms, stopwatches, cryptography, sockets.)
        /// </summary>
        private static readonly string[] LeafNamespaces =
        {
            "System.Text.RegularExpressions", "System.Globalization", "System.IO", "System.Net", "System.Diagnostics",
            "System.Security", "System.Buffers", "System.Numerics", "System.Resources", "System.Text.Encodings",
        };

        private bool IsFrameworkLeafType( Type type )
        {
            if ( type.IsGenericType && type.GetGenericArguments().Any( x => !x.IsPrimitive && x != typeof(string) ) ) return false;
            if ( type.IsArray ) return false;
            if ( type.Assembly == typeof(object).Assembly && type.Namespace == "System" ) return IsSystemLeaf( type );
            var ns = type.Namespace;
            if ( ns == null || type.Assembly.GetName().GetPublicKeyToken() is not { Length: > 0 } token ) return false;
            // Microsoft's framework keys (the same ones the generation loader trusts).
            var hex = Convert.ToHexString( token );
            if ( hex is not ("B03F5F7F11D50A3A" or "7CEC85D7BEA7798E" or "B77A5C561934E089" or "CC7B13FFCD2DDD51") ) return false;
            if ( IsSwappedType( type ) ) return false;
            foreach ( var prefix in LeafNamespaces )
                if ( ns == prefix || ns.StartsWith( prefix + ".", StringComparison.Ordinal ) ) return true;
            return false;
        }

        private static bool IsSystemLeaf( Type type )
            => type == typeof(Random) || type == typeof(Version) || type == typeof(Uri) || type == typeof(TimeZoneInfo);

        public override bool ShouldProcessType( Type type )
        {
            if ( SkipableTypes.Contains( type ) ) return true;
            if ( !IsSwappedType( type ) && AssignableSkipTypes.Any( x => x.IsAssignableFrom( type ) ) ) return true;
            if ( IsFrameworkLeafType( type ) ) return true;

            if ( GetNewType( type ) != type ) return false;

            if ( type.IsConstructedGenericType )
            {
                var genericType = type.GetGenericTypeDefinition();

                return ShouldProcessType( genericType ) && type.GetGenericArguments().All( IsGenericArgumentSkippable );
            }

            if ( IsAssemblyIgnored( type.Assembly ) ) return true;
            if ( type.GetCustomAttribute<SkipHotloadAttribute>() != null ) return true;

            return false;
        }

        protected override bool OnTryCreateNewInstance( object oldInstance, out object newInstance )
        {
            newInstance = oldInstance;

            return true;
        }

        protected override bool OnTryUpgradeInstance( object oldInstance, object newInstance, bool createdElsewhere )
        {
            return true;
        }
    }

    /// <summary>
    /// Instance upgrader that will try to automatically find types are definitely skippable. This upgrader isn't
    /// added automatically, you can enable it by calling <see cref="Hotload.AddUpgrader"/>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// We attempt this almost last (just before <see cref="DefaultUpgrader"/>) so that any upgraders
    /// that handle specific types will be chosen first, and therefore stop those types from being skipped.
    /// Adds any skippable types it finds to a cache, and forces <see cref="SkipUpgrader"/> to process them.
    /// </para>
    /// <para>
    /// This performs an under-approximation, but you can use <see cref="SkipHotloadAttribute"/> to mark any types it
    /// misses that you know are safe to skip.
    /// </para>
    /// </remarks>
    [UpgraderGroup( typeof( RootUpgraderGroup ), GroupOrder.Last ), AttemptBefore( typeof( DefaultUpgrader ) )]
    public class AutoSkipUpgrader : Hotload.InstanceUpgrader
    {
        internal readonly Dictionary<Type, bool> AllFieldsSkippableCache = new Dictionary<Type, bool>();

        /// <summary>
        /// The set of types that have been determined to be safe to skip.
        /// </summary>
        public IEnumerable<Type> SkippedTypes => SkippedTypeList
            .OrderBy( x => x.ToString() );

        private RootUpgraderGroup RootUpgraderGroup;
        private ReferenceTypeUpgraderGroup ReferenceTypeUpgraderGroup;
        private SkipUpgrader SkipUpgrader;

        private readonly List<Type> SkippedTypeList = new List<Type>();

        protected override void OnInitialize()
        {
            RootUpgraderGroup = GetUpgrader<RootUpgraderGroup>();
            ReferenceTypeUpgraderGroup = GetUpgrader<ReferenceTypeUpgraderGroup>();
            SkipUpgrader = GetUpgrader<SkipUpgrader>();
        }

        protected override void OnHotloadStart()
        {
            SkippedTypeList.Clear();
        }

        protected override void OnClearCache()
        {
            AllFieldsSkippableCache.Clear();
        }

        private bool AllFieldsSkippable( Type type )
        {
            if ( type.IsPrimitive ) return true;
            if ( type.IsPointer ) return true;

            if ( AllFieldsSkippableCache.TryGetValue( type, out var cached ) ) return cached;

            // Add an entry in the cache now to avoid infinite recursion
            // TODO: This will lead to an under-approximation of which types can be skipped
            AllFieldsSkippableCache.Add( type, false );

            // We definitely shouldn't skip if this type was swapped
            if ( GetNewType( type ) != type )
            {
                return false;
            }

            // Host adapters and the structural upgraders (enums, Type, delegates, collections...) always win.
            if ( GetUpgrader<AdapterUpgrader>().ShouldProcessType( type ) ) return false;
            if ( type.IsEnum ) return false;

            var firstUpgrader = ReferenceTypeUpgraderGroup
                .GetUpgradersForType( type )
                .FirstOrDefault( x => !(x is CachedUpgrader) );

            // We shouldn't skip if any upgrader (besides SkipUpgrader, CachedUpgrader) wants to process this type
            if ( firstUpgrader != null )
            {
                if ( !(firstUpgrader is SkipUpgrader) ) return false;

                return AllFieldsSkippableCache[type] = true;
            }

            // Recurse for base type
            if ( type.BaseType != null && !AllFieldsSkippable( type.BaseType ) )
            {
                return false;
            }

            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

            foreach ( var fieldInfo in type.GetFields( flags ) )
            {
                // We only care about fields added by this type, not any inherited fields,
                // because SkipHotloadAttribute isn't inherited.
                if ( fieldInfo.DeclaringType != type ) continue;
                if ( fieldInfo.HasAttribute<SkipHotloadAttribute>() ) continue;

                if ( !fieldInfo.FieldType.IsValueType && !fieldInfo.FieldType.IsSealed )
                {
                    // If a field is an unsealed reference type, it could contain an instance
                    // of a deriving type that shouldn't be skipped
                    return false;
                }

                // Recurse on field type
                if ( !AllFieldsSkippable( fieldInfo.FieldType ) ) return false;
            }

            SkippedTypeList.Add( type );
            RootUpgraderGroup.SetUpgradersForType( type, SkipUpgrader );

            return AllFieldsSkippableCache[type] = true;
        }

        public override bool ShouldProcessType( Type type )
        {
            return AllFieldsSkippable( type );
        }

        protected override bool OnTryCreateNewInstance( object oldInstance, out object newInstance )
        {
            newInstance = oldInstance;
            return true;
        }

        protected override bool OnTryUpgradeInstance( object oldInstance, object newInstance, bool createdElsewhere )
        {
            return true;
        }
    }
}
