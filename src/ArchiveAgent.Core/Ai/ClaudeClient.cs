using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Polly;
using Polly.Retry;

namespace ArchiveAgent.Core.Ai;

public class ClaudeOptions
{
    public string ApiKey { get; set; } = string.Empty;          // set via user-secrets: "Claude:ApiKey"
    public string Model { get; set; } = "claude-sonnet-5-6";    // claude-haiku-5-5 is cheaper for classification
    public string? Effort { get; set; } = "low";                // clear it for models without effort support (e.g. claude-haiku-4-5)
    public string BaseUrl { get; set; } = "https://api.anthropic.com/v1/messages";
    public int MaxTokens { get; set; } = 4096;           // thinking counts toward this limit
}

/// <summary>Thin async client over the Anthropic Messages API with retry/backoff.</summary>
public class ClaudeClient : IClaudeClient
{
    private readonly HttpClient _http;
    private readonly ClaudeOptions _opt;
    private readonly ILogger<ClaudeClient> _log;
    private readonly AsyncRetryPolicy<HttpResponseMessage> _retry;

    public ClaudeClient(HttpClient http, IOptions<ClaudeOptions> opt, ILogger<ClaudeClient> log)
    {
        _http = http;
        _opt = opt.Value;
        _log = log;
        _retry = Policy<HttpResponseMessage>
            .Handle<HttpRequestException>() // connection-level failure, no status code
            .OrResult(r => (int)r.StatusCode == 429 || (int)r.StatusCode >= 500)
            .WaitAndRetryAsync(3, attempt => TimeSpan.FromSeconds(Math.Pow(2, attempt)));
    }

    public async Task<ClaudeResponse> CompleteAsync(string system, string userMessage, CancellationToken ct = default)
    {
        // No temperature: current Claude models reject it with a 400.
        var body = new Dictionary<string, object>
        {
            ["model"] = _opt.Model,
            ["max_tokens"] = _opt.MaxTokens,
            ["system"] = system,
            ["messages"] = new[] { new { role = "user", content = userMessage } }
        };
        if (!string.IsNullOrWhiteSpace(_opt.Effort))
            body["output_config"] = new { effort = _opt.Effort };

        var resp = await _retry.ExecuteAsync(async () =>
        {
            var req = new HttpRequestMessage(HttpMethod.Post, _opt.BaseUrl) { Content = JsonContent.Create(body) };
            req.Headers.Add("x-api-key", _opt.ApiKey);
            req.Headers.Add("anthropic-version", "2023-06-01");
            return await _http.SendAsync(req, ct);
        });

        resp.EnsureSuccessStatusCode();

        using var stream = await resp.Content.ReadAsStreamAsync(ct);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
        var root = doc.RootElement;

        // The first block can be thinking, and a refusal or a max_tokens stop may carry no text at all.
        // Empty text falls through to the classifier's review fallback.
        var text = string.Concat(root.GetProperty("content").EnumerateArray()
            .Where(b => b.GetProperty("type").GetString() == "text")
            .Select(b => b.GetProperty("text").GetString()));
        if (text.Length == 0)
            _log.LogWarning("Claude returned no text (stop_reason: {StopReason})",
                root.TryGetProperty("stop_reason", out var stop) ? stop.GetString() : null);

        var usage = root.GetProperty("usage");
        return new ClaudeResponse(text, usage.GetProperty("input_tokens").GetInt32(), usage.GetProperty("output_tokens").GetInt32());
    }
}
