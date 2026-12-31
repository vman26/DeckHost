using DeckHost.Contracts.Interfaces;
using DeckHost.Core.StreamDeck;
using System.Reflection;
using System.Text.Json;

using DeckHost.Core.Plugins.Isolation;

namespace DeckHost.Core.Plugins;

public enum PluginKind
{
    Device,
    Application,
}

/// <summary>A plugin that crashed so often that DeckHost stopped restarting it, and what to tell the user about it.</summary>
/// <param name="OfferedNode">The older Node.js it was made for and may need (<see cref="PluginCatalog.UseOfferedNode"/>), or null.</param>
/// <param name="LacksNode">It didn't crash: Node.js, which it runs on, couldn't be downloaded.</param>
public sealed record StoppedPlugin(string Id, string Name, string Problem, bool LacksNode = false, int? OfferedNode = null);

/// <summary>What the Plugin Manager shows for one plugin.</summary>
/// <param name="Source">Plugin format: "DeckHost" or "Stream Deck" (Elgato SDK plugins).</param>
/// <param name="Origin">Where it was installed from: a store source, "File" or "Built into DeckHost".</param>
public sealed record PluginEntry(
    string Id,
    string Name,
    string Version,
    string? Author,
    string? Description,
    PluginKind Kind,
    bool IsSystem,
    bool IsEnabled,
    bool CanDisable,
    bool CanUninstall,
    int? ActionCount,
    string? Error,
    string Source = PluginCatalog.DeckHostSource,
    string? Origin = null,
    string? Category = null,
    string? InstallDirectory = null,
    string? IconPath = null,
    IReadOnlyList<string>? Permissions = null,
    string? PreviousVersion = null,
    IReadOnlyList<string>? Warnings = null,
    bool? RunsInOwnProcess = null,
    string? ProcessStatus = null,
    string? Url = null,
    string? Repository = null)
{
    /// <summary>
    /// The systems it runs on, from its manifest: a Stream Deck manifest's <c>OS</c> list (null when it has none), a DeckHost
    /// plugin.json's <c>platforms</c> (every system when it has none, like the plugins that ship with DeckHost).
    /// </summary>
    public IReadOnlyList<string>? Platforms { get; init; }

    /// <summary>
    /// Its process crashed so often that DeckHost stopped restarting it (<see cref="ProcessStatus"/> says so);
    /// <see cref="PluginCatalog.RestartStopped"/> tries again.
    /// </summary>
    public bool HasStopped { get; init; }

    /// <summary>It starts once Node.js is downloaded (<see cref="ProcessStatus"/> says how far that is).</summary>
    public bool IsGettingNode { get; init; }

    /// <summary>It <see cref="HasStopped"/> because Node.js couldn't be downloaded, not because it crashed.</summary>
    public bool LacksNode { get; init; }

    /// <summary>The older Node.js it was made for, when it <see cref="HasStopped"/> on a newer one; <see cref="PluginCatalog.UseOfferedNode"/> tries it.</summary>
    public int? OfferedNode { get; init; }

    /// <summary>The plugin's README file in its folder (README.md, any case), or null.</summary>
    public string? ReadmePath => InstallDirectory is { } directory && Directory.Exists(directory)
        ? Directory.EnumerateFiles(directory).FirstOrDefault(static path =>
            Path.GetFileName(path).Equals("README.md", StringComparison.OrdinalIgnoreCase))
        : null;
}

/// <summary>
/// Keeps track of all plugins:
/// <list type="bullet">
/// <item>system plugins compiled into DeckHost (can be disabled unless required, never uninstalled);</item>
/// <item>DeckHost plugin packages (.zip with plugin.json) in <c>plugins/functional/&lt;id&gt;</c>;</item>
/// <item>Elgato Stream Deck SDK plugins (.streamDeckPlugin with a &lt;uuid&gt;.sdPlugin folder)
/// in <c>plugins/streamdeck</c>, run by <see cref="StreamDeckRuntime"/>.</item>
/// </list>
/// Thread-safe: install/uninstall can run on a background thread (Changed is raised on that thread).
/// </summary>
public sealed class PluginCatalog : IDisposable
{
    public const string DeckHostSource = "DeckHost";
    public const string StreamDeckSource = "Stream Deck";

    private const string StateFileName = "state.json";
    private const string StagingDirectoryName = ".staging";
    private const string PreviousDirectoryName = ".previous";

    private readonly string _rootDirectory;
    private readonly IReadOnlyList<IDevicePlugin> _devicePlugins;
    private readonly StreamDeckRuntime? _streamDeck;
    private readonly List<Slot> _slots = [];
    private readonly HashSet<string> _disabled = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _pendingRemoval = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>DeckHost plugins the user chose to run inside DeckHost (all others run in their own process).</summary>
    private readonly HashSet<string> _inProcess = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _origins = new(StringComparer.OrdinalIgnoreCase);
    private readonly Lock _sync = new();
    private IProgress<string>? _progress;
    private bool _changed;

    public PluginCatalog(
        string rootDirectory,
        IEnumerable<IDevicePlugin> devicePlugins,
        IEnumerable<IApplicationPlugin> systemPlugins,
        IEnumerable<string> requiredPluginIds,
        StreamDeckRuntime? streamDeckRuntime = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rootDirectory);
        _rootDirectory = rootDirectory;
        _devicePlugins = devicePlugins.ToList();
        _streamDeck = streamDeckRuntime;
        if (_streamDeck is not null)
        {
            _streamDeck.StatusChanged += OnStreamDeckStatusChanged;
        }

