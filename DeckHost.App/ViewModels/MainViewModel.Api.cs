using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Avalonia.Threading;
using DeckHost.Contracts.Enums;
using DeckHost.Contracts.Models;
using DeckHost.Core.Api;
using DeckHost.Core.Workflows;

namespace DeckHost.App.ViewModels;

/// <summary>
/// The local API's way into the editor (<see cref="IDeckEditor"/>): changes go the same way as those made by hand, so
/// they show on the canvas, are saved and, on the device being edited, can be undone.
/// </summary>
public partial class MainViewModel : IDeckEditor
{
    private const int MaxApiText = 500;

    public Task<IReadOnlyList<ApiAction>> GetActionsAsync() => OnUi<IReadOnlyList<ApiAction>>(() =>
        [.. _actionsByKey.Values
            .Where(static action => action.ShowInPalette && !action.IsMultiActionScaffold && !IsFolderAction(action))
            .Select(DescribeAction)
            .OrderBy(static action => action.Plugin, StringComparer.OrdinalIgnoreCase)
            .ThenBy(static action => action.Name, StringComparer.OrdinalIgnoreCase)]);

    public async Task<ApiLayout> GetLayoutAsync(string layoutId)
    {
        var shown = await _deviceHostService.GetShownLayoutsAsync().ConfigureAwait(false);
        return await OnUi(() =>
        {
            var layout = LayoutForApi(layoutId);
            return DescribeLayout(layout, shown.GetValueOrDefault(layout.DeviceId) == layout.Id, withControls: true);
        }).ConfigureAwait(false);
    }

    public Task<ApiChangeResult> SetControlAsync(string layoutId, string controlId, ApiControlChange change) => OnUi(() =>
    {
        ArgumentNullException.ThrowIfNull(change);
        var layout = LayoutForApi(layoutId);
        var control = ControlForApi(layout, controlId);
        var before = layout.GetModel(control.Id);
        MustNotHoldFolder(before, control);
        if (change is { Action: not null, Workflow: not null })
        {
            throw new ApiException(400, "Give either 'action' or 'workflow', not both.");
        }

        string? note = null;
        ControlBinding after;
        if (change.Workflow is { } given)
        {
            MustReplace(change, before, control, before?.ActionKind == ProfileActionKind.Workflow);
            var scaffold = _actionsByKey[EditorActionIds.Key(EditorActionIds.BuiltInPluginId, SystemPlugins.WorkflowAction.ActionId)];
            if (!scaffold.FitsControl(control))
            {
                throw new ApiException(400, $"'{control.Id}' can't have a workflow: it takes no input.");
            }

            var workflow = ToWorkflow(given, before?.Workflow, out note);
            after = new ControlBinding(control.Id, ProfileActionKind.Workflow, scaffold.ToActionReference(), before?.Appearance ?? new ControlAppearance(), []) { Workflow = workflow };
        }
        else
        {
            var key = change.Action?.Trim() ?? (before is null ? null : EditorActionIds.Key(before.Action.PluginId, before.Action.ActionId));
            var sameAction = before is { ActionKind: ProfileActionKind.Single } && string.Equals(key, EditorActionIds.Key(before.Action.PluginId, before.Action.ActionId), StringComparison.OrdinalIgnoreCase);
            if (change.Action is null && before is not null && !sameAction)
            {
                // A Multi Action or workflow: only its look can change without saying what it should do.
                if (change.Settings is not null)
                {
                    throw new ApiException(400, $"'{control.Id}' has a {KindOf(before.ActionKind)}; send 'workflow' to change what it does.");
                }

                after = before;
            }
            else
            {
                var action = ActionForApi(key ?? EditorActionIds.Key(EditorActionIds.BuiltInPluginId, EditorActionIds.DisplayContent), forStep: false);
                if (!action.FitsControl(control))
                {
                    throw new ApiException(400, $"{action.Name} doesn't fit on '{control.Id}'. It needs: {CapabilityFormatter.Format(action.Action.RequiredInputs, "any input")}; {CapabilityFormatter.Format(action.Action.RequiredOutputs, "no display")}.");
                }

                MustReplace(change, before, control, sameAction || before is null);
                var settings = SettingsFor(action, change.Settings, sameAction ? before!.Action.Settings : null);
                after = new ControlBinding(control.Id, ProfileActionKind.Single, action.ToActionReference(settings), before?.Appearance ?? new ControlAppearance(), []);
            }
        }

        after = after with { Appearance = AppearanceFor(change, after.Appearance) };
        ChangeFromApi(layout, control, after);
        StatusMessage = $"{ApiActor} changed {control.DisplayName}{Where(layout)}.";
        return new ApiChangeResult(DescribeBinding(after), before is null || SameBinding(before, after) ? null : DescribeBinding(before)) { Note = note };
    });

