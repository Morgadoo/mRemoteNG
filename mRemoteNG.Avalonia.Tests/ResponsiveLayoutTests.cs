using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using FluentAssertions;
using mRemoteNG.Avalonia.ViewModels;
using mRemoteNG.Avalonia.Views;
using Xunit;
using static mRemoteNG.Avalonia.Tests.SessionTestSupport;

namespace mRemoteNG.Avalonia.Tests;

/// <summary>The shell and the Options window at widths from a phone-sized window to a desktop.</summary>
public class ResponsiveLayoutTests
{
    private static void Resize(Window window, double width, double height)
    {
        window.Width = width;
        window.Height = height;
        Pump();
        window.UpdateLayout();
        Pump();
    }

    [AvaloniaFact]
    public async Task NarrowWindow_OpensTheTreeOnDemand_AndKeepsTheUsersChoice()
    {
        await ResetAsync();
        var window = TestHost.MainWindow;
        var vm = TestHost.ViewModel;
        var tree = window.FindControl<Control>("TreePanel")!;
        try
        {
            Resize(window, 1200, 800);
            tree.IsVisible.Should().BeTrue();

            Resize(window, 640, 600);
            tree.IsVisible.Should().BeFalse("it does not fit beside a session");
            vm.IsConnectionTreeVisible.Should().BeTrue("only the window is narrow; the saved choice stays");

            vm.ShowSidebar(true);
            Pump();
            tree.IsVisible.Should().BeTrue();

            await SessionDock.OpenConnectionAsync(Connection("web", 22), new FakeProtocolFactory());
            Pump();
            tree.IsVisible.Should().BeFalse("opening a connection makes room for it");

            Resize(window, 1200, 800);
            tree.IsVisible.Should().BeTrue();
        }
        finally
        {
            Resize(window, 1280, 800);
            await ResetAsync();
        }
    }

    [AvaloniaTheory]
    [InlineData(1440)]
    [InlineData(1024)]
    [InlineData(760)]
    [InlineData(600)]
    [InlineData(480)]
    public void Header_FitsWithoutOverlapping(double width)
    {
        var window = TestHost.MainWindow;
        try
        {
            Resize(window, width, 600);
            var grid = (Grid)window.FindControl<Border>("HeaderBar")!.Child!;

            var parts = grid.Children.Where(c => c.IsVisible && c.Bounds.Width > 0).OrderBy(c => c.Bounds.X).ToList();
            for (var i = 1; i < parts.Count; i++)
                parts[i].Bounds.X.Should().BeGreaterThanOrEqualTo(parts[i - 1].Bounds.Right - 0.5, "the header parts stand side by side at {0}", width);
            parts[^1].Bounds.Right.Should().BeLessThanOrEqualTo(grid.Bounds.Width + 0.5);
            window.FindControl<TextBox>("QuickConnectHostBox")!.Bounds.Width.Should().BeGreaterThan(90, "there is room to type a host");
        }
        finally
        {
            Resize(window, 1280, 800);
        }
    }

    [AvaloniaFact]
    public void OptionsWindow_ShowsOnlyIcons_WhenNarrow()
    {
        _ = TestHost.MainWindow;
        var window = new OptionsWindow { DataContext = AppServices.GetRequired<OptionsWindowViewModel>() };
        window.Show();
        try
        {
            Resize(window, 1000, 700);
            Labels(window).Should().OnlyContain(l => l.IsVisible);

            Resize(window, 500, 600);
            Labels(window).Should().NotBeEmpty().And.OnlyContain(l => !l.IsVisible);
            window.FindControl<Control>("NavColumn")!.Bounds.Width.Should().BeLessThan(80);
        }
        finally
        {
            window.Close();
        }
    }

    private static List<TextBlock> Labels(OptionsWindow window) =>
        window.GetVisualDescendants().OfType<TextBlock>().Where(t => t.Classes.Contains("nav-label")).ToList();
}
