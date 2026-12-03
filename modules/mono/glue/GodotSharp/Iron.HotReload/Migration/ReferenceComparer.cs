// Portions Copyright (c) 2025 Facepunch Studios Ltd. MIT License.
// Derived from Facepunch/sbox-public engine/Sandbox.Hotload/ReferenceComparer.cs @ 28ee824.
// Adapted for Iron Engine's transactional object-graph migration.

#nullable disable

using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace Iron.HotReload
{
    internal class ReferenceComparer : IEqualityComparer<object>
    {
        public static IEqualityComparer<object> Singleton { get; } = new ReferenceComparer();

        private ReferenceComparer() { }

        bool IEqualityComparer<object>.Equals( object x, object y )
        {
            return ReferenceEquals( x, y );
        }

        public int GetHashCode( object obj )
        {
            return RuntimeHelpers.GetHashCode( obj );
        }
    }
}
