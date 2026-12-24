using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using Microsoft.Extensions.Logging;
using mRemoteNG.Avalonia.Views.Dialogs;
using mRemoteNG.Core.Localization;

namespace mRemoteNG.Avalonia.Services;

/// <summary>
/// An exception nobody caught on the UI thread (legacy FrmUnhandledException): it is logged and shown, and the app
/// carries on, so that one faulty dialog does not take every open session with it.
/// </summary>
public sealed class UnexpectedErrorHandler(IClassicDesktopStyleApplicationLifetime desktop, ILogger logger)
{
    /// <summary>Errors in quick succession mean the app cannot recover (e.g. every frame fails): let it end.</summary>
    private const int MaxErrorsPerMinute = 10;

    private readonly Queue<DateTime> _recent = new();
    private bool _dialogOpen;

    public void Attach() => Dispatcher.UIThread.UnhandledException += (_, e) => e.Handled = Handle(e.Exception);

    /// <summary>Reports <paramref name="exception"/>; false when the app should end instead.</summary>
    internal bool Handle(Exception exception)
    {
        logger.LogError(exception, "Unhandled exception on the UI thread");
        if (exception is OutOfMemoryException)
            return false;

        var now = DateTime.UtcNow;
        _recent.Enqueue(now);
        while (_recent.Count > 0 && now - _recent.Peek() > TimeSpan.FromMinutes(1))
            _recent.Dequeue();
        if (_recent.Count > MaxErrorsPerMinute)
            return false;

        if (!_dialogOpen && desktop.MainWindow is { IsVisible: true })
            Dispatcher.UIThread.Post(() => _ = ShowAsync(exception));
        return true;
    }

    private async Task ShowAsync(Exception exception)
    {
        if (_dialogOpen || desktop.MainWindow is not { IsVisible: true } owner)
            return;
        _dialogOpen = true;
        try
        {
            var answer = await new MessageDialog(Localizer.Get("UnexpectedErrorTitle"),
                Localizer.Format("UnhandledErrorFormat", $"{exception.GetType().Name}: {exception.Message}"),
                new MessageDialogButton(Localizer.Get("CopyDetails"), "copy"),
                new MessageDialogButton(Localizer.Get("KeepRunning"), "ok", IsDefault: true, IsCancel: true)).ShowDialog<string?>(owner);
            if (answer == "copy" && owner.Clipboard is { } clipboard)
                await clipboard.SetTextAsync(exception.ToString());
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Could not show the error dialog");
        }
        finally
        {
            _dialogOpen = false;
        }
    }
}
