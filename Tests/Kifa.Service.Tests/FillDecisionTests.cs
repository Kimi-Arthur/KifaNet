using System;
using System.Collections.Generic;
using FluentAssertions;
using Kifa.AI;
using Xunit;

namespace Kifa.Service.Tests;

public class FillDecisionTests {
    sealed class TestModel : DataModel {
        public override TimeSpan? RefreshInterval => RefreshIntervals.None;
    }

    sealed class TestQuestion(string promptText, List<string> choices) : FillDecisionQuestion {
        public override string Type => "SelectEtymologyWord";
        public override string Key => "SelectEtymologyWord:übersetzen#1:setzen";
        public override List<string> Choices => choices;
        public override Dictionary<string, object> BuildInputs() => new() { ["candidates"] = choices };
        public override string BuildPrompt() => promptText;
    }

    sealed class StubLlmClient(Func<string, LlmResponse?> ask) : LlmClient {
        public int CallCount { get; private set; }

        public LlmResponse? Ask(string prompt, string? jsonSchema = null,
            string? systemPrompt = null) {
            CallCount++;
            return ask(prompt);
        }
    }

    [Fact]
    public void FindFillDecisionMatchesAfterJsonRoundTripAndInvalidatesOnInputChange() {
        var model = new TestModel { Id = "übersetzen" };
        var question = new TestQuestion("Pick one.", ["übersetzen#1", "übersetzen#2"]);
        model.SetFillDecision(question.Key, new FillDecision {
            Inputs = question.BuildInputs(),
            Value = "übersetzen#1",
            Llm = new LlmInfo {
                Source = "llm:qwen3:4b",
                Confidence = LlmConfidence.High,
                Reason = "Matches ferrying sense."
            }
        });

        var json = model.ToPrettyJson();
        var roundTripped = json.FromJson<TestModel>();
        roundTripped.Should().NotBeNull();

        var hit = roundTripped!.FindFillDecision(question);
        hit.Should().NotBeNull();
        hit!.Value.Should().Be("übersetzen#1");
        hit.Llm.Should().NotBeNull();
        hit.Llm!.Source.Should().Be("llm:qwen3:4b");
        hit.Llm.Confidence.Should().Be(LlmConfidence.High);
        hit.Llm.Reason.Should().Be("Matches ferrying sense.");

        // Changing candidates invalidates the cached decision.
        var changedQuestion = new TestQuestion("Pick one.",
            ["übersetzen#1", "übersetzen#2", "übersetzen#3"]);
        roundTripped.FindFillDecision(changedQuestion).Should().BeNull();
    }

    [Fact]
    public void ResolveFillDecisionCachesResultAndReusesOnSubsequentCalls() {
        var model = new TestModel { Id = "übersetzen" };
        var llm = new StubLlmClient(_ => new LlmResponse(
            "{\"choice\":\"übersetzen#1\",\"confidence\":\"high\",\"reason\":\"Direct match.\"}",
            "llm:test"));
        var question = new TestQuestion("Pick one.", ["übersetzen#1", "übersetzen#2"]);

        model.ResolveFillDecision(question, llm).Should().Be("übersetzen#1");
        llm.CallCount.Should().Be(1);

        var cached = model.Metadata!.Decisions![question.Key];
        cached.Llm.Should().NotBeNull();
        cached.Llm!.Source.Should().Be("llm:test");
        cached.Llm.Confidence.Should().Be(LlmConfidence.High);
        cached.Llm.Reason.Should().Be("Direct match.");

        // Second call hits cache with 0 LLM invocations.
        model.ResolveFillDecision(question, llm).Should().Be("übersetzen#1");
        llm.CallCount.Should().Be(1);
    }

    [Fact]
    public void ResolveFillDecisionCachesNullNoMatchAndReusesOnSubsequentCalls() {
        var model = new TestModel { Id = "übersetzen" };
        var llm = new StubLlmClient(_ => new LlmResponse(
            "{\"choice\":null,\"confidence\":\"high\",\"reason\":\"None of the candidates match.\"}",
            "gemini:gemini-3.5-flash-lite"));
        var question = new TestQuestion("Pick one.", ["wrong#1", "wrong#2"]);

        model.ResolveFillDecision(question, llm).Should().BeNull();
        llm.CallCount.Should().Be(1);

        var cached = model.Metadata!.Decisions![question.Key];
        cached.Value.Should().BeNull();
        cached.Llm.Should().NotBeNull();
        cached.Llm!.Confidence.Should().Be(LlmConfidence.High);
        cached.Llm.Reason.Should().Be("None of the candidates match.");

        // Second call hits the cached negative decision with 0 extra LLM calls.
        model.ResolveFillDecision(question, llm).Should().BeNull();
        llm.CallCount.Should().Be(1);
    }

