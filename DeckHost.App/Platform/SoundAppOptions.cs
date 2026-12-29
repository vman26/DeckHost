using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;

namespace DeckHost.App.Platform;

/// <summary>The parts of a Sound App key, each on or off by itself.</summary>
/// <param name="Border">The volume as a border that fills clockwise around the key.</param>
internal sealed record SoundAppParts(bool Icon = true, bool Name = false, bool Bar = true, bool Border = false, bool Percentage = true);

/// <summary>How every Sound App key behaves (DeckHost settings → Sound apps).</summary>
/// <param name="ControlsOnNearbyKeys">Picking an app turns the Sound App keys next to it into volume down, mute and up.</param>
/// <param name="LetGoSeconds">A picked app is let go after this long without input; 0 keeps it until it's tapped again.</param>
/// <param name="Step">Volume percent per press or per click of a knob.</param>
/// <param name="Hidden">Process names of the apps that never take a key by themselves.</param>
/// <param name="Parts">What a key shows of its app.</param>
internal sealed record SoundAppOptions(bool ControlsOnNearbyKeys = true, int LetGoSeconds = 10, int Step = 5, IReadOnlyList<string>? Hidden = null, SoundAppParts? Parts = null)
{
    public const int MaximumLetGoSeconds = 60;
    public const int MaximumStep = 25;

    /// <summary>What a key shows, also when the file is from before it could be chosen.</summary>
    [JsonIgnore]
    public SoundAppParts Shown => Parts ?? new SoundAppParts();

    public bool IsHidden(string app) => Hidden?.Contains(app, StringComparer.OrdinalIgnoreCase) == true;
}

/// <summary>
/// Keeps <see cref="SoundAppOptions"/> in <c>sound-apps.json</c>. A file of its own: a key press can
/// change it (hiding an app) while the settings page writes the app's settings.
/// </summary>
internal sealed class SoundAppOptionsStore(string path)
{
    private readonly Lock _lock = new();
    private SoundAppOptions? _current;

    public static SoundAppOptionsStore Shared { get; } = new(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "DeckHost", "sound-apps.json"));

    /// <summary>Raised after a change, on the thread that made it.</summary>
    public event Action? Changed;

    public SoundAppOptions Current
    {
        get
        {
            lock (_lock)
            {
                return _current ??= Load();
            }
        }
    }

    public void Update(Func<SoundAppOptions, SoundAppOptions> change)
    {
        lock (_lock)
        {
            _current = change(_current ?? Load());
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                var temporary = path + ".tmp";
                File.WriteAllText(temporary, JsonSerializer.Serialize(_current));
                File.Move(temporary, path, overwrite: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Still applies until DeckHost closes.
            }
        }

        Changed?.Invoke();
    }

    public void Hide(string app) => Update(options => options.IsHidden(app) ? options : options with { Hidden = [.. options.Hidden ?? [], app] });

    public void Show(string app) => Update(options => options with
    {
        Hidden = [.. (options.Hidden ?? []).Where(hidden => !string.Equals(hidden, app, StringComparison.OrdinalIgnoreCase))],
    });

    private SoundAppOptions Load()
    {
        try
        {
            return File.Exists(path) ? JsonSerializer.Deserialize<SoundAppOptions>(File.ReadAllText(path)) ?? new SoundAppOptions() : new SoundAppOptions();
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return new SoundAppOptions();
        }
    }
}
