using System;
using System.Globalization;
using System.Linq;

namespace Quaestura.Domain.Services;

public sealed class InvalidQuestionPresentation(string message) : Exception(message);

public static class QuestionPresentation
{
    private const string PlainFormat = "plain";
    private const string RichFormat = "rich";
    private const string ImageMarkerStart = "[[image:";
    private const string ImageMarkerEnd = "]]";

    public static void Validate(string? format, string? stem, string[]? options, string[]? sources, int pictureCount)
    {
        if (format is not (null or PlainFormat or RichFormat))
            throw new InvalidQuestionPresentation("contentFormat must be plain or rich.");
        if (sources?.Any(string.IsNullOrWhiteSpace) == true)
            throw new InvalidQuestionPresentation("Each source must have a name.");
        if (format == RichFormat && stem != null) ValidatePictures(stem, pictureCount);
        foreach (var option in options ?? [])
        {
            if (string.IsNullOrWhiteSpace(option))
                throw new InvalidQuestionPresentation("Each option must have content.");
            ValidatePictures(option, pictureCount);
        }
    }

    private static void ValidatePictures(string text, int count)
    {
        var offset = 0;
        while ((offset = text.IndexOf(ImageMarkerStart, offset, StringComparison.Ordinal)) >= 0)
        {
            var start = offset + ImageMarkerStart.Length;
            var end = text.IndexOf(ImageMarkerEnd, start, StringComparison.Ordinal);
            if (end < 0 || !int.TryParse(text.AsSpan(start, end - start), NumberStyles.None,
                    CultureInfo.InvariantCulture, out var number) || number < 1 || number > count)
                throw new InvalidQuestionPresentation("An image reference must identify a picture in this question.");
            offset = end + ImageMarkerEnd.Length;
        }
    }
}
