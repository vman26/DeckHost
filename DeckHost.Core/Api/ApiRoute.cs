namespace DeckHost.Core.Api;

/// <summary>A request with the values its address has for the route's placeholders.</summary>
internal sealed record ApiCall(ApiRequest Request, IReadOnlyDictionary<string, string> Values)
{
    public string this[string placeholder] => Values[placeholder];

    public string? Query(string name) => Request.Query.GetValueOrDefault(name);

    public T Body<T>() => LocalApi.Body<T>(Request);
}

/// <summary>What a request really does, for the description.</summary>
internal enum ApiEffect
{
    /// <summary>It only looks.</summary>
    None,

    /// <summary>It shows, presses or sets something.</summary>
    Uses,

    /// <summary>It changes what controls do, so it needs a key that may.</summary>
    Changes,
}

internal sealed record ApiParameter(string Name, string Description, bool Required = false);

/// <summary>
/// One request of the local API: how it is answered and how it is described. Both come from here, so the description
/// (<see cref="ApiDescription"/>) can't fall behind.
/// </summary>
/// <param name="Path">Below <c>/api/v1</c>, with placeholders: <c>layouts/{layout}/copy</c>.</param>
/// <param name="Answer">Gives the answer's body, or a whole <see cref="ApiResponse"/>.</param>
internal sealed record ApiRoute(string Method, string Path, string Group, string Summary, ApiEffect Effect, Func<ApiCall, Task<object?>> Answer)
{
    private readonly string[] _parts = Path.Split('/', StringSplitOptions.RemoveEmptyEntries);

    public bool ChangesControls => Effect == ApiEffect.Changes;

    /// <summary>More than the summary says.</summary>
    public string? Details { get; init; }

    public Type? Body { get; init; }

    /// <summary>A body to start from, as JSON.</summary>
    public string? Example { get; init; }

    public IReadOnlyList<ApiParameter> Query { get; init; } = [];

    /// <summary>The answer's type; null when it has no type of its own.</summary>
    public Type? Result { get; init; }

    public bool AnswersPicture { get; init; }

    public IEnumerable<string> Placeholders => _parts.Where(IsPlaceholder).Select(static part => part[1..^1]);

    /// <summary>The placeholders' values when the path is this route's, else null.</summary>
    public IReadOnlyDictionary<string, string>? Match(string[] path)
    {
        if (path.Length != _parts.Length)
        {
            return null;
        }

        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var index = 0; index < path.Length; index++)
        {
            if (IsPlaceholder(_parts[index]))
            {
                values[_parts[index][1..^1]] = path[index];
            }
            else if (_parts[index] != path[index])
            {
                return null;
            }
        }

        return values;
    }

    private static bool IsPlaceholder(string part) => part[0] == '{';
}
