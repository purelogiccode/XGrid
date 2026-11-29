using System;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using XGrid.Diagnostics.Donations;
using Xunit;

namespace XGrid.Diagnostics.Tests.Donations;

/// <summary>Pins the donation verification contract and its failure handling.</summary>
public sealed class DonationVerificationClientTests
{
    [Fact]
    public async Task VerifyAsync_PostsEmailSlugAndApiKeyAsync()
    {
        var handler = new RecordingHandler(
            HttpStatusCode.OK,
            """{"donated":true,"applicationSlug":"xgrid","totalAmount":15.5,"lastDonationAtUtc":"2026-10-30T12:00:00Z"}""");
        using var http = new HttpClient(handler);

        DonationVerificationResult result = await DonationVerificationClient.VerifyAsync(
            " donor@example.com ",
            CreateOptions(),
            http,
            CancellationToken.None);

        Assert.Equal(DonationVerificationStatus.Donated, result.Status);
        Assert.Equal(15.5m, result.TotalAmount);
        Assert.Equal(new DateTime(2026, 10, 30, 12, 0, 0, DateTimeKind.Utc), result.LastDonationAtUtc);
        Assert.Equal(HttpMethod.Post, handler.Method);
        Assert.Equal("https://example.test/api/donations/verify", handler.RequestUri);
        Assert.Equal("test-key", handler.ApiKey);
        Assert.NotNull(handler.Body);
        Assert.Contains("\"email\":\"donor@example.com\"", handler.Body, StringComparison.Ordinal);
        Assert.Contains("\"applicationSlug\":\"xgrid\"", handler.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task VerifyAsync_WhenNotDonated_ReturnsNotDonatedAsync()
    {
        using var http = new HttpClient(new RecordingHandler(
            HttpStatusCode.OK,
            """{"donated":false,"applicationSlug":"xgrid","totalAmount":0,"lastDonationAtUtc":null}"""));

        DonationVerificationResult result = await DonationVerificationClient.VerifyAsync(
            "donor@example.com",
            CreateOptions(),
            http,
            CancellationToken.None);

        Assert.Equal(DonationVerificationStatus.NotDonated, result.Status);
        Assert.Equal(0m, result.TotalAmount);
        Assert.Null(result.LastDonationAtUtc);
    }

    [Fact]
    public async Task VerifyAsync_WithEmptyEmail_DoesNotSendARequestAsync()
    {
        var handler = new RecordingHandler(HttpStatusCode.OK, """{"donated":true}""");
        using var http = new HttpClient(handler);

        DonationVerificationResult result = await DonationVerificationClient.VerifyAsync(
            " ",
            CreateOptions(),
            http,
            CancellationToken.None);

        Assert.Equal(DonationVerificationStatus.NotDonated, result.Status);
        Assert.Null(handler.Method);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, DonationVerificationUnavailableReason.AuthenticationRejected)]
    [InlineData(HttpStatusCode.Forbidden, DonationVerificationUnavailableReason.AuthenticationRejected)]
    [InlineData(HttpStatusCode.NotFound, DonationVerificationUnavailableReason.ApplicationNotRegistered)]
    [InlineData(HttpStatusCode.TooManyRequests, DonationVerificationUnavailableReason.ServiceUnavailable)]
    [InlineData(HttpStatusCode.InternalServerError, DonationVerificationUnavailableReason.ServiceUnavailable)]
    [InlineData(HttpStatusCode.BadRequest, DonationVerificationUnavailableReason.ServiceUnavailable)]
    public async Task VerifyAsync_WhenServiceRejectsRequest_ReturnsTheReasonAsync(
        HttpStatusCode statusCode,
        DonationVerificationUnavailableReason expectedReason)
    {
        using var http = new HttpClient(new RecordingHandler(statusCode, "{}"));

        DonationVerificationResult result = await DonationVerificationClient.VerifyAsync(
            "donor@example.com",
            CreateOptions(),
            http,
            CancellationToken.None);

        Assert.Equal(DonationVerificationStatus.Unavailable, result.Status);
        Assert.Equal(expectedReason, result.Reason);
    }

    [Fact]
    public async Task VerifyAsync_WhenAcknowledgedBodyIsEmpty_ReturnsAnInvalidResponseAsync()
    {
        using var http = new HttpClient(new RecordingHandler(HttpStatusCode.OK, "null"));

        DonationVerificationResult result = await DonationVerificationClient.VerifyAsync(
            "donor@example.com",
            CreateOptions(),
            http,
            CancellationToken.None);

        Assert.Equal(DonationVerificationStatus.Unavailable, result.Status);
        Assert.Equal(DonationVerificationUnavailableReason.InvalidResponse, result.Reason);
    }

    [Fact]
    public async Task VerifyAsync_WhenResponseJsonIsMalformed_ReturnsAnInvalidResponseAsync()
    {
        using var http = new HttpClient(new RecordingHandler(HttpStatusCode.OK, "not json"));

        DonationVerificationResult result = await DonationVerificationClient.VerifyAsync(
            "donor@example.com",
            CreateOptions(),
            http,
            CancellationToken.None);

        Assert.Equal(DonationVerificationStatus.Unavailable, result.Status);
        Assert.Equal(DonationVerificationUnavailableReason.InvalidResponse, result.Reason);
    }

    [Fact]
    public async Task VerifyAsync_WhenResponseFormatIsUnsupported_ReturnsAnInvalidResponseAsync()
    {
        using var http = new HttpClient(new UnsupportedContentHandler());

        DonationVerificationResult result = await DonationVerificationClient.VerifyAsync(
            "donor@example.com",
            CreateOptions(),
            http,
            CancellationToken.None);

        Assert.Equal(DonationVerificationStatus.Unavailable, result.Status);
        Assert.Equal(DonationVerificationUnavailableReason.InvalidResponse, result.Reason);
    }

    [Fact]
    public async Task VerifyAsync_WhenTransportFails_ReturnsAConnectionFailureAsync()
    {
        using var http = new HttpClient(new ThrowingHandler());

        DonationVerificationResult result = await DonationVerificationClient.VerifyAsync(
            "donor@example.com",
            CreateOptions(),
            http,
            CancellationToken.None);

        Assert.Equal(DonationVerificationStatus.Unavailable, result.Status);
        Assert.Equal(DonationVerificationUnavailableReason.ConnectionFailed, result.Reason);
    }

    [Fact]
    public async Task VerifyAsync_WhenTheCallerCancels_ThrowsAsync()
    {
        using var http = new HttpClient(new BlockingHandler());
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => DonationVerificationClient.VerifyAsync(
                "donor@example.com",
                CreateOptions(),
                http,
                cancellation.Token));
    }

