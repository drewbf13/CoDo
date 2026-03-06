using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace CoDo.Tui.Modules;

public interface ITuiModule
{
    string Id { get; }

    string DisplayName { get; }

    string Description { get; }

    Task<int> ExecuteAsync(TuiExecutionContext context, CancellationToken cancellationToken);
}

public sealed class TuiExecutionContext
{
    public TuiExecutionContext(IHost host, string[] args)
    {
        Host = host;
        Arguments = args;
    }

    public IHost Host { get; }

    public string[] Arguments { get; }

    public AsyncServiceScope CreateScope()
    {
        return Host.Services.CreateAsyncScope();
    }
}

