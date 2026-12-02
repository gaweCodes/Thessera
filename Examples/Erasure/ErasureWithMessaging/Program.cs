using System.Text.Json;
using ErasureWithMessaging;
using GaWeCodes.Thessera.Application.Results;

var connectionString = Environment.GetEnvironmentVariable("THESSERA_EXAMPLE_POSTGRES")
    ?? ErasureWithMessagingApplication.DefaultConnectionString;
var rabbitMqUri = new Uri(Environment.GetEnvironmentVariable("THESSERA_EXAMPLE_RABBITMQ")
    ?? ErasureWithMessagingApplication.DefaultRabbitMqUri);

await using var app = await ErasureWithMessagingApplication.StartAsync(connectionString, rabbitMqUri);

while (true)
{
    Console.WriteLine();
    Console.WriteLine("1) Register patient");
    Console.WriteLine("2) Record reading");
    Console.WriteLine("3) Write care note");
    Console.WriteLine("4) Show care plan");
    Console.WriteLine("5) Erase patient");
    Console.WriteLine("6) List patients");
    Console.WriteLine("7) List readings");
    Console.WriteLine("0) Exit");
    Console.Write("Select: ");

    switch (Console.ReadLine())
    {
        case "1":
            Console.Write("Name: ");
            Print("RegisterPatient", await app.RegisterPatientAsync(Console.ReadLine() ?? string.Empty));
            break;
        case "2":
            Console.Write("Patient id: ");
            var patientText = Console.ReadLine();
            Console.Write("Value: ");
            var valueText = Console.ReadLine();
            if (Guid.TryParse(patientText, out var patientId) && int.TryParse(valueText, out var value))
            {
                Print("RecordReading", await app.RecordReadingAsync(patientId, value));
            }
            else
            {
                PrintEnvelope(ResultEnvelope.FromFailure("RecordReading", "input.invalid", "Enter a patient id and a whole number."));
            }
            break;
        case "3":
            Console.Write("Patient id: ");
            var noteTarget = Console.ReadLine();
            Console.Write("Note: ");
            var note = Console.ReadLine() ?? string.Empty;
            if (Guid.TryParse(noteTarget, out var notePatientId))
            {
                PrintEnvelope(ResultEnvelope.From("WriteCareNote", await app.WriteCareNoteAsync(notePatientId, note)));
            }
            else
            {
                PrintEnvelope(ResultEnvelope.FromFailure("WriteCareNote", "id.invalid", "Enter a patient id."));
            }
            break;
        case "4":
            Console.Write("Patient id: ");
            if (Guid.TryParse(Console.ReadLine(), out var carePlanId))
            {
                var carePlan = await app.FindCarePlanAsync(carePlanId);
                Console.WriteLine(carePlan is null
                    ? "No care plan for this patient."
                    : JsonSerializer.Serialize(new { carePlan.Note, carePlan.OpenedAt }, ErasureJson.Options));
            }
            else
            {
                PrintEnvelope(ResultEnvelope.FromFailure("ShowCarePlan", "id.invalid", "Enter a patient id."));
            }
            break;
        case "5":
            Console.Write("Patient id: ");
            if (Guid.TryParse(Console.ReadLine(), out var eraseId))
            {
                Print("ErasePatient", await app.ErasePatientAsync(eraseId));
            }
            else
            {
                PrintEnvelope(ResultEnvelope.FromFailure("ErasePatient", "id.invalid", "Enter a patient id."));
            }
            break;
        case "6":
            Print("ListPatients", await app.ListPatientsAsync());
            break;
        case "7":
            Print("ListReadings", await app.ListReadingsAsync());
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
    Console.WriteLine(JsonSerializer.Serialize(envelope, ErasureJson.Options));
