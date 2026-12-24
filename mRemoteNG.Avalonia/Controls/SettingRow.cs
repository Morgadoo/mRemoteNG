using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Metadata;

namespace mRemoteNG.Avalonia.Controls;

/// <summary>
/// One settings row (docs/design-system.md §6 Cards and settings): <see cref="Header"/> (13, TextPrimary) and an
/// optional <see cref="Description"/> (<c>caption</c>) on the left, the control (<see cref="ContentControl.Content"/>)
/// on the right. Class <c>stacked</c> puts a wide control under the text. Rows inside a
/// <c>Border.settings</c> card are separated by dividers. Template: Themes/Dialogs.axaml.
/// <code>&lt;ctl:SettingRow Header="{l:Tr Theme}" Description="…"&gt;&lt;ComboBox …/&gt;&lt;/ctl:SettingRow&gt;</code>
/// </summary>
/// <remarks>
/// In a narrow window (<c>:narrow</c>) the text gets the room the control does not need, and any control wider
/// than a switch moves below the text (<c>:wrapped</c>).
/// </remarks>
[PseudoClasses(":narrow", ":wrapped")]
public class SettingRow : ContentControl
{
    public static readonly StyledProperty<string?> HeaderProperty =
        AvaloniaProperty.Register<SettingRow, string?>(nameof(Header));

    public static readonly StyledProperty<string?> DescriptionProperty =
        AvaloniaProperty.Register<SettingRow, string?>(nameof(Description));

    public static readonly DirectProperty<SettingRow, bool> HasDescriptionProperty =
        AvaloniaProperty.RegisterDirect<SettingRow, bool>(nameof(HasDescription), r => r.HasDescription);

    /// <summary>Rows less wide than this are <c>:narrow</c>.</summary>
    public const double NarrowWidth = 460;

    private bool _hasDescription;

    public string? Header
    {
        get => GetValue(HeaderProperty);
        set => SetValue(HeaderProperty, value);
    }

    public string? Description
    {
        get => GetValue(DescriptionProperty);
        set => SetValue(DescriptionProperty, value);
    }

    public bool HasDescription
    {
        get => _hasDescription;
        private set => SetAndRaise(HasDescriptionProperty, ref _hasDescription, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == DescriptionProperty)
            HasDescription = !string.IsNullOrWhiteSpace(Description);
        else if (change.Property == BoundsProperty || change.Property == ContentProperty)
            UpdateWidthClasses();
    }

    private void UpdateWidthClasses()
    {
        var narrow = Bounds.Width is > 0 and < NarrowWidth;
        PseudoClasses.Set(":narrow", narrow);
        PseudoClasses.Set(":wrapped", narrow && Content is not CheckBox);
    }
}
