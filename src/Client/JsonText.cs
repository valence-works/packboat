using System.Text.Json;
using System.Text.Json.Serialization;

namespace Packboat.Client;

/// <summary>Writes a value as a word, such as "succeeded". A word that a newer Packboat added is read as the first value, so an older program keeps working.</summary>
internal sealed class JsonText<T> : JsonConverter<T> where T : struct, Enum
{
    private static readonly Dictionary<T, string> Words = Enum.GetValues<T>().ToDictionary(value => value, value => JsonNamingPolicy.CamelCase.ConvertName(value.ToString()));
    private static readonly Dictionary<string, T> Values = Words.ToDictionary(row => row.Value, row => row.Key);

    public override T Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) => Values.GetValueOrDefault(reader.GetString()!);

    public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options) => writer.WriteStringValue(Words[value]);
}
