using Microsoft.AspNetCore.Routing;

namespace CoDo.Api.Modules;

public interface IApiModule
{
    string Name { get; }

    string Description { get; }

    void MapEndpoints(IEndpointRouteBuilder endpoints);
}

