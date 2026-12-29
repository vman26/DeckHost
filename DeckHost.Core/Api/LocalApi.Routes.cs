namespace DeckHost.Core.Api;

/// <summary>Every request the local API answers.</summary>
public sealed partial class LocalApi
{
    private const string General = "General";
    private const string DevicesGroup = "Devices and controls";
    private const string Layouts = "Profiles, pages and folders";
    private const string Assignments = "What controls do";
    private const string Workflows = "Workflows";
    internal const string Variables = "Variables";
    internal const string Safety = "Undo and backups";
    internal const string Webhooks = "Webhooks";

    private static readonly ApiParameter[] ScopeParameters =
    [
        new("scope", "Whose variable: global (default), profile or control."),
        new("layout", "For scope profile: the layout's id."),
        new("device", "For scope control: the device's id."),
        new("control", "For scope control: the control's id."),
    ];

    /// <summary>Answered before the others, since its key may be in the address and it may come from the network; here for the description.</summary>
    internal static ApiRoute WebhookRoute { get; } = new("POST", "webhooks/{name}", Webhooks, "Start the workflows that wait for a webhook", ApiEffect.Uses, static _ => throw new ApiException(404, "Call a webhook with the key of an app."))
    {
        Details = "The body is text, at most 64 KB; it goes into the variable that the When node names. GET works too, with ?text=. A program that can't send headers can add ?key= to the address.",
        Query = [new("text", "The text, when there is no body.")],
    };

    internal IReadOnlyList<ApiRoute> Routes => field ??= MakeRoutes();

    private static async Task<object?> Of<T>(Task<T> answer) => await answer.ConfigureAwait(false);

    private static Task<object?> Of(object? answer) => Task.FromResult(answer);

