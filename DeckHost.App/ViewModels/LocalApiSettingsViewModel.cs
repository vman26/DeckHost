using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.Json;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DeckHost.App.Platform;
using DeckHost.Core.Api;

namespace DeckHost.App.ViewModels;

/// <summary>DeckHost settings → Local API and AI: on or off, and the apps with access. Changes apply right away.</summary>
public sealed partial class LocalApiSettingsViewModel : ViewModelBase
{
    internal static readonly string[] AccessTexts = ["Only call webhooks", "Use the deck", "Use it and change keys"];

    private readonly LocalApiService _service;
    private string? _notice;

    [ObservableProperty]
    private string _newName = string.Empty;

    [ObservableProperty]
    private string _newAccess = AccessTexts[1];

    public LocalApiSettingsViewModel(LocalApiService service)
    {
        ArgumentNullException.ThrowIfNull(service);
        _service = service;
        _service.Used += OnUsed;
        ShowApps();
    }

    /// <summary>The view puts this on the clipboard.</summary>
    public event Action<string>? CopyRequested;

    private LocalApiSettings Settings => _service.Settings;

    /// <summary>The apps with access, in the order they were added.</summary>
    public ObservableCollection<ApiAppViewModel> Apps { get; } = [];

    public bool HasApps => Apps.Count > 0;

    public IReadOnlyList<string> AccessOptions => AccessTexts;

    public bool Enabled
    {
        get => Settings.Enabled;
        set => Change(Settings with { Enabled = value });
    }

    public bool WebhooksOnNetwork
    {
        get => Settings.WebhooksOnNetwork;
        set => Change(Settings with { WebhooksOnNetwork = value });
    }

    public string Port
    {
        get => Settings.Port.ToString(CultureInfo.InvariantCulture);
        set
        {
            if (int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var port) && port is >= 1024 and <= 65535)
            {
                Change(Settings with { Port = port });
            }
            else
            {
                Say("A port is a number from 1024 to 65535.");
                OnPropertyChanged();
            }
        }
    }

    public string Address => $"http://127.0.0.1:{Settings.Port}/api/v1";

    public string Status => _notice ?? _service.Problem ?? (_service.IsRunning ? $"On, at {Address}" : "Off. Turn it on to add apps and get their keys.");

    [RelayCommand]
    private void CopyAddress() => Copy(Address, "Copied the address.");

    /// <summary>Gives a new app access; its key is shown at once.</summary>
    [RelayCommand]
    private async Task AddAsync()
    {
        var name = NewName.Trim();
        if (name.Length == 0)
        {
            Say("Type a name first, so you know later which app has this key.");
            return;
        }

        if (Settings.Apps.Any(existing => string.Equals(existing.Name, name, StringComparison.OrdinalIgnoreCase)))
        {
            Say($"{name} is already in the list.");
            return;
        }

        var app = ApiApp.Create(name, AccessOf(NewAccess));
        NewName = string.Empty;
        await ApplyAsync(Settings with { Apps = [.. Settings.Apps, app] }, $"{name} has access. Copy its key, or click Connect for an AI app or a webhook.");
        if (Apps.FirstOrDefault(row => row.Id == app.Id) is { } added)
        {
            added.IsKeyShown = true;
        }
    }

    internal static string AccessOf(string text) => ApiAccess.All[Math.Max(0, Array.IndexOf(AccessTexts, text))];

    internal static string TextOf(string access) => AccessTexts[Math.Max(0, ApiAccess.All.ToList().IndexOf(access))];

    internal DateTimeOffset? LastUsed(string appId) => _service.LastUsed(appId);

    /// <summary>Changes one app; null removes it.</summary>
    internal Task ChangeAppAsync(string appId, Func<ApiApp, ApiApp?> change, string notice) =>
        ApplyAsync(Settings with { Apps = [.. Settings.Apps.Select(app => app.Id == appId ? change(app) : app).OfType<ApiApp>()] }, notice);

    /// <summary>A webhook's address with an app's key, for a workflow whose When node listens for <c>my-hook</c>.</summary>
    internal string WebhookAddress(ApiApp app)
    {
        var network = Settings.WebhooksOnNetwork && app.Access == ApiAccess.Webhooks ? NetworkAddress() : null;
        return $"http://{network ?? "127.0.0.1"}:{Settings.Port}/api/v1/webhooks/my-hook?key={app.Key}";
    }

    /// <summary>What an AI app starts: the AppImage when DeckHost runs from one, since its unpacked files are gone after it closes.</summary>
    internal static string ProgramPath => AppImage.Path ?? Environment.ProcessPath ?? "DeckHost";

    /// <summary>The command that adds DeckHost to Claude Code.</summary>
    internal static string ClaudeCodeCommand(string program, string appId) => $"claude mcp add --scope user deckhost -- \"{program}\" {Mcp.McpHost.Argument} {appId}";

    /// <summary>The entry most AI apps take (Claude Desktop, Cursor, …).</summary>
    internal static string McpConfig(string program, string appId) => JsonSerializer.Serialize(
        new { mcpServers = new { deckhost = new { command = program, args = new[] { Mcp.McpHost.Argument, appId } } } },
        new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });

    internal void Copy(string text, string notice)
    {
        CopyRequested?.Invoke(text);
        Say(notice);
    }

    private void Say(string notice)
    {
        _notice = notice;
        OnPropertyChanged(nameof(Status));
    }

    private void Change(LocalApiSettings settings)
    {
        if (settings != Settings)
        {
            _ = ApplyAsync(settings, null);
        }
    }

    internal async Task ApplyAsync(LocalApiSettings settings, string? notice)
    {
        await _service.UpdateAsync(settings);
        _notice = _service.Problem is null ? notice : null;
        ShowApps();
        OnPropertyChanged(string.Empty);
    }

    /// <summary>Brings the rows in line with the settings, keeping the ones that stay.</summary>
    private void ShowApps()
    {
        var apps = Settings.Apps;
        foreach (var gone in Apps.Where(row => apps.All(app => app.Id != row.Id)).ToList())
        {
            Apps.Remove(gone);
        }

        for (var index = 0; index < apps.Count; index++)
        {
            if (index < Apps.Count)
            {
                Apps[index].Update(apps[index]);
            }
            else
            {
                Apps.Add(new ApiAppViewModel(this, apps[index]));
            }
        }

        OnPropertyChanged(nameof(HasApps));
    }

    private void OnUsed() => Dispatcher.UIThread.Post(() =>
    {
        foreach (var row in Apps)
        {
            row.RefreshActivity();
        }
    });

    /// <summary>The page closed.</summary>
    public void Detach() => _service.Used -= OnUsed;

    /// <summary>This computer's address on the network, for a webhook called from another device.</summary>
    private static string? NetworkAddress()
    {
        try
        {
            return NetworkInterface.GetAllNetworkInterfaces()
                .Where(static network => network.OperationalStatus == OperationalStatus.Up && network.NetworkInterfaceType != NetworkInterfaceType.Loopback)
                .Select(static network => network.GetIPProperties())
                .OrderByDescending(static properties => properties.GatewayAddresses.Count > 0)
                .SelectMany(static properties => properties.UnicastAddresses)
                .FirstOrDefault(static address => address.Address.AddressFamily == AddressFamily.InterNetwork)?.Address.ToString();
        }
        catch (Exception ex) when (ex is NetworkInformationException or PlatformNotSupportedException)
        {
            return null;
        }
    }
}

