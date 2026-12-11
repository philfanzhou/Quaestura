using System;
using FluentValidation;

namespace Quaestura.Service.Endpoints;

/// <summary>
/// The shared parsing of the UUID request parameters the endpoints read. Every malformed
/// parameter stops the request with the same "{name} is not a valid UUID" message the
/// endpoints answered before.
/// </summary>
internal static class GuidParameter
{
    /// <summary>
    /// Parses the parameter as a UUID and reports the invalid value as a validation failure.
    /// </summary>
    internal static Guid Parse(string? value, string name)
    {
        if (!Guid.TryParse(value, out var parsed))
        {
            throw new ValidationException($"{name} is not a valid UUID");
        }

        return parsed;
    }

    /// <summary>
    /// Resolves the id of an upsert request: the UUID the request carries, or a fresh one when
    /// it carries none. <c>isCreate</c> reports whether the request asked for a new entity; a
    /// request that carries an id it cannot parse still updates, exactly as before.
    /// </summary>
    internal static (Guid Id, bool IsCreate) ResolveUpsertId(string? value)
    {
        var id = string.IsNullOrWhiteSpace(value) || !Guid.TryParse(value, out var parsed)
            ? Guid.NewGuid()
            : parsed;
        return (id, string.IsNullOrWhiteSpace(value));
    }
}
