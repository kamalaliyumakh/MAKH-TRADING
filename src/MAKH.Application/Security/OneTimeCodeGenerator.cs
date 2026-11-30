using System.Globalization;
using System.Security.Cryptography;

namespace MAKH.Application.Security;

public static class OneTimeCodeGenerator
{
    public static string Generate() =>
        RandomNumberGenerator.GetInt32(1_000_000).ToString("D6", CultureInfo.InvariantCulture);
}
