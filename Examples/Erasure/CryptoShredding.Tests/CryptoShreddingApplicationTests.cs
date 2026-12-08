using System.Text.Json;
using GaWeCodes.Thessera.Application.Privacy;
using GaWeCodes.Thessera.Tests;
using Npgsql;

namespace CryptoShredding.Tests;

[Collection(BrokerAndDatabaseCollection.Name)]
public sealed class CryptoShreddingApplicationTests(PostgreSqlFixture postgres, RabbitMqFixture rabbit)
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    private const string Issuer = "https://login.example.com";
    private const string NewerPseudonymSecret = "KwjyGyLZcAfsPv6CZ8coMSg8zTlO0XSGSRjGzdasevs=";

    [Fact]
    public async Task RegisteringAPatient_StoresTheNameEncrypted_AndReadsItBackAsPlaintext()
    {
        await using var app = await StartAsync();
        var patientId = await RegisterAsync(app, "Ada Lovelace");

        var stored = await app.ReadStoredEventsAsync(patientId, TestContext.Current.CancellationToken);
        var patient = await app.FindPatientAsync(patientId, TestContext.Current.CancellationToken);

        Assert.DoesNotContain(stored, data => data.Contains("Ada Lovelace", StringComparison.Ordinal));
        Assert.Contains(stored, data => data.Contains("\"$pd\"", StringComparison.Ordinal));
        Assert.NotNull(patient);
        Assert.Equal("Ada Lovelace", patient.Name);
        Assert.Equal(new DateOnly(1815, 12, 10), patient.BirthDate);
    }

    [Fact]
    public async Task TheCareContext_ReadsTheEncryptedName_WithTheOwnersKeys()
    {
        await using var app = await StartAsync();
        var patientId = await RegisterAsync(app, "Grace Hopper");

        await WaitUntilAsync(async () => await app.FindCarePlanAsync(patientId, TestContext.Current.CancellationToken) is not null, "the care context to open a care plan");

        var carePlan = await app.FindCarePlanAsync(patientId, TestContext.Current.CancellationToken);
        Assert.Equal("Grace Hopper", carePlan!.PatientName);

        var stored = await app.ReadStoredCarePlanNameAsync(patientId, TestContext.Current.CancellationToken);
        Assert.DoesNotContain("Grace Hopper", stored, StringComparison.Ordinal);
        Assert.Contains("\"$pd\"", stored, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheBackfill_EncryptsCarePlanNamesWrittenInPlaintext_AndLeavesThoseWithoutAKey()
    {
        await using var app = await StartAsync();
        var patientId = await RegisterAsync(app, "Annie Easley");
        await WaitUntilAsync(async () => await app.FindCarePlanAsync(patientId, TestContext.Current.CancellationToken) is not null, "the care context to open a care plan");
        var unknownId = Guid.NewGuid();
        await ExecuteOnCareAsync("update care_plans set patient_name = @name where id = @id", patientId, "Annie Easley");
        await ExecuteOnCareAsync("insert into care_plans (id, patient_name, opened_at, version) values (@id, @name, now(), 1)", unknownId, "Unknown Patient");

        Assert.True(await app.EncryptPlaintextCarePlansAsync(TestContext.Current.CancellationToken) >= 1);

        var stored = await app.ReadStoredCarePlanNameAsync(patientId, TestContext.Current.CancellationToken);
        Assert.Contains("\"$pd\"", stored, StringComparison.Ordinal);
        Assert.DoesNotContain("Annie Easley", stored, StringComparison.Ordinal);
        Assert.Equal("Annie Easley", (await app.FindCarePlanAsync(patientId, TestContext.Current.CancellationToken))!.PatientName);
        Assert.Equal("Unknown Patient", await app.ReadStoredCarePlanNameAsync(unknownId, TestContext.Current.CancellationToken));
        Assert.Equal(0, await app.EncryptPlaintextCarePlansAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ForgettingAPatient_RemovesTheStream_AndErasesTheCarePlan()
    {
        await using var app = await StartAsync();
        var patientId = await RegisterAsync(app, "Hedy Lamarr");
        await WaitUntilAsync(async () => await app.FindCarePlanAsync(patientId, TestContext.Current.CancellationToken) is not null, "the care context to open a care plan");

        Assert.True((await app.ForgetPatientAsync(patientId, TestContext.Current.CancellationToken)).IsSuccess);

        await WaitUntilAsync(async () => await app.FindPatientAsync(patientId, TestContext.Current.CancellationToken) is null, "the patient's stream to be removed");
        await WaitUntilAsync(async () => await app.FindCarePlanAsync(patientId, TestContext.Current.CancellationToken) is null, "the care context to erase its care plan");
    }

    [Fact]
    public async Task ForgettingAnUnknownPatient_IsNotFound()
    {
        await using var app = await StartAsync();

        var forgotten = await app.ForgetPatientAsync(Guid.NewGuid(), TestContext.Current.CancellationToken);

        Assert.False(forgotten.IsSuccess);
        Assert.Equal("patient.not_found", Assert.Single(forgotten.Failures).Code);
    }

    [Fact]
    public async Task ARestoredBackup_ReadsAsFallbacks_RefusesNewWrites_AndIsRemovedAgainAtTheNextStart()
    {
        Guid patientId;
        var backup = new NpgsqlConnection(postgres.ConnectionString);
        await using (backup)
        {
            await using (var app = await StartAsync())
            {
                patientId = await RegisterAsync(app, "Katherine Johnson");
                var streamKey = CryptoShreddingApplication.StreamKey(patientId);
                Assert.True((await app.RecordWeightAsync(patientId, 61.5m, TestContext.Current.CancellationToken)).IsSuccess);
                await WaitUntilAsync(async () => await app.FindCarePlanAsync(patientId, TestContext.Current.CancellationToken) is not null, "the care context to open a care plan");

                await backup.OpenAsync(TestContext.Current.CancellationToken);
                await ExecuteAsync(backup, "create temp table backup_streams as select * from public.mt_streams where id = @stream", streamKey);
                await ExecuteAsync(backup, "create temp table backup_events as select * from public.mt_events where stream_id = @stream", streamKey);

                Assert.True((await app.ForgetPatientAsync(patientId, TestContext.Current.CancellationToken)).IsSuccess);
                await WaitUntilAsync(async () => await app.FindPatientAsync(patientId, TestContext.Current.CancellationToken) is null, "the patient's stream to be removed");

                await ExecuteAsync(backup, "insert into public.mt_streams select * from backup_streams", streamKey);
                await ExecuteAsync(backup, "insert into public.mt_events select * from backup_events", streamKey);

                var restored = await app.FindPatientAsync(patientId, TestContext.Current.CancellationToken);
                Assert.NotNull(restored);
                Assert.Equal("[erased]", restored.Name);
                Assert.Equal(new DateOnly(1900, 1, 1), restored.BirthDate);
                Assert.Equal(0m, restored.Kilograms);

                var refused = await app.RecordWeightAsync(patientId, 62m, TestContext.Current.CancellationToken);
                Assert.False(refused.IsSuccess);
                Assert.Equal(DataSubjectErasedException.FailureCode, Assert.Single(refused.Failures).Code);
            }

            await using (var restarted = await StartAsync())
            {
                await WaitUntilAsync(async () => await restarted.FindPatientAsync(patientId, TestContext.Current.CancellationToken) is null, "the erasure to be re-applied to the restored stream");
            }
        }
    }

    [Fact]
    public async Task ForgettingAPatientRightAfterRegistering_LeavesNoCarePlan_AndParksNothingAboutIt()
    {
        await using var app = await StartAsync();
        var patientId = await RegisterAsync(app, "Mary Jackson");
        Assert.True((await app.ForgetPatientAsync(patientId, TestContext.Current.CancellationToken)).IsSuccess);

        var laterPatientId = await RegisterAsync(app, "Dorothy Vaughan");
        await WaitUntilAsync(async () => await app.FindCarePlanAsync(laterPatientId, TestContext.Current.CancellationToken) is not null, "the care context to open the later patient's care plan");
        await WaitUntilAsync(async () => await app.FindPatientAsync(patientId, TestContext.Current.CancellationToken) is null, "the patient's stream to be removed");

        Assert.Null(await app.FindCarePlanAsync(patientId, TestContext.Current.CancellationToken));
        Assert.Equal(0L, await CountWolverineRowsMentioningAsync("wolverine_dead_letters", patientId));
        Assert.Equal(0L, await CountWolverineRowsMentioningAsync("wolverine_outgoing_envelopes", patientId));
    }

    [Fact]
    public async Task ALinkedLogin_IsStoredOnlyAsItsPseudonym_AndSignInFindsThePatient()
    {
        await using var app = await StartAsync();
        var patientId = await RegisterAsync(app, "Ada Lovelace");
        var subject = NewSubject();

        Assert.True((await app.LinkLoginAsync(patientId, Issuer, subject, TestContext.Current.CancellationToken)).IsSuccess);
        var signedIn = await app.SignInAsync(Issuer, subject, TestContext.Current.CancellationToken);

        Assert.True(signedIn.IsSuccess);
        Assert.Equal(patientId, signedIn.Value.PatientId);

        var login = Assert.Single(await WaitForLoginsAsync(app, patientId, logins => logins.Count == 1));
        Assert.StartsWith("1:", login, StringComparison.Ordinal);

        var stored = (await app.ReadStoredEventsAsync(patientId, TestContext.Current.CancellationToken))
            .Concat(await app.ReadStoredEventsAsync(CryptoShreddingApplication.LoginStreamKey(login), TestContext.Current.CancellationToken))
            .ToList();
        Assert.Contains(stored, data => data.Contains(login, StringComparison.Ordinal));
        Assert.DoesNotContain(stored, data => data.Contains(subject, StringComparison.Ordinal));
        Assert.DoesNotContain(stored, data => data.Contains(Issuer, StringComparison.Ordinal));
    }

    [Fact]
    public async Task ALoginLinkedToOnePatient_IsRefusedForAnother()
    {
        await using var app = await StartAsync();
        var first = await RegisterAsync(app, "Grace Hopper");
        var second = await RegisterAsync(app, "Hedy Lamarr");
        var subject = NewSubject();
        Assert.True((await app.LinkLoginAsync(first, Issuer, subject, TestContext.Current.CancellationToken)).IsSuccess);

        var refused = await app.LinkLoginAsync(second, Issuer, subject, TestContext.Current.CancellationToken);

        Assert.False(refused.IsSuccess);
        Assert.Equal("login.taken", Assert.Single(refused.Failures).Code);
    }

    [Fact]
    public async Task SigningInUnderANewerSecret_MovesTheLoginToIt_AndRemovesTheOldOne()
    {
        var subject = NewSubject();
        Guid patientId;
        string oldLogin;
        await using (var app = await StartAsync())
        {
            patientId = await RegisterAsync(app, "Katherine Johnson");
            Assert.True((await app.LinkLoginAsync(patientId, Issuer, subject, TestContext.Current.CancellationToken)).IsSuccess);
            oldLogin = Assert.Single(await WaitForLoginsAsync(app, patientId, logins => logins.Count == 1));
        }

        var rotated = new PseudonymSecrets(2, new Dictionary<int, string>
        {
            [1] = CryptoShreddingApplication.DefaultPseudonymSecret,
            [2] = NewerPseudonymSecret,
        });
        await using var restarted = await StartAsync(rotated);

        var signedIn = await restarted.SignInAsync(Issuer, subject, TestContext.Current.CancellationToken);

        Assert.True(signedIn.IsSuccess);
        Assert.Equal(patientId, signedIn.Value.PatientId);
        var newLogin = Assert.Single(await WaitForLoginsAsync(restarted, patientId, logins => logins is [var only] && only != oldLogin));
        Assert.StartsWith("2:", newLogin, StringComparison.Ordinal);
        Assert.Empty(await restarted.ReadStoredEventsAsync(CryptoShreddingApplication.LoginStreamKey(oldLogin), TestContext.Current.CancellationToken));
        Assert.NotEmpty(await restarted.ReadStoredEventsAsync(CryptoShreddingApplication.LoginStreamKey(newLogin), TestContext.Current.CancellationToken));

        var again = await restarted.SignInAsync(Issuer, subject, TestContext.Current.CancellationToken);
        Assert.Equal(patientId, again.Value.PatientId);
        Assert.Equal([newLogin], (await restarted.FindPatientAsync(patientId, TestContext.Current.CancellationToken))!.Logins);
    }

    [Fact]
    public async Task ForgettingAPatient_RemovesItsLogin()
    {
        await using var app = await StartAsync();
        var patientId = await RegisterAsync(app, "Mary Jackson");
        var subject = NewSubject();
        Assert.True((await app.LinkLoginAsync(patientId, Issuer, subject, TestContext.Current.CancellationToken)).IsSuccess);
        var login = Assert.Single(await WaitForLoginsAsync(app, patientId, logins => logins.Count == 1));

        Assert.True((await app.ForgetPatientAsync(patientId, TestContext.Current.CancellationToken)).IsSuccess);
        await WaitUntilAsync(async () => !(await app.SignInAsync(Issuer, subject, TestContext.Current.CancellationToken)).IsSuccess, "the policy to remove the patient's login");

        var signedIn = await app.SignInAsync(Issuer, subject, TestContext.Current.CancellationToken);
        Assert.Equal("login.not_found", Assert.Single(signedIn.Failures).Code);
        Assert.Empty(await app.ReadStoredEventsAsync(CryptoShreddingApplication.LoginStreamKey(login), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task SigningInWithALoginLeftBehindByAnErasure_RemovesTheLogin_AndNamesNoPatient()
    {
        await using var app = await StartAsync();
        var patientId = await RegisterAndForgetAsync(app, "Dorothy Vaughan");
        var subject = NewSubject();
        Assert.True((await app.LinkLoginAsync(patientId, Issuer, subject, TestContext.Current.CancellationToken)).IsSuccess);

        var signedIn = await app.SignInAsync(Issuer, subject, TestContext.Current.CancellationToken);

        Assert.True(signedIn.IsSuccess);
        Assert.Null(signedIn.Value.PatientId);
        var again = await app.SignInAsync(Issuer, subject, TestContext.Current.CancellationToken);
        Assert.Equal("login.not_found", Assert.Single(again.Failures).Code);
    }

    [Fact]
    public async Task TheSweep_RemovesALoginLeftBehindByAnErasure_AndKeepsTheOthers()
    {
        await using var app = await StartAsync();
        var erasedId = await RegisterAndForgetAsync(app, "Annie Easley");
        var orphanedSubject = NewSubject();
        Assert.True((await app.LinkLoginAsync(erasedId, Issuer, orphanedSubject, TestContext.Current.CancellationToken)).IsSuccess);
        var livingId = await RegisterAsync(app, "Margaret Hamilton");
        var livingSubject = NewSubject();
        Assert.True((await app.LinkLoginAsync(livingId, Issuer, livingSubject, TestContext.Current.CancellationToken)).IsSuccess);

        Assert.True(await app.RemoveOrphanedLoginsAsync(TestContext.Current.CancellationToken) >= 1);

        var orphaned = await app.SignInAsync(Issuer, orphanedSubject, TestContext.Current.CancellationToken);
        Assert.Equal("login.not_found", Assert.Single(orphaned.Failures).Code);
        var living = await app.SignInAsync(Issuer, livingSubject, TestContext.Current.CancellationToken);
        Assert.Equal(livingId, living.Value.PatientId);
    }

    [Fact]
    public async Task UnderTheDevelopmentMasterKey_ThereIsOnlyOneVersion_AndNothingToRewrap()
    {
        await using var app = await StartAsync();
        await RegisterAsync(app, "Margaret Hamilton");

        Assert.Equal(0, await app.RewrapStoredKeysAsync(TestContext.Current.CancellationToken));

        var status = await app.ReadMasterKeyStatusAsync(TestContext.Current.CancellationToken);
        Assert.Equal(1, status.LatestVersion);
        Assert.Equal(1, status.OldestDecryptableVersion);
        Assert.True(status.StoredKeysByVersion[1] >= 1);
    }

    [Fact]
    public async Task TheStoredName_CarriesItsFormat_AndAFormatThisReleaseCannotReadIsRefused()
    {
        await using var app = await StartAsync();
        var patientId = await RegisterAsync(app, "Mary Jackson");

        var registered = (await app.ReadStoredEventsAsync(patientId, TestContext.Current.CancellationToken))[0];
        using var document = JsonDocument.Parse(registered);
        var name = document.RootElement.EnumerateObject()
            .Single(property => string.Equals(property.Name, "Name", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(JsonValueKind.Object, name.Value.ValueKind);
        Assert.Equal(1, name.Value.GetProperty("$pd").GetInt32());
        Assert.Equal("A256GCM", name.Value.GetProperty("alg").GetString());
        Assert.Equal(1, name.Value.GetProperty("kv").GetInt32());
        Assert.Equal(patientId.ToString(), name.Value.GetProperty("sub").GetString(), StringComparer.OrdinalIgnoreCase);

        await using (var connection = new NpgsqlConnection(postgres.ConnectionString))
        {
            await connection.OpenAsync(TestContext.Current.CancellationToken);
            await using var command = new NpgsqlCommand("update public.mt_events set data = jsonb_set(data, array[@property, '$pd'], '2'::jsonb) where stream_id = @stream and version = 1", connection);
            command.Parameters.AddWithValue("property", name.Name);
            command.Parameters.AddWithValue("stream", CryptoShreddingApplication.StreamKey(patientId));
            Assert.Equal(1, await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken));
        }

        var refused = await Assert.ThrowsAnyAsync<Exception>(() => app.FindPatientAsync(patientId, TestContext.Current.CancellationToken));
        Assert.Contains(Causes(refused), cause => cause is JsonException);
    }

    private async Task<CryptoShreddingApplication> StartAsync(PseudonymSecrets? pseudonymSecrets = null)
    {
        Assert.SkipUnless(postgres.Available, postgres.SkipReason);
        Assert.SkipUnless(rabbit.Available, rabbit.SkipReason);
        return await CryptoShreddingApplication.StartAsync(postgres.ConnectionString, rabbit.ConnectionUri, pseudonymSecrets: pseudonymSecrets, cancellationToken: TestContext.Current.CancellationToken);
    }

    private static async Task<IReadOnlyList<string>> WaitForLoginsAsync(CryptoShreddingApplication app, Guid patientId, Func<IReadOnlyList<string>, bool> condition)
    {
        IReadOnlyList<string> logins = [];
        await WaitUntilAsync(async () => condition(logins = (await app.FindPatientAsync(patientId, TestContext.Current.CancellationToken))?.Logins ?? []), "the policy to update the patient's logins");
        return logins;
    }

    private static IEnumerable<Exception> Causes(Exception exception)
    {
        for (var cause = exception; cause is not null; cause = cause.InnerException)
        {
            yield return cause;
        }
    }

    private static string NewSubject() => "patient-" + Guid.NewGuid().ToString("N");

    private static async Task<Guid> RegisterAsync(CryptoShreddingApplication app, string name)
    {
        var registered = await app.RegisterPatientAsync(name, new DateOnly(1815, 12, 10), TestContext.Current.CancellationToken);
        Assert.True(registered.IsSuccess);
        return registered.Value.Id;
    }

    private static async Task<Guid> RegisterAndForgetAsync(CryptoShreddingApplication app, string name)
    {
        var patientId = await RegisterAsync(app, name);
        Assert.True((await app.ForgetPatientAsync(patientId, TestContext.Current.CancellationToken)).IsSuccess);
        await WaitUntilAsync(async () => await app.FindPatientAsync(patientId, TestContext.Current.CancellationToken) is null, "the patient's stream to be removed");
        return patientId;
    }

    private async Task<long> CountWolverineRowsMentioningAsync(string table, Guid patientId)
    {
        await using var connection = new NpgsqlConnection(postgres.ConnectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);

        var schemas = new List<string>();
        await using (var find = new NpgsqlCommand("select table_schema from information_schema.tables where table_name = @table", connection))
        {
            find.Parameters.AddWithValue("table", table);
            await using var reader = await find.ExecuteReaderAsync(TestContext.Current.CancellationToken);
            while (await reader.ReadAsync(TestContext.Current.CancellationToken))
            {
                schemas.Add(reader.GetString(0));
            }
        }

        Assert.NotEmpty(schemas);

        long count = 0;
        foreach (var schema in schemas)
        {
            await using var command = new NpgsqlCommand($"select count(*) from \"{schema}\".\"{table}\" where position(convert_to(@id, 'UTF8') in body) > 0", connection);
            command.Parameters.AddWithValue("id", patientId.ToString());
            count += (long)(await command.ExecuteScalarAsync(TestContext.Current.CancellationToken))!;
        }

        return count;
    }

    private async Task ExecuteOnCareAsync(string sql, Guid id, string name)
    {
        var care = new NpgsqlConnectionStringBuilder(postgres.ConnectionString);
        care.Database += "_care";
        await using var connection = new NpgsqlConnection(care.ConnectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("id", id);
        command.Parameters.AddWithValue("name", name);
        await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
    }

    private static async Task ExecuteAsync(NpgsqlConnection connection, string sql, string streamKey)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("stream", streamKey);
        await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
    }

    private static async Task WaitUntilAsync(Func<Task<bool>> condition, string description)
    {
        var deadline = DateTimeOffset.UtcNow + Timeout;
        while (DateTimeOffset.UtcNow < deadline)
        {
            if (await condition())
            {
                return;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(100), TestContext.Current.CancellationToken);
        }

        Assert.Fail($"Timed out after {Timeout} waiting for {description}.");
    }
}
