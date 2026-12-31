using System.Text.Json.Nodes;
using System.Reflection;
using System.Xml.Linq;
using DeckHost.App.SystemPlugins;
using DeckHost.App.ViewModels;
using DeckHost.Contracts.Enums;
using DeckHost.Contracts.Interfaces;
using DeckHost.Contracts.Models;
using DeckHost.Core.Localization;
using DeckHost.Core.Plugins;
using DeckHost.Core.State;
using DeckHost.Core.Workflows;
using DeckHost.Device.Ajazz;
using DeckHost.Device.Elgato;
using DeckHost.Device.MiraBox;
using DeckHost.Device.Web;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace DeckHost.Tests;

/// <summary>
/// Finds every text DeckHost can show, for the translation template: the texts in the views, the
/// <c>T(…)</c> and <c>Plural(…)</c> calls in the code, and the names and descriptions actions, device
/// settings and workflow nodes declare (those are translated where they are shown).
/// </summary>
internal sealed class TranslationTexts
{
    /// <summary>The attributes <c>ViewTexts</c> translates.</summary>
    private static readonly HashSet<string> ViewAttributes = new(StringComparer.Ordinal)
    {
        "Text", "Content", "Header", "ToolTip.Tip", "PlaceholderText", "Placeholder", "Watermark", "OnContent", "OffContent",
        "AutomationProperties.Name", "AutomationProperties.HelpText", "Title",
    };

    private readonly SortedDictionary<string, (string? Plural, SortedSet<string> Notes, SortedSet<string> References)> _texts = new(StringComparer.Ordinal);

    /// <summary>Calls whose text the extraction can't read: they would silently stay in English.</summary>
    public List<string> Problems { get; } = [];

    public IReadOnlyList<PoEntry> Entries =>
        [.. _texts.Select(static text => new PoEntry(text.Key, text.Value.Plural, []) { Notes = [.. text.Value.Notes], References = [.. text.Value.References] })];

    public static TranslationTexts Collect(string root)
    {
        var texts = new TranslationTexts();
        foreach (var file in Files(Path.Combine(root, "DeckHost.App"), "*.axaml"))
        {
            texts.AddView(Relative(root, file), File.ReadAllText(file));
        }

        foreach (var file in Files(Path.Combine(root, "DeckHost.App"), "*.cs").Concat(Files(Path.Combine(root, "DeckHost.Core"), "*.cs")))
        {
            texts.AddCode(Relative(root, file), File.ReadAllText(file));
        }

        foreach (var file in Directory.EnumerateDirectories(root, "DeckHost.Device.*").Select(static folder => Path.Combine(folder, "plugin.json")).Where(File.Exists))
        {
            var plugin = JsonNode.Parse(File.ReadAllText(file))!;
            texts.AddPlain(Relative(root, file), (string?)plugin["name"], (string?)plugin["description"]);
        }

        texts.AddDeclaredTexts();
        return texts;
    }

    public void AddView(string reference, string xaml)
    {
        foreach (var attribute in XDocument.Parse(xaml).Descendants().Attributes().Where(static attribute => ViewAttributes.Contains(attribute.Name.LocalName)))
        {
            // {Binding …} and {StaticResource …} aren't texts; "{}" escapes one that starts with a brace.
            if (!attribute.Value.StartsWith('{'))
            {
                Add(Escape(attribute.Value), null, reference);
            }
        }
    }

    public void AddCode(string reference, string code)
    {
        foreach (var call in CSharpSyntaxTree.ParseText(code).GetRoot().DescendantNodes().OfType<InvocationExpressionSyntax>())
        {
            var arguments = call.ArgumentList.Arguments;
            if (call.Expression is not IdentifierNameSyntax { Identifier.Text: var name } || arguments.Count == 0)
            {
                continue;
            }

            if (name == "T" && arguments.Count == 1 && HasText(arguments[0].Expression))
            {
                var notes = new List<string>();
                if (Read(arguments[0].Expression, notes) is { } text)
                {
                    Add(text, null, reference, notes);
                }
                else
                {
                    Problems.Add($"{reference}: {call}");
                }
            }
            else if (name == "Plural" && arguments.Count == 3)
            {
                var notes = new List<string>();
                if (Read(arguments[1].Expression, []) is { } one && Read(arguments[2].Expression, notes) is { } many)
                {
                    Add(one, many.Trim(), reference, notes);
                }
                else
                {
                    Problems.Add($"{reference}: {call}");
                }
            }
        }
    }

