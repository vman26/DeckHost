using System;
using System.Globalization;
using System.Linq;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.Json;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Input;
using DeckHost.App.Platform;
using DeckHost.Core.Api;

namespace DeckHost.App.ViewModels;

/// <summary>DeckHost settings → Local API and AI. Changes apply right away.</summary>
public sealed partial class LocalApiSettingsViewModel(LocalApiService service) : ViewModelBase
{
    private string? _notice;

    /// <summary>The view puts this on the clipboard.</summary>
    public event Action<string>? CopyRequested;

    private LocalApiSettings Settings => service.Settings;

    public bool Enabled
    {
        get => Settings.Enabled;
        set => Change(Settings with { Enabled = value });
    }

    public bool AllowChanges
    {
        get => Settings.AllowChanges;
        set => Change(Settings with { AllowChanges = value });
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
                _notice = "A port is a number from 1024 to 65535.";
                OnPropertyChanged(nameof(Status));
                OnPropertyChanged();
            }
        }
    }

    public string Address => $"http://127.0.0.1:{Settings.Port}/api/v1";

    /// <summary>A webhook's address with its key, for a workflow whose When node listens for <c>my-hook</c>.</summary>
    public string WebhookAddress => WebhookFor(Settings.WebhookKey);

    /// <summary>The same with the key left out, as the card shows it.</summary>
    public string WebhookShown => WebhookFor("…");

    private string WebhookFor(string key) => $"http://{(Settings.WebhooksOnNetwork ? NetworkAddress() ?? "127.0.0.1" : "127.0.0.1")}:{Settings.Port}/api/v1/webhooks/my-hook?key={key}";

    public string Status => _notice ?? service.Problem ?? (service.IsRunning ? $"On, at {Address}" : "Off");

    [RelayCommand]
    private void CopyAddress() => Copy(Address, "Copied the address.");

    [RelayCommand]
    private void CopyKey() => Copy(Settings.Key, "Copied the key. Anyone with it can use your keys, so treat it like a password.");

    [RelayCommand]
    private void CopyWebhook() => Copy(WebhookAddress, "Copied. Change my-hook to the name in your workflow.");

    [RelayCommand]
    private void CopyClaudeCode() => Copy(ClaudeCodeCommand(ProgramPath), "Copied. Run it in a terminal.");

    [RelayCommand]
    private void CopyConfig() => Copy(McpConfig(ProgramPath), "Copied. Paste it into the AI app's MCP configuration, then restart that app.");

    [RelayCommand]
    private Task NewKeysAsync() => ApplyAsync(Settings with { Key = LocalApiSettings.NewKey(), WebhookKey = LocalApiSettings.NewKey() }, "New keys made. The old ones, and webhook addresses that have them, no longer work.");

    /// <summary>What an AI app starts: the AppImage when DeckHost runs from one, since its unpacked files are gone after it closes.</summary>
    private static string ProgramPath => AppImage.Path ?? Environment.ProcessPath ?? "DeckHost";

    /// <summary>The command that adds DeckHost to Claude Code.</summary>
    internal static string ClaudeCodeCommand(string program) => $"claude mcp add --scope user deckhost -- \"{program}\" {Mcp.McpHost.Argument}";

    /// <summary>The entry most AI apps take (Claude Desktop, Cursor, …).</summary>
    internal static string McpConfig(string program) => JsonSerializer.Serialize(
        new { mcpServers = new { deckhost = new { command = program, args = new[] { Mcp.McpHost.Argument } } } },
        new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });

    private void Copy(string text, string notice)
    {
        CopyRequested?.Invoke(text);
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
        await service.UpdateAsync(settings);
        _notice = service.Problem is null ? notice : null;
        OnPropertyChanged(string.Empty);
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
