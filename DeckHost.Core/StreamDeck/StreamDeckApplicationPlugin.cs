using DeckHost.Contracts.Enums;
using DeckHost.Contracts.Interfaces;
using DeckHost.Contracts.Models;

namespace DeckHost.Core.StreamDeck;

/// <summary>Presents an installed Stream Deck plugin as a DeckHost application plugin.</summary>
public sealed class StreamDeckApplicationPlugin : IApplicationPlugin
{
    internal StreamDeckApplicationPlugin(StreamDeckRuntime runtime, StreamDeckManifest manifest)
    {
        Manifest = manifest;
        Actions = [.. manifest.Actions.Where(static action => action.VisibleInActionsList).Select(action => new StreamDeckAction(runtime, manifest, action))];
    }

    public StreamDeckManifest Manifest { get; }

    public string Id => Manifest.Uuid;

    public string Name => Manifest.Name;

    public string Version => Manifest.Version;

    public string? Author => Manifest.Author;

    public string? Description => Manifest.Description ?? Manifest.Category;

    public IReadOnlyCollection<IDeckAction> Actions { get; }
}

internal sealed class StreamDeckAction(StreamDeckRuntime runtime, StreamDeckManifest manifest, StreamDeckActionManifest action) : IDeckAction, Plugins.IPlacementAdvice, Plugins.IStaysAliveWhenHidden
{
    public string? AdviceFor(PhysicalControl control) => action.AdviceFor(control);

    public bool IsMadeFor(PhysicalControl control) => action.IsMadeFor(control);

    /// <summary>The action's icon from its manifest (Icon, without extension, @2x preferred).</summary>
    public string? ListIcon => manifest.ResolveImage(action.Icon);

    public string Id => action.Uuid;

    public string Name => action.Name;

    public string? Description => string.IsNullOrWhiteSpace(action.Tooltip) ? "Stream Deck plugin action." : action.Tooltip;

    // Any action goes on any control, whatever device its plugin was made for (a Stream Deck key, a
    // Stream Deck + dial, a StreamDock information display): the runtime tells the plugin the controller
    // that fits the control best (StreamDeckActionManifest.ControllerFor) and the host fits its pictures
    // to the control's shape (ControlAppearance.ImageFit).
    public InputCapabilities RequiredInputs => InputCapabilities.None;

    public OutputCapabilities RequiredOutputs => OutputCapabilities.None;

    public bool CanBeMultiActionStep => action.SupportedInMultiActions && action.SupportsKeypad;

    public bool HasSettingsPage => action.PropertyInspectorPath is not null;

    public Uri? GetSettingsPageUri(ActionContext context) => runtime.GetPropertyInspectorUri(manifest, action, context);

    public void OnAppear(ActionContext context) => runtime.Appear(manifest, action, context);

    public void OnDisappear(ActionContext context) => runtime.Disappear(manifest, action, context);

    public void OnLayoutHidden(ActionContext context) => runtime.Hide(manifest, action, context);

    public void OnHiddenPlacesChanged(IReadOnlyList<ActionContext> places) => runtime.SetHiddenPlaces(manifest, action, places);

    public void Execute(ActionContext context) => runtime.Execute(manifest, action, context);

    public void Render(IRenderContext context) => runtime.Render(manifest, action, context);
}
