using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;

namespace Quaestura.Service.Validation;

/// <summary>
/// Image upload validation and canonical object type selection.
/// Throws <see cref="InvalidOperationException"/> with English message; the ServiceMantle
/// Problem Details conditional mapping for <see cref="InvalidOperationException"/> maps it to
/// HTTP 400 + errorCode <c>quaestura.validation_invalid_image</c> (with the original
/// <c>QUAESTURA_VALIDATION_INVALID_IMAGE</c> projected through the
/// <c>quaesturaErrorCode</c> extension field).
/// </summary>
public static class ImageValidationHelper
{
    /// <summary>The byte count of one megabyte, used for the size limit and its message.</summary>
    private const int BytesPerMegabyte = 1024;

    /// <summary>The largest accepted image size, in bytes.</summary>
    private const int MaxFileSizeBytes = 10 * BytesPerMegabyte * BytesPerMegabyte;

    private static readonly Dictionary<byte[], string> ImageMagicNumbers = new()
    {
        { new byte[] { 0xFF, 0xD8, 0xFF }, "JPEG" },
        { new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }, "PNG" },
        { new byte[] { 0x47, 0x49, 0x46, 0x38, 0x37, 0x61 }, "GIF" },
        { new byte[] { 0x47, 0x49, 0x46, 0x38, 0x39, 0x61 }, "GIF" },
        { new byte[] { 0x52, 0x49, 0x46, 0x46 }, "WebP" },
        { new byte[] { 0x42, 0x4D }, "BMP" },
    };

    /// <summary>
    /// Validate a single uploaded file. Reads bytes from the IFormFile stream.
    /// </summary>
    public static async Task<(byte[] Bytes, string Extension, string ContentType)> ReadAndValidateAsync(
        IFormFile file, CancellationToken ct)
    {
        if (file == null || file.Length == 0)
        {
            throw new InvalidOperationException("Image data is empty");
        }

        if (file.Length > MaxFileSizeBytes)
        {
            throw new InvalidOperationException(
                $"Image size exceeds {MaxFileSizeBytes / BytesPerMegabyte / BytesPerMegabyte}MB");
        }

        ct.ThrowIfCancellationRequested();
        await using var input = file.OpenReadStream();
        var bytes = new byte[checked((int)file.Length)];
        var count = await input.ReadAtLeastAsync(bytes, bytes.Length, throwOnEndOfStream: false, ct);
        if (count != bytes.Length || await input.ReadAsync(new byte[1], ct) != 0)
            throw new InvalidOperationException("Image length does not match the upload.");

        if (Path.GetExtension(file.FileName).Equals(".svg", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(file.ContentType.Split(';')[0].Trim(), "image/svg+xml", StringComparison.OrdinalIgnoreCase))
            return (SvgDiagram.Normalize(bytes), ".svg", "image/svg+xml");

        foreach (var (magic, kind) in ImageMagicNumbers)
        {
            if (!MatchesMagicNumber(bytes, magic)) continue;
            var type = kind.ToLowerInvariant();
            return (bytes, kind == "JPEG" ? ".jpg" : "." + type, "image/" + type);
        }
        throw new InvalidOperationException("Image format not supported. Use JPEG, PNG, GIF, WebP, BMP or a supported SVG diagram.");
    }

    private static bool MatchesMagicNumber(byte[] data, byte[] magic)
    {
        if (data.Length < magic.Length) return false;
        for (int i = 0; i < magic.Length; i++)
        {
            if (data[i] != magic[i]) return false;
        }
        return true;
    }
}
