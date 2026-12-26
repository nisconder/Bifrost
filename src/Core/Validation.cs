using System.Diagnostics.CodeAnalysis;

namespace HarnessBridge;

internal static class Validation
{
    internal static bool IsTokenChar(char c) => char.IsAsciiLetterOrDigit(c) || c is '-' or '_';

    internal static void RejectInputIf([DoesNotReturnIf(true)] bool invalid, string message)
    {
        if (invalid) throw new ArgumentException(message);
    }

    internal static void RejectStateIf([DoesNotReturnIf(true)] bool conflict, string message)
    {
        if (conflict) throw new InvalidOperationException(message);
    }
}
