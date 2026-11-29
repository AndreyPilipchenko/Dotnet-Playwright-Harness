using System.Net;

namespace Harness.Tools.Tests.Atlassian;

/// <summary>Answers requests from a queue of canned responses and records each request.</summary>
internal sealed class FakeHandler : HttpMessageHandler
{
    private readonly Queue<Func<HttpResponseMessage>> responses = new();

    public List<SentRequest> Requests { get; } = [];

    public FakeHandler Reply(HttpStatusCode status, string? body = null, int? retryAfter = null)
    {
        responses.Enqueue(() =>
        {
            var response = new HttpResponseMessage(status);
            if (body is not null)
            {
                response.Content = new StringContent(body);
            }

            if (retryAfter is not null)
            {
                response.Headers.RetryAfter = new(TimeSpan.FromSeconds(retryAfter.Value));
            }

            return response;
        });
        return this;
    }

    /// <summary>Queues a transport failure, such as a lost connection or a timeout.</summary>
    public FakeHandler Fail(Exception exception)
    {
        responses.Enqueue(() => throw exception);
        return this;
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Requests.Add(new(
            request.Method.Method,
            request.RequestUri!,
            request.Headers.Authorization?.ToString(),
            request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken)));
        return responses.Count > 0 ? responses.Dequeue()() : throw new InvalidOperationException("No response queued for " + request.RequestUri);
    }
}

internal sealed record SentRequest(string Method, Uri Uri, string? Authorization, string? Body);
