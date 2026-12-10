using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;

namespace GaWeCodes.Thessera.Persistence.EfCore.Postgres.ReadModels;

/// <summary>
/// The table half of an <c>IStagedReadModelRebuilder</c> for a read model that EF Core maps to one
/// PostgreSQL table: it builds a shadow of the table, fills it, and renames it into place.
/// </summary>
/// <typeparam name="TContext">The context that maps the read model.</typeparam>
/// <typeparam name="TReadModel">The entity stored in the table.</typeparam>
/// <remarks>
/// Create one from the context your rebuilder receives and forward the rebuilder's calls to it. It
/// keeps no state between calls, since the calls of one rebuild may reach different instances.
/// <para>
/// The shadow is created <c>LIKE</c> the live table, including its defaults, constraints and
/// indexes, and the swap restores the original index names, so the schema the migrations know is
/// unchanged. The read model has to be the only entity of its table, without owned or complex
/// types, and no foreign key or view may involve the table; <see cref="BeginAsync"/> refuses it
/// otherwise.
/// </para>
/// </remarks>
public sealed class PostgresShadowTable<TContext, TReadModel>
    where TContext : DbContext
    where TReadModel : class
{
    private const int MaxIdentifierLength = 63;

    private readonly TContext _context;
    private readonly string _liveName;
    private readonly string? _schema;
    private readonly string _live;
    private readonly string _shadow;
    private readonly string _dropShadow;
    private readonly string _lockBoth;
    private readonly ShadowColumn[] _columns;

    /// <summary>
    /// Initializes the shadow table of <typeparamref name="TReadModel"/> in the database of
    /// <paramref name="context"/>.
    /// </summary>
    /// <param name="context">The context the rebuilder received; its connection is used.</param>
    /// <exception cref="ArgumentNullException"><paramref name="context"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">
    /// <typeparamref name="TReadModel"/> is not the only entity of a table of its own with plain
    /// columns.
    /// </exception>
    public PostgresShadowTable(TContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        _context = context;

        var entityType = context.Model.FindEntityType(typeof(TReadModel)) ?? throw Unsupported("is not an entity of the context");
        _liveName = entityType.GetTableName() ?? throw Unsupported("is not mapped to a table");
        _schema = entityType.GetSchema();

        EnsureOwnsItsTable(context.Model, entityType, _liveName, _schema);

        var table = StoreObjectIdentifier.Table(_liveName, _schema);
        _columns = [.. entityType.GetProperties()
            .Where(static property => property.GetComputedColumnSql() is null)
            .Select(property => ShadowColumn.For(property, table))];

        _live = Qualified(_schema, _liveName);
        _shadow = Qualified(_schema, Suffixed(_liveName, "_shadow"));
        _dropShadow = "DROP TABLE IF EXISTS " + _shadow;
        _lockBoth = "LOCK TABLE " + _live + ", " + _shadow + " IN ACCESS EXCLUSIVE MODE";
    }

    /// <summary>
    /// Replaces any shadow an earlier run left behind with an empty copy of the live table.
    /// </summary>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <returns>A task that completes once the empty shadow exists.</returns>
    /// <exception cref="InvalidOperationException">
    /// The live table does not exist, a foreign key or view involves it, or it has a serial column
    /// whose sequence the shadow would share.
    /// </exception>
    public async Task BeginAsync(CancellationToken cancellationToken)
    {
        var live = _live;

        if (!await ScalarAsync(_context.Database.SqlQuery<bool>($"SELECT to_regclass({live}) IS NOT NULL AS \"Value\""), cancellationToken)
            .ConfigureAwait(false))
        {
            throw Unsupported($"is mapped to {_live}, which does not exist");
        }

        if (await ScalarAsync(_context.Database.SqlQuery<bool>(
            $"""
            SELECT EXISTS (
                SELECT 1 FROM pg_constraint
                WHERE contype = 'f' AND (conrelid = to_regclass({live}) OR confrelid = to_regclass({live}))
            ) OR EXISTS (
                SELECT 1 FROM pg_depend d JOIN pg_rewrite r ON r.oid = d.objid
                WHERE d.classid = 'pg_rewrite'::regclass AND d.refobjid = to_regclass({live}) AND r.ev_class <> to_regclass({live})
            ) AS "Value"
            """), cancellationToken).ConfigureAwait(false))
        {
            throw Unsupported($"is mapped to {_live}, which a foreign key or a view involves; a renamed copy would not carry them along");
        }

        if (await ScalarAsync(_context.Database.SqlQuery<bool>(
            $"""
            SELECT EXISTS (
                SELECT 1 FROM pg_attrdef
                WHERE adrelid = to_regclass({live}) AND pg_get_expr(adbin, adrelid) LIKE 'nextval(%'
            ) AS "Value"
            """), cancellationToken).ConfigureAwait(false))
        {
            throw Unsupported($"is mapped to {_live}, which has a serial column; a copy would share its sequence, so use an identity column");
        }

        var create = "DROP TABLE IF EXISTS " + _shadow + "; CREATE TABLE " + _shadow + " (LIKE " + _live + " INCLUDING ALL)";
        await _context.Database.ExecuteSqlRawAsync(create, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Copies rows into the shadow.
    /// </summary>
    /// <param name="rows">The rows to add, typically those one aggregate contributes.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <returns>A task that completes once the rows are in the shadow.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="rows"/> is <see langword="null"/>.</exception>
    /// <remarks>
    /// The values are read through the entity's mapping, value converters included, and written with
    /// a binary <c>COPY</c>; the context tracks none of them.
    /// </remarks>
    public async Task WriteAsync(IEnumerable<TReadModel> rows, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(rows);

        var copy = "COPY " + _shadow + " (" + string.Join(", ", _columns.Select(static column => Quote(column.Name))) + ") FROM STDIN (FORMAT BINARY)";

        await _context.Database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var connection = (NpgsqlConnection)_context.Database.GetDbConnection();
            var importer = await connection.BeginBinaryImportAsync(copy, cancellationToken).ConfigureAwait(false);
            await using (importer.ConfigureAwait(false))
            {
                foreach (var row in rows)
                {
                    await importer.StartRowAsync(cancellationToken).ConfigureAwait(false);

                    foreach (var column in _columns)
                    {
                        await column.WriteAsync(importer, row, cancellationToken).ConfigureAwait(false);
                    }
                }

                await importer.CompleteAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            await _context.Database.CloseConnectionAsync().ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Drops the live table and renames the shadow into its place, in one transaction.
    /// </summary>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <returns>A task that completes once the shadow is the live table.</returns>
    /// <exception cref="InvalidOperationException">The shadow's indexes no longer match the live table's.</exception>
    /// <remarks>
    /// Readers of the table wait only for the renames. Identity columns continue after the highest
    /// value copied.
    /// </remarks>
    public Task SwapAsync(CancellationToken cancellationToken) =>
        _context.Database.CreateExecutionStrategy().ExecuteAsync(
            this,
            static async (_, table, token) =>
            {
                await table.SwapInTransactionAsync(token).ConfigureAwait(false);
                return true;
            },
            null,
            cancellationToken);

    /// <summary>
    /// Drops the shadow, if there is one.
    /// </summary>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <returns>A task that completes once no shadow is left.</returns>
    public Task AbortAsync(CancellationToken cancellationToken) =>
        _context.Database.ExecuteSqlRawAsync(_dropShadow, cancellationToken);

    private async Task SwapInTransactionAsync(CancellationToken cancellationToken)
    {
        var transaction = await _context.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await using (transaction.ConfigureAwait(false))
        {
            await _context.Database.ExecuteSqlRawAsync(_lockBoth, cancellationToken).ConfigureAwait(false);

            var liveIndexes = await IndexesAsync(_live, cancellationToken).ConfigureAwait(false);
            var shadowIndexes = await IndexesAsync(_shadow, cancellationToken).ConfigureAwait(false);

            if (!liveIndexes.Select(static index => index.Definition)
                .SequenceEqual(shadowIndexes.Select(static index => index.Definition), StringComparer.Ordinal))
            {
                throw new InvalidOperationException(
                    $"The indexes of {_shadow} no longer match those of {_live}, so the live table changed during the rebuild. Run the rebuild again.");
            }

            var swap = new StringBuilder()
                .Append("DROP TABLE ").Append(_live).Append("; ")
                .Append("ALTER TABLE ").Append(_shadow).Append(" RENAME TO ").Append(Quote(_liveName)).Append("; ");

            foreach (var (live, shadow) in liveIndexes.Zip(shadowIndexes))
            {
                swap.Append("ALTER INDEX ").Append(Qualified(_schema, shadow.Name))
                    .Append(" RENAME TO ").Append(Quote(live.Name)).Append("; ");
            }

            var statements = swap.ToString();
            await _context.Database.ExecuteSqlRawAsync(statements, cancellationToken).ConfigureAwait(false);
            await ContinueIdentitiesAsync(cancellationToken).ConfigureAwait(false);

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task<ShadowIndex[]> IndexesAsync(string table, CancellationToken cancellationToken)
    {
        var rows = await _context.Database.SqlQuery<string>(
            $"""
            SELECT definition || E'\n' || name AS "Value"
            FROM (
                SELECT ic.relname AS name, substring(pg_get_indexdef(i.indexrelid) FROM ' USING .*$') AS definition
                FROM pg_index i JOIN pg_class ic ON ic.oid = i.indexrelid
                WHERE i.indrelid = to_regclass({table})
            ) indexes
            ORDER BY definition, name
            """).ToListAsync(cancellationToken).ConfigureAwait(false);

        return [.. rows.Select(static row => row.Split('\n', 2)).Select(static parts => new ShadowIndex(parts[1], parts[0]))];
    }

    private async Task ContinueIdentitiesAsync(CancellationToken cancellationToken)
    {
        var live = _live;
        var identities = await _context.Database.SqlQuery<string>(
            $"""
            SELECT attname AS "Value" FROM pg_attribute
            WHERE attrelid = to_regclass({live}) AND attidentity <> '' AND NOT attisdropped
            """).ToListAsync(cancellationToken).ConfigureAwait(false);

        foreach (var column in identities)
        {
            var continueIdentity = "SELECT setval(pg_get_serial_sequence({0}, {1}), COALESCE(MAX(" + Quote(column) + "), 0) + 1, false) FROM " + _live;
            await _context.Database.ExecuteSqlRawAsync(
                continueIdentity,
                [_live, column],
                cancellationToken).ConfigureAwait(false);
        }
    }

    private static Task<bool> ScalarAsync(IQueryable<bool> query, CancellationToken cancellationToken) =>
        query.SingleAsync(cancellationToken);

    private static void EnsureOwnsItsTable(IModel model, IEntityType entityType, string tableName, string? schema)
    {
        if (entityType.IsOwned() || entityType.GetNavigations().Any(static navigation => navigation.TargetEntityType.IsOwned()))
        {
            throw Unsupported("uses owned types");
        }

        if (entityType.GetComplexProperties().Any())
        {
            throw Unsupported("uses complex types");
        }

        if (model.GetEntityTypes().Any(other => other != entityType && other.GetTableName() == tableName && other.GetSchema() == schema))
        {
            throw Unsupported("shares its table with another entity type");
        }

        if (entityType.GetProperties().FirstOrDefault(static property => property.IsShadowProperty()) is { } shadowProperty)
        {
            throw Unsupported($"has the shadow property '{shadowProperty.Name}', which a rebuilt row cannot supply");
        }
    }

    private static InvalidOperationException Unsupported(string reason) =>
        new($"{typeof(TReadModel)} {reason}, so PostgresShadowTable cannot rebuild it beside the live table.");

    private static string Suffixed(string name, string suffix)
    {
        if (name.Length + suffix.Length <= MaxIdentifierLength)
        {
            return name + suffix;
        }

        var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(name)))[..8];
        return $"{name[..(MaxIdentifierLength - suffix.Length - hash.Length - 1)]}_{hash}{suffix}";
    }

    private static string Qualified(string? schema, string name) =>
        schema is null ? Quote(name) : Quote(schema) + "." + Quote(name);

    private static string Quote(string identifier) => "\"" + identifier.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";

    private sealed record ShadowIndex(string Name, string Definition);

    private sealed class ShadowColumn(string name, IClrPropertyGetter getter, Func<object?, object?>? toProvider, string dataTypeName)
    {
        public string Name { get; } = name;

        public static ShadowColumn For(IProperty property, StoreObjectIdentifier table)
        {
            var mapping = property.GetRelationalTypeMapping();

            return new ShadowColumn(
                property.GetColumnName(table) ?? property.Name,
                property.GetGetter(),
                mapping.Converter?.ConvertToProvider,
                mapping.StoreTypeNameBase);
        }

        public Task WriteAsync(NpgsqlBinaryImporter importer, TReadModel row, CancellationToken cancellationToken)
        {
            var value = getter.GetClrValueUsingContainingEntity(row);

            if (value is not null && toProvider is not null)
            {
                value = toProvider(value);
            }

            return value is null
                ? importer.WriteNullAsync(cancellationToken)
                : importer.WriteAsync(value, dataTypeName, cancellationToken);
        }
    }
}
