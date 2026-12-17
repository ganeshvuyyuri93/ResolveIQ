using System.Net;
using System.Text;

namespace ResolveIQ.UnitTests;

/// <summary>Scriptable HttpMessageHandler that records requests (including bodies) for adapter tests.</summary>
public sealed class StubHandler(Func<HttpRequestMessage, string, int, HttpResponseMessage> respond) : HttpMessageHandler
{
    public List<(HttpRequestMessage Request, string Body)> Calls { get; } = [];

    public HttpResponseMessage Respond(HttpRequestMessage request, string body, int index) => respond(request, body, index);

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(ct);
        Calls.Add((request, body));
        return respond(request, body, Calls.Count - 1);
    }

    public static HttpResponseMessage Json(string json, HttpStatusCode status = HttpStatusCode.OK, string? sessionId = null)
    {
        var r = new HttpResponseMessage(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        if (sessionId is not null) r.Headers.Add("Mcp-Session-Id", sessionId);
        return r;
    }

    public static HttpResponseMessage Sse(string json) =>
        new(HttpStatusCode.OK) { Content = new StringContent($"event: message\ndata: {json}\n\n", Encoding.UTF8, "text/event-stream") };

    public static HttpResponseMessage Status(HttpStatusCode status, string body = "") =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "text/plain") };
}
