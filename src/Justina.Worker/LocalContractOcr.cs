using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Justina.Api.Features.ContractExtraction;

namespace Justina.Worker;

internal sealed class ContractOcrException(string code) : Exception
{
    public string Code { get; } = code;
}

internal static partial class LocalContractOcr
{
    private const int MaximumPages = 100;
    private const long MaximumTextBytesPerPage = 256_000;

    public static async Task<ContractFields> ReadAsync(
        Stream content, long expectedLength, string checksum, CancellationToken cancellationToken)
    {
        var directory = Directory.CreateTempSubdirectory("justina-ocr-");
        try
        {
            var pdf = Path.Combine(directory.FullName, "contract.pdf");
            await CopyVerifiedAsync(content, pdf, expectedLength, checksum, cancellationToken);
            var info = await RunAsync("pdfinfo", [pdf], "invalid_pdf", cancellationToken);
            var count = PageCount().Match(info).Groups[1].Value;
            if (!int.TryParse(count, CultureInfo.InvariantCulture, out var pageCount) || pageCount < 1)
                throw new ContractOcrException("invalid_pdf");
            if (pageCount > MaximumPages)
                throw new ContractOcrException("page_limit_exceeded");

            var pages = new string[pageCount];
            var textPath = Path.Combine(directory.FullName, "page.txt");
            var imagePrefix = Path.Combine(directory.FullName, "render");
            for (var page = 1; page <= pageCount; page++)
            {
                var pageNumber = page.ToString(CultureInfo.InvariantCulture);
                await RunAsync("pdftotext",
                    ["-f", pageNumber, "-l", pageNumber, "-layout", "-enc", "UTF-8", pdf, textPath],
                    "pdf_text_failed", cancellationToken);
                var text = await ReadPageAsync(textPath, cancellationToken);
                if (!ContractFieldExtractor.HasUsefulText(text))
                {
                    await RunAsync("pdftoppm",
                        ["-f", pageNumber, "-l", pageNumber, "-scale-to", "2600", "-singlefile", "-png", pdf, imagePrefix],
                        "pdf_render_failed", cancellationToken);
                    var image = imagePrefix + ".png";
                    await RunAsync("tesseract", [image, Path.Combine(directory.FullName, "page"), "-l", "por"],
                        "ocr_failed", cancellationToken);
                    text = await ReadPageAsync(textPath, cancellationToken);
                    File.Delete(image);
                }

                pages[page - 1] = text;
            }

            if (!pages.Any(ContractFieldExtractor.HasUsefulText))
                throw new ContractOcrException("no_readable_text");
            return ContractFieldExtractor.Extract(pages);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static async Task CopyVerifiedAsync(Stream source, string destination, long expectedLength, string checksum,
        CancellationToken cancellationToken)
    {
        await using var file = File.Create(destination);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[64 * 1024];
        long total = 0;
        int read;
        while ((read = await source.ReadAsync(buffer, cancellationToken)) > 0)
        {
            total += read;
            if (total > expectedLength) throw new ContractOcrException("document_mismatch");
            hash.AppendData(buffer, 0, read);
            await file.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
        }

        if (total != expectedLength || !string.Equals(Convert.ToHexStringLower(hash.GetHashAndReset()), checksum,
                StringComparison.Ordinal))
            throw new ContractOcrException("document_mismatch");
    }

    private static async Task<string> ReadPageAsync(string file, CancellationToken cancellationToken)
    {
        if (new FileInfo(file).Length > MaximumTextBytesPerPage)
            throw new ContractOcrException("page_text_limit_exceeded");
        return await File.ReadAllTextAsync(file, cancellationToken);
    }

    private static async Task<string> RunAsync(string executable, string[] arguments, string errorCode,
        CancellationToken cancellationToken)
    {
        var startInfo = new ProcessStartInfo(executable)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };
        startInfo.Environment["LC_ALL"] = "C";
        startInfo.Environment["OMP_THREAD_LIMIT"] = "1";
        foreach (var argument in arguments) startInfo.ArgumentList.Add(argument);

        using var process = new Process { StartInfo = startInfo };
        try
        {
            process.Start();
        }
        catch (Win32Exception)
        {
            throw new ContractOcrException("ocr_tool_unavailable");
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(45));
        try
        {
            var stdout = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var stderr = process.StandardError.BaseStream.CopyToAsync(Stream.Null, timeout.Token);
            await Task.WhenAll(process.WaitForExitAsync(timeout.Token), stdout, stderr);
            if (process.ExitCode != 0) throw new ContractOcrException(errorCode);
            return await stdout;
        }
        catch (OperationCanceledException)
        {
            try
            {
                if (!process.HasExited) process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException) { }

            if (cancellationToken.IsCancellationRequested) throw;
            throw new ContractOcrException("processing_timeout");
        }
    }

    [GeneratedRegex(@"^Pages:\s+(\d+)$", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex PageCount();
}
