using System.Text.RegularExpressions;
using DeckHost.Contracts;
using DeckHost.Contracts.Enums;
using DeckHost.Contracts.Models;
using DeckHost.Core.State;
using DeckHost.Core.Rendering;
using DeckHost.Core.Workflows;

namespace DeckHost.Core.Api;

/// <summary>
/// Finds what reads or sets a variable: workflow nodes (their settings and expressions), actions with a variable
/// setting, and backgrounds that follow one. A plugin that uses a variable without saying so can't be seen.
/// </summary>
internal static partial class VariableUses
{
    private const string ProfilePrefix = "profile:";
    private const string ControlPrefix = "control:";

    [GeneratedRegex(@"\[([^\[\]]+)\]")]
    private static partial Regex InBrackets();

    /// <param name="key">The variable's key in the store.</param>
    /// <param name="variableSettings">The keys of the settings of an action (<c>plugin:action</c>) that name a variable.</param>
    public static IReadOnlyList<ApiVariableUse> Find(
        string key,
        IEnumerable<DeviceProfile> layouts,
        IEnumerable<ApiSharedWorkflowSource> shared,
        Func<ActionReference, IReadOnlyCollection<string>> variableSettings)
    {
        var uses = new List<ApiVariableUse>();
        foreach (var layout in layouts)
        {
            ApiVariableUse At(string? control, string where, bool sets, string? node = null) => new(where, sets)
            {
                Device = layout.DeviceId,
                Layout = layout.Id,
                LayoutName = layout.Name,
                Control = control,
                Node = node,
            };

            if (BackgroundLayers.BoundVariables(layout.Background).Any(bound => Same(bound, key) || Same(VariableKeys.UserVariable(bound), key)))
            {
                uses.Add(At(null, "The background follows it", sets: false));
            }

            foreach (var binding in layout.Bindings)
            {
                if (binding.ActionKind == ProfileActionKind.Workflow && binding.Workflow is { } workflow)
                {
                    var scope = new WorkflowScope(layout.Id, layout.DeviceId, binding.ControlId);
                    uses.AddRange(InWorkflow(workflow, name => Same(name(scope), key), variableSettings).Select(use => At(binding.ControlId, use.Where, use.Sets, use.Node)));
                    continue;
                }

                foreach (var action in binding.Steps.Count > 0 ? binding.Steps.Select(static step => step.Action) : [binding.Action])
                {
                    if (Names(action, key, variableSettings))
                    {
                        uses.Add(At(binding.ControlId, $"{action.ActionName} has it in its settings", sets: SetsIt(action)));
                    }
                }
            }
        }

        foreach (var one in shared)
        {
            // Whose profile or control it is depends on who calls it: every variable with the same name and scope counts.
            uses.AddRange(InWorkflow(one.Workflow, name => SameInAnyCaller(name, key), variableSettings)
                .Select(use => new ApiVariableUse(use.Where, use.Sets) { SharedWorkflow = one.Name, Node = use.Node }));
        }

        return uses;
    }

    private static IEnumerable<(string Node, string Where, bool Sets)> InWorkflow(
        Workflow workflow, Func<Func<WorkflowScope, string>, bool> isIt, Func<ActionReference, IReadOnlyCollection<string>> variableSettings)
    {
        foreach (var node in workflow.Nodes)
        {
            var type = WorkflowNodeTypes.Of(node.Kind);
            var settings = node.EffectiveSettings;
            foreach (var definition in type.Settings.Where(definition => Counts(definition, type.Settings, settings)))
            {
                var value = settings.Get(definition.Key);
                if (definition.Kind == ActionSettingKind.Variable && value.Length > 0 &&
                    isIt(scope => definition.Key == WorkflowKeys.StoreIn ? VariableKeys.UserVariable(value) : WorkflowScopes.KeyOf(settings, value, scope)))
                {
                    var sets = node.Kind == WorkflowNodeKinds.SetVariable || definition.Key == WorkflowKeys.StoreIn;
                    yield return (node.Id, $"{type.Name}: {definition.Label}", sets);
                }
                else if (definition.Key == WorkflowKeys.Expression &&
                         InBrackets().Matches(value).Any(match => isIt(scope => KeyInExpression(match.Groups[1].Value, scope))))
                {
                    yield return (node.Id, $"{type.Name}: {definition.Label}", false);
                }
            }

            if (node.Action is { } action && variableSettings(action).Any(key => ValuesOf(action, key).Any(name => isIt(_ => VariableCatalog.KeyOf(name)))))
            {
                yield return (node.Id, $"{action.ActionName} has it in its settings", SetsIt(action));
            }
        }
    }

    /// <summary>Whether a setting counts now: one that hides behind another setting's value does nothing.</summary>
    private static bool Counts(ActionSettingDefinition definition, IReadOnlyList<ActionSettingDefinition> all, ActionSettings settings) =>
        definition.ShowWhen is not { } condition ||
        condition.Values.Contains(settings.Get(condition.Key, all.FirstOrDefault(other => other.Key == condition.Key)?.DefaultValue ?? string.Empty));

    private static string KeyInExpression(string name, WorkflowScope scope) =>
        name.StartsWith(ProfilePrefix, StringComparison.OrdinalIgnoreCase) ? VariableKeys.ProfileVariable(scope.ProfileId, name[ProfilePrefix.Length..])
        : name.StartsWith(ControlPrefix, StringComparison.OrdinalIgnoreCase) ? VariableKeys.ControlVariable(scope.DeviceId, scope.ControlId, name[ControlPrefix.Length..])
        : VariableKeys.UserVariable(name);

    private static bool Names(ActionReference action, string key, Func<ActionReference, IReadOnlyCollection<string>> variableSettings) =>
        variableSettings(action).Any(setting => ValuesOf(action, setting).Any(name => Same(VariableCatalog.KeyOf(name), key)));

    /// <summary>A setting's value, and its values per input (<c>key@press</c>).</summary>
    private static IEnumerable<string> ValuesOf(ActionReference action, string key) =>
        action.EffectiveSettings.Where(pair => pair.Value.Length > 0 && (pair.Key == key || pair.Key.StartsWith(key + "@", StringComparison.Ordinal))).Select(static pair => pair.Value);

    /// <summary>Show Variable only reads; the other actions with a variable setting put their result in it.</summary>
    private static bool SetsIt(ActionReference action) => !action.ActionId.EndsWith("show-variable", StringComparison.Ordinal);

    private static bool SameInAnyCaller(Func<WorkflowScope, string> name, string key)
    {
        var parts = key.Split('|');
        var scope = parts switch
        {
            ["vars.profile", var profile, _] => new WorkflowScope(profile, string.Empty, string.Empty),
            ["vars.control", var device, var control, _] => new WorkflowScope(string.Empty, device, control),
            _ => default,
        };
        return Same(name(scope), key);
    }

    private static bool Same(string left, string right) => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
}

/// <summary>A shared workflow to look through.</summary>
internal sealed record ApiSharedWorkflowSource(string Name, Workflow Workflow);
