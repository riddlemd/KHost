using System.Text;
using KHost.Abstractions.Models.Plugins;
using KHost.Common.Plugins;

namespace KHost.UnitTests.Common.Plugins;

/// <summary>The helpers a plugin answers its pages with: JSON in and out by the web defaults, text, statuses.</summary>
public class PluginPageResultsTests
{
    private static PluginPageRequest Request(string body, string method = "POST")
        => new() { PageKey = "main", Method = method, Path = "x", Body = Encoding.UTF8.GetBytes(body) };

    [Fact]
    public void Json_IsCamelCaseUtf8Json()
    {
        var answer = PluginPageResults.Json(new { SongCount = 3, Name = "Ü" }, 201);

        Assert.Equal(201, answer.StatusCode);
        Assert.Equal("application/json; charset=utf-8", answer.ContentType);
        Assert.Equal("""{"songCount":3,"name":"\u00DC"}""", Encoding.UTF8.GetString(answer.Body));
    }

    [Fact]
    public void Text_IsUtf8PlainText()
    {
        var answer = PluginPageResults.Text("héllo");

        Assert.Equal(200, answer.StatusCode);
        Assert.Equal("text/plain; charset=utf-8", answer.ContentType);
        Assert.Equal("héllo", Encoding.UTF8.GetString(answer.Body));
    }

    [Fact]
    public void TheBareStatuses_CarryNoBody()
    {
        Assert.Equal((204, 0), (PluginPageResults.NoContent().StatusCode, PluginPageResults.NoContent().Body.Length));
        Assert.Equal((404, 0), (PluginPageResults.NotFound().StatusCode, PluginPageResults.NotFound().Body.Length));
        Assert.Equal((405, 0), (PluginPageResults.MethodNotAllowed().StatusCode, PluginPageResults.MethodNotAllowed().Body.Length));
    }

    [Fact]
    public void BadRequest_SaysWhyAsJson()
    {
        var answer = PluginPageResults.BadRequest("Pick a song.");

        Assert.Equal(400, answer.StatusCode);
        Assert.Equal("""{"error":"Pick a song."}""", Encoding.UTF8.GetString(answer.Body));
    }

    [Fact]
    public void ReadJson_ReadsTheBodyIgnoringNameCase()
        => Assert.Equal(new Payload("Abba", 2), Request("""{"ARTIST":"Abba","count":2}""").ReadJson<Payload>());

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("{\"count\":\"many\"}")]
    public void ReadJson_NoBodyOrNotThatShape_IsTheDefault(string body)
        => Assert.Null(Request(body).ReadJson<Payload>());

    [Theory]
    [InlineData("POST", "post", true)]
    [InlineData("GET", "GET", true)]
    [InlineData("GET", "POST", false)]
    public void IsMethod_IgnoresCase(string method, string asked, bool expected)
        => Assert.Equal(expected, Request("", method).IsMethod(asked));

    private sealed record Payload(string Artist, int Count);
}
