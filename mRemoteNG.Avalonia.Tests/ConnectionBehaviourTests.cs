using System.Reactive.Linq;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using FluentAssertions;
using mRemoteNG.Avalonia.Services;
using mRemoteNG.Avalonia.ViewModels;
using mRemoteNG.Core.Config;
using mRemoteNG.Core.Connection;
using mRemoteNG.Core.Container;
using mRemoteNG.Core.Settings;
using mRemoteNG.Platform.Security;
using mRemoteNG.Protocols.Abstractions;
using Xunit;
using static mRemoteNG.Avalonia.Tests.SessionTestSupport;
using CoreProtocolType = mRemoteNG.Core.Connection.Protocol.ProtocolType;

namespace mRemoteNG.Avalonia.Tests;

/// <summary>Legacy behaviours around opening connections: jump to open tabs, tree options, default credentials, history.</summary>
public class ConnectionBehaviourTests
{
    private static ConnectionTreeViewModel Tree => TestHost.ViewModel.ConnectionTree;

    private static ConnectionNodeViewModel AddNode(ConnectionInfo connection, ContainerInfo? folder = null)
    {
        Tree.CreateNewTree();
        if (folder is not null)
        {
            Tree.Root!.AddChild(folder);
            folder.AddChild(connection);
        }
        else
        {
            Tree.Root!.AddChild(connection);
        }
        Pump();
        return Tree.Nodes.SelectMany(n => n.SelfAndDescendants()).Single(n => ReferenceEquals(n.Model, connection));
    }

    // ── Open or show ──────────────────────────────────────────────────────

    [AvaloniaFact]
    public async Task ConnectingAgain_ShowsTheOpenTab_AndReconnectsADroppedOne()
    {
        await ResetAsync();
        var factory = new FakeProtocolFactory();
        var web = Connection("web", 22);
        var db = Connection("db", 22);

        await SessionDock.OpenOrShowConnectionAsync(web, factory);
        await SessionDock.OpenOrShowConnectionAsync(db, factory);
        SessionDock.ActiveSession!.Connection.Should().BeSameAs(db);

        await SessionDock.OpenOrShowConnectionAsync(web, factory);
        SessionDock.Sessions.Should().HaveCount(2, "the open tab is shown instead of a second session");
        SessionDock.ActiveSession!.Connection.Should().BeSameAs(web);
        factory.Connects.Should().Be(2);

        factory.Created[0].Drop();
        Pump();
        await SessionDock.OpenOrShowConnectionAsync(web, factory);
        SessionDock.Sessions.Should().HaveCount(2);
        factory.Connects.Should().Be(3, "a dropped session is connected again in its tab");
        await ResetAsync();
    }

    // ── Tree options ──────────────────────────────────────────────────────

    [AvaloniaFact]
    public async Task SingleClick_OpensAndShows_OnlyWhenTheOptionsSaySo()
    {
        await ResetAsync();
        using var server = new LoopbackServer();
        var node = AddNode(Connection("web", server.Port));
        try
        {
            (await Tree.SingleClickAsync(node)).Should().BeFalse("both options are off by default");

            Settings.Update(s => s.SingleClickShowsSession = true);
            (await Tree.SingleClickAsync(node)).Should().BeFalse("there is no open session to show");

            Settings.Update(s => s.SingleClickOpensConnection = true);
            (await Tree.SingleClickAsync(node)).Should().BeTrue();
            SessionDock.Sessions.Should().ContainSingle();

            Settings.Update(s => s.SingleClickOpensConnection = false);
            (await Tree.SingleClickAsync(node)).Should().BeTrue("it is open now");
            SessionDock.Sessions.Should().ContainSingle();
        }
        finally
        {
            Settings.Update(s => s.SingleClickShowsSession = s.SingleClickOpensConnection = false);
            await ResetAsync();
        }
    }

