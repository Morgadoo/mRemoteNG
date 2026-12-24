using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using mRemoteNG.Core.Localization;

namespace mRemoteNG.Protocols.Ssh;

/// <summary>The terminal's find bar (top right): Enter/Shift+Enter go to the previous/next match, Escape closes it.</summary>
internal sealed class TerminalFindBar : Border
{
    private readonly TerminalView _view;
    private readonly TextBox _query;
    private readonly TextBlock _result;

    public TerminalFindBar(TerminalView view)
    {
        _view = view;
        Classes.Add("elevated");
        HorizontalAlignment = HorizontalAlignment.Right;
        VerticalAlignment = VerticalAlignment.Top;
        Margin = new Thickness(8, 8, 16, 8);
        Padding = new Thickness(6);
        Cursor = new Cursor(StandardCursorType.Arrow);

        _query = new TextBox { Watermark = Localizer.Get("TerminalFind"), MinWidth = 120, MaxWidth = 200, Width = 200 };
        _query.TextChanged += (_, _) => _view.SetFindText(Query);
        _result = new TextBlock { VerticalAlignment = VerticalAlignment.Center, MinWidth = 48, TextAlignment = TextAlignment.Center };
        _result.Classes.Add("caption");

        Child = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4,
            Children =
            {
                _query,
                _result,
                IconButton("M4,10 L8,6 L12,10", Localizer.Get("TerminalFindPrevious"), () => _view.FindNext(backwards: true)),
                IconButton("M4,6 L8,10 L12,6", Localizer.Get("TerminalFindNext"), () => _view.FindNext(backwards: false)),
                IconButton("M4,4 L12,12 M12,4 L4,12", Localizer.Get("_Close"), _view.CloseFind),
            },
        };
    }

    public string Query
    {
        get => _query.Text ?? string.Empty;
        set => _query.Text = value;
    }

    public void FocusQuery() => Dispatcher.UIThread.Post(() =>
    {
        _query.Focus();
        _query.SelectAll();
    }, DispatcherPriority.Loaded);

    public void ShowResult(int index, int count) =>
        _result.Text = Query.Length == 0 ? string.Empty : $"{index}/{count}";

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Key == Key.Escape)
            _view.CloseFind();
        else if (e.Key == Key.Enter)
            _view.FindNext(backwards: !e.KeyModifiers.HasFlag(KeyModifiers.Shift));
        else
            return;
        e.Handled = true;
    }

    private static Button IconButton(string path, string tip, Action action)
    {
        var glyph = new Avalonia.Controls.Shapes.Path
        {
            Data = Geometry.Parse(path),
            Width = 16,
            Height = 16,
            StrokeThickness = 1.5,
            StrokeLineCap = PenLineCap.Round,
        };
        var button = new Button { Content = glyph, Focusable = false };
        button.Classes.Add("icon");
        glyph.Bind(Avalonia.Controls.Shapes.Shape.StrokeProperty, button.GetObservable(Avalonia.Controls.Primitives.TemplatedControl.ForegroundProperty));
        ToolTip.SetTip(button, tip);
        button.Click += (_, _) => action();
        return button;
    }
}
