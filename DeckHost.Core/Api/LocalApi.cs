using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
using DeckHost.Contracts;
using DeckHost.Contracts.Enums;
using DeckHost.Contracts.Models;
using DeckHost.Core.Interfaces;
using DeckHost.Core.Models;
using DeckHost.Core.State;
using DeckHost.Core.Workflows;
using SkiaSharp;

namespace DeckHost.Core.Api;

/// <summary>
/// The local API (<c>/api/v1/…</c>, JSON) for scripts, other apps and AI assistants: look at devices, layouts and
/// actions, press controls, switch profiles, set variables, call webhooks and, when the user allows it, change what
/// controls do. Every request needs the key of an app in <see cref="LocalApiSettings.Apps"/>. Documented in docs/api.md.
/// </summary>
public sealed class LocalApi(IDeviceHostService host, IDeckEditor editor, Func<LocalApiSettings> settings, string version)
{
    /// <summary>The most text a webhook stores.</summary>
    public const int MaxWebhookText = 64 * 1024;

    /// <summary>The most turns or presses one request makes.</summary>
    public const int MaxTimes = 50;

    /// <summary>An app (its id) made a request with a key that is good.</summary>
    public event Action<string>? Used;

    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public Task<ApiResponse> HandleAsync(ApiRequest request) => AnswerAsync(request, RouteAsync);

    /// <summary>
    /// A request from DeckHost itself (the assistant in its window): it needs no key, the switch in the settings
    /// doesn't count for it, and <paramref name="from"/> says what it may do.
    /// </summary>
    public Task<ApiResponse> HandleAsync(ApiRequest request, ApiApp from)
    {
        ArgumentNullException.ThrowIfNull(from);
        return AnswerAsync(request, trusted =>
        {
            MustAllowUse(from);
            return AnswerAppAsync(trusted, from, PathOf(trusted));
        });
    }

    private async Task<ApiResponse> AnswerAsync(ApiRequest request, Func<ApiRequest, Task<ApiResponse>> route)
    {
        ArgumentNullException.ThrowIfNull(request);
        try
        {
            return await route(request).ConfigureAwait(false);
        }
        catch (ApiException ex)
        {
            return Error(ex.Status, ex.Message);
        }
        catch (JsonException ex)
        {
            return Error(400, $"The body isn't the JSON this needs: {ex.Message}");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            host.AppendLog("Error", $"Local API: {request.Method} /{string.Join('/', request.Path)} failed: {ex}");
            return Error(500, "DeckHost couldn't do that; its log says why.");
        }
    }

    private async Task<ApiResponse> RouteAsync(ApiRequest request)
    {
        var now = settings();
        var path = PathOf(request);
        if (path is ["webhooks", var hook])
        {
            return await WebhookAsync(request, now, hook).ConfigureAwait(false);
        }

        // Only this computer, and only by its own name: a web page can't reach it through a name it made point here.
        if (!request.FromThisComputer || !IsLocalName(request.Headers.GetValueOrDefault("Host")))
        {
            throw new ApiException(403, "The local API only answers this computer (127.0.0.1 or localhost).");
        }

        if (now.FindByKey(GivenKey(request)) is not { } app)
        {
            throw new ApiException(401, "Add this app in DeckHost settings → Local API and AI, and send its key as 'Authorization: Bearer <key>'.");
        }

        MustAllowUse(app);

        Used?.Invoke(app.Id);
        return await AnswerAppAsync(request, app, path).ConfigureAwait(false);
    }

    private static string[] PathOf(ApiRequest request) =>
        request.Path is ["api", "v1", .. var path] ? path : throw new ApiException(404, "DeckHost's local API is at /api/v1.");

