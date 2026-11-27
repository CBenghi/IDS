using System;
using System.Linq;
using Xbim.Ifc4.Interfaces;

namespace IfcGenerator.XbimFluentExtensions
{
    /// <summary>
    /// General-purpose relationship fluent extensions aligned with Xbim.Ifc.Fluent.
    /// </summary>
    public static class RelationshipExtensions
    {
        /// <summary>
        /// Assigns a type object to an occurrence via IfcRelDefinesByType.
        /// </summary>
        public static T WithType<T>(this T occurrence, IIfcTypeObject typeObject, EntityCreator factory)
            where T : IIfcObject
        {
            if (occurrence is null) throw new ArgumentNullException(nameof(occurrence));
            if (typeObject is null) throw new ArgumentNullException(nameof(typeObject));
            if (factory is null) throw new ArgumentNullException(nameof(factory));

            factory.RelDefinesByType(rel =>
            {
                rel.RelatingType = typeObject;
                rel.RelatedObjects.Add(occurrence);
            });
            return occurrence;
        }

        /// <summary>
        /// Returns the existing defining type object for an occurrence, or creates and links
        /// a matching schema-valid type object (e.g. IfcWall -> IfcWallType).
        /// </summary>
        public static IIfcTypeObject GetOrCreateType(this IIfcObject occurrence, EntityCreator factory)
        {
            if (occurrence is null) throw new ArgumentNullException(nameof(occurrence));
            if (factory is null) throw new ArgumentNullException(nameof(factory));

            var existing = occurrence.IsTypedBy.FirstOrDefault()?.RelatingType;
            if (existing is not null)
                return existing;

            var typeName = string.IsNullOrWhiteSpace(occurrence.Name) ? "Default Type" : $"{occurrence.Name} Type";
            IIfcTypeObject created = occurrence switch
            {
                IIfcWall => factory.WallType(t => { t.Name = typeName; t.PredefinedType = IfcWallTypeEnum.STANDARD; }),
                IIfcSlab => factory.SlabType(t => { t.Name = typeName; t.PredefinedType = IfcSlabTypeEnum.FLOOR; }),
                IIfcBeam => factory.BeamType(t => { t.Name = typeName; t.PredefinedType = IfcBeamTypeEnum.BEAM; }),
                IIfcColumn => factory.ColumnType(t => { t.Name = typeName; t.PredefinedType = IfcColumnTypeEnum.COLUMN; }),
                _ => throw new NotSupportedException($"Automatic type creation is not yet mapped for {occurrence.GetType().Name}.")
            };

            occurrence.WithType(created, factory);
            return created;
        }
    }
}
