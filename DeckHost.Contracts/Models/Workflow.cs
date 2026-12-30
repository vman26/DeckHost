using System.Text.Json.Serialization;

namespace DeckHost.Contracts.Models;

/// <summary>
/// A visual workflow on a control (<see cref="ProfileActionKind.Workflow"/>): nodes connected by
/// links. A run starts at a trigger node whose input happened and follows the links from each
/// node's output ports; several links from one port run side by side.
/// </summary>
public sealed record Workflow
{
    /// <summary>A name the user gave the workflow (shown in the editor; also the file name when it's shared).</summary>
    [JsonPropertyName("name")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Name { get; init; }

    /// <summary>For a shared workflow (one that Call nodes run): the id they refer to. Null for a control's own workflow.</summary>
    [JsonPropertyName("id")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Id { get; init; }

    [JsonPropertyName("nodes")]
    public IReadOnlyList<WorkflowNode> Nodes { get; init; } = [];

    [JsonPropertyName("links")]
    public IReadOnlyList<WorkflowLink> Links { get; init; } = [];

    /// <summary>What a trigger does while its previous run is still going (<see cref="WorkflowConcurrency"/>).</summary>
    [JsonPropertyName("whileRunning")]
    public string WhileRunning { get; init; } = WorkflowConcurrency.Parallel;

    /// <summary>
    /// Made by the list in Setup (press, press twice, hold, take turns), which shows it as that list
    /// again. A workflow with more in it than the list knows is shown as a workflow whatever this says.
    /// </summary>
    [JsonPropertyName("keyList")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool IsKeyList { get; init; }

    /// <summary>Turned off on the Automations page: nothing starts it, and it keeps its nodes. (A shared workflow has no switch: what calls it has one.)</summary>
    [JsonPropertyName("off")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool IsOff { get; init; }

    public WorkflowNode? Find(string nodeId) => Nodes.FirstOrDefault(node => node.Id == nodeId);

    /// <summary>The links leaving a node's output port, in the order they were made.</summary>
    public IEnumerable<WorkflowLink> LinksFrom(string nodeId, string port) =>
        Links.Where(link => link.From == nodeId && link.Port == port);

    /// <summary>Whether a link from <paramref name="from"/> to <paramref name="to"/> would close a loop.</summary>
    public bool WouldCycle(string from, string to)
    {
        if (from == to)
        {
            return true;
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var queue = new Queue<string>([to]);
        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            if (current == from)
            {
                return true;
            }

            if (!seen.Add(current))
            {
                continue;
            }

            foreach (var link in Links.Where(link => link.From == current))
            {
                queue.Enqueue(link.To);
            }
        }

        return false;
    }

    // Records compare lists by reference; compare their contents, so an unchanged workflow is equal.
    public bool Equals(Workflow? other) =>
        other is not null &&
        WhileRunning == other.WhileRunning &&
        IsKeyList == other.IsKeyList &&
        IsOff == other.IsOff &&
        Name == other.Name &&
        Nodes.SequenceEqual(other.Nodes) &&
        Links.SequenceEqual(other.Links);

    public override int GetHashCode() => HashCode.Combine(WhileRunning, Nodes.Count, Links.Count);
}

/// <summary>
/// One node of a <see cref="Workflow"/>. <paramref name="Kind"/> is one of <see cref="WorkflowNodeKinds"/>;
/// <paramref name="X"/>/<paramref name="Y"/> place it on the editor's canvas.
/// </summary>
public sealed record WorkflowNode(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("kind")] string Kind,
    [property: JsonPropertyName("x")] double X = 0,
    [property: JsonPropertyName("y")] double Y = 0)
{
    /// <summary>For an <see cref="WorkflowNodeKinds.Action"/> node: the action it runs, with its settings.</summary>
    [JsonPropertyName("action")]
    public ActionReference? Action { get; init; }

    /// <summary>The node's own parameters (a wait's length, a condition), by <see cref="WorkflowKeys"/>.</summary>
    [JsonPropertyName("settings")]
    public ActionSettings? Settings { get; init; }

    /// <summary>A name the user gave the node (shown instead of the generated one).</summary>
    [JsonPropertyName("title")]
    public string? Title { get; init; }

    [JsonIgnore]
    public ActionSettings EffectiveSettings => Settings ?? ActionSettings.Empty;
}

/// <summary>A connection from output <paramref name="Port"/> of node <paramref name="From"/> to node <paramref name="To"/>.</summary>
public sealed record WorkflowLink(
    [property: JsonPropertyName("from")] string From,
    [property: JsonPropertyName("port")] string Port,
    [property: JsonPropertyName("to")] string To);

/// <summary>The kinds of workflow nodes.</summary>
public static class WorkflowNodeKinds
{
    /// <summary>Where a run starts: an input of the control (<see cref="WorkflowKeys.On"/>, <see cref="WorkflowTriggers"/>).</summary>
    public const string Trigger = "trigger";

    /// <summary>Runs an action (<see cref="WorkflowNode.Action"/>).</summary>
    public const string Action = "action";

    /// <summary>Waits (<see cref="WorkflowKeys.Milliseconds"/>), then continues.</summary>
    public const string Wait = "wait";

    /// <summary>Continues at Yes or No depending on a condition.</summary>
    public const string If = "if";

    /// <summary>Continues at First and Second in turn: the first run First, the next Second, and so on.</summary>
    public const string Toggle = "toggle";

    /// <summary>Runs its Each output a number of times, one after the other, then continues at Done.</summary>
    public const string Repeat = "repeat";

    /// <summary>Runs a shared workflow (<see cref="WorkflowKeys.Workflow"/>), then goes on.</summary>
    public const string Call = "call";

    /// <summary>Goes on at the output of the first case that equals an expression's value, else at Else (<see cref="WorkflowCases"/>).</summary>
    public const string Switch = "switch";

    /// <summary>Sets, adds to or flips a workflow variable.</summary>
    public const string SetVariable = "set-variable";

    /// <summary>Ends the run (waits still to come don't continue).</summary>
    public const string Stop = "stop";

    public static IReadOnlyList<string> All { get; } = [Trigger, Action, Wait, If, Toggle, Repeat, SetVariable, Call, Switch, Stop];

    /// <summary>The output ports of a kind, in the order the editor shows them.</summary>
    public static IReadOnlyList<string> OutputsOf(string kind) => kind switch
    {
        If => [WorkflowPorts.Yes, WorkflowPorts.No],
        Toggle => [WorkflowPorts.First, WorkflowPorts.Second],
        Repeat => [WorkflowPorts.Each, WorkflowPorts.Done],
        Stop => [],
        Action or Call => [WorkflowPorts.Next, WorkflowPorts.Error],
        Switch => [WorkflowPorts.Default],
        _ => [WorkflowPorts.Next],
    };

    /// <summary>The output ports of a node: like <see cref="OutputsOf(string)"/>, but a Switch has one per case, then Else.</summary>
    public static IReadOnlyList<string> OutputsOf(WorkflowNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        return node.Kind == Switch
            ? [.. WorkflowCases.Parse(node.EffectiveSettings.Get(WorkflowKeys.Cases)).Select(static one => WorkflowCases.PortOf(one.Id)), WorkflowPorts.Default]
            : OutputsOf(node.Kind);
    }

    /// <summary>Whether links can lead into the kind (a trigger only starts runs).</summary>
    public static bool HasInput(string kind) => kind != Trigger;
}

public static class WorkflowPorts
{
    public const string Next = "next";
    public const string Yes = "yes";
    public const string No = "no";
    public const string First = "first";
    public const string Second = "second";
    public const string Each = "each";
    public const string Done = "done";

    /// <summary>An action node's output for when the action did not run (the plugin isn't loaded, or it failed).</summary>
    public const string Error = "error";

    /// <summary>A Switch node's output for when no case matches.</summary>
    public const string Default = "default";

    public static string Describe(string port) => port switch
    {
        Next => "Then",
        Yes => "Yes",
        No => "No",
        First => "1st",
        Second => "2nd",
        Each => "Each time",
        Done => "Done",
        Error => "On error",
        Default => "Else",
        _ => port,
    };

    /// <summary>The label of a port on a node: a Switch case shows its text.</summary>
    public static string Describe(string port, WorkflowNode? node)
    {
        if (node is not null && WorkflowCases.CaseIdOf(port) is { } id &&
            WorkflowCases.Parse(node.EffectiveSettings.Get(WorkflowKeys.Cases)).FirstOrDefault(one => one.Id == id) is { } found)
        {
            return found.Text.Length == 0 ? "= (empty)" : "= " + found.Text;
        }

        return Describe(port);
    }
}

/// <summary>The inputs a trigger node can start on.</summary>
public static class WorkflowTriggers
{
    /// <summary>The key goes down (right away).</summary>
    public const string Down = "down";

    /// <summary>The key comes up.</summary>
    public const string Up = "up";

    /// <summary>A short press: on release, not after a hold, and not when a second press follows (with a Double trigger).</summary>
    public const string Tap = "tap";

    public const string DoublePress = "double";

    /// <summary>Held down (the device's long press).</summary>
    public const string Hold = "hold";

    public const string RotateLeft = ControlInputs.RotateLeft;
    public const string RotateRight = ControlInputs.RotateRight;
    public const string SwipeLeft = ControlInputs.SwipeLeft;
    public const string SwipeRight = ControlInputs.SwipeRight;

    /// <summary>Event: the workflow's profile (page or folder) comes onto the device.</summary>
    public const string ProfileShown = "profile";

    /// <summary>Event: a variable changes (<see cref="WorkflowKeys.Name"/>, optionally to <see cref="WorkflowKeys.Value"/>).</summary>
    public const string VariableChanged = "variable-changed";

    /// <summary>Event: an app comes to the front (<see cref="WorkflowKeys.App"/>: part of its name).</summary>
    public const string AppInFront = "app-in-front";

    /// <summary>Event: every so many seconds (<see cref="WorkflowKeys.Every"/>) while the profile is shown.</summary>
    public const string Timer = "timer";

    /// <summary>Event: a key combination is pressed on the keyboard, whichever app is in front (<see cref="WorkflowKeys.Hotkey"/>).</summary>
    public const string Hotkey = "hotkey";

    /// <summary>Event: another program calls the webhook with this name (<see cref="WorkflowKeys.Hook"/>) on DeckHost's local API.</summary>
    public const string Webhook = "webhook";

    /// <summary>Event: a device is connected (<see cref="WorkflowKeys.Device"/>: part of its name, empty for any).</summary>
    public const string DeviceConnected = "device-connected";

    /// <summary>Event: a device is disconnected (<see cref="WorkflowKeys.Device"/>).</summary>
    public const string DeviceDisconnected = "device-disconnected";

    /// <summary>Whether a trigger starts without the control being used: something happens instead (a timer, a variable, an app, the profile).</summary>
    public static bool IsEvent(string trigger) =>
        trigger is ProfileShown or VariableChanged or AppInFront or Timer or DeviceConnected or DeviceDisconnected || IsRequest(trigger);

    /// <summary>
    /// Whether an event is someone asking for the workflow (a hotkey, a webhook). Like a press, asking again while
    /// it runs does what the workflow says (<see cref="Models.Workflow.WhileRunning"/>); other events wait for the run to end.
    /// </summary>
    public static bool IsRequest(string trigger) => trigger is Hotkey or Webhook;

    /// <summary>Whether a trigger can also start a workflow whose profile isn't shown (<see cref="WorkflowKeys.Active"/>).</summary>
    public static bool HasActiveSetting(string trigger) => IsRequest(trigger) || trigger is DeviceConnected or DeviceDisconnected;

    /// <summary>The triggers a raw input fires at once (tap, double press and hold need timing: the host decides those).</summary>
    public static string? Immediate(Enums.InputCapabilities eventType, int value) => eventType switch
    {
        Enums.InputCapabilities.Press => Down,
        Enums.InputCapabilities.Release => Up,
        Enums.InputCapabilities.Rotate or Enums.InputCapabilities.Swipe => ControlInputs.FromEvent(eventType, value),
        _ => null,
    };

    public static string Describe(string trigger) => trigger switch
    {
        Down => "Pressed",
        Up => "Released",
        Tap => "Tapped",
        DoublePress => "Double pressed",
        Hold => "Held down",
        RotateLeft => "Turned left",
        RotateRight => "Turned right",
        SwipeLeft => "Swiped left",
        SwipeRight => "Swiped right",
        ProfileShown => "The profile is shown",
        VariableChanged => "A variable changes",
        AppInFront => "An app comes to the front",
        Timer => "A timer is due",
        Hotkey => "A hotkey is pressed",
        Webhook => "A webhook is called",
        DeviceConnected => "A device connects",
        DeviceDisconnected => "A device disconnects",
        _ => trigger,
    };
}

/// <summary>What a trigger does while its previous run is still going (waits).</summary>
public static class WorkflowConcurrency
{
    /// <summary>Start another run next to it.</summary>
    public const string Parallel = "parallel";

    /// <summary>Ignore the input until the run is finished.</summary>
    public const string Ignore = "ignore";

    /// <summary>Stop the run and start again.</summary>
    public const string Restart = "restart";

    /// <summary>Stop the run (the input works as a stop button).</summary>
    public const string Stop = "stop";

    public static IReadOnlyList<string> All { get; } = [Parallel, Ignore, Restart, Stop];
}

/// <summary>Setting keys of workflow nodes (<see cref="WorkflowNode.Settings"/>) and their values.</summary>
public static class WorkflowKeys
{
    /// <summary>Trigger: which input (<see cref="WorkflowTriggers"/>).</summary>
    public const string On = "on";

    /// <summary>Wait: how long, in milliseconds.</summary>
    public const string Milliseconds = "ms";

    /// <summary>Switch: the cases, one per line as <c>id=text</c> (the id keeps a case's links when its text or place changes).</summary>
    public const string Cases = "cases";

    /// <summary>Call: the id of the shared workflow to run.</summary>
    public const string Workflow = "workflow";

    /// <summary>The deepest a shared workflow may call another one.</summary>
    public const int MaxCallDepth = 8;

    /// <summary>Action: how many more times to try when it did not run (0 to <see cref="MaxRetries"/>).</summary>
    public const string Retries = "retries";

    /// <summary>Action: the wait between tries, in milliseconds.</summary>
    public const string RetryDelay = "retry-delay";

    /// <summary>The most times an action node is tried again.</summary>
    public const int MaxRetries = 5;

    /// <summary>Action: how the action is run, <see cref="RunAsPress"/> (the default) or <see cref="RunAsLongPress"/>.</summary>
    public const string RunAs = "run-as";

    /// <summary>The action gets a press and a release (turns and swipes pass as they happened).</summary>
    public const string RunAsPress = "press";

    /// <summary>The action gets a long press and a release, as when the key is held (a Counter or Timer resets).</summary>
    public const string RunAsLongPress = "longpress";

    /// <summary>
    /// Action: "true" when the control shows this action (its readout, its picture) instead of the
    /// workflow's own tile. The first such node counts.
    /// </summary>
    public const string ShowOnControl = "show";

    /// <summary>Set variable, If, Repeat and the "variable changes" trigger: whose variable it is (<see cref="ScopeGlobal"/>, <see cref="ScopeProfile"/> or <see cref="ScopeControl"/>).</summary>
    public const string Scope = "scope";

    /// <summary>Shared by every workflow (the default).</summary>
    public const string ScopeGlobal = "global";

    /// <summary>Shared by the workflows of the same profile only.</summary>
    public const string ScopeProfile = "profile";

    /// <summary>Only this control's workflow.</summary>
    public const string ScopeControl = "control";

    /// <summary>Trigger (timer): the seconds between runs.</summary>
    public const string Every = "every";

    /// <summary>Trigger (hotkey): the key combination, e.g. <c>Ctrl+Alt+M</c>.</summary>
    public const string Hotkey = "hotkey";

    /// <summary>Trigger (webhook): the name in the webhook's address.</summary>
    public const string Hook = "hook";

    /// <summary>Trigger (webhook): the variable that gets what was sent along; empty for none.</summary>
    public const string StoreIn = "store";

    /// <summary>Trigger (device connects or disconnects): part of the device's name; empty for any device.</summary>
    public const string Device = "device";

    /// <summary>Trigger (hotkey, webhook, device): when it works, <see cref="ActiveAlways"/> (the default) or <see cref="ActiveShown"/>.</summary>
    public const string Active = "active";

    /// <summary>The trigger works whichever profile, page or folder is shown.</summary>
    public const string ActiveAlways = "always";

    /// <summary>The trigger works only while the workflow's own profile, page or folder is shown.</summary>
    public const string ActiveShown = "shown";

    /// <summary>The shortest time between a timer trigger's runs, in seconds.</summary>
    public const int MinEverySeconds = 1;

    /// <summary>The longest, in seconds (a day).</summary>
    public const int MaxEverySeconds = 86_400;

    /// <summary>Repeat: how many times (<see cref="ModeCount"/>).</summary>
    public const string Count = "count";

    /// <summary>Repeat: how the rounds are decided (<see cref="ModeCount"/>, <see cref="ModeVariable"/>, <see cref="ModeWhile"/>, <see cref="ModeUntil"/>).</summary>
    public const string Mode = "mode";

    /// <summary>A fixed number of rounds (<see cref="Count"/>); also what a Repeat node without a mode does.</summary>
    public const string ModeCount = "count";

    /// <summary>As many rounds as a variable's value (<see cref="Times"/>).</summary>
    public const string ModeVariable = "variable";

    /// <summary>Rounds as long as a variable condition holds (<see cref="Name"/>, <see cref="Operation"/>, <see cref="Value"/>), checked before each round.</summary>
    public const string ModeWhile = "while";

    /// <summary>Rounds until a variable condition holds, checked before each round.</summary>
    public const string ModeUntil = "until";

    /// <summary>Repeat (<see cref="ModeVariable"/>): the variable that holds the number of rounds.</summary>
    public const string Times = "times";

    /// <summary>Repeat: how long to wait between rounds, in milliseconds (0: none).</summary>
    public const string Interval = "interval";

    /// <summary>The most rounds a while / until Repeat runs (a condition that never changes can't run forever).</summary>
    public const int MaxConditionRounds = 10_000;

    /// <summary>If: what to check (<see cref="CheckVariable"/>, <see cref="CheckApp"/>, <see cref="CheckTime"/>).</summary>
    public const string Check = "check";

    /// <summary>If / Set variable: the variable's name.</summary>
    public const string Name = "name";

    /// <summary>If: the comparison; Set variable: the operation.</summary>
    public const string Operation = "op";

    public const string Value = "value";

    /// <summary>If (app): part of the focused app's name.</summary>
    public const string App = "app";

    /// <summary>If (time): from and to, "HH:mm" (may wrap past midnight).</summary>
    public const string From = "from";
    public const string To = "to";

    /// <summary>If (expression) and Set variable (Calculate): the expression, e.g. <c>[count] &gt; 3 &amp;&amp; hour() &lt; 18</c>.</summary>
    public const string Expression = "expression";

    /// <summary>Set variable: what type the result is stored as (<see cref="AsAuto"/>, <see cref="AsText"/>, <see cref="AsNumber"/> or <see cref="AsBool"/>).</summary>
    public const string As = "as";

    public const string AsAuto = "auto";
    public const string AsText = "text";
    public const string AsNumber = "number";
    public const string AsBool = "bool";

    public const string CheckVariable = "variable";
    public const string CheckApp = "app";
    public const string CheckTime = "time";
    public const string CheckExpression = "expression";

    public const string IsEqual = "equals";
    public const string IsNotEqual = "not-equals";
    public const string IsGreater = "greater";
    public const string IsLess = "less";
    public const string Contains = "contains";
    public const string IsSet = "set";
    public const string IsEmpty = "empty";

    public const string Set = "set";
    public const string Add = "add";
    public const string Subtract = "subtract";
    public const string Flip = "flip";
    public const string Clear = "clear";
    public const string Calculate = "calculate";

    /// <summary>The longest wait a node can have (ten minutes).</summary>
    public const int MaxWaitMs = 600_000;

    /// <summary>The most times a Repeat node runs.</summary>
    public const int MaxRepeat = 1000;
}
