using System;
using System.Collections.Specialized;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using DeckHost.App.ViewModels;

namespace DeckHost.App.Views;

/// <summary>The Ask DeckHost panel. It follows the chat to its end, unless the user scrolled up to read.</summary>
public partial class AssistantView : UserControl
{
    private const string KeyPage = "https://platform.claude.com/settings/keys";
    private const string ClaudeCodePage = "https://code.claude.com/docs/en/setup";
    private const double NearEnd = 60;

    private AssistantViewModel? _shown;

    public AssistantView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (_shown is not null)
            {
                _shown.Entries.CollectionChanged -= OnEntriesChanged;
            }

            _shown = DataContext as AssistantViewModel;
            if (_shown is not null)
            {
                _shown.Entries.CollectionChanged += OnEntriesChanged;
            }
        };
        ChatScroll.ScrollChanged += (_, e) =>
        {
            // The text grew while its end was in view.
            if (e.ExtentDelta.Y > 0 && ChatScroll.Offset.Y + ChatScroll.Viewport.Height >= ChatScroll.Extent.Height - e.ExtentDelta.Y - NearEnd)
            {
                ChatScroll.ScrollToEnd();
            }
        };
    }

    /// <summary>The user wants the actions back.</summary>
    public event Action? CloseRequested;

    /// <summary>Puts the cursor in the question box.</summary>
    public void FocusQuestion() => Dispatcher.UIThread.Post(() => QuestionBox.Focus());

    private void OnEntriesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action == NotifyCollectionChangedAction.Add && e.NewItems?[0] is AssistantAskedEntry or AssistantQuestionEntry)
        {
            Dispatcher.UIThread.Post(ChatScroll.ScrollToEnd, DispatcherPriority.Background);
        }
    }

    private void Question_OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && _shown is { } chat)
        {
            e.Handled = true;
            chat.AskCommand.Execute(null);
        }
    }

    private void Close_OnClick(object? sender, RoutedEventArgs e) => CloseRequested?.Invoke();

    private void GetKey_OnClick(object? sender, RoutedEventArgs e) => OpenPage(KeyPage);

    private void GetClaudeCode_OnClick(object? sender, RoutedEventArgs e) => OpenPage(ClaudeCodePage);

    private void OpenPage(string address) => _ = TopLevel.GetTopLevel(this)?.Launcher.LaunchUriAsync(new Uri(address));
}