    private async Task<ApiResponse> AnswerAppAsync(ApiRequest request, ApiApp app, string[] path)
    {
        if (request.Method != "GET")
        {
            host.AppendLog("Information", $"Local API: {app.Name}: {request.Method} /{string.Join('/', path)}");
        }

        switch (request.Method, path)
        {
            case ("GET", []):
                return Ok(new { name = "DeckHost", version, app = app.Name, changesAllowed = app.Access == ApiAccess.Change });
            case ("GET", ["devices"]):
                return Ok(await DevicesAsync().ConfigureAwait(false));
            case ("POST", ["devices", var device, "show"]):
                return Ok(await ShowAsync(device, Body<ApiShow>(request).Layout).ConfigureAwait(false));
            case ("POST", ["devices", var device, "controls", var control, "input"]):
                return Ok(Press(device, control, request.Body.Length == 0 ? new ApiInput(null, null) : Body<ApiInput>(request)));
            case ("GET", ["devices", var device, "controls", var control, "picture"]):
                return new ApiResponse(200, "image/png", await PictureAsync(device, control).ConfigureAwait(false));
            case ("GET", ["layouts"]):
                return Ok(await LayoutsAsync(request.Query.GetValueOrDefault("device")).ConfigureAwait(false));
            case ("GET", ["layouts", var layout]):
                return Ok(await editor.GetLayoutAsync(layout).ConfigureAwait(false));
            case ("PUT", ["layouts", var layout, "controls", var control]):
                MustAllowChanges(app);
                return Ok(await editor.SetControlAsync(layout, control, Body<ApiControlChange>(request)).ConfigureAwait(false));
            case ("DELETE", ["layouts", var layout, "controls", var control]):
                MustAllowChanges(app);
                return Ok(await editor.ClearControlAsync(layout, control).ConfigureAwait(false));
            case ("POST", ["layouts"]):
                MustAllowChanges(app);
                var profile = Body<ApiNewProfile>(request);
                return Ok(await editor.CreateProfileAsync(Device(profile.Device).Id, Needed(profile.Name, "name")).ConfigureAwait(false));
            case ("POST", ["layouts", var layout, "pages"]):
                MustAllowChanges(app);
                return Ok(await editor.AddPageAsync(layout, request.Body.Length == 0 ? null : Body<ApiNewPage>(request).Name).ConfigureAwait(false));
            case ("GET", ["actions"]):
                return Ok(await ActionsAsync(request.Query.GetValueOrDefault("search")).ConfigureAwait(false));
            case ("GET", ["workflow-nodes"]):
                return Ok(WorkflowNodes());
            case ("GET", ["variables"]):
                return Ok(host.Variables().Select(Describe).ToList());
            case ("PUT", ["variables", var name]):
                CheckVariableName(name);
                host.SetVariable(VariableKeys.UserVariable(name), Body<ApiVariableValue>(request).Value ?? string.Empty);
                await host.WhenIdleAsync().ConfigureAwait(false);
                return Ok(host.Variables().Where(info => info.Key == VariableKeys.UserVariable(name)).Select(Describe).FirstOrDefault());
            case ("DELETE", ["variables", var name]):
                CheckVariableName(name);
                host.RemoveVariable(VariableKeys.UserVariable(name));
                return Ok(new { removed = name });
            default:
                throw new ApiException(404, $"The local API has no {request.Method} /{string.Join('/', request.Path)}.");
        }
    }

    // ---------------------------------------------------------------- keys

    /// <summary>The key in the Authorization header, X-DeckHost-Key or, for webhooks, the address.</summary>
    private static string GivenKey(ApiRequest request, bool inAddress = false)
    {
        if (request.Headers.GetValueOrDefault("Authorization") is { } authorization && authorization.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            return authorization["Bearer ".Length..].Trim();
        }

        return request.Headers.GetValueOrDefault("X-DeckHost-Key") ?? (inAddress ? request.Query.GetValueOrDefault("key") : null) ?? string.Empty;
    }

