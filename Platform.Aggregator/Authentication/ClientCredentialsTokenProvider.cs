using System.Net;
using System.Net.Http.Headers;
using System.Text.Json.Serialization;

namespace Platform.Aggregator.Authentication;

public sealed class ClientCredentialsTokenProvider(
    IHttpClientFactory httpClientFactory,
    IConfiguration configuration) : IDisposable
{
    private readonly string _tokenEndpoint = BuildTokenEndpoint(configuration);
    private readonly string _clientId = configuration["Authentication:IdentityServer:ClientId"] ?? "aggregator_service";
    private readonly string _clientSecret = configuration["Authentication:IdentityServer:ClientSecret"]
        ?? throw new InvalidOperationException("Authentication:IdentityServer:ClientSecret is not configured for Aggregator.");
    private readonly string _scope = configuration["Authentication:IdentityServer:Scopes"]
        ?? "orders.read products.read reviews.read";
    private readonly SemaphoreSlim _refreshLock = new(1, 1);
    private TokenSnapshot? _snapshot;

    public async Task<string> GetTokenAsync(CancellationToken cancellationToken)
    {
        var current = Volatile.Read(ref _snapshot);
        if (IsValid(current))
        {
            return current!.AccessToken;
        }

        await _refreshLock.WaitAsync(cancellationToken);
        try
        {
            current = Volatile.Read(ref _snapshot);
            if (IsValid(current))
            {
                return current!.AccessToken;
            }

            using var fetchCts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            using var content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "client_credentials",
                ["client_id"] = _clientId,
                ["client_secret"] = _clientSecret,
                ["scope"] = _scope
            });

            var client = httpClientFactory.CreateClient("identity-server-token");
            using var response = await client.PostAsync(_tokenEndpoint, content, fetchCts.Token);

            if (!response.IsSuccessStatusCode)
            {
                throw new HttpRequestException(
                    $"IdentityServer token request failed with {(int)response.StatusCode} ({response.StatusCode}).",
                    null,
                    response.StatusCode);
            }

            var token = await response.Content.ReadFromJsonAsync<TokenResponse>(cancellationToken: fetchCts.Token)
                ?? throw new InvalidOperationException("IdentityServer returned an empty token response.");
            if (string.IsNullOrWhiteSpace(token.AccessToken) || token.ExpiresIn <= 0)
            {
                throw new InvalidOperationException("IdentityServer returned an invalid token response.");
            }

            var updated = new TokenSnapshot(
                token.AccessToken,
                DateTimeOffset.UtcNow.AddSeconds(Math.Max(1, token.ExpiresIn - 30)));
            Volatile.Write(ref _snapshot, updated);
            return updated.AccessToken;
        }
        finally
        {
            _refreshLock.Release();
        }
    }

    public void InvalidateToken(string? rejectedToken = null)
    {
        var current = Volatile.Read(ref _snapshot);
        if (current is not null && (rejectedToken is null || string.Equals(current.AccessToken, rejectedToken, StringComparison.Ordinal)))
        {
            Interlocked.CompareExchange(ref _snapshot, null, current);
        }
    }

    public void Dispose() => _refreshLock.Dispose();

    private static bool IsValid(TokenSnapshot? snapshot)
        => snapshot is not null && DateTimeOffset.UtcNow < snapshot.ExpiresAt;

    private static string BuildTokenEndpoint(IConfiguration configuration)
    {
        var authority = configuration["Authentication:IdentityServer:Authority"]
            ?? throw new InvalidOperationException("Authentication:IdentityServer:Authority is not configured for Aggregator.");
        return $"{authority.TrimEnd('/')}/connect/token";
    }

    private sealed record TokenSnapshot(string AccessToken, DateTimeOffset ExpiresAt);

    private sealed record TokenResponse(
        [property: JsonPropertyName("access_token")] string AccessToken,
        [property: JsonPropertyName("expires_in")] int ExpiresIn);
}

public sealed class ClientCredentialsBearerHandler(ClientCredentialsTokenProvider tokenProvider)
    : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        var token = await tokenProvider.GetTokenAsync(cancellationToken);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var response = await base.SendAsync(request, cancellationToken);
        if (response.StatusCode == HttpStatusCode.Unauthorized)
        {
            tokenProvider.InvalidateToken(token);
            if (request.Content is null)
            {
                response.Dispose();
                var refreshed = await tokenProvider.GetTokenAsync(cancellationToken);
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", refreshed);
                return await base.SendAsync(request, cancellationToken);
            }
        }

        return response;
    }
}
