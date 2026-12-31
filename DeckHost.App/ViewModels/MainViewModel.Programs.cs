using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DeckHost.App.Platform;
using DeckHost.App.SystemPlugins;
using DeckHost.Contracts.Models;

namespace DeckHost.App.ViewModels;

/// <summary>What putting programs on keys would do.</summary>
/// <param name="Count">How many programs get a key.</param>
/// <param name="OnNewPage">The shown page has no empty key, so they get a page of their own.</param>
/// <param name="LeavesSomeOut">There are more programs than keys for them.</param>
/// <param name="AllThere">Every one of them is on the shown page already.</param>
internal sealed record ProgramsPlan(int Count, bool OnNewPage, bool LeavesSomeOut, bool AllThere);

/// <summary>Keys for the programs the user has: the welcome guide's step for them.</summary>
public partial class MainViewModel
{
    private const string LaunchApp = "deckhost.plugin.system:" + LaunchAppAction.ActionId;

    /// <summary>Where the icons of the programs on keys are kept (tests use a folder of their own).</summary>
    internal string ProgramIconsFolder { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "DeckHost", "assets", "programs");

    /// <summary>What <see cref="PutPrograms"/> would do now, without changing anything.</summary>
    internal ProgramsPlan PlanPrograms(IReadOnlyList<UsedProgram> programs)
    {
        var layout = ProgramsLayout(programs);
        var there = SelectedProfile?.ToModel().Bindings.Select(static binding => binding.Action) ?? [];
        var missing = layout.Without(there);
        var here = PreviewStarterLayout(missing).Count;
        var count = here > 0 ? here : PreviewStarterOnNewPage(missing).Count;
        return new ProgramsPlan(
            count,
            OnNewPage: here == 0 && count > 0,
            LeavesSomeOut: count > 0 && count < missing.Keys.Count,
            AllThere: programs.Count > 0 && missing.Keys.Count == 0);
    }

    /// <summary>
    /// Puts a key for each program on the empty keys of the shown page, in this order, as one undo step; on a new page
    /// when it has no empty key. Programs without room are left out.
    /// </summary>
    internal void PutPrograms(IReadOnlyList<UsedProgram> programs)
    {
        var plan = PlanPrograms(programs);
        if (plan.Count == 0)
        {
            return;
        }

        // Only the ones that aren't there yet, also when they go on another page.
        var there = SelectedProfile?.ToModel().Bindings.Select(static binding => binding.Action).ToList() ?? [];
        var layout = ProgramsLayout([.. programs.Select(program => program with { IconPath = UsedPrograms.KeepIcon(program, ProgramIconsFolder) })]).Without(there);
        PutReadyMade(layout, plan.OnNewPage);
        if (!plan.OnNewPage)
        {
            OfferUndo(T("Your programs are on the empty keys"));
        }
    }

    private static StarterLayout ProgramsLayout(IEnumerable<UsedProgram> programs) => new(
        "programs",
        T("Programs"),
        string.Empty,
        [.. programs.Select(static program => new StarterAction(LaunchApp, program.Name, SettingsFor(program))
        {
            Appearance = new ControlAppearance(program.Name) { IconPath = program.IconPath },
        })],
        Knob: null,
        Swipe: null);

    private static Dictionary<string, string> SettingsFor(UsedProgram program)
    {
        var settings = new Dictionary<string, string>(StringComparer.Ordinal) { [LaunchAppAction.PathKey] = program.Path };
        if (program.Arguments.Length > 0)
        {
            settings[LaunchAppAction.ArgumentsKey] = program.Arguments;
        }

        return settings;
    }
}
