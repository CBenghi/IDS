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

        public static IIfcBeam WithDefaultPredefinedType(this IIfcBeam beam, FixtureBuildContext ctx)
        {
            if (beam is null) throw new ArgumentNullException(nameof(beam));
            if (ctx is null) throw new ArgumentNullException(nameof(ctx));

            if (ctx.Schema == XbimSchemaVersion.Ifc2X3)
                return beam;

            beam.PredefinedType = ctx.Choose<IfcBeamTypeEnum?>(
                ("unset", null),
                ("notdefined", IfcBeamTypeEnum.NOTDEFINED));
            return beam;
        }

        public static IIfcColumn WithDefaultPredefinedType(this IIfcColumn column, FixtureBuildContext ctx)
        {
            if (column is null) throw new ArgumentNullException(nameof(column));
            if (ctx is null) throw new ArgumentNullException(nameof(ctx));

            if (ctx.Schema == XbimSchemaVersion.Ifc2X3)
                return column;

            column.PredefinedType = ctx.Choose<IfcColumnTypeEnum?>(
                ("unset", null),
                ("notdefined", IfcColumnTypeEnum.NOTDEFINED));
            return column;
        }

        public static IIfcDoor WithDefaultPredefinedType(this IIfcDoor door, FixtureBuildContext ctx)
        {
            if (door is null) throw new ArgumentNullException(nameof(door));
            if (ctx is null) throw new ArgumentNullException(nameof(ctx));

            if (ctx.Schema == XbimSchemaVersion.Ifc2X3)
                return door;

            door.PredefinedType = ctx.Choose<IfcDoorTypeEnum?>(
                ("unset", null),
                ("notdefined", IfcDoorTypeEnum.NOTDEFINED));
            return door;
        }
    }
}
