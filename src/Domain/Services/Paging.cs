namespace Quaestura.Domain.Services;

/// <summary>
/// Shared paging rules for the catalog queries: the first page is 1, a page size the caller
/// did not supply falls back to the default, and the queries that bound the page size cap it.
/// </summary>
internal static class Paging
{
    /// <summary>The page size applied when the caller supplies no usable one.</summary>
    internal const int DefaultSize = 10;

    /// <summary>The largest page size accepted by the queries that bound it.</summary>
    internal const int MaxSize = 100;

    /// <summary>Returns the requested page, or the first page when the request is not usable.</summary>
    internal static int NormalizePage(int page) => page < 1 ? 1 : page;

    /// <summary>Returns the requested page size, or <see cref="DefaultSize"/> when it is not usable.</summary>
    internal static int NormalizeSize(int size) => size < 1 ? DefaultSize : size;

    /// <summary>Returns the requested page size bounded by <see cref="MaxSize"/>.</summary>
    internal static int NormalizeCappedSize(int size)
    {
        var normalized = NormalizeSize(size);
        return normalized > MaxSize ? MaxSize : normalized;
    }
}