    /// <summary>The texts that aren't in a call because the code also uses them as names or values.</summary>
    private void AddDeclaredTexts()
    {
        const string actions = "built-in actions";
        foreach (var plugin in SystemPluginSet.Create())
        {
            AddPlain(actions, plugin.Name, plugin.Description);
            foreach (var action in plugin.Actions)
            {
                AddPlain(actions, action.Name, action.Description);
                AddSettings(actions, action.Settings);
            }
        }

        const string nodes = "workflow nodes";
        foreach (var type in WorkflowNodeTypes.All)
        {
            AddPlain(nodes, type.Name, type.Description);
            AddSettings(nodes, type.Settings);
        }

        AddPlain(nodes, [.. Constants(typeof(WorkflowTriggers)).Select(WorkflowTriggers.Describe), .. Constants(typeof(WorkflowPorts)).Select(WorkflowPorts.Describe)]);
        AddPlain("inputs", [.. Constants(typeof(ControlInputs)).Select(ControlInputs.Describe)]);

        const string devices = "devices";
        var folder = Directory.CreateTempSubdirectory("deckhost-texts").FullName;
        try
        {
            using var mirabox = new MiraBoxDevicePlugin(folder);
            using var elgato = new ElgatoDevicePlugin(folder);
            using var ajazz = new AjazzDevicePlugin(folder);
            using var web = new WebDeckPlugin(folder);
            foreach (var plugin in new IDevicePlugin[] { mirabox, elgato, ajazz, web })
            {
                foreach (var device in ((IDeviceModelCatalog)plugin).DescribeModels())
                {
                    AddPlain(devices, [.. device.Controls.Select(static control => control.DisplayName.TrimEnd(' ', '0', '1', '2', '3', '4', '5', '6', '7', '8', '9'))]);
                    AddSettings(devices, (plugin as IConfigurableDevicePlugin)?.GetDeviceSettingDefinitions(device.Id) ?? []);
                    foreach (var action in (plugin as IDeviceSettingActions)?.GetSettingActions(device.Id) ?? [])
                    {
                        AddPlain(devices, action.Label, action.Description, action.Confirm);
                    }
                }
            }

            foreach (var model in MiraBoxModels.All)
            {
                AddSettings(devices, MiraBoxDeviceSettings.For(model));
            }
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }

        // What the device plugins say about their connection; they only know Contracts, so the app translates it.
        AddPlain(devices, "Connected", "Disconnected", "Failed", "This computer", "Network", "Switched off in Device Settings.", "Simulator window open.", "The simulator window was closed.");

        const string lists = "lists";
        AddPlain(lists, PluginStoreViewModel.AllSources, PluginStoreViewModel.AllCategories, PluginStoreViewModel.AllStatuses, PluginStoreViewModel.InstalledStatus,
            PluginStoreViewModel.NotInstalledStatus, PluginStoreViewModel.Uncategorized, PluginStoreViewModel.AnySystem, ControlCustomizationViewModel.AutomaticAlignment, "Built into DeckHost", "Bundled with DeckHost", "File");
        AddPlain(lists, [.. PluginCategories.Names, .. VariableTypes.Choices, .. PluginPermissions.Known.Values]);
        AddPlain(lists, [.. Enum.GetNames<TextHorizontalAlignment>(), .. Enum.GetNames<TextVerticalAlignment>()]);
        AddPlain(lists, [.. Enum.GetNames<InputCapabilities>(), .. Enum.GetNames<OutputCapabilities>()]);
    }

    private void AddSettings(string reference, IEnumerable<ActionSettingDefinition> settings)
    {
        foreach (var setting in settings)
        {
            AddPlain(reference, setting.Label, setting.Description, setting.Placeholder);
            if (setting.Kind != ActionSettingKind.Variable)
            {
                // A variable's options are the names of variables, which stay the same in every language.
                AddPlain(reference, [.. (setting.Options ?? []).Select(static option => option.Label)]);
            }
        }
    }

    private void AddPlain(string reference, params string?[] texts)
    {
        foreach (var text in texts.OfType<string>())
        {
            Add(Escape(text), null, reference);
        }
    }

    private void Add(string text, string? plural, string reference, IEnumerable<string>? notes = null)
    {
        var key = text.Trim();
        if (!key.Any(char.IsLetter))
        {
            return;
        }

        if (!_texts.TryGetValue(key, out var found))
        {
            found = (plural, new SortedSet<string>(StringComparer.Ordinal), new SortedSet<string>(StringComparer.Ordinal));
        }

        found.References.Add(reference);
        found.Notes.UnionWith(notes ?? []);
        _texts[key] = (found.Plural ?? plural, found.Notes, found.References);
    }

