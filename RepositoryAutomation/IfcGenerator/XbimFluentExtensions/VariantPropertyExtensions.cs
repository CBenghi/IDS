using System;
using IfcGenerator.Core;
using Xbim.Ifc.Fluent;
using Xbim.Ifc4.Interfaces;

namespace IfcGenerator.XbimFluentExtensions
{
    public enum PropertyAttachment
    {
        Direct,
        ViaType
    }

    /// <summary>
    /// Variation-aware property helpers that automatically expand into both direct (occurrence)
    /// and inherited (via type) IFC modeling variations through FixtureBuildContext.
    /// </summary>
    public static class VariantPropertyExtensions
    {
        public static T WithVariantPropertySingle<T>(
            this T occurrence,
            FixtureBuildContext ctx,
            string psetName,
            string propName,
            IIfcValue value)
            where T : IIfcObject
        {
            if (occurrence is null) throw new ArgumentNullException(nameof(occurrence));
            if (ctx is null) throw new ArgumentNullException(nameof(ctx));

            var mode = ctx.Choose(
                ("direct", PropertyAttachment.Direct),
                ("via_type", PropertyAttachment.ViaType));

            if (mode == PropertyAttachment.ViaType)
            {
                var typeObj = occurrence.GetOrCreateType(ctx.Builder.Factory);
                typeObj.WithPropertySingle(psetName, propName, value);
            }
            else
            {
                occurrence.WithPropertySingle(psetName, propName, value);
            }

            return occurrence;
        }
    }
}
