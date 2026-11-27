using System;
using IfcGenerator.Core;
using Xbim.Common.Step21;
using Xbim.Ifc4.Interfaces;

namespace IfcGenerator.VariantExtensions
{
    /// <summary>
    /// Variation-aware entity defaults: preserves null ($) PredefinedType by default
    /// (matching legacy test files) and expands into NOTDEFINED when --expand-variations is enabled.
    /// </summary>
    public static class VariantEntityExtensions
    {
        public static IIfcWall WithDefaultPredefinedType(this IIfcWall wall, FixtureBuildContext ctx)
        {
            if (wall is null) throw new ArgumentNullException(nameof(wall));
            if (ctx is null) throw new ArgumentNullException(nameof(ctx));

            // IfcWall has no PredefinedType attribute in IFC2X3
            if (ctx.Schema == XbimSchemaVersion.Ifc2X3)
                return wall;

            wall.PredefinedType = ctx.Choose<IfcWallTypeEnum?>(
                ("unset", null),
                ("notdefined", IfcWallTypeEnum.NOTDEFINED));
            return wall;
        }

        public static IIfcSlab WithDefaultPredefinedType(this IIfcSlab slab, FixtureBuildContext ctx)
        {
            if (slab is null) throw new ArgumentNullException(nameof(slab));
            if (ctx is null) throw new ArgumentNullException(nameof(ctx));

            slab.PredefinedType = ctx.Choose<IfcSlabTypeEnum?>(
                ("unset", null),
                ("notdefined", IfcSlabTypeEnum.NOTDEFINED));
            return slab;
        }
    }
}
