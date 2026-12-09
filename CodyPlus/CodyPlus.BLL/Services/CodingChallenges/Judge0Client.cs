using System.Net.Http.Json;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Diagnostics;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace CodyPlus.BLL.Services.CodingChallenges;

public sealed class Judge0Client : IJudge0Client
{
    private const int MaximumProviderResponseBytes = 65536;
    private readonly HttpClient _httpClient;
    private readonly Judge0Options _options;
    private readonly ILogger<Judge0Client> _logger;

    public Judge0Client(HttpClient httpClient, IOptions<Judge0Options> options, ILogger<Judge0Client> logger)
    {
        _httpClient = httpClient;
        _options = options.Value;
        _logger = logger;
    }

    public async Task<Judge0ExecutionResult> ExecuteAsync(string sourceCode, string? stdin,
        CancellationToken cancellationToken)
    {
        var elapsed = Stopwatch.StartNew();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(_options.RequestTimeoutSeconds));
        var phase = "submission";
        try
        {
            var submission = new Judge0Submission
            {
                SourceCode = Convert.ToBase64String(Encoding.UTF8.GetBytes(sourceCode)),
                Stdin = stdin == null ? null : Convert.ToBase64String(Encoding.UTF8.GetBytes(stdin)),
                LanguageId = _options.LanguageId,
                CpuTimeLimit = _options.CpuTimeLimitSeconds,
                CpuExtraTime = _options.CpuExtraTimeSeconds,
                MemoryLimit = _options.MemoryLimitKb
            };
            using var createRequest = new HttpRequestMessage(HttpMethod.Post,
                "submissions?base64_encoded=true&wait=false")
            {
                Content = JsonContent.Create(submission)
            };
            AddApiKey(createRequest);
            using var createResponse = await _httpClient.SendAsync(createRequest,
                HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            if (!createResponse.IsSuccessStatusCode)
            {
                LogHttpFailure(phase, createResponse.StatusCode);
                throw new CodingChallengeProviderException("Judge0");
            }

            var created = await ReadJsonAsync<SubmissionResponse>(createResponse, phase, timeout.Token);
            if (string.IsNullOrWhiteSpace(created.Token))
            {
                LogResponseParsingFailure(phase, "missing_submission_token");
                throw new CodingChallengeProviderException("Judge0");
            }

            phase = "polling";
            var pollDelayMilliseconds = Math.Clamp(_options.PollIntervalMilliseconds, 1, 2000);
            int? lastStatusId = null;
            for (var attempt = 0; attempt < _options.MaxPollAttempts; attempt++)
            {
                timeout.Token.ThrowIfCancellationRequested();
                var remaining = TimeSpan.FromSeconds(_options.RequestTimeoutSeconds) - elapsed.Elapsed;
                if (remaining <= TimeSpan.Zero)
                {
                    throw new OperationCanceledException(timeout.Token);
                }
                var delay = TimeSpan.FromMilliseconds(Math.Min(pollDelayMilliseconds, remaining.TotalMilliseconds));
                await Task.Delay(delay, timeout.Token);
                timeout.Token.ThrowIfCancellationRequested();
                var query = "submissions/" + Uri.EscapeDataString(created.Token)
                    + "?base64_encoded=true&fields=stdout,stderr,compile_output,status,time,memory";
                using var pollRequest = new HttpRequestMessage(HttpMethod.Get, query);
                AddApiKey(pollRequest);
                using var pollResponse = await _httpClient.SendAsync(pollRequest,
                    HttpCompletionOption.ResponseHeadersRead, timeout.Token);
                if (!pollResponse.IsSuccessStatusCode)
                {
                    LogHttpFailure(phase, pollResponse.StatusCode);
                    throw new CodingChallengeProviderException("Judge0");
                }

                var result = await ReadJsonAsync<SubmissionResponse>(pollResponse, phase, timeout.Token);
                lastStatusId = result.Status?.Id;
                _logger.LogDebug(
                    "Judge0 polling attempt {Attempt}/{MaxAttempts} returned status ID {StatusId} after {ElapsedMilliseconds} ms.",
                    attempt + 1, _options.MaxPollAttempts, lastStatusId, elapsed.ElapsedMilliseconds);

                if (lastStatusId is 1 or 2)
                {
                    pollDelayMilliseconds = Math.Min(pollDelayMilliseconds * 2, 2000);
                    continue;
                }

                if (lastStatusId is >= 3 and <= 14)
                {
                    if (lastStatusId == 13)
                    {
                        _logger.LogWarning("Judge0 returned an internal execution error during {Phase}.", phase);
                    }
                    return MapResult(result);
                }

                _logger.LogWarning(
                    "Judge0 returned an unknown or missing status ID during {Phase} after polling attempt {Attempt}.",
                    phase, attempt + 1);
                return new Judge0ExecutionResult(Judge0ExecutionStatus.ProviderError);
            }

            _logger.LogWarning(
                "Judge0 polling exhausted during {Phase} after {AttemptCount} attempts; last status ID was {LastStatusId} after {ElapsedMilliseconds} ms.",
                phase, _options.MaxPollAttempts, lastStatusId, elapsed.ElapsedMilliseconds);
            throw new CodingChallengeProviderException("Judge0");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning("Judge0 request timed out during {Phase}.", phase);
            throw new CodingChallengeProviderException("Judge0");
        }
        catch (HttpRequestException)
        {
            _logger.LogWarning("Judge0 transport failure during {Phase}.", phase);
            throw new CodingChallengeProviderException("Judge0");
        }
        catch (JsonException)
        {
            LogResponseParsingFailure(phase, "invalid_json");
            throw new CodingChallengeProviderException("Judge0");
        }
        catch (FormatException)
        {
            LogResponseParsingFailure(phase, "invalid_encoded_output");
            throw new CodingChallengeProviderException("Judge0");
        }
    }

