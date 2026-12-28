using System.Text.Json;
using System.Text.Json.Nodes;
using Packboat.Client;

namespace Packboat.Tests.Api;

/// <summary>Programs that were written for a release have to work with every later one. So v1 only grows.</summary>
public sealed class CompatibilityTests
{
    [Fact]
    public async Task Nothing_that_was_released_has_disappeared()
    {
        var gone = Compare(await ReadAsync("openapi-released.json"), await ReadAsync("openapi.json"));
        Assert.True(gone.Count == 0, $"A program that uses the released API breaks on this. Leave it as it was, and add something new beside it:\n{string.Join('\n', gone)}");
    }

    [Theory]
    [InlineData("""{"get":{}}""", """{"post":{}}""", "/get")]
    [InlineData("""{"parameters":[{"name":"a"}]}""", """{"parameters":[{"name":"b","required":true}]}""", "/parameters/a", "/parameters/b")]
    [InlineData("""{"parameters":[{"name":"a"}]}""", """{"parameters":[{"name":"b"},{"name":"a"}]}""")]
    [InlineData("""{"parameters":[{"name":"a"}]}""", """{"parameters":[{"name":"a","required":true}]}""", "/parameters/a")]
    [InlineData("""{"properties":{"a":{"type":"string"}}}""", """{"properties":{"a":{"type":"integer"}}}""", "/properties/a/type")]
    [InlineData("""{"properties":{"tags":{},"type":{"type":"string"}}}""", """{"properties":{"type":{"type":"string"}}}""", "/properties/tags")]
    // What Packboat always sends stays, and more of it is fine.
    [InlineData("""{"required":["a"],"properties":{"a":{"type":"string"}}}""", """{"required":["a","b"],"properties":{"a":{"type":"string"},"b":{}}}""")]
    [InlineData("""{"required":["a"],"properties":{"a":{"type":"string"}}}""", """{"required":[],"properties":{"a":{"type":["null","string"]}}}""", "/required/a", "/properties/a/type")]
    // What a program sends may become optional, but nothing new may be needed.
    [InlineData("""{"additionalProperties":false,"required":["a"],"properties":{"a":{"type":"string"}}}""", """{"additionalProperties":false,"required":[],"properties":{"a":{"type":["null","string"]}}}""")]
    [InlineData("""{"additionalProperties":false,"required":["a"],"properties":{"a":{}}}""", """{"additionalProperties":false,"required":["a","b"],"properties":{"a":{},"b":{}}}""", "/required/b")]
    [InlineData("""{"additionalProperties":false,"properties":{"a":{}}}""", """{"additionalProperties":false,"required":["a"],"properties":{"a":{}}}""", "/required/a")]
    [InlineData("""{"post":{"requestBody":{}}}""", """{"post":{"requestBody":{"required":true}}}""", "/post/requestBody")]
    [InlineData("""{"post":{}}""", """{"post":{"requestBody":{"required":true}}}""", "/post/requestBody")]
    [InlineData("""{"description":"One of queued, done. A newer version can add words."}""", """{"description":"One of done, failed. A newer version can add words."}""", "/description/queued")]
    [InlineData("""{"summary":"Old","responses":{"200":{},"404":{}}}""", """{"summary":"New","responses":{"200":{}}}""")]
    [InlineData("""{"responses":{"200":{}}}""", """{"responses":{"202":{}}}""", "/responses/200")]
    public void The_comparison_sees_what_breaks_a_program(string released, string now, params string[] gone) =>
        Assert.Equal(gone, Compare(JsonNode.Parse(released)!, JsonNode.Parse(now)!));

    // C# 15 looks for this when it checks whether a switch handles both outcomes. An older compiler can't write it by itself.
    [Fact]
    public void A_newer_compiler_knows_that_a_result_has_only_two_outcomes()
    {
        Assert.Contains(typeof(Result<>).CustomAttributes, attribute => attribute.AttributeType.FullName == "System.Runtime.CompilerServices.IsClosedTypeAttribute");
        Assert.Equal(["Failure`1", "Success`1"], typeof(Result<>).Assembly.GetTypes().Where(type => type.BaseType is { IsGenericType: true } parent && parent.GetGenericTypeDefinition() == typeof(Result<>)).Select(type => type.Name).Order());
    }