    [AvaloniaFact]
    public async Task TrackActiveConnection_SelectsTheTabsNode_AndExpandsItsFolders()
    {
        await ResetAsync();
        var web = Connection("web", 22);
        var folder = new ContainerInfo { Name = "servers", IsExpanded = false };
        var node = AddNode(web, folder);
        folder.IsExpanded = false;
        var factory = new FakeProtocolFactory();

        await SessionDock.OpenConnectionAsync(web, factory);
        Tree.SelectedNode.Should().NotBeSameAs(node, "tracking is off by default");

        Settings.Update(s => s.TrackActiveConnection = true);
        try
        {
            await SessionDock.OpenConnectionAsync(Connection("other", 22), factory);
            SessionDock.ActiveSession = SessionDock.Sessions[0];

            Tree.SelectedNode.Should().BeSameAs(node);
            folder.IsExpanded.Should().BeTrue();
        }
        finally
        {
            Settings.Update(s => s.TrackActiveConnection = false);
            await ResetAsync();
        }
    }

    [AvaloniaTheory]
    [InlineData(false, "10.0.0.1")]
    [InlineData(true, "web-02")]
    public void Rename_SetsTheHostName_WhenWanted(bool option, string hostname)
    {
        _ = TestHost.MainWindow;
        var node = AddNode(new ConnectionInfo { Name = "web-01", Hostname = "10.0.0.1" });
        Settings.Update(s => s.SetHostnameLikeDisplayName = option);
        try
        {
            Tree.BeginRename(node);
            node.EditName = "web-02";
            Tree.CommitRename(node).Should().BeTrue();

            node.Model.Name.Should().Be("web-02");
            node.Model.Hostname.Should().Be(hostname);
        }
        finally
        {
            Settings.Update(s => s.SetHostnameLikeDisplayName = false);
        }
    }

    [AvaloniaFact]
    public void ViewOnly_IsOfferedForVncOnly()
    {
        _ = TestHost.MainWindow;
        var node = AddNode(Connection("desk", 5900, protocol: CoreProtocolType.VNC));
        Tree.SelectedNode = node;
        Tree.CanConnectViewOnly.Should().BeTrue();

        node.Model.Protocol = CoreProtocolType.RDP;
        Tree.CanConnectViewOnly.Should().BeFalse("RDP sessions have no view-only mode");
    }

    // ── Default credentials ───────────────────────────────────────────────

    private static ConnectionParameters Fill(AppSettings settings, ProtocolType protocol, string? username = null,
        string? password = null, bool withoutCredentials = false)
    {
        var parameters = new ConnectionParameters { Hostname = "h", Port = 1, Protocol = protocol, Username = username, Password = password };
        if (withoutCredentials)
            parameters = ConnectionPreparer.ApplyOptions(parameters, new ConnectOptions { NoCredentials = true });
        return settings.WithDefaults(parameters, new ReversingCrypto());
    }

    [Fact]
    public void DefaultCredentials_FillWhatIsEmpty()
    {
        var settings = new AppSettings { DefaultUsername = "ops", DefaultDomain = "CORP", DefaultPasswordProtected = "terces" };

        var rdp = Fill(settings, ProtocolType.Rdp);
        (rdp.Username, rdp.Password, rdp.Domain).Should().Be(("ops", "secret", "CORP"));

        var ssh = Fill(settings, ProtocolType.Ssh);
        (ssh.Username, ssh.Password, ssh.Domain).Should().Be(("ops", "secret", null));

        Fill(settings, ProtocolType.Telnet).Password.Should().BeNull("telnet would send it in the clear");
        Fill(settings, ProtocolType.Ssh, password: "own").Password.Should().Be("own");
        Fill(settings, ProtocolType.Ssh, username: "root").Password.Should().BeNull("the password is the default user's");

        var none = Fill(settings, ProtocolType.Rdp, withoutCredentials: true);
        (none.Username, none.Password, none.Domain).Should().Be((null, null, null));
    }

    [Fact]
    public void LogonName_ReplacesTheConfiguredDefaults()
    {
        var settings = new AppSettings
        {
            EmptyCredentials = EmptyCredentialSource.CurrentUser,
            DefaultUsername = "ops",
            DefaultPasswordProtected = "terces",
        };

        var ssh = Fill(settings, ProtocolType.Ssh);

        ssh.Username.Should().Be(Environment.UserName);
        ssh.Password.Should().BeNull();
    }

