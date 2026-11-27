using System;
using System.Collections.Generic;
using Xbim.Common.Step21;
using Xbim.Ifc.Fluent;

namespace IfcGenerator.Core
{
    /// <summary>
    /// Tracks choice points hit during fixture construction so FixtureRunner can
    /// automatically expand all Cartesian modeling variations without manual enumeration.
    /// </summary>
    public sealed class FixtureBuildContext
    {
        private readonly IReadOnlyList<int> _selectedIndices;
        private readonly bool _expandVariations;
        private readonly List<int> _discoveredOptionCounts = new();
        private readonly List<string> _chosenLabels = new();
        private int _cursor;

        public FixtureBuildContext(
            IModelFileBuilder builder,
            XbimSchemaVersion schema,
            IReadOnlyList<int> selectedIndices,
            bool expandVariations = false)
        {
            Builder = builder ?? throw new ArgumentNullException(nameof(builder));
            Schema = schema;
            _selectedIndices = selectedIndices ?? throw new ArgumentNullException(nameof(selectedIndices));
            _expandVariations = expandVariations;
        }

        public IModelFileBuilder Builder { get; }
        public XbimSchemaVersion Schema { get; }
        public IReadOnlyList<int> DiscoveredOptionCounts => _discoveredOptionCounts;

        /// <summary>
        /// Combined variation label (e.g. "direct", "via_type", "direct_via_type"),
        /// or null when no choice points were hit or variation expansion is disabled.
        /// </summary>
        public string? VariationId => _chosenLabels.Count == 0 ? null : string.Join("_", _chosenLabels);

        /// <summary>
        /// Declares a modeling choice point and returns the option selected for the current pass.
        /// When variation expansion is disabled, always returns the primary (first) option without recording a variation label.
        /// </summary>
        public T Choose<T>(params (string Label, T Value)[] options)
        {
            if (options is null || options.Length == 0)
                throw new ArgumentException("At least one option must be provided.", nameof(options));

            if (!_expandVariations)
                return options[0].Value;

            var choiceIdx = _cursor++;
            _discoveredOptionCounts.Add(options.Length);

            var selectedIdx = choiceIdx < _selectedIndices.Count ? _selectedIndices[choiceIdx] : 0;
            if (selectedIdx < 0 || selectedIdx >= options.Length)
                throw new InvalidOperationException($"Choice index {selectedIdx} out of range for choice point {choiceIdx} (count {options.Length}).");

            _chosenLabels.Add(options[selectedIdx].Label);
            return options[selectedIdx].Value;
        }

        /// <summary>
        /// Advances the selection vector to the next Cartesian combination (odometer order).
        /// Returns false when all combinations have been exhausted.
        /// </summary>
        public static bool TryAdvance(List<int> selection, IReadOnlyList<int> optionCounts)
        {
            if (optionCounts.Count == 0)
                return false;

            while (selection.Count < optionCounts.Count)
                selection.Add(0);

            for (int i = optionCounts.Count - 1; i >= 0; i--)
            {
                selection[i]++;
                if (selection[i] < optionCounts[i])
                    return true;
                selection[i] = 0;
            }

            return false;
        }
    }
}
