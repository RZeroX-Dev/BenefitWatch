using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using BenefitWatch.Domain;
using BenefitWatch.Infrastructure;

namespace BenefitWatch.Services;

/// <summary>
/// Thin wrapper over the MyMSD web endpoints. These endpoints are undocumented (they are what the
/// website itself calls), so they can change without notice. One instance = one login session.
/// </summary>
internal sealed class MyMsdClient : IDisposable
{
    private static readonly Uri BaseUri = new("https://my.msd.govt.nz");
    private const int MaxGetAttempts = 3;

    // The version comes from <Version> in BenefitWatch.csproj (or -p:Version when publishing a release).
    private static readonly string UserAgent = $"BenefitWatch/{AppInfo.Version}";

    private const string LoginRejectedAdvice =
        "Check your client number, date of birth and PIN by running `BenefitWatch --setup`. Repeated wrong PINs can lock your account, so don't keep retrying.";

    private readonly CookieContainer _cookies;
    private readonly HttpClient _http;
    private readonly ILogger<MyMsdClient> _logger;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;

    /// <param name="verifiedDeviceCookie">The saved device cookie, if any.</param>
    /// <param name="logger">Where events are logged.</param>
    /// <param name="handler">
    /// How requests are sent. Normally null (a real connection with cookie handling). Tests pass a fake
    /// so that nothing touches the network.
    /// </param>
    /// <param name="delay">How to wait between retries. Normally null (a real delay); tests pass one that returns at once.</param>
    /// <param name="cookies">
    /// The cookie jar. Normally null (a new one). It is only connected to the requests when no
    /// <paramref name="handler"/> is given, so a test that passes both plays the part of the server's Set-Cookie itself.
    /// </param>
    public MyMsdClient(
        string? verifiedDeviceCookie,
        ILogger<MyMsdClient> logger,
        HttpMessageHandler? handler = null,
        Func<TimeSpan, CancellationToken, Task>? delay = null,
        CookieContainer? cookies = null)
    {
        _logger = logger;
        _delay = delay ?? Task.Delay;
        _cookies = cookies ?? new CookieContainer();
        _http = new HttpClient(handler ?? new HttpClientHandler { CookieContainer = _cookies, UseCookies = true })
        {
            Timeout = TimeSpan.FromSeconds(30),
        };
        _http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", UserAgent);
        _http.DefaultRequestHeaders.TryAddWithoutValidation("Accept-Language", "en-US,en;q=0.5");

        if (!string.IsNullOrEmpty(verifiedDeviceCookie))
        {
            _cookies.Add(
                BaseUri,
                new Cookie("verifiedDeviceCookie", verifiedDeviceCookie, "/", BaseUri.Host) { Secure = true, HttpOnly = true });
        }

        if (_logger.IsEnabled(LogLevel.Trace))
        {
            _logger.LogTrace("New session. Saved device cookie: {HasDeviceCookie}.", !string.IsNullOrEmpty(verifiedDeviceCookie));
        }
    }

    /// <summary>The device cookie as the server currently has it (it may be issued or rotated during a run).</summary>
    public string? VerifiedDeviceCookie =>
        _cookies.GetCookies(BaseUri).Cast<Cookie>().FirstOrDefault(cookie => cookie.Name == "verifiedDeviceCookie")?.Value;

    /// <summary>The JSON body of the login POST. <paramref name="dateOfBirth"/> must already be yyyy-MM-dd.</summary>
    internal static object LoginBody(string clientNumber, string dateOfBirth, string pin) =>
        new { clientNumber, dateOfBirth, pin, rememberMe = "false", csrfToken = (string?)null };

    /// <param name="dateOfBirth">In the format the website sends: yyyy-MM-dd (see <see cref="BirthDate"/>).</param>
    public async Task LoginAsync(string clientNumber, string dateOfBirth, string pin, CancellationToken cancellationToken)
    {
        using var request = Build(HttpMethod.Post, "/session/login/pin", LoginBody(clientNumber, dateOfBirth, pin), browserStyle: true);
        var (status, responseBody) = await SendAsync(request, cancellationToken).ConfigureAwait(false);

        if (status is HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized
            or HttpStatusCode.Forbidden or HttpStatusCode.UnprocessableEntity)
        {
            var errorCode = ErrorCode(responseBody);
            var errorSuffix = errorCode is null ? "" : $", {errorCode}";
            throw new MyMsdAuthException($"MyMSD rejected the login (HTTP {(int)status}{errorSuffix}). {LoginRejectedAdvice}");
        }

        EnsureSuccess("Login", status, responseBody);
        _logger.LogInformation("Signed in.");
    }

