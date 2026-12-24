using Microsoft.Extensions.Logging;
using Renci.SshNet;
using Renci.SshNet.Common;
using mRemoteNG.Protocols.Abstractions;

namespace mRemoteNG.Protocols.Ssh;

/// <summary>
/// Shared connection logic for SSH shell and SFTP clients: resolves the username, builds the
/// authentication methods and connects with host key verification.
/// </summary>
internal sealed class SshConnector
{
    /// <summary>SSH.NET's per-operation timeout, which also bounds the key exchange. Tests shorten it.</summary>
    internal static TimeSpan OperationTimeout { get; set; } = TimeSpan.FromSeconds(30);

    private readonly IHostKeyVerifier _verifier;
    private readonly ISshUserPrompt _prompt;
    private readonly ILogger _logger;

    public SshConnector(IHostKeyVerifier verifier, ISshUserPrompt prompt, ILogger logger)
    {
        _verifier = verifier;
        _prompt = prompt;
        _logger = logger;
    }

    /// <summary>
    /// Connects a new client created by <paramref name="createClient"/>. The returned client is
    /// connected and authenticated; the caller owns it.
    /// </summary>
    /// <exception cref="HostKeyVerificationException">The host key was not trusted.</exception>
    /// <exception cref="InvalidOperationException">No username was configured or entered.</exception>
    public async Task<TClient> ConnectAsync<TClient>(
        ConnectionParameters parameters,
        Func<ConnectionInfo, TClient> createClient,
        CancellationToken ct)
        where TClient : BaseClient
    {
        // Behind a local tunnel port the host key belongs to (and the user knows) the real host.
        var (keyHost, keyPort) = SshExtras.GetDisplayEndpoint(parameters);
        var displayName = $"{keyHost}:{keyPort}";

        var username = parameters.Username;
        if (string.IsNullOrWhiteSpace(username))
        {
            username = await _prompt.PromptTextAsync(
                new SshTextPrompt(
                    "Username required",
                    $"No username is configured for {displayName}. Enter the user to log in as.",
                    IsSecret: false,
                    Watermark: "Username"),
                ct);
            if (string.IsNullOrWhiteSpace(username))
            {
                throw new InvalidOperationException(
                    $"No username is configured for {displayName}. Set a username on the connection.");
            }
            username = username.Trim();
        }

        var auth = await BuildAuthMethodsAsync(parameters, username, keyHost, ct);
        var proxy = GetProxy(parameters);

        // A user may take longer to inspect an unknown host key than SSH.NET's key-exchange timeout.
        // If the key was approved but the handshake timed out meanwhile, reconnect once; the approved
        // key is then trusted without asking again.
        for (int attempt = 1; ; attempt++)
        {
            var connectionInfo = proxy is { } p
                ? new ConnectionInfo(parameters.Hostname, parameters.Port, username, p.Type, p.Host, p.Port, p.Username, p.Password, [.. auth.Methods])
                : new ConnectionInfo(parameters.Hostname, parameters.Port, username, [.. auth.Methods]);
            connectionInfo.Timeout = GetInt(parameters, ConnectionParametersFactory.Keys.ConnectTimeoutSeconds) is > 0 and var timeout
                ? TimeSpan.FromSeconds(timeout)
                : OperationTimeout;
            PreferKnownHostKeyTypes(connectionInfo, keyHost, keyPort);
            if (SshExtras.IsTrue(parameters, SshExtras.Compression))
                PreferCompression(connectionInfo);

            var client = createClient(connectionInfo);
            HostKeyVerdict? verdict = null;
            client.HostKeyReceived += (_, e) =>
            {
                try
                {
                    var key = new HostKeyInfo(keyHost, keyPort, e.HostKey);
                    verdict = _verifier.Verify(key);
                }
                catch (Exception ex)
                {
                    verdict = HostKeyVerdict.Reject("Host key verification failed: " + ex.Message);
                }
                e.CanTrust = verdict.Value.IsTrusted;
            };

            try
            {
                using (ct.Register(client.Dispose))
                    await Task.Run(client.Connect, ct);
                if (GetInt(parameters, ConnectionParametersFactory.Keys.SshKeepAliveSeconds) is > 0 and var keepAlive)
                    client.KeepAliveInterval = TimeSpan.FromSeconds(keepAlive);
                _logger.LogDebug("SSH connected to {Host} ({Endpoint}): {Reason}", displayName, parameters.DisplayName, verdict?.Reason);
                return client;
            }
            catch (Exception ex)
            {
                client.Dispose();
                ct.ThrowIfCancellationRequested();

                if (verdict is { IsTrusted: false } rejected)
                    throw new HostKeyVerificationException(rejected.Reason, ex);
                if (ex is SshOperationTimeoutException && verdict is { IsTrusted: true } && attempt == 1)
                {
                    _logger.LogInformation("SSH handshake timed out while the host key was confirmed; retrying");
                    continue;
                }
                // None of the offered keys opened the door and no password was tried: ask for one, as ssh does.
                if (ex is SshAuthenticationException && !auth.AskedForPassword
                    && await AskPasswordAsync(username, keyHost, ct) is { Length: > 0 } password)
                {
                    auth = new AuthPlan([]);
                    AddPassword(auth, username, password);
                    continue;
                }
                throw;
            }
        }
    }