    public Task<ApiChangeResult> ClearControlAsync(string layoutId, string controlId) => OnUi(() =>
    {
        var layout = LayoutForApi(layoutId);
        var control = ControlForApi(layout, controlId);
        var before = layout.GetModel(control.Id);
        MustNotHoldFolder(before, control);
        if (before is null)
        {
            return new ApiChangeResult(null, null);
        }

        ChangeFromApi(layout, control, null);
        StatusMessage = $"{ApiActor} cleared {control.DisplayName}{Where(layout)}.";
        return new ApiChangeResult(null, DescribeBinding(before));
    });

    public Task<ApiLayout> CreateProfileAsync(string deviceId, string name) => OnUi(() =>
    {
        var clean = NameForApi(name);
        ProfileItemViewModel profile;
        if (SelectedDevice is { } edited && SameId(edited.Id, deviceId))
        {
            profile = CreateProfile(clean);
        }
        else
        {
            var device = DeviceOf(deviceId) ?? throw new ApiException(404, $"There is no device '{deviceId}'.");
            if (!_otherDeviceProfiles.Any(other => SameId(other.DeviceId, device.Id)))
            {
                // Its first profile: the device would show it at once, so it gets the empty one the editor makes, too.
                _otherDeviceProfiles.Add(new ProfileItemViewModel($"profile.{Guid.NewGuid():N}"[..20], "Default", device.Id));
            }

            profile = new ProfileItemViewModel($"profile.{Guid.NewGuid():N}"[..20], clean, device.Id);
            _otherDeviceProfiles.Add(profile);
            SyncProfilesToHost();
        }

        StatusMessage = $"{ApiActor} created the profile {profile.Name}.";
        _changeLog?.AddLayout(profile.Id);
        return DescribeLayout(profile, shown: false, withControls: false);
    });

    public Task<ApiLayout> AddPageAsync(string layoutId, string? name) => OnUi(() =>
    {
        var root = LayoutForApi(layoutId).RootProfile;
        var number = root.PageLayouts.Count + 1;
        var page = new ProfileItemViewModel(NewLayoutId(root, "page"), string.IsNullOrWhiteSpace(name) ? $"Page {number}" : NameForApi(name), root.DeviceId)
        {
            ParentId = root.Id,
            Kind = ProfileKinds.Page,
            Owner = root,
        };
        root.Layouts.Add(page);
        RefreshPageTabs();
        SyncProfilesToHost();
        StatusMessage = $"{ApiActor} added page {number} to {root.Name}.";
        _changeLog?.AddLayout(page.Id);
        return DescribeLayout(page, shown: false, withControls: false);
    });

    // ---------------------------------------------------------------- finding things

    private static async Task<T> OnUi<T>(Func<T> work) =>
        Dispatcher.UIThread.CheckAccess() ? work() : await Dispatcher.UIThread.InvokeAsync(work);

    private ProfileItemViewModel LayoutForApi(string layoutId) =>
        EveryLayout.FirstOrDefault(layout => SameId(layout.Id, layoutId)) ?? throw new ApiException(404, $"There is no layout '{layoutId}'. List them with GET /api/v1/layouts.");

    private PhysicalControl ControlForApi(ProfileItemViewModel layout, string controlId)
    {
        var device = DeviceOf(layout.DeviceId) ?? throw new ApiException(409, $"The device of '{layout.Name}' isn't in DeckHost's device list.");
        return device.Controls.FirstOrDefault(control => SameId(control.Id, controlId))
            ?? throw new ApiException(404, $"{device.Name} has no control '{controlId}'. Controls: {string.Join(", ", device.Controls.Select(static control => control.Id))}.");
    }

    private ActionItemViewModel ActionForApi(string key, bool forStep)
    {
        if (!_actionsByKey.TryGetValue(key.Trim(), out var action))
        {
            throw new ApiException(404, $"There is no action '{key}'. Find one with GET /api/v1/actions?search=…; its plugin may be missing or turned off.");
        }

        if (IsFolderAction(action))
        {
            throw new ApiException(400, "Folders are made in DeckHost's editor. A page (POST /api/v1/layouts/<id>/pages) gives more room too.");
        }

        if (action.IsMultiActionScaffold)
        {
            throw new ApiException(400, "Send a 'workflow' for several actions on one control.");
        }

        return !forStep || action.CanBeWorkflowStep ? action : throw new ApiException(400, $"{action.Name} can't be part of a workflow.");
    }

