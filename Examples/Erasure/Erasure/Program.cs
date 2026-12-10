using System.Text.Json;
using Erasure;
using GaWeCodes.Thessera.Application.Results;

var connectionString = Environment.GetEnvironmentVariable("THESSERA_EXAMPLE_POSTGRES")
    ?? ErasureApplication.DefaultConnectionString;

await using var app = await ErasureApplication.StartAsync(connectionString);

Task? rebuild = null;
TaskCompletionSource? swap = null;

while (true)
{
    Console.WriteLine();
    Console.WriteLine("1) Register patient");
    Console.WriteLine("2) Record reading");
    Console.WriteLine("3) Erase patient");
    Console.WriteLine("4) List patients");
    Console.WriteLine("5) List readings");
    Console.WriteLine(rebuild is null
        ? "6) Rebuild read models without downtime, holding before the patient list is swapped in"
        : "6) Swap the rebuilt patient list in");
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
            if (Guid.TryParse(Console.ReadLine(), out var eraseId))
            {
                Print("ErasePatient", await app.ErasePatientAsync(eraseId));
            }
            else
            {
                PrintEnvelope(ResultEnvelope.FromFailure("ErasePatient", "id.invalid", "Enter a patient id."));
            }
            break;
        case "4":
            Print("ListPatients", await app.ListPatientsAsync());
            break;
        case "5":
            Print("ListReadings", await app.ListReadingsAsync());
            break;
        case "6" when rebuild is null:
            var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            swap = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = swap.Task;
            rebuild = app.RebuildReadModelsAsync(_ =>
            {
                held.TrySetResult();
                return release;
            });
            await Task.WhenAny(held.Task, rebuild);
            if (rebuild.IsCompleted)
            {
                await rebuild;
                rebuild = null;
                break;
            }

            Console.WriteLine("The patient list's shadow is built. The list stays stale and the patient projections are parked until option 6 swaps the shadow in.");
            break;
        case "6":
            swap!.SetResult();
            await rebuild;
            rebuild = null;
            Console.WriteLine("Swapped in; the parked projections are applied and both read models are rebuilt.");
            break;
        case "0":
            swap?.TrySetResult();
            if (rebuild is not null)
            {
                await rebuild;
            }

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
