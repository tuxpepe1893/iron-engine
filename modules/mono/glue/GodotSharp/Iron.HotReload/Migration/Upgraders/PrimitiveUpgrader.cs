// Portions Copyright (c) 2025 Facepunch Studios Ltd. MIT License.
// Derived from Facepunch/sbox-public engine/Sandbox.Hotload/Upgraders/PrimitiveUpgrader.cs @ 28ee824.
// Adapted for Iron Engine's transactional object-graph migration.

#nullable disable

using System;

namespace Iron.HotReload
{
    [UpgraderGroup( typeof( RootUpgraderGroup ), GroupOrder.First )]
    internal class PrimitiveUpgrader : Hotload.InstanceUpgrader
    {
        public override bool ShouldProcessType( Type type )
        {
            return type.IsPrimitive;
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
