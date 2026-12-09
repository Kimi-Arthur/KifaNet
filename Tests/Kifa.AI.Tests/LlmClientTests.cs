using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Xunit;

namespace Kifa.AI.Tests;

public class LlmClientTests {
    sealed class StubHttpHandler(Func<HttpRequestMessage, string, HttpResponseMessage> handler)
        : HttpMessageHandler {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken cancellationToken) {
            var body = request.Content != null
                ? await request.Content.ReadAsStringAsync(cancellationToken)
                : "";
            return handler(request, body);
        }
    }

    [Fact]
    public void OpenAiLlmClientChooseSendsStructuredSchemaAndValidatesResult() {
        string? capturedUrl = null;
        string? capturedAuth = null;
        string? capturedBody = null;
        using var httpClient = new HttpClient(new StubHttpHandler((req, body) => {
            capturedUrl = req.RequestUri?.ToString();
            capturedAuth = req.Headers.Authorization?.ToString();
            capturedBody = body;
            var responseJson = new JObject {
                ["choices"] = new JArray {
                    new JObject {
                        ["message"] = new JObject {
                            ["content"] =
                                "{\"choice\":\"übersetzen#1\",\"confidence\":\"high\",\"reason\":\"Matches ferrying across water.\"}"
                        }
                    }
                }
            }.ToString(Formatting.None);
            return new HttpResponseMessage(HttpStatusCode.OK) {
                Content = new StringContent(responseJson, Encoding.UTF8, "application/json")
            };
        }));

        LlmClient client = new OpenAiLlmClient(httpClient) {
            Endpoint = "http://localhost:11434/v1/",
            Model = "qwen3:4b",
            ApiKey = "test-key"
        };

        var result = client.Choose("Pick the matching etymology word.",
            ["übersetzen#1", "übersetzen#2"]);

        result.Should().NotBeNull();
        result!.Value.Should().Be("übersetzen#1");
        result.Info.Source.Should().Be("llm:qwen3:4b");
        result.Info.Confidence.Should().Be(LlmConfidence.High);
        result.Info.Reason.Should().Be("Matches ferrying across water.");
        capturedUrl.Should().Be("http://localhost:11434/v1/chat/completions");
        capturedAuth.Should().Be("Bearer test-key");
        capturedBody.Should().Contain("\"enum\":[\"übersetzen#1\",\"übersetzen#2\"]");
        capturedBody.Should().Contain("\"enum\":[\"high\",\"medium\",\"low\"]");
    }

    [Fact]
    public void OpenAiLlmClientChooseRejectsInvalidChoice() {
        using var httpClient = new HttpClient(new StubHttpHandler((_, _) =>
            new HttpResponseMessage(HttpStatusCode.OK) {
                Content = new StringContent(
                    "{\"choices\":[{\"message\":{\"content\":\"{\\\"choice\\\":\\\"invalid#9\\\"}\"}}]}",
                    Encoding.UTF8, "application/json")
            }));

        LlmClient client = new OpenAiLlmClient(httpClient) {
            Endpoint = "http://localhost:11434/v1",
            Model = "qwen3:4b"
        };

        client.Choose("Pick one.", ["übersetzen#1", "übersetzen#2"]).Should().BeNull();
    }

    [Fact]
    public void AgyLlmClientChooseInvokesCliWithJsonSchemaAndUnwrapsEnvelope() {
        List<string>? capturedArgs = null;
        LlmClient client = new AgyLlmClient(psi => {
            capturedArgs = [..psi.ArgumentList];
            return (0,
                "{\"status\":\"SUCCESS\",\"response\":\"{\\\"choice\\\":\\\"übersetzen#1\\\",\\\"confidence\\\":\\\"medium\\\",\\\"reason\\\":\\\"Ferrying sense.\\\"}\",\"structured_output\":{\"choice\":\"übersetzen#1\",\"confidence\":\"medium\",\"reason\":\"Ferrying sense.\"}}",
                "");
        }) {
            Model = "gemini-3.8-flash-low"
        };

        var result = client.Choose("Pick the matching etymology word.",
            ["übersetzen#1", "übersetzen#2"]);

        result.Should().NotBeNull();
        result!.Value.Should().Be("übersetzen#1");
        result.Info.Source.Should().Be("agy:gemini-3.8-flash-low");
        result.Info.Confidence.Should().Be(LlmConfidence.Medium);
        result.Info.Reason.Should().Be("Ferrying sense.");
        capturedArgs.Should().NotBeNull();
        capturedArgs.Should().Contain("-p");
        capturedArgs.Should().Contain("--json-schema");
        capturedArgs.Should().Contain("--model");
        capturedArgs.Should().Contain("gemini-3.8-flash-low");
        // Prompt must immediately follow -p.
        var pIndex = capturedArgs!.IndexOf("-p");
        pIndex.Should().Be(capturedArgs.Count - 2);
    }

    [Fact]
    public void AgyLlmClientAskSupportsGeneralFreeTextQuestions() {
        LlmClient client = new AgyLlmClient(_ =>
            (0, "{\"status\":\"SUCCESS\",\"response\":\"42\\n\"}", "")) {
            Model = "gemini-3.8-flash-low"
        };

        var result = client.Ask("What is 6 * 7?");

        result.Should().NotBeNull();
        result!.Value.Should().Be("42");
        result.Source.Should().Be("agy:gemini-3.8-flash-low");
    }

    [Fact]
    public void GeminiLlmClientChooseSendsNativeSchemaAndUsesModelVersion() {
        string? capturedUrl = null;
        string? capturedKey = null;
        string? capturedBody = null;
        using var httpClient = new HttpClient(new StubHttpHandler((req, body) => {
            capturedUrl = req.RequestUri?.ToString();
            capturedKey = req.Headers.TryGetValues("x-goog-api-key", out var vals)
                ? string.Join(",", vals)
                : null;
            capturedBody = body;
            var responseJson = new JObject {
                ["modelVersion"] = "gemini-2.5-flash-001",
                ["candidates"] = new JArray {
                    new JObject {
                        ["content"] = new JObject {
                            ["parts"] = new JArray {
                                new JObject {
                                    ["thought"] = true,
                                    ["text"] = "Thinking..."
                                },
                                new JObject {
                                    ["text"] =
                                        "{\"choice\":\"übersetzen#1\",\"confidence\":\"high\",\"reason\":\"Ferrying sense.\"}"
                                }
                            }
                        }
                    }
                }
            }.ToString(Formatting.None);
            return new HttpResponseMessage(HttpStatusCode.OK) {
                Content = new StringContent(responseJson, Encoding.UTF8, "application/json")
            };
        }));

        LlmClient client = new GeminiLlmClient(httpClient) {
            Model = "gemini-2.5-flash",
            ApiKey = "test-gemini-key"
        };

        var result = client.Choose("Pick the matching etymology word.",
            ["übersetzen#1", "übersetzen#2"]);

        result.Should().NotBeNull();
        result!.Value.Should().Be("übersetzen#1");
        result.Info.Source.Should().Be("gemini:gemini-2.5-flash-001");
        result.Info.Confidence.Should().Be(LlmConfidence.High);
        result.Info.Reason.Should().Be("Ferrying sense.");
        capturedUrl.Should()
            .Be("https://generativelanguage.googleapis.com/v1beta/models/gemini-2.5-flash:generateContent");
        capturedKey.Should().Be("test-gemini-key");
        capturedBody.Should().Contain("\"responseMimeType\":\"application/json\"");
        capturedBody.Should().Contain("\"responseJsonSchema\"");
        capturedBody.Should().Contain("\"system_instruction\"");
    }

    [Fact]
    public void ChooseSupportsNullWhenNoCandidateMatches() {
        using var httpClient = new HttpClient(new StubHttpHandler((_, _) =>
            new HttpResponseMessage(HttpStatusCode.OK) {
                Content = new StringContent(
                    "{\"choices\":[{\"message\":{\"content\":\"{\\\"choice\\\":null,\\\"confidence\\\":\\\"high\\\",\\\"reason\\\":\\\"None of the candidates match.\\\"}\"}}]}",
                    Encoding.UTF8, "application/json")
            }));

        LlmClient client = new OpenAiLlmClient(httpClient) {
            Endpoint = "http://localhost:11434/v1",
            Model = "qwen3:4b"
        };

        var result = client.Choose("Pick one.", ["übersetzen#1", "übersetzen#2"]);
        result.Should().NotBeNull();
        result!.Value.Should().BeNull();
        result.Info.Confidence.Should().Be(LlmConfidence.High);
        result.Info.Reason.Should().Be("None of the candidates match.");
    }

    [Fact]
    public void GeminiLlmClientRetriesOnTransient503AndSucceeds() {
        var attempts = 0;
        using var httpClient = new HttpClient(new StubHttpHandler((_, _) => {
            attempts++;
            if (attempts <= 2) {
                return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) {
                    Content = new StringContent("{\"error\":{\"code\":503,\"status\":\"UNAVAILABLE\"}}",
                        Encoding.UTF8, "application/json")
                };
            }

            var okJson = new JObject {
                ["modelVersion"] = "gemini-3.5-flash-lite",
                ["candidates"] = new JArray {
                    new JObject {
                        ["content"] = new JObject {
                            ["parts"] = new JArray {
                                new JObject { ["text"] = "{\"choice\":\"Spagat#1\"}" }
                            }
                        }
                    }
                }
            }.ToString(Formatting.None);
            return new HttpResponseMessage(HttpStatusCode.OK) {
                Content = new StringContent(okJson, Encoding.UTF8, "application/json")
            };
        }));

        var client = new GeminiLlmClient(httpClient) {
            Model = "gemini-3.5-flash-lite",
            ApiKey = "test-gemini-key",
            RetryDelay = TimeSpan.Zero
        };

        var response = client.Ask("Pick one.");
        response.Should().NotBeNull();
        response!.Value.Should().Be("{\"choice\":\"Spagat#1\"}");
        attempts.Should().Be(3);
    }

    [Fact]
    public void GeminiLlmClientDoesNotRetryOn400BadRequest() {
        var attempts = 0;
        using var httpClient = new HttpClient(new StubHttpHandler((_, _) => {
            attempts++;
            return new HttpResponseMessage(HttpStatusCode.BadRequest) {
                Content = new StringContent("{\"error\":{\"code\":400}}", Encoding.UTF8,
                    "application/json")
            };
        }));

        var client = new GeminiLlmClient(httpClient) {
            Model = "gemini-3.5-flash-lite",
            ApiKey = "test-gemini-key",
            RetryDelay = TimeSpan.Zero
        };

        client.Ask("Pick one.").Should().BeNull();
        attempts.Should().Be(1);
    }
}
