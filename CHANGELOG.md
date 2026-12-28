# Changelog

## Unreleased: review fixes, 2026-12-27

The full solution has not been built or tested with the .NET SDK on these changes yet. CI does that.

### Safety rules

- **PII no longer depends only on the model's label.** The new `PiiScreen` looks for email addresses,
  US phone numbers, US social security numbers and payment card numbers before any archive. A match
  goes to review. It cannot detect names or postal addresses.
- **Financial records need at least SevenYear retention to be archived.** This was only stated in the
  prompt before. With the current `Decide` rule, no Financial record is archived automatically.
- **An unknown retention class goes to review** instead of being kept silently.
- **`RecordArchiver` skips unclassified records and records waiting for review.** Either may hold PII
  that nobody has identified. This is stricter than the original stored procedure.

### Reliability

- **Each record is saved on its own, together with its audit row.** Previously the archive was
  committed first, and one failed API call could end the batch and lose unsaved results.
- **A failed classification leaves the record Pending**, writes a `Failed` audit row and is counted in
  `RunSummary.Failed`. Three failures in a row stop the batch.
- **Overlapping runs cannot archive the same record twice.** `Record.Status` is now a concurrency
  token. This needs no database change.
- **Review items and audit rows give the rule that blocked the archive**, not only the model's reason.

### Claude client

- Default model is now `claude-sonnet-5-6`, with `Effort: low` and `MaxTokens: 4096`, because
  thinking counts toward the limit. To go back, set `Claude:Model` to `claude-sonnet-4-6`.
- `temperature` is no longer sent, because current models reject it.
- Replies that start with a thinking block, or contain no text, are handled. No text means review.
- Connection failures are retried, as 429 and 5xx already were.
- The whole record is sent as JSON, so its contents cannot break the request format. The title is now
  included. Tokens from rejected attempts are counted.

### API

- `POST /pipeline/run` limits `batchSize` to 1-200.
