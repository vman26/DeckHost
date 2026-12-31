using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.Input;
using DeckHost.App.Platform;
using DeckHost.Core.Rendering;

namespace DeckHost.App.ViewModels;

/// <summary>The guide's step that puts the user's own programs on the keys.</summary>
public sealed partial class WelcomeViewModel
{
    /// <summary>Ticked at first, at most: on a deck with many keys a row or two is a start, not everything.</summary>
    internal const int MostTicked = 12;

    private readonly Func<IReadOnlyList<UsedProgram>> _findPrograms;
    private bool _isLookingForPrograms;
    private ProgramsPlan _programsPlan = new(0, OnNewPage: false, LeavesSomeOut: false, AllThere: false);

    /// <summary>The programs the user has started most, first the most used one.</summary>
    public IReadOnlyList<WelcomeProgram> Programs { get; private set; } = [];

    public bool HasPrograms => Programs.Count > 0;

    public bool IsLookingForPrograms => _isLookingForPrograms;

    /// <summary>The system didn't say which programs are used.</summary>
    public bool FoundNoPrograms => LookingForPrograms is not null && !IsLookingForPrograms && !HasPrograms;

    /// <summary>The search, once it was started (tests wait for it).</summary>
    internal Task? LookingForPrograms { get; private set; }

    public string PutProgramsLabel => _programsPlan.OnNewPage
        ? Plural(_programsPlan.Count, $"Put {_programsPlan.Count} program on a new page", $"Put {_programsPlan.Count} programs on a new page")
        : Plural(_programsPlan.Count, $"Put {_programsPlan.Count} program on your keys", $"Put {_programsPlan.Count} programs on your keys");

    public bool CanPutPrograms => _programsPlan.Count > 0;

    /// <summary>What happened, or why not all of them get a key; empty when the button says it all.</summary>
    public string ProgramsStatus => _programsPlan.AllThere ? T("They are on your keys. Press one to start it.")
        : _programsPlan.LeavesSomeOut ? T("There isn't room for all of them: the first ones get a key.")
        : string.Empty;

    public bool HasProgramsStatus => ProgramsStatus.Length > 0;

    private IReadOnlyList<UsedProgram> Ticked => [.. Programs.Where(static program => program.IsTicked).Select(static program => program.Program)];

    /// <summary>Looks once per guide, when the step is first shown.</summary>
    private void LookForPrograms()
    {
        if (LookingForPrograms is null)
        {
            LookingForPrograms = LookForProgramsAsync();
        }
        else
        {
            RefreshPrograms();
        }
    }

    private async Task LookForProgramsAsync()
    {
        _isLookingForPrograms = true;
        OnPropertyChanged(nameof(IsLookingForPrograms));
        IReadOnlyList<WelcomeProgram> found;
        try
        {
            found = await Task.Run(() => _findPrograms().Select(program => new WelcomeProgram(program, RefreshPrograms)).ToList());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            found = [];
        }

        // As many as there are keys for, most used first.
        var room = _main?.PlanPrograms([.. found.Select(static item => item.Program)]).Count ?? 0;
        foreach (var program in found.Take(Math.Min(room, MostTicked)))
        {
            program.Tick();
        }

        Programs = found;
        _isLookingForPrograms = false;
        foreach (var name in new[] { nameof(Programs), nameof(HasPrograms), nameof(IsLookingForPrograms), nameof(FoundNoPrograms) })
        {
            OnPropertyChanged(name);
        }

        RefreshPrograms();
    }

    /// <summary>Looks again at what the button would do: something was ticked, put on the deck or undone.</summary>
    private void RefreshPrograms()
    {
        if (_main is null || !HasPrograms)
        {
            return;
        }

        _programsPlan = _main.PlanPrograms(Ticked);
        foreach (var name in new[] { nameof(PutProgramsLabel), nameof(CanPutPrograms), nameof(ProgramsStatus), nameof(HasProgramsStatus) })
        {
            OnPropertyChanged(name);
        }

        PutProgramsCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand(CanExecute = nameof(CanPutPrograms))]
    private void PutPrograms()
    {
        _main?.PutPrograms(Ticked);
        RefreshPrograms();
    }
}

/// <summary>A program in the welcome guide: ticked ones get a key.</summary>
public sealed class WelcomeProgram : ViewModelBase
{
    private const float IconScale = 1;
    private const int IconWidth = 64;

    private readonly Action _changed;
    private bool _isTicked;

    internal WelcomeProgram(UsedProgram program, Action changed)
    {
        Program = program;
        _changed = changed;
        Icon = Load(program.IconPath);
    }

    internal UsedProgram Program { get; }

    public string Name => Program.Name;

    public Bitmap? Icon { get; }

    public bool IsTicked
    {
        get => _isTicked;
        set
        {
            if (SetProperty(ref _isTicked, value))
            {
                _changed();
            }
        }
    }

    /// <summary>Ticks it before it is shown.</summary>
    internal void Tick() => _isTicked = true;

    private static Bitmap? Load(string? path)
    {
        if (path is null)
        {
            return null;
        }

        try
        {
            var picture = File.ReadAllBytes(path);
            if (path.EndsWith(".svg", StringComparison.OrdinalIgnoreCase))
            {
                picture = SvgRasterizer.ToPngAtOwnSize(picture, IconScale, out _, out _);
            }

            return picture is null ? null : Bitmap.DecodeToWidth(new MemoryStream(picture), IconWidth);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }
}