    private static bool IsFolderAction(ActionItemViewModel action) =>
        action.PluginId == EditorActionIds.BuiltInPluginId && action.Id == SystemPlugins.FolderAction.ActionId;

    private static void MustNotHoldFolder(ControlBinding? binding, PhysicalControl control)
    {
        if (FolderIdOf(binding) is not null)
        {
            throw new ApiException(409, $"'{control.Id}' opens a folder, which would be lost with its keys. Change it in DeckHost's editor.");
        }
    }

    private static void MustReplace(ApiControlChange change, ControlBinding? before, PhysicalControl control, bool sameKind)
    {
        if (before is not null && !sameKind && !change.Replace)
        {
            throw new ApiException(409, $"'{control.Id}' already has {before.Action.ActionName}. Send 'replace': true to put this over it.");
        }
    }

    private static string NameForApi(string name) =>
        name.Trim() is { Length: > 0 and <= 100 } clean ? clean : throw new ApiException(400, "A name is 1 to 100 characters.");

    private string Where(ProfileItemViewModel layout) => ReferenceEquals(layout, SelectedProfile) ? string.Empty : $" on {layout.Name}";

    // ---------------------------------------------------------------- changing

    private void ChangeFromApi(ProfileItemViewModel layout, PhysicalControl control, ControlBinding? binding)
    {
        _changeLog?.Add(new DeckChange(layout.Id, control.Id, layout.GetModel(control.Id), binding));
        if (ReferenceEquals(layout, SelectedProfile))
        {
            ApplyBinding(control.Id, binding);
            return;
        }

        // The history belongs to the device being edited.
        if (SelectedDevice is { } device && SameId(device.Id, layout.DeviceId))
        {
            RecordBindingChange(layout, control.Id, binding);
        }

        PutOn(layout, control.Id, binding);
        SyncProfilesToHost();
    }

    private static ActionSettings? SettingsFor(ActionItemViewModel action, IReadOnlyDictionary<string, string>? given, ActionSettings? before)
    {
        var settings = before ?? action.DefaultSettings;
        foreach (var (key, value) in given ?? new Dictionary<string, string>())
        {
            var at = key.IndexOf('@');
            var definition = action.SettingDefinitions.FirstOrDefault(definition => definition.Key == key)
                ?? (at > 0 ? action.SettingDefinitions.FirstOrDefault(definition => definition.PerInput && definition.Key == key[..at]) : null);
            if (definition is null)
            {
                // The usual mistake: the text every control can have, given as a setting of the action.
                var ownText = key.Equals("text", StringComparison.OrdinalIgnoreCase) ? " For the control's own text, use 'text' next to 'action', not in 'settings'." : string.Empty;
                throw new ApiException(400, (action.SettingDefinitions.Count == 0
                    ? action.Action.HasSettingsPage ? $"{action.Name} is set up on its own page in DeckHost's editor, not here." : $"{action.Name} has no settings."
                    : $"{action.Name} has no setting '{key}'. Settings: {string.Join(", ", action.SettingDefinitions.Select(static definition => definition.Key))}.") + ownText);
            }

            if (definition.Kind == ActionSettingKind.Secret && value == ApiText.Hidden)
            {
                continue;
            }

            Check(definition, value);
            settings = settings.With(key, value);
        }

        return settings;
    }

    private static void Check(ActionSettingDefinition definition, string value)
    {
        if (value.Length == 0)
        {
            return;
        }

        if (definition is { Kind: ActionSettingKind.Choice, Options: { Count: > 0 } options } && options.All(option => option.Value != value))
        {
            throw new ApiException(400, $"'{definition.Key}' can't be '{value}'. It is one of: {string.Join(", ", options.Select(static option => option.Value))}.");
        }

        if (definition is { Kind: ActionSettingKind.Number, Range: { } range } &&
            (!double.TryParse(value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var number) || !range.Contains(number)))
        {
            throw new ApiException(400, $"'{definition.Key}' is a number from {range.Format(range.Minimum)} to {range.Format(range.Maximum)}.");
        }

        if (definition.Kind == ActionSettingKind.Toggle && !bool.TryParse(value, out _))
        {
            throw new ApiException(400, $"'{definition.Key}' is true or false.");
        }
    }