    [Fact]
    public void MarkFillDecisionsUnusedFlagsUntouchedDecisionsAndResurrectsOnCacheHit() {
        var model = new TestModel { Id = "übersetzen" };
        var activeQuestion = new TestQuestion("Pick active.", ["übersetzen#1", "übersetzen#2"]);
        var staleInputs = new Dictionary<string, object> {
            ["candidates"] = new List<string> { "Bank#1", "Bank#2" }
        };
        const string staleKey = "SelectEtymologyWord:Bank#1:Bank#1";
        var staleQuestion = new CustomQuestion(staleKey, ["Bank#1", "Bank#2"], "Pick stale.");

        model.SetFillDecision(activeQuestion.Key, new FillDecision {
            Inputs = activeQuestion.BuildInputs(),
            Value = "übersetzen#1"
        });
        model.SetFillDecision(staleKey, new FillDecision {
            Inputs = staleInputs,
            Value = "Bank#1"
        });

        model.MarkFillDecisionsUnused();

        model.Metadata!.Decisions![activeQuestion.Key].Unused.Should().BeTrue();
        model.Metadata!.Decisions![staleKey].Unused.Should().BeTrue();

        var activeHit = model.FindFillDecision(activeQuestion);
        activeHit.Should().NotBeNull();
        activeHit!.Value.Should().Be("übersetzen#1");
        model.Metadata.Decisions[activeQuestion.Key].Unused.Should().BeFalse();
        model.Metadata.Decisions[staleKey].Unused.Should().BeTrue();

        var json = model.ToPrettyJson();
        json.Should().Contain("\"unused\": true");
        var activeBlock = json.Split($"\"{staleKey}\"")[0];
        activeBlock.Should().NotContain("\"unused\"");

        var roundTripped = json.FromJson<TestModel>()!;
        roundTripped.Metadata!.Decisions![activeQuestion.Key].Unused.Should().BeFalse();
        roundTripped.Metadata!.Decisions![staleKey].Unused.Should().BeTrue();

        roundTripped.MarkFillDecisionsUnused();
        var llm = new StubLlmClient(_ => throw new InvalidOperationException("Should not call LLM"));
        roundTripped.ResolveFillDecision(staleQuestion, llm).Should().Be("Bank#1");
        roundTripped.Metadata!.Decisions![staleKey].Unused.Should().BeFalse();
        llm.CallCount.Should().Be(0);
    }

    [Fact]
    public void FindFillDecisionDistinguishesCachedNullFromMissAndResolveThrowsOnFailure() {
        var model = new TestModel { Id = "Fritte" };
        var question = new TestQuestion("Pick one.", ["Pommes", "Fritten"]);

        model.FindFillDecision(question).Should().BeNull();

        var failingLlm = new StubLlmClient(_ => null);
        var act = () => model.ResolveFillDecision(question, failingLlm);
        act.Should().Throw<FailedToFillException>();
        failingLlm.CallCount.Should().Be(1);

        var llm = new StubLlmClient(_ => new LlmResponse(
            "{\"choice\":null,\"confidence\":\"high\",\"reason\":\"None matches.\"}",
            "llm:test"));
        model.ResolveFillDecision(question, llm).Should().BeNull();
        llm.CallCount.Should().Be(1);
        model.Metadata!.Decisions![question.Key].Unused.Should().BeFalse();

        model.MarkFillDecisionsUnused();
        var cachedNull = model.FindFillDecision(question);
        cachedNull.Should().NotBeNull();
        cachedNull!.Value.Should().BeNull();
        model.Metadata!.Decisions![question.Key].Unused.Should().BeFalse();
    }

    [Fact]
    public void MarkFillDecisionsUnusedLeavesMismatchedDecisionUnusedUntilResolved() {
        var model = new TestModel { Id = "test" };
        var oldQuestion = new TestQuestion("Old.", ["a", "b"]);
        var newQuestion = new TestQuestion("New.", ["a", "b", "c"]);

        model.SetFillDecision(oldQuestion.Key, new FillDecision {
            Inputs = oldQuestion.BuildInputs(),
            Value = "a"
        });

        model.MarkFillDecisionsUnused();
        model.FindFillDecision(newQuestion).Should().BeNull();
        model.Metadata!.Decisions![oldQuestion.Key].Unused.Should().BeTrue();

        var llm = new StubLlmClient(_ => new LlmResponse(
            "{\"choice\":\"c\",\"confidence\":\"high\",\"reason\":\"New match.\"}",
            "llm:test"));
        model.ResolveFillDecision(newQuestion, llm).Should().Be("c");
        model.Metadata!.Decisions![oldQuestion.Key].Unused.Should().BeFalse();
        model.Metadata!.Decisions![oldQuestion.Key].Value.Should().Be("c");
    }

    sealed class CustomQuestion(string key, List<string> choices, string promptText)
        : FillDecisionQuestion {
        public override string Type => "SelectEtymologyWord";
        public override string Key => key;
        public override List<string> Choices => choices;
        public override Dictionary<string, object> BuildInputs() => new() { ["candidates"] = choices };
        public override string BuildPrompt() => promptText;
    }
}
