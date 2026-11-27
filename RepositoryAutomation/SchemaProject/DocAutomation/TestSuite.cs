using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace SchemaProject.DocAutomation
{
    public class TestSuite
    {
        private static readonly HashSet<string> ValidOutcomes = new(StringComparer.Ordinal)
        {
            "pass",
            "fail",
            "not_applicable",
            "invalid_ids"
        };

        private static readonly HashSet<string> ValidSchemas = new(StringComparer.Ordinal)
        {
            "IFC2X3",
            "IFC4",
            "IFC4X3_ADD2"
        };

        private static readonly Regex FileSchemaRegex = new(@"FILE_SCHEMA\s*\(\('([^']+)'\)\)", RegexOptions.Compiled);

        [JsonPropertyName("version")]
        public string Version { get; set; } = "";

        [JsonPropertyName("models")]
        public Dictionary<string, IfcModelEntry> Models { get; set; } = new();

        [JsonPropertyName("tests")]
        public List<TestCaseEntry> Tests { get; set; } = new();

        public static TestSuite? Load(string testSuitePath)
        {
            var json = File.ReadAllText(testSuitePath);
            return JsonSerializer.Deserialize<TestSuite>(json, new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true
            });
        }

        public static IEnumerable<(string Schema, string FullPath)> ResolveModelFiles(DirectoryInfo testCasesFolder, IfcModelEntry model)
        {
            var baseFullPath = Path.GetFullPath(Path.Combine(testCasesFolder.FullName, model.Path.Replace('/', Path.DirectorySeparatorChar)));
            if (string.Equals(model.Source, "static", StringComparison.OrdinalIgnoreCase))
            {
                yield return (model.Schemas.FirstOrDefault() ?? "", baseFullPath);
                yield break;
            }

            var dir = Path.GetDirectoryName(baseFullPath) ?? testCasesFolder.FullName;
            var stem = Path.GetFileNameWithoutExtension(baseFullPath);
            var ext = Path.GetExtension(baseFullPath);
            foreach (var schema in model.Schemas)
            {
                var exactPath = Path.Combine(dir, $"{stem}.{schema}{ext}");
                var foundAny = false;

                if (File.Exists(exactPath))
                {
                    yield return (schema, exactPath);
                    foundAny = true;
                }

                if (Directory.Exists(dir))
                {
                    // Discover filesystem variations: <stem>.<variation>.<schema>.ifc (single dot-free variation segment)
                    var suffix = $".{schema}{ext}";
                    var prefix = $"{stem}.";
                    foreach (var candidate in Directory.GetFiles(dir, $"{stem}.*.{schema}{ext}").OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
                    {
                        var fileName = Path.GetFileName(candidate);
                        if (!fileName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ||
                            !fileName.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                            continue;

                        var variation = fileName.Substring(prefix.Length, fileName.Length - prefix.Length - suffix.Length);
                        if (variation.Length > 0 && !variation.Contains('.'))
                        {
                            yield return (schema, Path.GetFullPath(candidate));
                            foundAny = true;
                        }
                    }
                }

                // If neither exact nor varied file exists, yield expected path so validation reports it as missing
                if (!foundAny)
                {
                    yield return (schema, exactPath);
                }
            }
        }

        public static string? ReadIfcFileSchema(string ifcFullPath)
        {
            foreach (var line in File.ReadLines(ifcFullPath))
            {
                var match = FileSchemaRegex.Match(line);
                if (match.Success)
                    return match.Groups[1].Value;
                if (line.TrimStart().StartsWith("DATA;", StringComparison.OrdinalIgnoreCase))
                    break;
            }
            return null;
        }

        public static TestSuiteValidationResult Validate(DirectoryInfo testCasesFolder)
        {
            var result = new TestSuiteValidationResult();
            var suitePath = Path.Combine(testCasesFolder.FullName, "test-suite.json");
            if (!File.Exists(suitePath))
            {
                result.Errors.Add($"Test suite file not found: {suitePath}");
                return result;
            }

            TestSuite? suite;
            try
            {
                suite = Load(suitePath);
            }
            catch (Exception ex)
            {
                result.Errors.Add($"Failed to parse test-suite.json: {ex.Message}");
                return result;
            }

            if (suite is null)
            {
                result.Errors.Add("test-suite.json deserialized to null.");
                return result;
            }

            var referencedIdsFullPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var referencedIfcFullPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var referencedModels = new HashSet<string>(StringComparer.Ordinal);
            var seenTestIds = new HashSet<string>(StringComparer.Ordinal);

            // Validate models
            foreach (var (modelId, model) in suite.Models)
            {
                if (model.Source is not ("static" or "generated"))
                    result.Errors.Add($"Model '{modelId}' has invalid source '{model.Source}'.");

                if (string.IsNullOrWhiteSpace(model.Path))
                    result.Errors.Add($"Model '{modelId}' has an empty path.");

                if (model.Schemas.Count == 0)
                    result.Errors.Add($"Model '{modelId}' declares no schemas.");

                foreach (var schema in model.Schemas)
                {
                    if (!ValidSchemas.Contains(schema))
                        result.Errors.Add($"Model '{modelId}' declares unsupported schema '{schema}'.");
                }
            }

            // Validate tests
            foreach (var test in suite.Tests)
            {
                if (string.IsNullOrWhiteSpace(test.Id))
                {
                    result.Errors.Add("A test entry has an empty id.");
                    continue;
                }

                if (!seenTestIds.Add(test.Id))
                    result.Errors.Add($"Duplicate test id: '{test.Id}'.");

                // Validate IDS reference
                if (string.IsNullOrWhiteSpace(test.Ids))
                {
                    result.Errors.Add($"Test '{test.Id}' has an empty ids path.");
                }
                else
                {
                    var idsFullPath = Path.GetFullPath(Path.Combine(testCasesFolder.FullName, test.Ids.Replace('/', Path.DirectorySeparatorChar)));
                    referencedIdsFullPaths.Add(idsFullPath);
                    if (!File.Exists(idsFullPath))
                        result.Errors.Add($"Test '{test.Id}' references missing IDS file: {test.Ids}");
                }

                // Validate IFC model reference
                IfcModelEntry? model = null;
                if (string.IsNullOrWhiteSpace(test.Ifc) || !suite.Models.TryGetValue(test.Ifc, out model))
                {
                    result.Errors.Add($"Test '{test.Id}' references unknown IFC model: '{test.Ifc}'.");
                }
                else
                {
                    referencedModels.Add(test.Ifc);
                }

                // Validate outcomes
                if (test.Outcomes.Count == 0)
                {
                    result.Errors.Add($"Test '{test.Id}' must declare at least one outcome.");
                    continue;
                }

                var hasDefaultOutcome = false;
                var explicitSchemas = new HashSet<string>(StringComparer.Ordinal);
                foreach (var outcome in test.Outcomes)
                {
                    if (string.IsNullOrWhiteSpace(outcome.Expected) || !ValidOutcomes.Contains(outcome.Expected))
                        result.Errors.Add($"Test '{test.Id}' has invalid expected outcome '{outcome.Expected}'.");

                    if (string.IsNullOrWhiteSpace(outcome.IfcSchema))
                    {
                        if (hasDefaultOutcome)
                            result.Errors.Add($"Test '{test.Id}' has multiple default (schema-less) outcomes.");
                        hasDefaultOutcome = true;
                    }
                    else
                    {
                        if (!ValidSchemas.Contains(outcome.IfcSchema))
                            result.Errors.Add($"Test '{test.Id}' outcome has unsupported ifcSchema '{outcome.IfcSchema}'.");
                        if (!explicitSchemas.Add(outcome.IfcSchema))
                            result.Errors.Add($"Test '{test.Id}' has duplicate outcome for ifcSchema '{outcome.IfcSchema}'.");
                    }
                }

                if (model is not null && !hasDefaultOutcome)
                {
                    foreach (var schema in model.Schemas)
                    {
                        if (!explicitSchemas.Contains(schema))
                            result.Errors.Add($"Test '{test.Id}' has no outcome covering model schema '{schema}'.");
                    }
                }
            }

            // Validate concrete IFC files and STEP FILE_SCHEMA headers for all models
            foreach (var (modelId, model) in suite.Models)
            {
                var isCoveredByTest = referencedModels.Contains(modelId);
                if (!isCoveredByTest)
                    result.Errors.Add($"Unreferenced model in test-suite.json (not covered by any test): '{modelId}'.");

                foreach (var (declaredSchema, fullPath) in ResolveModelFiles(testCasesFolder, model))
                {
                    if (isCoveredByTest)
                        referencedIfcFullPaths.Add(fullPath);

                    if (!File.Exists(fullPath))
                    {
                        result.Errors.Add($"Model '{modelId}' ({declaredSchema}) references missing IFC file: {fullPath}");
                        continue;
                    }

                    var actualSchema = ReadIfcFileSchema(fullPath);
                    if (actualSchema is null)
                    {
                        result.Errors.Add($"Model '{modelId}' IFC file has no readable FILE_SCHEMA header: {fullPath}");
                    }
                    else if (!string.Equals(actualSchema, declaredSchema, StringComparison.Ordinal))
                    {
                        result.Errors.Add($"Model '{modelId}' schema mismatch: test-suite.json declares '{declaredSchema}', IFC header has '{actualSchema}' ({fullPath}).");
                    }
                }
            }

            // Error for every .ids and .ifc file on disk not covered by any test in test-suite.json
            var unreferencedIds = testCasesFolder.GetFiles("*.ids", SearchOption.AllDirectories)
                .Select(f => Path.GetFullPath(f.FullName))
                .Where(p => !referencedIdsFullPaths.Contains(p))
                .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
                .ToList();

            var unreferencedIfc = testCasesFolder.GetFiles("*.ifc", SearchOption.AllDirectories)
                .Select(f => Path.GetFullPath(f.FullName))
                .Where(p => !referencedIfcFullPaths.Contains(p))
                .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
                .ToList();

            foreach (var idsPath in unreferencedIds)
            {
                var relPath = Path.GetRelativePath(testCasesFolder.FullName, idsPath).Replace('\\', '/');
                result.Errors.Add($"IDS file not covered by any test in test-suite.json: {relPath}");
            }

            foreach (var ifcPath in unreferencedIfc)
            {
                var relPath = Path.GetRelativePath(testCasesFolder.FullName, ifcPath).Replace('\\', '/');
                result.Errors.Add($"IFC file not covered by any test in test-suite.json: {relPath}");
            }

            result.TestCount = suite.Tests.Count;
            result.ModelCount = suite.Models.Count;
            result.ReferencedIdsCount = referencedIdsFullPaths.Count;
            result.UnreferencedIdsCount = unreferencedIds.Count;
            result.UnreferencedIfcCount = unreferencedIfc.Count;

            return result;
        }
    }

    public class IfcModelEntry
    {
        [JsonPropertyName("source")]
        public string Source { get; set; } = "static";

        [JsonPropertyName("path")]
        public string Path { get; set; } = "";

        [JsonPropertyName("schemas")]
        public List<string> Schemas { get; set; } = new();
    }

    public class TestCaseEntry
    {
        [JsonPropertyName("id")]
        public string Id { get; set; } = "";

        [JsonPropertyName("ids")]
        public string Ids { get; set; } = "";

        [JsonPropertyName("ifc")]
        public string Ifc { get; set; } = "";

        [JsonPropertyName("description")]
        public string? Description { get; set; }

        [JsonPropertyName("outcomes")]
        public List<TestOutcomeEntry> Outcomes { get; set; } = new();
    }

    public class TestOutcomeEntry
    {
        [JsonPropertyName("ifcSchema")]
        public string? IfcSchema { get; set; }

        [JsonPropertyName("expected")]
        public string Expected { get; set; } = "";

        [JsonPropertyName("description")]
        public string? Description { get; set; }
    }

    public class TestSuiteValidationResult
    {
        public int TestCount { get; set; }
        public int ModelCount { get; set; }
        public int ReferencedIdsCount { get; set; }
        public int UnreferencedIdsCount { get; set; }
        public int UnreferencedIfcCount { get; set; }
        public List<string> Errors { get; } = new();
        public List<string> Warnings { get; } = new();
        public bool IsValid => Errors.Count == 0;
    }
}