        var required = requiredPluginIds.ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var plugin in systemPlugins)
        {
            _slots.Add(new Slot(plugin.Id, SlotKind.System, IsRequired: required.Contains(plugin.Id), Directory: null) { Instance = plugin });
        }
    }

    public event EventHandler? Changed;

    /// <summary>
    /// A device plugin (a package with <c>"kind": "device"</c>) was loaded and should be handed to the device host.
    /// Raised on the thread that loads it, with the catalog's lock held: handlers must not block on the catalog.
    /// </summary>
    public event Action<IDevicePlugin>? DevicePluginLoaded;

    /// <summary>
    /// A device plugin is about to be disposed (disabled, replaced, uninstalled or the catalog is disposed): the device host
    /// must stop using it before this returns.
    /// </summary>
    public event Action<IDevicePlugin>? DevicePluginUnloading;

    /// <summary>
    /// Where the plugin packages that ship with DeckHost are (one folder per plugin, each with its plugin.json), read-only.
    /// An installed version of the same id wins. Set before <see cref="Load"/>.
    /// </summary>
    public string? BundledDirectory { get; init; }

    /// <summary>
    /// Starts plugin processes. With one, DeckHost plugins run in their own process unless the user
    /// chose otherwise (docs ADR 0007); without one (tests, tools), every plugin loads in this process.
    /// Set before <see cref="Load"/>.
    /// </summary>
    public IPluginProcessLauncher? ProcessLauncher { get; set; }

    /// <summary>Where plugin processes' messages go (level, text).</summary>
    public Action<string, string> PluginLog { get; set; } = static (_, _) => { };

    /// <summary>
    /// Runs a DeckHost plugin in its own process (the default) or inside DeckHost. Reloads it.
    /// </summary>
    public void SetRunInOwnProcess(string id, bool ownProcess, IProgress<string>? progress = null) => Run(progress, () =>
    {
        var slot = FindSlot(id);
        if (slot.Kind != SlotKind.Package)
        {
            throw new PluginException(T($"{slot.DisplayName} isn't a DeckHost plugin package: it can't be moved."));
        }

        if (ownProcess ? !_inProcess.Remove(slot.Id) : !_inProcess.Add(slot.Id))
        {
            return;
        }

        if (!_disabled.Contains(slot.Id))
        {
            Unload(slot);
            LoadInstance(slot);
        }

        SaveState();
        OnChanged();
    });

    /// <summary>The waits between restarts of a crashed plugin process; null for the usual ones (tests shorten them).</summary>
    internal IReadOnlyList<TimeSpan>? ProcessRestartDelays { get; init; }

    /// <summary>
    /// The plugins DeckHost gave up on (<see cref="PluginEntry.HasStopped"/>). Cheap, unlike <see cref="Entries"/>:
    /// the editor asks for every control.
    /// </summary>
    public IReadOnlyList<StoppedPlugin> StoppedPlugins
    {
        get
        {
            lock (_sync)
            {
                return [.. _slots.Where(slot => !_disabled.Contains(slot.Id))
                    .Select(slot => ProblemOf(slot) is { } problem ? new StoppedPlugin(slot.Id, slot.DisplayName, problem, LacksNode(slot), OfferedNodeOf(slot)) : null)
                    .OfType<StoppedPlugin>()];
            }
        }
    }

    /// <summary>
    /// Starts a plugin that stopped again, on the older Node.js it was made for (<see cref="PluginEntry.OfferedNode"/>),
    /// which is downloaded first when needed; it keeps running on that one.
    /// </summary>
    public void UseOfferedNode(string id)
    {
        if (_streamDeck?.UseOfferedNode(id) == true)
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    private int? OfferedNodeOf(Slot slot) => slot.Kind == SlotKind.StreamDeck ? _streamDeck?.OfferedNodeOf(slot.Id) : null;

    private bool LacksNode(Slot slot) => slot.Kind == SlotKind.StreamDeck && _streamDeck?.LacksNode(slot.Id) == true;

    private string? ProblemOf(Slot slot) => slot.Process is { } process ? process.Problem
        : slot.Kind == SlotKind.StreamDeck ? _streamDeck?.ProblemOf(slot.Id) : null;

    /// <summary>
    /// Starts a plugin again that crashed so often that DeckHost gave up on it (<see cref="PluginEntry.HasStopped"/>);
    /// does nothing for any other plugin. Its keys come back by themselves.
    /// </summary>
    public void RestartStopped(string id)
    {
        PluginProcessHost? process;
        lock (_sync)
        {
            process = FindSlot(id).Process;
        }

        // Without the lock: starting takes a moment, and reports through Changed.
        if (process is not null ? process.RestartStopped() : _streamDeck?.RestartStopped(id) == true)
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    private void OnProcessStatusChanged(object? sender, EventArgs e) => Changed?.Invoke(this, EventArgs.Empty);

    private void OnStreamDeckStatusChanged(string pluginUuid) => Changed?.Invoke(this, EventArgs.Empty);

    public static string DefaultRootDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData, Environment.SpecialFolderOption.Create),
        "DeckHost",
        "plugins");

    public string InstallDirectory => Path.Combine(_rootDirectory, "functional");

    public string StreamDeckDirectory => Path.Combine(_rootDirectory, "streamdeck");

    public bool SupportsStreamDeckPlugins => _streamDeck is not null;

    // ---------------------------------------------------------------- thread-safe public surface
    // Installing and uninstalling can take seconds (downloads, unpacking, stopping processes), so
    // callers run them on a background thread. Every public member takes the same (re-entrant) lock,
    // and Changed is raised after it is released, on the calling thread.

    public IReadOnlyList<IApplicationPlugin> EnabledApplicationPlugins
    {
        get
        {
            lock (_sync)
            {
                return EnabledApplicationPluginsCore;
            }
        }
    }

    /// <summary>The device plugins loaded from packages (bundled or installed) that are enabled.</summary>
    public IReadOnlyList<IDevicePlugin> EnabledDevicePlugins
    {
        get
        {
            lock (_sync)
            {
                return [.. _slots.Where(slot => slot.DeviceInstance is not null && !_disabled.Contains(slot.Id)).Select(slot => slot.DeviceInstance!)];
            }
        }
    }

    public IReadOnlyList<PluginEntry> Entries
    {
        get
        {
            lock (_sync)
            {
                return EntriesCore;
            }
        }
    }

    public bool IsInstalled(string id)
    {
        lock (_sync)
        {
            return IsInstalledCore(id);
        }
    }

    /// <summary>Finishes pending removals and loads (and starts) the enabled installed plugins.</summary>
    /// <summary>
    /// False in safe mode: the installed packages, Stream Deck and OpenAction plugins are neither loaded nor started
    /// (whatever crashed DeckHost can't run again), and their saved state is left as it is.
    /// </summary>
    public bool LoadsExtraPlugins { get; init; } = true;

    public void Load() => Run(null, LoadCore);

    /// <summary>
    /// Installs (or upgrades) a DeckHost package (.zip with plugin.json) or a Stream Deck plugin
    /// (.streamDeckPlugin / .zip with a &lt;uuid&gt;.sdPlugin folder), checked in a staging folder first.
    /// </summary>
    /// <param name="fallbackId">Plugin id for Stream Deck archives without a .sdPlugin folder.</param>
    /// <param name="origin">Where the package came from (store source or "File"), shown in the Plugin Manager.</param>
    public PluginEntry Install(string packagePath, string? fallbackId = null, IProgress<string>? progress = null, string? origin = null)
    {
        PluginEntry? entry = null;
        Run(progress, () =>
        {
            entry = InstallCore(packagePath, fallbackId);
            _origins[entry.Id] = origin ?? "File";
            SaveState();
            entry = ToEntry(FindSlot(entry.Id));
        });
        return entry!;
    }

    /// <summary>
    /// Records where installed plugins came from when that is unknown (e.g. installed by an older
    /// DeckHost), matching them against the store catalogs by id. Known origins are kept.
    /// </summary>
    public void RecordUnknownOrigins(IEnumerable<(string Id, string Origin)> candidates) => Run(null, () =>
    {
        var updated = false;
        foreach (var (id, origin) in candidates)
        {
            if (_slots.Any(slot => slot.Kind != SlotKind.System && string.Equals(slot.Id, id, StringComparison.OrdinalIgnoreCase))
                && !_origins.ContainsKey(id))
            {
                _origins[id] = origin;
                updated = true;
            }
        }

        if (updated)
        {
            SaveState();
            OnChanged();
        }
    });

    public void Uninstall(string id, IProgress<string>? progress = null) => Run(progress, () => UninstallCore(id));

    /// <summary>Goes back to the version that was installed before the last update (which is kept in turn).</summary>
    public PluginEntry RollBack(string id, IProgress<string>? progress = null)
    {
        PluginEntry? entry = null;
        Run(progress, () => entry = RollBackCore(id));
        return entry!;
    }

    public void SetEnabled(string id, bool enabled, IProgress<string>? progress = null) => Run(progress, () => SetEnabledCore(id, enabled));

    public void Dispose() => Run(null, DisposeCore);

    private void Run(IProgress<string>? progress, Action work)
    {
        bool changed;
        lock (_sync)
        {
            _progress = progress;
            _changed = false;
            try
            {
                work();
            }
            finally
            {
                _progress = null;
                changed = _changed;
            }
        }

        if (changed)
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    private void OnChanged() => _changed = true;

    private void Report(string message) => _progress?.Report(message);

    // ---------------------------------------------------------------- implementation (called under the lock)

    private IReadOnlyList<IApplicationPlugin> EnabledApplicationPluginsCore =>
        [.. _slots.Where(slot => slot.Instance is not null && !_disabled.Contains(slot.Id)).Select(slot => slot.Instance!)];

    /// <summary>
    /// What a device plugin supports: its models when it lists them (<see cref="IDeviceModelCatalog"/>),
    /// else the devices it has now. Several models are summed up, not listed.
    /// </summary>
    internal static string DescribeSupport(IDevicePlugin plugin)
    {
        IEnumerable<string> names;
        try
        {
            names = (plugin is IDeviceModelCatalog catalog ? catalog.DescribeModels() : plugin.Devices)
                .Select(static device => device.Identity?.Model ?? device.Name)
                .Distinct(StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception)
        {
            names = plugin.Devices.Select(static device => device.Name).Distinct(StringComparer.OrdinalIgnoreCase);
        }

        var list = names.ToList();
        return list.Count switch
        {
            0 => T("Devices you add yourself."),
            <= 4 => T($"Supports {string.Join(", ", list)}."),
            _ => T($"Supports {list.Count} models, such as {string.Join(", ", list.Take(3))}."),
        };
    }

    private IReadOnlyList<PluginEntry> EntriesCore =>
    [
        .. _devicePlugins.Select(plugin => new PluginEntry(
            plugin.Id,
            plugin.Name,
            plugin.GetType().Assembly.GetName().Version?.ToString(3) ?? "1.0.0",
            null,
            DescribeSupport(plugin),
            PluginKind.Device,
            IsSystem: true,
            IsEnabled: true,
            CanDisable: false,
            CanUninstall: false,
            ActionCount: null,
            Error: null)
        {
            Platforms = PluginPlatforms.All,
        }),
        .. _slots.Select(ToEntry),
    ];

    private bool IsInstalledCore(string id) => _slots.Any(slot => string.Equals(slot.Id, id, StringComparison.OrdinalIgnoreCase));

    private void LoadCore()
    {
        LoadState();

        foreach (var id in _pendingRemoval.ToList())
        {
            if (TryDeleteDirectory(Path.Combine(InstallDirectory, id)) && TryDeleteDirectory(Path.Combine(StreamDeckDirectory, id + ".sdPlugin")))
            {
                _pendingRemoval.Remove(id);
            }
        }

        if (LoadsExtraPlugins && Directory.Exists(InstallDirectory))
        {
            foreach (var directory in Directory.EnumerateDirectories(InstallDirectory).Order(StringComparer.OrdinalIgnoreCase))
            {
                var id = Path.GetFileName(directory);
                if (_pendingRemoval.Contains(id) || IsInstalled(id))
                {
                    continue;
                }

                var slot = new Slot(id, SlotKind.Package, IsRequired: false, directory);
                _slots.Add(slot);
                try
                {
                    slot.Manifest = PluginManifest.Parse(File.ReadAllText(Path.Combine(directory, PluginManifest.FileName)));
                    if (!_disabled.Contains(id))
                    {
                        LoadInstance(slot);
                    }
                }
                catch (Exception ex) when (ex is PluginException or IOException or UnauthorizedAccessException)
                {
                    slot.Error = ex.Message;
                }
            }
        }

        // The plugins that ship with DeckHost: loaded like installed ones, but read-only and shadowed by an installed version.
        // They aren't "extra": safe mode still loads them, because the devices need them.
        if (BundledDirectory is { } bundled && Directory.Exists(bundled))
        {
            foreach (var directory in Directory.EnumerateDirectories(bundled).Order(StringComparer.OrdinalIgnoreCase))
            {
                if (!File.Exists(Path.Combine(directory, PluginManifest.FileName)))
                {
                    continue;
                }

                // The id comes from plugin.json: the folder is named with dashes (deckhost-device-mirabox), because macOS
                // codesign takes a folder with a dot in its name inside the app for a nested bundle and refuses to sign it.
                PluginManifest manifest;
                try
                {
                    manifest = PluginManifest.Parse(File.ReadAllText(Path.Combine(directory, PluginManifest.FileName)));
                }
                catch (Exception ex) when (ex is PluginException or IOException or UnauthorizedAccessException)
                {
                    _slots.Add(new Slot(Path.GetFileName(directory), SlotKind.Package, IsRequired: false, directory) { IsBundled = true, Error = ex.Message });
                    continue;
                }

                if (IsInstalled(manifest.Id))
                {
                    continue;
                }

                var slot = new Slot(manifest.Id, SlotKind.Package, IsRequired: false, directory) { IsBundled = true, Manifest = manifest };
                _slots.Add(slot);
                try
                {
                    if (!_disabled.Contains(slot.Id))
                    {
                        LoadInstance(slot);
                    }
                }
                catch (Exception ex) when (ex is PluginException or IOException or UnauthorizedAccessException)
                {
                    slot.Error = ex.Message;
                }
            }
        }

        if (LoadsExtraPlugins && _streamDeck is not null && Directory.Exists(StreamDeckDirectory))
        {
            foreach (var directory in Directory.EnumerateDirectories(StreamDeckDirectory, "*.sdPlugin").Order(StringComparer.OrdinalIgnoreCase))
            {
                try
                {
                    var manifest = StreamDeckManifest.Load(directory);
                    if (_pendingRemoval.Contains(manifest.Uuid) || IsInstalled(manifest.Uuid))
                    {
                        continue;
                    }

                    var slot = new Slot(manifest.Uuid, SlotKind.StreamDeck, IsRequired: false, directory) { StreamDeckManifest = manifest };
                    _slots.Add(slot);
                    if (!_disabled.Contains(slot.Id))
                    {
                        StartStreamDeck(slot);
                    }
                }
                catch (Exception ex) when (ex is InvalidDataException or IOException or JsonException)
                {
                    _slots.Add(new Slot(Path.GetFileName(directory), SlotKind.StreamDeck, IsRequired: false, directory) { Error = ex is ProtectedPluginException ? ex.Message : T($"Invalid plugin: {ex.Message}") });
                }
            }
        }

        if (!LoadsExtraPlugins)
        {
            return;
        }

        TryDeleteDirectory(Path.Combine(_rootDirectory, StagingDirectoryName));
        SaveState();
    }

    private PluginEntry InstallCore(string packagePath, string? fallbackId)
    {
        if (!LoadsExtraPlugins)
        {
            throw new PluginException(T("Safe mode is on: plugins can't be installed until DeckHost is restarted normally."));
        }

        if (!File.Exists(packagePath))
        {
            throw new PluginException(T($"Package not found: {packagePath}"));
        }

        var stagingDirectory = Path.Combine(_rootDirectory, StagingDirectoryName, Guid.NewGuid().ToString("N"));
        try
        {
            Report(T("Unpacking…"));
            ExtractPackage(packagePath, stagingDirectory, depth: 0);

            if (File.Exists(Path.Combine(stagingDirectory, PluginManifest.FileName)))
            {
                return InstallDeckHostPackage(stagingDirectory);
            }

            var sdPluginDirectory = FindStreamDeckFolder(stagingDirectory, fallbackId);
            if (sdPluginDirectory is not null)
            {
                return InstallStreamDeckPlugin(sdPluginDirectory);
            }

            throw new PluginException(T("This isn't a DeckHost plugin (no plugin.json) or a Stream Deck plugin (no .sdPlugin folder with a manifest.json)."));
        }
        finally
        {
            TryDeleteDirectory(stagingDirectory);
        }
    }

    private void UninstallCore(string id)
    {
        var slot = FindSlot(id);
        if (slot.Kind == SlotKind.System)
        {
            throw new PluginException(T($"{slot.DisplayName} is a system plugin and can't be uninstalled. You can disable it instead."));
        }

        if (slot.IsBundled)
        {
            throw new PluginException(T($"{slot.DisplayName} ships with DeckHost and can't be uninstalled. You can disable it instead."));
        }

        Unload(slot);
        _slots.Remove(slot);
        _disabled.Remove(slot.Id);
        _origins.Remove(slot.Id);
        Report(T("Removing files…"));
        if (slot.Directory is not null && !TryDeleteDirectory(slot.Directory))
        {
            _pendingRemoval.Add(slot.Id);
        }

        TryDeleteDirectory(PreviousDirectoryOf(slot.Id, slot.Kind));

        SaveState();
        OnChanged();
    }

    private void SetEnabledCore(string id, bool enabled)
    {
        var slot = FindSlot(id);
        if (slot.IsRequired && !enabled)
        {
            throw new PluginException(T($"{slot.DisplayName} is required by the editor and can't be disabled."));
        }

        if (enabled == !_disabled.Contains(slot.Id))
        {
            return;
        }

        if (enabled)
        {
            _disabled.Remove(slot.Id);
            switch (slot.Kind)
            {
                case SlotKind.Package:
                    LoadInstance(slot);
                    break;
                case SlotKind.StreamDeck:
                    StartStreamDeck(slot);
                    break;
            }
        }
        else
        {
            _disabled.Add(slot.Id);
            Unload(slot);
        }

        SaveState();
        OnChanged();
    }

    private void DisposeCore()
    {
        if (_streamDeck is not null)
        {
            _streamDeck.StatusChanged -= OnStreamDeckStatusChanged;
        }

        foreach (var slot in _slots)
        {
            Unload(slot);
        }
    }

    // ---------------------------------------------------------------- installing

    private static void ExtractPackage(string packagePath, string target, int depth)
    {
        try
        {
            PackageArchive.Extract(packagePath, target);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            throw new PluginException(T($"Could not unpack the package: {ex.Message}"));
        }

        // Some downloads wrap the real package in another archive (a single .streamDeckPlugin or .zip inside).
        var entries = Directory.GetFileSystemEntries(target);
        if (depth == 0 && entries.Length == 1 && File.Exists(entries[0]) &&
            (entries[0].EndsWith(".streamDeckPlugin", StringComparison.OrdinalIgnoreCase) || entries[0].EndsWith(".zip", StringComparison.OrdinalIgnoreCase)))
        {
            var inner = entries[0] + ".inner";
            File.Move(entries[0], inner);
            ExtractPackage(inner, target, depth + 1);
            File.Delete(inner);
        }
    }

    private static string? FindStreamDeckFolder(string root, string? fallbackId)
    {
        var folder = Directory.EnumerateDirectories(root, "*.sdPlugin", SearchOption.AllDirectories)
            .FirstOrDefault(directory => File.Exists(Path.Combine(directory, "manifest.json")));
        if (folder is not null)
        {
            return folder;
        }

        if (fallbackId is not null && File.Exists(Path.Combine(root, "manifest.json")))
        {
            var renamed = Path.Combine(Path.GetDirectoryName(root)!, fallbackId + ".sdPlugin");
            Directory.Move(root, renamed);
            Directory.CreateDirectory(root);
            return renamed;
        }

        return null;
    }

    private PluginEntry InstallDeckHostPackage(string stagingDirectory)
    {
        var manifest = PluginManifest.Parse(File.ReadAllText(Path.Combine(stagingDirectory, PluginManifest.FileName)));
        EnsureNotSystem(manifest.Id);

        // Trial load: proves the package contains a working plugin before anything is replaced.
        var trial = new Slot(manifest.Id, SlotKind.Package, IsRequired: false, stagingDirectory) { Manifest = manifest, IsTrial = true };
        LoadInstance(trial);
        Unload(trial);

        var targetDirectory = Path.Combine(InstallDirectory, manifest.Id);
        ReplaceExisting(manifest.Id, targetDirectory, SlotKind.Package);
        Directory.CreateDirectory(InstallDirectory);
        Directory.Move(stagingDirectory, targetDirectory);

        var slot = new Slot(manifest.Id, SlotKind.Package, IsRequired: false, targetDirectory) { Manifest = manifest };
        _slots.Add(slot);
        _disabled.Remove(manifest.Id);
        _pendingRemoval.Remove(manifest.Id);
        LoadInstance(slot);
        SaveState();
        OnChanged();
        return ToEntry(slot);
    }

    private PluginEntry InstallStreamDeckPlugin(string sdPluginDirectory)
    {
        if (_streamDeck is null)
        {
            throw new PluginException(T("Stream Deck plugins aren't supported in this build."));
        }

        StreamDeckManifest manifest;
        try
        {
            manifest = StreamDeckManifest.Load(sdPluginDirectory);
        }
        catch (ProtectedPluginException ex)
        {
            throw new PluginException(ex.Message, ex);
        }
        catch (Exception ex) when (ex is InvalidDataException or JsonException or IOException)
        {
            throw new PluginException(T($"The Stream Deck plugin's manifest.json can't be read: {ex.Message}"));
        }

        EnsureNotSystem(manifest.Uuid);
        var targetDirectory = Path.Combine(StreamDeckDirectory, manifest.Uuid + ".sdPlugin");
        ReplaceExisting(manifest.Uuid, targetDirectory, SlotKind.StreamDeck);
        Directory.CreateDirectory(StreamDeckDirectory);
        Directory.Move(sdPluginDirectory, targetDirectory);

        var slot = new Slot(manifest.Uuid, SlotKind.StreamDeck, IsRequired: false, targetDirectory) { StreamDeckManifest = StreamDeckManifest.Load(targetDirectory) };
        _slots.Add(slot);
        _disabled.Remove(slot.Id);
        _pendingRemoval.Remove(slot.Id);
        StartStreamDeck(slot);
        SaveState();
        OnChanged();
        return ToEntry(slot);
    }

    private void EnsureNotSystem(string id)
    {
        if (_slots.Any(slot => slot.Kind == SlotKind.System && string.Equals(slot.Id, id, StringComparison.OrdinalIgnoreCase)) ||
            _devicePlugins.Any(plugin => string.Equals(plugin.Id, id, StringComparison.OrdinalIgnoreCase)))
        {
            throw new PluginException(T($"'{id}' is a system plugin and is already part of DeckHost."));
        }
    }

    /// <summary>
    /// Unloads the installed version of <paramref name="id"/> and moves its files aside as the
    /// previous version (replacing an older one), so <see cref="RollBack"/> can bring it back.
    /// </summary>
    private void ReplaceExisting(string id, string targetDirectory, SlotKind kind)
    {
        var existing = _slots.FirstOrDefault(slot => string.Equals(slot.Id, id, StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
        {
            Unload(existing);
            _slots.Remove(existing);
        }

        if (!Directory.Exists(targetDirectory))
        {
            return;
        }

        var previous = PreviousDirectoryOf(id, kind);
        if (TryDeleteDirectory(previous))
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(previous)!);
                Directory.Move(targetDirectory, previous);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Couldn't keep it: replace it without a way back.
            }
        }

        if (Directory.Exists(targetDirectory) && !TryDeleteDirectory(targetDirectory))
        {
            throw new PluginException(T("The previous version's files are in use; restart DeckHost and install again."));
        }
    }

    private PluginEntry RollBackCore(string id)
    {
        var slot = FindSlot(id);
        var previous = PreviousDirectoryOf(slot.Id, slot.Kind);
        if (slot.Kind == SlotKind.System || !Directory.Exists(previous))
        {
            throw new PluginException(T($"There is no earlier version of {slot.DisplayName} to go back to."));
        }

        // Install the kept version like a package; the current one becomes the kept one.
        var staging = Path.Combine(_rootDirectory, StagingDirectoryName, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        try
        {
            var unpacked = Path.Combine(staging, Path.GetFileName(previous));
            Directory.Move(previous, unpacked);
            Report(T($"Going back to the earlier version of {slot.DisplayName}…"));
            return slot.Kind == SlotKind.StreamDeck ? InstallStreamDeckPlugin(unpacked) : InstallDeckHostPackage(unpacked);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new PluginException(T($"Could not go back: {ex.Message}"));
        }
        finally
        {
            TryDeleteDirectory(staging);
        }
    }

    // ---------------------------------------------------------------- loading

    private void StartStreamDeck(Slot slot)
    {
        if (_streamDeck is null || slot.StreamDeckManifest is not { } manifest)
        {
            return;
        }

        slot.Error = null;
        slot.Instance = _streamDeck.CreatePlugin(manifest);
        try
        {
            Report(T($"Starting {manifest.Name}…"));
            _streamDeck.Start(manifest);
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or System.ComponentModel.Win32Exception)
        {
            // Keep the actions visible so existing mappings stay resolved; they just do nothing.
            slot.Error = ex.Message;
        }
    }

    private void LoadInstance(Slot slot)
    {
        if (slot.Instance is not null || slot.DeviceInstance is not null || slot.Directory is null || slot.Manifest is null)
        {
            return;
        }

        slot.Error = null;
        if (slot.Manifest.IsDevice)
        {
            LoadDevicePlugin(slot);
            return;
        }

        if (ProcessLauncher is { } launcher && !_inProcess.Contains(slot.Id))
        {
            // Its own process: a crash or a hang there can't take DeckHost down.
            var process = ProcessRestartDelays is { } delays
                ? new PluginProcessHost(slot.Manifest, slot.Directory, launcher, PluginLog) { RestartDelays = delays }
                : new PluginProcessHost(slot.Manifest, slot.Directory, launcher, PluginLog);
            try
            {
                Report(T($"Starting {slot.Manifest.Name}…"));
                slot.Instance = process.Start();
                slot.Process = process;
                process.StatusChanged += OnProcessStatusChanged;
            }
            catch (PluginException ex)
            {
                process.Dispose();
                slot.Error = ex.Message;
                throw;
            }

            return;
        }

        try
        {
            var (instance, context) = LoadInProcess(slot.Directory, slot.Manifest);
            slot.Instance = instance;
            slot.Context = context;
        }
        catch (PluginException ex)
        {
            slot.Error = ex.Message;
            throw;
        }
    }

    /// <summary>
    /// Loads a device plugin package inside DeckHost: devices need the live output and input callbacks, which don't
    /// cross a process boundary yet. A trial slot (an install being checked) is created but not announced.
    /// </summary>
    private void LoadDevicePlugin(Slot slot)
    {
        try
        {
            Report(T($"Starting {slot.Manifest!.Name}…"));
            var (instance, context) = LoadDeviceInProcess(slot.Directory!, slot.Manifest);
            slot.DeviceInstance = instance;
            slot.Context = context;
        }
        catch (PluginException ex)
        {
            slot.Error = ex.Message;
            throw;
        }

        if (!slot.IsTrial && !_disabled.Contains(slot.Id))
        {
            DevicePluginLoaded?.Invoke(slot.DeviceInstance!);
        }
    }

    /// <summary>
    /// <c>DeckHost --check-native</c>: loads each device plugin package in <paramref name="directory"/> (the bundled ones) and runs
    /// its self-check, a <c>public static (bool Ok, string Report) CheckRuntime()</c> on the plugin class, when it has one
    /// (MiraBox loads its native bridge and lists the devices). Nothing is started and no device changes.
    /// </summary>
    public static (bool Ok, string Report) CheckDevicePlugins(string directory)
    {
        var lines = new List<string>();
        var ok = true;
        if (!Directory.Exists(directory))
        {
            return (false, $"The bundled plugins folder is missing: {directory}");
        }

        foreach (var folder in Directory.EnumerateDirectories(directory).Order(StringComparer.OrdinalIgnoreCase))
        {
            var manifestPath = Path.Combine(folder, PluginManifest.FileName);
            if (!File.Exists(manifestPath))
            {
                continue;
            }

            try
            {
                var manifest = PluginManifest.Parse(File.ReadAllText(manifestPath));
                if (!manifest.IsDevice)
                {
                    continue;
                }

                var (instance, _) = LoadDeviceInProcess(folder, manifest);
                try
                {
                    var check = instance.GetType().GetMethod("CheckRuntime", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static, Type.EmptyTypes);
                    if (check?.Invoke(null, null) is ValueTuple<bool, string> result)
                    {
                        var (pluginOk, report) = result;
                        ok &= pluginOk;
                        lines.Add($"{manifest.Name}: {(pluginOk ? "OK" : "FAILED")}");
                        lines.Add(report);
                    }
                    else
                    {
                        lines.Add($"{manifest.Name}: loaded.");
                    }
                }
                finally
                {
                    instance.Dispose();
                }
            }
            catch (Exception ex) when (ex is PluginException or IOException or UnauthorizedAccessException or System.Reflection.TargetInvocationException)
            {
                ok = false;
                lines.Add($"{Path.GetFileName(folder)}: FAILED: {ex.InnerException?.Message ?? ex.Message}");
            }
        }

        if (lines.Count == 0)
        {
            return (false, $"No device plugins in {directory}.");
        }

        return (ok, string.Join(Environment.NewLine, lines));
    }

    /// <summary>A public constructor DeckHost can call without arguments: none, or only optional ones (a plugin may take a data folder for its tests).</summary>
    private static System.Reflection.ConstructorInfo? FindDeviceConstructor(Type type) =>
        type.GetConstructors().FirstOrDefault(static constructor => constructor.GetParameters().All(static parameter => parameter.IsOptional && parameter.HasDefaultValue));

    /// <summary>Loads a device plugin package into this process (its own collectible context).</summary>
    internal static (IDevicePlugin Instance, PluginLoadContext Context) LoadDeviceInProcess(string directory, PluginManifest manifest)
    {
        var context = new PluginLoadContext(directory, manifest.Id, collectible: false);
        try
        {
            var assemblyPath = Path.Combine(directory, manifest.Assembly);
            if (!File.Exists(assemblyPath))
            {
                throw new PluginException(T($"The package does not contain {manifest.Assembly}."));
            }

            var assembly = context.LoadPluginAssembly(manifest.Assembly);
            var pluginType = GetLoadableTypes(assembly)
                .FirstOrDefault(type => type is { IsAbstract: false, IsInterface: false } &&
                                        typeof(IDevicePlugin).IsAssignableFrom(type) &&
                                        FindDeviceConstructor(type) is not null)
                ?? throw new PluginException(T($"{manifest.Assembly} contains no public IDevicePlugin with a parameterless constructor (built against this DeckHost.Contracts?)."));

            var constructor = FindDeviceConstructor(pluginType)!;
            var instance = (IDevicePlugin)constructor.Invoke([.. constructor.GetParameters().Select(static parameter => parameter.DefaultValue)]);
            if (!string.Equals(instance.Id, manifest.Id, StringComparison.OrdinalIgnoreCase))
            {
                instance.Dispose();
                throw new PluginException(T($"The plugin reports id '{instance.Id}' but its manifest says '{manifest.Id}'."));
            }

            return (instance, context);
        }
        catch (Exception ex) when (ex is not PluginException)
        {
            context.TryUnload();
            throw new PluginException(T($"The plugin could not be loaded: {ex.Message}"), ex);
        }
        catch
        {
            context.TryUnload();
            throw;
        }
    }

    /// <summary>Loads a plugin package into this process (its own collectible context).</summary>
    internal static (IApplicationPlugin Instance, PluginLoadContext Context) LoadInProcess(string directory, PluginManifest manifest)
    {
        var context = new PluginLoadContext(directory, manifest.Id);
        try
        {
            var assemblyPath = Path.Combine(directory, manifest.Assembly);
            if (!File.Exists(assemblyPath))
            {
                throw new PluginException(T($"The package does not contain {manifest.Assembly}."));
            }

            var assembly = context.LoadPluginAssembly(manifest.Assembly);
            var pluginType = GetLoadableTypes(assembly)
                .FirstOrDefault(type => type is { IsAbstract: false, IsInterface: false } &&
                                        typeof(IApplicationPlugin).IsAssignableFrom(type) &&
                                        type.GetConstructor(Type.EmptyTypes) is not null)
                ?? throw new PluginException(T($"{manifest.Assembly} contains no public IApplicationPlugin with a parameterless constructor (built against this DeckHost.Contracts?)."));

            var instance = (IApplicationPlugin)Activator.CreateInstance(pluginType)!;
            if (!string.Equals(instance.Id, manifest.Id, StringComparison.OrdinalIgnoreCase))
            {
                (instance as IDisposable)?.Dispose();
                throw new PluginException(T($"The plugin reports id '{instance.Id}' but its manifest says '{manifest.Id}'."));
            }

            return (instance, context);
        }
        catch (Exception ex)
        {
            context.Unload();
            var message = ex is PluginException ? ex.Message : T($"Failed to load: {ex.GetBaseException().Message}");
            throw ex as PluginException ?? new PluginException(message, ex);
        }
    }

    private static IEnumerable<Type> GetLoadableTypes(Assembly assembly)
    {
        try
        {
            return assembly.GetExportedTypes();
        }
        catch (ReflectionTypeLoadException ex)
        {
            return ex.Types.Where(static type => type is not null)!;
        }
    }

    private void Unload(Slot slot)
    {
        switch (slot.Kind)
        {
            case SlotKind.System:
                return;
            case SlotKind.StreamDeck:
                Report(T($"Stopping {slot.DisplayName}…"));
                _streamDeck?.Stop(slot.Id);
                slot.Instance = null;
                return;
        }

        if (slot.DeviceInstance is { } device)
        {
            Report(T($"Stopping {slot.DisplayName}…"));
            slot.DeviceInstance = null;
            if (!slot.IsTrial)
            {
                try
                {
                    DevicePluginUnloading?.Invoke(device);
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    PluginLog("Warning", $"The device host failed to let go of {slot.DisplayName}: {ex.Message}");
                }
            }

            try
            {
                device.Dispose();
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // A plugin failing to clean up must not block uninstalling it.
            }

            slot.Context?.TryUnload();
            slot.Context = null;
            return;
        }

        if (slot.Process is { } process)
        {
            Report(T($"Stopping {slot.DisplayName}…"));
            process.StatusChanged -= OnProcessStatusChanged;
            process.Dispose();
            slot.Process = null;
            slot.Instance = null;
            return;
        }

        try
        {
            (slot.Instance as IDisposable)?.Dispose();
        }
        catch
        {
            // A plugin failing to clean up must not block uninstalling it.
        }

        slot.Instance = null;
        slot.Context?.Unload();
        slot.Context = null;
    }

    // ---------------------------------------------------------------- helpers

    private Slot FindSlot(string id) =>
        _slots.FirstOrDefault(slot => string.Equals(slot.Id, id, StringComparison.OrdinalIgnoreCase))
        ?? throw new PluginException(T($"Unknown plugin '{id}'."));

    private PluginEntry ToEntry(Slot slot)
    {
        var instance = slot.Instance;
        var sd = slot.StreamDeckManifest;
        var isDevicePackage = slot.Manifest?.IsDevice == true;
        return new PluginEntry(
            slot.Id,
            instance?.Name ?? slot.DeviceInstance?.Name ?? slot.Manifest?.Name ?? sd?.Name ?? slot.Id,
            slot.Manifest?.Version ?? sd?.Version ?? instance?.Version ?? "?",
            slot.Manifest?.Author ?? sd?.Author ?? instance?.Author,
            slot.Manifest?.Description ?? sd?.Description ?? instance?.Description,
            sd is { IsDevicePlugin: true } || isDevicePackage ? PluginKind.Device : PluginKind.Application,
            slot.Kind == SlotKind.System,
            IsEnabled: !_disabled.Contains(slot.Id) && (slot.Error is null || slot.Kind == SlotKind.StreamDeck),
            CanDisable: !slot.IsRequired,
            CanUninstall: slot.Kind != SlotKind.System && !slot.IsBundled,
            instance?.Actions.Count,
            slot.Error,
            slot.Kind == SlotKind.StreamDeck ? StreamDeckSource : DeckHostSource,
            slot.Kind == SlotKind.System ? "Built into DeckHost" : slot.IsBundled ? "Bundled with DeckHost" : _origins.GetValueOrDefault(slot.Id, "File"),
            slot.StreamDeckManifest?.Category,
            slot.Directory,
            IconPathOf(slot),
            slot.Manifest?.Permissions,
            PreviousVersionOf(slot),
            slot.Kind == SlotKind.Package && slot.Directory is { } directory && slot.Error is null
                ? [.. PluginDiagnostics.CheckFolder(directory).Select(static problem => problem.Message)]
                : null,
            slot.Kind == SlotKind.Package && ProcessLauncher is not null && !isDevicePackage ? !_inProcess.Contains(slot.Id) : null,
            slot.Process is { } process ? process.Problem ?? process.Status
                : slot.Kind == SlotKind.StreamDeck && _streamDeck is not null && !_disabled.Contains(slot.Id) ? _streamDeck.ProblemOf(slot.Id) ?? _streamDeck.StatusOf(slot.Id)
                : slot.Kind == SlotKind.Package && ProcessLauncher is not null && slot.Instance is not null && _inProcess.Contains(slot.Id) ? T("Runs inside DeckHost")
                : isDevicePackage && slot.DeviceInstance is not null ? T("Runs inside DeckHost") : null,
            slot.Manifest?.Url ?? slot.StreamDeckManifest?.Url,
            slot.Manifest?.Repository)
        {
            HasStopped = !_disabled.Contains(slot.Id) && ProblemOf(slot) is not null,
            OfferedNode = !_disabled.Contains(slot.Id) ? OfferedNodeOf(slot) : null,
            LacksNode = !_disabled.Contains(slot.Id) && LacksNode(slot),
            IsGettingNode = !_disabled.Contains(slot.Id) && slot.Kind == SlotKind.StreamDeck && _streamDeck?.IsGettingNode(slot.Id) == true,
            Platforms = sd is not null ? sd.Platforms : PluginPlatforms.OfDeckHostPlugin(slot.Manifest?.Platforms),
        };
    }

    /// <summary>Where the version before the last update of a plugin is kept (for a roll back).</summary>
    private string PreviousDirectoryOf(string id, SlotKind kind) => kind == SlotKind.StreamDeck
        ? Path.Combine(_rootDirectory, PreviousDirectoryName, "streamdeck", id + ".sdPlugin")
        : Path.Combine(_rootDirectory, PreviousDirectoryName, "functional", id);

    private string? PreviousVersionOf(Slot slot)
    {
        if (slot.Kind == SlotKind.System)
        {
            return null;
        }

        var previous = PreviousDirectoryOf(slot.Id, slot.Kind);
        try
        {
            return slot.Kind == SlotKind.StreamDeck
                ? Directory.Exists(previous) ? StreamDeckManifest.Load(previous).Version ?? "?" : null
                : File.Exists(Path.Combine(previous, PluginManifest.FileName)) ? PluginManifest.Parse(File.ReadAllText(Path.Combine(previous, PluginManifest.FileName))).Version : null;
        }
        catch (Exception ex) when (ex is PluginException or IOException or InvalidDataException or JsonException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>The plugin's icon file: the Stream Deck manifest's Icon, or plugin.json's icon.</summary>
    private static string? IconPathOf(Slot slot)
    {
        if (slot.StreamDeckManifest is { } sd)
        {
            return sd.ResolveImage(sd.Icon);
        }

        if (slot.Manifest?.Icon is { Length: > 0 } icon && slot.Directory is { } directory)
        {
            var path = Path.GetFullPath(Path.Combine(directory, icon));
            return path.StartsWith(Path.GetFullPath(directory), StringComparison.OrdinalIgnoreCase) && File.Exists(path) ? path : null;
        }

        return null;
    }

    private void LoadState()
    {
        try
        {
            var path = Path.Combine(_rootDirectory, StateFileName);
            if (!File.Exists(path))
            {
                return;
            }

            var state = JsonSerializer.Deserialize<CatalogState>(File.ReadAllText(path));
            _disabled.UnionWith(state?.Disabled ?? []);
            _pendingRemoval.UnionWith(state?.PendingRemoval ?? []);
            _inProcess.UnionWith(state?.InProcess ?? []);
            foreach (var (id, origin) in state?.Origins ?? [])
            {
                _origins[id] = origin;
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            // Unreadable state: start with everything enabled.
        }
    }

    private void SaveState()
    {
        if (!LoadsExtraPlugins)
        {
            return;
        }

        try
        {
            Directory.CreateDirectory(_rootDirectory);
            var state = new CatalogState([.. _disabled.Order()], [.. _pendingRemoval.Order()], new Dictionary<string, string>(_origins), [.. _inProcess.Order()]);
            File.WriteAllText(Path.Combine(_rootDirectory, StateFileName), JsonSerializer.Serialize(state, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static bool TryDeleteDirectory(string directory)
    {
        if (!Directory.Exists(directory))
        {
            return true;
        }

        try
        {
            Directory.Delete(directory, recursive: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private enum SlotKind
    {
        System,
        Package,
        StreamDeck,
    }

    private sealed record CatalogState(string[] Disabled, string[] PendingRemoval, Dictionary<string, string>? Origins = null, string[]? InProcess = null);

    private sealed record Slot(string Id, SlotKind Kind, bool IsRequired, string? Directory)
    {
        public PluginManifest? Manifest { get; set; }

        public StreamDeckManifest? StreamDeckManifest { get; set; }

        public IApplicationPlugin? Instance { get; set; }

        /// <summary>The loaded plugin when the package is a device plugin (<see cref="PluginManifest.IsDevice"/>).</summary>
        public IDevicePlugin? DeviceInstance { get; set; }

        /// <summary>Ships with DeckHost (read-only): can be disabled, not uninstalled.</summary>
        public bool IsBundled { get; init; }

        /// <summary>An install being checked in its staging folder: loaded to prove it works, never announced.</summary>
        public bool IsTrial { get; init; }

        public PluginLoadContext? Context { get; set; }

        /// <summary>The process the plugin runs in, when it runs in its own.</summary>
        public PluginProcessHost? Process { get; set; }

        public string? Error { get; set; }

        public string DisplayName => Instance?.Name ?? DeviceInstance?.Name ?? Manifest?.Name ?? StreamDeckManifest?.Name ?? Id;
    }
}
