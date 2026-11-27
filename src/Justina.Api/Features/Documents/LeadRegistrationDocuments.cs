using System.Security.Cryptography;
using Justina.Api.Features.ContractExtraction;
using Justina.Api.Infrastructure.Persistence;
using Justina.Api.Infrastructure.Storage;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Justina.Api.Features.Documents;

public sealed record LeadRegistrationFile(IFormFile File, string Category, string Checksum);

public sealed class LeadRegistrationDocuments(
    JustinaDbContext db,
    IServiceScopeFactory scopes,
    IConfiguration configuration,
    IPrivateStorageClient storage,
    TimeProvider clock)
{
    public static async Task<(IReadOnlyList<LeadRegistrationFile> Files, IResult? Error)> ValidateAsync(
        IFormFileCollection files, IConfiguration configuration, CancellationToken cancellationToken)
    {
        if (files.GetFiles("contract").Count != 1)
            return ([], Invalid("contract", "Selecione um contrato bancário em PDF."));
        if (files.Count > 10 || files.Sum(file => file.Length) > 47L * 1024 * 1024)
            return ([], Invalid("other", "Envie até dez arquivos, com até 47 MB no total."));

        var validated = new List<LeadRegistrationFile>(files.Count);
        foreach (var file in files.OrderBy(file => file.Name == "contract" ? 0 : 1))
        {
            var category = file.Name switch
            {
                "contract" => "bank_contract",
                "statement" => "statement",
                "other" => "other",
                _ => null
            };
            if (category is null)
                return ([], Invalid("other", "Categoria de documento inválida."));

            var maximum = file.Name == "contract"
                ? configuration.GetValue("Storage:MaxBankContractUploadBytes", 25L * 1024 * 1024)
                : configuration.GetValue("Storage:MaxDocumentUploadBytes", 10L * 1024 * 1024);
            if (file.Length < 5 || file.Length > maximum ||
                !string.Equals(file.ContentType, "application/pdf", StringComparison.OrdinalIgnoreCase))
                return ([], Invalid(file.Name, "Selecione um PDF dentro do limite de tamanho informado."));

            await using var stream = file.OpenReadStream();
            var signature = new byte[5];
            await stream.ReadExactlyAsync(signature, cancellationToken);
            if (!signature.AsSpan().SequenceEqual("%PDF-"u8))
                return ([], Invalid(file.Name, "O arquivo selecionado não é um PDF válido."));
            stream.Position = 0;
            var checksum = Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, cancellationToken));
            validated.Add(new(file, category, checksum));
        }

        return (validated, null);
    }

    public async Task<IResult?> StoreAsync(
        Guid attendanceId, Guid actorId, IReadOnlyList<LeadRegistrationFile> files,
        string keyHash, string fingerprint, CancellationToken cancellationToken)
    {
        var bucket = configuration["Storage:DocumentsBucket"]?.Trim() ?? string.Empty;
        if (bucket.Length is < 1 or > 128 || bucket.Any(character =>
                !char.IsAsciiLetterOrDigit(character) && character is not '-' and not '_'))
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);

        var now = clock.GetUtcNow();
        var objects = files.Select(file =>
        {
            var id = Guid.NewGuid();
            return (File: file, Intent: new DocumentObjectCleanupEntity(id, bucket,
                $"initial/{attendanceId:N}/{id:N}.pdf", now));
        }).ToArray();

        var failedField = "contract";
        try
        {
            await using (var scope = scopes.CreateAsyncScope())
            {
                var reservationDb = scope.ServiceProvider.GetRequiredService<JustinaDbContext>();
                reservationDb.DocumentObjectCleanupIntents.AddRange(objects.Select(item => item.Intent));
                await reservationDb.SaveChangesAsync(cancellationToken);
            }

            // Keep the cleanup worker from claiming these objects during this transaction.
            foreach (var (file, intent) in objects)
            {
                var reservation = await db.DocumentObjectCleanupIntents
                    .FromSql($"SELECT * FROM justina.document_object_cleanup_intents WHERE id = {intent.Id} FOR UPDATE")
                    .SingleAsync(cancellationToken);
                if (reservation.State != DocumentObjectCleanupEntity.ReservedState)
                    return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);

                failedField = file.File.Name;
                await using var stream = file.File.OpenReadStream();
                await storage.UploadAsync(intent.ObjectKey, stream, "application/pdf", cancellationToken);
                var isContract = file.Category == "bank_contract";
                db.Documents.Add(new DocumentEntity(intent.Id, attendanceId, null, actorId, now, bucket,
                    intent.ObjectKey, "application/pdf", file.File.Length, file.Checksum,
                    isContract ? keyHash : DocumentEntity.HashIdempotencyKey($"lead-attachment:{intent.Id:N}"),
                    fingerprint, file.Category));
                if (isContract)
                    db.ContractExtractions.Add(new ContractExtractionEntity(intent.Id));
                reservation.MarkCompleted();
            }
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested &&
            exception is HttpRequestException or IOException or DbUpdateException or NpgsqlException or InvalidOperationException or TaskCanceledException)
        {
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                [failedField] = ["Não foi possível guardar os documentos. Tente enviar novamente."]
            }, statusCode: StatusCodes.Status503ServiceUnavailable);
        }

        return null;
    }

    private static IResult Invalid(string field, string message) =>
        Results.ValidationProblem(new Dictionary<string, string[]> { [field] = [message] });
}
