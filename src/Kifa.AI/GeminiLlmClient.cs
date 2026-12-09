using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NLog;

namespace Kifa.AI;

// Calls the native Gemini API (/v1beta/models/{model}:generateContent) with optional
// standard JSON Schema structured output (`responseJsonSchema`).
public class GeminiLlmClient : LlmClient {
    static readonly Logger Logger = LogManager.GetCurrentClassLogger();

    public static string DefaultEndpoint { get; set; } =
        "https://generativelanguage.googleapis.com/v1beta";

    public static string DefaultModel { get; set; } = "gemini-3.5-flash-lite";
    public static string? DefaultApiKey { get; set; }

    public string Endpoint { get; set; } = DefaultEndpoint;
    public string Model { get; set; } = DefaultModel;
    public string? ApiKey { get; set; } = DefaultApiKey;
    public int TimeoutSeconds { get; set; } = 60;
    public int MaxRetries { get; set; } = 3;
    public TimeSpan RetryDelay { get; set; } = TimeSpan.FromSeconds(2);

    readonly HttpClient? customClient;

    public GeminiLlmClient(HttpClient? httpClient = null) {
        customClient = httpClient;
    }

    public LlmResponse? Ask(string prompt, string? jsonSchema = null, string? systemPrompt = null) {
        var apiKey = ApiKey ?? Environment.GetEnvironmentVariable("GEMINI_API_KEY");
        if (string.IsNullOrWhiteSpace(prompt) || string.IsNullOrWhiteSpace(Endpoint) ||
            string.IsNullOrWhiteSpace(Model) || string.IsNullOrWhiteSpace(apiKey)) {
            return null;
        }

        var url = $"{Endpoint.TrimEnd('/')}/models/{Model}:generateContent";
        var generationConfig = new JObject {
            ["temperature"] = 0
        };
        if (!string.IsNullOrWhiteSpace(jsonSchema)) {
            generationConfig["responseMimeType"] = "application/json";
            generationConfig["responseJsonSchema"] = JObject.Parse(jsonSchema);
        }

        var payload = new JObject {
            ["contents"] = new JArray {
                new JObject {
                    ["role"] = "user",
                    ["parts"] = new JArray {
                        new JObject { ["text"] = prompt }
                    }
                }
            },
            ["generationConfig"] = generationConfig
        };
        if (!string.IsNullOrWhiteSpace(systemPrompt)) {
            payload["system_instruction"] = new JObject {
                ["parts"] = new JArray {
                    new JObject { ["text"] = systemPrompt }
                }
            };
        }

        var payloadJson = payload.ToString(Formatting.None);

        HttpClient? ownedClient = null;
        var client = customClient ?? (ownedClient = new HttpClient {
            Timeout = TimeSpan.FromSeconds(TimeoutSeconds)
        });
        using var _ = ownedClient;

        for (var attempt = 0; attempt <= MaxRetries; attempt++) {
            using var request = new HttpRequestMessage(HttpMethod.Post, url) {
                Content = new StringContent(payloadJson, Encoding.UTF8, "application/json")
            };
            request.Headers.Add("x-goog-api-key", apiKey);

            try {
                using var response = client.SendAsync(request).GetAwaiter().GetResult();
                var body = response.Content.ReadAsStringAsync().GetAwaiter().GetResult();
                if (!response.IsSuccessStatusCode) {
                    var retryable = response.StatusCode == HttpStatusCode.TooManyRequests ||
                                    (int) response.StatusCode >= 500;
                    Logger.Warn(
                        $"GeminiLlmClient failed ({(int) response.StatusCode}, attempt {attempt + 1}/{MaxRetries + 1}): {body}");
                    if (retryable && attempt < MaxRetries) {
                        SleepBeforeRetry(attempt);
                        continue;
                    }

                    return null;
                }

                var root = JObject.Parse(body);
                var parts = root["candidates"]?[0]?["content"]?["parts"] as JArray;
                if (parts == null) {
                    return null;
                }

                var content = string.Concat(parts
                    .OfType<JObject>()
                    .Where(p => p["thought"]?.Value<bool>() != true)
                    .Select(p => p["text"]?.Value<string>())
                    .Where(t => !string.IsNullOrEmpty(t))).Trim();
                if (string.IsNullOrWhiteSpace(content)) {
                    return null;
                }

                var modelVersion = root["modelVersion"]?.Value<string>();
                var modelTag = !string.IsNullOrWhiteSpace(modelVersion) ? modelVersion : Model;
                return new LlmResponse(content, $"gemini:{modelTag}");
            } catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException) {
                Logger.Warn(ex,
                    $"GeminiLlmClient transient error (attempt {attempt + 1}/{MaxRetries + 1}).");
                if (attempt < MaxRetries) {
                    SleepBeforeRetry(attempt);
                    continue;
                }

                return null;
            } catch (Exception ex) {
                Logger.Warn(ex, "GeminiLlmClient error.");
                return null;
            }
        }

        return null;
    }

    void SleepBeforeRetry(int attempt) {
        if (RetryDelay <= TimeSpan.Zero) {
            return;
        }

        Thread.Sleep(TimeSpan.FromTicks(RetryDelay.Ticks * (1L << Math.Min(attempt, 10))));
    }
}
