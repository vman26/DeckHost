using System;
using System.Diagnostics;
using System.IO;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using DeckHost.App.Platform;

namespace DeckHost.App.Views;

/// <summary>
/// Shows a plugin's settings page in the system's web view. The web view is only created when there is a page to show
/// and the computer can run one (<see cref="WebViewSupport"/>); otherwise, and when the web view fails, a message
/// points to "Open in browser" instead. A web view that can't start used to end DeckHost.
/// </summary>
public sealed class SettingsBrowserHost : ContentControl
{
    public static readonly StyledProperty<Uri?> SourceProperty = AvaloniaProperty.Register<SettingsBrowserHost, Uri?>(nameof(Source));

    public static readonly StyledProperty<string?> PluginNameProperty = AvaloniaProperty.Register<SettingsBrowserHost, string?>(nameof(PluginName));

    public static readonly StyledProperty<System.Windows.Input.ICommand?> OpenInBrowserProperty =
        AvaloniaProperty.Register<SettingsBrowserHost, System.Windows.Input.ICommand?>(nameof(OpenInBrowser));

    /// <summary>A page that isn't there after this long says so and offers the browser.</summary>
    private static readonly TimeSpan SlowAfter = TimeSpan.FromSeconds(10);

    private PageLoading? _loading;
    private NativeWebView? _browser;
    private bool _browserStarted;
    private bool _attached;

    public Uri? Source
    {
        get => GetValue(SourceProperty);
        set => SetValue(SourceProperty, value);
    }

    /// <summary>Whose settings are loading.</summary>
    public string? PluginName
    {
        get => GetValue(PluginNameProperty);
        set => SetValue(PluginNameProperty, value);
    }

    /// <summary>What the button does that is offered when loading takes long.</summary>
    public System.Windows.Input.ICommand? OpenInBrowser
    {
        get => GetValue(OpenInBrowserProperty);
        set => SetValue(OpenInBrowserProperty, value);
    }

    /// <summary>The plugin's name and a moving bar while its page loads (tests).</summary>
    internal PageLoading? Loading => _loading;

    /// <summary>Something of the window is shown over the page: a web view would be on top of it, so it hides.</summary>
    public bool IsCovered
    {
        get => _covered;
        set
        {
            _covered = value;
            if (_browser is { } browser)
            {
                browser.IsVisible = !value;
            }
        }
    }

    private bool _covered;

