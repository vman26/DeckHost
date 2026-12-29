using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace DeckHost.Core.Api;

/// <summary>The local API's routes and types as an OpenAPI 3.0 document, for the page at <c>/docs</c> and for tools that make a client.</summary>
internal static class ApiDescription
{
    private const string Json = "application/json";

    public static JsonObject Of(IReadOnlyList<ApiRoute> routes, string version)
    {
        var schemas = new JsonObject();
        var paths = new JsonObject();
        foreach (var route in routes)
        {
            var path = "/" + route.Path;
            if (paths[path] is not JsonObject methods)
            {
                paths[path] = methods = [];
            }

            methods[route.Method.ToLowerInvariant()] = Operation(route, schemas);
        }

        return new JsonObject
        {
            ["openapi"] = "3.0.3",
            ["info"] = new JsonObject
            {
                ["title"] = "DeckHost local API",
                ["version"] = version,
                ["description"] = "What other apps on this computer can ask DeckHost. Answers are JSON; a refused request answers {\"error\": \"…\"} with what is wrong.",
            },
            ["servers"] = new JsonArray(new JsonObject { ["url"] = "/api/v1" }),
            ["tags"] = new JsonArray([.. routes.Select(static route => route.Group).Distinct().Select(static group => new JsonObject { ["name"] = group })]),
            ["paths"] = paths,
            ["security"] = new JsonArray(new JsonObject { ["key"] = new JsonArray() }),
            ["components"] = new JsonObject
            {
                ["securitySchemes"] = new JsonObject
                {
                    ["key"] = new JsonObject { ["type"] = "http", ["scheme"] = "bearer", ["description"] = "The key of an app in DeckHost settings → Local API and AI." },
                },
                ["schemas"] = schemas,
            },
        };
    }

    private static JsonObject Operation(ApiRoute route, JsonObject schemas)
    {
        var effect = route.Effect switch
        {
            ApiEffect.Uses => "**Trying this really does it on your deck.**",
            ApiEffect.Changes => "**Trying this really changes your deck.** Needs a key that may change keys.",
            _ => null,
        };
        var operation = new JsonObject
        {
            ["tags"] = new JsonArray(route.Group),
            ["summary"] = route.Summary,
            ["operationId"] = $"{route.Method.ToLowerInvariant()}-{route.Path.Replace("{", string.Empty, StringComparison.Ordinal).Replace("}", string.Empty, StringComparison.Ordinal).Replace('/', '-')}",
            ["description"] = string.Join("\n\n", new[] { effect, route.Details }.Where(static text => text is not null)),
        };

        var parameters = route.Placeholders.Select(name => Parameter(new ApiParameter(name, MeaningOf(name, route), Required: true), "path"))
            .Concat(route.Query.Select(static parameter => Parameter(parameter, "query"))).ToArray();
        if (parameters.Length > 0)
        {
            operation["parameters"] = new JsonArray(parameters);
        }

        if (route.Body is { } body)
        {
            var content = new JsonObject { ["schema"] = SchemaOf(body, schemas) };
            if (route.Example is { } example)
            {
                content["example"] = JsonNode.Parse(example);
            }

            operation["requestBody"] = new JsonObject { ["content"] = new JsonObject { [Json] = content } };
        }

        var answer = route.AnswersPicture
            ? new JsonObject { ["image/png"] = new JsonObject { ["schema"] = new JsonObject { ["type"] = "string", ["format"] = "binary" } } }
            : new JsonObject { [Json] = new JsonObject { ["schema"] = route.Result is { } result ? SchemaOf(result, schemas) : new JsonObject { ["type"] = "object" } } };
        operation["responses"] = new JsonObject
        {
            ["200"] = new JsonObject { ["description"] = "Done", ["content"] = answer },
            ["default"] = new JsonObject
            {
                ["description"] = "Refused, with what is wrong",
                ["content"] = new JsonObject
                {
                    [Json] = new JsonObject
                    {
                        ["schema"] = new JsonObject { ["type"] = "object", ["properties"] = new JsonObject { ["error"] = new JsonObject { ["type"] = "string" } } },
                    },
                },
            },
        };
        return operation;
    }

    /// <summary>What to fill in at a placeholder of the address, and which request gives it.</summary>
    private static string MeaningOf(string placeholder, ApiRoute route) => placeholder switch
    {
        "device" => "The device's id, from GET /devices.",
        "layout" => "The id of a profile, page or folder, from GET /layouts.",
        "control" => "The control's id, from GET /devices, such as key.0 or encoder.1.",
        "name" when route.Group == LocalApi.Variables => "The variable's name, from GET /variables.",
        "name" when route.Group == LocalApi.Webhooks => "The webhook's name, as in the workflow's When node.",
        "name" when route.Group == LocalApi.Safety => "The backup's name, from GET /backups.",
        _ => throw new NotSupportedException($"The API's description doesn't know {{{placeholder}}}."),
    };

    private static JsonNode Parameter(ApiParameter parameter, string place)
    {
        return new JsonObject
        {
            ["name"] = parameter.Name,
            ["in"] = place,
            ["description"] = parameter.Description,
            ["required"] = parameter.Required,
            ["schema"] = new JsonObject { ["type"] = "string" },
        };
    }

    /// <summary>A type as the API writes and reads it. Records go into <paramref name="schemas"/>, each once.</summary>
    private static JsonObject SchemaOf(Type type, JsonObject schemas)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        if (type == typeof(string))
        {
            return new JsonObject { ["type"] = "string" };
        }

        if (type == typeof(bool))
        {
            return new JsonObject { ["type"] = "boolean" };
        }

        if (type == typeof(int))
        {
            return new JsonObject { ["type"] = "integer" };
        }

        if (type == typeof(double))
        {
            return new JsonObject { ["type"] = "number" };
        }

        if (type == typeof(DateTimeOffset))
        {
            return new JsonObject { ["type"] = "string", ["format"] = "date-time" };
        }

        if (type == typeof(JsonObject))
        {
            return new JsonObject { ["type"] = "object" };
        }

        if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IReadOnlyDictionary<,>))
        {
            return new JsonObject { ["type"] = "object", ["additionalProperties"] = SchemaOf(type.GetGenericArguments()[1], schemas) };
        }

        if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IReadOnlyList<>))
        {
            return new JsonObject { ["type"] = "array", ["items"] = SchemaOf(type.GetGenericArguments()[0], schemas) };
        }

        if (type.Namespace != typeof(ApiDescription).Namespace)
        {
            throw new NotSupportedException($"The API's description doesn't know {type}.");
        }

        var name = type.Name.StartsWith("Api", StringComparison.Ordinal) ? type.Name["Api".Length..] : type.Name;
        if (!schemas.ContainsKey(name))
        {
            // Noted before its properties, which can have the same type.
            var properties = new JsonObject();
            schemas[name] = new JsonObject { ["type"] = "object", ["properties"] = properties };
            foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(static property => property.GetCustomAttribute<JsonIgnoreAttribute>() is null))
            {
                properties[JsonNamingPolicy.CamelCase.ConvertName(property.Name)] = SchemaOf(property.PropertyType, schemas);
            }
        }

        return new JsonObject { ["$ref"] = $"#/components/schemas/{name}" };
    }
}
