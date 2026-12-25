using System.Runtime.CompilerServices;

namespace Packboat.Tests.Support;

internal static class Expect
{
    // Reports the failed expression, which Assert.True on its own does not.
    internal static void Check(bool success, [CallerArgumentExpression(nameof(success))] string? expression = null) =>
        Assert.True(success, expression);
}
