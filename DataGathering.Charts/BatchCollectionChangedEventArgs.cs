// BatchCollectionChangedEventArgs.cs: Lightweight immutable event payload delivered when `BatchObservableCollection<T>`
// raises its `BatchChanged` event after a bulk add or reset.
// Think of it like a compact delivery receipt handed to the GPU chart renderer showing what kind of change happened
// (`Appended` vs. `Reset`) and listing only the newly added items.
// Fits in DataGathering.Charts as the event-argument type for `BatchObservableCollection<T>.BatchChanged`.
// C# keywords used: `public`, `readonly` (cannot mutate fields after construction), `record struct` (stack-friendly
// value type with auto-generated equality and read-only properties), generics (`&lt;T&gt;` / `<T>`), and `IReadOnlyList<T>`.

namespace DataGathering.Charts;

/// <summary>
/// Event payload delivered when <see cref="BatchObservableCollection{T}.BatchChanged"/> fires.
/// </summary>
/// <remarks>
/// In C#, a <c>readonly record struct</c> is a lightweight, immutable value type (no heap allocation)
/// with auto-generated constructor and read-only properties (<see cref="Kind"/> and <see cref="AddedItems"/>).
/// </remarks>
/// <typeparam name="T">The element type stored in the collection (a generic type parameter).</typeparam>
/// <param name="Kind">Whether items were simply appended at the end or the whole list was reset.</param>
/// <param name="AddedItems">A read-only view of the newly appended items (empty when <paramref name="Kind"/> is <see cref="BatchCollectionChangeKind.Reset"/>).</param>
public readonly record struct BatchCollectionChangedEventArgs<T>(
    BatchCollectionChangeKind Kind,
    IReadOnlyList<T> AddedItems);