    private void LogHttpFailure(string phase, HttpStatusCode statusCode)
    {
        _logger.LogWarning("Judge0 request failed during {Phase} with HTTP status {StatusCode}.", phase,
            (int)statusCode);
    }

    private void LogResponseParsingFailure(string phase, string reason)
    {
        _logger.LogWarning("Judge0 response parsing failed during {Phase} (reason: {Reason}).", phase, reason);
    }

    private void AddApiKey(HttpRequestMessage request)
    {
        if (!string.IsNullOrWhiteSpace(_options.ApiKey))
        {
            request.Headers.TryAddWithoutValidation(_options.ApiKeyHeaderName, _options.ApiKey);
        }
    }

    private async Task<T> ReadJsonAsync<T>(HttpResponseMessage response, string phase,
        CancellationToken cancellationToken)
    {
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var buffer = new MemoryStream();
        var chunk = new byte[4096];
        while (true)
        {
            var read = await stream.ReadAsync(chunk, cancellationToken);
            if (read == 0)
            {
                break;
            }
            if (buffer.Length + read > MaximumProviderResponseBytes)
            {
                LogResponseParsingFailure(phase, "response_too_large");
                throw new CodingChallengeProviderException("Judge0");
            }
            await buffer.WriteAsync(chunk.AsMemory(0, read), cancellationToken);
        }
        buffer.Position = 0;
        var result = await JsonSerializer.DeserializeAsync<T>(buffer, cancellationToken: cancellationToken);
        if (result == null)
        {
            LogResponseParsingFailure(phase, "empty_json_result");
            throw new CodingChallengeProviderException("Judge0");
        }
        return result;
    }

    private Judge0ExecutionResult MapResult(SubmissionResponse result)
    {
        var status = result.Status?.Id switch
        {
            3 => Judge0ExecutionStatus.Accepted,
            4 => Judge0ExecutionStatus.WrongAnswer,
            5 => Judge0ExecutionStatus.TimeLimitExceeded,
            6 => Judge0ExecutionStatus.CompilationError,
            7 or 8 or 9 or 10 or 11 or 12 or 14 => Judge0ExecutionStatus.RuntimeError,
            13 => Judge0ExecutionStatus.ProviderError,
            _ => Judge0ExecutionStatus.ProviderError
        };
        var stdout = result.Stdout == null ? null : Encoding.UTF8.GetString(Convert.FromBase64String(result.Stdout));
        var stdoutTruncated = stdout?.Length > _options.MaxOutputCharacters;
        return new Judge0ExecutionResult(status, stdoutTruncated ? stdout![.._options.MaxOutputCharacters] : stdout,
            Decode(result.Stderr, _options.MaxOutputCharacters),
            Decode(result.CompileOutput, _options.MaxCompileOutputCharacters), result.Time, result.Memory)
        {
            StdoutTruncated = stdoutTruncated
        };
    }

    private static string? Decode(string? value, int maximumLength)
    {
        if (value == null)
        {
            return null;
        }
        var decoded = Encoding.UTF8.GetString(Convert.FromBase64String(value));
        if (decoded.Length > maximumLength)
        {
            decoded = decoded[..maximumLength];
        }
        return decoded;
    }

    private sealed class Judge0Submission
    {
        [JsonPropertyName("source_code")] public string SourceCode { get; init; } = string.Empty;
        [JsonPropertyName("stdin")] public string? Stdin { get; init; }
        [JsonPropertyName("language_id")] public int LanguageId { get; init; }
        [JsonPropertyName("cpu_time_limit")] public decimal CpuTimeLimit { get; init; }
        [JsonPropertyName("cpu_extra_time")] public decimal CpuExtraTime { get; init; }
        [JsonPropertyName("memory_limit")] public int MemoryLimit { get; init; }
    }

    private sealed class SubmissionResponse
    {
        [JsonPropertyName("token")] public string? Token { get; init; }
        [JsonPropertyName("stdout")] public string? Stdout { get; init; }
        [JsonPropertyName("stderr")] public string? Stderr { get; init; }
        [JsonPropertyName("compile_output")] public string? CompileOutput { get; init; }
        [JsonPropertyName("time")] public string? Time { get; init; }
        [JsonPropertyName("memory")] public int? Memory { get; init; }
        [JsonPropertyName("status")] public SubmissionStatus? Status { get; init; }
    }

    private sealed class SubmissionStatus
    {
        [JsonPropertyName("id")] public int? Id { get; init; }
    }
}
