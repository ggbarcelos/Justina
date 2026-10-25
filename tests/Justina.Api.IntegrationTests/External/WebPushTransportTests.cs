using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Justina.Api.Infrastructure.Messaging;

namespace Justina.Api.IntegrationTests.External;

public sealed class WebPushTransportTests
{
    private static readonly WebPushVapidCredentials vapidCredentials = CreateVapidCredentials();
    private static readonly string p256dh = CreateP256dh();
    private static readonly string auth = ToBase64Url(RandomNumberGenerator.GetBytes(16));

    [Fact]
    public async Task ExactVersionedAllowlistHostsAreAccepted()
    {
        var allowedHosts = new[]
        {
            "fcm.googleapis.com",
            "push.services.mozilla.com",
            "updates.push.services.mozilla.com",
            "web.push.apple.com"
        };

        Assert.Equal(1, PushEndpointPolicy.CurrentAllowlistVersion);
        Assert.Equal(allowedHosts, PushEndpointPolicy.AllowedHosts);

        foreach (var host in allowedHosts)
        {
            var resolver = new FakeDnsResolver(IPAddress.Parse("8.8.8.8"));
            var policy = new PushEndpointPolicy(resolver);
            var validated = await policy.ValidateAsync(
                $"https://{host}/send/id",
                p256dh,
                auth,
                12,
                TestContext.Current.CancellationToken);

            Assert.Equal(host, validated.Host);
            Assert.Equal(1, validated.AllowlistVersion);
            Assert.Equal(IPAddress.Parse("8.8.8.8"), validated.PinnedAddress);
        }
    }