    private static bool HasText(ExpressionSyntax expression) => expression switch
    {
        InterpolatedStringExpressionSyntax => true,
        LiteralExpressionSyntax literal => literal.IsKind(SyntaxKind.StringLiteralExpression),
        BinaryExpressionSyntax sum => HasText(sum.Left) || HasText(sum.Right),
        _ => false,
    };

    /// <summary>A text as its key: <c>$"Removed {name}."</c> is <c>Removed {0}.</c>; null when a part isn't a text.</summary>
    private static string? Read(ExpressionSyntax expression, List<string> notes)
    {
        var parts = new List<ExpressionSyntax>();
        void Flatten(ExpressionSyntax part)
        {
            if (part is BinaryExpressionSyntax { RawKind: (int)SyntaxKind.AddExpression } sum)
            {
                Flatten(sum.Left);
                Flatten(sum.Right);
            }
            else
            {
                parts.Add(part);
            }
        }

        Flatten(expression);

        // "a" + $"b" would be put together before it's looked up: with a value in it, every part needs its $.
        var hasValues = parts.OfType<InterpolatedStringExpressionSyntax>().Any(static part => part.Contents.OfType<InterpolationSyntax>().Any());
        var text = new System.Text.StringBuilder();
        var number = 0;
        foreach (var part in parts)
        {
            if (part is LiteralExpressionSyntax literal && !hasValues)
            {
                text.Append(Escape(literal.Token.ValueText));
            }
            else if (part is InterpolatedStringExpressionSyntax interpolated)
            {
                foreach (var content in interpolated.Contents)
                {
                    if (content is InterpolationSyntax value)
                    {
                        notes.Add($"{{{number}}} = {string.Join(' ', value.Expression.ToString().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))}");
                        text.Append('{').Append(number++).Append(value.AlignmentClause).Append(value.FormatClause).Append('}');
                    }
                    else if (content is InterpolatedStringTextSyntax plain)
                    {
                        text.Append(Escape(plain.TextToken.ValueText.Replace("{{", "{", StringComparison.Ordinal).Replace("}}", "}", StringComparison.Ordinal)));
                    }
                }
            }
            else
            {
                return null;
            }
        }

        return text.ToString();
    }

    /// <summary>Static fields and properties that translate a text when the class is first used, as <c>file:line</c>; a lambda runs later and is fine.</summary>
    public static IReadOnlyList<string> KeptInStaticFields(string root) =>
    [
        .. Files(Path.Combine(root, "DeckHost.App"), "*.cs").Concat(Files(Path.Combine(root, "DeckHost.Core"), "*.cs"))
            .SelectMany(file => CSharpSyntaxTree.ParseText(File.ReadAllText(file)).GetRoot().DescendantNodes().OfType<InvocationExpressionSyntax>()
                .Where(static call => call.Expression is IdentifierNameSyntax { Identifier.Text: "T" or "Plural" or "Numbered" } && IsRunByAStaticInitializer(call))
                .Select(call => $"{Relative(root, file)}:{call.GetLocation().GetLineSpan().StartLinePosition.Line + 1}")),
    ];

    private static bool IsRunByAStaticInitializer(SyntaxNode call)
    {
        foreach (var node in call.Ancestors())
        {
            switch (node)
            {
                case AnonymousFunctionExpressionSyntax or ArrowExpressionClauseSyntax or BaseMethodDeclarationSyntax or AccessorDeclarationSyntax:
                    return false;
                case FieldDeclarationSyntax or PropertyDeclarationSyntax:
                    return ((MemberDeclarationSyntax)node).Modifiers.Any(SyntaxKind.StaticKeyword);
            }
        }

        return false;
    }

    private static string Escape(string text) =>
        text.Replace("{", "{{", StringComparison.Ordinal).Replace("}", "}}", StringComparison.Ordinal);

    private static IEnumerable<string> Constants(Type type) =>
        type.GetFields(BindingFlags.Public | BindingFlags.Static).Where(static field => field.IsLiteral && field.FieldType == typeof(string)).Select(static field => (string)field.GetRawConstantValue()!);

    private static IEnumerable<string> Files(string directory, string pattern) =>
        Directory.EnumerateFiles(directory, pattern, SearchOption.AllDirectories)
            .Where(static path => !path.Split(Path.DirectorySeparatorChar).Any(static part => part is "obj" or "bin"))
            .Order(StringComparer.Ordinal);

    private static string Relative(string root, string path) => Path.GetRelativePath(root, path).Replace('\\', '/');
}
