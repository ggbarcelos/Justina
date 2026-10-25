using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using Lib.Net.Http.WebPush;
using Lib.Net.Http.WebPush.Authentication;

namespace Justina.Api.Infrastructure.Messaging;

public interface IWebPushTransportHandlerFactory
{
    HttpMessageHandler Create(ValidatedPushEndpoint endpoint);
}

/// <summary>
/// Creates a one-delivery handler that dials only the DNS address approved by
/// <see cref="PushEndpointPolicy"/>. The request URI still carries the provider hostname,
/// so SocketsHttpHandler performs normal TLS hostname validation and sends that hostname
/// as SNI. Proxies and redirects are disabled because either could bypass the pin.
/// </summary>
public sealed class PinnedPushTransportHandlerFactory : IWebPushTransportHandlerFactory
{
    private readonly Func<IPAddress, int, CancellationToken, ValueTask<Stream>> connectAsync;

    public PinnedPushTransportHandlerFactory()
        : this(ConnectToPinnedAddressAsync)
    {
    }

    internal PinnedPushTransportHandlerFactory(
        Func<IPAddress, int, CancellationToken, ValueTask<Stream>> connectAsync)
    {
        this.connectAsync = connectAsync ?? throw new ArgumentNullException(nameof(connectAsync));
    }

    public HttpMessageHandler Create(ValidatedPushEndpoint endpoint)
    {
        ArgumentNullException.ThrowIfNull(endpoint);

        return new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            UseProxy = false,
            ConnectTimeout = TimeSpan.FromSeconds(5),
            ConnectCallback = async (context, cancellationToken) =>
            {
                if (!string.Equals(context.DnsEndPoint.Host, endpoint.Host, StringComparison.OrdinalIgnoreCase)
                    || context.DnsEndPoint.Port != 443)
                {
                    throw new HttpRequestException("The push transport attempted an unvalidated endpoint.");
                }

                return await connectAsync(endpoint.PinnedAddress, context.DnsEndPoint.Port, cancellationToken)
                    .ConfigureAwait(false);
            }
        };
    }

    private static async ValueTask<Stream> ConnectToPinnedAddressAsync(
        IPAddress pinnedAddress,
        int port,
        CancellationToken cancellationToken)
    {
        var socket = new Socket(pinnedAddress.AddressFamily, SocketType.Stream, ProtocolType.Tcp)
        {
            NoDelay = true
        };

        try
        {
            await socket.ConnectAsync(new IPEndPoint(pinnedAddress, port), cancellationToken)
                .ConfigureAwait(false);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }
}

public sealed record WebPushVapidCredentials(string PublicKey, string PrivateKey, string Subject);

/// <summary>
/// A single outbound push attempt. Endpoint, browser keys, payload and VAPID material are
/// capabilities/secrets and must not be logged or included in result diagnostics.
/// </summary>
public sealed record WebPushSendRequest(
    string Endpoint,
    string P256dh,
    string Auth,
    string Payload,
    WebPushVapidCredentials Vapid);

public enum WebPushDeliveryOutcome
{
    Accepted,
    SubscriptionGone,
    RateLimited,
    Unknown,
    Failed
}

/// <summary>
/// Sanitized transport result for the persistent worker to interpret. A 201 means the
/// provider accepted the request; it does not prove display or delivery to a device.
/// </summary>
public sealed record WebPushDeliveryResult(
    WebPushDeliveryOutcome Outcome,
    HttpStatusCode? StatusCode = null,
    TimeSpan? RetryAfter = null,
    string? FailureCode = null);

public interface IWebPushProtocolClient
{
    Task SendAsync(
        HttpClient httpClient,
        ValidatedPushEndpoint endpoint,
        WebPushSendRequest request,
        int timeToLiveSeconds,
        CancellationToken cancellationToken);
}

/// <summary>
/// Provider failure without the provider body or endpoint details. The adapter maps this
/// to persistent worker outcomes without exposing response content in diagnostics.
/// </summary>
public sealed class WebPushProviderException(
    HttpStatusCode statusCode,
    RetryConditionHeaderValue? retryAfter)
    : Exception("The push provider returned a non-success status.")
{
    public HttpStatusCode StatusCode { get; } = statusCode;

    public RetryConditionHeaderValue? RetryAfter { get; } = retryAfter;
}

