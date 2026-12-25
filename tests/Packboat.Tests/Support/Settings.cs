using Microsoft.Extensions.Configuration;

namespace Packboat.Tests.Support;

internal static class Settings
{
    internal static IConfiguration Of(params (string Key, string? Value)[] values) => new ConfigurationBuilder()
        .AddInMemoryCollection(values.Select(value => KeyValuePair.Create(value.Key, value.Value))).Build();
}
