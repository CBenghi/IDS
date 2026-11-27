using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xbim.Common.Enumerations;
using Xbim.Common.Step21;
using Xbim.Ifc;
using Xbim.Ifc.Fluent;

namespace IfcGenerator.Core
{
    public static class FixtureRunner
    {
        private static readonly Guid StableSeed = new("11111111-2222-3333-4444-555555555555");
        private static readonly DateTime StableTimestamp = new(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        private static readonly XbimEditorCredentials DefaultEditor = new()
        {
            ApplicationDevelopersName = "buildingSMART International",
            ApplicationFullName = "IDS Test Suite Generator",
            ApplicationIdentifier = "IDS-TestSuite-Generator",
            ApplicationVersion = "1.0",
            EditorsFamilyName = "TestSuite",
            EditorsGivenName = "IDS",
            EditorsOrganisationName = "buildingSMART"
        };

        public static XbimSchemaVersion ParseSchema(string schema) => schema switch
        {
            "IFC2X3" => XbimSchemaVersion.Ifc2X3,
            "IFC4" => XbimSchemaVersion.Ifc4,
            "IFC4X3_ADD2" => XbimSchemaVersion.Ifc4x3,
            _ => throw new ArgumentException($"Unsupported IFC schema '{schema}'.", nameof(schema))
        };

        public static int GenerateAll(DirectoryInfo testCasesFolder, IEnumerable<IIfcFixture> fixtures)
        {
            var generatedCount = 0;

            foreach (var fixture in fixtures.OrderBy(f => f.ModelId, StringComparer.Ordinal))
            {
                foreach (var schemaName in fixture.TargetSchemas)
                {
                    var schemaVersion = ParseSchema(schemaName);
                    var relBase = fixture.ModelId.Replace('/', Path.DirectorySeparatorChar);
                    var outputPath = Path.Combine(testCasesFolder.FullName, $"{relBase}.{schemaName}.ifc");
                    var dir = Path.GetDirectoryName(outputPath);
                    if (!string.IsNullOrEmpty(dir))
                        Directory.CreateDirectory(dir);

                    // Create a fresh FluentModelBuilder per file so stable GUIDs are deterministic per file
                    var fluent = new FluentModelBuilder()
                        .AssignEditor(DefaultEditor)
                        .UseStableGuids(StableSeed)
                        .UseStableDateTime(StableTimestamp);

                    var fileBuilder = fluent.CreateModel(schemaVersion);
                    try
                    {
                        fileBuilder.SetOwnerHistory(DefaultEditor);
                        fileBuilder.SetHeaders(
                            fn =>
                            {
                                fn.Name = Path.GetFileName(outputPath);
                                fn.AuthorName.Add("buildingSMART IDS Test Suite");
                                fn.Organization.Add("buildingSMART International");
                                fn.OriginatingSystem = "Xbim.Essentials FluentModelBuilder";
                                fn.PreprocessorVersion = "Xbim.Ifc";
                            },
                            null);

                        fixture.Build(fileBuilder, schemaVersion);
                        fileBuilder.AssertValid(ValidationFlags.Properties);
                        fileBuilder.Transaction?.Commit();

                        // Ensure deterministic portable header (no local machine path or wall-clock timestamp)
                        fileBuilder.Model.Header.FileName.Name = Path.GetFileName(outputPath);
                        fileBuilder.Model.Header.FileName.TimeStamp = StableTimestamp.ToString("yyyy-MM-ddTHH:mm:ss");

                        using (var fs = File.Create(outputPath))
                        {
                            fileBuilder.Model.SaveAsIfc(fs);
                        }
                        Console.WriteLine($"Generated: {fixture.ModelId}.{schemaName}.ifc");
                        generatedCount++;
                    }
                    finally
                    {
                        fileBuilder.Discard();
                    }
                }
            }

            return generatedCount;
        }
    }
}
