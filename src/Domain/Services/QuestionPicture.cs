using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Quaestura.Domain.Services;

public sealed record QuestionPicture(string Path, decimal PrintWidthMm)
{
    public const decimal DefaultWidthMm = 80m;

    // Use the stored path, never a short-lived download URL. Include the slot to
    // distinguish duplicate paths and invalidate stale edits on replacement.
    public string Key(int slot) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{slot}:{Path}")));

    public static void ValidateWidths(decimal[]? widths, int count)
    {
        if (widths != null && (widths.Length != count || widths.Any(w => w is < 1 or > 182)))
            throw new InvalidQuestionPresentation("Provide one print width from 1 to 182 mm per picture in upload order.");
    }

    public static string? Pack(List<string> paths, decimal[]? widths)
    {
        ValidateWidths(widths, paths.Count);
        return paths.Count == 0 ? null : JsonSerializer.Serialize(
            paths.Select((path, i) => new QuestionPicture(path, widths?[i] ?? DefaultWidthMm)), JsonSerializerOptions.Web);
    }

    public static QuestionPicture[] Read(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return [];
        using var document = JsonDocument.Parse(value);
        if (document.RootElement.ValueKind == JsonValueKind.Null) return [];
        if (document.RootElement.ValueKind != JsonValueKind.Array) throw new JsonException("Invalid picture list.");
        return document.RootElement.EnumerateArray().Select(item =>
            item.ValueKind == JsonValueKind.String
                ? new QuestionPicture(item.GetString()!, DefaultWidthMm)
                : item.Deserialize<QuestionPicture>(JsonSerializerOptions.Web)
                    ?? throw new JsonException("Invalid picture entry.")).ToArray();
    }
}
