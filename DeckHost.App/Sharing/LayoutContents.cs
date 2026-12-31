using System;
using System.Collections.Generic;
using System.Linq;
using DeckHost.App.SystemPlugins;
using DeckHost.App.ViewModels;
using DeckHost.Contracts.Models;
using DeckHost.Core.Sharing;

namespace DeckHost.App.Sharing;

/// <summary>An action somewhere in a layout: on a control, as a step, in a workflow.</summary>
/// <param name="ControlId">Null for a shared workflow.</param>
internal sealed record ActionUse(DeviceProfile? Layout, string? ControlId, ActionReference Action);

/// <summary>A plugin a shared layout needs, and whether it is here.</summary>
public sealed record SharedPluginUse(string Id, string Name, string State, bool IsReady);

/// <summary>Something a shared layout does outside DeckHost, or that starts by itself, in full.</summary>
public sealed record SharedCommand(string Where, string What, string Details)
{
    public bool HasDetails => Details.Length > 0;
}

/// <summary>
/// What someone sees before they add a shared layout (pure): the plugins it uses, everything its keys run, open or type,
/// the keyboard shortcuts they press, and what starts by itself.
/// </summary>
internal sealed class LayoutContents
{
    /// <summary>Actions that reach outside DeckHost. A shortcut does too, but those have a list of their own.</summary>
    private static readonly HashSet<string> Outside = new(
        new[] { "system.command", "system.launch", "system.open", "system.http", "system.type-text" }.Select(static id => EditorActionIds.Key(SystemPluginSet.SystemControlsPluginId, id)),
        StringComparer.OrdinalIgnoreCase);

    /// <param name="layouts">The layouts as they would be on this device.</param>
    /// <param name="find">The loaded action, or null.</param>
    /// <param name="stateOf">Why an action that isn't loaded isn't there.</param>
    /// <param name="controlName">What a control is called.</param>
    public LayoutContents(IReadOnlyList<DeviceProfile> layouts, IReadOnlyList<Workflow> sharedWorkflows, Func<ActionReference, ActionItemViewModel?> find, Func<ActionReference, UnavailableReason> stateOf, Func<string, string> controlName)
    {
        var uses = UsesOf(layouts, sharedWorkflows).ToList();
        Plugins = [.. uses
            .Where(static use => !SystemPluginSet.IsBuiltIn(use.Action.PluginId))
            .GroupBy(static use => use.Action.PluginId, StringComparer.OrdinalIgnoreCase)
            .Select(group =>
            {
                var missing = group.FirstOrDefault(use => find(use.Action) is null);
                return new SharedPluginUse(group.Key, UnavailableAction.PluginName(group.First().Action), missing is null ? T("Installed") : stateOf(missing.Action) switch
                {
                    UnavailableReason.TurnedOff => T("Installed, but turned off"),
                    UnavailableReason.ActionMissing => T("Installed, but another version: some keys won't work"),
                    _ => T("Not installed"),
                }, missing is null);
            })
            .OrderBy(static plugin => plugin.IsReady)
            .ThenBy(static plugin => plugin.Name, StringComparer.CurrentCultureIgnoreCase)];
        MissingPlugins = [.. uses
            .Where(use => !SystemPluginSet.IsBuiltIn(use.Action.PluginId) && find(use.Action) is null && stateOf(use.Action) == UnavailableReason.NotInstalled)
            .GroupBy(static use => use.Action.PluginId, StringComparer.OrdinalIgnoreCase)
            .Select(static group => new Profiles.MissingPlugin(group.Key, UnavailableAction.PluginName(group.First().Action), [.. group.Select(static use => use.Action.ActionId).Distinct(StringComparer.OrdinalIgnoreCase)]))];
        Commands = [.. uses
            .Where(static use => Outside.Contains(EditorActionIds.Key(use.Action.PluginId, use.Action.ActionId)))
            .Select(use => new SharedCommand(WhereOf(use), UnavailableAction.ActionName(use.Action), Describe(use.Action, find(use.Action))))
            .Distinct()];
        Shortcuts = [.. uses.SelectMany(use => HotkeysOf(use.Action, find(use.Action))).Distinct(StringComparer.OrdinalIgnoreCase)];
        SelfStarting = [.. layouts.SelectMany(layout => layout.Bindings
            .Where(static binding => binding.Workflow is { } workflow && SharedLayoutReader.StartsByItself(workflow))
            .Select(binding => new SharedCommand(WhereOf(new ActionUse(layout, binding.ControlId, binding.Action)), T("A workflow"), TriggersOf(binding.Workflow!))))];

        string WhereOf(ActionUse use) => use.ControlId is null ? T("Shared workflow")
            : string.Join(" · ", new[] { layouts.Count > 1 ? NameOf(use.Layout!, layouts) : null, controlName(use.ControlId) }.OfType<string>());
    }

