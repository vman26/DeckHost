using DeckHost.App.Platform;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;

namespace DeckHost.App.Profiles;

/// <summary>
/// The key combinations of the Stream Deck app's Hotkey actions (<c>Settings.Hotkeys</c>: per combination
/// <c>KeyCtrl</c>/<c>KeyShift</c>/<c>KeyOption</c>/<c>KeyCmd</c>, <c>KeyModifiers</c> and the key as
/// <c>QTKeyCode</c>, <c>VKeyCode</c> and <c>NativeCode</c>) as the text <see cref="Hotkey.TryParse"/> reads.
/// </summary>
internal static class StreamDeckHotkey
{
    /// <summary>Qt's "unknown key": an empty slot (the app always writes four).</summary>
    private const int QtNoKey = 0x01FFFFFF;

    private const int ShiftBit = 1;
    private const int ControlBit = 2;
    private const int AltBit = 4;
    private const int CommandBit = 8;

    /// <summary>Qt key codes that mean the same on every system (the native code of a profile made on a Mac isn't a Windows one).</summary>
    private static readonly Dictionary<int, string> QtKeys = new()
    {
        [0x20] = "Space",
        [0x01000000] = "Esc",
        [0x01000001] = "Tab",
        [0x01000002] = "Tab", // Backtab: Shift+Tab
        [0x01000003] = "Backspace",
        [0x01000004] = "Enter",
        [0x01000005] = "Enter", // on the number pad
        [0x01000006] = "Insert",
        [0x01000007] = "Delete",
        [0x01000008] = "Pause",
        [0x01000009] = "PrintScreen",
        [0x01000010] = "Home",
        [0x01000011] = "End",
        [0x01000012] = "Left",
        [0x01000013] = "Up",
        [0x01000014] = "Right",
        [0x01000015] = "Down",
        [0x01000016] = "PageUp",
        [0x01000017] = "PageDown",
        [0x01000024] = "CapsLock",
    };

    /// <summary>Qt codes of punctuation: what the key types, so only used when the Windows key code says nothing.</summary>
    private static readonly Dictionary<int, string> QtPunctuation = new()
    {
        ['+'] = "Plus",
        ['='] = "Plus",
        ['-'] = "Minus",
        [','] = "Comma",
        ['.'] = "Period",
        [';'] = "Semicolon",
        ['/'] = "Slash",
        ['`'] = "Backquote",
        ['['] = "LeftBracket",
        ['\\'] = "Backslash",
        [']'] = "RightBracket",
        ['\''] = "Quote",
    };

    /// <summary>One place for a combination: null when it is empty, or set to a key DeckHost can't send (<paramref name="IsUnreadable"/>).</summary>
    public sealed record Slot(string? Keys, bool IsUnreadable);

    /// <summary>The combinations in the action's settings, and how many are set but have no key DeckHost can send.</summary>
    public static (IReadOnlyList<string> Keys, int Unreadable) Read(JsonObject? settings)
    {
        var slots = ReadSlots(settings);
        return ([.. slots.Select(static slot => slot.Keys).OfType<string>()], slots.Count(static slot => slot.IsUnreadable));
    }

    /// <summary>The action's places for a combination, in order and with the empty ones.</summary>
    public static IReadOnlyList<Slot> ReadSlots(JsonObject? settings) =>
        [.. (settings?["Hotkeys"] as JsonArray ?? []).OfType<JsonObject>().Select(static slot =>
        {
            var qt = Number(slot, "QTKeyCode") ?? QtNoKey;
            var virtualKey = Number(slot, "VKeyCode") ?? -1;
            var modifiers = Modifiers(slot);
            return KeyName(qt, virtualKey) is { } key
                ? new Slot(string.Concat(modifiers.Select(static modifier => modifier + "+")) + key, IsUnreadable: false)
                : new Slot(null, modifiers.Count > 0 || virtualKey > 0 || (qt > 0 && qt != QtNoKey));
        })];

    private static string? KeyName(int qt, int virtualKey)
    {
        if (qt is (>= 'A' and <= 'Z') or (>= '0' and <= '9'))
        {
            return ((char)qt).ToString();
        }

        if (qt is >= 0x01000030 and <= 0x01000047)
        {
            return $"F{qt - 0x01000030 + 1}";
        }

        return QtKeys.GetValueOrDefault(qt)
               ?? (virtualKey is > 0 and <= ushort.MaxValue ? Hotkey.NameOf((ushort)virtualKey) : null)
               ?? QtPunctuation.GetValueOrDefault(qt);
    }

    private static List<string> Modifiers(JsonObject slot)
    {
        var bits = Number(slot, "KeyModifiers") ?? 0;
        var result = new List<string>();
        Add("KeyCtrl", ControlBit, "Ctrl");
        Add("KeyOption", AltBit, "Alt");
        Add("KeyShift", ShiftBit, "Shift");
        Add("KeyCmd", CommandBit, "Win");
        return result;

        // The named flags are clear; the bits only count for a file without them.
        void Add(string flag, int bit, string name)
        {
            // The StreamDock app has the modifiers on the right of the keyboard apart (RKeyCtrl, …).
            if (slot["R" + flag] is JsonValue right && right.TryGetValue<bool>(out var onRight) && onRight ||
                (slot[flag] is JsonValue value && value.TryGetValue<bool>(out var on) ? on : (bits & bit) != 0))
            {
                result.Add(name);
            }
        }
    }

    private static int? Number(JsonObject json, string key) =>
        json[key] is JsonValue value && value.TryGetValue<int>(out var number) ? number : null;
}
