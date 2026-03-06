namespace CoDo.Domain.Database;

public sealed record RegionedDocument(
    string RelPath,
    string Template,
    IReadOnlyList<DocumentRegion> Regions);

public abstract record DocumentRegion(string Id);

public sealed record GeneratedDocumentRegion(string Id, string Content) : DocumentRegion(Id);

public sealed record ManualDocumentRegion(string Id, string Placeholder) : DocumentRegion(Id);

