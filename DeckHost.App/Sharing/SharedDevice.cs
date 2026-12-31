using DeckHost.Core.Sharing;
using DeckHost.Device.Hid;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace DeckHost.App.Sharing;

/// <summary>The list of shared devices, or a device in it, can't be used.</summary>
public sealed class SharedDeviceException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// A USB device someone taught DeckHost and shared: one JSON file in the <c>deckhost-plugins</c> repository
/// (<c>devices/&lt;maker&gt;-&lt;model&gt;.json</c>, so there is one per real device and it has the same id for everyone). It is a
/// <see cref="HidDeviceDescription"/> with the maker's names instead of the user's. The rules are the same as in that repository's
/// <c>tools/devices.py</c>.
/// </summary>
public sealed partial record SharedDevice
{
    public const string FormatName = "deckhost-usb-device";
    public const int CurrentVersion = 1;
    public const string CodePrefix = "DHD1:";

    public const int LongestMaker = 40;
    public const int LongestModel = 60;
    public const int LongestAuthor = 60;
    public const int LongestNotes = 500;

    private const int LongestId = 80;
    private const int LongestControlName = 40;
    private const int MostControls = 256;
    private const int LargestReport = 4096;
    private const double LargestLayout = 10_000;

    private static readonly JsonSerializerOptions CodeJson = new(HidDeviceDescription.JsonOptions)
    {
        WriteIndented = false,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public string Format { get; init; } = FormatName;

    public int Version { get; init; } = CurrentVersion;

    public string Id { get; init; } = string.Empty;

    public string Maker { get; init; } = string.Empty;

    public string Model { get; init; } = string.Empty;

    public string? Author { get; init; }

    /// <summary>Good to know: a mode it has to be in, or another brand that sells it.</summary>
    public string? Notes { get; init; }

    public string? UsbName { get; init; }

    public int VendorId { get; init; }

    public int ProductId { get; init; }

    public int? UsagePage { get; init; }

    public int? Usage { get; init; }

    public IReadOnlyList<HidControl> Controls { get; init; } = [];

    /// <summary>"Acme Foot Pedal"; the maker isn't said twice when the model starts with it.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string FullName => Model.StartsWith(Maker, StringComparison.OrdinalIgnoreCase) ? Model : $"{Maker} {Model}";

    [GeneratedRegex("[^a-z0-9]+")]
    private static partial Regex NotInAnId();

    public static string MakeId(string maker, string model)
    {
        var id = NotInAnId().Replace($"{maker} {model}".ToLowerInvariant(), "-").Trim('-');
        return id[..Math.Min(id.Length, LongestId)].TrimEnd('-');
    }

    /// <summary>What goes out: the user's description under the maker's names, with DeckHost's own control names in English.</summary>
    public static SharedDevice From(HidDeviceDescription description, string maker, string model, string? author = null, string? notes = null)
    {
        ArgumentNullException.ThrowIfNull(description);
        return new SharedDevice
        {
            Id = MakeId(maker, model),
            Maker = maker,
            Model = model,
            Author = string.IsNullOrWhiteSpace(author) ? null : author.Trim(),
            Notes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim(),
            UsbName = description.UsbName,
            VendorId = description.VendorId,
            ProductId = description.ProductId,
            UsagePage = description.UsagePage,
            Usage = description.Usage,
            Controls = [.. description.Controls.Select(static control => control with { Name = PlainName(control) })],
        };
    }

    /// <summary>A name DeckHost gave ("Toets 3") becomes the English one for the control's number, which is shown translated again.</summary>
    private static string PlainName(HidControl control)
    {
        var space = control.Name.LastIndexOf(' ');
        if (space <= 0 || !int.TryParse(control.Name.AsSpan(space + 1), System.Globalization.CultureInfo.InvariantCulture, out var number)
            || !int.TryParse(control.Id.AsSpan(control.Id.IndexOf('.', StringComparison.Ordinal) + 1), System.Globalization.CultureInfo.InvariantCulture, out var index))
        {
            return control.Name;
        }

        return control.Name == T($"Key {number}") || control.Name == $"Key {number}" ? $"Key {index + 1}"
            : control.Name == T($"Knob {number}") || control.Name == $"Knob {number}" ? $"Knob {index + 1}"
            : control.Name;
    }

    /// <summary>The description DeckHost saves for it, with its own id: profiles for this device fit everyone who has it.</summary>
    public HidDeviceDescription ToDescription() => new(Id, FullName, VendorId, ProductId, [.. Controls.Select(static control => control with { Name = Numbered(control.Name) })])
    {
        UsagePage = UsagePage,
        Usage = Usage,
        Maker = Maker,
        Model = Model,
        UsbName = UsbName,
    };

    public bool IsFor(HidDeviceInfo hardware)
    {
        ArgumentNullException.ThrowIfNull(hardware);
        return hardware.VendorId == VendorId && hardware.ProductId == ProductId
            && (UsagePage is null || (UsagePage == hardware.UsagePage && (Usage is null || Usage == hardware.Usage)));
    }

    public string ToCode() => SharedCode.Pack(CodePrefix, this, CodeJson);

    /// <summary>The devices of a list (<c>devices.json</c>); one that can't be used is left out.</summary>
    public static IReadOnlyList<SharedDevice> ReadList(Stream json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Object || !document.RootElement.TryGetProperty("devices", out var devices) || devices.ValueKind != JsonValueKind.Array)
            {
                throw new SharedDeviceException(T("The list of shared devices can't be read."));
            }

            return [.. devices.EnumerateArray().Select(Read).OfType<SharedDevice>()];
        }
        catch (JsonException ex)
        {
            throw new SharedDeviceException(T("The list of shared devices can't be read."), ex);
        }
    }

    /// <summary>One device; null when it is damaged or made for a newer DeckHost.</summary>
    internal static SharedDevice? Read(JsonElement element)
    {
        try
        {
            return element.Deserialize<SharedDevice>(HidDeviceDescription.JsonOptions) is { } device && device.IsUsable() ? device : null;
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    // The list was checked when it was made; this doesn't depend on that, since the id becomes a file name and the bytes are read.
    private bool IsUsable() =>
        Format == FormatName && Version == CurrentVersion
        && !string.IsNullOrWhiteSpace(Maker) && Maker.Length <= LongestMaker && !string.IsNullOrWhiteSpace(Model) && Model.Length <= LongestModel
        && Id.Length > 0 && Id == MakeId(Maker, Model)
        && (Author?.Length ?? 0) <= LongestAuthor && (Notes?.Length ?? 0) <= LongestNotes
        && VendorId is > 0 and <= ushort.MaxValue && ProductId is >= 0 and <= ushort.MaxValue
        && Controls is { Count: > 0 and <= MostControls } && Controls.All(IsUsable)
        && Controls.DistinctBy(static control => control.Id).Count() == Controls.Count;

    private static bool IsUsable(HidControl? control) =>
        control is { Name.Length: > 0 and <= LongestControlName, Id: not null, Input: not null }
        && ControlId().Match(control.Id) is { Success: true } id && (id.Groups[1].Value == "encoder") == (control.Kind == HidControlKind.Knob)
        && control.X is >= 0 and <= LargestLayout && control.Y is >= 0 and <= LargestLayout
        && control.Width is > 0 and <= LargestLayout && control.Height is > 0 and <= LargestLayout
        && IsUsable(control.Input, turns: control.Kind == HidControlKind.Knob)
        && (control.Press is null || (control.Kind == HidControlKind.Knob && IsUsable(control.Press, turns: false)));

    private static bool IsUsable(HidInput input, bool turns) =>
        input.Byte is >= 0 and <= LargestReport && input.Mask is >= 0 and <= byte.MaxValue && input.Value is >= 0 and <= byte.MaxValue
        && (input.Kind is HidInputKind.Relative or HidInputKind.Absolute) == turns;

    [GeneratedRegex(@"^(key|encoder)\.(0|[1-9][0-9]{0,2})\z")]
    private static partial Regex ControlId();
}
