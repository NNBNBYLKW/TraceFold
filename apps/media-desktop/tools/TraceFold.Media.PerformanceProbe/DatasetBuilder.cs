using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using TraceFold.Media.Application.Settings;
using TraceFold.Media.Infrastructure.Persistence;

namespace TraceFold.Media.PerformanceProbe;

internal sealed class ProbeContextFactory : IDbContextFactory<MediaDesktopDbContext>
{
    private readonly DbContextOptions<MediaDesktopDbContext> options;
    internal ProbeContextFactory(string database, bool readOnly)
    {
        var connection = new SqliteConnectionStringBuilder
        {
            DataSource = database, Mode = readOnly ? SqliteOpenMode.ReadOnly : SqliteOpenMode.ReadWriteCreate,
            Pooling = false, ForeignKeys = true, DefaultTimeout = 30
        };
        options = new DbContextOptionsBuilder<MediaDesktopDbContext>().UseSqlite(connection.ToString()).Options;
    }
    public MediaDesktopDbContext CreateDbContext() => new(options);
    public Task<MediaDesktopDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default)
    { cancellationToken.ThrowIfCancellationRequested(); return Task.FromResult(CreateDbContext()); }
}

internal sealed record SyntheticRow(int Index, Guid Id, string Filename, string? DisplayName, string RelativePath,
    long Size, string Sha256, DateTimeOffset Created, Guid[] Authors, Guid[] Tags, Guid? Series);
internal sealed record PreparedDataset(int Scale, string Root, string Library, string Database,
    SyntheticRow[] Rows, ProbeContextFactory ReadFactory, object Preparation);

