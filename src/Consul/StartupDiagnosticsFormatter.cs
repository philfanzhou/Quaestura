namespace Quaestura.Consul;

public static class StartupDiagnosticsFormatter
{
    // A secret this short shows no characters; one up to EdgeMaskedSecretLength characters keeps
    // one edge character on each side; any longer secret keeps LongSecretEdgeLength per side.
    private const int FullyMaskedSecretLength = 4;
    private const int EdgeMaskedSecretLength = 8;
    private const int ShortSecretEdgeLength = 1;
    private const int LongSecretEdgeLength = 4;

    // Startup diagnostics truncate error text to this many characters.
    private const int MaxErrorLength = 240;

    public static string MaskSecret(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return "<empty>";
        }

        var trimmed = value.Trim();
        if (trimmed.Length <= FullyMaskedSecretLength)
        {
            return "****";
        }

        if (trimmed.Length <= EdgeMaskedSecretLength)
        {
            return string.Concat(trimmed.AsSpan(0, ShortSecretEdgeLength), "***", trimmed.AsSpan(trimmed.Length - ShortSecretEdgeLength));
        }

        return string.Concat(trimmed.AsSpan(0, LongSecretEdgeLength), "***", trimmed.AsSpan(trimmed.Length - LongSecretEdgeLength));
    }

    public static string SummarizePrefixes(IEnumerable<string>? values)
    {
        if (values == null)
        {
            return "<none>";
        }

        var items = values.Where(static item => !string.IsNullOrWhiteSpace(item)).ToArray();
        return items.Length == 0 ? "<none>" : string.Join(",", items);
    }

    public static string SummarizeValue(string? value)
    {
        return string.IsNullOrWhiteSpace(value) ? "<empty>" : value;
    }

    public static string SummarizeError(string? error)
    {
        if (string.IsNullOrWhiteSpace(error))
        {
            return "<none>";
        }

        return error.Length <= MaxErrorLength ? error : $"{error[..MaxErrorLength]}...";
    }

    public static string SummarizePassword(string? password)
    {
        return string.IsNullOrWhiteSpace(password)
            ? "<empty>"
            : $"<masked:length={password.Length}>";
    }

    public static void WriteBootstrap(string message)
    {
        Console.WriteLine($"[BOOT] {message}");
    }
}
