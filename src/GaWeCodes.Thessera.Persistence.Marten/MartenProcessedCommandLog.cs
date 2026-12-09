using GaWeCodes.Thessera.Core.Persistence;
using Marten;
using Weasel.Postgresql;
using Weasel.Postgresql.Tables;

namespace GaWeCodes.Thessera.Persistence.Marten;

internal sealed class MartenProcessedCommandLog(IDocumentSession session) : IProcessedCommandLog
{
    public const string TableName = "thessera_marten_processed_commands";

    private string QualifiedTableName => $"{session.DocumentStore.Options.DatabaseSchemaName}.{TableName}";

    public static Table CreateTable(string schemaName)
    {
        var table = new Table(new PostgresqlObjectName(schemaName, TableName, SchemaUtils.IdentifierUsage.General));
        table.AddColumn<Guid>("command_id").AsPrimaryKey();
        table.AddColumn<DateTimeOffset>("processed_at").NotNull();
        table.Indexes.Add(new IndexDefinition($"ix_{TableName}_processed_at") { Columns = ["processed_at"] });
        return table;
    }

    public async Task<bool> ContainsAsync(Guid commandId, CancellationToken cancellationToken)
    {
        var found = await session.AdvancedSql.QueryAsync<bool>(
            $"select exists(select 1 from {QualifiedTableName} where command_id = ?)",
            cancellationToken,
            commandId).ConfigureAwait(false);

        return found.Count > 0 && found[0];
    }

    public void Record(Guid commandId, DateTimeOffset processedAt) =>
        session.QueueSqlCommand(
            $"insert into {QualifiedTableName} (command_id, processed_at) values (?, ?)",
            commandId,
            processedAt.ToUniversalTime());

    public async Task RefreshAsync(Guid commandId, DateTimeOffset processedAt, CancellationToken cancellationToken)
    {
        var latest = processedAt.ToUniversalTime();

        session.QueueSqlCommand(
            $"update {QualifiedTableName} set processed_at = ? where command_id = ? and processed_at < ?",
            latest,
            commandId,
            latest);

        await session.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task PurgeAsync(DateTimeOffset processedBefore, CancellationToken cancellationToken)
    {
        session.QueueSqlCommand(
            $"delete from {QualifiedTableName} where processed_at < ?",
            processedBefore.ToUniversalTime());

        await session.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }
}