    /// <summary>The control currently shown, null when there is no page or the fallback message is shown (tests).</summary>
    internal NativeWebView? Browser => _browser;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _attached = true;
        _covered = TopLevel.GetTopLevel(this) is MainWindow { SettingsPagesCovered: true };
        WebViewSupport.Failed += OnWebViewFailed;
        Refresh();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _attached = false;
        WebViewSupport.Failed -= OnWebViewFailed;
        Release();
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == SourceProperty && _attached)
        {
            _tries = 0;
            Refresh();
        }
    }

    /// <summary>How many times a web view that did not come up is created again by itself before the message (with its button) is shown.</summary>
    private const int AutomaticTries = 3;

    /// <summary>How long a web view may take to come up before it is created again: WebView2's first start can be slow (a cold profile folder, a virus scanner), WebKitGTK and WKWebView are quick, and a view created while the window was still opening often only works the second time.</summary>
    private static readonly TimeSpan StartTimeout = TimeSpan.FromSeconds(OperatingSystem.IsWindows() ? 12 : 4);

    private static readonly TimeSpan RetryDelay = TimeSpan.FromMilliseconds(700);

    private int _tries;

    private void OnWebViewFailed(bool lasting) => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
    {
        if (lasting)
        {
            Release();
            ShowMessage();
        }
        else if (_browser is not null && !_browserStarted)
        {
            // Torn down while it started: the same page again, once things have settled.
            TryAgainOrGiveUp();
        }
    });

    private void TryAgainOrGiveUp()
    {
        Release();
        if (++_tries > AutomaticTries)
        {
            ShowMessage();
            return;
        }

        Avalonia.Threading.DispatcherTimer.RunOnce(() =>
        {
            if (_attached && Content is null)
            {
                Refresh();
            }
        }, RetryDelay);
    }

    private void Refresh()
    {
        if (Source is not { } source)
        {
            Release();
            return;
        }

        if (!WebViewSupport.IsAvailable)
        {
            Release();
            ShowMessage();
            return;
        }

        if (_browser is null)
        {
            _browser = CreateBrowser();
            _loading = new PageLoading(_browser);
            Content = _loading;
        }

        StartLoading();
        _browser.Source = source;
    }

    /// <summary>Until the page is there, its place says whose settings are coming.</summary>
    private void StartLoading()
    {
        if (_loading is not { } loading)
        {
            return;
        }

        var name = string.IsNullOrWhiteSpace(PluginName) ? T("The plugin") : PluginName;
        loading.Start(name, OpenInBrowser);
        Avalonia.Threading.DispatcherTimer.RunOnce(() =>
        {
            if (loading == _loading)
            {
                loading.TakesLong();
            }
        }, SlowAfter);
    }

    /// <summary>Takes the web view out of the window (a half-started one is aborted by its host, quietly) before the page goes away.</summary>
    private void Release()
    {
        if (_browser is null)
        {
            Content = null;
            return;
        }

        var browser = _browser;
        _browser = null;
        _loading?.Children.Clear();
        _loading = null;
        Content = null;
        browser.Source = null;
    }

    private void ShowMessage()
    {
        var text = SafeMode.IsOn
            ? T("Safe mode: the built-in browser is off.")
            : OperatingSystem.IsLinux()
                ? T("The built-in browser needs WebKitGTK (libwebkit2gtk-4.1).")
                : T("The built-in browser isn't available on this computer.");
        var details = SafeMode.IsOn ? null : WebViewSupport.Reason;
        var panel = new StackPanel { Margin = new Thickness(12), Spacing = 8 };
        panel.Children.Add(new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            [!TextBlock.ForegroundProperty] = new DynamicResourceExtension("C.FCA5A5"),
            Text = T($"{text} Use Open in browser above; changes there are saved straight to the plugin."),
        });
        if (!string.IsNullOrEmpty(details))
        {
            panel.Children.Add(new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12, [!TextBlock.ForegroundProperty] = new DynamicResourceExtension("C.94A3B8"), Text = details });
        }

        if (!SafeMode.IsOn)
        {
            var retry = new Button { Content = T("Try the built-in browser again"), HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left };
            retry.Click += (_, _) =>
            {
                WebViewSupport.Retry();
                _tries = 0;
                Release();
                Refresh();
            };
            panel.Children.Add(retry);
        }

        Content = panel;
    }

    /// <summary>
    /// A window the plugin's own settings page opens (to sign in, or a larger editor), not a website: it reports back to the page
    /// that opened it, which a tab in the browser can't.
    /// </summary>
    internal static bool IsPluginWindow(Uri? address) =>
        address is not null && (address.IsLoopback || address.Scheme == "about");

    private NativeWebView CreateBrowser()
    {
        var browser = new NativeWebView { IsVisible = !_covered };
        _browserStarted = false;
        browser.EnvironmentRequested += (_, e) =>
        {
            e.EnableDevTools = true;
            var data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DeckHost", "webview");
            switch (e)
            {
                case Avalonia.Platform.WindowsWebView2EnvironmentRequestedEventArgs windows:
                    windows.UserDataFolder = data;
                    break;
                case Avalonia.Platform.GtkWebViewEnvironmentRequestedEventArgs gtk:
                    gtk.BaseDataDirectory = data;
                    gtk.BaseCacheDirectory = Path.Combine(data, "cache");
                    break;
            }
        };
        browser.NewWindowRequested += (_, e) =>
        {
            if (OperatingSystem.IsWindows() && IsPluginWindow(e.Request))
            {
                // Not handled: WebView2 opens a window of its own that can still talk to the settings page.
                return;
            }

            // Links to websites go to the browser.
            e.Handled = true;
            if (e.Request is { Scheme: "http" or "https" } uri)
            {
                Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true })?.Dispose();
            }
        };
        browser.NavigationCompleted += (_, _) =>
        {
            if (browser == _browser)
            {
                _loading?.Done();
            }
        };
        browser.AdapterCreated += (_, _) =>
        {
            _browserStarted = true;
            _tries = 0;
        };
        Avalonia.Threading.DispatcherTimer.RunOnce(() =>
        {
            // Not up in time (slow first start, or no web view on this system, Linux without WebKitGTK): again, then the message.
            if (!_browserStarted && _browser == browser && browser.IsEffectivelyVisible)
            {
                TryAgainOrGiveUp();
            }
        }, StartTimeout);
        return browser;
    }
}
