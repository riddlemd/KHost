using System.Text;
using KHost.LocalScreen;
using KHost.UserInterface.Endpoints;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace KHost.UnitTests.UserInterface.Endpoints;

/// <summary>The venue dialog's preview is the screen's own page, served by the console.</summary>
public class ScreenPreviewEndpointsTests
{
    [Fact]
    public async Task ThePreviewPath_ServesTheScreenPageInPreviewMode()
    {
        await using var app = WebApplication.CreateSlimBuilder().Build();
        app.MapScreenPreview();
        var endpoint = ((IEndpointRouteBuilder)app).DataSources
            .SelectMany(source => source.Endpoints)
            .OfType<RouteEndpoint>()
            .Single(e => e.RoutePattern.RawText == ScreenPreviewEndpoints.Path);
        var context = new DefaultHttpContext { RequestServices = app.Services };
        context.Response.Body = new MemoryStream();

        await endpoint.RequestDelegate!(context);

        Assert.StartsWith("text/html", context.Response.ContentType);
        Assert.Equal(ScreenPage.Build(ScreenPageOptions.Preview), Encoding.UTF8.GetString(((MemoryStream)context.Response.Body).ToArray()));
    }
}
