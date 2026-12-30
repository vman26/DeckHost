namespace DeckHost.Contracts.Models;

/// <summary>What a key with a sound app shows of its app, each part on or off by itself.</summary>
/// <param name="Icon">The app's icon, as large as the other parts allow.</param>
/// <param name="Name">The app's name; always shown when there is no icon.</param>
/// <param name="Bar">The volume as a bar at the bottom.</param>
/// <param name="Border">The volume as a border that fills clockwise around the key.</param>
/// <param name="Percentage">The volume as a number.</param>
/// <param name="PercentageOnIcon">The number is drawn over the icon instead of below it.</param>
public sealed record SoundAppParts(bool Icon = true, bool Name = false, bool Bar = true, bool Border = false, bool Percentage = true, bool PercentageOnIcon = false);
