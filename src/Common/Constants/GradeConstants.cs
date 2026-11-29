namespace Quaestura.Common.Constants;

public static class GradeConstants
{
    public const int MinValue = 1;
    public const int MaxValue = 12;

    public static bool IsValid(int grade) =>
        grade >= MinValue && grade <= MaxValue;
}
