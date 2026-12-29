using System.Globalization;
using DeckHost.Contracts;
using DeckHost.Contracts.Models;
using DeckHost.Core.State;

namespace DeckHost.Core.Api;

/// <summary>Variables as the local API names them: a name and whose variable it is.</summary>
internal static class ApiVariables
{
    public const string System = "system";

    /// <summary>The most of a control's value that is shown (a plugin can keep whole pictures in one).</summary>
    private const int MaxValue = 500;

    public static ApiVariable Describe(VariableInfo info)
    {
        var type = info.Type.ToLowerInvariant();
        return info.Key.Split('|') switch
        {
            [_, var layout, var name] when info.Scope == VariableScope.Profile => new ApiVariable(name, info.Value, type, true, WorkflowKeys.ScopeProfile, layout),
            [_, var device, var control, var name] when info.Scope == VariableScope.Control => new ApiVariable(name, info.Value, type, true, WorkflowKeys.ScopeControl, null, device, control),
            _ => new ApiVariable(info.Name, info.Value, type, info.Scope == VariableScope.Global, info.Scope == VariableScope.System ? System : WorkflowKeys.ScopeGlobal),
        };
    }

    /// <summary>
    /// What a control keeps, by name (a Counter's <c>counter</c>, <c>lastError</c>): plain values only, without its look,
    /// which the layout says.
    /// </summary>
    public static IReadOnlyDictionary<string, string> ValuesOf(string prefix, IEnumerable<KeyValuePair<string, object?>> stored) =>
        stored
            .Select(pair => (Name: pair.Key[prefix.Length..], Text: TextOf(pair.Value)))
            .Where(static value => value.Text is not null && !value.Name.StartsWith("appearance.", StringComparison.Ordinal))
            .OrderBy(static value => value.Name, StringComparer.Ordinal)
            .ToDictionary(static value => value.Name, static value => value.Text!, StringComparer.Ordinal);

    private static string? TextOf(object? value) => value switch
    {
        string text => text.Length > MaxValue ? text[..MaxValue] + "…" : text,
        bool flag => flag ? "true" : "false",
        IFormattable plain when value is ValueType => plain.ToString(null, CultureInfo.InvariantCulture),
        _ => null,
    };
}
