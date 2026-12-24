using Avalonia.Controls;
using Avalonia.Styling;
using mRemoteNG.Avalonia.Views.Dialogs;
using mRemoteNG.Core.Localization;
using mRemoteNG.Core.Settings;
using mRemoteNG.Protocols.Ssh;
using mRemoteNG.Protocols.Ssh.Terminal;

namespace mRemoteNG.Avalonia.Services;

/// <summary>Applies Options ▸ Terminal to every terminal (<see cref="TerminalOptions.Current"/>).</summary>
public static class TerminalSettings
{
    private const int PastePreviewLines = 8;
    private const int PastePreviewWidth = 100;

    /// <summary>The terminal options for <paramref name="settings"/>; "follow the theme" resolves with <paramref name="darkTheme"/>.</summary>
    public static TerminalOptions ToOptions(AppSettings settings, bool darkTheme) => new()
    {
        FontFamily = settings.TerminalFontFamily.Trim(),
        FontSize = settings.TerminalFontSize,
        Scheme = ResolveScheme(settings.TerminalColorScheme, darkTheme),
        ScrollbackLines = settings.TerminalScrollbackLines,
        CursorShape = settings.TerminalCursorShape,
        CursorBlink = settings.TerminalCursorBlink,
        CopyOnSelect = settings.TerminalCopyOnSelect,
        RightClick = settings.TerminalRightClick,
        ConfirmMultiLinePaste = settings.TerminalConfirmMultiLinePaste,
        VisualBell = settings.TerminalVisualBell,
        AllowClipboardWrite = settings.TerminalAllowClipboardWrite,
    };

    /// <summary>The scheme with this name; the theme's own for an empty or unknown name.</summary>
    public static TerminalColorScheme ResolveScheme(string? name, bool darkTheme) =>
        TerminalColorScheme.Find(name) ?? (darkTheme ? TerminalColorScheme.Dark : TerminalColorScheme.Light);

    public static void Apply(AppSettings settings) =>
        TerminalOptions.Current = ToOptions(settings, ThemeService.Instance.EffectiveVariant != ThemeVariant.Light);

    /// <summary>The start of a pasted text, for the question: a few lines, each cut to a readable width.</summary>
    public static string PastePreview(string text)
    {
        var lines = text.TrimEnd('\n').Split('\n');
        var shown = lines.Take(PastePreviewLines)
            .Select(line => line.Length > PastePreviewWidth ? line[..PastePreviewWidth] + "…" : line);
        var preview = string.Join('\n', shown);
        return lines.Length > PastePreviewLines ? preview + "\n…" : preview;
    }

    /// <summary>Asks before several lines are pasted into a program that would run each of them.</summary>
    public static async Task<bool> ConfirmPasteAsync(TerminalView terminal, string text)
    {
        if (TopLevel.GetTopLevel(terminal) is not Window owner)
            return true;
        var lines = text.TrimEnd('\n').Split('\n').Length;
        return await MessageDialog.ConfirmAsync(owner, Localizer.Get("TerminalPasteTitle"),
            Localizer.Format("TerminalPasteQuestionFormat", lines) + "\n\n" + PastePreview(text),
            Localizer.Get("TerminalPasteConfirm"), Localizer.Get("_Cancel"));
    }
}
