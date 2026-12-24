using mRemoteNG.Core.Connection.Protocol;

namespace mRemoteNG.Avalonia.ViewModels;

/// <summary>
/// The addresses quick connect opened, most recent first, as they can be typed again
/// ("ssh://root@web-01:2222"). Passwords are never part of it. Persisted in the settings, one per line.
/// </summary>
public sealed class QuickConnectHistory
{
    public const int Capacity = 15;

    private readonly List<string> _addresses = [];

    public event EventHandler? Changed;

    public IReadOnlyList<string> Addresses => _addresses;

    /// <summary>The address of a quick connect in a form <see cref="MainWindowViewModel.ParseQuickConnectInput"/> reads back.</summary>
    public static string Format(string host, ProtocolType protocol, string? username)
    {
        host = host.Trim();
        // Web addresses are complete already; a scheme quick connect does not know would be read as part of the host.
        if (host.Contains("://", StringComparison.Ordinal) || !MainWindowViewModel.TryGetQuickConnectScheme(protocol, out var scheme))
            return host;
        return string.IsNullOrWhiteSpace(username) ? $"{scheme}://{host}" : $"{scheme}://{username.Trim()}@{host}";
    }

    public void Add(string address)
    {
        if (string.IsNullOrWhiteSpace(address) || address.IndexOfAny(['\n', '\r']) >= 0
            || _addresses.Count > 0 && _addresses[0] == address)
        {
            return;
        }
        _addresses.RemoveAll(a => string.Equals(a, address, StringComparison.OrdinalIgnoreCase));
        _addresses.Insert(0, address);
        if (_addresses.Count > Capacity)
            _addresses.RemoveRange(Capacity, _addresses.Count - Capacity);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Clear()
    {
        if (_addresses.Count == 0)
            return;
        _addresses.Clear();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public string Serialize() => string.Join('\n', _addresses);

    public void Load(string? serialized)
    {
        _addresses.Clear();
        foreach (var address in (serialized ?? string.Empty).Split(['\n', '\r'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (_addresses.Count < Capacity && !_addresses.Contains(address, StringComparer.OrdinalIgnoreCase))
                _addresses.Add(address);
        }
    }
}
