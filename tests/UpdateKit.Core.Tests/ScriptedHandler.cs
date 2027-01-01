using System.Net;

namespace UpdateKit.Tests;

internal sealed class ScriptedHandler : HttpMessageHandler
{
    public List<(string Url, string UserAgent)> Calls { get; } = [];

    public Func<HttpRequestMessage, HttpResponseMessage> Respond { get; set; } =
        static _ => new HttpResponseMessage(HttpStatusCode.NotFound)
        {
            Content = new ByteArrayContent([]),
        };

    public static HttpResponseMessage Text(HttpStatusCode status, string body) =>
        new(status) { Content = new ByteArrayContent(System.Text.Encoding.UTF8.GetBytes(body)) };

    public static HttpResponseMessage Bytes(HttpStatusCode status, byte[] body) =>
        new(status) { Content = new ByteArrayContent(body) };

    public static HttpResponseMessage Redirect(string absoluteOrRelative)
    {
        var response = new HttpResponseMessage(HttpStatusCode.Redirect);
        response.Headers.Location = Uri.TryCreate(absoluteOrRelative, UriKind.Absolute, out var absolute)
            ? absolute
            : new Uri(absoluteOrRelative, UriKind.Relative);
        response.Content = new ByteArrayContent([]);
        return response;
    }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Calls.Add((request.RequestUri?.AbsoluteUri ?? "", request.Headers.UserAgent.ToString()));
        return Task.FromResult(Respond(request));
    }
}
