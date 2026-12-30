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
                var settings = SettingsFor(action, change.Settings, sameAction ? before!.Action.Settings : change.Settings is { Count: > 0 } ? null : action.NewControlSettings);
                after = new ControlBinding(control.Id, ProfileActionKind.Single, action.ToActionReference(settings), before?.Appearance ?? new ControlAppearance(), []);
            }
        }

        after = after with { Appearance = AppearanceFor(change, after.Appearance) };
        ChangeFromApi(layout, control, after);
        StatusMessage = $"{ApiActor} changed {control.DisplayName}{Where(layout)}.";
        return new ApiChangeResult(DescribeBinding(after, layout), before is null || SameBinding(before, after) ? null : DescribeBinding(before, layout)) { Note = note };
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

        var described = DescribeBinding(before, layout);
        ChangeFromApi(layout, control, null);
        StatusMessage = $"{ApiActor} cleared {control.DisplayName}{Where(layout)}.";
        return new ApiChangeResult(null, described);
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
            PageName = string.IsNullOrWhiteSpace(name) ? null : NameForApi(name),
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
        if (!_actionsByKey.TryGetValue(SystemPlugins.OldSoundApp.UpgradeKey(key.Trim()), out var action))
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
        ChangeOn(layout, control.Id, binding);
    }

    /// <summary>Changes a control of any layout, shown or not, also of another device.</summary>
    private void ChangeOn(ProfileItemViewModel layout, string controlId, ControlBinding? binding)
    {
        if (ReferenceEquals(layout, SelectedProfile))
        {
            ApplyBinding(controlId, binding);
            return;
        }

        // The history belongs to the device being edited.
        if (SelectedDevice is { } device && SameId(device.Id, layout.DeviceId))
        {
            RecordBindingChange(layout, controlId, binding);
        }

        PutOn(layout, controlId, binding);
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

        if (change.Look is { } look)
        {
            appearance = LookFor(look, appearance);
        }

        return change.ShowTile is { } tile ? appearance with { ShowTile = tile } : appearance;
    }

    private const double SmallestText = 6;
    private const double LargestText = 200;
    private const double RoundestCorners = 50;

    private static readonly string[] ImageTypes = [".png", ".jpg", ".jpeg", ".gif", ".bmp", ".webp", ".svg"];

    /// <summary>The look with what is given changed. The icon is a file by now (<see cref="ApiIcons.FileOfAsync"/>).</summary>
    private static ControlAppearance LookFor(ApiLook look, ControlAppearance appearance)
    {
        if (look.Icon is { } icon)
        {
            appearance = appearance with { IconPath = OrNull(icon) };
        }

        if (look.Image is { } image)
        {
            // Not a file of another computer: opening one can give away who is signed in here.
            var path = image.Trim();
            if (path.Length > 0 && (!System.IO.Path.IsPathFullyQualified(path) || path.StartsWith(@"\\", StringComparison.Ordinal) || path.StartsWith("//", StringComparison.Ordinal) ||
                                    !ImageTypes.Contains(System.IO.Path.GetExtension(path), StringComparer.OrdinalIgnoreCase) || !System.IO.File.Exists(path)))
            {
                throw new ApiException(400, $"'{image}' isn't a picture on this computer. Give its full path ({string.Join(", ", ImageTypes)}).");
            }

            appearance = appearance with { ImagePath = OrNull(path) };
        }

        if (look.ImageFit is { } fit)
        {
            appearance = appearance with { ImageFit = fit.Length == 0 ? null : OneOf("imageFit", fit, ImageFits.Auto, ImageFits.Fill, ImageFits.Fit, ImageFits.Stretch) };
        }

        var text = appearance.TextStyle ?? new TextStyle();
        text = text with
        {
            Size = look.TextSize is { } size ? size == 0 ? null : (float)InRange("textSize", size, SmallestText, LargestText) : text.Size,
            FontFamily = look.Font is { } font ? OrNull(font) : text.FontFamily,
            Bold = look.Bold ?? text.Bold,
            Italic = look.Italic ?? text.Italic,
            Horizontal = look.TextAlign is { } align ? Named<TextHorizontalAlignment>("textAlign", align) : text.Horizontal,
            Vertical = look.TextPosition is { } position ? Named<TextVerticalAlignment>("textPosition", position) : text.Vertical,
            Wrap = look.Wrap ?? text.Wrap,
        };
        var tile = appearance.Tile ?? new TileStyle();
        tile = tile with
        {
            From = look.TileFrom is { } from ? ColorForApi(from) : tile.From,
            To = look.TileTo is { } to ? ColorForApi(to) : tile.To,
            CornerPercent = look.TileCorners is { } corners ? InRange("tileCorners", corners, 0, RoundestCorners) : tile.CornerPercent,
        };
        return appearance with { TextStyle = text == new TextStyle() ? null : text, Tile = tile == new TileStyle() ? null : tile };
    }

    private static string? OrNull(string text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    private static string OneOf(string name, string value, params string[] choices) =>
        choices.FirstOrDefault(choice => string.Equals(choice, value.Trim(), StringComparison.OrdinalIgnoreCase)) ?? throw new ApiException(400, $"'{name}' is one of: {string.Join(", ", choices)}.");

    private static T? Named<T>(string name, string value) where T : struct, Enum =>
        value.Length == 0 ? null : Enum.Parse<T>(OneOf(name, value, [.. Enum.GetNames<T>().Select(static one => one.ToLowerInvariant())]), ignoreCase: true);

    private static double InRange(string name, double value, double lowest, double highest) =>
        value >= lowest && value <= highest ? value : throw new ApiException(400, $"'{name}' goes from {lowest} to {highest}.");

    private static string? ColorForApi(string color) =>
        color.Length == 0 ? null
        : ColorPattern().IsMatch(color.Trim()) ? color.Trim()
        : throw new ApiException(400, $"'{color}' isn't a color; use #RRGGBB.");

    [GeneratedRegex("^#([0-9A-Fa-f]{6}|[0-9A-Fa-f]{8})$")]
    private static partial Regex ColorPattern();

    /// <summary>The workflow a request describes, checked like an imported one and laid out from left to right.</summary>
    private Workflow ToWorkflow(ApiWorkflow given, Workflow? before, out string? note)
    {
        var nodes = (given.Nodes ?? []).Select((node, index) => ToNode(node, string.IsNullOrWhiteSpace(node.Id) ? $"n{index + 1}" : node.Id.Trim(), before)).ToList();
        if (!nodes.Any(static node => node.Kind == WorkflowNodeKinds.Trigger))
        {
            throw new ApiException(400, "A workflow starts at a trigger node; add one, e.g. { \"id\": \"n1\", \"kind\": \"trigger\", \"settings\": { \"on\": \"down\" } }.");
        }

        var links = (given.Links ?? []).Select(ToLink).ToList();
        return WorkflowFlowOrder.Arrange(Checked(new Workflow { Name = given.Name ?? before?.Name, IsOff = before is { IsOff: true }, Nodes = nodes, Links = links, WhileRunning = WhileRunningFor(given.WhileRunning, before) }, out note));
    }

    private static string WhileRunningFor(string? given, Workflow? before)
    {
        var whileRunning = given ?? before?.WhileRunning ?? WorkflowConcurrency.Restart;
        return WorkflowConcurrency.All.Contains(whileRunning) ? whileRunning : throw new ApiException(400, $"'whileRunning' is one of: {string.Join(", ", WorkflowConcurrency.All)}.");
    }

    private static WorkflowLink ToLink(ApiWorkflowLink link) => new(link.From ?? string.Empty, string.IsNullOrWhiteSpace(link.Port) ? WorkflowPorts.Next : link.Port, link.To ?? string.Empty);

    /// <summary>The workflow, checked like an imported one; the note names the links that can't be.</summary>
    private static Workflow Checked(Workflow given, out string? note)
    {
        var workflow = WorkflowFile.Check(given, out var error) ?? throw new ApiException(400, error ?? "That workflow can't be used.");
        var dropped = given.Links.Except(workflow.Links).Select(static link => $"{link.From}.{link.Port} → {link.To}").ToList();
        note = dropped.Count == 0 ? null : $"Left out links that lead nowhere, use an output the node doesn't have, or close a loop: {string.Join(", ", dropped)}.";
        return workflow;
    }

    /// <param name="before">The workflow it replaces: a node with the same id and action keeps the settings that aren't given.</param>
    private WorkflowNode ToNode(ApiWorkflowNode node, string id, Workflow? before)
    {
        var kind = node.Kind?.Trim() ?? (node.Action is null ? string.Empty : WorkflowNodeKinds.Action);
        if (!WorkflowNodeKinds.All.Contains(kind))
        {
            throw new ApiException(400, $"Node '{id}' has the unknown kind '{kind}'. Kinds: {string.Join(", ", WorkflowNodeKinds.All)}.");
        }

        foreach (var (key, value) in node.Settings ?? new Dictionary<string, string>())
        {
            CheckNodeSetting(id, kind, key, value);
        }

        ActionReference? action = null;
        if (kind == WorkflowNodeKinds.Action)
        {
            var item = ActionForApi(node.Action ?? throw new ApiException(400, $"Node '{id}' needs an 'action'."), forStep: true);
            var kept = before?.Find(id)?.Action is { } old && string.Equals(KeyOf(old), item.Key, StringComparison.OrdinalIgnoreCase) ? old.Settings : null;
            var stepSettings = SettingsFor(item, node.ActionSettings, kept);
            if (item.WorksAloneWith(stepSettings ?? ActionSettings.Empty))
            {
                throw new ApiException(400, $"{item.Name} can't be part of a workflow with these settings: it fills itself or shows volume keys next to it.");
            }

            action = item.ToActionReference(stepSettings);
        }

        return new WorkflowNode(id, kind)
        {
            Settings = node.Settings is { Count: > 0 } settings ? new ActionSettings(settings) : null,
            Action = action,
            Title = string.IsNullOrWhiteSpace(node.Title) ? null : node.Title.Trim(),
        };
    }

    private static void CheckNodeSetting(string id, string kind, string key, string value)
    {
        var definitions = kind == WorkflowNodeKinds.Action ? WorkflowNodeTypes.ActionFailureSettings : WorkflowNodeTypes.Of(kind).Settings;
        if (definitions.FirstOrDefault(definition => definition.Key == key) is { } definition)
        {
            Check(definition, value);
        }
        else if (!(kind == WorkflowNodeKinds.Switch && key == WorkflowKeys.Cases))
        {
            throw new ApiException(400, $"Node '{id}': a {kind} node has no setting '{key}'. Settings: {string.Join(", ", definitions.Select(static definition => definition.Key))}.");
        }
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
        withControls ? [.. layout.ToModel().Bindings.OrderBy(static binding => binding.ControlId, StringComparer.Ordinal).Select(binding => DescribeBinding(binding, layout))] : null);

    private static string KindOf(ProfileActionKind kind) => kind switch
    {
        ProfileActionKind.MultiAction => "multi-action",
        ProfileActionKind.MultiActionSwitch => "multi-action-switch",
        ProfileActionKind.KeyLogic => "key-logic",
        ProfileActionKind.Workflow => "workflow",
        _ => "action",
    };

    private ApiAssignment DescribeBinding(ControlBinding binding, ProfileItemViewModel layout) => new(binding.ControlId, KindOf(binding.ActionKind), EditorActionIds.Key(binding.Action.PluginId, binding.Action.ActionId), binding.Action.ActionName)
    {
        Settings = VisibleSettings(binding.Action),
        Text = binding.Appearance.Text,
        TextColor = binding.Appearance.TextStyle?.Color,
        BackgroundColor = binding.Appearance.BackgroundColor,
        ShowTile = binding.Appearance.ShowTile ? true : null,
        Look = DescribeLook(binding.Appearance),
        PluginSettings = binding.ActionKind == ProfileActionKind.Single ? PluginSettingsOf(layout, binding.ControlId, binding.Action, step: null) : null,
        Steps = binding.ActionKind is ProfileActionKind.Single or ProfileActionKind.Workflow
            ? null
            : [.. binding.Steps.OrderBy(static step => step.Order).Select(step => new ApiStep(EditorActionIds.Key(step.Action.PluginId, step.Action.ActionId), step.Action.ActionName, step.Group, step.DelayMs, VisibleSettings(step.Action))
            {
                PluginSettings = PluginSettingsOf(layout, binding.ControlId, step.Action, step.Action.EffectiveSettings.Get(Core.Plugins.StepInstance.Key)),
            })],
        Workflow = binding.Workflow is { } workflow ? DescribeWorkflow(workflow) : null,
    };

    private ApiWorkflow DescribeWorkflow(Workflow workflow) => new(
        [.. workflow.Nodes.Select(node => new ApiWorkflowNode(
            node.Id,
            node.Kind,
            node.Settings is { Count: > 0 } ? node.Settings : null,
            KeyOf(node.Action),
            node.Action is { } reference ? VisibleSettings(reference) : null,
            node.Title))],
        [.. workflow.Links.Select(static link => new ApiWorkflowLink(link.From, link.To, link.Port))])
    {
        Name = workflow.Name,
        WhileRunning = workflow.WhileRunning,
    };

    /// <summary>What a Stream Deck plugin keeps for the control, with what looks secret hidden.</summary>
    private System.Text.Json.Nodes.JsonObject? PluginSettingsOf(ProfileItemViewModel layout, string controlId, ActionReference action, string? step) =>
        _pluginState?.GetControlSettings(new Core.Plugins.ControlSlot(layout.DeviceId, layout.Id, controlId), action.ActionId, step) is { } settings ? ApiSecrets.Hide(settings) : null;

    private static ApiLook? DescribeLook(ControlAppearance appearance)
    {
        var text = appearance.TextStyle;
        var look = new ApiLook
        {
            Icon = appearance.IconPath is { Length: > 0 } icon ? ApiIcons.NameOf(icon) : null,
            Image = appearance.ImagePath is { Length: > 0 } image ? image : null,
            ImageFit = appearance.ImageFit,
            TextSize = text?.Size,
            Font = text?.FontFamily,
            Bold = text is { Bold: true } ? true : null,
            Italic = text is { Italic: true } ? true : null,
            TextAlign = text?.Horizontal?.ToString().ToLowerInvariant(),
            TextPosition = text?.Vertical?.ToString().ToLowerInvariant(),
            Wrap = text is { Wrap: false } ? false : null,
            TileFrom = appearance.Tile?.From,
            TileTo = appearance.Tile?.To,
            TileCorners = appearance.Tile?.CornerPercent,
        };
        return look == new ApiLook() ? null : look;
    }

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
