using ArchiveAgent.Core.Ai;
using ArchiveAgent.Core.Data;
using ArchiveAgent.Core.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ArchiveAgent.Core.Agents;

/// <summary>
/// The agentic loop:
/// ingest -> classify (Claude) -> decide (rules) -> verify (gate) -> act (archive) -> log -> escalate.
///
/// Each record is its own unit of work: status change, archive copy, review item and audit row go through
/// one SaveChanges, which EF Core wraps in a transaction. An outcome is never stored without its audit row,
/// and a failure on one record does not undo the ones before it.
/// </summary>
public class ArchiveAgentService
{
    /// <summary>Stop the batch after this many classifier failures in a row: the API is down, not the record.</summary>
    public const int MaxConsecutiveFailures = 3;

    private readonly ArchiveDbContext _db;
    private readonly ClassificationService _classifier;
    private readonly ILogger<ArchiveAgentService> _log;

    public ArchiveAgentService(ArchiveDbContext db, ClassificationService classifier, ILogger<ArchiveAgentService> log)
    {
        _db = db;
        _classifier = classifier;
        _log = log;
    }

    public async Task<RunSummary> RunAsync(int batchSize = 25, CancellationToken ct = default)
    {
        var summary = new RunSummary();
        var consecutiveFailures = 0;

        var pendingIds = await _db.Records
            .Where(r => r.Status == RecordStatus.Pending)
            .OrderBy(r => r.Id)
            .Take(batchSize)
            .Select(r => r.Id)
            .ToListAsync(ct);

        foreach (var id in pendingIds)
        {
            _db.ChangeTracker.Clear();
            var r = await _db.Records.FirstOrDefaultAsync(x => x.Id == id && x.Status == RecordStatus.Pending, ct);
            if (r is null) continue; // another run handled it since the ids were read

            // 1. CLASSIFY
            ClassificationResult cls;
            int tokens;
            try
            {
                (cls, tokens) = await _classifier.ClassifyAsync(r, ct);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                // The record stays Pending, so the next run retries it.
                _log.LogError(ex, "Classification failed for {Id}", r.ExternalId);
                AddAudit(r, "Failed", $"classification failed: {ex.GetType().Name}", null, 0);
                await _db.SaveChangesAsync(ct);
                summary.Failed++;
                if (++consecutiveFailures >= MaxConsecutiveFailures)
                {
                    _log.LogError("Stopping batch after {Count} consecutive classification failures", consecutiveFailures);
                    break;
                }
                continue;
            }
            consecutiveFailures = 0;
            summary.TokensUsed += tokens;

            // 2. DECIDE + 3. VERIFY + 4. ACT / ESCALATE + 5. LOG
            var outcome = Apply(r, cls, tokens);
            try
            {
                await _db.SaveChangesAsync(ct);
            }
            catch (DbUpdateConcurrencyException)
            {
                // Record.Status is a concurrency token: an overlapping run got here first, and all of our
                // changes for this record (including any archive copy) were rolled back.
                _log.LogWarning("Record {Id} was already processed by another run", r.ExternalId);
                continue;
            }

            summary.Processed++;
            switch (outcome)
            {
                case AgentAction.Archive: summary.Archived++; break;
                case AgentAction.Review: summary.Review++; break;
                default: summary.Kept++; break;
            }
        }

        _log.LogInformation("Run complete: {@Summary}", summary);
        return summary;
    }

    /// <summary>Stages every change for one record on the context. The caller commits them together.</summary>
    private AgentAction Apply(Record r, ClassificationResult cls, int tokens)
    {
        var category = Enum.TryParse<DataCategory>(cls.Category, out var c) ? c : DataCategory.Unknown;
        var retention = Enum.TryParse<RetentionClass>(cls.RetentionClass, out var rc) ? rc : RetentionClass.Unknown;

        r.Category = category;
        r.RetentionClass = retention;
        r.Confidence = cls.Confidence;
        r.ClassificationReason = cls.Reason;

        var action = RetentionRules.Decide(r, category, retention, cls.Confidence);
        var detail = cls.Reason;

        if (action == AgentAction.Archive)
        {
            var allowed = RetentionRules.VerifyArchive(r, category, retention, out var verdict);
            detail = $"{cls.Reason} | {verdict}";
            if (!allowed) action = AgentAction.Review;
        }

        switch (action)
        {
            case AgentAction.Archive:
                r.Status = RecordStatus.Archived;
                _db.ArchivedRecords.Add(ToArchived(r, detail));
                AddAudit(r, "Archived", detail, cls.Confidence, tokens);
                break;
            case AgentAction.Review:
                r.Status = RecordStatus.NeedsReview;
                _db.ReviewItems.Add(new ReviewItem { RecordId = r.Id, Reason = detail });
                AddAudit(r, "Review", detail, cls.Confidence, tokens);
                break;
            default:
                r.Status = RecordStatus.Classified;
                AddAudit(r, "Kept", detail, cls.Confidence, tokens);
                break;
        }
        return action;
    }

    private static ArchivedRecord ToArchived(Record r, string reason) => new()
    {
        OriginalRecordId = r.Id,
        ExternalId = r.ExternalId,
        Type = r.Type,
        Title = r.Title,
        Content = r.Content,
        CreatedUtc = r.CreatedUtc,
        Category = r.Category,
        RetentionClass = r.RetentionClass,
        ArchivedUtc = DateTime.UtcNow,
        ArchiveReason = reason
    };

    private void AddAudit(Record r, string action, string detail, double? confidence, int tokens) =>
        _db.AuditLogs.Add(new AuditLog
        {
            RecordId = r.Id,
            Action = action,
            Detail = detail,
            Confidence = confidence,
            TokensUsed = tokens
        });
}

public class RunSummary
{
    /// <summary>Records that reached an outcome: Archived + Kept + Review.</summary>
    public int Processed { get; set; }
    public int Archived { get; set; }
    public int Kept { get; set; }
    public int Review { get; set; }
    /// <summary>Records left Pending because the classifier call failed.</summary>
    public int Failed { get; set; }
    public int TokensUsed { get; set; }
}
