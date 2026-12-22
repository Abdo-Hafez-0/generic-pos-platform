using System.Globalization;
using CashManagement.Contracts;
using Platform.Application.Abstractions.Authorization;

namespace POS.Application.Commands;

/// <summary>
/// MISS-17: the refusal when the drawer holds less cash than is to be given out. How much it holds is said only to someone who may see the
/// expected cash - a cashier counts the drawer without knowing it.
/// </summary>
public static class DrawerCash
{
    /// <param name="less">What is asked for, after "less than": "12.00", "the refund of 12.00".</param>
    public static async Task<string> TooLittleAsync(IAuthorizationService? authorization, decimal holds, string less, CancellationToken cancellationToken)
        => authorization is not null && await authorization.IsAllowedAsync(CashCapabilities.ViewExpected, cancellationToken)
            ? $"The drawer holds {holds.ToString("0.00", CultureInfo.InvariantCulture)}, less than {less}."
            : $"The drawer holds less than {less}.";
}
