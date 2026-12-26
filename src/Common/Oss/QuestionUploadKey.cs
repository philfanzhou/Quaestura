using System;

namespace Quaestura.Common.Oss;

public static class QuestionUploadKey
{
    public static string NewFileName(string extension) => $"qv2_{Guid.NewGuid():N}{extension}";

    // Only new, uniquely generated question uploads belong exclusively to this write.
    // Historical paths may be shared. Never infer ownership from the bucket alone.
    public static bool IsExclusiveUpload(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        var parts = path.Split('/');
        if (parts.Length != 6 || parts[0] != "questions" ||
            !DateOnly.TryParseExact($"{parts[1]}-{parts[2]}-{parts[3]}", "yyyy-MM-dd",
                System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out _) ||
            !Guid.TryParseExact(parts[4], "N", out _)) return false;
        var file = parts[5].Split('_', '.');
        return file.Length == 4 && int.TryParse(file[0], out var slot) && slot >= 0 &&
            file[1] == "qv2" && Guid.TryParseExact(file[2], "N", out _) &&
            file[3] is "jpg" or "png" or "gif" or "webp" or "bmp" or "svg";
    }
}
