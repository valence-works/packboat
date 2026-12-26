using System.Text.Json;
using System.Text.Json.Serialization;

namespace Packboat.Client;

/// <summary>Writes a value as a word, such as "succeeded".</summary>
internal sealed class JsonText<T>() : JsonStringEnumConverter<T>(JsonNamingPolicy.CamelCase, allowIntegerValues: false) where T : struct, Enum;
