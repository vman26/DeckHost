using System;
using System.Collections.Generic;
using System.Linq;
using DeckHost.Contracts.Models;

namespace DeckHost.App.ViewModels;

/// <summary>A control that does or shows something, with the words the search finds it by.</summary>
/// <param name="Name">Its own text, else what its action does.</param>
/// <param name="Does">The names of its actions.</param>
/// <param name="Values">What else is known about it: what its settings say, its plugins.</param>
/// <param name="Where">The control, the profile, page or folder it is on, and its device when that isn't the shown one.</param>
internal sealed record PlacedKey(
    ProfileItemViewModel Layout, DeviceDefinition Device, PhysicalControl Control, string Name, string Does, IReadOnlyList<string> Values, string Where, ListIcon? Icon);

// What the search (Ctrl+K) looks through: every control in use, on every profile, page and folder of every device.
public sealed partial class MainViewModel
{
    /// <summary>The layouts of all listed devices: the shown one first, then the rest of its profile, then its device's.</summary>
    internal IReadOnlyList<ProfileItemViewModel> LayoutsToSearch() =>
    [
        .. EveryLayout.Where(layout => DeviceOf(layout) is not null)
            .OrderBy(layout => layout == SelectedProfile ? 0 : layout.RootProfile == SelectedRootProfile ? 1 : 2),
    ];

    /// <summary>Every control in use, in the order of <see cref="LayoutsToSearch"/> and then of its device.</summary>
    internal IReadOnlyList<PlacedKey> PlacedKeys() =>
    [
        .. from layout in LayoutsToSearch()
           let device = DeviceOf(layout)
           where device is not null
           from control in device.Controls
           let model = layout.GetModel(control.Id)
           where model is not null
           select ToPlacedKey(layout, device, control, model, layout.GetBinding(control.Id)),
    ];

    private PlacedKey ToPlacedKey(ProfileItemViewModel layout, DeviceDefinition device, PhysicalControl control, ControlBinding model, ControlBindingViewModel? binding)
    {
        var where = PlaceText(layout, device, control, showDevice: SelectedDevice is not { } shown || !SameId(shown.Id, device.Id));
        if (binding is null)
        {
            // Without its plugin nobody knows which of its settings are secret, so those aren't looked at.
            var missing = UnavailableAction.ActionName(model.Action);
            var text = OneLine(model.Appearance.Text);
            return new PlacedKey(layout, device, control, text.Length > 0 ? text : missing, missing, [UnavailableAction.PluginName(model.Action)], where, null);
        }

        var isWorkflow = binding is { IsWorkflow: true, IsKeyList: false };
        List<(ActionItemViewModel Action, ActionSettings Settings)> runs =
            [.. binding.Steps.Select(static step => (step.Action, step.Settings))];
        if (runs.Count == 0 || model.ActionKind == ProfileActionKind.Single)
        {
            runs.Insert(0, (binding.PrimaryAction, binding.Settings));
        }

        var ownText = OneLine(model.Appearance.Text);
        var workflowName = isWorkflow ? OneLine(model.Workflow?.Name) : string.Empty;
        var hasOwnName = ownText.Length > 0 && !ownText.Contains('{');
        var name = !hasOwnName && workflowName.Length > 0 ? workflowName
            : !hasOwnName && isWorkflow && binding.Steps.Count > 0 ? binding.Steps[0].Name
            : binding.Called;
        var actions = runs.Select(run => run.Action.IsDisplayContentAction ? binding.DisplayName : run.Action.Name);
        return new PlacedKey(layout, device, control, name,
            string.Join(", ", (isWorkflow ? actions.Prepend(binding.PrimaryAction.Name) : actions).Distinct()),
            [
                .. new[] { ownText, workflowName }.Where(text => text.Length > 0 && text != name),
                .. runs.SelectMany(static run => SearchableValues(run.Action.SettingDefinitions, run.Settings)).Distinct(),
                .. runs.Select(static run => run.Action.PluginName).Distinct(),
            ],
            where, runs[0].Action.Icon);
    }

    /// <summary>What the user typed or picked in an action's settings: programs, addresses, hotkeys, names. Never a secret, nor a setting that isn't in use.</summary>
    internal static IEnumerable<string> SearchableValues(IReadOnlyList<ActionSettingDefinition> definitions, ActionSettings settings)
    {
        foreach (var (key, value) in settings)
        {
            var parts = key.Split('@', 2);
            if (string.IsNullOrWhiteSpace(value) || definitions.FirstOrDefault(definition => definition.Key == parts[0]) is not
                { Kind: ActionSettingKind.Text or ActionSettingKind.FilePath or ActionSettingKind.Hotkey or ActionSettingKind.Variable or ActionSettingKind.AudioApp } setting)
            {
                continue;
            }

            var forInput = settings.ForInput(definitions, parts.Length > 1 ? parts[1] : null);
            if (setting.ShowWhen is not { } condition ||
                condition.IsMetBy(forInput.Get(condition.Key, definitions.FirstOrDefault(definition => definition.Key == condition.Key)?.DefaultValue ?? string.Empty)))
            {
                yield return OneLine(value);
            }
        }
    }

    private static string OneLine(string? text) => text?.Trim().ReplaceLineEndings(" ") ?? string.Empty;

    /// <summary>"Key 3 on Streaming, Page 2", with its device when asked for.</summary>
    internal static string PlaceText(ProfileItemViewModel layout, DeviceDefinition device, PhysicalControl control, bool showDevice)
    {
        var place = layout.IsRoot ? layout.Name : $"{layout.RootProfile.Name}, {(layout.IsFolder ? layout.Name : layout.PageTitle)}";
        return T($"{Numbered(control.DisplayName)} on {place}") + (showDevice ? $" · {device.Name}" : string.Empty);
    }

    /// <summary>Shows a profile, page or folder in the editor, on its own device.</summary>
    internal void ShowLayout(ProfileItemViewModel layout)
    {
        if (DeviceOf(layout) is { } device && (SelectedDevice is not { } shown || !SameId(shown.Id, device.Id)))
        {
            SwitchDevice(device);
        }

        SelectedProfile = AllLayouts.FirstOrDefault(candidate => candidate.Id == layout.Id) ?? SelectedProfile;
    }

    /// <summary>Shows a control in the editor, on its own device, and selects it.</summary>
    internal void ShowPlace(ProfileItemViewModel layout, PhysicalControl control)
    {
        ShowLayout(layout);
        SelectControl(control);
    }
}
