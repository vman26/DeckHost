using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;

namespace DeckHost.App.Views;

/// <summary>
/// A page and, until it is there, whose it is with a moving bar. A web view is a window of its own that draws over everything, and it only
/// starts while it is shown: it gets one line of pixels until then.
/// </summary>
internal sealed class PageLoading : Grid
{
    private readonly TextBlock _name = new() { FontWeight = FontWeight.SemiBold, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _status = new() { Classes = { "hint" }, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap };
    private readonly ProgressBar _bar = new() { IsIndeterminate = true, Width = 180, HorizontalAlignment = HorizontalAlignment.Center };
    private readonly Button _openInBrowser = new() { Content = T("Open in browser"), HorizontalAlignment = HorizontalAlignment.Center, IsVisible = false };
    private readonly StackPanel _panel;

    public PageLoading(Control page)
    {
        RowDefinitions = [new RowDefinition(GridLength.Star), new RowDefinition(1, GridUnitType.Pixel)];
        _name[!TextBlock.ForegroundProperty] = new DynamicResourceExtension("C.E2E8F0");
        _panel = new StackPanel { Spacing = 10, Margin = new Thickness(16), VerticalAlignment = VerticalAlignment.Center, Children = { _name, _bar, _status, _openInBrowser } };
        SetRow(page, 1);
        Children.Add(_panel);
        Children.Add(page);
    }

    public bool IsLoading => _panel.IsVisible;

    public string Status => _status.Text ?? string.Empty;

    /// <summary>A page is on its way.</summary>
    public void Start(string name, ICommand? openInBrowser)
    {
        _name.Text = name;
        _status.Text = T("Loading its settings…");
        _openInBrowser.Command = openInBrowser;
        _openInBrowser.IsVisible = false;
        Show(loading: true);
    }

    /// <summary>Still not there: the user can wait, or use the browser. The page gets half of the room, in case it only never says that it is ready.</summary>
    public void TakesLong()
    {
        if (!IsLoading)
        {
            return;
        }

        _status.Text = T("This takes longer than usual. You can wait, or use the settings in your browser: changes there are saved too.");
        _openInBrowser.IsVisible = _openInBrowser.Command is not null;
        RowDefinitions[1].Height = GridLength.Star;
    }

    /// <summary>The page is there.</summary>
    public void Done() => Show(loading: false);

    private void Show(bool loading)
    {
        _panel.IsVisible = loading;
        _bar.IsIndeterminate = loading;
        RowDefinitions[0].Height = loading ? GridLength.Star : new GridLength(0);
        RowDefinitions[1].Height = loading ? new GridLength(1) : GridLength.Star;
    }
}