/// <summary>An app with access, as a row of the list.</summary>
public sealed partial class ApiAppViewModel(LocalApiSettingsViewModel owner, ApiApp app) : ViewModelBase
{
    private const int HiddenKeyEnd = 4;

    private ApiApp _app = app;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShownKey))]
    [NotifyPropertyChangedFor(nameof(ShowKeyText))]
    private bool _isKeyShown;

    [ObservableProperty]
    private bool _isConfirmingRemove;

    public string Id => _app.Id;

    public string Name => _app.Name;

    public string AccessName => $"What {_app.Name} may do";

    public IReadOnlyList<string> AccessOptions => LocalApiSettingsViewModel.AccessTexts;

    public string Access
    {
        get => LocalApiSettingsViewModel.TextOf(_app.Access);
        set
        {
            // Null: the list is being rebuilt.
            if (value is not null && value != Access)
            {
                var access = LocalApiSettingsViewModel.AccessOf(value);
                _ = owner.ChangeAppAsync(Id, app => app with { Access = access }, $"Changed what {Name} may do.");
            }
        }
    }

    /// <summary>An MCP server that may only call webhooks has nothing to offer.</summary>
    public bool CanUseMcp => _app.Access != ApiAccess.Webhooks;

    public string ShownKey => IsKeyShown ? _app.Key : $"Key ••••••••{_app.Key[^HiddenKeyEnd..]}";

    public string ShowKeyText => IsKeyShown ? "Hide key" : "Show key";

    public string Activity => $"Added {_app.Added.ToLocalTime().ToString("d", CultureInfo.CurrentCulture)}, {LastUsedText(owner.LastUsed(Id), DateTimeOffset.UtcNow)}";

    internal static string LastUsedText(DateTimeOffset? used, DateTimeOffset now) => used is not { } at ? "never used"
        : now - at < TimeSpan.FromMinutes(1) ? "used just now"
        : now - at < TimeSpan.FromHours(1) ? $"used {(int)(now - at).TotalMinutes} min ago"
        : $"last used {at.ToLocalTime().ToString("g", CultureInfo.CurrentCulture)}";

    internal void RefreshActivity() => OnPropertyChanged(nameof(Activity));

    internal void Update(ApiApp app)
    {
        _app = app;
        OnPropertyChanged(string.Empty);
    }

    [RelayCommand]
    private void ToggleKey() => IsKeyShown = !IsKeyShown;

    [RelayCommand]
    private void CopyKey() => owner.Copy(_app.Key, $"Copied the key of {Name}. Treat it like a password.");

    [RelayCommand]
    private void CopyWebhook() => owner.Copy(owner.WebhookAddress(_app), "Copied. Change my-hook to the name in your workflow.");

    [RelayCommand]
    private void CopyClaudeCode() => owner.Copy(LocalApiSettingsViewModel.ClaudeCodeCommand(LocalApiSettingsViewModel.ProgramPath, Id), "Copied. Run it in a terminal.");

    [RelayCommand]
    private void CopyConfig() => owner.Copy(LocalApiSettingsViewModel.McpConfig(LocalApiSettingsViewModel.ProgramPath, Id), "Copied. Paste it into the AI app's MCP configuration, then restart that app.");

    [RelayCommand]
    private Task NewKeyAsync() => owner.ChangeAppAsync(Id, static app => app with { Key = ApiApp.NewKey() }, $"{Name} has a new key; the old one no longer works.");

    [RelayCommand]
    private void AskRemove() => IsConfirmingRemove = true;

    [RelayCommand]
    private void Keep() => IsConfirmingRemove = false;

    [RelayCommand]
    private Task RemoveAsync() => owner.ChangeAppAsync(Id, static _ => null, $"{Name} no longer has access.");
}
