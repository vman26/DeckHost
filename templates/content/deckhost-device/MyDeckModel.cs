using DeckHost.Contracts.Enums;
using DeckHost.Contracts.Models;

namespace MyDeck;

/// <summary>What the deck looks like: six keys in two rows, each with a 72×72 screen.</summary>
public static class MyDeckModel
{
    public const string DeviceId = "acme.deck6";
    public const int KeyCount = 6;

    public static DeviceDefinition Describe(bool isConnected) =>
        new(DeviceId, "Acme Deck 6", [.. Enumerable.Range(0, KeyCount).Select(Key)], isConnected)
        {
            Identity = new DeviceIdentity("Acme", "Deck 6", Connection: "USB"),
            Capabilities = DeviceCapabilities.Images,
        };

    private static PhysicalControl Key(int index) => new(
        Id: $"key.{index}",
        DisplayName: $"Key {index + 1}",
        Type: ControlType.Key,
        Bounds: new Rect(X: index % 3 * 84, Y: index / 3 * 84, Width: 72, Height: 72),
        Inputs: InputCapabilities.Press | InputCapabilities.Release | InputCapabilities.LongPress,
        Outputs: OutputCapabilities.ColorImage,
        RenderWidth: 72,
        RenderHeight: 72);
}
