// ============================================================================
// File: GlossaryTerm.cs
// Role in WPF MVVM Architecture:
//   Defines the GlossaryTerm record representing a single searchable entry
//   in the Help Center's BLE & EnOcean technical glossary (such as "ESP3",
//   "0x03DA", or "EEP"). Think of it like an index card with a title,
//   category badge, one-line summary, full explanation, and real example.
// C# keywords used:
//   - "public sealed record": an immutable, non-inheritable reference type
//     whose constructor parameters automatically become read-only properties
//     with built-in value equality.
// ============================================================================

namespace DataGathering.WPF.ViewModels;

/// <summary>
/// Immutable data record representing one entry in the searchable technical glossary.
/// </summary>
/// <remarks>
/// A C# <c>record</c> automatically generates a primary constructor, read-only init properties,
/// value-based equality, and a friendly <c>ToString()</c> output.
/// </remarks>
/// <param name="Term">The short term or acronym (e.g. "ESP3", "0x03DA").</param>
/// <param name="Category">Topic category badge (e.g. "BLE Telemetry", "EnOcean Radio").</param>
/// <param name="Summary">One-line plain-English definition.</param>
/// <param name="Details">Longer technical explanation.</param>
/// <param name="Example">Concrete example showing where the term appears in practice.</param>
public sealed record GlossaryTerm(
    string Term,
    string Category,
    string Summary,
    string Details,
    string Example);
