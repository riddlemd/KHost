using System.Text;
using KHost.Abstractions.Models.Plugins;
using KHost.Abstractions.Services;
using KHost.Common.Plugins;

namespace KHost.SamplePagePlugin;

/// <summary>Answers the sample page's calls: a counter the page reads and adds to, an echo of what arrived, and a
/// call that fails, so the host's handling of each can be seen.</summary>
public sealed class SampleCounterPage : IPluginPageHandler
{
    private readonly Lock _lock = new();
    private int _count;

    public Task<PluginPageResponse> HandleAsync(PluginPageRequest request, CancellationToken cancellationToken = default)
        => Task.FromResult(request.Path switch
        {
            "count" when request.IsMethod("GET") => PluginPageResults.Json(new { count = Read() }),
            "count" when request.IsMethod("POST") => Add(request),
            "count" => PluginPageResults.MethodNotAllowed(),
            "echo" => PluginPageResults.Json(new
            {
                page = request.PageKey,
                method = request.Method,
                path = request.Path,
                query = request.Query,
                contentType = request.ContentType,
                body = Encoding.UTF8.GetString(request.Body),
            }),
            "fail" => throw new InvalidOperationException("The sample page's handler failed on purpose (secret detail)."),
            _ => PluginPageResults.NotFound(),
        });

    private PluginPageResponse Add(PluginPageRequest request)
    {
        var by = request.ReadJson<AddRequest>()?.By ?? 1;
        if (by is < 1 or > 100) return PluginPageResults.BadRequest("Add between 1 and 100.");

        lock (_lock)
        {
            _count += by;
            return PluginPageResults.Json(new { count = _count });
        }
    }

    private int Read()
    {
        lock (_lock) return _count;
    }

    private sealed record AddRequest(int? By);
}
