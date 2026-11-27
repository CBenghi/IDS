using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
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

        public static int GenerateAll(DirectoryInfo testCasesFolder, IEnumerable<IIfcFixture> fixtures, bool expandVariations = false)
        {
            var generatedCount = 0;

            foreach (var fixture in fixtures.OrderBy(f => f.ModelId, StringComparer.Ordinal))
            {
                foreach (var schemaName in fixture.TargetSchemas)
                {
                    var schemaVersion = ParseSchema(schemaName);
                    var relBase = fixture.ModelId.Replace('/', Path.DirectorySeparatorChar);
                    CleanExistingOutputs(testCasesFolder, relBase, schemaName);

                    var selection = new List<int>();
                    IReadOnlyList<int> optionCounts;

                    do
                    {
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
                                    fn.AuthorName.Add("buildingSMART IDS Test Suite");
                                    fn.Organization.Add("buildingSMART International");
                                    fn.OriginatingSystem = "Xbim.Essentials FluentModelBuilder";
                                    fn.PreprocessorVersion = "Xbim.Ifc";
                                },
                                null);

                            var ctx = new FixtureBuildContext(fileBuilder, schemaVersion, selection, expandVariations);
                            fixture.Build(ctx);
                            optionCounts = ctx.DiscoveredOptionCounts;

                            var variationSegment = string.IsNullOrWhiteSpace(ctx.VariationId) ? "" : $".{ctx.VariationId}";
                            var outputPath = Path.Combine(testCasesFolder.FullName, $"{relBase}{variationSegment}.{schemaName}.ifc");
                            var dir = Path.GetDirectoryName(outputPath);
                            if (!string.IsNullOrEmpty(dir))
                                Directory.CreateDirectory(dir);

                            fileBuilder.AssertValid(ValidationFlags.Properties);
                            fileBuilder.Transaction?.Commit();

                            // Ensure deterministic portable header (no local machine path or wall-clock timestamp)
                            fileBuilder.Model.Header.FileName.Name = Path.GetFileName(outputPath);
                            fileBuilder.Model.Header.FileName.TimeStamp = StableTimestamp.ToString("yyyy-MM-ddTHH:mm:ss");

                            using (var ms = new MemoryStream())
                            {
                                fileBuilder.Model.SaveAsIfc(ms);
                                var content = Encoding.UTF8.GetString(ms.ToArray());
                                content = ctx.ApplyStep21Transforms(content);
                                File.WriteAllText(outputPath, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                            }

                            Console.WriteLine($"Generated: {fixture.ModelId}{variationSegment}.{schemaName}.ifc");
                            generatedCount++;
                        }
                        finally
                        {
                            fileBuilder.Discard();
                        }
                    } while (FixtureBuildContext.TryAdvance(selection, optionCounts));
                }
            }

            return generatedCount;
        }

        private static void CleanExistingOutputs(DirectoryInfo testCasesFolder, string relBase, string schemaName)
        {
            var exactPath = Path.Combine(testCasesFolder.FullName, $"{relBase}.{schemaName}.ifc");
            if (File.Exists(exactPath))
                File.Delete(exactPath);

            var dir = Path.GetDirectoryName(exactPath);
            var stem = Path.GetFileName(relBase);
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir))
                return;

            var prefix = $"{stem}.";
            var suffix = $".{schemaName}.ifc";
            foreach (var candidate in Directory.GetFiles(dir, $"{stem}.*.{schemaName}.ifc"))
            {
                var fileName = Path.GetFileName(candidate);
                if (!fileName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ||
                    !fileName.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                    continue;

                var variation = fileName.Substring(prefix.Length, fileName.Length - prefix.Length - suffix.Length);
                if (variation.Length > 0 && !variation.Contains('.'))
                    File.Delete(candidate);
            }
        }
    }
}
