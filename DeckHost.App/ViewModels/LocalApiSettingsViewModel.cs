using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DeckHost.App.Assistant;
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
        AppSetup = new AiAppSetupViewModel(new AiAppConnection(service, new AiApps()));
        _service.Used += OnUsed;
        _service.Changed += OnChanged;
        ShowApps();
    }

    /// <summary>The view puts this on the clipboard.</summary>
    public event Action<string>? CopyRequested;

    /// <summary>Connecting an AI app, which also turns the API on.</summary>
    public AiAppSetupViewModel AppSetup { get; }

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
                Say(T("A port is a number from 1024 to 65535."));
                OnPropertyChanged();
            }
        }
    }

    public string Address => $"http://127.0.0.1:{Settings.Port}/api/v1";

    /// <summary>Whether it runs, at the top of the card.</summary>
    public string Status => _service.Problem ?? (_service.IsRunning ? T("On. DeckHost has to be open for the apps to reach it.") : T("Off. Connecting an AI app below turns it on; for a script or a webhook, turn it on yourself."));

    /// <summary>What the last click did, next to where it was.</summary>
    public string? Notice => _notice;

    public bool HasNotice => _notice is not null;

    [RelayCommand]
    private void CopyAddress() => Copy(Address, T("Copied the address."));

    /// <summary>The page with every request (Swagger UI). It asks for a key, so none goes into the browser's history.</summary>
    internal string PageAddress => $"http://127.0.0.1:{Settings.Port}/docs";

    /// <summary>Opens an address in the user's browser; false when that failed. Tests put their own here.</summary>
    internal Func<string, bool> OpenInBrowser { get; init; } = static address =>
    {
        try
        {
            Process.Start(new ProcessStartInfo(address) { UseShellExecute = true })?.Dispose();
            return true;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or System.IO.IOException)
        {
            return false;
        }
    };

    /// <summary>Says what happened in every case, with the address: a browser can also fail to show it without telling.</summary>
    [RelayCommand]
    private void OpenPage()
    {
        if (!_service.IsRunning)
        {
            Say(T($"The page can't open while the local API isn't running. Turn it on above, then try again. Its address is {PageAddress}"));
        }
        else if (OpenInBrowser(PageAddress))
        {
            Say(T($"The page opens in your browser and asks for a key: click Copy key at a script in the list. If you don't see the page, open {PageAddress} yourself."));
        }
        else
        {
            Copy(PageAddress, T($"DeckHost couldn't start your browser. The page's address is copied, so you can paste it there: {PageAddress}"));
        }
    }

    /// <summary>Gives a new app access; its key is shown at once.</summary>
    [RelayCommand]
    private async Task AddAsync()
    {
        var name = NewName.Trim();
        if (name.Length == 0)
        {
            Say(T("Type a name first, so you know later which app has this key."));
            return;
        }

        if (Settings.Apps.Any(existing => string.Equals(existing.Name, name, StringComparison.OrdinalIgnoreCase)))
        {
            Say(T($"{name} is already in the list."));
            return;
        }

        var app = ApiApp.Create(name, AccessOf(NewAccess));
        NewName = string.Empty;
        await ApplyAsync(Settings with { Apps = [.. Settings.Apps, app] }, T($"{name} has access. Above you see its key and an example to try."));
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

    /// <summary>A first command for a script: it answers with the devices. In PowerShell plain <c>curl</c> can be another program.</summary>
    internal string TryCommand(ApiApp app) => $"{(OperatingSystem.IsWindows() ? "curl.exe" : "curl")} -H \"Authorization: Bearer {app.Key}\" {Address}/devices";

    /// <summary>A webhook's address with an app's key, for a workflow whose When node listens for <c>my-hook</c>.</summary>
    internal string WebhookAddress(ApiApp app)
    {
        var network = Settings.WebhooksOnNetwork && app.Access == ApiAccess.Webhooks ? NetworkAddress() : null;
        return $"http://{network ?? "127.0.0.1"}:{Settings.Port}/api/v1/webhooks/my-hook?key={app.Key}";
    }

    /// <summary>What an AI app starts: the AppImage when DeckHost runs from one, since its unpacked files are gone after it closes.</summary>
    internal static string ProgramPath => AppImage.Path ?? Environment.ProcessPath ?? "DeckHost";

    /// <summary>What an AI app starts.</summary>
    internal static string ProgramForAiApps(LocalApiService api) => Mcp.McpBridge.ProgramFor(api.Folder, ProgramPath);

    internal void Copy(string text, string notice)
    {
        CopyRequested?.Invoke(text);
        Say(notice);
    }

    private void Say(string notice)
    {
        _notice = notice;
        OnPropertyChanged(nameof(Notice));
        OnPropertyChanged(nameof(HasNotice));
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

    /// <summary>Also when the Ask DeckHost panel or the setup above added an app.</summary>
    private void OnChanged() => Dispatcher.UIThread.Post(() =>
    {
        ShowApps();
        OnPropertyChanged(string.Empty);
    });

    /// <summary>The page closed.</summary>
    public void Detach()
    {
        _service.Used -= OnUsed;
        _service.Changed -= OnChanged;
        AppSetup.Detach();
    }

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

    /// <summary>An AI app connected with <see cref="AiAppSetupViewModel"/> is known by its id, so its key only confuses.</summary>
    public bool TakesKey => AiApp.All.All(app => !string.Equals(app.Name, Name, StringComparison.OrdinalIgnoreCase));

    private bool IsWebhook => _app.Access == ApiAccess.Webhooks;

    public string ExampleHint => IsWebhook
        ? T("To try it: put the Workflow action on a key, click Open workflow editor, and set the When node to “A webhook is called” with the name my-hook. Then open this address in a browser: the workflow starts.")
        : T("To try it: paste this in a terminal. It answers with your devices and their keys.");

    /// <summary>What to do with the key, ready to use.</summary>
    public string Example => IsWebhook ? owner.WebhookAddress(_app) : owner.TryCommand(_app);

    public string ShownKey => IsKeyShown ? _app.Key : $"Key ••••••••{_app.Key[^HiddenKeyEnd..]}";

    public string ShowKeyText => IsKeyShown ? T("Hide key") : T("Show key and example");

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
    private void CopyKey() => owner.Copy(_app.Key, T($"Copied the key of {Name}. Treat it like a password."));

    [RelayCommand]
    private void CopyExample() => owner.Copy(Example, IsWebhook ? T("Copied the address.") : T("Copied the command."));

    [RelayCommand]
    private Task NewKeyAsync() => owner.ChangeAppAsync(Id, static app => app with { Key = ApiApp.NewKey() }, $"{Name} has a new key; the old one no longer works.");

    [RelayCommand]
    private void AskRemove() => IsConfirmingRemove = true;

    [RelayCommand]
    private void Keep() => IsConfirmingRemove = false;

    [RelayCommand]
    private Task RemoveAsync() => owner.ChangeAppAsync(Id, static _ => null, $"{Name} no longer has access.");
}
