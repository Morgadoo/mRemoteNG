using System.Buffers.Binary;
using System.IO.Pipes;
using System.Net.Sockets;
using System.Text;
using Renci.SshNet;
using Renci.SshNet.Common;
using Renci.SshNet.Security;

namespace mRemoteNG.Protocols.Ssh;

/// <summary>
/// A running SSH agent (OpenSSH's ssh-agent, gpg-agent, 1Password, KeePassXC…): lists its keys and has it sign with
/// them, so encrypted keys and hardware keys work without this app seeing the private key. Reached through
/// SSH_AUTH_SOCK on Linux and macOS and the OpenSSH agent's named pipe on Windows.
/// </summary>
/// <remarks>Protocol: draft-ietf-sshm-ssh-agent.</remarks>
internal sealed class SshAgentClient
{
    private const byte RequestIdentities = 11;
    private const byte IdentitiesAnswer = 12;
    private const byte SignRequest = 13;
    private const byte SignResponse = 14;
    private const uint FlagRsaSha512 = 4;
    private const int MaxMessageLength = 256 * 1024;
    private const string WindowsPipe = "openssh-ssh-agent";

    /// <summary>An agent answers a list at once, but may ask its user before it signs.</summary>
    private static readonly TimeSpan ListTimeout = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan SignTimeout = TimeSpan.FromMinutes(1);

    private readonly string _address;

    internal SshAgentClient(string address) => _address = address;