    private sealed class ReversingCrypto : ICryptoProvider
    {
        public string Protect(string plaintext) => new(plaintext.Reverse().ToArray());

        public string Unprotect(string protectedText) => Protect(protectedText);

        public bool CanDecrypt(string protectedText) => true;
    }

    // ── Quick connect history ─────────────────────────────────────────────

    [Theory]
    [InlineData("web-01:2222", CoreProtocolType.SSH2, "root", "ssh://root@web-01:2222")]
    [InlineData("desk", CoreProtocolType.RDP, null, "rdp://desk")]
    [InlineData("https://example.com/x", CoreProtocolType.HTTPS, null, "https://example.com/x")]
    public void QuickConnectAddress_IsReadBackAsItWas(string host, CoreProtocolType protocol, string? user, string address)
    {
        QuickConnectHistory.Format(host, protocol, user).Should().Be(address);

        var parsed = MainWindowViewModel.ParseQuickConnectInput(address, CoreProtocolType.Telnet);
        parsed.Should().Be((host, protocol, user));
    }

    [Fact]
    public void QuickConnectHistory_KeepsTheNewestFirst_WithoutDuplicates()
    {
        var history = new QuickConnectHistory();
        for (var i = 0; i < QuickConnectHistory.Capacity + 5; i++)
            history.Add($"ssh://host-{i}");
        history.Add("ssh://host-10");

        history.Addresses.Should().HaveCount(QuickConnectHistory.Capacity).And.OnlyHaveUniqueItems();
        history.Addresses[0].Should().Be("ssh://host-10");

        var loaded = new QuickConnectHistory();
        loaded.Load(history.Serialize());
        loaded.Addresses.Should().Equal(history.Addresses);
    }

    // ── Closing ───────────────────────────────────────────────────────────

    [AvaloniaTheory]
    [InlineData(ConfirmCloseEnum.Never, false, false, false)]
    [InlineData(ConfirmCloseEnum.Exit, true, false, false)]
    [InlineData(ConfirmCloseEnum.Multiple, true, true, false)]
    [InlineData(ConfirmCloseEnum.All, true, true, true)]
    public void ConfirmClosing_AsksByLevel(ConfirmCloseEnum level, bool onExit, bool several, bool one)
    {
        _ = TestHost.MainWindow;
        var before = Settings.Current.ConfirmCloseConnection;
        Settings.Update(s => s.ConfirmCloseConnection = level);
        try
        {
            var service = new CloseConfirmationService(Settings);
            service.ShouldConfirmExit(1).Should().Be(onExit);
            service.ShouldConfirmExit(0).Should().BeFalse();
            service.ShouldConfirmCloseMany(3).Should().Be(several);
            service.ShouldConfirmCloseMany(1).Should().Be(one);
            service.ShouldConfirmCloseConnection.Should().Be(one);
        }
        finally
        {
            Settings.Update(s => s.ConfirmCloseConnection = before);
        }
    }

    [AvaloniaFact]
    public void CloseButton_HidesTheWindowInTheTray_WhenWanted()
    {
        var window = new mRemoteNG.Avalonia.Views.MainWindow { DataContext = TestHost.ViewModel, HideInsteadOfClose = () => true };
        window.Show();
        var closed = false;
        window.Closed += (_, _) => closed = true;

        window.Close();
        Pump();

        window.IsVisible.Should().BeFalse();
        closed.Should().BeFalse("the app keeps running in the tray");
    }

    [Fact]
    public async Task SecondLaunch_AsksTheRunningInstanceToShowItself()
    {
        var directory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        InstanceSignal.RequestShow(directory).Should().BeFalse("nothing is listening");

        var shown = new SemaphoreSlim(0);
        using var signal = new InstanceSignal();
        signal.Listen(directory, () => shown.Release());

        for (var i = 0; i < 2; i++)
        {
            InstanceSignal.RequestShow(directory).Should().BeTrue();
            (await shown.WaitAsync(TimeSpan.FromSeconds(5))).Should().BeTrue();
        }
    }
}
