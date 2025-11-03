namespace CoDo.Domain.Database;

public sealed record DatabaseContextBundle(
    string Aggregated,
    IReadOnlyDictionary<string, string> ObjectNotes,
    IReadOnlyDictionary<string, string> ContextFiles);

