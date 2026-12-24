using mRemoteNG.Core.Settings;
using mRemoteNG.Platform.Security;
using mRemoteNG.Protocols.Abstractions;
using mRemoteNG.Protocols.Ssh;

namespace mRemoteNG.Avalonia.Services;

/// <summary>
/// Connection defaults from the Options window (Connections page), expressed for the
/// cross-platform protocol layer. Read from <see cref="AppSettingsService.Current"/> at connect time.
/// </summary>
public static class ConnectionSettingsDefaults
{
    /// <summary>Extras key carrying the connect timeout in seconds.</summary>
    public const string ConnectTimeoutSecondsKey = ConnectionParametersFactory.Keys.ConnectTimeoutSeconds;

    /// <summary>Extras key carrying the SSH keep-alive interval in seconds ("0" = disabled).</summary>
    public const string SshKeepAliveSecondsKey = ConnectionParametersFactory.Keys.SshKeepAliveSeconds;

    /// <summary>The configured default port for <paramref name="protocol"/>, or null when it has none.</summary>
    public static int? GetDefaultPort(this AppSettings settings, ProtocolType protocol) => protocol switch
    {
        ProtocolType.Ssh or ProtocolType.SshSftp => settings.SshPort,
        ProtocolType.Telnet => settings.TelnetPort,
        ProtocolType.Rlogin => settings.RloginPort,
        ProtocolType.Rdp => settings.RdpPort,
        ProtocolType.Vnc => settings.VncPort,
        ProtocolType.Http => settings.HttpPort,
        ProtocolType.Https => settings.HttpsPort,
        _ => null,
    };

    /// <summary>
    /// Returns parameters with the global defaults filled in where the connection left them empty:
    /// port (when 0), username, SSH private key, plus the connect timeout and SSH keep-alive as extras.
    /// SSH and RDP connections also get the default password, RDP the default domain (legacy EmptyCredentials).
    /// </summary>
    /// <param name="crypto">Decrypts the default password; without it none is filled in.</param>
    public static ConnectionParameters WithDefaults(this AppSettings settings, ConnectionParameters parameters,
        ICryptoProvider? crypto = null)
    {
        ArgumentNullException.ThrowIfNull(parameters);

        var isSsh = parameters.Protocol is ProtocolType.Ssh or ProtocolType.SshSftp;
        var extras = new Dictionary<string, string>(parameters.Extras);
        extras.TryAdd(ConnectTimeoutSecondsKey, settings.ConnectTimeoutSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture));
        if (isSsh)
        {
            var keepAlive = settings.SshKeepAliveEnabled ? settings.SshKeepAliveIntervalSeconds : 0;
            if (!settings.SshUseAgent)
                extras.TryAdd(SshExtras.UseAgent, "false");
            extras.TryAdd(SshKeepAliveSecondsKey, keepAlive.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        // One-off "connect without credentials" must stay without them.
        var fill = !parameters.Extras.ContainsKey(ConnectionParametersFactory.Keys.NoCredentials);
        var useLogon = settings.EmptyCredentials == EmptyCredentialSource.CurrentUser;
        var isRdp = parameters.Protocol == ProtocolType.Rdp;
        var username = parameters.Username;
        var password = parameters.Password;
        var domain = parameters.Domain;
        if (fill)
        {
            // The default password belongs to the default user: another user's connection asks for its own.
            var usesDefaultUser = string.IsNullOrEmpty(username)
                                  || string.Equals(username, settings.DefaultUsername, StringComparison.Ordinal);
            if (string.IsNullOrEmpty(username))
            {
                if (useLogon)
                    username = Environment.UserName;
                else if (settings.DefaultUsername.Length > 0)
                    username = settings.DefaultUsername;
            }
            if (isRdp && string.IsNullOrEmpty(domain))
            {
                if (useLogon && OperatingSystem.IsWindows())
                    domain = Environment.UserDomainName;
                else if (!useLogon && settings.DefaultDomain.Length > 0)
                    domain = settings.DefaultDomain;
            }
            if (!useLogon && usesDefaultUser && (isSsh || isRdp) && string.IsNullOrEmpty(password)
                && crypto is not null && settings.DefaultPasswordProtected.Length > 0
                && StorageRuntime.UnprotectPassword(crypto, settings.DefaultPasswordProtected) is { Length: > 0 } defaultPassword)
            {
                password = defaultPassword;
            }
        }

        return new ConnectionParameters
        {
            Hostname = parameters.Hostname,
            Port = parameters.Port > 0 ? parameters.Port : settings.GetDefaultPort(parameters.Protocol) ?? parameters.Port,
            Protocol = parameters.Protocol,
            Username = username,
            Password = password,
            Domain = domain,
            PrivateKeyPath = isSsh && string.IsNullOrEmpty(parameters.PrivateKeyPath) && settings.SshPrivateKeyPath.Length > 0
                ? settings.SshPrivateKeyPath
                : parameters.PrivateKeyPath,
            PrivateKeyPassphrase = parameters.PrivateKeyPassphrase,
            Extras = extras,
        };
    }
}
