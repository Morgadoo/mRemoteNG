using Avalonia.Media;
using mRemoteNG.Avalonia.Services;
using mRemoteNG.Core.Localization;
using mRemoteNG.Core.Settings;
using mRemoteNG.Protocols.Ssh.Terminal;
using ReactiveUI;

namespace mRemoteNG.Avalonia.ViewModels;

/// <summary>A colour scheme in the list; <paramref name="name"/> is empty for "follow the theme".</summary>
public sealed class TerminalSchemeChoice(string name, string displayName, TerminalColorScheme scheme)
{
    /// <summary>The colours shown as samples: red, green, yellow, blue, magenta, cyan.</summary>
    private static readonly int[] SampleIndexes = [1, 2, 3, 4, 5, 6];

    public string Name { get; } = name;
    public string DisplayName { get; } = displayName;
    public IBrush Background { get; } = Brush(scheme.Background);
    public IBrush Foreground { get; } = Brush(scheme.Foreground);
    public IBrush Cursor { get; } = Brush(scheme.Cursor);
    public IBrush Selection { get; } = Brush(scheme.Selection);
    public IReadOnlyList<IBrush> Samples { get; } = SampleIndexes.Select(i => Brush(scheme.FromIndex(i))).ToList();

    public IBrush Green => Samples[1];
    public IBrush Blue => Samples[3];
    public IBrush Yellow => Samples[2];
    public IBrush Red => Samples[0];

    public override string ToString() => DisplayName;

    private static IBrush Brush(uint rgb) => new SolidColorBrush(Color.FromUInt32(0xFF000000 | rgb)).ToImmutable();
}

/// <summary>Options ▸ Terminal: how SSH, Telnet, rlogin, raw and local terminals look and behave.</summary>
public sealed class TerminalSettingsViewModel : SettingsPageViewModel
{
    public TerminalSettingsViewModel(AppSettings working) : base(working)
    {
        var dark = ThemeService.Instance.EffectiveVariant != global::Avalonia.Styling.ThemeVariant.Light;
        Schemes =
        [
            new(TerminalColorScheme.FollowTheme, Localizer.Get("TerminalSchemeFollowTheme"),
                TerminalSettings.ResolveScheme(TerminalColorScheme.FollowTheme, dark)),
            .. TerminalColorScheme.All.Select(s => new TerminalSchemeChoice(s.Name, s.Name, s)),
        ];
    }

    public IReadOnlyList<TerminalSchemeChoice> Schemes { get; }

    public TerminalSchemeChoice SelectedScheme
    {
        get => Schemes.FirstOrDefault(s => string.Equals(s.Name, Working.TerminalColorScheme, StringComparison.OrdinalIgnoreCase)) ?? Schemes[0];
        set
        {
            if (value is not null)
                Set(Working.TerminalColorScheme, value.Name, v => Working.TerminalColorScheme = v);
        }
    }

    public string FontFamily
    {
        get => Working.TerminalFontFamily;
        set
        {
            Set(Working.TerminalFontFamily, value?.Trim() ?? string.Empty, v => Working.TerminalFontFamily = v);
            this.RaisePropertyChanged(nameof(PreviewFontFamily));
        }
    }

    public FontFamily PreviewFontFamily => new(
        FontFamily.Length == 0 ? TerminalOptions.DefaultFontFamily : FontFamily + ", " + TerminalOptions.DefaultFontFamily);

    public decimal MinFontSize => (decimal)AppSettings.MinTerminalFontSize;
    public decimal MaxFontSize => (decimal)AppSettings.MaxTerminalFontSize;

    public decimal? FontSize
    {
        get => (decimal)Working.TerminalFontSize;
        set
        {
            if (value is null) return;
            Set(Working.TerminalFontSize, (double)value.Value, v => Working.TerminalFontSize = v);
        }
    }

    public IReadOnlyList<Choice<TerminalCursorShape>> CursorShapes { get; } =
    [
        new(TerminalCursorShape.Block, Localizer.Get("TerminalCursorBlock")),
        new(TerminalCursorShape.Underline, Localizer.Get("TerminalCursorUnderline")),
        new(TerminalCursorShape.Bar, Localizer.Get("TerminalCursorBar")),
    ];

    public Choice<TerminalCursorShape> SelectedCursorShape
    {
        get => CursorShapes.First(c => c.Value == Working.TerminalCursorShape);
        set
        {
            if (value is not null)
                Set(Working.TerminalCursorShape, value.Value, v => Working.TerminalCursorShape = v);
        }
    }

    public bool CursorBlink
    {
        get => Working.TerminalCursorBlink;
        set => Set(Working.TerminalCursorBlink, value, v => Working.TerminalCursorBlink = v);
    }

    public decimal MaxScrollback => AppSettings.MaxTerminalScrollback;

    public decimal? ScrollbackLines
    {
        get => Working.TerminalScrollbackLines;
        set
        {
            if (value is null) return;
            Set(Working.TerminalScrollbackLines, (int)Math.Clamp(Math.Round(value.Value), 0, AppSettings.MaxTerminalScrollback),
                v => Working.TerminalScrollbackLines = v);
        }
    }

    public IReadOnlyList<Choice<TerminalRightClick>> RightClickChoices { get; } =
    [
        new(TerminalRightClick.Menu, Localizer.Get("TerminalRightClickMenu")),
        new(TerminalRightClick.CopyOrPaste, Localizer.Get("TerminalRightClickCopyOrPaste")),
    ];

    public Choice<TerminalRightClick> SelectedRightClick
    {
        get => RightClickChoices.First(c => c.Value == Working.TerminalRightClick);
        set
        {
            if (value is not null)
                Set(Working.TerminalRightClick, value.Value, v => Working.TerminalRightClick = v);
        }
    }

    public bool CopyOnSelect
    {
        get => Working.TerminalCopyOnSelect;
        set => Set(Working.TerminalCopyOnSelect, value, v => Working.TerminalCopyOnSelect = v);
    }

    public bool ConfirmMultiLinePaste
    {
        get => Working.TerminalConfirmMultiLinePaste;
        set => Set(Working.TerminalConfirmMultiLinePaste, value, v => Working.TerminalConfirmMultiLinePaste = v);
    }

    public bool VisualBell
    {
        get => Working.TerminalVisualBell;
        set => Set(Working.TerminalVisualBell, value, v => Working.TerminalVisualBell = v);
    }

    public bool AllowClipboardWrite
    {
        get => Working.TerminalAllowClipboardWrite;
        set => Set(Working.TerminalAllowClipboardWrite, value, v => Working.TerminalAllowClipboardWrite = v);
    }
}