    private static ControlAppearance AppearanceFor(ApiControlChange change, ControlAppearance appearance)
    {
        if (change.Text is { } text)
        {
            if (text.Length > MaxApiText)
            {
                throw new ApiException(400, $"The text is at most {MaxApiText} characters.");
            }

            appearance = appearance with { Text = text.Length == 0 ? null : text };
        }

        if (change.TextColor is { } textColor)
        {
            appearance = appearance with { TextStyle = (appearance.TextStyle ?? new TextStyle()) with { Color = ColorForApi(textColor) } };
        }

        if (change.BackgroundColor is { } background)
        {
            appearance = appearance with { BackgroundColor = ColorForApi(background) };
        }

        return change.ShowTile is { } tile ? appearance with { ShowTile = tile } : appearance;
    }

    private static string? ColorForApi(string color) =>
        color.Length == 0 ? null
        : ColorPattern().IsMatch(color.Trim()) ? color.Trim()
        : throw new ApiException(400, $"'{color}' isn't a color; use #RRGGBB.");

    [GeneratedRegex("^#([0-9A-Fa-f]{6}|[0-9A-Fa-f]{8})$")]
    private static partial Regex ColorPattern();

    /// <summary>The workflow a request describes, checked like an imported one and laid out from left to right.</summary>
    private Workflow ToWorkflow(ApiWorkflow given, Workflow? before, out string? note)
    {
        var nodes = (given.Nodes ?? []).Select((node, index) =>
        {
            var id = string.IsNullOrWhiteSpace(node.Id) ? $"n{index + 1}" : node.Id.Trim();
            var kind = node.Kind?.Trim() ?? (node.Action is null ? string.Empty : WorkflowNodeKinds.Action);
            if (!WorkflowNodeKinds.All.Contains(kind))
            {
                throw new ApiException(400, $"Node '{id}' has the unknown kind '{kind}'. Kinds: {string.Join(", ", WorkflowNodeKinds.All)}.");
            }

            var definitions = kind == WorkflowNodeKinds.Action ? WorkflowNodeTypes.ActionFailureSettings : WorkflowNodeTypes.Of(kind).Settings;
            foreach (var (key, value) in node.Settings ?? new Dictionary<string, string>())
            {
                if (definitions.FirstOrDefault(definition => definition.Key == key) is { } definition)
                {
                    Check(definition, value);
                }
                else if (!(kind == WorkflowNodeKinds.Switch && key == WorkflowKeys.Cases))
                {
                    throw new ApiException(400, $"A {kind} node has no setting '{key}'. Settings: {string.Join(", ", definitions.Select(static definition => definition.Key))}.");
                }
            }

            ActionReference? action = null;
            if (kind == WorkflowNodeKinds.Action)
            {
                var item = ActionForApi(node.Action ?? throw new ApiException(400, $"Node '{id}' needs an 'action'."), forStep: true);
                var kept = before?.Find(id)?.Action is { } old && string.Equals(EditorActionIds.Key(old.PluginId, old.ActionId), item.Key, StringComparison.OrdinalIgnoreCase) ? old.Settings : null;
                action = item.ToActionReference(SettingsFor(item, node.ActionSettings, kept));
            }

            return new WorkflowNode(id, kind)
            {
                Settings = node.Settings is { Count: > 0 } settings ? new ActionSettings(settings) : null,
                Action = action,
                Title = string.IsNullOrWhiteSpace(node.Title) ? null : node.Title.Trim(),
            };
        }).ToList();
        if (!nodes.Any(static node => node.Kind == WorkflowNodeKinds.Trigger))
        {
            throw new ApiException(400, "A workflow starts at a trigger node; add one, e.g. { \"id\": \"n1\", \"kind\": \"trigger\", \"settings\": { \"on\": \"down\" } }.");
        }

        var whileRunning = given.WhileRunning ?? before?.WhileRunning ?? WorkflowConcurrency.Restart;
        if (!WorkflowConcurrency.All.Contains(whileRunning))
        {
            throw new ApiException(400, $"'whileRunning' is one of: {string.Join(", ", WorkflowConcurrency.All)}.");
        }

        var links = (given.Links ?? []).Select(static link => new WorkflowLink(link.From ?? string.Empty, string.IsNullOrWhiteSpace(link.Port) ? WorkflowPorts.Next : link.Port, link.To ?? string.Empty)).ToList();
        var workflow = WorkflowFile.Check(new Workflow { Name = given.Name ?? before?.Name, Nodes = nodes, Links = links, WhileRunning = whileRunning }, out var error)
            ?? throw new ApiException(400, error ?? "That workflow can't be used.");
        var dropped = links.Except(workflow.Links).Select(static link => $"{link.From}.{link.Port} → {link.To}").ToList();
        note = dropped.Count == 0 ? null : $"Left out links that lead nowhere, use an output the node doesn't have, or close a loop: {string.Join(", ", dropped)}.";
        return WorkflowFlowOrder.Arrange(workflow);
    }

