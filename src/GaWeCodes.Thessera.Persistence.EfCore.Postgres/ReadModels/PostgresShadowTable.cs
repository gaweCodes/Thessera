using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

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
/// unchanged. The swap also carries over the owner, the privileges, the comment, the storage
/// parameters and the replica identity of the live table. The read model has to be the only entity
/// of its table, without owned or complex types; <see cref="BeginAsync"/> refuses a table that a
/// foreign key or view involves, or that has triggers, rules, row-level security, column
/// privileges, publication membership by name, partitions or inheritance, since the shadow could
/// not carry them over.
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
    /// The live table does not exist, has a serial column whose sequence the shadow would share, or
    /// has anything else the shadow could not carry over.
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

        var refusal = await _context.Database.SqlQuery<string>(
            $"""
            SELECT CASE
                WHEN c.relkind = 'p' OR EXISTS (SELECT 1 FROM pg_inherits WHERE inhrelid = c.oid OR inhparent = c.oid)
                    THEN 'is partitioned or takes part in table inheritance'
                WHEN c.relrowsecurity OR EXISTS (SELECT 1 FROM pg_policy WHERE polrelid = c.oid)
                    THEN 'has row-level security'
                WHEN EXISTS (SELECT 1 FROM pg_trigger WHERE tgrelid = c.oid AND NOT tgisinternal)
                    THEN 'has triggers'
                WHEN EXISTS (SELECT 1 FROM pg_rewrite WHERE ev_class = c.oid)
                    THEN 'has rules'
                WHEN EXISTS (SELECT 1 FROM pg_attribute WHERE attrelid = c.oid AND attacl IS NOT NULL AND NOT attisdropped)
                    THEN 'has column privileges'
                WHEN EXISTS (SELECT 1 FROM pg_publication_rel WHERE prrelid = c.oid)
                    THEN 'is named by a publication'
                ELSE ''
            END AS "Value"
            FROM pg_class c WHERE c.oid = to_regclass({live})
            """).SingleAsync(cancellationToken).ConfigureAwait(false);

        if (refusal.Length > 0)
        {
            throw Unsupported($"is mapped to {_live}, which {refusal}; the shadow that replaces it would not carry that over");
        }

        var unlogged = await ScalarAsync(_context.Database.SqlQuery<bool>(
            $"SELECT relpersistence = 'u' AS \"Value\" FROM pg_class WHERE oid = to_regclass({live})"), cancellationToken).ConfigureAwait(false);

        var create = "DROP TABLE IF EXISTS " + _shadow + "; CREATE " + (unlogged ? "UNLOGGED " : string.Empty) +
            "TABLE " + _shadow + " (LIKE " + _live + " INCLUDING ALL)";
        await ExecuteAsync(create, cancellationToken).ConfigureAwait(false);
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
    /// a binary <c>COPY</c>; the context tracks none of them. As in <c>SaveChanges</c>, a column the
    /// database generates on insert — through a default or an identity — is left to the database
    /// when the row holds the property's sentinel value.
    /// </remarks>
    public async Task WriteAsync(IEnumerable<TReadModel> rows, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(rows);

        await _context.Database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var connection = (NpgsqlConnection)_context.Database.GetDbConnection();

            if (!_columns.Any(static column => column.IsStoreGenerated))
            {
                await CopyAsync(connection, _columns, rows, cancellationToken).ConfigureAwait(false);
                return;
            }

            foreach (var group in rows.GroupBy(row => string.Concat(_columns.Select(column => column.IsLeftToTheDatabase(row) ? '1' : '0')), StringComparer.Ordinal))
            {
                var columns = _columns.Where(column => !column.IsLeftToTheDatabase(group.First())).ToArray();
                await CopyAsync(connection, columns, group, cancellationToken).ConfigureAwait(false);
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
    /// <exception cref="InvalidOperationException">
    /// The shadow's columns, check constraints or indexes no longer match the live table's.
    /// </exception>
    /// <remarks>
    /// Readers of the table wait only for the renames. Identity columns continue after the highest
    /// value copied. The privileges are granted anew by the owner, whoever granted them before.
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
        ExecuteAsync(_dropShadow, cancellationToken);

    private async Task CopyAsync(
        NpgsqlConnection connection,
        ShadowColumn[] columns,
        IEnumerable<TReadModel> rows,
        CancellationToken cancellationToken)
    {
        var copy = "COPY " + _shadow + " (" + string.Join(", ", columns.Select(static column => Quote(column.Name))) + ") FROM STDIN (FORMAT BINARY)";
        var importer = await connection.BeginBinaryImportAsync(copy, cancellationToken).ConfigureAwait(false);
        await using (importer.ConfigureAwait(false))
        {
            foreach (var row in rows)
            {
                await importer.StartRowAsync(cancellationToken).ConfigureAwait(false);

                foreach (var column in columns)
                {
                    await column.WriteAsync(importer, row, cancellationToken).ConfigureAwait(false);
                }
            }

            await importer.CompleteAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task SwapInTransactionAsync(CancellationToken cancellationToken)
    {
        var transaction = await _context.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await using (transaction.ConfigureAwait(false))
        {
            await ExecuteAsync(_lockBoth, cancellationToken).ConfigureAwait(false);

            var liveIndexes = await IndexesAsync(_live, cancellationToken).ConfigureAwait(false);
            var shadowIndexes = await IndexesAsync(_shadow, cancellationToken).ConfigureAwait(false);

            if (!liveIndexes.Select(static index => index.Definition)
                    .SequenceEqual(shadowIndexes.Select(static index => index.Definition), StringComparer.Ordinal)
                || !string.Equals(
                    await StructureAsync(_live, cancellationToken).ConfigureAwait(false),
                    await StructureAsync(_shadow, cancellationToken).ConfigureAwait(false),
                    StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    $"The columns, check constraints or indexes of {_shadow} no longer match those of {_live}, so the live table changed during the rebuild. Run the rebuild again.");
            }

            var carryOver = await CarryOverAsync(cancellationToken).ConfigureAwait(false);

            var swap = new StringBuilder()
                .Append("DROP TABLE ").Append(_live).Append("; ")
                .Append("ALTER TABLE ").Append(_shadow).Append(" RENAME TO ").Append(Quote(_liveName)).Append("; ");

            foreach (var (live, shadow) in liveIndexes.Zip(shadowIndexes))
            {
                swap.Append("ALTER INDEX ").Append(Qualified(_schema, shadow.Name))
                    .Append(" RENAME TO ").Append(Quote(live.Name)).Append("; ");
            }

            foreach (var statement in carryOver)
            {
                swap.Append(statement).Append("; ");
            }

            await ExecuteAsync(swap.ToString(), cancellationToken).ConfigureAwait(false);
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

    private Task<string> StructureAsync(string table, CancellationToken cancellationToken) =>
        _context.Database.SqlQuery<string>(
            $"""
            SELECT COALESCE((
                SELECT string_agg(
                    format('%I %s %s %s %s %s', a.attname, format_type(a.atttypid, a.atttypmod), a.attnotnull,
                        COALESCE(pg_get_expr(d.adbin, d.adrelid), ''), a.attidentity, a.attgenerated),
                    E'\n' ORDER BY a.attnum)
                FROM pg_attribute a LEFT JOIN pg_attrdef d ON d.adrelid = a.attrelid AND d.adnum = a.attnum
                WHERE a.attrelid = to_regclass({table}) AND a.attnum > 0 AND NOT a.attisdropped
            ), '') || E'\n' || COALESCE((
                SELECT string_agg(pg_get_constraintdef(c.oid), E'\n' ORDER BY pg_get_constraintdef(c.oid))
                FROM pg_constraint c
                WHERE c.conrelid = to_regclass({table}) AND c.contype = 'c'
            ), '') AS "Value"
            """).SingleAsync(cancellationToken);

    private async Task<List<string>> CarryOverAsync(CancellationToken cancellationToken)
    {
        var live = _live;
        var shadow = _shadow;

        return await _context.Database.SqlQuery<string>(
            $"""
            WITH live AS (
                SELECT oid, relowner, relacl, reloptions, relreplident FROM pg_class WHERE oid = to_regclass({live})
            ), shadow AS (
                SELECT relowner, relacl FROM pg_class WHERE oid = to_regclass({shadow})
            ), statements AS (
                SELECT 1 AS step, format('ALTER TABLE %s OWNER TO %I', {live}, pg_get_userbyid(live.relowner)) AS statement
                FROM live, shadow WHERE live.relowner <> shadow.relowner
                UNION ALL
                SELECT 2, format('REVOKE ALL ON TABLE %s FROM %s', {live}, grantees.grantee)
                FROM (
                    SELECT CASE WHEN a.grantee = 0 THEN 'PUBLIC' ELSE quote_ident(pg_get_userbyid(a.grantee)) END AS grantee
                    FROM shadow, aclexplode(COALESCE(shadow.relacl, acldefault('r', shadow.relowner))) a
                    UNION
                    SELECT quote_ident(pg_get_userbyid(live.relowner)) FROM live
                ) grantees
                UNION ALL
                SELECT 3, format('GRANT %s ON TABLE %s TO %s%s', a.privilege_type, {live},
                    CASE WHEN a.grantee = 0 THEN 'PUBLIC' ELSE quote_ident(pg_get_userbyid(a.grantee)) END,
                    CASE WHEN a.is_grantable THEN ' WITH GRANT OPTION' ELSE '' END)
                FROM live, aclexplode(COALESCE(live.relacl, acldefault('r', live.relowner))) a
                UNION ALL
                SELECT 4, format('COMMENT ON TABLE %s IS %L', {live}, obj_description(live.oid, 'pg_class'))
                FROM live WHERE obj_description(live.oid, 'pg_class') IS NOT NULL
                UNION ALL
                SELECT 5, format('ALTER TABLE %s SET (%s)', {live}, array_to_string(live.reloptions, ', '))
                FROM live WHERE live.reloptions IS NOT NULL
                UNION ALL
                SELECT 6, format('ALTER TABLE %s REPLICA IDENTITY %s', {live}, CASE live.relreplident WHEN 'f' THEN 'FULL' ELSE 'NOTHING' END)
                FROM live WHERE live.relreplident IN ('f', 'n')
                UNION ALL
                SELECT 6, format('ALTER TABLE %s REPLICA IDENTITY USING INDEX %I', {live}, ic.relname)
                FROM live JOIN pg_index i ON i.indrelid = live.oid AND i.indisreplident JOIN pg_class ic ON ic.oid = i.indexrelid
                WHERE live.relreplident = 'i'
            )
            SELECT statement AS "Value" FROM statements ORDER BY step, statement
            """).ToListAsync(cancellationToken).ConfigureAwait(false);
    }

    private Task<int> ExecuteAsync(string sql, CancellationToken cancellationToken) =>
        _context.Database.ExecuteSqlRawAsync(
            sql.Replace("{", "{{", StringComparison.Ordinal).Replace("}", "}}", StringComparison.Ordinal),
            cancellationToken);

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

    private sealed class ShadowColumn(IProperty property, StoreObjectIdentifier table)
    {
        private readonly IClrPropertyGetter _getter = property.GetGetter();
        private readonly Func<object?, object?>? _toProvider = property.GetRelationalTypeMapping().Converter?.ConvertToProvider;
        private readonly string _dataTypeName = property.GetRelationalTypeMapping().StoreTypeNameBase;

        public string Name { get; } = property.GetColumnName(table) ?? property.Name;

        public bool IsStoreGenerated { get; } =
            property.ValueGenerated.HasFlag(ValueGenerated.OnAdd)
            && (property.GetDefaultValueSql(table) is not null
                || property.TryGetDefaultValue(table, out _)
                || property.GetValueGenerationStrategy(table) is NpgsqlValueGenerationStrategy.IdentityByDefaultColumn
                    or NpgsqlValueGenerationStrategy.IdentityAlwaysColumn);

        public static ShadowColumn For(IProperty property, StoreObjectIdentifier table) => new(property, table);

        public bool IsLeftToTheDatabase(TReadModel row) =>
            IsStoreGenerated && property.GetValueComparer().Equals(_getter.GetClrValueUsingContainingEntity(row), property.Sentinel);

        public Task WriteAsync(NpgsqlBinaryImporter importer, TReadModel row, CancellationToken cancellationToken)
        {
            var value = _getter.GetClrValueUsingContainingEntity(row);

            if (value is not null && _toProvider is not null)
            {
                value = _toProvider(value);
            }

            return value is null
                ? importer.WriteNullAsync(cancellationToken)
                : importer.WriteAsync(value, _dataTypeName, cancellationToken);
        }
    }
}
