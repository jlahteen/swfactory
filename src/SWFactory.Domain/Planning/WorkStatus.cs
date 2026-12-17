using System.Text.Json.Serialization;

namespace SWFactory.Domain.Planning;

[JsonConverter(typeof(JsonStringEnumConverter<WorkStatus>))]
public enum WorkStatus
{
    Planned,
    ToDo,
    InProgress,
    Done,
    Blocked
}
