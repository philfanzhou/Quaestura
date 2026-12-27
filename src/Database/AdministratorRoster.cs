using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Npgsql;

namespace Quaestura.Database;

public sealed record AdministratorRoster(Guid Revision, string[] UserIds)
{
    public bool Includes(string id) => UserIds.Contains(id, StringComparer.OrdinalIgnoreCase);
}

public interface IAdministratorReader
{
    Task<AdministratorRoster> ReadAsync(CancellationToken ct);
}

/// <summary>Separate control schema, outside the catalog's verified public EF baseline.</summary>
public sealed class AdministratorStore : IAdministratorReader
{
    private string? _connection;
    private AdministratorRoster? _initial;

    public async Task InitializeAsync(string? connection, string[] legacy, CancellationToken ct)
    {
        var seed = legacy.Where(id => !string.IsNullOrWhiteSpace(id))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        _connection = connection;
        _initial = new(Guid.NewGuid(), seed);
        if (connection is null) return; // Non-relational test hosts only.
        await using var db = new NpgsqlConnection(connection);
        await db.OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        await using var migrate = new NpgsqlCommand("""
            SELECT pg_advisory_xact_lock(4927118041001);
            CREATE SCHEMA IF NOT EXISTS quaestura_control;
            CREATE TABLE IF NOT EXISTS quaestura_control.administrators (
                singleton boolean PRIMARY KEY CHECK (singleton),
                revision uuid NOT NULL, user_ids text[] NOT NULL
            );
            CREATE TABLE IF NOT EXISTS quaestura_control.administrator_audit (
                revision uuid PRIMARY KEY, changed_at timestamptz NOT NULL DEFAULT now(),
                actor text NOT NULL, subject text NOT NULL, granted boolean NOT NULL
            );
            INSERT INTO quaestura_control.administrators VALUES (true, @revision, @ids)
            ON CONFLICT (singleton) DO UPDATE SET revision=excluded.revision, user_ids=excluded.user_ids
            WHERE cardinality(quaestura_control.administrators.user_ids)=0 AND cardinality(excluded.user_ids)>0;
            """, db, tx);
        migrate.Parameters.AddWithValue("revision", _initial.Revision);
        migrate.Parameters.AddWithValue("ids", seed);
        await migrate.ExecuteNonQueryAsync(ct);
        await tx.CommitAsync(ct);
    }

    public async Task<AdministratorRoster> ReadAsync(CancellationToken ct)
    {
        if (_connection is null) return _initial ?? throw new InvalidOperationException();
        await using var db = new NpgsqlConnection(_connection);
        await db.OpenAsync(ct);
        await using var command = new NpgsqlCommand(
            "SELECT revision, user_ids FROM quaestura_control.administrators WHERE singleton", db);
        await using var reader = await command.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct)) throw new InvalidOperationException("Administrator roster missing.");
        return new(reader.GetGuid(0), reader.GetFieldValue<string[]>(1));
    }

    public async Task<AdministratorRoster?> ChangeAsync(AdministratorRoster current, string actor,
        string subject, bool grant, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(actor) || string.IsNullOrWhiteSpace(subject)
            || subject.Length > 256 || subject != subject.Trim() || subject.Any(char.IsControl)
            || (current.UserIds.Length == 0 ? !StringComparer.OrdinalIgnoreCase.Equals(subject, actor) : !current.Includes(actor))
            || current.Includes(subject) == grant || (!grant && current.UserIds.Length == 1))
            return null;
        var next = new AdministratorRoster(Guid.NewGuid(), grant ? [.. current.UserIds, subject]
            : current.UserIds.Where(id => !StringComparer.OrdinalIgnoreCase.Equals(id, subject)).ToArray());
        if (_connection is null)
            return ReferenceEquals(Interlocked.CompareExchange(ref _initial, next, current), current) ? next : null;

        await using var db = new NpgsqlConnection(_connection);
        await db.OpenAsync(ct);
        await using var command = new NpgsqlCommand("""
            WITH changed AS (
                UPDATE quaestura_control.administrators SET revision=@next, user_ids=@ids
                WHERE singleton AND revision=@expected AND user_ids=@previous RETURNING revision
            )
            INSERT INTO quaestura_control.administrator_audit (revision, actor, subject, granted)
            SELECT revision, @actor, @subject, @grant FROM changed
            """, db);
        command.Parameters.AddWithValue("expected", current.Revision);
        command.Parameters.AddWithValue("previous", current.UserIds);
        command.Parameters.AddWithValue("next", next.Revision);
        command.Parameters.AddWithValue("ids", next.UserIds);
        command.Parameters.AddWithValue("actor", actor);
        command.Parameters.AddWithValue("subject", subject);
        command.Parameters.AddWithValue("grant", grant);
        return await command.ExecuteNonQueryAsync(ct) == 1 ? next : null;
    }
}