/// <summary>
/// Production protocol client backed by Lib.Net.Http.WebPush. A caller supplies the
/// one-delivery HttpClient so endpoint validation and connection pinning stay in control
/// of this adapter.
/// </summary>
public sealed class LibNetHttpWebPushProtocolClient : IWebPushProtocolClient
{
    public async Task SendAsync(
        HttpClient httpClient,
        ValidatedPushEndpoint endpoint,
        WebPushSendRequest request,
        int timeToLiveSeconds,
        CancellationToken cancellationToken)
    {
        using var vapid = new VapidAuthentication(request.Vapid.PublicKey, request.Vapid.PrivateKey)
        {
            Subject = request.Vapid.Subject
        };

        var subscription = new Lib.Net.Http.WebPush.PushSubscription
        {
            Endpoint = endpoint.Uri.AbsoluteUri
        };
        subscription.SetKey(PushEncryptionKeyName.P256DH, request.P256dh);
        subscription.SetKey(PushEncryptionKeyName.Auth, request.Auth);

        var message = new PushMessage(request.Payload)
        {
            TimeToLive = timeToLiveSeconds
        };

        var pushClient = new PushServiceClient(httpClient)
        {
            AutoRetryAfter = false
        };

        try
        {
            await pushClient.RequestPushMessageDeliveryAsync(subscription, message, vapid, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (PushServiceClientException exception)
        {
            throw new WebPushProviderException(exception.StatusCode, exception.Headers?.RetryAfter);
        }
    }
}

/// <summary>
/// A narrow adapter around Lib.Net.Http.WebPush. Each attempt gets a fresh client and
/// pinned handler so a later DNS lookup cannot reuse a connection validated for an earlier
/// subscription attempt. Provider retries remain owned by the persistent worker.
/// </summary>
public sealed class WebPushAdapter
{
    public const int DefaultTimeToLiveSeconds = 60 * 60;
    public const int MaximumVapidSubjectLength = 256;
    public const int MaximumVapidKeyLength = 128;
    private static readonly TimeSpan defaultRequestTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan maximumRetryAfter = TimeSpan.FromHours(24);

    private readonly PushEndpointPolicy endpointPolicy;
    private readonly IWebPushTransportHandlerFactory handlerFactory;
    private readonly IWebPushProtocolClient protocolClient;
    private readonly TimeProvider timeProvider;
    private readonly TimeSpan requestTimeout;
    private readonly int timeToLiveSeconds;

    public int TimeToLiveSeconds => timeToLiveSeconds;

    public WebPushAdapter(
        PushEndpointPolicy endpointPolicy,
        IWebPushTransportHandlerFactory handlerFactory,
        TimeProvider? timeProvider = null,
        TimeSpan? requestTimeout = null,
        int timeToLiveSeconds = DefaultTimeToLiveSeconds,
        IWebPushProtocolClient? protocolClient = null)
    {
        this.endpointPolicy = endpointPolicy ?? throw new ArgumentNullException(nameof(endpointPolicy));
        this.handlerFactory = handlerFactory ?? throw new ArgumentNullException(nameof(handlerFactory));
        this.protocolClient = protocolClient ?? new LibNetHttpWebPushProtocolClient();
        this.timeProvider = timeProvider ?? TimeProvider.System;
        this.requestTimeout = requestTimeout ?? defaultRequestTimeout;
        if (this.requestTimeout <= TimeSpan.Zero || this.requestTimeout > TimeSpan.FromMinutes(2))
        {
            throw new ArgumentOutOfRangeException(nameof(requestTimeout));
        }

        if (timeToLiveSeconds is < 0 or > 86_400)
        {
            throw new ArgumentOutOfRangeException(nameof(timeToLiveSeconds));
        }

        this.timeToLiveSeconds = timeToLiveSeconds;
    }

    public async Task<WebPushDeliveryResult> SendAsync(
        WebPushSendRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var payloadBytes = Encoding.UTF8.GetByteCount(request.Payload);
        if (!TryValidateVapid(request.Vapid, out var vapidFailureCode))
        {
            return Failed(vapidFailureCode);
        }

        ValidatedPushEndpoint endpoint;
        try
        {
            endpoint = await endpointPolicy.ValidateAsync(
                    request.Endpoint,
                    request.P256dh,
                    request.Auth,
                    payloadBytes,
                    cancellationToken)
                .ConfigureAwait(false);
        }
        catch (PushEndpointPolicyException exception)
        {
            if (exception.Code == PushEndpointPolicyException.DnsUnavailableCode)
            {
                return new WebPushDeliveryResult(WebPushDeliveryOutcome.Unknown, FailureCode: exception.Code);
            }

            return Failed(exception.Code);
        }

        PushResponseCaptureHandler? responseHandler = null;
        try
        {
            var innerHandler = handlerFactory.Create(endpoint);
            responseHandler = new PushResponseCaptureHandler(innerHandler);
            using var httpClient = new HttpClient(responseHandler, disposeHandler: true)
            {
                Timeout = requestTimeout
            };

            await protocolClient.SendAsync(httpClient, endpoint, request, timeToLiveSeconds, cancellationToken)
                .ConfigureAwait(false);

            return responseHandler.StatusCode == HttpStatusCode.Created
                ? new WebPushDeliveryResult(WebPushDeliveryOutcome.Accepted, HttpStatusCode.Created)
                : Failed("push.provider.unexpected_success", responseHandler.StatusCode);
        }
        catch (WebPushProviderException exception)
        {
            return ClassifyProviderFailure(exception.StatusCode, exception.RetryAfter ?? responseHandler?.RetryAfter);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            return new WebPushDeliveryResult(WebPushDeliveryOutcome.Unknown, FailureCode: "push.transport.timeout");
        }
        catch (HttpRequestException)
        {
            return new WebPushDeliveryResult(WebPushDeliveryOutcome.Unknown, FailureCode: "push.transport.error");
        }
        catch (CryptographicException)
        {
            return Failed("push.configuration.crypto_error");
        }
        catch (ArgumentException)
        {
            return Failed("push.configuration.invalid");
        }
    }

    private WebPushDeliveryResult ClassifyProviderFailure(
        HttpStatusCode statusCode,
        RetryConditionHeaderValue? retryAfter)
    {
        if (statusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone)
        {
            return new WebPushDeliveryResult(WebPushDeliveryOutcome.SubscriptionGone, statusCode);
        }

        if ((int)statusCode == 429)
        {
            return new WebPushDeliveryResult(
                WebPushDeliveryOutcome.RateLimited,
                statusCode,
                BoundRetryAfter(retryAfter),
                "push.provider.rate_limited");
        }

        if ((int)statusCode >= 500)
        {
            return new WebPushDeliveryResult(
                WebPushDeliveryOutcome.Unknown,
                statusCode,
                BoundRetryAfter(retryAfter),
                "push.provider.server_error");
        }

        return Failed("push.provider.rejected", statusCode);
    }

    private TimeSpan? BoundRetryAfter(RetryConditionHeaderValue? value)
    {
        if (value is null)
        {
            return null;
        }

        var duration = value.Delta ?? value.Date - timeProvider.GetUtcNow();
        if (duration is null)
        {
            return null;
        }

        if (duration < TimeSpan.Zero)
        {
            return TimeSpan.Zero;
        }

        return duration > maximumRetryAfter ? maximumRetryAfter : duration;
    }

    private static bool TryValidateVapid(WebPushVapidCredentials? vapid, out string failureCode)
    {
        if (vapid is null)
        {
            failureCode = "push.vapid.missing";
            return false;
        }

        if (string.IsNullOrWhiteSpace(vapid.Subject)
            || vapid.Subject.Length > MaximumVapidSubjectLength
            || !Uri.TryCreate(vapid.Subject, UriKind.Absolute, out var subjectUri)
            || !string.Equals(subjectUri.Scheme, "mailto", StringComparison.OrdinalIgnoreCase))
        {
            failureCode = "push.vapid.subject_invalid";
            return false;
        }

        if (!PushEndpointPolicy.TryDecodeBase64Url(vapid.PublicKey, MaximumVapidKeyLength, out var publicKey)
            || publicKey.Length != 65
            || publicKey[0] != 0x04
            || !IsValidP256PublicKey(publicKey))
        {
            failureCode = "push.vapid.public_key_invalid";
            return false;
        }

        if (!PushEndpointPolicy.TryDecodeBase64Url(vapid.PrivateKey, MaximumVapidKeyLength, out var privateKey)
            || privateKey.Length != 32)
        {
            failureCode = "push.vapid.private_key_invalid";
            return false;
        }

        failureCode = string.Empty;
        return true;
    }

    private static bool IsValidP256PublicKey(byte[] publicKey)
    {
        try
        {
            using var key = ECDiffieHellman.Create();
            key.ImportParameters(new ECParameters
            {
                Curve = ECCurve.NamedCurves.nistP256,
                Q = new ECPoint
                {
                    X = publicKey[1..33],
                    Y = publicKey[33..65]
                }
            });
            return true;
        }
        catch (CryptographicException)
        {
            return false;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private static WebPushDeliveryResult Failed(string code, HttpStatusCode? statusCode = null) =>
        new(WebPushDeliveryOutcome.Failed, statusCode, FailureCode: code);

    private sealed class PushResponseCaptureHandler(HttpMessageHandler innerHandler)
        : DelegatingHandler(innerHandler)
    {
        public HttpStatusCode? StatusCode { get; private set; }

        public RetryConditionHeaderValue? RetryAfter { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var response = await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
            StatusCode = response.StatusCode;
            RetryAfter = response.Headers.RetryAfter;
            return response;
        }
    }
}
