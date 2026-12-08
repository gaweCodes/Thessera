using System.Globalization;
using System.Text.Json;
using CryptoShredding;
using GaWeCodes.Thessera.Application.Results;
using GaWeCodes.Thessera.Gdpr.OpenBao;

var connectionString = Environment.GetEnvironmentVariable("THESSERA_EXAMPLE_POSTGRES")
    ?? CryptoShreddingApplication.DefaultConnectionString;
var rabbitMqUri = new Uri(Environment.GetEnvironmentVariable("THESSERA_EXAMPLE_RABBITMQ")
    ?? CryptoShreddingApplication.DefaultRabbitMqUri);
var masterKey = Environment.GetEnvironmentVariable("THESSERA_EXAMPLE_MASTER_KEY")
    ?? CryptoShreddingApplication.DefaultMasterKey;
var openBao = ReadOpenBaoMasterKey();

await using var app = await CryptoShreddingApplication.StartAsync(connectionString, rabbitMqUri, masterKey, openBao);

while (true)
{
    Console.WriteLine();
    Console.WriteLine("1) Register patient");
    Console.WriteLine("2) Record weight");
    Console.WriteLine("3) Show patient");
    Console.WriteLine("4) Show stored events");
    Console.WriteLine("5) Show care plan");
    Console.WriteLine("6) Forget patient");
    Console.WriteLine("7) Link login");
    Console.WriteLine("8) Sign in");
    Console.WriteLine("9) Remove orphaned logins");
    Console.WriteLine("10) Encrypt plaintext care plans");
    Console.WriteLine("11) Re-wrap stored keys");
    Console.WriteLine("12) Show master key status");
    Console.WriteLine("0) Exit");
    Console.Write("Select: ");

    switch (Console.ReadLine())
    {
        case "1":
            Console.Write("Name: ");
            var name = Console.ReadLine() ?? string.Empty;
            Console.Write("Birth date (yyyy-MM-dd): ");
            if (DateOnly.TryParseExact(Console.ReadLine(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var birthDate))
            {
                Print("RegisterPatient", await app.RegisterPatientAsync(name, birthDate));
            }
            else
            {
                PrintEnvelope(ResultEnvelope.FromFailure("RegisterPatient", "input.invalid", "Enter the birth date as yyyy-MM-dd."));
            }
            break;
        case "2":
            Console.Write("Patient id: ");
            var patientText = Console.ReadLine();
            Console.Write("Kilograms: ");
            var kilogramsText = Console.ReadLine();
            if (Guid.TryParse(patientText, out var patientId)
                && decimal.TryParse(kilogramsText, NumberStyles.Number, CultureInfo.InvariantCulture, out var kilograms))
            {
                Print("RecordWeight", await app.RecordWeightAsync(patientId, kilograms));
            }
            else
            {
                PrintEnvelope(ResultEnvelope.FromFailure("RecordWeight", "input.invalid", "Enter a patient id and a number such as 72.5."));
            }
            break;
        case "3":
            Console.Write("Patient id: ");
            if (Guid.TryParse(Console.ReadLine(), out var showId))
            {
                var patient = await app.FindPatientAsync(showId);
                Console.WriteLine(patient is null
                    ? "No stream for this patient."
                    : JsonSerializer.Serialize(patient, CryptoShreddingJson.Options));
            }
            else
            {
                PrintEnvelope(ResultEnvelope.FromFailure("ShowPatient", "id.invalid", "Enter a patient id."));
            }
            break;
        case "4":
            Console.Write("Patient id: ");
            if (Guid.TryParse(Console.ReadLine(), out var storedId))
            {
                var stored = await app.ReadStoredEventsAsync(storedId);
                Console.WriteLine(stored.Count == 0 ? "No stored events for this patient." : string.Join(Environment.NewLine, stored));
            }
            else
            {
                PrintEnvelope(ResultEnvelope.FromFailure("ShowStoredEvents", "id.invalid", "Enter a patient id."));
            }
            break;
        case "5":
            Console.Write("Patient id: ");
            if (Guid.TryParse(Console.ReadLine(), out var carePlanId))
            {
                var carePlan = await app.FindCarePlanAsync(carePlanId);
                Console.WriteLine(carePlan is null
                    ? "No care plan for this patient."
                    : JsonSerializer.Serialize(new { carePlan.PatientName, carePlan.OpenedAt, StoredPatientName = await app.ReadStoredCarePlanNameAsync(carePlanId) }, CryptoShreddingJson.Options));
            }
            else
            {
                PrintEnvelope(ResultEnvelope.FromFailure("ShowCarePlan", "id.invalid", "Enter a patient id."));
            }
            break;
        case "6":
            Console.Write("Patient id: ");
            if (Guid.TryParse(Console.ReadLine(), out var forgetId))
            {
                Print("ForgetPatient", await app.ForgetPatientAsync(forgetId));
            }
            else
            {
                PrintEnvelope(ResultEnvelope.FromFailure("ForgetPatient", "id.invalid", "Enter a patient id."));
            }
            break;
        case "7":
            Console.Write("Patient id: ");
            var linkText = Console.ReadLine();
            Console.Write("Issuer: ");
            var linkIssuer = Console.ReadLine() ?? string.Empty;
            Console.Write("Subject: ");
            var linkSubject = Console.ReadLine() ?? string.Empty;
            if (Guid.TryParse(linkText, out var linkId))
            {
                Print("LinkLogin", await app.LinkLoginAsync(linkId, linkIssuer, linkSubject));
            }
            else
            {
                PrintEnvelope(ResultEnvelope.FromFailure("LinkLogin", "id.invalid", "Enter a patient id."));
            }
            break;
        case "8":
            Console.Write("Issuer: ");
            var signInIssuer = Console.ReadLine() ?? string.Empty;
            Console.Write("Subject: ");
            var signInSubject = Console.ReadLine() ?? string.Empty;
            Print("SignIn", await app.SignInAsync(signInIssuer, signInSubject));
            break;
        case "9":
            Console.WriteLine($"Removed {await app.RemoveOrphanedLoginsAsync()} orphaned login(s).");
            break;
        case "10":
            Console.WriteLine($"Encrypted the name of {await app.EncryptPlaintextCarePlansAsync()} care plan(s).");
            break;
        case "11":
            Console.WriteLine($"Re-wrapped {await app.RewrapStoredKeysAsync()} stored key(s).");
            break;
        case "12":
            var status = await app.ReadMasterKeyStatusAsync();
            Console.WriteLine($"Latest master key version: {status.LatestVersion}; oldest still decrypting: {status.OldestDecryptableVersion}.");
            Console.WriteLine(status.StoredKeysByVersion.Count == 0
                ? "No stored keys."
                : string.Join(Environment.NewLine, status.StoredKeysByVersion
                    .OrderBy(stored => stored.Key)
                    .Select(stored => $"{stored.Value} stored key(s) wrapped under version {stored.Key}")));
            break;
        case "0":
            return;
        default:
            PrintEnvelope(ResultEnvelope.FromFailure("Menu", "menu.invalid", "Choose one of the listed options."));
            break;
    }
}

static void Print<TResult>(string operation, Result<TResult> result)
    where TResult : notnull =>
    PrintEnvelope(ResultEnvelope.From(operation, result));

static void PrintEnvelope(ResultEnvelope envelope) =>
    Console.WriteLine(JsonSerializer.Serialize(envelope, CryptoShreddingJson.Options));

static OpenBaoMasterKeySettings? ReadOpenBaoMasterKey()
{
    var address = Environment.GetEnvironmentVariable("THESSERA_EXAMPLE_OPENBAO");
    if (string.IsNullOrWhiteSpace(address))
    {
        return null;
    }

    return new OpenBaoMasterKeySettings(
        new OpenBaoTransitOptions
        {
            Address = new Uri(address),
            KeyName = RequireOpenBaoVariable("THESSERA_EXAMPLE_OPENBAO_KEY"),
            RoleId = RequireOpenBaoVariable("THESSERA_EXAMPLE_OPENBAO_PATIENTS_ROLE_ID"),
            SecretId = RequireOpenBaoVariable("THESSERA_EXAMPLE_OPENBAO_PATIENTS_SECRET_ID"),
        },
        new OpenBaoTransitOptions
        {
            Address = new Uri(address),
            KeyName = RequireOpenBaoVariable("THESSERA_EXAMPLE_OPENBAO_KEY"),
            RoleId = RequireOpenBaoVariable("THESSERA_EXAMPLE_OPENBAO_CARE_ROLE_ID"),
            SecretId = RequireOpenBaoVariable("THESSERA_EXAMPLE_OPENBAO_CARE_SECRET_ID"),
        });
}

static string RequireOpenBaoVariable(string name) =>
    Environment.GetEnvironmentVariable(name) is { Length: > 0 } value
        ? value
        : throw new InvalidOperationException($"THESSERA_EXAMPLE_OPENBAO is set, so {name} must be set too.");