    internal static bool IsLocalName(string? hostHeader)
    {
        if (string.IsNullOrEmpty(hostHeader) || !Uri.TryCreate("http://" + hostHeader, UriKind.Absolute, out var uri))
        {
            return false;
        }

        return uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase) || (IPAddress.TryParse(uri.Host.Trim('[', ']'), out var address) && IPAddress.IsLoopback(address));
    }

    private static void MustAllowUse(ApiApp app)
    {
        if (app.Access == ApiAccess.Webhooks)
        {
            throw new ApiException(403, $"'{app.Name}' may only call webhooks. The user can change that in DeckHost settings → Local API and AI.");
        }
    }

    private static void MustAllowChanges(ApiApp app)
    {
        if (app.Access != ApiAccess.Change)
        {
            throw new ApiException(403, $"'{app.Name}' may not change keys. The user can allow it in DeckHost settings → Local API and AI, in the list of apps.");
        }
    }

    // ---------------------------------------------------------------- webhooks

    private async Task<ApiResponse> WebhookAsync(ApiRequest request, LocalApiSettings now, string name)
    {
        if (!request.FromThisComputer && !now.WebhooksOnNetwork)
        {
            throw new ApiException(403, "DeckHost takes webhooks from this computer only.");
        }

        var key = GivenKey(request, inAddress: true);
        if (now.FindByKey(key) is not { } app)
        {
            throw new ApiException(401, "Add ?key= with the key of an app in DeckHost settings → Local API and AI.");
        }

        // A key that opens more must not travel over the network.
        if (!request.FromThisComputer && app.Access != ApiAccess.Webhooks)
        {
            throw new ApiException(403, $"From another device, use the key of an app that may only call webhooks; '{app.Name}' may do more.");
        }

        Used?.Invoke(app.Id);

        if (request.Method is not ("POST" or "GET"))
        {
            throw new ApiException(405, "Call a webhook with POST or GET.");
        }

        var text = request.Body.Length > 0 ? request.Body : request.Query.GetValueOrDefault("text") ?? string.Empty;
        if (text.Length > MaxWebhookText)
        {
            throw new ApiException(413, "That is too much text for a webhook (64 KB at most).");
        }

        var (listening, started) = await host.FireWebhookAsync(name, text).ConfigureAwait(false);
        if (listening == 0)
        {
            throw new ApiException(404, $"No workflow has a When node for a webhook called '{name}'.");
        }

        return Ok(new
        {
            webhook = name,
            started,
            note = started > 0 ? null : "Its workflow didn't start: it only works while its profile is shown, it is still running, or it was called too often.",
        });
    }

    // ---------------------------------------------------------------- devices

    private DeviceDefinition Device(string? id) =>
        host.Devices.FirstOrDefault(device => string.Equals(device.Id, id, StringComparison.OrdinalIgnoreCase))
        ?? throw new ApiException(404, $"There is no device '{id}'. Devices: {string.Join(", ", host.Devices.Select(static device => device.Id))}.");

    private static PhysicalControl Control(DeviceDefinition device, string id) =>
        device.Controls.FirstOrDefault(control => string.Equals(control.Id, id, StringComparison.OrdinalIgnoreCase))
        ?? throw new ApiException(404, $"{device.Name} has no control '{id}'. Controls: {string.Join(", ", device.Controls.Select(static control => control.Id))}.");

    private async Task<IReadOnlyList<ApiDevice>> DevicesAsync()
    {
        var shown = await host.GetShownLayoutsAsync().ConfigureAwait(false);
        return [.. host.Devices.Select(device => new ApiDevice(
            device.Id,
            device.Name,
            device.IsConnected,
            shown.GetValueOrDefault(device.Id),
            [.. device.Controls.Select(static control => new ApiControl(
                control.Id,
                control.DisplayName,
                control.Type.ToString().ToLowerInvariant(),
                InputsOf(control),
                control.HasImageOutput,
                control.Bounds.X,
                control.Bounds.Y,
                control.Bounds.Width,
                control.Bounds.Height))]))];
    }

    private static IReadOnlyList<string> InputsOf(PhysicalControl control)
    {
        var inputs = new List<string>();
        if (control.Inputs.HasFlag(InputCapabilities.Press))
        {
            inputs.Add(ApiInputs.Press);
        }

        if (control.Inputs.HasFlag(InputCapabilities.LongPress))
        {
            inputs.Add(ApiInputs.Hold);
        }

        if (control.Inputs.HasFlag(InputCapabilities.Rotate))
        {
            inputs.AddRange([ApiInputs.TurnLeft, ApiInputs.TurnRight]);
        }

        if (control.Inputs.HasFlag(InputCapabilities.Swipe))
        {
            inputs.AddRange([ApiInputs.SwipeLeft, ApiInputs.SwipeRight]);
        }

        return inputs;
    }

    private object Press(string deviceId, string controlId, ApiInput given)
    {
        var device = Device(deviceId);
        var control = Control(device, controlId);
        var input = string.IsNullOrWhiteSpace(given.Input) ? ApiInputs.Press : given.Input.Trim().ToLowerInvariant();
        if (InputsOf(control) is var inputs && !inputs.Contains(input))
        {
            throw new ApiException(400, inputs.Count == 0 ? $"'{control.Id}' takes no input." : $"'{control.Id}' can't do '{input}'. It can: {string.Join(", ", inputs)}.");
        }

        var times = given.Times ?? 1;
        if (times is < 1 or > MaxTimes)
        {
            throw new ApiException(400, $"'times' goes from 1 to {MaxTimes}.");
        }

        for (var round = 0; round < times; round++)
        {
            foreach (var (type, value) in EventsOf(input))
            {
                host.SimulateInput(new DeviceInputEvent(device.Id, control.Id, type, value));
            }
        }

        return new { device = device.Id, control = control.Id, input, times };
    }

    private static IReadOnlyList<(InputCapabilities Type, int Value)> EventsOf(string input) => input switch
    {
        ApiInputs.Hold => [(InputCapabilities.Press, 1), (InputCapabilities.LongPress, 1), (InputCapabilities.Release, 0)],
        ApiInputs.TurnLeft => [(InputCapabilities.Rotate, -1)],
        ApiInputs.TurnRight => [(InputCapabilities.Rotate, 1)],
        ApiInputs.SwipeLeft => [(InputCapabilities.Swipe, -1)],
        ApiInputs.SwipeRight => [(InputCapabilities.Swipe, 1)],
        _ => [(InputCapabilities.Press, 1), (InputCapabilities.Release, 0)],
    };

    private async Task<byte[]> PictureAsync(string deviceId, string controlId)
    {
        var device = Device(deviceId);
        var control = Control(device, controlId);
        if (await host.GetFrameAsync(device.Id, control.Id).ConfigureAwait(false) is not { } frame)
        {
            throw new ApiException(404, control.HasImageOutput ? $"'{control.Id}' hasn't been drawn yet." : $"'{control.Id}' has no display of its own.");
        }

        using var bitmap = new SKBitmap(new SKImageInfo(frame.Width, frame.Height, SKColorType.Rgba8888, SKAlphaType.Premul));
        frame.Rgba.CopyTo(bitmap.GetPixelSpan());
        using var image = SKImage.FromBitmap(bitmap);
        using var png = image.Encode(SKEncodedImageFormat.Png, 100);
        return png.ToArray();
    }

    // ---------------------------------------------------------------- layouts

    private async Task<IReadOnlyList<ApiLayout>> LayoutsAsync(string? deviceId)
    {
        var device = string.IsNullOrWhiteSpace(deviceId) ? null : Device(deviceId);
        var shown = await host.GetShownLayoutsAsync().ConfigureAwait(false);
        return [.. host.Profiles
            .Where(profile => device is null || string.Equals(profile.DeviceId, device.Id, StringComparison.OrdinalIgnoreCase))
            .Select(profile => new ApiLayout(profile.Id, profile.Name, profile.DeviceId, profile.Kind ?? "profile", profile.ParentId, shown.GetValueOrDefault(profile.DeviceId) == profile.Id))];
    }

    private async Task<object> ShowAsync(string deviceId, string? idOrName)
    {
        var device = Device(deviceId);
        var wanted = Needed(idOrName, "layout");
        var mine = host.Profiles.Where(profile => string.Equals(profile.DeviceId, device.Id, StringComparison.OrdinalIgnoreCase)).ToList();
        var layout = mine.FirstOrDefault(profile => string.Equals(profile.Id, wanted, StringComparison.OrdinalIgnoreCase))
            ?? mine.FirstOrDefault(profile => profile.IsRoot && string.Equals(profile.Name, wanted, StringComparison.OrdinalIgnoreCase))
            ?? throw new ApiException(404, $"{device.Name} has no layout '{wanted}'.");
        host.SetActiveProfile(layout.Id);
        await host.WhenIdleAsync().ConfigureAwait(false);
        return new { device = device.Id, shown = layout.Id, name = layout.Name };
    }

    // ---------------------------------------------------------------- actions

    private async Task<IReadOnlyList<ApiAction>> ActionsAsync(string? search)
    {
        var actions = await editor.GetActionsAsync().ConfigureAwait(false);
        var words = (search ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return [.. actions.Where(action => words.All(word =>
            action.Name.Contains(word, StringComparison.OrdinalIgnoreCase) ||
            action.Plugin.Contains(word, StringComparison.OrdinalIgnoreCase) ||
            action.Id.Contains(word, StringComparison.OrdinalIgnoreCase) ||
            action.Description?.Contains(word, StringComparison.OrdinalIgnoreCase) == true))];
    }

    private static object WorkflowNodes() => new
    {
        kinds = WorkflowNodeTypes.All.Select(static type => new
        {
            kind = type.Kind,
            name = type.Name,
            description = type.Description,
            outputs = WorkflowNodeKinds.OutputsOf(type.Kind),
            settings = (type.Kind == WorkflowNodeKinds.Action ? WorkflowNodeTypes.ActionFailureSettings : type.Settings).Select(Describe).ToList(),
        }).ToList(),
        whileRunning = WorkflowConcurrency.All,
        notes = "Links go from a node's output port to another node; 'next' is the usual port. Every flow starts at a trigger node, nothing links into a trigger, and links can't form a loop. " +
                "An action node has the action's id in 'action' and its settings in 'actionSettings'. A switch node's cases are lines 'id=text' in its 'cases' setting, and its ports are 'case:id' and 'default'.",
    };

    /// <summary>A setting as the API describes it.</summary>
    public static ApiSetting Describe(ActionSettingDefinition setting)
    {
        ArgumentNullException.ThrowIfNull(setting);
        return new ApiSetting(
            setting.Key,
            setting.Label,
            setting.Kind.ToString().ToLowerInvariant(),
            setting.Kind == ActionSettingKind.Secret || setting.DefaultValue.Length == 0 ? null : setting.DefaultValue,
            setting.Description ?? setting.Placeholder,
            setting.Options is { Count: > 0 } options ? [.. options.Select(static option => new ApiOption(option.Value, option.Label))] : null,
            setting.Range?.Minimum,
            setting.Range?.Maximum,
            setting.ShowWhen is { } condition ? new ApiCondition(condition.Key, condition.Values) : null,
            setting.PerInput ? true : null);
    }

    // ---------------------------------------------------------------- variables

    private static ApiVariable Describe(VariableInfo info) => new(info.Name, info.Value, info.Type.ToLowerInvariant(), info.Scope == VariableScope.Global);

    private static void CheckVariableName(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Contains('|') || name.Length > 100)
        {
            throw new ApiException(400, "A variable's name is 1 to 100 characters, without '|'.");
        }
    }

    // ---------------------------------------------------------------- requests and answers

    private static string Needed(string? value, string name) =>
        string.IsNullOrWhiteSpace(value) ? throw new ApiException(400, $"'{name}' is missing.") : value.Trim();

    private static T Body<T>(ApiRequest request) =>
        JsonSerializer.Deserialize<T>(request.Body.Length == 0 ? "{}" : request.Body, Json) ?? throw new ApiException(400, "The body is empty.");

    private static ApiResponse Ok(object? value) => new(200, "application/json; charset=utf-8", JsonSerializer.SerializeToUtf8Bytes(value, Json));

    internal static ApiResponse Error(int status, string message) =>
        new(status, "application/json; charset=utf-8", JsonSerializer.SerializeToUtf8Bytes(new { error = message }, Json));
}
