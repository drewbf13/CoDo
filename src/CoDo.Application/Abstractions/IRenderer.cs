using CoDo.Domain.Configuration;
using CoDo.Domain.Generation;

namespace CoDo.Application.Abstractions;

public interface IRenderer
{
    GeneratedDoc Render(Config config, SectionHit hit, string generatedMarkdown);
}