    [Theory]
    [InlineData("http://fcm.googleapis.com/send/id")]
    [InlineData("https://fcm.googleapis.com:444/send/id")]
    [InlineData("https://user:password@fcm.googleapis.com/send/id")]
    [InlineData("https://fcm.googleapis.com/send/id#fragment")]
    [InlineData("https://attacker.push.apple.com/send/id")]
    [InlineData("https://169.254.169.254/latest/meta-data")]
    public async Task InvalidEndpointIsRejectedBeforeDnsOrTransport(string endpoint)
    {
        var resolver = new FakeDnsResolver(IPAddress.Parse("8.8.8.8"));
        var handlerFactory = new FakeHandlerFactory(_ => Response(HttpStatusCode.Created));
        var adapter = CreateAdapter(resolver, handlerFactory);

        var result = await SendAsync(adapter, Request(endpoint));

        Assert.Equal(WebPushDeliveryOutcome.Failed, result.Outcome);
        Assert.Equal("push.endpoint.invalid", result.FailureCode);
        Assert.Equal(0, resolver.CallCount);
        Assert.Empty(handlerFactory.CreatedEndpoints);
        Assert.Empty(handlerFactory.RequestedUris);
    }

    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("10.1.2.3")]
    [InlineData("169.254.169.254")]
    [InlineData("168.63.129.16")]
    [InlineData("100.100.100.200")]
    [InlineData("::1")]
    [InlineData("fe80::1")]
    [InlineData("fd00::1")]
    public async Task PrivateLinkLocalAndMetadataDnsAnswersAreRejectedWithoutRequests(string address)
    {
        var resolver = new FakeDnsResolver(IPAddress.Parse(address));
        var handlerFactory = new FakeHandlerFactory(_ => Response(HttpStatusCode.Created));
        var adapter = CreateAdapter(resolver, handlerFactory);

        var result = await SendAsync(adapter, Request());

        Assert.Equal(WebPushDeliveryOutcome.Failed, result.Outcome);
        Assert.Equal("push.endpoint.address_rejected", result.FailureCode);
        Assert.Equal(1, resolver.CallCount);
        Assert.Empty(handlerFactory.CreatedEndpoints);
        Assert.Empty(handlerFactory.RequestedUris);
    }

    [Fact]
    public async Task TransientDnsFailureMapsToUnknownWithoutLeakingResolverDetails()
    {
        var dnsFailure = new SocketException((int)SocketError.TryAgain);
        var resolver = new FailingDnsResolver(dnsFailure);
        var handlerFactory = new FakeHandlerFactory(_ => Response(HttpStatusCode.Created));
        var adapter = CreateAdapter(resolver, handlerFactory);

        var result = await SendAsync(adapter, Request());

        Assert.Equal(WebPushDeliveryOutcome.Unknown, result.Outcome);
        Assert.Equal("push.dns.unavailable", result.FailureCode);
        Assert.DoesNotContain(dnsFailure.Message, result.ToString(), StringComparison.Ordinal);
        Assert.Equal(1, resolver.CallCount);
        Assert.Empty(handlerFactory.CreatedEndpoints);
        Assert.Empty(handlerFactory.RequestedUris);
    }

    [Fact]
    public async Task MixedPublicAndPrivateDnsAnswersAreRejectedWithoutRequests()
    {
        var resolver = new FakeDnsResolver(IPAddress.Parse("8.8.8.8"), IPAddress.Parse("10.0.0.8"));
        var handlerFactory = new FakeHandlerFactory(_ => Response(HttpStatusCode.Created));
        var adapter = CreateAdapter(resolver, handlerFactory);

        var result = await SendAsync(adapter, Request());

        Assert.Equal("push.endpoint.address_rejected", result.FailureCode);
        Assert.Empty(handlerFactory.CreatedEndpoints);
        Assert.Empty(handlerFactory.RequestedUris);
    }

    [Fact]
    public async Task OversizedPayloadAndInvalidBrowserKeysAreRejectedBeforeDnsOrTransport()
    {
        var resolver = new FakeDnsResolver(IPAddress.Parse("8.8.8.8"));
        var handlerFactory = new FakeHandlerFactory(_ => Response(HttpStatusCode.Created));
        var adapter = CreateAdapter(resolver, handlerFactory);

        var oversizedPayload = await SendAsync(adapter, Request(payload: new string('x', PushEndpointPolicy.MaximumPayloadBytes + 1)));
        var invalidKey = await SendAsync(adapter, Request(p256dh: "not-a-key"));
        var oversizedPublicKey = await SendAsync(adapter, Request(p256dh: new string('a', PushEndpointPolicy.MaximumP256dhLength + 1)));
        var oversizedAuth = await SendAsync(adapter, Request(auth: new string('a', PushEndpointPolicy.MaximumAuthLength + 1)));
        var oversizedEndpoint = await SendAsync(adapter, Request(
            endpoint: $"https://fcm.googleapis.com/{new string('a', PushEndpointPolicy.MaximumEndpointLength)}"));

        Assert.Equal("push.payload.invalid", oversizedPayload.FailureCode);
        Assert.Equal("push.keys.invalid", invalidKey.FailureCode);
        Assert.Equal("push.keys.invalid", oversizedPublicKey.FailureCode);
        Assert.Equal("push.keys.invalid", oversizedAuth.FailureCode);
        Assert.Equal("push.endpoint.invalid", oversizedEndpoint.FailureCode);
        Assert.Equal(0, resolver.CallCount);
        Assert.Empty(handlerFactory.CreatedEndpoints);
        Assert.Empty(handlerFactory.RequestedUris);
    }

    [Fact]
    public async Task PinnedProductionHandlerDisablesRedirectsAndProxying()
    {
        var policy = new PushEndpointPolicy(new FakeDnsResolver(IPAddress.Parse("8.8.8.8")));
        var endpoint = await policy.ValidateAsync(
            "https://fcm.googleapis.com/send/id",
            p256dh,
            auth,
            12,
            TestContext.Current.CancellationToken);
        using var handler = Assert.IsType<SocketsHttpHandler>(new PinnedPushTransportHandlerFactory().Create(endpoint));

        Assert.False(handler.AllowAutoRedirect);
        Assert.False(handler.UseProxy);
        Assert.False(handler.UseCookies);
    }

    [Fact]
    public async Task ProductionConnectionCallbackUsesPinnedIpAndRejectsUnapprovedHostAndPort()
    {
        var pinnedAddress = IPAddress.Parse("8.8.8.8");
        var policy = new PushEndpointPolicy(new FakeDnsResolver(pinnedAddress));
        var endpoint = await policy.ValidateAsync(
            "https://fcm.googleapis.com/send/id",
            p256dh,
            auth,
            12,
            TestContext.Current.CancellationToken);
        var attemptedConnections = new List<(IPAddress Address, int Port)>();
        var factory = CreateTestablePinnedTransportFactory((address, port, _) =>
        {
            attemptedConnections.Add((address, port));
            return ValueTask.FromException<Stream>(new SocketException((int)SocketError.NetworkUnreachable));
        });
        using var handler = Assert.IsType<SocketsHttpHandler>(factory.Create(endpoint));
        using var client = new HttpClient(handler);

        await Assert.ThrowsAsync<HttpRequestException>(async () =>
            await client.GetAsync(endpoint.Uri, TestContext.Current.CancellationToken));

        var attemptedConnection = Assert.Single(attemptedConnections);
        Assert.Equal(endpoint.PinnedAddress, attemptedConnection.Address);
        Assert.Equal(pinnedAddress, attemptedConnection.Address);
        Assert.Equal(443, attemptedConnection.Port);

        await Assert.ThrowsAsync<HttpRequestException>(async () =>
            await client.GetAsync("https://attacker.example/send/id", TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<HttpRequestException>(async () =>
            await client.GetAsync("https://fcm.googleapis.com:444/send/id", TestContext.Current.CancellationToken));

        Assert.Single(attemptedConnections);
    }

    [Fact]
    public async Task ProductionLibNetClientSendsThroughTheValidatedHttpClient()
    {
        Assert.SkipWhen(
            OperatingSystem.IsMacOS(),
            "Lib.Net.Http.WebPush imports its SEC1 VAPID key through AppleCrypto, which fails on this macOS test runtime.");

        var resolver = new FakeDnsResolver(IPAddress.Parse("8.8.8.8"));
        var handlerFactory = new FakeHandlerFactory(_ => Response(HttpStatusCode.Created));
        var adapter = new WebPushAdapter(
            new PushEndpointPolicy(resolver),
            handlerFactory,
            requestTimeout: TimeSpan.FromSeconds(2));

        var result = await SendAsync(adapter, Request());

        Assert.Equal(WebPushDeliveryOutcome.Accepted, result.Outcome);
        Assert.Equal(HttpStatusCode.Created, result.StatusCode);
        Assert.Single(handlerFactory.CreatedEndpoints);
        Assert.Single(handlerFactory.RequestedUris);
        Assert.Equal(IPAddress.Parse("8.8.8.8"), handlerFactory.CreatedEndpoints[0].PinnedAddress);
    }

    [Fact]
    public async Task RedirectToMetadataAddressIsNotFollowed()
    {
        var resolver = new FakeDnsResolver(IPAddress.Parse("8.8.8.8"));
        var handlerFactory = new FakeHandlerFactory(_ =>
        {
            var response = Response(HttpStatusCode.Found);
            response.Headers.Location = new Uri("http://169.254.169.254/latest/meta-data");
            return response;
        });
        var adapter = CreateAdapter(resolver, handlerFactory);

        var result = await SendAsync(adapter, Request());

        Assert.Equal(WebPushDeliveryOutcome.Failed, result.Outcome);
        Assert.Equal(HttpStatusCode.Found, result.StatusCode);
        Assert.Equal("push.provider.rejected", result.FailureCode);
        Assert.Single(handlerFactory.RequestedUris);
        Assert.Equal("fcm.googleapis.com", handlerFactory.RequestedUris[0].Host);
        Assert.DoesNotContain(handlerFactory.RequestedUris, uri => uri.Host == "169.254.169.254");
    }

    [Fact]
    public async Task ProductionConnectCallbackPassesPinnedAddressWithoutRepeatingPolicyResolverLookup()
    {
        var resolver = new RebindingDnsResolver();
        var attemptedConnections = new List<(IPAddress Address, int Port)>();
        // Keep the production SocketsHttpHandler callback, but stop at its socket-connector
        // seam so this test never opens an outbound connection. It verifies the callback's
        // address/port arguments and policy resolver count, not the operating-system dialer.
        var handlerFactory = CreateTestablePinnedTransportFactory((address, port, _) =>
        {
            attemptedConnections.Add((address, port));
            return ValueTask.FromException<Stream>(new SocketException((int)SocketError.NetworkUnreachable));
        });
        var adapter = new WebPushAdapter(
            new PushEndpointPolicy(resolver),
            handlerFactory,
            requestTimeout: TimeSpan.FromSeconds(2),
            protocolClient: new FakeWebPushProtocolClient());

        var result = await SendAsync(adapter, Request());

        Assert.Equal(WebPushDeliveryOutcome.Unknown, result.Outcome);
        Assert.Equal("push.transport.error", result.FailureCode);
        Assert.Equal(1, resolver.CallCount);
        var attemptedConnection = Assert.Single(attemptedConnections);
        Assert.Equal(IPAddress.Parse("8.8.8.8"), attemptedConnection.Address);
        Assert.Equal(443, attemptedConnection.Port);
        Assert.DoesNotContain(IPAddress.Parse("169.254.169.254"), attemptedConnections.Select(item => item.Address));
    }

    [Theory]
    [InlineData(HttpStatusCode.Created, WebPushDeliveryOutcome.Accepted, null)]
    [InlineData(HttpStatusCode.NotFound, WebPushDeliveryOutcome.SubscriptionGone, null)]
    [InlineData(HttpStatusCode.Gone, WebPushDeliveryOutcome.SubscriptionGone, null)]
    [InlineData(HttpStatusCode.InternalServerError, WebPushDeliveryOutcome.Unknown, "push.provider.server_error")]
    [InlineData(HttpStatusCode.ServiceUnavailable, WebPushDeliveryOutcome.Unknown, "push.provider.server_error")]
    public async Task ProviderResponsesMapToWorkerOutcomes(
        HttpStatusCode statusCode,
        WebPushDeliveryOutcome expectedOutcome,
        string? expectedFailureCode)
    {
        var resolver = new FakeDnsResolver(IPAddress.Parse("8.8.8.8"));
        var handlerFactory = new FakeHandlerFactory(_ => Response(statusCode));
        var adapter = CreateAdapter(resolver, handlerFactory);

        var result = await SendAsync(adapter, Request());

        Assert.Equal(expectedOutcome, result.Outcome);
        Assert.Equal(statusCode, result.StatusCode);
        Assert.Equal(expectedFailureCode, result.FailureCode);
    }

    [Fact]
    public async Task RateLimitRetryAfterIsBoundedAndAdapterAttemptSendsOnce()
    {
        var resolver = new FakeDnsResolver(IPAddress.Parse("8.8.8.8"));
        var handlerFactory = new FakeHandlerFactory(_ =>
        {
            var response = Response((HttpStatusCode)429);
            response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromDays(3));
            return response;
        });
        var adapter = CreateAdapter(resolver, handlerFactory);

        var result = await SendAsync(adapter, Request());

        Assert.Equal(WebPushDeliveryOutcome.RateLimited, result.Outcome);
        Assert.Equal((HttpStatusCode)429, result.StatusCode);
        Assert.Equal(TimeSpan.FromHours(24), result.RetryAfter);
        Assert.Single(handlerFactory.RequestedUris);
    }

    [Fact]
    public async Task TimeoutIsReturnedAsSanitizedUnknownOutcome()
    {
        var resolver = new FakeDnsResolver(IPAddress.Parse("8.8.8.8"));
        var handlerFactory = new FakeHandlerFactory(
            _ => Response(HttpStatusCode.Created),
            _ => Task.FromException<HttpResponseMessage>(new TaskCanceledException("sensitive endpoint text")));
        var adapter = CreateAdapter(resolver, handlerFactory);

        var result = await SendAsync(adapter, Request());

        Assert.Equal(WebPushDeliveryOutcome.Unknown, result.Outcome);
        Assert.Equal("push.transport.timeout", result.FailureCode);
        Assert.DoesNotContain("sensitive endpoint", result.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ProviderBodyAndEndpointAreNotReturnedInDiagnostics()
    {
        const string secretMarker = "body-must-not-escape";
        const string endpoint = "https://fcm.googleapis.com/send/private-endpoint-token";
        var resolver = new FakeDnsResolver(IPAddress.Parse("8.8.8.8"));
        var handlerFactory = new FakeHandlerFactory(_ => new HttpResponseMessage(HttpStatusCode.BadRequest)
        {
            Content = new StringContent(secretMarker)
        });
        var adapter = CreateAdapter(resolver, handlerFactory);

        var result = await SendAsync(adapter, Request(endpoint));

        Assert.Equal(WebPushDeliveryOutcome.Failed, result.Outcome);
        Assert.Equal("push.provider.rejected", result.FailureCode);
        Assert.DoesNotContain(secretMarker, result.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("private-endpoint-token", result.ToString(), StringComparison.Ordinal);
    }

    private static WebPushAdapter CreateAdapter(IPushEndpointDnsResolver resolver, FakeHandlerFactory handlerFactory) =>
        new(
            new PushEndpointPolicy(resolver),
            handlerFactory,
            requestTimeout: TimeSpan.FromSeconds(2),
            protocolClient: new FakeWebPushProtocolClient());

    private static Task<WebPushDeliveryResult> SendAsync(WebPushAdapter adapter, WebPushSendRequest request) =>
        adapter.SendAsync(request, TestContext.Current.CancellationToken);

    private static PinnedPushTransportHandlerFactory CreateTestablePinnedTransportFactory(
        Func<IPAddress, int, CancellationToken, ValueTask<Stream>> connectAsync)
    {
        var constructor = typeof(PinnedPushTransportHandlerFactory).GetConstructor(
            BindingFlags.Instance | BindingFlags.NonPublic,
            binder: null,
            [typeof(Func<IPAddress, int, CancellationToken, ValueTask<Stream>>)],
            modifiers: null);

        Assert.NotNull(constructor);
        return Assert.IsType<PinnedPushTransportHandlerFactory>(constructor.Invoke([connectAsync]));
    }

    private static WebPushSendRequest Request(
        string endpoint = "https://fcm.googleapis.com/send/test-subscription",
        string? p256dh = null,
        string? auth = null,
        string payload = "{\"notificationId\":\"opaque-id\"}") =>
        new(endpoint, p256dh ?? WebPushTransportTests.p256dh, auth ?? WebPushTransportTests.auth, payload, vapidCredentials);

    private static HttpResponseMessage Response(HttpStatusCode statusCode) => new(statusCode)
    {
        Content = new StringContent("provider response")
    };

    private sealed class FakeWebPushProtocolClient : IWebPushProtocolClient
    {
        public async Task SendAsync(
            HttpClient httpClient,
            ValidatedPushEndpoint endpoint,
            WebPushSendRequest request,
            int timeToLiveSeconds,
            CancellationToken cancellationToken)
        {
            using var message = new HttpRequestMessage(HttpMethod.Post, endpoint.Uri)
            {
                Content = new ByteArrayContent(Encoding.UTF8.GetBytes(request.Payload))
            };
            message.Headers.TryAddWithoutValidation("TTL", timeToLiveSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture));

            using var response = await httpClient.SendAsync(message, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                throw new WebPushProviderException(response.StatusCode, response.Headers.RetryAfter);
            }
        }
    }

    private static WebPushVapidCredentials CreateVapidCredentials()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var parameters = key.ExportParameters(includePrivateParameters: true);
        var publicKey = new byte[65];
        publicKey[0] = 0x04;
        parameters.Q.X!.CopyTo(publicKey, 1);
        parameters.Q.Y!.CopyTo(publicKey, 33);
        return new WebPushVapidCredentials(
            ToBase64Url(publicKey),
            ToBase64Url(parameters.D!),
            "mailto:push-tests@example.test");
    }

    private static string CreateP256dh()
    {
        using var key = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        var parameters = key.ExportParameters(includePrivateParameters: false);
        var publicKey = new byte[65];
        publicKey[0] = 0x04;
        parameters.Q.X!.CopyTo(publicKey, 1);
        parameters.Q.Y!.CopyTo(publicKey, 33);
        return ToBase64Url(publicKey);
    }

    private static string ToBase64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private sealed class FakeDnsResolver(params IPAddress[] addresses) : IPushEndpointDnsResolver
    {
        public int CallCount { get; private set; }

        public Task<IReadOnlyList<IPAddress>> ResolveAsync(string host, CancellationToken cancellationToken)
        {
            CallCount++;
            return Task.FromResult<IReadOnlyList<IPAddress>>(addresses);
        }
    }

    private sealed class FailingDnsResolver(Exception exception) : IPushEndpointDnsResolver
    {
        public int CallCount { get; private set; }

        public Task<IReadOnlyList<IPAddress>> ResolveAsync(string host, CancellationToken cancellationToken)
        {
            CallCount++;
            return Task.FromException<IReadOnlyList<IPAddress>>(exception);
        }
    }

    private sealed class RebindingDnsResolver : IPushEndpointDnsResolver
    {
        public int CallCount { get; private set; }

        public Task<IReadOnlyList<IPAddress>> ResolveAsync(string host, CancellationToken cancellationToken)
        {
            CallCount++;
            IReadOnlyList<IPAddress> addresses = CallCount == 1
                ? [IPAddress.Parse("8.8.8.8")]
                : [IPAddress.Parse("169.254.169.254")];
            return Task.FromResult(addresses);
        }
    }

    private sealed class FakeHandlerFactory(
        Func<HttpRequestMessage, HttpResponseMessage> responseFactory,
        Func<HttpRequestMessage, Task<HttpResponseMessage>>? asyncResponseFactory = null)
        : IWebPushTransportHandlerFactory
    {
        public List<ValidatedPushEndpoint> CreatedEndpoints { get; } = [];

        public List<Uri> RequestedUris { get; } = [];

        public HttpMessageHandler Create(ValidatedPushEndpoint endpoint)
        {
            CreatedEndpoints.Add(endpoint);
            return new FakeHandler(this, responseFactory, asyncResponseFactory);
        }

        private sealed class FakeHandler(
            FakeHandlerFactory owner,
            Func<HttpRequestMessage, HttpResponseMessage> responseFactory,
            Func<HttpRequestMessage, Task<HttpResponseMessage>>? asyncResponseFactory)
            : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(
                HttpRequestMessage request,
                CancellationToken cancellationToken)
            {
                if (request.RequestUri is not null)
                {
                    owner.RequestedUris.Add(request.RequestUri);
                }

                return asyncResponseFactory is null
                    ? Task.FromResult(responseFactory(request))
                    : asyncResponseFactory(request);
            }
        }
    }
}
