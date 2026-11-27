using IfcGenerator.Core;
using IfcGenerator.XbimFluentExtensions;
using Xbim.Ifc4.Interfaces;

namespace IfcGenerator.VariantExtensions
{
    /// <summary>
    /// Variation-aware material helpers expanding direct (occurrence) vs inherited (via type)
    /// material assignment through FixtureBuildContext.
    /// </summary>
    public static class VariantMaterialExtensions
    {
        public static T WithVariantMaterial<T>(
            this T occurrence,
            FixtureBuildContext ctx,
            IIfcMaterialSelect material)
            where T : IIfcObject
        {
            var mode = ctx.Choose(
                ("direct", AttachmentMode.Direct),
                ("via_type", AttachmentMode.ViaType));

            IIfcDefinitionSelect target = mode == AttachmentMode.ViaType
                ? occurrence.GetOrCreateType(ctx.Builder.Factory)
                : occurrence;

            target.WithMaterial(material, ctx.Builder.Factory);
            return occurrence;
        }

        public static T WithVariantMaterial<T>(
            this T occurrence,
            FixtureBuildContext ctx,
            string name,
            string? category = null)
            where T : IIfcObject
        {
            var mode = ctx.Choose(
                ("direct", AttachmentMode.Direct),
                ("via_type", AttachmentMode.ViaType));

            IIfcDefinitionSelect target = mode == AttachmentMode.ViaType
                ? occurrence.GetOrCreateType(ctx.Builder.Factory)
                : occurrence;

            target.WithMaterial(name, ctx.Builder.Factory, category);
            return occurrence;
        }
    }
}
