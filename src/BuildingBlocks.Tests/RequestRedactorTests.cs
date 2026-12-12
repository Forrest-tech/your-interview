using FluentAssertions;
using YourInterview.BuildingBlocks.Behaviors;
using Xunit;

namespace YourInterview.BuildingBlocks.Tests;

public sealed class RequestRedactorTests
{
    private sealed record Sample(string Email, string Password, string? RefreshToken, string DisplayName);

    [Fact]
    public void Redact_masks_password_and_token_fields_and_keeps_other_fields()
    {
        var sample = new Sample("user@example.test", "Sup3r-Secret!", "tok-123", "Alice");

        var logged = RequestRedactor.Redact(sample);

        logged["Password"].Should().Be("***");
        logged["RefreshToken"].Should().Be("***");
        logged["Email"].Should().Be("user@example.test");
        logged["DisplayName"].Should().Be("Alice");
    }

    [Fact]
    public void Redact_keeps_null_sensitive_value_as_masked_placeholder()
    {
        var logged = RequestRedactor.Redact(new Sample("u@example.test", "x", null, "n"));

        logged["RefreshToken"].Should().Be("***");
    }

    [Fact]
    public void Redact_does_not_leak_the_plain_password_anywhere_in_the_output()
    {
        var logged = RequestRedactor.Redact(new Sample("u@example.test", "PLAIN-PW-VALUE", null, "n"));

        logged.Values.Should().NotContain("PLAIN-PW-VALUE");
    }
}