    /// <summary>Returns the CSRF token needed for device verification (null if the response had none).</summary>
    public async Task<string?> GetCsrfTokenAsync(CancellationToken cancellationToken)
    {
        using var request = Build(HttpMethod.Get, "/rest/session", null, browserStyle: true);
        var (status, responseBody) = await SendAsync(request, cancellationToken).ConfigureAwait(false);
        EnsureSuccess("Session lookup", status, responseBody);
        var csrfToken = SafeJson.AsString(SafeJson.Property(SafeJson.TryParse(responseBody), "csrfToken"));
        if (csrfToken is null)
        {
            _logger.LogDebug("The session response had no CSRF token.");
        }

        return csrfToken;
    }

    /// <summary>Asks MyMSD to send a verification code. Returns the token to pass back with the code.</summary>
    public async Task<string> SendDeviceCodeAsync(string csrfToken, CancellationToken cancellationToken)
    {
        var requestBody = new { verifyUsing = "", token = "", rememberDevice = true, csrfToken };
        using var request = Build(HttpMethod.Post, "/rest/logon/verifydevice/send-code", requestBody, browserStyle: true);
        var (status, responseBody) = await SendAsync(request, cancellationToken).ConfigureAwait(false);
        EnsureSuccess("Sending the verification code", status, responseBody);

        return SafeJson.AsString(SafeJson.Property(SafeJson.TryParse(responseBody), "token"))
            ?? throw new MyMsdApiException("MyMSD did not return a verification token.");
    }

    /// <summary>True if the code was accepted, false if it was wrong. Anything else throws.</summary>
    public async Task<bool> VerifyDeviceCodeAsync(string csrfToken, string token, string code, CancellationToken cancellationToken)
    {
        var requestBody = new { code, token, rememberDevice = true, csrfToken };
        using var request = Build(HttpMethod.Post, "/rest/logon/verifydevice/verify-code", requestBody, browserStyle: true);
        var (status, responseBody) = await SendAsync(request, cancellationToken).ConfigureAwait(false);

        if ((int)status is >= 200 and < 300)
        {
            return true;
        }

        if (status == HttpStatusCode.BadRequest && ErrorCode(responseBody) == "err.invalid_code")
        {
            _logger.LogDebug("MyMSD said the verification code is wrong.");
            return false;
        }

        EnsureSuccess("Verifying the code", status, responseBody);
        return false;
    }

    /// <summary>GET a data endpoint (retries network errors and 5xx a couple of times).</summary>
    public async Task<JsonNode?> GetDataAsync(string path, CancellationToken cancellationToken)
    {
        var (status, responseBody) = await GetWithRetryAsync(path, cancellationToken).ConfigureAwait(false);

        if (status == HttpStatusCode.Forbidden)
        {
            _logger.LogDebug("GET {Path} was forbidden (HTTP 403), so this device needs verifying.", path);
            throw new DeviceNotVerifiedException();
        }

        if (status == HttpStatusCode.Unauthorized)
        {
            throw new MyMsdAuthException("MyMSD said the session is not signed in (HTTP 401).");
        }

        EnsureSuccess($"Request to {path}", status, responseBody);

        return SafeJson.TryParse(responseBody)
            ?? throw new MyMsdApiException($"MyMSD returned a response that is not JSON for {path}. The website may have changed.");
    }

    public void Dispose() => _http.Dispose();

