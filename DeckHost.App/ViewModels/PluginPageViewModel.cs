using CommunityToolkit.Mvvm.Input;
using System;

namespace DeckHost.App.ViewModels;

/// <summary>
/// The page of one installed plugin: what it is, what is wrong with it, everything there is to do with it, its
/// actions and its README. It follows the plugin through updates and restarts, and says when it is <see cref="Gone"/>.
/// </summary>
public sealed partial class PluginPageViewModel : ViewModelBase
{
    private readonly PluginManagerViewModel _manager;
    private readonly string _id;
    private readonly Func<string, PluginDocsViewModel?> _createDocs;
    private PluginEntryViewModel _plugin;
    private PluginDocsViewModel? _docs;
    private bool _confirmingUninstall;

    internal PluginPageViewModel(PluginManagerViewModel manager, string id, Func<string, PluginDocsViewModel?> createDocs)
    {
        _manager = manager;
        _id = id;
        _createDocs = createDocs;
        _plugin = manager.Find(id) ?? throw new ArgumentException($"No plugin {id}", nameof(id));
        _docs = createDocs(id);
    }

    /// <summary>The plugin was uninstalled: there is nothing left to show.</summary>
    public event Action? Gone;

    /// <summary>For its status line.</summary>
    public PluginManagerViewModel Manager => _manager;

    public PluginEntryViewModel Plugin
    {
        get => _plugin;
        private set => SetProperty(ref _plugin, value);
    }

    /// <summary>Its description, links, actions and README.</summary>
    public PluginDocsViewModel? Docs
    {
        get => _docs;
        private set => SetProperty(ref _docs, value);
    }

    public void Attach()
    {
        _manager.Refreshed += Follow;
        _manager.Attach();
    }

    public void Detach()
    {
        _manager.Refreshed -= Follow;
        _manager.Detach();
    }

    private void Follow()
    {
        if (_manager.Find(_id) is not { } plugin)
        {
            Gone?.Invoke();
            return;
        }

        var before = Plugin.Entry;
        Plugin = plugin;
        if (before.Version != plugin.Entry.Version || before.IsEnabled != plugin.Entry.IsEnabled)
        {
            // Another version has another README, and only a plugin that is on has actions to list.
            Docs = _createDocs(_id);
        }
    }

    // ---------------------------------------------------------------- uninstall, after asking: its files are gone then

    public bool ConfirmingUninstall
    {
        get => _confirmingUninstall;
        private set => SetProperty(ref _confirmingUninstall, value);
    }

    public string UninstallQuestion => T($"Uninstall {Plugin.Name}? Controls that use it keep their mapping, but do nothing until you install it again.");

    [RelayCommand]
    public void AskUninstall() => ConfirmingUninstall = Plugin.CanUninstall;

    [RelayCommand]
    private void CancelUninstall() => ConfirmingUninstall = false;

    [RelayCommand]
    private void ConfirmUninstall()
    {
        ConfirmingUninstall = false;
        Plugin.UninstallCommand.Execute(null);
    }
}
