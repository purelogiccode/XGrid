using System;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading;
using System.Threading.Tasks;
using Serilog;

namespace XGrid.Diagnostics;

/// <summary>Submits bug reports to the centralized bug-report API.</summary>
internal static class BugReportClient
{
    private static readonly HttpClient Client = new()
    {
        Timeout = TimeSpan.FromSeconds(12),
    };

    /// <summary>Sends one report.</summary>
    /// <param name="request">The report body.</param>
    /// <param name="options">The endpoint and API key.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns><see langword="true"/> when the service accepted the report.</returns>
    public static async Task<bool> SendAsync(
        BugReportRequest request,
        DiagnosticsOptions options,
        CancellationToken cancellationToken = default)
    {
        try
        {
            return await SendAsync(request, options, Client, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is HttpRequestException
                                              or TaskCanceledException
                                              or InvalidOperationException)
        {
            // A bug report is best-effort; the caller must not see a network
            // failure as an application failure.
            Log.Debug(exception, "The bug report could not be delivered");
            return false;
        }
    }

    /// <summary>Sends one report with an injected HTTP client (tests and tools).</summary>
    /// <param name="request">The report body.</param>
    /// <param name="options">The endpoint and API key.</param>
    /// <param name="client">HTTP client to use.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns><see langword="true"/> when the service accepted the report.</returns>
    internal static async Task<bool> SendAsync(
        BugReportRequest request,
        DiagnosticsOptions options,
        HttpClient client,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(client);

        using var message = new HttpRequestMessage(HttpMethod.Post, options.BugReportEndpoint);
        message.Headers.TryAddWithoutValidation("X-API-KEY", options.BugReportApiKey);
        message.Content = JsonContent.Create(request);
        using HttpResponseMessage response = await client
            .SendAsync(message, cancellationToken)
            .ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            Log.Debug(
                "The bug report service rejected a report with HTTP {Status}",
                (int)response.StatusCode);
            return false;
        }

        return true;
    }
}
