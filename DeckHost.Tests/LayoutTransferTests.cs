using DeckHost.App.SystemPlugins;
using DeckHost.App.ViewModels;
using DeckHost.Contracts.Enums;
using DeckHost.Contracts.Models;

namespace DeckHost.Tests;

/// <summary>Where a binding moved to another page or folder lands, and how folders are copied.</summary>
public sealed class LayoutTransferTests
{
    private const string Device = "dev";
    private const string Page = "page";
    private const string Folder = "folder";
    private const string Inner = "inner";
    private const string Elsewhere = "elsewhere";
    private const string FirstKey = "key.0";
    private const string SecondKey = "key.1";
    private const string ThirdKey = "key.2";
    private const string Knob = "encoder.0";

    private static readonly IReadOnlyList<PhysicalControl> Controls =
    [
        Key(FirstKey),
        Key(SecondKey),
        Key(ThirdKey),
        new(Knob, "Knob", ControlType.Encoder, new Rect(0, 10, 10, 10), InputCapabilities.Rotate | InputCapabilities.Press, OutputCapabilities.None),
    ];

    private static PhysicalControl Key(string id) =>
        new(id, id, ControlType.Key, new Rect(0, 0, 10, 10), InputCapabilities.Press, OutputCapabilities.ColorImage, 8, 8);

    private static bool IsKey(PhysicalControl control) => control.Type == ControlType.Key;

    private static ControlBinding FolderKey(string controlId, string folderId) =>
        new(controlId, ProfileActionKind.Single,
            new ActionReference("deckhost.plugin.builtin", "Built-ins", FolderAction.ActionId, "Folder", InputCapabilities.Press, OutputCapabilities.None,
                new ActionSettings([new KeyValuePair<string, string>(FolderAction.FolderIdKey, folderId)])),
            new ControlAppearance(), []);

    private static DeviceProfile Layout(string id, string? parent, params ControlBinding[] bindings) =>
        new DeviceProfile(id, id, Device, bindings) { ParentId = parent, Kind = parent is null ? null : ProfileKinds.Folder };

    [Test]
    public void FindPlace_TheSameControlIsFree_UsesIt()
    {
        // Act
        var place = LayoutTransfer.FindPlace(Controls, SecondKey, static _ => false, IsKey);

        // Assert
        Assert.That(place, Is.EqualTo(SecondKey));
    }

    [Test]
    public void FindPlace_TheSameControlIsTaken_UsesTheFirstFreeOneThatFits()
    {
        // Arrange
        var taken = new HashSet<string> { FirstKey, SecondKey };

        // Act
        var place = LayoutTransfer.FindPlace(Controls, SecondKey, taken.Contains, IsKey);

        // Assert
        Assert.That(place, Is.EqualTo(ThirdKey));
    }

    [Test]
    public void FindPlace_NoFreeControlFits_ReturnsNull()
    {
        // Arrange
        var taken = new HashSet<string> { FirstKey, SecondKey, ThirdKey };

        // Act
        var place = LayoutTransfer.FindPlace(Controls, FirstKey, taken.Contains, IsKey);

        // Assert
        Assert.That(place, Is.Null);
    }

    [Test]
    public void Subtree_AFolderWithANestedFolder_HoldsBothButNotItsPage()
    {
        // Arrange
        DeviceProfile[] layouts = [Layout(Page, null), Layout(Folder, Page), Layout(Inner, Folder), Layout(Elsewhere, Page)];

        // Act
        var ids = LayoutTransfer.Subtree(Folder, layouts);

        // Assert
        Assert.That(ids, Is.EquivalentTo(new[] { Folder, Inner }));
    }

    [Test]
    public void CopyTree_ANestedFolder_GivesNewIdsAndPointsTheInnerFolderKeyAtTheCopy()
    {
        // Arrange
        DeviceProfile[] layouts = [Layout(Page, null), Layout(Folder, Page, FolderKey(SecondKey, Inner)), Layout(Inner, Folder)];
        var tree = LayoutTransfer.TreeOf(Folder, layouts);
        var next = 0;

        // Act
        var (copies, ids) = LayoutTransfer.CopyTree(Folder, tree, Elsewhere, () => $"copy{++next}");

        // Assert
        var outer = copies.Single(layout => layout.Id == ids[Folder]);
        var inner = copies.Single(layout => layout.Id == ids[Inner]);
        Assert.That(outer.ParentId, Is.EqualTo(Elsewhere));
        Assert.That(inner.ParentId, Is.EqualTo(outer.Id));
        Assert.That(LayoutTransfer.FolderIdOf(outer.Bindings.Single()), Is.EqualTo(inner.Id));
    }

    [Test]
    public void RepointFolder_NotAFolderKey_LeavesTheBindingAlone()
    {
        // Arrange
        var binding = FolderKey(FirstKey, Folder) with { Action = FolderKey(FirstKey, Folder).Action with { ActionId = FolderBackAction.ActionId } };

        // Act
        var result = LayoutTransfer.RepointFolder(binding, new Dictionary<string, string> { [Folder] = Elsewhere });

        // Assert
        Assert.That(result, Is.SameAs(binding));
    }
}
