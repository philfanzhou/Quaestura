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
}
