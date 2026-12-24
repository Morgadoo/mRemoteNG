using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using mRemoteNG.Avalonia.Views.Dialogs;
using mRemoteNG.Core.Config;
using mRemoteNG.Core.Localization;
using mRemoteNG.Core.Settings;

namespace mRemoteNG.Avalonia.Services;

/// <summary>
/// Implements the "Confirm closing connections" option
/// (<see cref="AppSettings.ConfirmCloseConnection"/>).
/// </summary>
public sealed class CloseConfirmationService(AppSettingsService settings)
{
    /// <summary>True when exiting with <paramref name="openConnections"/> open connections needs confirmation.</summary>
    public bool ShouldConfirmExit(int openConnections) =>
        openConnections > 0 && settings.Current.ConfirmCloseConnection != ConfirmCloseEnum.Never;

    /// <summary>True when closing <paramref name="connections"/> connections at once needs (one) confirmation.</summary>
    public bool ShouldConfirmCloseMany(int connections) =>
        connections > 1 && settings.Current.ConfirmCloseConnection == ConfirmCloseEnum.Multiple || connections > 0 && ShouldConfirmCloseConnection;

    /// <summary>True when closing a single connection tab needs confirmation.</summary>
    public bool ShouldConfirmCloseConnection => settings.Current.ConfirmCloseConnection == ConfirmCloseEnum.All;

    /// <summary>Asks before exiting when required; returns true when the app may exit.</summary>
    public async Task<bool> ConfirmExitAsync(Window owner, int openConnections)
    {
        if (!ShouldConfirmExit(openConnections))
            return true;

        return await AskAsync(owner, Localizer.Get("ExitMRemoteNG"),
            openConnections == 1
                ? Localizer.Get("ConfirmExitOneConnection")
                : Localizer.Format("ConfirmExitConnectionsFormat", openConnections),
            Localizer.Get("Exit"), ConfirmCloseEnum.Never);
    }

    /// <summary>
    /// Asks before closing one connection when required; returns true when it may be closed.
    /// Uses the main window as owner when <paramref name="owner"/> is null.
    /// </summary>
    public async Task<bool> ConfirmCloseConnectionAsync(string connectionName, Window? owner = null)
    {
        if (!ShouldConfirmCloseConnection)
            return true;

        return await AskAsync(owner, Localizer.Get("CloseConnectionTitle"),
            Localizer.Format("ConfirmCloseConnectionFormat", connectionName), Localizer.Get("_Close"), ConfirmCloseEnum.Multiple);
    }

    /// <summary>
    /// Asks once before closing <paramref name="connections"/> connections together (close others, to the right,
    /// all) when required; returns true when they may be closed.
    /// </summary>
    /// <param name="question">The question; "Close N connections?" when null.</param>
    public async Task<bool> ConfirmCloseManyAsync(int connections, string? question = null, Window? owner = null)
    {
        if (!ShouldConfirmCloseMany(connections))
            return true;

        return await AskAsync(owner, Localizer.Get("CloseConnectionsTitle"),
            question ?? Localizer.Format("ConfirmCloseManyFormat", connections), Localizer.Get("_Close"), ConfirmCloseEnum.Exit);
    }

    /// <param name="whenNotAgain">The setting "Don't ask again" steps down to, so that only this kind of question goes away.</param>
    private async Task<bool> AskAsync(Window? owner, string title, string message, string confirm, ConfirmCloseEnum whenNotAgain)
    {
        owner ??= (global::Avalonia.Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow;
        if (owner is null || !owner.IsVisible)
            return true;

        var dialog = new MessageDialog(title, message,
            new MessageDialogButton(Localizer.Get("_Cancel"), "no", IsCancel: true),
            new MessageDialogButton(confirm, "yes", IsDefault: true))
        {
            CheckBoxText = Localizer.Get("DontAskAgain"),
        };
        var confirmed = await dialog.ShowDialog<string?>(owner) == "yes";
        if (confirmed && dialog.IsChecked)
            settings.Update(s => s.ConfirmCloseConnection = whenNotAgain);
        return confirmed;
    }
}
