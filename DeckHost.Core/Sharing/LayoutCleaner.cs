using System.Globalization;
using DeckHost.Contracts.Models;

namespace DeckHost.Core.Sharing;

/// <summary>Something that was left out of a shared layout.</summary>
/// <param name="LayoutId">The page or folder (its id before sharing); null for the layout as a whole.</param>
/// <param name="ControlId">The control; null for the page itself.</param>
/// <param name="What">What was left out, for the user.</param>
public sealed record LeftOut(string? LayoutId, string? ControlId, string What);

/// <summary>A layout without what is private in it, and what was left out.</summary>
public sealed record CleanedLayout(IReadOnlyList<DeviceProfile> Layouts, IReadOnlyList<Workflow> SharedWorkflows, IReadOnlyDictionary<string, string> Icons, IReadOnlyList<LeftOut> LeftOut);

/// <summary>
/// Makes a copy of a page or profile that anyone may see (pure). A setting only stays when DeckHost knows what it is for: passwords,
/// texts to type, own files and pictures, and the settings plugins keep themselves are left out, and so is any text with something
/// private in it (<see cref="PrivateText"/>). Ids are new ones, since the old ones can say when and where a layout was made.
/// </summary>
/// <param name="settingsOf">The settings an action declares; null when its plugin isn't loaded or keeps them itself.</param>
/// <param name="iconOf">The name ("set/icon") and SVG of a control's icon when it may be shared; null for any other.</param>
/// <param name="isNeverShared">Settings that are always left out: what someone lets a key type is theirs.</param>
public sealed class LayoutCleaner(
    PrivateText privateText,
    Func<ActionReference, IReadOnlyList<ActionSettingDefinition>?> settingsOf,
    Func<string, (string Name, string Svg)?> iconOf,
    Func<ActionReference, string, bool> isNeverShared)
{
    private readonly List<LeftOut> _leftOut = [];
    private readonly Dictionary<string, string> _icons = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _iconPaths = new(StringComparer.Ordinal);
    private Dictionary<string, string> _layoutIds = [];
    private Dictionary<string, string> _workflowIds = [];
    private string? _layoutId;
    private string? _controlId;

    /// <param name="layouts">The page or profile first (it becomes the first page), then its other pages and folders.</param>
    /// <param name="sharedWorkflows">The shared workflows they call.</param>
    public CleanedLayout Clean(IReadOnlyList<DeviceProfile> layouts, IReadOnlyList<Workflow> sharedWorkflows)
    {
        ArgumentNullException.ThrowIfNull(layouts);
        ArgumentNullException.ThrowIfNull(sharedWorkflows);
        _leftOut.Clear();
        _icons.Clear();
        _iconPaths.Clear();
        _layoutIds = Numbered(layouts.Select(static layout => layout.Id), "layout");
        _workflowIds = Numbered(sharedWorkflows.Select(static workflow => workflow.Id).OfType<string>(), "workflow");

        var cleaned = layouts.Select(Clean).ToList();
        _layoutId = _controlId = null;
        var workflows = sharedWorkflows.Where(static workflow => workflow.Id is not null).Select(workflow => Clean(workflow) with { Id = _workflowIds[workflow.Id!] }).ToList();
        return new CleanedLayout(cleaned, workflows, new Dictionary<string, string>(_icons, StringComparer.Ordinal), [.. _leftOut.Distinct()]);
    }

    private static Dictionary<string, string> Numbered(IEnumerable<string> ids, string name) =>
        ids.Distinct(StringComparer.Ordinal).Select((id, index) => (id, index)).ToDictionary(static pair => pair.id, pair => $"{name}.{(pair.index + 1).ToString(CultureInfo.InvariantCulture)}", StringComparer.Ordinal);

    private DeviceProfile Clean(DeviceProfile layout, int index)
    {
        _layoutId = layout.Id;
        _controlId = null;
        return layout with
        {
            Id = _layoutIds[layout.Id],
            Name = Text(layout.Name, T("its name")) ?? (layout.Kind == ProfileKinds.Folder ? T("Folder") : T($"Page {index + 1}")),
            PageName = Text(layout.PageName, T("its name")),
            DeviceId = string.Empty,
            ParentId = index > 0 && layout.ParentId is { } parent ? _layoutIds.GetValueOrDefault(parent, _layoutIds.Values.First()) : null,
            Kind = index == 0 ? null : layout.Kind,
            AutoSwitchApps = index == 0 ? Apps(layout.AutoSwitchApps) : null,
            Background = Clean(layout.Background),
            Bindings = [.. layout.Bindings.Select(Clean)],
        };
    }

    /// <summary>The apps by name. What a window's title has to be is left out: titles are names of documents and people.</summary>
    private List<string>? Apps(IReadOnlyList<string>? apps)
    {
        if (apps is not { Count: > 0 })
        {
            return null;
        }

        var kept = apps.Where(app => !app.Contains('|', StringComparison.Ordinal) && !privateText.IsIn(app)).ToList();
        if (kept.Count < apps.Count)
        {
            Leave(T("an app with a window title to switch on"));
        }

        return kept.Count > 0 ? kept : null;
    }

    private ProfileBackground? Clean(ProfileBackground? background)
    {
        if (background is null)
        {
            return null;
        }

        var layers = background.Layers?.Where(static layer => layer.ImagePath is null && BackgroundLayerKinds.Known.Contains(layer.Kind) && layer.Kind != BackgroundLayerKinds.Image).ToList();
        if (!string.IsNullOrWhiteSpace(background.ImagePath) || background.Layers?.Any(static layer => !string.IsNullOrWhiteSpace(layer.ImagePath)) == true)
        {
            Leave(T("the picture in the background"));
        }

        var clean = background with { ImagePath = null, Layers = layers is { Count: > 0 } ? layers : null };
        return clean.IsEmpty ? null : clean;
    }

    private ControlBinding Clean(ControlBinding binding)
    {
        _controlId = binding.ControlId;
        return binding with
        {
            Action = Clean(binding.Action),
            Appearance = Clean(binding.Appearance),
            Steps = [.. binding.Steps.Select(step => step with { Action = Clean(step.Action) })],
            Workflow = binding.Workflow is { } workflow ? Clean(workflow) : null,
        };
    }

    private ControlAppearance Clean(ControlAppearance appearance)
    {
        if (!string.IsNullOrWhiteSpace(appearance.ImagePath))
        {
            Leave(T("its picture"));
        }

        return appearance with
        {
            Text = Text(appearance.Text, T("its text")),
            ImagePath = null,
            IconPath = Icon(appearance.IconPath),
        };
    }

    private string? Icon(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        if (_iconPaths.TryGetValue(path, out var known))
        {
            return known;
        }

        if (iconOf(path) is not var (name, svg) || !SharedSvg.IsPlain(svg) || !SharedLayout.IsIconPath(SharedLayout.IconPathOf(name)))
        {
            Leave(T("its icon"));
            return null;
        }

        var shared = SharedLayout.IconPathOf(name);
        _icons[shared] = svg.Trim();
        return _iconPaths[path] = shared;
    }

    private ActionReference Clean(ActionReference action)
    {
        if (settingsOf(action) is not { } definitions)
        {
            Leave(T($"the settings of {action.ActionName}"));
            return action with { Settings = null };
        }

        var kept = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, value) in action.EffectiveSettings)
        {
            if (_layoutIds.TryGetValue(value, out var layoutId))
            {
                kept[key] = layoutId;
            }
            else if (value.Length > 0 && definitions.FirstOrDefault(definition => definition.Key == key.Split('@')[0]) is { } definition)
            {
                if (isNeverShared(action, definition.Key) || IsPrivate(definition, value))
                {
                    Leave(InSentence(T(definition.Label)));
                }
                else
                {
                    kept[key] = value;
                }
            }
        }

        return action with { Settings = kept.Count > 0 ? new ActionSettings(kept) : null };
    }

    private bool IsPrivate(ActionSettingDefinition definition, string value) => definition.Kind switch
    {
        ActionSettingKind.Secret => true,
        ActionSettingKind.Toggle or ActionSettingKind.Number or ActionSettingKind.Hotkey => false,
        ActionSettingKind.FilePath => privateText.IsOwnFile(value),
        ActionSettingKind.Text => privateText.IsIn(value) || Api.ApiSecrets.IsSecretName(definition.Key),
        _ => privateText.IsIn(value),
    };

    private Workflow Clean(Workflow workflow) => workflow with
    {
        Name = Text(workflow.Name, T("the workflow's name")),
        Nodes = [.. workflow.Nodes.Select(node => node with
        {
            Title = Text(node.Title, T("the name of a step")),
            Action = node.Action is { } action ? Clean(action) : null,
            Settings = node.Settings is { Count: > 0 } settings ? CleanNode(settings) : null,
        })],
    };

    private ActionSettings CleanNode(ActionSettings settings)
    {
        var kept = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, value) in settings)
        {
            if (key == WorkflowKeys.Workflow && _workflowIds.TryGetValue(value.Trim(), out var id))
            {
                kept[key] = id;
            }
            else if (privateText.IsIn(value))
            {
                Leave(T("a value in its workflow"));
            }
            else
            {
                kept[key] = value;
            }
        }

        return new ActionSettings(kept);
    }

    private string? Text(string? text, string what)
    {
        if (!privateText.IsIn(text))
        {
            return text;
        }

        Leave(what);
        return null;
    }

    private void Leave(string what) => _leftOut.Add(new LeftOut(_layoutId, _controlId, what));
}
