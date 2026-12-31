using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Input;
using DeckHost.Contracts.Models;
using DeckHost.Core.Plugins;

namespace DeckHost.App.ViewModels;

/// <summary>
/// The card above the editor for a control whose plugin crashed so often that DeckHost stopped restarting it:
/// says so and starts it again.
/// </summary>
public sealed partial class StoppedPluginViewModel(StoppedPlugin plugin, PluginCatalog? catalog) : ViewModelBase
{
    private string _status = string.Empty;

    public StoppedPlugin Plugin { get; } = plugin;

    public string Title => Plugin.LacksNode ? T($"{Plugin.Name} needs Node.js") : T($"{Plugin.Name} stopped working");

    public string Message => Plugin.Problem;

    public bool OffersNode => Plugin.OfferedNode is not null;

    public string OfferedNodeLabel => NodeLabel(Plugin.OfferedNode);

    public string OfferedNodeText => NodeText(Plugin.OfferedNode);

    internal static string NodeLabel(int? major) => major is null ? string.Empty : T($"Try with Node.js {major}");

    internal static string NodeText(int? major) => major is null ? string.Empty
        : T($"It was made for Node.js {major} but ran on a newer one, which may be why it stops. DeckHost can run it on Node.js {major}, and downloads that if you don't have it. An old version may no longer get security fixes.");

    public string Status
    {
        get => _status;
        private set
        {
            if (SetProperty(ref _status, value))
            {
                OnPropertyChanged(nameof(HasStatus));
            }
        }
    }

    public bool HasStatus => Status.Length > 0;

    /// <summary>The first plugin a control uses (its action, else a step's or a workflow node's) that DeckHost gave up on.</summary>
    public static StoppedPlugin? Find(ControlBinding? binding, IReadOnlyList<StoppedPlugin> stopped)
    {
        return binding is null || stopped.Count == 0 ? null : PluginsOf(binding)
            .Select(id => stopped.FirstOrDefault(entry => string.Equals(entry.Id, id, StringComparison.OrdinalIgnoreCase)))
            .FirstOrDefault(static entry => entry is not null);
    }

    private static IEnumerable<string> PluginsOf(ControlBinding binding) =>
        new[] { binding.Action.PluginId }
            .Concat((binding.Steps ?? []).Select(static step => step.Action.PluginId))
            .Concat((binding.Workflow?.Nodes ?? []).Select(static node => node.Action?.PluginId).OfType<string>());

    private bool CanRestart() => catalog is not null;

    [RelayCommand(CanExecute = nameof(CanRestart))]
    private Task RestartAsync() => StartAsync(() => catalog!.RestartStopped(Plugin.Id));

    [RelayCommand(CanExecute = nameof(CanRestart))]
    private Task UseOfferedNodeAsync() => StartAsync(() => catalog!.UseOfferedNode(Plugin.Id));

    private async Task StartAsync(Action start)
    {
        Status = T($"Restarting {Plugin.Name}…");
        try
        {
            await Task.Run(start);
        }
        catch (Exception ex) when (ex is PluginException or InvalidOperationException or System.IO.IOException or UnauthorizedAccessException)
        {
            Status = T($"Couldn't restart it: {ex.Message}");
        }
    }
}