    private static int? GetInt(ConnectionParameters parameters, string key) =>
        parameters.Extras.TryGetValue(key, out var value)
        && int.TryParse(value, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var seconds)
            ? seconds
            : null;

    /// <summary>
    /// Restricts host key algorithms to plain keys (certificates are not verified) and moves
    /// algorithms for key types already in known_hosts to the front, as OpenSSH does, so that a
    /// known host does not suddenly present a different, unknown key type.
    /// </summary>
    private void PreferKnownHostKeyTypes(ConnectionInfo connectionInfo, string host, int port)
    {
        var known = _verifier.GetKnownKeyTypes(host, port);
        var algorithms = connectionInfo.HostKeyAlgorithms.ToList();
        connectionInfo.HostKeyAlgorithms.Clear();

        var plain = algorithms.Where(a => !a.Key.Contains("-cert-", StringComparison.Ordinal)).ToList();
        foreach (var algorithm in plain.Where(a => known.Contains(KeyTypeOf(a.Key))))
            connectionInfo.HostKeyAlgorithms.Add(algorithm.Key, algorithm.Value);
        foreach (var algorithm in plain.Where(a => !known.Contains(KeyTypeOf(a.Key))))
            connectionInfo.HostKeyAlgorithms.Add(algorithm.Key, algorithm.Value);
    }

    /// <summary>Asks for zlib compression first (SSH.NET's default prefers "none").</summary>
    internal static void PreferCompression(ConnectionInfo connectionInfo)
    {
        var algorithms = connectionInfo.CompressionAlgorithms.ToList();
        connectionInfo.CompressionAlgorithms.Clear();
        connectionInfo.CompressionAlgorithms.Add("zlib@openssh.com", () => new Renci.SshNet.Compression.ZlibOpenSsh());
        connectionInfo.CompressionAlgorithms.Add("zlib", () => new Renci.SshNet.Compression.Zlib());
        foreach (var algorithm in algorithms)
            connectionInfo.CompressionAlgorithms.TryAdd(algorithm.Key, algorithm.Value);
    }

    private readonly record struct ProxySettings(ProxyTypes Type, string Host, int Port, string? Username, string? Password);

    /// <summary>The HTTP/SOCKS proxy from <see cref="SshExtras"/>, or null for a direct connection.</summary>
    private static ProxySettings? GetProxy(ConnectionParameters parameters)
    {
        var extras = parameters.Extras;
        if (!extras.TryGetValue(SshExtras.ProxyType, out var type)
            || !extras.TryGetValue(SshExtras.ProxyHost, out var host)
            || string.IsNullOrWhiteSpace(host))
        {
            return null;
        }
        ProxyTypes? proxyType = type.ToLowerInvariant() switch
        {
            "socks4" => ProxyTypes.Socks4,
            "socks5" => ProxyTypes.Socks5,
            "http" => ProxyTypes.Http,
            _ => null,
        };
        if (proxyType is null)
            return null;
        var port = GetInt(parameters, SshExtras.ProxyPort) is > 0 and var p ? p : proxyType == ProxyTypes.Http ? 8080 : 1080;
        return new ProxySettings(
            proxyType.Value,
            host,
            port,
            extras.GetValueOrDefault(SshExtras.ProxyUsername) is { Length: > 0 } user ? user : null,
            extras.GetValueOrDefault(SshExtras.ProxyPassword) is { Length: > 0 } password ? password : null);
    }

    /// <summary>Maps a host key algorithm name to the key type stored in known_hosts.</summary>
    internal static string KeyTypeOf(string algorithm) =>
        algorithm is "rsa-sha2-256" or "rsa-sha2-512" ? "ssh-rsa" : algorithm;

