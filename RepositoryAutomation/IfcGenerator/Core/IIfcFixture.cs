using System.Collections.Generic;
using Xbim.Common.Step21;
using Xbim.Ifc.Fluent;

namespace IfcGenerator.Core
{
    public interface IIfcFixture
    {
        /// <summary>
        /// Canonical model ID matching test-suite.json (e.g. "attribute/wall_name_foobar").
        /// </summary>
        string ModelId { get; }

        /// <summary>
        /// Target IFC schema identifiers (e.g. "IFC2X3", "IFC4", "IFC4X3_ADD2").
        /// </summary>
        IReadOnlyList<string> TargetSchemas { get; }

        /// <summary>
        /// Populates the model using Xbim.Ifc.Fluent.
        /// </summary>
        void Build(IModelFileBuilder builder, XbimSchemaVersion schema);
    }
}
