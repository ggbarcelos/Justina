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
    private const int MaximumImageSide = 3508;
    private const long MaximumTextBytesPerPage = 256_000;

    public sealed record OcrResult(ContractFields Fields, ContractPageText[] Pages);

    public static async Task<OcrResult> ReadAsync(
        Stream content, long expectedLength, string checksum, DateOnly asOf, CancellationToken cancellationToken)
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

            var images = await RunAsync("pdfimages", ["-list", pdf], "pdf_image_inspection_failed", cancellationToken);
            var rasterPages = ReadRasterPages(images);
            var pages = new ContractPageText[pageCount];
            var options = new ParallelOptions { MaxDegreeOfParallelism = 2, CancellationToken = cancellationToken };
            await Parallel.ForEachAsync(Enumerable.Range(1, pageCount), options, async (page, pageToken) =>
            {
                var pageNumber = page.ToString(CultureInfo.InvariantCulture);
                var textPath = Path.Combine(directory.FullName, $"page-{pageNumber}.txt");
                await RunAsync("pdftotext",
                    ["-f", pageNumber, "-l", pageNumber, "-layout", "-enc", "UTF-8", pdf, textPath],
                    "pdf_text_failed", pageToken);
                var text = await ReadPageAsync(textPath, pageToken);
                var hasNativeText = ContractFieldExtractor.HasUsefulText(text);
                var (recognized, alternate) = rasterPages.Contains(page) || !hasNativeText
                    ? await RecognizePageAsync(pdf, pageNumber, Path.Combine(directory.FullName, $"render-{pageNumber}"),
                        page <= 2, pageToken)
                    : (null, null);
                pages[page - 1] = new ContractPageText(text, recognized, alternate);
            });

            var fields = ContractFieldExtractor.ExtractDocument(pages, asOf);
            if (!ContractAnalysisReadiness.Evaluate(fields, []).Complete)
            {
                using var recoveryDeadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                recoveryDeadline.CancelAfter(TimeSpan.FromSeconds(65));
                try
                {
                    var rawPath = Path.Combine(directory.FullName, "contract-raw.txt");
                    await RunAsync("pdftotext", ["-raw", "-enc", "UTF-8", pdf, rawPath],
                        "pdf_text_failed", recoveryDeadline.Token);
                    if (new FileInfo(rawPath).Length <= MaximumTextBytesPerPage * pageCount)
                    {
                        var rawPages = (await File.ReadAllTextAsync(rawPath, recoveryDeadline.Token)).Split('\f');
                        // A missing page separator must never shift the evidence to the wrong PDF page.
                        if (rawPages.Length == pageCount + 1 && string.IsNullOrWhiteSpace(rawPages[^1]))
                            for (var index = 0; index < pageCount; index++)
                                if (rawPages[index].Length <= MaximumTextBytesPerPage)
                                    pages[index] = pages[index] with { RawText = rawPages[index] };
                    }
                    fields = ContractFieldExtractor.ExtractDocument(pages, asOf);
                    var missing = ContractAnalysisReadiness.Evaluate(fields, []).MissingFields;
                    if (missing.Length > 0)
                    {
                        var hasFinancialGap = missing.Any(key => key is "contract_amount" or "contract_interest" or "variable_index");
                        var hasPartyGap = missing.Any(key => key is "borrower" or "institution" or "contract_number");
                        await Parallel.ForEachAsync(Enumerable.Range(0, Math.Min(2, pageCount)),
                            new ParallelOptions { MaxDegreeOfParallelism = 2, CancellationToken = recoveryDeadline.Token },
                            async (index, pageToken) =>
                            {
                                if (hasFinancialGap)
                                    pages[index] = pages[index] with { FocusedRecognizedText = await ReadRegionAsync(true) };
                                if (hasPartyGap)
                                    pages[index] = pages[index] with { PartiesRecognizedText = await ReadRegionAsync(false) };

                                async Task<string?> ReadRegionAsync(bool readFinancialTable)
                                {
                                    try
                                    {
                                        return await RecognizeFocusedAsync(pdf, index + 1, directory.FullName,
                                            readFinancialTable, pageToken);
                                    }
                                    catch (ContractOcrException)
                                    {
                                        return null;
                                    }
                                }
                            });
                    }
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { }
                catch (ContractOcrException) { }
                fields = ContractFieldExtractor.ExtractDocument(pages, asOf);
            }
            if (fields.Extracted.Length == 0 && !pages.Any(page => ContractFieldExtractor.HasUsefulText(page.Text)
                || page.RecognizedText is { } recognized && ContractFieldExtractor.HasUsefulText(recognized)))
                throw new ContractOcrException("no_readable_text");
            return new OcrResult(fields, pages);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static async Task<string> RecognizeFocusedAsync(string pdf, int page, string directory,
        bool readFinancialTable, CancellationToken cancellationToken)
    {
        var number = page.ToString(CultureInfo.InvariantCulture);
        var prefix = Path.Combine(directory, $"{(readFinancialTable ? "finance" : "parties")}-{number}");
        // Read the operation table from the lower part, or the qualification from the upper part.
        // Keep that region as an independent source to avoid pretending it is a continuous full page.
        await RunAsync("pdftoppm", ["-f", number, "-l", number, "-scale-to", "4200",
            "-y", readFinancialTable ? "2150" : "0", "-H", readFinancialTable ? "2050" : "2750",
            "-singlefile", "-gray", "-png", pdf, prefix], "pdf_render_failed", cancellationToken);
        await RunAsync("tesseract", [prefix + ".png", prefix, "-l", "por", "--psm", "6",
            "-c", "preserve_interword_spaces=1"], "ocr_failed", cancellationToken);
        return await ReadPageAsync(prefix + ".txt", cancellationToken);
    }

    private static HashSet<int> ReadRasterPages(string images)
    {
        var areas = new Dictionary<int, double>();
        foreach (var line in images.Split('\n'))
        {
            var columns = line.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (columns.Length < 15 || columns[2] != "image"
                || !int.TryParse(columns[0], CultureInfo.InvariantCulture, out var page)
                || !int.TryParse(columns[3], CultureInfo.InvariantCulture, out var width)
                || !int.TryParse(columns[4], CultureInfo.InvariantCulture, out var height)
                || !int.TryParse(columns[^4], CultureInfo.InvariantCulture, out var horizontalDpi)
                || !int.TryParse(columns[^3], CultureInfo.InvariantCulture, out var verticalDpi)
                || horizontalDpi <= 0 || verticalDpi <= 0)
                continue;

            // Estimate the placed image area in inches, not its stored pixel count.
            // Ignore masks and small graphics while also detecting a page split into scan strips.
            var widthInches = (double)width / horizontalDpi;
            var heightInches = (double)height / verticalDpi;
            if (widthInches >= 2 && heightInches >= 0.35 && width >= 240 && height >= 55)
                areas[page] = areas.GetValueOrDefault(page) + widthInches * heightInches;
        }

        return areas.Where(entry => entry.Value >= 4).Select(entry => entry.Key).ToHashSet();
    }

    private static async Task<(string Text, string? Alternate)> RecognizePageAsync(
        string pdf, string pageNumber, string imagePrefix, bool compareTableLayout, CancellationToken cancellationToken)
    {
        await RunAsync("pdftoppm",
            ["-f", pageNumber, "-l", pageNumber, "-scale-to", MaximumImageSide.ToString(CultureInfo.InvariantCulture),
                "-singlefile", "-gray", "-png", pdf, imagePrefix], "pdf_render_failed", cancellationToken);
        var image = imagePrefix + ".png";
        var output = imagePrefix + ".txt";
        var text = await RunOcrAsync("1");
        string? alternate = null;
        if (!ContractFieldExtractor.HasUsefulText(text))
        {
            var sparseText = await RunOcrAsync("11");
            if (ContractFieldExtractor.HasUsefulText(sparseText) || string.IsNullOrWhiteSpace(text))
                text = sparseText;
        }
        else if (compareTableLayout)
        {
            try
            {
                var sparseText = await RunOcrAsync("11");
                if (ContractFieldExtractor.HasUsefulText(sparseText)) alternate = sparseText;
            }
            catch (ContractOcrException exception) when (exception.Code is "ocr_failed" or "processing_timeout")
            {
                // Keep the ordinary OCR result if the optional comparison fails.
            }
        }
        File.Delete(image);
        File.Delete(output);
        return (text, alternate);

        async Task<string> RunOcrAsync(string segmentation)
        {
            await RunAsync("tesseract", [image, imagePrefix, "-l", "por", "--psm", segmentation,
                "-c", "preserve_interword_spaces=1"], "ocr_failed", cancellationToken);
            return await ReadPageAsync(output, cancellationToken);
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
