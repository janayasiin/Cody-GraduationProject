using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using CodyPlus.BLL.Services.CodingChallenges;
using CodyPlus.PL.Extensions;
using Microsoft.Extensions.Http;
using Microsoft.Extensions.Options;

// Exercise the production factory registrations, not a directly constructed HttpClient.
internal static class ExecutionProviderLoggingChecks
{
    private const string ExecutionToken = "fixture-private-execution-token";
    private const string ApiKey = "fixture-private-api-key";
    private const string Source = "fixture-private-source";
    private const string Input = "fixture-private-input";
    private const string PrivateDetail = "fixture-private-provider-detail";
    private const string Output = "fixture-private-stdout";

    public static async Task RunAsync()
    {
        var checks = 0;
        void Check(bool condition, string label)
        {
            if (!condition) throw new InvalidOperationException("FAIL provider factory logging: " + label);
            checks++;
            Console.WriteLine("PASS provider factory logging: " + label);
        }
        foreach (var registration in new[] { "challenge", "battle-only", "combined" })
        foreach (var scenario in new[] { "accepted", "pending", "wrong-output", "compile", "runtime", "execution-timeout",
            "submission-error", "poll-error", "internal-error", "transport-error", "timeout", "cancellation", "poll-exhausted" })
        {
            var logs = new CapturedFactoryLogs();
            var wire = new MockExecutionTransport(scenario);
            var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["CodingChallenges:Judge0:BaseUrl"] = "https://execution-private.invalid/",
                ["CodingChallenges:Judge0:ApiKey"] = ApiKey,
                ["CodingChallenges:Judge0:ApiKeyHeaderName"] = "X-Fixture-Key",
                ["CodingChallenges:Judge0:PollIntervalMilliseconds"] = "100",
                ["CodingChallenges:Judge0:MaxPollAttempts"] = "2",
                ["CodingChallenges:Judge0:RequestTimeoutSeconds"] = scenario == "timeout" ? "1" : "3"
            }).Build();
            var services = new ServiceCollection();
            services.AddLogging(o => o.ClearProviders().SetMinimumLevel(LogLevel.Trace).AddProvider(logs));
            if (registration != "battle-only") services.AddCodingChallengeIntegrations(configuration);
            if (registration != "challenge") services.AddCodingBattleQuestions(configuration);
            // Override only the primary transport. Keep all factory logging handlers/configuration intact.
            services.Configure<HttpClientFactoryOptions>(typeof(IJudge0Client).Name,
                o => o.HttpMessageHandlerBuilderActions.Add(builder => builder.PrimaryHandler = wire));
            services.AddHttpClient("logging-control").ConfigurePrimaryHttpMessageHandler(() => new ControlTransport());
            await using var provider = services.BuildServiceProvider();
            var client = provider.GetRequiredService<IJudge0Client>();
            using var cancelled = new CancellationTokenSource();
            Judge0ExecutionResult? result = null;
            Exception? failure = null;
            try
            {
                var running = client.ExecuteAsync(Source, Input, cancelled.Token);
                if (scenario == "cancellation")
                {
                    await wire.PollBlocked.Task.WaitAsync(TimeSpan.FromSeconds(3));
                    cancelled.Cancel();
                }
                result = await running;
            }
            catch (Exception exception) { failure = exception; }

            var expected = scenario switch
            {
                "wrong-output" => Judge0ExecutionStatus.WrongAnswer,
                "compile" => Judge0ExecutionStatus.CompilationError,
                "runtime" => Judge0ExecutionStatus.RuntimeError,
                "execution-timeout" => Judge0ExecutionStatus.TimeLimitExceeded,
                "internal-error" => Judge0ExecutionStatus.ProviderError,
                _ => Judge0ExecutionStatus.Accepted
            };
            var unavailable = scenario is "submission-error" or "poll-error" or "transport-error" or "timeout" or "poll-exhausted";
            Check(scenario == "cancellation"
                    ? failure is OperationCanceledException && cancelled.IsCancellationRequested && wire.CancellationObserved
                    : unavailable
                        ? failure is CodingChallengeProviderException { Message: "Judge0 is unavailable." }
                        : failure is null && result?.Status == expected && result.Stdout == Output,
                registration + "/" + scenario + ": execution/failure/cancellation outcome preserved");
            Check(wire.ValidSubmission && wire.ValidPolling && wire.Calls == (scenario is "submission-error" or "transport-error" ? 1
                    : scenario is "pending" or "poll-exhausted" ? 3 : 2),
                registration + "/" + scenario + ": unchanged request body, authentication, polling URL and request count");
            Check(wire.MaxActive == 1, registration + "/" + scenario + ": no overlapping or automatic retried requests");
            var executionLogs = logs.Items.ToArray();
            var rendered = string.Join("\n", executionLogs.Select(l => l.Category + " " + l.Message + " " + l.Exception));
            Check(!executionLogs.Any(l => l.Category.StartsWith("System.Net.Http.HttpClient.", StringComparison.Ordinal)),
                registration + "/" + scenario + ": default execution HTTP factory loggers removed");
            Check(new[] { ExecutionToken, ApiKey, Source, Input, PrivateDetail, Output, "execution-private.invalid",
                    "X-Fixture-Key", Convert.ToBase64String(Encoding.UTF8.GetBytes(Source)), Convert.ToBase64String(Encoding.UTF8.GetBytes(Input)) }
                    .All(secret => !rendered.Contains(secret, StringComparison.Ordinal)),
                registration + "/" + scenario + ": no execution tokens, credentials, URL, headers, code, stdin, stdout or private errors in logs");
            Check(scenario == "cancellation" || executionLogs.Any(l => l.Category == typeof(Judge0Client).FullName
                    && l.Message.Contains(unavailable ? scenario == "timeout" ? "timed out" : scenario == "poll-exhausted" ? "exhausted"
                        : scenario == "transport-error" ? "transport failure" : "HTTP status" : "status ID", StringComparison.Ordinal)),
                registration + "/" + scenario + ": sanitized custom diagnostics remain available");

