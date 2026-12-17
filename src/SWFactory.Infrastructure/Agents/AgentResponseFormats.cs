using System.Text.Json;
using Microsoft.Extensions.AI;

namespace SWFactory.Infrastructure.Agents;

public static class AgentResponseFormats
{
    public static ChatResponseFormatJson For(Type responseType)
    {
        var schema = AIJsonUtilities.CreateJsonSchema(responseType,
            serializerOptions: new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase },
            inferenceOptions: new AIJsonSchemaCreateOptions
            {
                TransformOptions = new AIJsonSchemaTransformOptions
                {
                    DisallowAdditionalProperties = true,
                    RequireAllProperties = true,
                    MoveDefaultKeywordToDescription = true
                }
            });
        return ChatResponseFormat.ForJsonSchema(schema, responseType.Name);
    }
}