    private IReadOnlyList<ApiRoute> MakeRoutes() =>
    [
        new("GET", "openapi.json", General, "This description, as OpenAPI", ApiEffect.None, _ => Of(ApiDescription.Of([.. Routes, WebhookRoute], version))),

        // ---------------------------------------------------------------- devices and controls
        new("GET", "devices", DevicesGroup, "List devices with their controls", ApiEffect.None, _ => Of(DevicesAsync())) { Result = typeof(IReadOnlyList<ApiDevice>) },
        new("POST", "devices/{device}/show", DevicesGroup, "Show a profile, page or folder", ApiEffect.Uses, call => Of(ShowAsync(call["device"], call.Body<ApiShow>().Layout)))
        {
            Details = "By id, or a profile by name.",
            Body = typeof(ApiShow),
            Example = """{"layout":"Streaming"}""",
        },
        new("POST", "devices/{device}/controls/{control}/input", DevicesGroup, "Press, hold, turn or swipe a control", ApiEffect.Uses, call => Of(Press(call["device"], call["control"], call.Body<ApiInput>())))
        {
            Details = $"Runs what the control does, for real. To see what it would do, use the test request. input is one of: {string.Join(", ", ApiInputs.All)}.",
            Body = typeof(ApiInput),
            Example = """{"input":"press","times":1}""",
        },
        new("GET", "devices/{device}/controls/{control}/picture", DevicesGroup, "See what a control shows now", ApiEffect.None, async call => new ApiResponse(200, "image/png", await PictureAsync(call["device"], call["control"]).ConfigureAwait(false)))
        {
            AnswersPicture = true,
        },
        new("GET", "devices/{device}/controls/{control}/values", DevicesGroup, "Read a control's values", ApiEffect.None, call => Of(ValuesOf(call["device"], call["control"])))
        {
            Details = "What it keeps now, such as a Counter's number, its last error and its workflow's own variables.",
        },

        // ---------------------------------------------------------------- layouts
        new("GET", "layouts", Layouts, "List profiles, pages and folders", ApiEffect.None, call => Of(LayoutsAsync(call.Query("device"))))
        {
            Query = [new("device", "Only this device.")],
            Result = typeof(IReadOnlyList<ApiLayout>),
        },
        new("GET", "layouts/{layout}", Layouts, "See what each control on a layout does", ApiEffect.None, call => Of(editor.GetLayoutAsync(call["layout"]))) { Result = typeof(ApiLayout) },
        new("POST", "layouts", Layouts, "Add a profile", ApiEffect.Changes, call =>
        {
            var profile = call.Body<ApiNewProfile>();
            return Of(editor.CreateProfileAsync(Device(profile.Device).Id, Needed(profile.Name, "name")));
        })
        {
            Body = typeof(ApiNewProfile),
            Example = """{"device":"web.deck","name":"Games"}""",
            Result = typeof(ApiLayout),
        },
        new("POST", "layouts/{layout}/pages", Layouts, "Add a page to a profile", ApiEffect.Changes, call => Of(editor.AddPageAsync(call["layout"], call.Body<ApiNewPage>().Name)))
        {
            Body = typeof(ApiNewPage),
            Example = """{"name":"Lights"}""",
            Result = typeof(ApiLayout),
        },
        new("PATCH", "layouts/{layout}", Layouts, "Rename or reorder a layout", ApiEffect.Changes, call => Of(editor.ChangeLayoutAsync(call["layout"], call.Body<ApiLayoutChange>())))
        {
            Details = "position counts from 1: the place among the device's profiles, or the page number. What you leave out stays.",
            Body = typeof(ApiLayoutChange),
            Example = """{"name":"Games","position":1}""",
            Result = typeof(ApiLayout),
        },
        new("POST", "layouts/{layout}/copy", Layouts, "Copy a profile or a page", ApiEffect.Changes, call => Of(editor.CopyLayoutAsync(call["layout"], call.Body<ApiCopyLayout>().Name)))
        {
            Details = "A profile comes with its pages and folders, a page with its folders.",
            Body = typeof(ApiCopyLayout),
            Example = """{"name":"Games 2"}""",
            Result = typeof(ApiLayout),
        },
        new("DELETE", "layouts/{layout}", Layouts, "Delete a profile, page or folder", ApiEffect.Changes, call => Of(editor.DeleteLayoutAsync(call["layout"])))
        {
            Details = "With everything on it. DeckHost makes a backup first.",
            Result = typeof(ApiLayout),
        },

        // ---------------------------------------------------------------- what controls do
        new("GET", "actions", Assignments, "Find actions with their settings", ApiEffect.None, call => Of(ActionsAsync(call.Query("search"))))
        {
            Query = [new("search", "Words in the action's name, plugin or description.")],
            Result = typeof(IReadOnlyList<ApiAction>),
        },
        new("GET", "icons", Assignments, "Find icons", ApiEffect.None, call =>
            Of((icons ?? throw new ApiException(404, "There are no icons here.")).SearchAsync(Needed(call.Query("search"), "search"))))
        {
            Details = "Installed ones, and those of Iconify (online).",
            Query = [new("search", "English words, such as microphone.", Required: true)],
            Result = typeof(IReadOnlyList<ApiIcon>),
        },
        new("PUT", "layouts/{layout}/controls/{control}", Assignments, "Put an action or a workflow on a control, or change its settings or look", ApiEffect.Changes, async call =>
            await editor.SetControlAsync(call["layout"], call["control"], await WithIconAsync(call.Body<ApiControlChange>()).ConfigureAwait(false)).ConfigureAwait(false))
        {
            Details = "What you leave out stays as it is while the action stays the same. Going over a different action needs replace.",
            Body = typeof(ApiControlChange),
            Example = """{"action":"deckhost.plugin.builtin:builtin.counter","settings":{"step":5},"text":"Score","look":{"textSize":18}}""",
            Result = typeof(ApiChangeResult),
        },
        new("DELETE", "layouts/{layout}/controls/{control}", Assignments, "Clear a control", ApiEffect.Changes, call => Of(editor.ClearControlAsync(call["layout"], call["control"]))) { Result = typeof(ApiChangeResult) },
        new("POST", "layouts/{layout}/controls/{control}/move", Assignments, "Move, copy or swap a control", ApiEffect.Changes, call => Of(editor.MoveControlAsync(call["layout"], call["control"], call.Body<ApiMove>())))
        {
            Details = "Two controls that both do something swap places. layout is for another layout, copy keeps the original, and replace lets a copy go over what is there.",
            Body = typeof(ApiMove),
            Example = """{"control":"key.1"}""",
            Result = typeof(ApiMoveResult),
        },
        new("POST", "layouts/{layout}/controls/{control}/test", Assignments, "Test a control without running it", ApiEffect.None, call => Of(TestAsync(call["layout"], call["control"], call.Body<ApiTest>().Input)))
        {
            Details = $"The actions that would run, the steps of a workflow and the variables it would change. Nothing happens for real. input is one of: {string.Join(", ", ApiInputs.All)}.",
            Body = typeof(ApiTest),
            Example = """{"input":"press"}""",
            Result = typeof(ApiTestResult),
        },

        // ---------------------------------------------------------------- workflows
        new("GET", "workflow-nodes", Workflows, "Learn the kinds of nodes and how to write expressions", ApiEffect.None, static _ => Of(WorkflowNodes())),
        new("PATCH", "layouts/{layout}/controls/{control}/workflow", Workflows, "Change part of a workflow", ApiEffect.Changes, call => Of(editor.EditWorkflowAsync(call["layout"], call["control"], call.Body<ApiWorkflowEdit>())))
        {
            Details = "Everything you don't name stays. A node with an id the workflow has is changed, only in what you give; a new id adds a node.",
            Body = typeof(ApiWorkflowEdit),
            Example = """{"nodes":[{"id":"reset","kind":"set-variable","settings":{"name":"taps","op":"set","value":"0"}}],"links":[{"from":"count","to":"reset"}]}""",
            Result = typeof(ApiChangeResult),
        },
        new("GET", "workflow-runs", Workflows, "Read what workflows did", ApiEffect.None, call => Of(Runs(call.Request)))
        {
            Details = "The last steps, oldest first, with the reason when something failed.",
            Query = [new("device", "Only this device."), new("control", "Only this control."), new("limit", "How many of the last steps; 100 when left out, 1000 are kept.")],
            Result = typeof(IReadOnlyList<ApiRunStep>),
        },
        new("GET", "shared-workflows", Workflows, "List workflows that others call", ApiEffect.None, _ => Of(editor.GetSharedWorkflowsAsync())) { Result = typeof(IReadOnlyList<ApiSharedWorkflow>) },

        // ---------------------------------------------------------------- variables
        new("GET", "variables", Variables, "List variables with their values", ApiEffect.None, _ => Of(host.Variables().Select(ApiVariables.Describe).ToList())) { Result = typeof(IReadOnlyList<ApiVariable>) },
        new("GET", "variables/{name}/uses", Variables, "Find what reads or sets a variable", ApiEffect.None, call => Of(UsesOfAsync(VariableKey(call["name"], call.Request))))
        {
            Query = ScopeParameters,
            Result = typeof(IReadOnlyList<ApiVariableUse>),
        },
        new("PUT", "variables/{name}", Variables, "Set a variable", ApiEffect.Uses, async call =>
        {
            var key = VariableKey(call["name"], call.Request);
            host.SetVariable(key, call.Body<ApiVariableValue>().Value ?? string.Empty);
            await host.WhenIdleAsync().ConfigureAwait(false);
            return host.Variables().Where(info => info.Key == key).Select(ApiVariables.Describe).FirstOrDefault();
        })
        {
            Details = "Workflows that wait for it start.",
            Query = ScopeParameters,
            Body = typeof(ApiVariableValue),
            Example = """{"value":"Passed"}""",
            Result = typeof(ApiVariable),
        },
        new("DELETE", "variables/{name}", Variables, "Remove a variable", ApiEffect.Uses, call =>
            Of(RemoveVariableAsync(call["name"], VariableKey(call["name"], call.Request), force: call.Query("force") == "true")))
        {
            Details = "Refused while something uses it, unless force is true.",
            Query = [.. ScopeParameters, new("force", "true removes it although it is used.")],
        },

        // ---------------------------------------------------------------- undo and backups
        new("POST", "undo", Safety, "Undo or redo a change to a control", ApiEffect.Changes, call => Of(editor.UndoAsync(call.Body<ApiUndo>().Redo)))
        {
            Details = "The last change on the device open in DeckHost's editor; it can be one made by hand.",
            Body = typeof(ApiUndo),
            Example = """{"redo":false}""",
            Result = typeof(ApiUndoResult),
        },
        new("GET", "backups", Safety, "List backups of all profiles", ApiEffect.None, _ => Of(editor.GetBackupsAsync())) { Result = typeof(IReadOnlyList<ApiBackup>) },
        new("POST", "backups", Safety, "Back up all profiles", ApiEffect.Changes, _ => Of(editor.BackUpAsync())) { Result = typeof(ApiBackup) },
        new("POST", "backups/{name}/restore", Safety, "Restore a backup", ApiEffect.Changes, call => Of(editor.RestoreBackupAsync(call["name"])))
        {
            Details = "Replaces all profiles of every device. What is there now is backed up first.",
            Result = typeof(ApiBackup),
        },
    ];
}