    [Fact]
    public void CreateDonationPageUri_IncludesApplicationAndEncodedEmail()
    {
        Uri uri = DonationVerificationClient.CreateDonationPageUri(
            "donor+tag@example.com",
            CreateOptions());

        Assert.Equal(
            "https://example.test/donate?app=xgrid&email=donor%2Btag%40example.com",
            uri.AbsoluteUri);
    }

    [Fact]
    public void CreateDonationPageUri_OmitsMissingEmail()
    {
        Uri uri = DonationVerificationClient.CreateDonationPageUri(null, CreateOptions());

        Assert.Equal("https://example.test/donate?app=xgrid", uri.AbsoluteUri);
    }

    [Fact]
    public void CreateDonationPageUri_RejectsMissingOptions()
    {
        Assert.Throws<ArgumentNullException>(
            () => DonationVerificationClient.CreateDonationPageUri("donor@example.com", null!));
    }

    [Fact]
    public void Options_HaveTheProductDefaults()
    {
        var options = new DonationVerificationOptions();

        Assert.Equal("https://www.purelogiccode.com/api/donations/verify", options.Endpoint);
        Assert.Equal("https://www.purelogiccode.com/donate", options.DonationPageUrl);
        Assert.Equal("xgrid", options.ApplicationSlug);
        Assert.Equal(DonationVerificationOptions.DefaultApiKey, options.ApiKey);
        Assert.False(string.IsNullOrWhiteSpace(options.ApiKey));
    }

    private static DonationVerificationOptions CreateOptions()
    {
        return new DonationVerificationOptions
        {
            Endpoint = "https://example.test/api/donations/verify",
            DonationPageUrl = "https://example.test/donate",
            ApiKey = "test-key",
            ApplicationSlug = "xgrid",
        };
    }

    private sealed class RecordingHandler : HttpMessageHandler
    {
        private readonly HttpStatusCode _status;
        private readonly string _body;

        public RecordingHandler(HttpStatusCode status, string body)
        {
            _status = status;
            _body = body;
        }

        public HttpMethod? Method { get; private set; }

        public string? RequestUri { get; private set; }

        public string? ApiKey { get; private set; }

        public string? Body { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Method = request.Method;
            RequestUri = request.RequestUri?.ToString();
            ApiKey = request.Headers.TryGetValues("X-API-KEY", out var values)
                ? string.Join(",", values)
                : null;
            Body = request.Content is null
                ? null
                : await request.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            return new HttpResponseMessage(_status)
            {
                Content = new StringContent(_body, Encoding.UTF8, "application/json"),
            };
        }
    }

    private sealed class UnsupportedContentHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent([1, 2, 3]),
            });
        }
    }

    private sealed class ThrowingHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            throw new HttpRequestException("network down");
        }
    }

    private sealed class BlockingHandler : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken).ConfigureAwait(false);
            return new HttpResponseMessage(HttpStatusCode.OK);
        }
    }
}
