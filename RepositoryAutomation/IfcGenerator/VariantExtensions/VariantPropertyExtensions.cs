using System;
using System.Collections.Generic;
using IfcGenerator.Core;
using IfcGenerator.XbimFluentExtensions;
using Xbim.Ifc;
using Xbim.Ifc.Fluent;
using Xbim.Ifc4.Interfaces;

namespace IfcGenerator.VariantExtensions
{
    public enum AttachmentMode
    {
        Direct,
        ViaType
    }

    /// <summary>
    /// Variation-aware property and quantity helpers that automatically expand into both
    /// direct (occurrence) and inherited (via type) IFC modeling variations through FixtureBuildContext.
    /// </summary>
    public static class VariantPropertyExtensions
    {
        private static IIfcObjectDefinition ResolveTarget(IIfcObject occurrence, FixtureBuildContext ctx)
        {
            var mode = ctx.Choose(
                ("direct", AttachmentMode.Direct),
                ("via_type", AttachmentMode.ViaType));

            return mode == AttachmentMode.ViaType
                ? occurrence.GetOrCreateType(ctx.Builder.Factory)
                : occurrence;
        }

        public static T WithVariantPropertySingle<T>(
            this T occurrence,
            FixtureBuildContext ctx,
            string psetName,
            string propName,
            IIfcValue value)
            where T : IIfcObject
        {
            ResolveTarget(occurrence, ctx).WithPropertySingle(psetName, propName, value);
            return occurrence;
        }

        public static T WithVariantBoundedProperty<T, TVal>(
            this T occurrence,
            FixtureBuildContext ctx,
            string psetName,
            string propName,
            TVal lowerBound,
            TVal upperBound,
            TVal setPoint)
            where T : IIfcObject
            where TVal : IIfcValue
        {
            ResolveTarget(occurrence, ctx).SetPropertyBoundedValue(psetName, propName, lowerBound, upperBound, setPoint);
            return occurrence;
        }

        public static T WithVariantEnumeratedProperty<T, TVal>(
            this T occurrence,
            FixtureBuildContext ctx,
            string psetName,
            string propName,
            params TVal[] values)
            where T : IIfcObject
            where TVal : IIfcValue
        {
            ResolveTarget(occurrence, ctx).SetPropertyEnumeratedValue(psetName, propName, values);
            return occurrence;
        }

        public static T WithVariantListValueProperty<T, TVal>(
            this T occurrence,
            FixtureBuildContext ctx,
            string psetName,
            string propName,
            params TVal[] values)
            where T : IIfcObject
            where TVal : IIfcValue
        {
            ResolveTarget(occurrence, ctx).SetPropertyListValue(psetName, propName, values);
            return occurrence;
        }

        public static T WithVariantTableProperty<T>(
            this T occurrence,
            FixtureBuildContext ctx,
            string psetName,
            string propName,
            IEnumerable<IIfcValue> definingValues,
            IEnumerable<IIfcValue> definedValues)
            where T : IIfcObject
        {
            ResolveTarget(occurrence, ctx).WithTableProperty(psetName, propName, definingValues, definedValues, ctx.Builder.Factory);
            return occurrence;
        }

        public static T WithVariantQuantity<T>(
            this T occurrence,
            FixtureBuildContext ctx,
            string qsetName,
            string quantityName,
            double value,
            XbimQuantityTypeEnum quantityType,
            IIfcNamedUnit? unit = null)
            where T : IIfcObject
        {
            // Quantities in IFC are attached to occurrences (IfcElementQuantity via IfcRelDefinesByProperties)
            occurrence.SetElementPhysicalSimpleQuantity(qsetName, quantityName, value, quantityType, unit);
            return occurrence;
        }
    }
}
