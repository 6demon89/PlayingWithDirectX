// ============================================================================
// File: CommandParameterInputViewModel.cs
// Role in WPF MVVM Architecture:
//   Defines CommandParameterInputViewModel, representing one dynamically
//   generated parameter input field (either a text/hex box or an enum dropdown)
//   inside the JSON-driven Protocol Command Builder of the Transmit Studio.
// C# keywords used:
//   - "public sealed partial class": visible to XAML, non-inheritable, and
//     combined with CommunityToolkit.Mvvm generated property notifications.
//   - "ObservableObject": base class raising PropertyChanged events for WPF.
//   - "[ObservableProperty]": generates ValueText and SelectedOption properties
//     along with "partial void On...Changed" hooks.
//   - "partial void": hook methods implemented here that the source generator
//     automatically calls whenever the generated property setter runs.
// ============================================================================

using CommunityToolkit.Mvvm.ComponentModel;
using UARTLib.Protocols;

namespace DataGathering.WPF.ViewModels;

/// <summary>
/// ViewModel for a single dynamically generated parameter input control in the protocol command builder.
/// </summary>
/// <remarks>
/// Supports both free-form text/hex entry and fixed enum dropdown options, synchronizing changes back
/// to the parent ViewModel via the provided <see cref="Action"/> callback.
/// </remarks>
public sealed partial class CommandParameterInputViewModel : ObservableObject
{
    // Callback invoked whenever ValueText changes so the parent ViewModel can re-encode hex parameters.
    private readonly Action _onChanged;

    /// <summary>Parameter display name from the JSON protocol definition.</summary>
    public string Name { get; }
    /// <summary>Tooltip or help text describing what the parameter controls.</summary>
    public string Description { get; }
    /// <summary>Target packet section where this parameter is placed (for example, <c>"Parameters"</c> or <c>"OptionalData"</c>).</summary>
    public string Target { get; }
    /// <summary>Expected data type string (e.g., <c>"uint8"</c>, <c>"hex"</c>, <c>"enum"</c>).</summary>
    public string Type { get; }
    /// <summary>Optional fixed byte length for encoding this parameter, or <c>null</c> if variable-length.</summary>
    public int? ByteLength { get; }
    /// <summary>Key/label pairs for dropdown options if the parameter defines discrete choices.</summary>
    public IReadOnlyList<KeyValuePair<string, string>> Options { get; }
    /// <summary>Returns <c>true</c> when this parameter should render as a dropdown selector rather than a text box.</summary>
    public bool IsEnum => Options.Count > 0;

    /// <summary>Current user-entered or selected value text (backing field for <c>ValueText</c>).</summary>
    [ObservableProperty] private string _valueText;
    /// <summary>Currently selected dropdown option when <see cref="IsEnum"/> is <c>true</c> (backing field for <c>SelectedOption</c>).</summary>
    [ObservableProperty] private KeyValuePair<string, string>? _selectedOption;

    /// <summary>
    /// Creates a parameter editor ViewModel from a JSON <see cref="CommandParameterDefinition"/>.
    /// </summary>
    /// <param name="def">Schema metadata describing the parameter's name, type, options, and default value.</param>
    /// <param name="onChanged">Delegate invoked whenever the parameter's value changes.</param>
    public CommandParameterInputViewModel(CommandParameterDefinition def, Action onChanged)
    {
        // Save the change callback and copy immutable metadata from the definition.
        _onChanged = onChanged;
        Name = def.Name;
        Description = def.Description;
        Target = def.Target;
        Type = def.Type;
        ByteLength = def.ByteLength;
        // Convert nullable Options dictionary/collection into a safe read-only list (empty array if null).
        Options = def.Options is not null
            ? def.Options.ToList()
            : Array.Empty<KeyValuePair<string, string>>();
        // Use the null-coalescing operator (??) so a null DefaultValue becomes an empty string.
        _valueText = def.DefaultValue ?? string.Empty;

        // If this parameter has discrete dropdown options, pre-select the matching default (or the first item).
        if (Options.Count > 0)
        {
            var match = Options.FirstOrDefault(o => string.Equals(o.Key, _valueText, StringComparison.OrdinalIgnoreCase));
            _selectedOption = string.IsNullOrEmpty(match.Key) ? Options[0] : match;
            if (string.IsNullOrEmpty(_valueText))
                _valueText = _selectedOption.Value.Key;
        }
    }

    /// <summary>
    /// Partial hook auto-called by CommunityToolkit.Mvvm when <see cref="SelectedOption"/> changes.
    /// </summary>
    /// <param name="value">Newly selected dropdown key/label pair, or <c>null</c>.</param>
    partial void OnSelectedOptionChanged(KeyValuePair<string, string>? value)
    {
        // Keep ValueText synchronized with the selected dropdown option's key.
        if (value.HasValue && !string.Equals(ValueText, value.Value.Key, StringComparison.OrdinalIgnoreCase))
            ValueText = value.Value.Key;
    }

    /// <summary>
    /// Partial hook auto-called when <see cref="ValueText"/> changes; notifies the parent ViewModel to rebuild hex bytes.
    /// </summary>
    /// <param name="value">Updated parameter value string.</param>
    partial void OnValueTextChanged(string value) => _onChanged();
}
