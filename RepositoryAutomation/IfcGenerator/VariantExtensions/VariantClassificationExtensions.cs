using IfcGenerator.Core;
using IfcGenerator.XbimFluentExtensions;
using Xbim.Ifc4.Interfaces;

namespace IfcGenerator.VariantExtensions
{
    /// <summary>
    /// Variation-aware classification helpers expanding direct (occurrence) vs inherited (via type)
    /// classification assignment through FixtureBuildContext.
    /// </summary>
    public static class VariantClassificationExtensions
    {
        public static T WithVariantClassification<T>(
            this T occurrence,
            FixtureBuildContext ctx,
            IIfcClassificationSelect classification)
            where T : IIfcObject
        {
            var mode = ctx.Choose(
                ("direct", AttachmentMode.Direct),
                ("via_type", AttachmentMode.ViaType));

            IIfcDefinitionSelect target = mode == AttachmentMode.ViaType
                ? occurrence.GetOrCreateType(ctx.Builder.Factory)
                : occurrence;

            target.WithClassification(classification, ctx.Builder.Factory);
            return occurrence;
        }
    }
}
