using System.Buffers.Binary;
using System.Net.Sockets;
using System.Text;
using PdfSharp.Pdf;
using PdfSharp.Pdf.Advanced;
using PdfSharp.Pdf.IO;
using SkiaSharp;

namespace Banking.Api.Modules.Documents;

internal interface IMalwareScanner
{
    Task<bool> HasMalware(byte[] bytes, CancellationToken cancellationToken);
}

internal sealed class ClamAvScanner(IConfiguration configuration) : IMalwareScanner
{
    public async Task<bool> HasMalware(byte[] bytes, CancellationToken cancellationToken)
    {
        var host = configuration["ClamAv:Host"] ?? throw new InvalidOperationException("The scanner host must be configured.");
        var port = configuration.GetValue("ClamAv:Port", 3310);
        using var client = new TcpClient();
        await client.ConnectAsync(host, port, cancellationToken);
        await using var stream = client.GetStream();
        await stream.WriteAsync("zINSTREAM\0"u8.ToArray(), cancellationToken);
        var chunkSize = new byte[4];
        for (var offset = 0; offset < bytes.Length;)
        {
            var length = Math.Min(bytes.Length - offset, 64 * 1024);
            BinaryPrimitives.WriteInt32BigEndian(chunkSize, length);
            await stream.WriteAsync(chunkSize, cancellationToken);
            await stream.WriteAsync(bytes.AsMemory(offset, length), cancellationToken);
            offset += length;
        }
        Array.Clear(chunkSize);
        await stream.WriteAsync(chunkSize, cancellationToken);

        var buffer = new byte[2048];
        for (var offset = 0; offset < buffer.Length;)
        {
            var count = await stream.ReadAsync(buffer.AsMemory(offset), cancellationToken);
            if (count == 0)
            {
                break;
            }
            var terminator = Array.IndexOf(buffer, (byte)0, offset, count);
            if (terminator >= 0)
            {
                var verdict = Encoding.ASCII.GetString(buffer, 0, terminator);
                if (verdict == "stream: OK")
                {
                    return false;
                }
                if (verdict.StartsWith("stream: ", StringComparison.Ordinal) && verdict.EndsWith(" FOUND", StringComparison.Ordinal))
                {
                    return true;
                }
                break;
            }
            offset += count;
        }
        throw new IOException("The scanner did not return a supported verdict.");
    }
}

internal static class KycInspection
{
    private static readonly HashSet<string> RestrictedPdfKeys = new(StringComparer.Ordinal)
    {
        "/AA", "/JavaScript", "/JS", "/Launch", "/EmbeddedFiles", "/EF", "/RichMedia", "/XFA", "/AF",
    };

    public static string? Check(string type, byte[] data)
    {
        if (!HasSignature(type, data))
        {
            return "TYPE_MISMATCH";
        }
        try
        {
            using var stream = new MemoryStream(data, writable: false);
            return type == "application/pdf" ? CheckPdf(stream) : CheckImage(stream);
        }
        catch (Exception exception) when (exception is PdfReaderException or ArgumentException or InvalidDataException or FormatException)
        {
            return "UNREADABLE";
        }
    }

    private static bool HasSignature(string type, ReadOnlySpan<byte> data) => type switch
    {
        "application/pdf" => data.StartsWith("%PDF-"u8),
        "image/png" => data.StartsWith(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }),
        "image/jpeg" => data.StartsWith(new byte[] { 0xFF, 0xD8, 0xFF }),
        _ => false,
    };

    private static string? CheckPdf(Stream stream)
    {
        using var pdf = PdfReader.Open(stream, PdfDocumentOpenMode.Import);
        if (pdf.PageCount == 0)
        {
            return "UNREADABLE";
        }
        var pending = new Stack<PdfItem>(pdf.Internals.GetAllObjects());
        var visited = new HashSet<PdfItem>(ReferenceEqualityComparer.Instance);
        while (pending.TryPop(out var item))
        {
            if (!visited.Add(item))
            {
                continue;
            }
            if (visited.Count > 50_000)
            {
                return "UNREADABLE";
            }
            if (item is PdfReference { Value: { } target })
            {
                pending.Push(target);
            }
            if (item is PdfDictionary dictionary)
            {
                var action = dictionary.Elements.GetName("/S");
                if (dictionary.Elements.GetName("/Type") == "/EmbeddedFile" ||
                    action is "/JavaScript" or "/Launch" or "/SubmitForm" or "/ImportData" or "/GoToR" or "/GoToE" ||
                    dictionary.Elements.Keys.Any(RestrictedPdfKeys.Contains))
                {
                    return "ACTIVE_CONTENT";
                }
                foreach (var value in dictionary.Elements.Values.OfType<PdfItem>())
                {
                    pending.Push(value);
                }
            }
            if (item is PdfArray array)
            {
                foreach (var value in array.Elements.OfType<PdfItem>())
                {
                    pending.Push(value);
                }
            }
        }
        return null;
    }

    private static string? CheckImage(Stream stream)
    {
        using var codec = SKCodec.Create(stream);
        if (codec is null || codec.Info.Width is < 1 or > 4096 || codec.Info.Height is < 1 or > 4096 ||
            (long)codec.Info.Width * codec.Info.Height > 8_000_000)
        {
            return "UNREADABLE";
        }
        using var pixels = new SKBitmap(codec.Info);
        return codec.GetPixels(pixels.Info, pixels.GetPixels()) == SKCodecResult.Success ? null : "UNREADABLE";
    }
}
