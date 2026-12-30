using DeckHost.App.SystemPlugins;
using DeckHost.App.ViewModels;
using DeckHost.Contracts;
using DeckHost.Contracts.Models;
using DeckHost.Core.State;

namespace DeckHost.Tests;

/// <summary>What the variable pickers offer. They share one static source, so these run one after the other.</summary>
[NonParallelizable]
public sealed class VariableSuggestionsTests : IDisposable
{
    public VariableSuggestionsTests()
    {
        VariableSuggestions.Source = () =>
        [
            VariableCatalog.Describe("system.cpu", "12"),
            VariableCatalog.Describe(VariableKeys.UserVariable("Mode"), "on"),
            VariableCatalog.Describe(VariableKeys.ProfileVariable("p1", "round"), "3"),
            VariableCatalog.Describe(VariableKeys.UserVariable("mode2"), "x"),
        ];
    }

    public void Dispose() => VariableSuggestions.Source = null;

    [Test]
    public void Names_WithUserAndSystemVariables_ListsOnlyUserNamesGlobalFirst()
    {
        // Act
        var names = VariableSuggestions.Names();

        // Assert
        Assert.That(names, Is.EqualTo(new[] { "mode", "mode2", "round" }));
    }

    [Test]
    public void Keys_WithUserAndSystemVariables_ListsEveryKey()
    {
        // Act
        var keys = VariableSuggestions.Keys();

        // Assert
        Assert.That(keys, Does.Contain("system.cpu").And.Contain("vars.mode"));
    }

    [Test]
    public void Names_WithoutASource_IsEmpty()
    {
        // Arrange
        VariableSuggestions.Source = null;

        // Act
        var names = VariableSuggestions.Names();

        // Assert
        Assert.That(names, Is.Empty);
    }

    [Test]
    public void ShowVariable_ItsVariableSetting_OffersDeckHostsOwnToo()
    {
        // Arrange
        var action = SystemPluginSet.Create().SelectMany(static plugin => plugin.Actions).Single(static action => action.Id == "builtin.show-variable");

        // Act
        var field = new SettingsEditorViewModel(action.Settings, ActionSettings.Empty).Fields.OfType<VariableSettingField>().Single();

        // Assert
        Assert.That(field.Suggestions, Is.SupersetOf(VariableCatalog.SystemKeys));
        Assert.That(field.GroupOf!("system.cpu"), Is.Not.EqualTo(field.GroupOf("mode")));
    }

    [Test]
    public void Counter_WhereItKeepsTheCount_OffersOnlyTheUsersOwn()
    {
        // Arrange
        var action = SystemPluginSet.Create().SelectMany(static plugin => plugin.Actions).Single(static action => action.Id == "builtin.counter");

        // Act
        var field = new SettingsEditorViewModel(action.Settings, ActionSettings.Empty).Fields.OfType<VariableSettingField>().Single();

        // Assert
        Assert.That(field.Suggestions.Intersect(VariableCatalog.SystemKeys), Is.Empty);
    }

    [TestCase("system.cpu", "system.cpu")]
    [TestCase("System.Memory", "system.memory")]
    [TestCase("mode", "vars.mode")]
    public void KeyOf_AName_IsDeckHostsOwnOrTheUsers(string name, string expected)
    {
        // Act
        var key = VariableCatalog.KeyOf(name);

        // Assert
        Assert.That(key, Is.EqualTo(expected));
    }

    [Test]
    public void Editor_ForAVariableSetting_OffersTheNamesAndKeepsATypedOne()
    {
        // Arrange
        var definition = new ActionSettingDefinition("name", "Variable", ActionSettingKind.Variable);
        var editor = new SettingsEditorViewModel([definition], new ActionSettings([new("name", "brand-new")]));

        // Act
        var field = (VariableSettingField)editor.Fields.Single();

        // Assert
        Assert.That(field.Suggestions, Does.Contain("mode"));
        Assert.That(field.Value, Is.EqualTo("brand-new"));
        Assert.That(editor.ToSettings().Get("name", string.Empty), Is.EqualTo("brand-new"));
    }
}
