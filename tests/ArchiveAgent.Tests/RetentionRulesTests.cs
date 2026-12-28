using ArchiveAgent.Core.Agents;
using ArchiveAgent.Core.Domain;
using Xunit;

namespace ArchiveAgent.Tests;

/// <summary>Pure unit tests for the deterministic guardrails — fast, no DB, no network.</summary>
public class RetentionRulesTests
{
    private static Record Old() => new() { CreatedUtc = DateTime.UtcNow.AddDays(-800) };

    [Fact]
    public void Decide_LowConfidence_ReturnsReview()
    {
        var action = RetentionRules.Decide(new Record(), DataCategory.Operational, RetentionClass.Disposable, confidence: 0.5);
        Assert.Equal(AgentAction.Review, action);
    }

    [Fact]
    public void Decide_UnknownCategory_ReturnsReview()
    {
        var action = RetentionRules.Decide(new Record(), DataCategory.Unknown, RetentionClass.Disposable, confidence: 0.99);
        Assert.Equal(AgentAction.Review, action);
    }

    [Theory]
    [InlineData(RetentionClass.Disposable)]
    [InlineData(RetentionClass.OneYear)]
    public void Decide_ShortLivedAndConfident_ReturnsArchive(RetentionClass retention)
    {
        var action = RetentionRules.Decide(new Record(), DataCategory.Operational, retention, confidence: 0.9);
        Assert.Equal(AgentAction.Archive, action);
    }

    [Fact]
    public void Decide_Permanent_ReturnsKeep()
    {
        var action = RetentionRules.Decide(new Record(), DataCategory.Financial, RetentionClass.Permanent, confidence: 0.95);
        Assert.Equal(AgentAction.Keep, action);
    }

    [Fact]
    public void VerifyArchive_Pii_IsBlocked()
    {
        var ok = RetentionRules.VerifyArchive(Old(), DataCategory.PII, RetentionClass.OneYear, out var reason);
        Assert.False(ok);
        Assert.Contains("PII", reason);
    }

    [Fact]
    public void VerifyArchive_UnderMinimumAge_IsBlocked()
    {
        var recent = new Record { CreatedUtc = DateTime.UtcNow.AddDays(-10) };
        var ok = RetentionRules.VerifyArchive(recent, DataCategory.Operational, RetentionClass.Disposable, out _);
        Assert.False(ok);
    }

    [Fact]
    public void VerifyArchive_OldNonPii_Passes()
    {
        var ok = RetentionRules.VerifyArchive(Old(), DataCategory.Operational, RetentionClass.Disposable, out _);
        Assert.True(ok);
    }

    [Fact]
    public void Decide_UnknownRetention_ReturnsReview()
    {
        var action = RetentionRules.Decide(new Record(), DataCategory.Operational, RetentionClass.Unknown, confidence: 0.99);
        Assert.Equal(AgentAction.Review, action);
    }

    [Theory]
    [InlineData(RetentionClass.Disposable)]
    [InlineData(RetentionClass.OneYear)]
    public void VerifyArchive_ShortLivedFinancial_IsBlocked(RetentionClass retention)
    {
        var ok = RetentionRules.VerifyArchive(Old(), DataCategory.Financial, retention, out var reason);
        Assert.False(ok);
        Assert.Contains("SevenYear", reason);
    }

    [Theory]
    [InlineData("reach me at jane.doe@example.com")]
    [InlineData("SSN 123-45-6789 on file")]
    [InlineData("call (555) 123-4567")]
    [InlineData("call 555-123-4567")]
    [InlineData("card 4111 1111 1111 1111")]
    public void VerifyArchive_PiiMislabelledAsOperational_IsBlocked(string content)
    {
        var record = Old();
        record.Content = content;
        var ok = RetentionRules.VerifyArchive(record, DataCategory.Operational, RetentionClass.Disposable, out var reason);
        Assert.False(ok);
        Assert.Contains("possible PII", reason);
        Assert.DoesNotContain(content, reason); // the reason is logged, so it must not repeat the PII
    }

    [Theory]
    [InlineData("OEM part number AB1234, supersession data, no personal info.")]
    [InlineData("System event log entry, routine operation, no user data.")]
    [InlineData("order 4111 1111 1111 1112")] // card-shaped, fails the Luhn check
    [InlineData("finished 2024-01-15 10:32:07, 1024 rows")]
    public void PiiScreen_OrdinaryContent_IsNotFlagged(string content) =>
        Assert.Null(PiiScreen.Find(content));
}
