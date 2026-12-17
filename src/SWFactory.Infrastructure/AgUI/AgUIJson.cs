using System.Text.Json;
using System.Text.Json.Serialization;
using SWFactory.Infrastructure.AgUI.Events;

namespace SWFactory.Infrastructure.AgUI;

public static class AgUIJson
{
    internal static JsonSerializerOptions Options { get; } = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    public static string Serialize(AgUIEvent update) => JsonSerializer.Serialize(update, Options);
}