    private async Task<(HttpStatusCode Status, string Body)> GetWithRetryAsync(string path, CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                using var request = Build(HttpMethod.Get, path, null, browserStyle: false);
                var result = await SendAsync(request, cancellationToken).ConfigureAwait(false);
                if ((int)result.Status >= 500 && attempt < MaxGetAttempts)
                {
                    _logger.LogWarning("GET {Path} returned HTTP {StatusCode}; retrying (attempt {Attempt} of {MaxAttempts}).", path, (int)result.Status, attempt + 1, MaxGetAttempts);
                    await WaitBeforeRetryAsync(attempt, cancellationToken).ConfigureAwait(false);
                    continue;
                }

                if ((int)result.Status >= 500)
                {
                    _logger.LogDebug("GET {Path} is still failing after {MaxAttempts} attempts, so it is not tried again.", path, MaxGetAttempts);
                }

                return result;
            }
            catch (Exception ex) when (attempt < MaxGetAttempts
                && !cancellationToken.IsCancellationRequested
                && (ex is HttpRequestException or TaskCanceledException))
            {
                _logger.LogWarning(ex, "GET {Path} failed; retrying (attempt {Attempt} of {MaxAttempts}).", path, attempt + 1, MaxGetAttempts);
                await WaitBeforeRetryAsync(attempt, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private Task WaitBeforeRetryAsync(int attempt, CancellationToken cancellationToken)
    {
        var wait = TimeSpan.FromSeconds(attempt * 2);
        if (_logger.IsEnabled(LogLevel.Trace))
        {
            _logger.LogTrace("Waiting {Seconds} s before trying again.", wait.TotalSeconds);
        }

        return _delay(wait, cancellationToken);
    }

    /// <summary>
    /// browserStyle = the headers the website sends on its login/session calls; otherwise the
    /// leaner headers the website's data calls use.
    /// </summary>
    private static HttpRequestMessage Build(HttpMethod method, string path, object? body, bool browserStyle)
    {
        var request = new HttpRequestMessage(method, new Uri(BaseUri, path));
        if (browserStyle)
        {
            request.Headers.TryAddWithoutValidation("Accept", "*/*");
            request.Headers.TryAddWithoutValidation("Referer", "https://my.msd.govt.nz/login");
            request.Headers.TryAddWithoutValidation("X-Requested-With", "XMLHttpRequest");
            request.Headers.TryAddWithoutValidation("Origin", "https://my.msd.govt.nz");
        }
        else
        {
            request.Headers.TryAddWithoutValidation("Accept", "application/json, text/plain, */*");
            request.Headers.TryAddWithoutValidation("Referer", "https://my.msd.govt.nz/");
        }

        if (body is not null)
        {
            request.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
        }

        return request;
    }

    private async Task<(HttpStatusCode Status, string Body)> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var path = request.RequestUri!.AbsolutePath;
        var stopwatch = Stopwatch.StartNew();
        if (_logger.IsEnabled(LogLevel.Trace))
        {
            _logger.LogTrace("Sending {Method} {Path}", request.Method, path);
        }

        try
        {
            using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
            var responseBody = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);

            // Headers and what was sent are never logged. The response itself is only logged at debug level.
            if (_logger.IsEnabled(LogLevel.Information))
            {
                _logger.LogInformation("{Method} {Path} -> {StatusCode} in {ElapsedMilliseconds} ms", request.Method, path, (int)response.StatusCode, stopwatch.ElapsedMilliseconds);
            }

            if (_logger.IsEnabled(LogLevel.Trace))
            {
                _logger.LogTrace("{Method} {Path} returned {Length} characters.", request.Method, path, responseBody.Length);
            }

            if (_logger.IsEnabled(LogLevel.Debug))
            {
                _logger.LogDebug("{Method} {Path} response: {Body}", request.Method, path, HideTokens(responseBody));
            }

            return (response.StatusCode, responseBody);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            if (_logger.IsEnabled(LogLevel.Debug))
            {
                _logger.LogDebug(ex, "{Method} {Path} failed after {ElapsedMilliseconds} ms", request.Method, path, stopwatch.ElapsedMilliseconds);
            }

            throw;
        }
    }

    /// <summary>The response as it goes into the log: a token could be used to act as you, so any in it are hidden.</summary>
    private static string HideTokens(string responseBody)
    {
        var json = SafeJson.TryParse(responseBody);
        return HideTokens(json) ? json!.ToJsonString() : responseBody;
    }

    /// <summary>Replaces the value of every property with "token" in its name. True if there was one.</summary>
    private static bool HideTokens(JsonNode? node)
    {
        var hidden = false;
        if (node is JsonObject jsonObject)
        {
            foreach (var name in jsonObject.Select(property => property.Key).ToList())
            {
                if (name.Contains("token", StringComparison.OrdinalIgnoreCase))
                {
                    jsonObject[name] = "(hidden)";
                    hidden = true;
                }
                else
                {
                    hidden |= HideTokens(jsonObject[name]);
                }
            }
        }
        else if (node is JsonArray array)
        {
            foreach (var item in array)
            {
                hidden |= HideTokens(item);
            }
        }

        return hidden;
    }

    private static string? ErrorCode(string responseBody) =>
        SafeJson.AsString(SafeJson.Property(SafeJson.Property(SafeJson.TryParse(responseBody), "error"), "code"));

    /// <summary>Does nothing for a 2xx answer; otherwise throws an error that names the <paramref name="operation"/> that failed.</summary>
    /// <param name="operation">What was being attempted, worded to fit before "failed", e.g. "Login" or "Request to /rest/client".</param>
    private static void EnsureSuccess(string operation, HttpStatusCode statusCode, string responseBody)
    {
        if ((int)statusCode is >= 200 and < 300)
        {
            return;
        }

        if (statusCode == HttpStatusCode.TooManyRequests)
        {
            throw new MyMsdApiException($"{operation} was refused because MyMSD is rate limiting requests. Try again later.");
        }

        var errorCode = ErrorCode(responseBody);
        var errorSuffix = errorCode is null ? "" : $" ({errorCode})";
        throw new MyMsdApiException($"{operation} failed: HTTP {(int)statusCode} {statusCode}{errorSuffix}.");
    }
}