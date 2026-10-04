using RedeNerd.Application.Providers;

namespace RedeNerd.Infrastructure.Providers.Http;

/// <summary>
/// Paces every request to a provider and reports what the provider says about its own
/// allowance.
///
/// Placed in the pipeline rather than in each adapter so that a provider added later
/// cannot forget it: a missing rate limiter is invisible in a code review and visible
/// only as a 403 or an account ban, weeks later, in production.
///
/// The 429 path is the important part. The exception raised carries the provider's own
/// <c>Retry-After</c>, and the pause is recorded on the bucket, so the *next* request
/// to that provider waits instead of arriving during the window the provider just
/// closed. The executor deliberately does not retry a 429, so this handler is the only
/// thing standing between a rate limit and a retry storm.
/// </summary>
public sealed class ProviderRateLimitHandler(
    string providerId,
    IProviderRateLimiter limiter) : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        await limiter.WaitForSlotAsync(providerId, cancellationToken).ConfigureAwait(false);

        var response = await base.SendAsync(request, cancellationToken).ConfigureAwait(false);

        if (response.StatusCode == System.Net.HttpStatusCode.TooManyRequests)
        {
            limiter.OnThrottled(providerId, ProviderHttp.ReadRetryAfter(response) ?? TimeSpan.FromSeconds(5));
        }
        else if (response.IsSuccessStatusCode)
        {
            ObserveQuota(limiter, providerId, response);
        }

        return response;
    }

    private static void ObserveQuota(IProviderRateLimiter limiter, string providerId, HttpResponseMessage response)
    {
        if (!response.Headers.TryGetValues("x-ratelimit-remaining", out var remainingValues))
        {
            return;
        }

        foreach (var value in remainingValues)
        {
            if (!int.TryParse(value, out var remaining))
            {
                continue;
            }

            TimeSpan? reset = null;
            if (response.Headers.TryGetValues("x-ratelimit-reset", out var resetValues))
            {
                foreach (var candidate in resetValues)
                {
                    if (int.TryParse(candidate, out var seconds))
                    {
                        reset = TimeSpan.FromSeconds(seconds);
                    }
                }
            }

            limiter.OnQuotaObserved(providerId, remaining, reset);
            return;
        }
    }
}
