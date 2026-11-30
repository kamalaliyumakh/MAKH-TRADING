using MAKH.Application.Security;
using Xunit;

namespace MAKH.Architecture.Tests;

public sealed class OneTimeCodeGeneratorTests
{
    [Fact]
    public void PreservesTheSixAsciiDigitVerificationCodeFormat()
    {
        for (var index = 0; index < 32; index++)
        {
            var code = OneTimeCodeGenerator.Generate();
            Assert.Equal(6, code.Length);
            Assert.All(code, digit => Assert.InRange(digit, '0', '9'));
        }
    }
}
