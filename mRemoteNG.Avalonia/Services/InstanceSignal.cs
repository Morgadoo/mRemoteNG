using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;

namespace mRemoteNG.Avalonia.Services;

/// <summary>
/// Lets a second launch bring the running instance to the front (legacy single-instance behaviour). The running
/// instance listens on a named pipe only the same user can open; the name follows the settings directory, so a
/// portable copy does not raise the installed one.
/// </summary>
public sealed class InstanceSignal : IDisposable
{
    private const byte ShowCommand = 1;

    private readonly CancellationTokenSource _stop = new();

    internal static string PipeName(string directory) =>
        "mRemoteNG-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(directory))))[..16];

    /// <summary>Calls <paramref name="show"/> (on a background thread) whenever another launch asks for the window.</summary>
    public void Listen(string directory, Action show) => _ = ListenAsync(PipeName(directory), show, _stop.Token);

    private static async Task ListenAsync(string name, Action show, CancellationToken ct)
    {
        var buffer = new byte[1];
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await using var pipe = new NamedPipeServerStream(name, PipeDirection.In, 1, PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(ct).ConfigureAwait(false);
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(2));
                if (await pipe.ReadAsync(buffer, timeout.Token).ConfigureAwait(false) == 1 && buffer[0] == ShowCommand)
                    show();
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch (OperationCanceledException)
            {
                // A client that connected and said nothing.
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // The name is taken (an instance without the lock) or pipes are unavailable: raising is a courtesy.
                await Task.Delay(TimeSpan.FromSeconds(5), ct).ContinueWith(_ => { }, TaskScheduler.Default).ConfigureAwait(false);
            }
        }
    }

    /// <summary>Asks the running instance to show its window; false when it does not answer.</summary>
    public static bool RequestShow(string directory)
    {
        try
        {
            using var pipe = new NamedPipeClientStream(".", PipeName(directory), PipeDirection.Out, PipeOptions.CurrentUserOnly);
            pipe.Connect(1500);
            pipe.WriteByte(ShowCommand);
            pipe.Flush();
            return true;
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public void Dispose()
    {
        _stop.Cancel();
        _stop.Dispose();
    }
}
