using ArchiveAgent.Core.Ai;
using ArchiveAgent.Core.Data;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace ArchiveAgent.Tests;

/// <summary>
/// A throwaway SQLite in-memory database per test. SQLite (unlike the EF InMemory provider)
/// supports transactions and ExecuteUpdate/ExecuteDelete, so it exercises the real code paths.
/// Keep the connection open for the lifetime of the test or the in-memory DB is dropped.
/// </summary>
public sealed class TestDb : IDisposable
{
    private readonly SqliteConnection _conn;
    public ArchiveDbContext Db { get; }

    public TestDb()
    {
        _conn = new SqliteConnection("DataSource=:memory:");
        _conn.Open();
        Db = NewContext();
        Db.Database.EnsureCreated();
    }

    /// <summary>A second context on the same database, standing in for another process.</summary>
    public ArchiveDbContext NewContext() =>
        new(new DbContextOptionsBuilder<ArchiveDbContext>().UseSqlite(_conn).Options);

    public void Dispose()
    {
        Db.Dispose();
        _conn.Dispose();
    }
}

/// <summary>A fake Claude client whose reply is computed per call (1-based), so tests can fail or interfere mid-run.</summary>
public sealed class ScriptedClaudeClient : IClaudeClient
{
    private readonly Func<int, string> _reply;
    public int Calls { get; private set; }
    public ScriptedClaudeClient(Func<int, string> reply) => _reply = reply;

    public Task<ClaudeResponse> CompleteAsync(string system, string userMessage, CancellationToken ct = default)
        => Task.FromResult(new ClaudeResponse(_reply(++Calls), InputTokens: 10, OutputTokens: 5));
}

/// <summary>A fake Claude client that returns a canned JSON response — no network, no cost.</summary>
public sealed class FakeClaudeClient : IClaudeClient
{
    private readonly string _json;
    public FakeClaudeClient(string json) => _json = json;

    public Task<ClaudeResponse> CompleteAsync(string system, string userMessage, CancellationToken ct = default)
        => Task.FromResult(new ClaudeResponse(_json, InputTokens: 10, OutputTokens: 5));
}