    /// <summary>
    /// Servers end a login after about six failed tries (OpenSSH MaxAuthTries), and every offered key counts: with
    /// a password configured only this many agent keys go first.
    /// </summary>
    private const int MaxAgentKeysBeforePassword = 3;

    private const int PassphraseAttempts = 3;

    /// <summary>What <see cref="BuildAuthMethodsAsync"/> prepared.</summary>
    /// <param name="Methods">The methods, in the order to try them.</param>
    private sealed record AuthPlan(List<AuthenticationMethod> Methods)
    {
        /// <summary>A password was configured or the user was asked for one: do not ask again.</summary>
        public bool AskedForPassword { get; set; }
    }

    private async Task<AuthPlan> BuildAuthMethodsAsync(
        ConnectionParameters p, string username, string displayHost, CancellationToken ct)
    {
        var plan = new AuthPlan([]);

        // 1. The configured private key; without one the agent's keys, then the default keys in ~/.ssh/.
        var password = p.Password;
        var keys = await FindKeysAsync(p, hasPassword: !string.IsNullOrEmpty(password), ct);
        if (keys.Count > 0)
            plan.Methods.Add(new PrivateKeyAuthenticationMethod(username, [.. keys]));

        // 2. Password; ask for one when nothing else can authenticate.
        if (string.IsNullOrEmpty(password) && keys.Count == 0)
        {
            password = await AskPasswordAsync(username, displayHost, ct);
            plan.AskedForPassword = true;
        }
        AddPassword(plan, username, password);
        return plan;
    }

    /// <summary>Password and keyboard-interactive authentication with <paramref name="password"/> (may be empty).</summary>
    private void AddPassword(AuthPlan plan, string username, string? password)
    {
        if (!string.IsNullOrEmpty(password))
        {
            plan.AskedForPassword = true;
            plan.Methods.Add(new PasswordAuthenticationMethod(username, password));
        }

        // Keyboard-interactive: answer with the password, or ask the user (2FA/OTP prompts).
        var keyboard = new KeyboardInteractiveAuthenticationMethod(username);
        keyboard.AuthenticationPrompt += (_, e) =>
        {
            foreach (var prompt in e.Prompts)
            {
                if (!string.IsNullOrEmpty(password) && !prompt.IsEchoed)
                {
                    prompt.Response = password;
                    continue;
                }
                plan.AskedForPassword = true;
                prompt.Response = AskBlocking(new SshTextPrompt(
                    string.IsNullOrEmpty(e.Instruction) ? "Authentication" : e.Instruction,
                    prompt.Request,
                    IsSecret: !prompt.IsEchoed)) ?? string.Empty;
            }
        };
        plan.Methods.Add(keyboard);
    }

    private Task<string?> AskPasswordAsync(string username, string displayHost, CancellationToken ct) =>
        _prompt.PromptTextAsync(
            new SshTextPrompt(
                "Password required",
                $"Enter the password for {username}@{displayHost}.",
                IsSecret: true,
                Watermark: "Password"),
            ct);

    // Keyboard-interactive prompts are raised on SSH.NET's background thread during Connect().
    private string? AskBlocking(SshTextPrompt prompt) =>
        _prompt.PromptTextAsync(prompt).GetAwaiter().GetResult();

    // ── Private keys ──────────────────────────────────────────────────────

    private async Task<List<IPrivateKeySource>> FindKeysAsync(ConnectionParameters p, bool hasPassword, CancellationToken ct)
    {
        var agent = SshExtras.IsFalse(p, SshExtras.UseAgent) ? null
            : p.Extras.TryGetValue(SshExtras.IdentityAgent, out var address) && address.Length > 0 ? new SshAgentClient(address)
            : SshAgentClient.Find();
        var agentKeys = agent is null ? [] : await agent.GetKeysAsync(ct);

        var configuredPath = string.IsNullOrEmpty(p.PrivateKeyPath) ? null : ExpandHome(p.PrivateKeyPath);
        if (configuredPath is not null)
        {
            if (await LoadConfiguredKeyAsync(configuredPath, p.PrivateKeyPassphrase, agentKeys, ct) is { } configured)
                return [configured];
            _logger.LogWarning("Private key {Path} could not be loaded", configuredPath);
        }

        var keys = new List<IPrivateKeySource>(hasPassword ? agentKeys.Take(MaxAgentKeysBeforePassword) : agentKeys);
        string? encrypted = null;
        foreach (var path in DefaultKeyFiles())
        {
            if (IsHeldBy(agentKeys, path))
                continue;
            var key = LoadPrivateKey(path, p.PrivateKeyPassphrase, out var needsPassphrase);
            if (key is not null)
                keys.Add(key);
            else if (needsPassphrase)
                encrypted ??= path;
        }

        // Only an encrypted default key is left to log in with: ask for its passphrase, as ssh does.
        if (keys.Count == 0 && !hasPassword && encrypted is not null && encrypted != configuredPath
            && await UnlockAsync(encrypted, ct) is { } unlocked)
        {
            keys.Add(unlocked);
        }
        return keys;
    }

