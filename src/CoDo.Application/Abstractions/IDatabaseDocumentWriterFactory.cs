using CoDo.Domain.Database;

namespace CoDo.Application.Abstractions;

public interface IDatabaseDocumentWriterFactory
{
    IDatabaseDocumentWriter CreateWriter(DatabaseDocumentationConfig config);
}