    // ---------------------------------------------------------------- describing

    private static ApiAction DescribeAction(ActionItemViewModel action) => new(
        action.Key,
        action.Name,
        action.PluginName,
        action.Description,
        [.. Enum.GetValues<InputCapabilities>()
            .Where(flag => flag is not InputCapabilities.None and not InputCapabilities.All && action.Action.RequiredInputs.HasFlag(flag))
            .Select(static flag => flag.ToString().ToLowerInvariant())],
        action.Action.RequiredOutputs != OutputCapabilities.None,
        action.Action.HasSettingsPage,
        [.. action.SettingDefinitions.Select(LocalApi.Describe)]);

    private ApiLayout DescribeLayout(ProfileItemViewModel layout, bool shown, bool withControls) => new(
        layout.Id,
        layout.Name,
        layout.DeviceId,
        layout.Kind ?? "profile",
        layout.ParentId,
        shown,
        withControls ? [.. layout.ToModel().Bindings.OrderBy(static binding => binding.ControlId, StringComparer.Ordinal).Select(DescribeBinding)] : null);

    private static string KindOf(ProfileActionKind kind) => kind switch
    {
        ProfileActionKind.MultiAction => "multi-action",
        ProfileActionKind.MultiActionSwitch => "multi-action-switch",
        ProfileActionKind.KeyLogic => "key-logic",
        ProfileActionKind.Workflow => "workflow",
        _ => "action",
    };

    private ApiAssignment DescribeBinding(ControlBinding binding) => new(binding.ControlId, KindOf(binding.ActionKind), EditorActionIds.Key(binding.Action.PluginId, binding.Action.ActionId), binding.Action.ActionName)
    {
        Settings = VisibleSettings(binding.Action),
        Text = binding.Appearance.Text,
        TextColor = binding.Appearance.TextStyle?.Color,
        BackgroundColor = binding.Appearance.BackgroundColor,
        ShowTile = binding.Appearance.ShowTile ? true : null,
        Steps = binding.ActionKind is ProfileActionKind.Single or ProfileActionKind.Workflow
            ? null
            : [.. binding.Steps.OrderBy(static step => step.Order).Select(step => new ApiStep(EditorActionIds.Key(step.Action.PluginId, step.Action.ActionId), step.Action.ActionName, step.Group, step.DelayMs, VisibleSettings(step.Action)))],
        Workflow = binding.Workflow is not { } workflow ? null : new ApiWorkflow(
            [.. workflow.Nodes.Select(node => new ApiWorkflowNode(
                node.Id,
                node.Kind,
                node.Settings is { Count: > 0 } ? node.Settings : null,
                node.Action is { } action ? EditorActionIds.Key(action.PluginId, action.ActionId) : null,
                node.Action is { } reference ? VisibleSettings(reference) : null,
                node.Title))],
            [.. workflow.Links.Select(static link => new ApiWorkflowLink(link.From, link.To, link.Port))])
        {
            Name = workflow.Name,
            WhileRunning = workflow.WhileRunning,
        },
    };

    /// <summary>
    /// The settings without secret values. An action whose plugin isn't loaded can't say which of its settings are
    /// secret, so none of its values are shown.
    /// </summary>
    private IReadOnlyDictionary<string, string>? VisibleSettings(ActionReference reference)
    {
        if (reference.Settings is not { Count: > 0 } settings)
        {
            return null;
        }

        var definitions = _actionsByKey.GetValueOrDefault(EditorActionIds.Key(reference.PluginId, reference.ActionId))?.SettingDefinitions;
        return settings.ToDictionary(
            static pair => pair.Key,
            pair => definitions?.FirstOrDefault(definition => definition.Key == pair.Key.Split('@')[0]) is { Kind: not ActionSettingKind.Secret } ? pair.Value : pair.Value.Length == 0 ? string.Empty : ApiText.Hidden,
            StringComparer.Ordinal);
    }
}