    /// <summary>The user's agent, or null when none is configured.</summary>
    public static SshAgentClient? Find()
    {
        var socket = Environment.GetEnvironmentVariable("SSH_AUTH_SOCK");
        if (OperatingSystem.IsWindows())
        {
            const string prefix = @"\\.\pipe\";
            return new SshAgentClient(socket?.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) == true
                ? socket[prefix.Length..]
                : WindowsPipe);
        }
        return !string.IsNullOrEmpty(socket) && File.Exists(socket) ? new SshAgentClient(socket) : null;
    }

    /// <summary>The agent's keys; empty when it is not running, locked or holds none.</summary>
    public async Task<IReadOnlyList<SshAgentKey>> GetKeysAsync(CancellationToken ct = default)
    {
        byte[] answer;
        try
        {
            answer = await SendAsync([RequestIdentities], ListTimeout, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or SocketException or TimeoutException or UnauthorizedAccessException)
        {
            return [];
        }
        if (answer.Length == 0 || answer[0] != IdentitiesAnswer)
            return [];

        var keys = new List<SshAgentKey>();
        try
        {
            var reader = new Reader(answer.AsMemory(1));
            var count = reader.ReadUInt32();
            for (uint i = 0; i < count; i++)
            {
                var blob = reader.ReadString().ToArray();
                var comment = Encoding.UTF8.GetString(reader.ReadString().Span);
                keys.Add(new SshAgentKey(this, blob, comment));
            }
        }
        catch (InvalidDataException)
        {
            // Use what was understood.
        }
        return keys;
    }

    internal byte[] Sign(byte[] publicKey, byte[] data, bool rsaSha512)
    {
        var request = new byte[1 + 4 + publicKey.Length + 4 + data.Length + 4];
        request[0] = SignRequest;
        var rest = WriteString(request.AsSpan(1), publicKey);
        rest = WriteString(rest, data);
        BinaryPrimitives.WriteUInt32BigEndian(rest, rsaSha512 ? FlagRsaSha512 : 0);

        // SSH.NET signs on its own thread, synchronously.
        var answer = Task.Run(() => SendAsync(request, SignTimeout, CancellationToken.None)).GetAwaiter().GetResult();
        if (answer.Length == 0 || answer[0] != SignResponse)
            throw new SshAuthenticationException("The SSH agent refused to sign with the key.");
        return new Reader(answer.AsMemory(1)).ReadString().ToArray();
    }

    private async Task<byte[]> SendAsync(byte[] message, TimeSpan timeout, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(timeout);
        try
        {
            await using var stream = await OpenAsync(limit.Token).ConfigureAwait(false);
            var frame = new byte[4 + message.Length];
            WriteString(frame, message);
            await stream.WriteAsync(frame, limit.Token).ConfigureAwait(false);
            await stream.FlushAsync(limit.Token).ConfigureAwait(false);

            var header = new byte[4];
            await stream.ReadExactlyAsync(header, limit.Token).ConfigureAwait(false);
            var length = BinaryPrimitives.ReadUInt32BigEndian(header);
            if (length > MaxMessageLength)
                throw new IOException("The SSH agent sent an oversized answer.");
            var answer = new byte[length];
            await stream.ReadExactlyAsync(answer, limit.Token).ConfigureAwait(false);
            return answer;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException("The SSH agent did not answer.");
        }
    }

    private async Task<Stream> OpenAsync(CancellationToken ct)
    {
        if (OperatingSystem.IsWindows())
        {
            var pipe = new NamedPipeClientStream(".", _address, PipeDirection.InOut, PipeOptions.Asynchronous);
            try
            {
                // 0: do not wait for a pipe that does not exist (the agent service is off by default).
                await pipe.ConnectAsync(0, ct).ConfigureAwait(false);
                return pipe;
            }
            catch
            {
                await pipe.DisposeAsync().ConfigureAwait(false);
                throw;
            }
        }

        var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        try
        {
            await socket.ConnectAsync(new UnixDomainSocketEndPoint(_address), ct).ConfigureAwait(false);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    private static Span<byte> WriteString(Span<byte> target, ReadOnlySpan<byte> value)
    {
        BinaryPrimitives.WriteUInt32BigEndian(target, (uint)value.Length);
        value.CopyTo(target[4..]);
        return target[(4 + value.Length)..];
    }

    private sealed class Reader(ReadOnlyMemory<byte> data)
    {
        private ReadOnlyMemory<byte> _rest = data;

        public uint ReadUInt32()
        {
            if (_rest.Length < 4)
                throw new InvalidDataException();
            var value = BinaryPrimitives.ReadUInt32BigEndian(_rest.Span);
            _rest = _rest[4..];
            return value;
        }

        public ReadOnlyMemory<byte> ReadString()
        {
            var length = ReadUInt32();
            if (length > _rest.Length)
                throw new InvalidDataException();
            var value = _rest[..(int)length];
            _rest = _rest[(int)length..];
            return value;
        }
    }
}

/// <summary>A key held by an SSH agent, usable as an SSH.NET private key.</summary>
internal sealed class SshAgentKey : IPrivateKeySource
{
    public SshAgentKey(SshAgentClient agent, byte[] publicKey, string comment)
    {
        PublicKey = publicKey;
        Comment = comment;
        KeyType = ReadKeyType(publicKey);
        // RSA keys sign with SHA-512; "ssh-rsa" itself means SHA-1, which servers no longer accept.
        var isRsa = KeyType == "ssh-rsa";
        HostKeyAlgorithms = [new AgentAlgorithm(agent, isRsa ? "rsa-sha2-512" : KeyType, publicKey, isRsa)];
    }

    /// <summary>The public key in SSH wire format.</summary>
    public byte[] PublicKey { get; }

    public string Comment { get; }

    public string KeyType { get; }

    public IReadOnlyCollection<HostAlgorithm> HostKeyAlgorithms { get; }

    private static string ReadKeyType(byte[] publicKey)
    {
        if (publicKey.Length < 4)
            return string.Empty;
        var length = BinaryPrimitives.ReadUInt32BigEndian(publicKey);
        return length <= publicKey.Length - 4 ? Encoding.ASCII.GetString(publicKey, 4, (int)length) : string.Empty;
    }

    private sealed class AgentAlgorithm(SshAgentClient agent, string name, byte[] publicKey, bool rsaSha512) : HostAlgorithm(name)
    {
        public override byte[] Data => publicKey;

        public override byte[] Sign(byte[] data) => agent.Sign(publicKey, data, rsaSha512);

        // Only host keys are verified this way.
        public override bool VerifySignature(byte[] data, byte[] signature) => false;
    }
}
