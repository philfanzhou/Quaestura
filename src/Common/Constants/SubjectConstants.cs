namespace Quaestura.Common.Constants;

public static class SubjectConstants
{
    public const int MinValue = 1;
    public const int MaxValue = 9;

    public static bool IsValid(int subject) =>
        subject >= MinValue && subject <= MaxValue;
}