internal static class DatasetBuilder
{
    internal static Guid Identity(int scale, int kind, int index) => new($"b0000000-{scale:x4}-{kind:x4}-0000-{index:x12}");
    private static readonly DateTimeOffset Epoch = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    internal static async Task<PreparedDataset> CreateAsync(OwnedRun run, int scale, CancellationToken cancellationToken)
    {
        var total = Stopwatch.StartNew();
        var root = OwnedRun.Child(run.DataRoot, "scale-" + scale);
        var database = OwnedRun.Child(root, "synthetic.db");
        OwnedRun.RequireNoReparse(database);
        if (Directory.Exists(root) || File.Exists(root)) throw new IOException("Dataset leaf already exists.");
        Directory.CreateDirectory(root);
        OwnedRun.WriteNew(OwnedRun.Child(root, ".owner.json"), JsonSerializer.SerializeToUtf8Bytes(new
            { owner = "TraceFold.Media.PerformanceProbe/v1", run.Nonce, scale, synthetic = true }));
        var library = OwnedRun.Child(root, "library"); var inbox = OwnedRun.Child(root, "inbox"); var work = OwnedRun.Child(root, "work");
        foreach (var folder in new[] { library, inbox, work }) Directory.CreateDirectory(folder);
        for (var bucket = 0; bucket < 16; bucket++) Directory.CreateDirectory(OwnedRun.Child(library, $"bucket-{bucket:D2}"));
        var fileWatch = Stopwatch.StartNew();
        var rows = new SyntheticRow[scale]; long payloadBytes = 0;
        for (var i = 1; i <= scale; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var filename = $"synthetic-{i:D6}.bin";
            var relative = $"bucket-{i % 16:D2}/{filename}";
            var content = Encoding.UTF8.GetBytes($"TraceFold synthetic availability placeholder v1; scale={scale}; item={i:D6}; NOT an image/decode/UI fixture.\n");
            payloadBytes += content.Length;
            if (payloadBytes > 4 * 1024 * 1024) throw new IOException("Synthetic payload budget exceeded.");
            OwnedRun.WriteNew(OwnedRun.Child(library, relative), content);
            var authors = new List<Guid> { Identity(scale, 2, i % 10) };
            if (i % 2 == 0) authors.Add(Identity(scale, 2, 10));
            var tags = new List<Guid> { Identity(scale, 4, i % 8) };
            if (i % 3 == 0) tags.Add(Identity(scale, 4, 8));
            rows[i - 1] = new(i, Identity(scale, 1, i), filename,
                i % 5 == 0 ? null : i % 4 == 0 ? $"合成中文-{i:D6}" : $"Synthetic item {i:D6}",
                relative, content.Length, Convert.ToHexString(SHA256.HashData(content)).ToLowerInvariant(), Epoch.AddSeconds(i),
                authors.ToArray(), tags.ToArray(), i % 7 == 0 ? null : Identity(scale, 3, i % 4));
        }
        fileWatch.Stop(); run.CheckBudget();
        if (File.Exists(database)) throw new IOException("Database must be new.");
        var factory = new ProbeContextFactory(database, readOnly: false);
        string[] migrations; string schema; string journal; string sqliteVersion; double migrationMs; double seedMs;
        long databasePageBudgetBytes;
        await using (var context = factory.CreateDbContext())
        {
            var migrationWatch = Stopwatch.StartNew();
            await context.Database.OpenConnectionAsync(cancellationToken);
            var connection = (SqliteConnection)context.Database.GetDbConnection();
            await RequireForeignKeysAsync(connection, cancellationToken);
            var pageSize = Convert.ToInt64(await ScalarAsync(connection, "PRAGMA page_size;", cancellationToken));
            databasePageBudgetBytes = scale == 10000 ? 32L * 1024 * 1024 : 12L * 1024 * 1024;
            var maxPages = databasePageBudgetBytes / pageSize;
            var accepted = Convert.ToInt64(await ScalarAsync(connection, $"PRAGMA max_page_count={maxPages};", cancellationToken));
            if (accepted != maxPages) throw new IOException("New DB page budget was not accepted.");
            // Current product migrations, not EnsureCreated or a copied schema. Never suppress pending-model checks.
            await context.Database.MigrateAsync(cancellationToken);
            migrations = (await context.Database.GetAppliedMigrationsAsync(cancellationToken)).ToArray();
            if (migrations.Length == 0 || (await context.Database.GetPendingMigrationsAsync(cancellationToken)).Any())
                throw new InvalidDataException("Migrations incomplete.");
            await RequireForeignKeysAsync(connection, cancellationToken);
            migrationWatch.Stop(); migrationMs = migrationWatch.Elapsed.TotalMilliseconds;
            run.CheckBudget();
            var seedWatch = Stopwatch.StartNew();
            await SeedAsync(connection, scale, rows, cancellationToken);
            seedWatch.Stop(); seedMs = seedWatch.Elapsed.TotalMilliseconds;
            await using (var check = connection.CreateCommand())
            {
                check.CommandText = "PRAGMA foreign_key_check;";
                await using var reader = await check.ExecuteReaderAsync(cancellationToken);
                if (await reader.ReadAsync(cancellationToken)) throw new InvalidDataException("Foreign-key check failed.");
            }
            if (!string.Equals(Convert.ToString(await ScalarAsync(connection, "PRAGMA quick_check;", cancellationToken)), "ok", StringComparison.Ordinal))
                throw new InvalidDataException("SQLite quick_check failed.");
            journal = Convert.ToString(await ScalarAsync(connection, "PRAGMA journal_mode;", cancellationToken)) ?? "Unknown";
            sqliteVersion = Convert.ToString(await ScalarAsync(connection, "SELECT sqlite_version();", cancellationToken)) ?? "Unknown";
            await using var schemaCommand = connection.CreateCommand();
            schemaCommand.CommandText = "SELECT sql FROM sqlite_master WHERE sql IS NOT NULL ORDER BY type,name;";
            await using var schemaReader = await schemaCommand.ExecuteReaderAsync(cancellationToken);
            var definitions = new List<string>();
            while (await schemaReader.ReadAsync(cancellationToken)) definitions.Add(schemaReader.GetString(0));
            schema = string.Join(";\n", definitions) + ";\n";
        }
        var settingsWatch = Stopwatch.StartNew();
        var folders = new LibraryFolders(inbox, library, work);
        var settings = new EfDirectorySettingsStore(factory);
        await settings.SaveAsync(folders, cancellationToken);
        if (await settings.LoadAsync(cancellationToken) != folders) throw new InvalidDataException("Real settings store round trip failed.");
        settingsWatch.Stop();
        OwnedRun.WriteNew(OwnedRun.Child(root, "schema.sql"), Encoding.UTF8.GetBytes(schema));
        OwnedRun.WriteNew(OwnedRun.Child(root, "dataset-manifest.json"), JsonSerializer.SerializeToUtf8Bytes(new
            { algorithm = "B0 synthetic metadata v1", scale, payload = "Unique real .bin placeholder files, not image/decode fixtures", rows }, OwnedRun.JsonOptions));
        run.CheckBudget(); total.Stop();
        var generated = OwnedRun.EnumerateSafe(root).ToArray();
        var preparation = new
        {
            scale, root, database, library, synthetic = true, itemCount = scale, authorTerms = 11, seriesTerms = 4, tagTerms = 9,
            authorLinks = scale + scale / 2, tagLinks = scale + scale / 3, seriesLinks = scale - scale / 7,
            payloadFiles = scale, payloadBytes, generatedFiles = generated.Length, generatedBytes = generated.Sum(p => new FileInfo(p).Length),
            timingMs = new { files = fileWatch.Elapsed.TotalMilliseconds, migrations = migrationMs, seed = seedMs,
                settings = settingsWatch.Elapsed.TotalMilliseconds, total = total.Elapsed.TotalMilliseconds },
            migrations, journalMode = journal, sqliteVersion, schemaFile = "schema.sql", foreignKeys = "ON; foreign_key_check empty", quickCheck = "ok",
            sqliteMainPageBudgetBytes = databasePageBudgetBytes, schemaSha256 = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(schema))).ToLowerInvariant()
        };
        run.Json($"preparation-{scale}.json", preparation);
        return new(scale, root, library, database, rows, new ProbeContextFactory(database, readOnly: true), preparation);
    }

    private static async Task RequireForeignKeysAsync(SqliteConnection connection, CancellationToken cancellationToken)
    {
        if (Convert.ToInt64(await ScalarAsync(connection, "PRAGMA foreign_keys;", cancellationToken)) != 1)
            throw new InvalidDataException("Foreign keys must remain ON.");
    }
    private static async Task<object?> ScalarAsync(SqliteConnection connection, string sql, CancellationToken cancellationToken)
    { await using var command = connection.CreateCommand(); command.CommandText = sql; return await command.ExecuteScalarAsync(cancellationToken); }

    private static SqliteCommand Command(SqliteConnection connection, SqliteTransaction transaction, string sql, params string[] parameters)
    {
        var command = connection.CreateCommand(); command.Transaction = transaction; command.CommandText = sql;
        foreach (var name in parameters) command.Parameters.Add(new SqliteParameter(name, DBNull.Value));
        return command;
    }
    private static void Values(SqliteCommand command, params object?[] values)
    { for (var i = 0; i < values.Length; i++) command.Parameters[i].Value = values[i] ?? DBNull.Value; }

    private static async Task SeedAsync(SqliteConnection connection, int scale, SyntheticRow[] rows, CancellationToken cancellationToken)
    {
        using var transaction = connection.BeginTransaction();
        await using var terms = Command(connection, transaction,
            "INSERT INTO taxonomy_terms(id,kind,display_name,normalized_name,created_at_utc,updated_at_utc) VALUES($id,$kind,$display,$normalized,$created,$updated);",
            "$id", "$kind", "$display", "$normalized", "$created", "$updated");
        foreach (var (kind, name, count) in new[] { (2, "author", 11), (3, "series", 4), (4, "tag", 9) })
            for (var i = 0; i < count; i++)
            {
                var display = $"Synthetic {name} {i:D2} 合成";
                Values(terms, Identity(scale, kind, i), name, display, display.ToUpperInvariant(), Epoch, Epoch);
                await terms.ExecuteNonQueryAsync(cancellationToken);
            }
        await using var assets = Command(connection, transaction,
            "INSERT INTO media_assets(id,media_kind,actual_filename,relative_path,normalized_relative_path,display_name,size,sha256,series_id,metadata_version,created_at_utc,updated_at_utc) VALUES($id,$kind,$filename,$relative,$normalized,$display,$size,$sha,$series,$version,$created,$updated);",
            "$id", "$kind", "$filename", "$relative", "$normalized", "$display", "$size", "$sha", "$series", "$version", "$created", "$updated");
        await using var authors = Command(connection, transaction,
            "INSERT INTO media_asset_authors(media_asset_id,author_id,ordinal) VALUES($asset,$term,$ordinal);", "$asset", "$term", "$ordinal");
        await using var tags = Command(connection, transaction,
            "INSERT INTO media_asset_tags(media_asset_id,tag_id,ordinal) VALUES($asset,$term,$ordinal);", "$asset", "$term", "$ordinal");
        foreach (var row in rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            // Guid/DateTimeOffset stay typed parameters, using Microsoft.Data.Sqlite's real TEXT converters.
            Values(assets, row.Id, "image", row.Filename, row.RelativePath, row.RelativePath.ToUpperInvariant(), row.DisplayName,
                row.Size, row.Sha256, row.Series, 1L, row.Created, row.Created);
            await assets.ExecuteNonQueryAsync(cancellationToken);
            for (var ordinal = 0; ordinal < row.Authors.Length; ordinal++)
            { Values(authors, row.Id, row.Authors[ordinal], ordinal); await authors.ExecuteNonQueryAsync(cancellationToken); }
            for (var ordinal = 0; ordinal < row.Tags.Length; ordinal++)
            { Values(tags, row.Id, row.Tags[ordinal], ordinal); await tags.ExecuteNonQueryAsync(cancellationToken); }
        }
        await transaction.CommitAsync(cancellationToken);
    }
}
