// BatchCollectionChangeKind.cs: Enumeration describing whether a bulk collection update merely appended items
// to the end or invalidated earlier positions (requiring a full reset).
// Think of it like a warehouse status tag: either "Appended" (new boxes stacked at the back, existing ones untouched)
// or "Reset" (the shelf was cleared or rearranged, so re-scan everything).
// Fits in DataGathering.Charts alongside `BatchObservableCollection<T>` and `BatchCollectionChangedEventArgs<T>` so
// the GPU chart uploader knows when it can fast-append new vertices instead of re-uploading the whole series.
// C# keywords used: `public` (accessible everywhere) and `enum` (a fixed set of named integer constants).

namespace DataGathering.Charts;

/// <summary>
/// Describes how a <see cref="BatchObservableCollection{T}"/> changed in a single batch operation.
/// </summary>
/// <remarks>
/// In C#, an <c>enum</c> defines a fixed set of named constants so listeners can distinguish append-only updates
/// from full resets without magic numbers or booleans.
/// </remarks>
public enum BatchCollectionChangeKind
{
    /// <summary>New items were added to the end of the collection without altering earlier items.</summary>
    Appended,

    /// <summary>The collection was cleared, replaced, inserted into the middle, reordered, or had items removed.</summary>
    Reset
}
