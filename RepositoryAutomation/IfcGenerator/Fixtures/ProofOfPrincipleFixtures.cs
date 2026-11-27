using System.Collections.Generic;
using IfcGenerator.Core;
using IfcGenerator.VariantExtensions;
using IfcGenerator.XbimFluentExtensions;
using Xbim.Ifc.Fluent;
using Xbim.Ifc4.MeasureResource;

namespace IfcGenerator.Fixtures
{
    /// <summary>
    /// Proof-of-principle fixtures validating multi-schema fluent generation
    /// across IFC2X3, IFC4, and IFC4X3_ADD2, with automatic choice-point variation expansion.
    /// </summary>
    public static class ProofOfPrincipleFixtures
    {
        private static readonly string[] AllSchemas = { "IFC2X3", "IFC4", "IFC4X3_ADD2" };

        public static IEnumerable<IIfcFixture> GetAll()
        {
            yield return new WallNameFoobarFixture();
            yield return new WallLabelFooBarFixture();
            yield return new WallNameWaldoFixture();
        }

        private sealed class WallNameFoobarFixture : IIfcFixture
        {
            public string ModelId => "attribute/wall_name_foobar";
            public IReadOnlyList<string> TargetSchemas => AllSchemas;

            public void Build(FixtureBuildContext ctx)
            {
                ctx.Builder.CreateEntities((factory, model) =>
                {
                    var storey = model.CreateMinimalSpatialStructure();
                    factory.Wall(w => w.Name = "Foobar")
                        .ContainedIn(storey, factory);
                });
            }
        }

        private sealed class WallLabelFooBarFixture : IIfcFixture
        {
            public string ModelId => "property/wall_label_foo_bar";
            public IReadOnlyList<string> TargetSchemas => AllSchemas;

            public void Build(FixtureBuildContext ctx)
            {
                ctx.Builder.CreateEntities((factory, model) =>
                {
                    var storey = model.CreateMinimalSpatialStructure();
                    factory.Wall(w => w.Name = "Test Wall")
                        .ContainedIn(storey, factory)
                        .WithVariantPropertySingle(ctx, "Foo_Bar", "Foo", new IfcLabel("Bar"));
                });
            }
        }

        private sealed class WallNameWaldoFixture : IIfcFixture
        {
            public string ModelId => "ids/wall_name_waldo";
            public IReadOnlyList<string> TargetSchemas => AllSchemas;

            public void Build(FixtureBuildContext ctx)
            {
                ctx.Builder.CreateEntities((factory, model) =>
                {
                    var storey = model.CreateMinimalSpatialStructure();
                    factory.Wall(w => w.Name = "Waldo")
                        .ContainedIn(storey, factory);
                });
            }
        }
    }
}