    private static async Task<JsonNode> ReadAsync(string file) => JsonNode.Parse(await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Api", file), TestContext.Current.CancellationToken))!;

    /// <summary>Where a program that knows the released description goes wrong.</summary>
    private static List<string> Compare(JsonNode released, JsonNode now)
    {
        var gone = new List<string>();
        Compare(released, now, "", false, gone);
        return gone;
    }

    // Packboat refuses a request with an unknown field, and the description of a request says so.
    private static void Compare(JsonNode? released, JsonNode? now, string path, bool request, List<string> gone)
    {
        if (released is not JsonObject old || now is not JsonObject current)
        {
            if (!JsonNode.DeepEquals(released, now)) gone.Add(path);
            return;
        }
        request |= old["additionalProperties"] is JsonValue more && more.GetValueKind() == JsonValueKind.False;
        // What a request needs now, while it needed nothing.
        if (request && !old.ContainsKey("required")) gone.AddRange(Words(current["required"]).Select(word => $"{path}/required/{word}"));
        if (!IsRequired(old["requestBody"]) && IsRequired(current["requestBody"])) gone.Add($"{path}/requestBody");
        foreach (var (name, value) in old)
        {
            var here = $"{path}/{name}";
            switch (name)
            {
                case "required" when value is JsonArray fields: Missing(request ? Words(current[name]) : Words(fields), request ? Words(fields) : Words(current[name]), here); break;
                case "type": if ((request ? Words(value).Except(Words(current[name])) : Words(current[name]).Except(Words(value))).Any() || current[name] is null) gone.Add(here); break;
                case "description" when value?.GetValueKind() == JsonValueKind.String: Missing(Choices(value), Choices(current[name]), here); break;
                case "summary" or "tags" or "required": break;
                // These are names, and one of them can be summary or type.
                case "properties" or "paths" or "schemas" when value is JsonObject named:
                    foreach (var (key, was) in named)
                        if (current[name]?[key] is { } known) Compare(was, known, $"{here}/{key}", request, gone);
                        else gone.Add($"{here}/{key}");
                    break;
                case "parameters" when value is JsonArray parameters:
                    var (before, after) = (ByName(parameters), ByName(current[name]));
                    foreach (var (parameter, was) in before)
                        if (after.TryGetValue(parameter, out var known) && (IsRequired(was) || !IsRequired(known))) Compare(was, known, $"{here}/{parameter}", true, gone);
                        else gone.Add($"{here}/{parameter}");
                    gone.AddRange(after.Where(row => !before.ContainsKey(row.Key) && IsRequired(row.Value)).Select(row => $"{here}/{row.Key}"));
                    break;
                case "responses" when value is JsonObject responses:
                    foreach (var (status, was) in responses.Where(row => row.Key.StartsWith('2')))
                        if (current[name]?[status] is { } known) Compare(was, known, $"{here}/{status}", false, gone);
                        else gone.Add($"{here}/{status}");
                    break;
                default:
                    if (current.ContainsKey(name)) Compare(value, current[name], here, request, gone);
                    else gone.Add(here);
                    break;
            }
        }

        void Missing(IEnumerable<string> needed, IEnumerable<string> there, string here) => gone.AddRange(needed.Except(there).Select(word => $"{here}/{word}"));
    }

    private static bool IsRequired(JsonNode? sent) => sent?["required"] is JsonValue required && required.GetValueKind() == JsonValueKind.True;
    private static string[] Words(JsonNode? node) => node is JsonArray words ? [.. words.Select(word => word!.GetValue<string>())] : node is null ? [] : [node.GetValue<string>()];
    private static Dictionary<string, JsonNode> ByName(JsonNode? parameters) => (parameters as JsonArray ?? []).ToDictionary(row => row!["name"]!.GetValue<string>(), row => row!);

    // The description of a word lists every word that it can be.
    private static string[] Choices(JsonNode? description) =>
        description?.GetValue<string>() is { } text && text.StartsWith("One of ", StringComparison.Ordinal) ? text[7..text.IndexOf('.')].Split(", ") : [];
}