            using var control = provider.GetRequiredService<IHttpClientFactory>().CreateClient("logging-control");
            using var controlResponse = await control.GetAsync("https://logging-control.invalid/health");
            Check(controlResponse.IsSuccessStatusCode && logs.Items.Any(l => l.Category.StartsWith("System.Net.Http.HttpClient.logging-control.", StringComparison.Ordinal)),
                registration + "/" + scenario + ": unrelated client factory logging remains enabled");
        }
        Console.WriteLine($"Execution provider factory logging checks passed: {checks} assertions; mocked transports only.");
    }

    private sealed class MockExecutionTransport(string scenario) : HttpMessageHandler
    {
        public int Calls, MaxActive;
        private int active, polls;
        public TaskCompletionSource PollBlocked { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool ValidSubmission, ValidPolling = true, CancellationObserved;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Calls++;
            MaxActive = Math.Max(MaxActive, Interlocked.Increment(ref active));
            try
            {
                var hasKey = request.Headers.TryGetValues("X-Fixture-Key", out var values) && values.Single() == ApiKey;
                if (request.Method == HttpMethod.Post)
                {
                    using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
                    ValidSubmission = hasKey && request.RequestUri!.PathAndQuery == "/submissions?base64_encoded=true&wait=false"
                        && body.RootElement.GetProperty("language_id").GetInt32() == 54
                        && body.RootElement.GetProperty("source_code").GetString() == Convert.ToBase64String(Encoding.UTF8.GetBytes(Source))
                        && body.RootElement.GetProperty("stdin").GetString() == Convert.ToBase64String(Encoding.UTF8.GetBytes(Input));
                    if (scenario == "transport-error") throw new HttpRequestException(PrivateDetail);
                    if (scenario == "submission-error") return Json(HttpStatusCode.ServiceUnavailable, new { detail = PrivateDetail });
                    return Json(HttpStatusCode.Created, new { token = ExecutionToken });
                }
                polls++;
                ValidPolling &= hasKey && request.Method == HttpMethod.Get && request.RequestUri!.PathAndQuery == "/submissions/" + ExecutionToken
                    + "?base64_encoded=true&fields=stdout,stderr,compile_output,status,time,memory";
                if (scenario is "timeout" or "cancellation")
                {
                    PollBlocked.TrySetResult();
                    await Task.Delay(Timeout.InfiniteTimeSpan, token);
                }
                if (scenario == "poll-error") return Json(HttpStatusCode.BadGateway, new { detail = PrivateDetail });
                var status = scenario switch
                {
                    "wrong-output" => 4, "execution-timeout" => 5, "compile" => 6, "runtime" => 11, "internal-error" => 13,
                    "poll-exhausted" => 1, "pending" when polls == 1 => 1, _ => 3
                };
                return Json(HttpStatusCode.OK, new { status = new { id = status }, stdout = Convert.ToBase64String(Encoding.UTF8.GetBytes(Output)),
                    stderr = (string?)null, compile_output = (string?)null, time = "0.01", memory = 100 });
            }
            finally { CancellationObserved |= token.IsCancellationRequested; Interlocked.Decrement(ref active); }
        }
        private static HttpResponseMessage Json(HttpStatusCode status, object value) => new(status)
        { Content = new StringContent(JsonSerializer.Serialize(value), Encoding.UTF8, "application/json") };
    }

    private sealed class ControlTransport : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
    }

    private sealed class CapturedFactoryLogs : ILoggerProvider
    {
        public ConcurrentQueue<(string Category, string Message, string? Exception)> Items { get; } = new();
        public ILogger CreateLogger(string categoryName) => new Capture(categoryName, Items);
        public void Dispose() { }
        private sealed class Capture(string category, ConcurrentQueue<(string, string, string?)> items) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull
            {
                items.Enqueue((category, "Scope: " + state, null));
                return null;
            }
            public bool IsEnabled(LogLevel level) => true;
            public void Log<TState>(LogLevel level, EventId id, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
                items.Enqueue((category, formatter(state, exception), exception?.ToString()));
        }
    }
}
