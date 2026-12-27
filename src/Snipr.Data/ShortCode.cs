using System.Buffers;

namespace Snipr.Data;

public static class ShortCode
{
    public const int MinLength = 4;
    public const int MaxLength = 32;

    private static readonly SearchValues<char> AllowedCharacters =
        SearchValues.Create("0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz-_");

    public static bool IsValid(string code) =>
        code.Length is >= MinLength and <= MaxLength && !code.AsSpan().ContainsAnyExcept(AllowedCharacters);
}