    public IReadOnlyList<SharedPluginUse> Plugins { get; }

    /// <summary>The ones that aren't installed, for the store.</summary>
    public IReadOnlyList<Profiles.MissingPlugin> MissingPlugins { get; }

    public IReadOnlyList<SharedCommand> Commands { get; }

    public IReadOnlyList<string> Shortcuts { get; }

    public IReadOnlyList<SharedCommand> SelfStarting { get; }

    /// <summary>"Page 2", or the folder's name.</summary>
    public static string NameOf(DeviceProfile layout, IReadOnlyList<DeviceProfile> layouts) =>
        layout.Kind == ProfileKinds.Folder ? T($"Folder {layout.Name}")
        : layout.PageName ?? T($"Page {layouts.TakeWhile(other => other.Id != layout.Id).Count(static other => other.Kind != ProfileKinds.Folder) + 1}");

    /// <summary>Every action in the layouts and the workflows they share.</summary>
    public static IEnumerable<ActionUse> UsesOf(IReadOnlyList<DeviceProfile> layouts, IReadOnlyList<Workflow> sharedWorkflows) =>
        layouts.SelectMany(static layout => layout.Bindings.SelectMany(binding => ActionsOf(binding).Select(action => new ActionUse(layout, binding.ControlId, action))))
            .Concat(sharedWorkflows.SelectMany(static workflow => workflow.Nodes).Select(static node => node.Action).OfType<ActionReference>().Select(static action => new ActionUse(null, null, action)));

    public static IEnumerable<ActionReference> ActionsOf(ControlBinding binding) =>
        binding.Steps.OrderBy(static step => step.Order).Select(static step => step.Action)
            .Prepend(binding.Action)
            .Concat(binding.Workflow?.Nodes.Select(static node => node.Action).OfType<ActionReference>() ?? []);

    /// <summary>All settings of an action with their names: nothing about what a key runs may be left unsaid.</summary>
    public static string Describe(ActionReference action, ActionItemViewModel? item) =>
        string.Join(Environment.NewLine, action.EffectiveSettings
            .Where(static setting => !string.IsNullOrWhiteSpace(setting.Value))
            .Select(setting => $"{LabelOf(setting.Key, item)}: {ValueOf(setting.Key, setting.Value, item)}"));

    private static ActionSettingDefinition? DefinitionOf(string key, ActionItemViewModel? item) =>
        item?.SettingDefinitions.FirstOrDefault(definition => definition.Key == key.Split('@')[0]);

    private static string LabelOf(string key, ActionItemViewModel? item) => DefinitionOf(key, item) is { } definition ? T(definition.Label) : key;

    private static string ValueOf(string key, string value, ActionItemViewModel? item) => DefinitionOf(key, item) switch
    {
        { Kind: ActionSettingKind.Toggle } => value.Equals("true", StringComparison.OrdinalIgnoreCase) ? T("On") : T("Off"),
        { Options: { } options } when options.FirstOrDefault(option => option.Value == value) is { } chosen => T(chosen.Label),
        _ => value,
    };

    private static IEnumerable<string> HotkeysOf(ActionReference action, ActionItemViewModel? item) =>
        action.EffectiveSettings.Where(setting => setting.Value.Length > 0 && DefinitionOf(setting.Key, item)?.Kind == ActionSettingKind.Hotkey).Select(static setting => setting.Value);

    private static string TriggersOf(Workflow workflow) => string.Join(Environment.NewLine, workflow.Nodes
        .Where(static node => node.Kind == WorkflowNodeKinds.Trigger && WorkflowTriggers.IsEvent(node.EffectiveSettings.Get(WorkflowKeys.On)))
        .Select(static node => Core.Workflows.WorkflowNodeTypes.Summarize(node)));
}
