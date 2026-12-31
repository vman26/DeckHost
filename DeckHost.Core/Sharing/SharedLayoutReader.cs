using System.Text.Json;
using DeckHost.Contracts.Models;

namespace DeckHost.Core.Sharing;

/// <summary>
/// Reads shared layouts from somewhere else. They were reviewed, but nothing depends on that here: only known parts are taken over,
/// no picture or file on this computer or a network share is pointed at, icons can only draw, and a workflow that starts by itself
/// comes turned off.
/// </summary>
public static class SharedLayoutReader
{
    public const int MostLayouts = 50;
    public const int MostBindings = 1000;

    /// <summary>The layouts of a catalog (<c>layouts.json</c>); one that can't be used is left out.</summary>
    public static IReadOnlyList<SharedLayout> ReadCatalog(Stream json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Object || !document.RootElement.TryGetProperty("layouts", out var layouts) || layouts.ValueKind != JsonValueKind.Array)
            {
                throw new SharedLayoutException(T("The list of shared layouts can't be read."));
            }

            var read = new List<SharedLayout>();
            foreach (var element in layouts.EnumerateArray())
            {
                try
                {
                    read.Add(Read(element));
                }
                catch (SharedLayoutException)
                {
                    // Made by a newer DeckHost, or damaged: the others are still there.
                }
            }

            return read;
        }
        catch (JsonException ex)
        {
            throw new SharedLayoutException(T("The list of shared layouts can't be read."), ex);
        }
    }

    public static SharedLayout Read(JsonElement element)
    {
        SharedLayout? layout;
        try
        {
            layout = element.Deserialize<SharedLayout>(SharedLayout.Json);
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException or NotSupportedException)
        {
            throw new SharedLayoutException(T("This shared layout can't be read."), ex);
        }

        if (layout is null || layout.Format != SharedLayout.FormatName || string.IsNullOrWhiteSpace(layout.Name) || layout.Layouts is not { Count: > 0 and <= MostLayouts }
            || layout.Layouts.Any(static one => one is not { Id.Length: > 0, Bindings.Count: <= MostBindings }) || !layout.Layouts[0].IsRoot
            || layout.Layouts.Skip(1).Any(static one => one.Kind is not (ProfileKinds.Page or ProfileKinds.Folder))
            || layout.Layouts.DistinctBy(static one => one.Id).Count() != layout.Layouts.Count)
        {
            throw new SharedLayoutException(T("This shared layout can't be read."));
        }

        if (layout.Version > SharedLayout.CurrentVersion)
        {
            throw new SharedLayoutException(T("This layout was shared by a newer DeckHost. Update DeckHost to use it."));
        }

        var icons = (layout.Icons ?? new Dictionary<string, string>()).Where(static icon => SharedLayout.IsIconPath(icon.Key) && SharedSvg.IsPlain(icon.Value))
            .ToDictionary(static icon => icon.Key, static icon => icon.Value, StringComparer.Ordinal);
        return layout with
        {
            Author = layout.Author ?? string.Empty,
            Description = layout.Description ?? string.Empty,
            Icons = icons,
            SharedWorkflows = [.. (layout.SharedWorkflows ?? []).Where(static workflow => workflow is { Id.Length: > 0 }).Select(Read)],
            Layouts = [.. layout.Layouts.Select(one => Read(one, icons))],
        };
    }

    private static DeviceProfile Read(DeviceProfile layout, Dictionary<string, string> icons) => layout with
    {
        Name = layout.Name ?? string.Empty,
        Background = layout.Background is { } background
            ? background with { ImagePath = null, Layers = background.Layers?.Where(static layer => layer is { ImagePath: null, Kind: not null }).ToList() }
            : null,
        AutoSwitchApps = layout.AutoSwitchApps?.Where(static app => !string.IsNullOrWhiteSpace(app)).ToList(),
        Bindings = [.. layout.Bindings
            .Where(static binding => binding is { ControlId.Length: > 0 } && IsAction(binding.Action))
            .Select(binding => binding with
            {
                Action = Read(binding.Action),
                Appearance = (binding.Appearance ?? new ControlAppearance()) with
                {
                    ImagePath = null,
                    IconPath = binding.Appearance?.IconPath is { } icon && icons.ContainsKey(icon) ? icon : null,
                },
                Steps = [.. (binding.Steps ?? []).Where(static step => step is not null && IsAction(step.Action)).Select(static step => step with { Action = Read(step.Action) })],
                Workflow = binding.Workflow is { } workflow ? TurnedOff(Read(workflow)) : null,
            })],
    };

    private static Workflow Read(Workflow workflow)
    {
        var nodes = (workflow.Nodes ?? []).Where(static node => node is { Id.Length: > 0, Kind.Length: > 0 } && (node.Action is null || IsAction(node.Action)))
            .Select(static node => node.Action is { } action ? node with { Action = Read(action) } : node).ToList();
        return workflow with
        {
            Nodes = nodes,
            Links = [.. (workflow.Links ?? []).Where(link => link is { Port: not null } && nodes.Any(node => node.Id == link.From) && nodes.Any(node => node.Id == link.To))],
            WhileRunning = workflow.WhileRunning ?? WorkflowConcurrency.Parallel,
        };
    }

    /// <summary>Something that starts by itself waits for the user to turn it on (Automations).</summary>
    private static Workflow TurnedOff(Workflow workflow) => StartsByItself(workflow) ? workflow with { IsOff = true } : workflow;

    /// <summary>Whether a workflow starts without its control being used.</summary>
    public static bool StartsByItself(Workflow workflow)
    {
        ArgumentNullException.ThrowIfNull(workflow);
        return workflow.Nodes.Any(static node => node.Kind == WorkflowNodeKinds.Trigger && WorkflowTriggers.IsEvent(node.EffectiveSettings.Get(WorkflowKeys.On)));
    }

    private static bool IsAction(ActionReference? action) => action is { PluginId.Length: > 0, ActionId.Length: > 0 };

    /// <summary>Without files on a network share: looking at one tells the other computer who is signed in here.</summary>
    private static ActionReference Read(ActionReference action) => action with
    {
        PluginName = action.PluginName ?? action.PluginId,
        ActionName = action.ActionName ?? action.ActionId,
        Settings = action.Settings is { } settings ? new ActionSettings(settings.Where(static setting => !IsNetworkFile(setting.Value))) : null,
    };

    private static bool IsNetworkFile(string value)
    {
        var start = value.TrimStart(' ', '"', '\'');
        return start.Length > 1 && start[0] is '\\' or '/' && start.Length > 1 && start[1] is '\\' or '/' || start.StartsWith("file:", StringComparison.OrdinalIgnoreCase);
    }
}