    private async Task<IPrivateKeySource?> LoadConfiguredKeyAsync(
        string path, string? passphrase, IReadOnlyList<SshAgentKey> agentKeys, CancellationToken ct)
    {
        var key = LoadPrivateKey(path, passphrase, out var needsPassphrase);
        if (key is not null || !needsPassphrase)
            return key;
        // The agent has it unlocked already.
        if (HeldBy(agentKeys, path) is { } held)
            return held;
        return await UnlockAsync(path, ct);
    }

    /// <summary>
    /// Passphrases entered for key files, for as long as the app runs: reconnecting and other hosts with the same key
    /// do not ask again. Never stored.
    /// </summary>
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> Passphrases = new();

    /// <summary>Asks for the passphrase of an encrypted key; null when cancelled or wrong three times.</summary>
    private async Task<PrivateKeyFile?> UnlockAsync(string path, CancellationToken ct)
    {
        if (Passphrases.TryGetValue(path, out var known) && LoadPrivateKey(path, known, out _) is { } unlocked)
            return unlocked;

        for (var attempt = 1; attempt <= PassphraseAttempts; attempt++)
        {
            var passphrase = await _prompt.PromptTextAsync(
                new SshTextPrompt(
                    "Passphrase required",
                    (attempt > 1 ? "That passphrase does not open the key. " : string.Empty)
                    + $"Enter the passphrase of the private key {path}.",
                    IsSecret: true,
                    Watermark: "Passphrase"),
                ct);
            if (string.IsNullOrEmpty(passphrase))
                return null;
            if (LoadPrivateKey(path, passphrase, out _) is not { } key)
                continue;
            Passphrases[path] = passphrase;
            return key;
        }
        return null;
    }

    private static string ExpandHome(string path) =>
        path == "~" || path.StartsWith("~/", StringComparison.Ordinal) || path.StartsWith("~\\", StringComparison.Ordinal)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), path[1..].TrimStart('/', '\\'))
            : path;

    /// <summary>id_ed25519, id_ecdsa and id_rsa in ~/.ssh/, when present.</summary>
    private static IEnumerable<string> DefaultKeyFiles()
    {
        var sshDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".ssh");
        return new[] { "id_ed25519", "id_ecdsa", "id_rsa" }
            .Select(name => Path.Combine(sshDir, name))
            .Where(File.Exists);
    }

    private static bool IsHeldBy(IReadOnlyList<SshAgentKey> agentKeys, string path) => HeldBy(agentKeys, path) is not null;

    /// <summary>The agent's copy of a key file, recognised by the public key next to it ("id_ed25519.pub").</summary>
    private static SshAgentKey? HeldBy(IReadOnlyList<SshAgentKey> agentKeys, string path)
    {
        if (agentKeys.Count == 0)
            return null;
        try
        {
            var fields = File.ReadLines(path + ".pub").FirstOrDefault()?.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (fields is not { Length: >= 2 })
                return null;
            var publicKey = Convert.FromBase64String(fields[1]);
            return agentKeys.FirstOrDefault(k => k.PublicKey.AsSpan().SequenceEqual(publicKey));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException)
        {
            return null;
        }
    }

    private PrivateKeyFile? LoadPrivateKey(string path, string? passphrase, out bool needsPassphrase)
    {
        needsPassphrase = false;
        if (!File.Exists(path))
            return null;
        try
        {
            return string.IsNullOrEmpty(passphrase) ? new PrivateKeyFile(path) : new PrivateKeyFile(path, passphrase);
        }
        catch (Exception ex)
        {
            // Encrypted (without or with the wrong passphrase), or an unsupported format.
            needsPassphrase = ex is SshPassPhraseNullOrEmptyException || !string.IsNullOrEmpty(passphrase);
            _logger.LogDebug(ex, "Private key {Path} not loaded", path);
            return null;
        }
    }
}
