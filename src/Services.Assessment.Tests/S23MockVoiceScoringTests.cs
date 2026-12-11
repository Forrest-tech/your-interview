using FluentAssertions;
using YourInterview.Services.Assessment.Application;
using YourInterview.Services.Assessment.Domain;
using YourInterview.Services.Assessment.Infrastructure.Speech;
using Xunit;

namespace YourInterview.Services.Assessment.Tests;

/// <summary>
/// module-review 2026-12 · S23:诚实评分与口述作答的纯逻辑测试(无 DB、无网络)。
/// 覆盖:口述三维可为 null、总分取非空维度均值、Azure 转写解析、LLM 不评口述三维、规则结果的 JSON 往返。
/// </summary>
public sealed class S23MockVoiceScoringTests
{
    [Fact]
    public void Text_answer_scores_have_null_speaking_dimensions_and_overall_is_mean_of_content()
    {
        var d = new DimensionScores(null, null, null, 80, 70, 60);

        d.Pronunciation.Should().BeNull();
        d.Fluency.Should().BeNull();
        d.SentenceIntegrity.Should().BeNull();
        d.Overall.Should().Be(70);
        d.WeakestDimension().Should().Be("相关性");
    }

    [Fact]
    public void Overall_is_rounded_mean_of_measured_dimensions_only()
    {
        var d = new DimensionScores(90, 80, 70, 60, 50, 40);

        d.Overall.Should().Be(65);
        d.WeakestDimension().Should().Be("相关性");
    }

    [Fact]
    public void Speaking_scores_are_clamped_and_kept_when_measured()
    {
        var d = new DimensionScores(120, -5, null, 50, 50, 50);

        d.Pronunciation.Should().Be(100);
        d.Fluency.Should().Be(0);
        d.SentenceIntegrity.Should().BeNull();
    }

    [Fact]
    public void Mock_speech_scores_roundtrip_and_treat_bad_json_as_unmeasured()
    {
        var s = new MockSpeechScores(88, 72, null);

        var back = MockSpeechScores.FromJson(s.ToJson());
        back.Should().BeEquivalentTo(s);
        MockSpeechScores.FromJson("not-json").Should().BeNull();
        MockSpeechScores.FromJson(null).Should().BeNull();
    }

    [Fact]
    public void Average_of_measured_values_ignores_nulls_and_is_null_when_none_measured()
    {
        MockSpeechScores.AverageMeasured(new int?[] { 80, null, 62 }).Should().Be(71);
        MockSpeechScores.AverageMeasured(new int?[] { null, null }).Should().BeNull();
    }

    [Fact]
    public void Azure_detailed_response_parses_text_and_word_timing()
    {
        const string json = """
            {"RecognitionStatus":"Success","DisplayText":"Hello world.",
             "NBest":[{"Words":[
               {"Word":"Hello","Offset":1000000,"Duration":2000000},
               {"Word":"world","Offset":3000000,"Duration":3000000}]}]}
            """;

        var r = AzureSttClient.Parse(json);

        r.Status.Should().Be("Success");
        r.Text.Should().Be("Hello world.");
        r.Words.Should().HaveCount(2);
        r.Words[0].StartSeconds.Should().BeApproximately(0.1, 1e-9);
        r.Words[1].DurationSeconds.Should().BeApproximately(0.3, 1e-9);
    }

    [Fact]
    public void Azure_no_match_yields_empty_text_so_the_answer_is_rejected()
    {
        var r = AzureSttClient.Parse("""{"RecognitionStatus":"NoMatch"}""");

        r.Status.Should().Be("NoMatch");
        r.Text.Should().BeEmpty();
    }

    [Fact]
    public void Llm_speaking_fields_are_ignored_and_never_become_scores()
    {
        const string raw = """
            {"pronunciation":99,"fluency":99,"sentenceIntegrity":99,
             "structure":70,"technicalDepth":60,"relevance":80,"comment":"ok"}
            """;

        var parsed = MockAiParsing.ParseScore(raw);

        parsed.Should().NotBeNull();
        parsed!.Pronunciation.Should().BeNull();
        parsed.Fluency.Should().BeNull();
        parsed.SentenceIntegrity.Should().BeNull();
        parsed.Structure.Should().Be(70);
        parsed.TechnicalDepth.Should().Be(60);
        parsed.Relevance.Should().Be(80);
    }

    [Theory]
    [InlineData("audio/webm; codecs=opus", "audio/webm")]
    [InlineData("AUDIO/OGG", "audio/ogg")]
    [InlineData("audio/wav", null)]
    [InlineData(null, null)]
    public void Only_webm_and_ogg_are_accepted_for_voice_answers(string? raw, string? expected)
    {
        VoiceAnswerLimits.NormalizeContentType(raw).Should().Be(expected);
    }
}
