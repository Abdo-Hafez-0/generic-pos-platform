using System.Globalization;
using System.Text;
using Client.Hardware.Transport;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Platform.Application.Abstractions.Hardware;
using Platform.Core.Results;

namespace Client.Hardware.Printing;

/// <summary>When a receipt is sent as a picture instead of text (FIX-13a).</summary>
public enum ReceiptImageMode
{
    /// <summary>Only when a text cannot be printed with the printer's basic character set (anything outside printable ASCII).</summary>
    Auto,

    /// <summary>Every receipt.</summary>
    Always,

    /// <summary>Never: characters outside ASCII print as '?'.</summary>
    Never
}

/// <summary>
/// Turns a printer-independent receipt into ESC/POS bytes. The receipt is first laid out as lines (<see cref="Layout"/>); those are sent as
/// ASCII text, or - FIX-13a - drawn as a picture by an <see cref="IReceiptImageRenderer"/> and sent with GS v 0 when a text needs more than
/// ASCII (Arabic, accents ...). Without a renderer, characters outside ASCII print as '?'.
/// </summary>
public static class EscPosReceiptFormatter
{
    private const byte Esc = 0x1B;
    private const byte Gs = 0x1D;

    /// <summary>Rows per GS v 0 command: printers limit the size of one raster command, so tall receipts go in bands.</summary>
    public const int RasterBandRows = 128;

    public static byte[] Format(ReceiptDocument receipt, int charactersPerLine, bool cutPaper,
        IReceiptImageRenderer? renderer = null, ReceiptImageMode imageMode = ReceiptImageMode.Auto, int dotsPerLine = 576)
    {
        var width = Math.Clamp(charactersPerLine, 16, 80);
        var lines = Layout(receipt, width);

        var asImage = renderer is not null && imageMode switch
        {
            ReceiptImageMode.Always => true,
            ReceiptImageMode.Never => false,
            _ => lines.Any(l => !IsPlainAscii(l.Left) || !IsPlainAscii(l.Right)),
        };

        var output = new List<byte> { Esc, 0x40 };                 // initialise
        if (asImage)
            output.AddRange(Raster(renderer!.Render(lines, Math.Max(8, dotsPerLine / 8 * 8))));
        else
            output.AddRange(Text(lines, width, Math.Max(8, dotsPerLine / 8 * 8)));

        output.AddRange([0x0A, 0x0A]);
        if (cutPaper) output.AddRange([Gs, 0x56, 0x42, 0x00]);    // feed and partial cut
        return [.. output];
    }

    /// <summary>The receipt as lines, wrapped to <paramref name="width"/> characters (the same lines are printed as text or drawn as a picture).</summary>
    public static IReadOnlyList<ReceiptImageLine> Layout(ReceiptDocument receipt, int width)
    {
        var lines = new List<ReceiptImageLine>();
        void Rule() => lines.Add(new ReceiptImageLine("", Rule: true));

        // MISS-11d-2 (owner's choice A): a Saudi invoice labels everything in Arabic and English - the English word first, so every line
        // reads left to right with its amount on the right
        var bilingual = receipt.Fiscal?.BilingualLabels == true;
        string L(string english) => !bilingual || !Arabic.TryGetValue(english.Trim(), out var arabic) ? english
            : english.StartsWith("*** ", StringComparison.Ordinal) ? english[..^4] + " " + arabic + " ***"   // *** RETURN إرجاع ***
            : english + " " + arabic;

        // a payment method ("Card (Visa)"): its first word in Arabic too
        string Method(string method) => Arabic.ContainsKey(method) ? L(method) : method.Split(' ', 2) is [var word, var rest] ? L(word) + " " + rest : L(method);
        var isPayment = receipt.Account is { IsPayment: true } or { IsPayOut: true };   // MISS-12b/12c: money in or out of the customer's account
        var isPayOut = receipt.Account is { IsPayOut: true };

        if (!string.IsNullOrWhiteSpace(receipt.StoreName))
            foreach (var l in Wrap(receipt.StoreName!, width)) lines.Add(new ReceiptImageLine(l, Bold: true, Center: true));

        foreach (var header in receipt.HeaderLines ?? [])
            foreach (var l in Wrap(header, width)) lines.Add(new ReceiptImageLine(l, Center: true));

        // MISS-12d: a slip (a short statement) - the shop's header, its own title and lines, the footer; nothing of a sale
        if (receipt.Slip is { } slip)
        {
            Rule();
            foreach (var l in Wrap(slip.Title, width)) lines.Add(new ReceiptImageLine(l, Bold: true, Center: true));
            foreach (var line in slip.Lines)
            {
                if (line.Rule) Rule();
                else if (string.IsNullOrEmpty(line.Right))
                    foreach (var l in Wrap(line.Left, width)) lines.Add(new ReceiptImageLine(l, Bold: line.Bold));
                else lines.Add(new ReceiptImageLine(line.Left, line.Right, Bold: line.Bold));
            }

            Rule();
            foreach (var footer in receipt.FooterLines ?? [])
                foreach (var l in Wrap(footer, width)) lines.Add(new ReceiptImageLine(l, Center: true));
            return lines;
        }

        // MISS-11d-2 (owner's choice A): the invoice's title and the VAT number on top
        foreach (var top in receipt.Fiscal?.TopLines ?? [])
            foreach (var l in Wrap(top, width)) lines.Add(new ReceiptImageLine(l, Bold: true, Center: true));

        Rule();
        if (receipt.IsCopy) lines.Add(new ReceiptImageLine(L("*** COPY ***"), Bold: true, Center: true));   // MISS-07c: a reprint
        if (isPayment)
        {
            lines.Add(new ReceiptImageLine(L(isPayOut ? "*** PAID OUT ***" : "*** PAYMENT ***"), Bold: true, Center: true));
            lines.Add(new ReceiptImageLine(L(isPayOut ? "Paid out" : "Payment"), receipt.Reference));
        }
        else if (receipt.Return is { } returned)
        {
            // MISS-10c: a return receipt - its own number and the receipt of the sale it returns
            lines.Add(new ReceiptImageLine(L("*** RETURN ***"), Bold: true, Center: true));
            lines.Add(new ReceiptImageLine(L("Return"), receipt.Reference));
            lines.Add(new ReceiptImageLine(L(bilingual ? "Of invoice" : "Of receipt"), returned.OriginalReference));
        }
        else
            lines.Add(new ReceiptImageLine(L(bilingual ? "Invoice" : "Receipt"), receipt.Reference));
        lines.Add(new ReceiptImageLine(receipt.IssuedAt.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)));
        if (!string.IsNullOrWhiteSpace(receipt.Cashier))
            lines.Add(bilingual ? new ReceiptImageLine(L("Cashier"), receipt.Cashier!) : new ReceiptImageLine("Cashier " + receipt.Cashier));
        Rule();

        foreach (var item in receipt.Lines ?? [])
        {
            foreach (var l in Wrap(item.WrittenOff ? item.Description + "  " + L("(damaged)") : item.Description, width)) lines.Add(new ReceiptImageLine(l));
            lines.Add(new ReceiptImageLine($"  {Quantity(item.Quantity)} x {Money(item.UnitPrice)}", Money(item.LineTotal + item.Discount)));
            if (item.Discount > 0m) lines.Add(new ReceiptImageLine(L("  discount"), "-" + Money(item.Discount)));   // FIX-08c
        }

        if (!isPayment) Rule();   // MISS-12b: a payment has no lines between the two rules
        var discountTotal = (receipt.Lines ?? []).Sum(l => l.Discount);
        if (discountTotal > 0m)
        {
            lines.Add(new ReceiptImageLine(L("Subtotal"), Money(receipt.Total + discountTotal)));
            lines.Add(new ReceiptImageLine(L("Discount"), "-" + Money(discountTotal)));
        }

        if (isPayment)
            lines.Add(new ReceiptImageLine(L(isPayOut ? "AMOUNT PAID OUT" : "AMOUNT PAID"), Money(receipt.Total), Bold: true));
        else if (receipt.Fiscal?.VatTotals is { } vat)
        {
            // MISS-11d-2 (owner's choice A): the invoice's own totals - excluding VAT, the VAT, including VAT - and the halala of rounding when
            // what was charged differs from them (ZATCA's payable rounding amount)
            var sign = receipt.Return is null ? string.Empty : "-";
            var rate = receipt.Taxes is [{ } only] ? $" {Quantity(only.Rate * 100m)}%" : string.Empty;
            lines.Add(new ReceiptImageLine(L("Total excl. VAT"), sign + Money(vat.TotalExcludingVat)));
            lines.Add(new ReceiptImageLine(bilingual ? "VAT" + rate + " " + Arabic["VAT"] : "VAT" + rate, sign + Money(vat.Vat)));   // the rate next to its word
            lines.Add(new ReceiptImageLine(L("Total incl. VAT"), sign + Money(vat.TotalIncludingVat), Bold: receipt.Total == vat.TotalIncludingVat));
            if (receipt.Total != vat.TotalIncludingVat)
            {
                lines.Add(new ReceiptImageLine(L("Rounding"), sign + Money(receipt.Total - vat.TotalIncludingVat)));
                lines.Add(new ReceiptImageLine(L(receipt.Return is null ? "TOTAL" : "REFUND TOTAL"), sign + Money(receipt.Total), Bold: true));
            }
        }
        else
        {
            if (receipt.Return is not null)
                lines.Add(new ReceiptImageLine(L("REFUND TOTAL"), "-" + Money(receipt.Total), Bold: true));
            else
                lines.Add(new ReceiptImageLine(L("TOTAL"), Money(receipt.Total), Bold: true));

            // FIX-08b: prices include tax - the tax contained in the total, per rate
            foreach (var tax in receipt.Taxes ?? [])
                lines.Add(new ReceiptImageLine($"incl. tax {Quantity(tax.Rate * 100m)}%", Money(tax.Amount)));
        }

        foreach (var payment in receipt.AllPayments)
        {
            lines.Add(new ReceiptImageLine(Method(payment.Method), Money(payment.Amount)));
            if (payment.Tendered is { } tendered) lines.Add(new ReceiptImageLine(L("Tendered"), Money(tendered)));
            if (payment.Change is { } change) lines.Add(new ReceiptImageLine(L("Change"), Money(change)));
        }

        // MISS-12b (owner's decision): whose account, the balance after this receipt, and the customer's signature for a sale on account
        if (receipt.Account is { } account)
        {
            Rule();
            foreach (var l in Wrap(L("Customer") + " " + account.Customer, width)) lines.Add(new ReceiptImageLine(l));
            lines.Add(account.BalanceAfter switch
            {
                > 0m => new ReceiptImageLine(L("Balance owed"), Money(account.BalanceAfter), Bold: true),
                < 0m => new ReceiptImageLine(L("In your favour"), Money(-account.BalanceAfter), Bold: true),
                _ => new ReceiptImageLine(L("Balance"), Money(0m), Bold: true),
            });
            if (!string.IsNullOrWhiteSpace(account.Note))
                foreach (var l in Wrap(L("Note:") + " " + account.Note, width)) lines.Add(new ReceiptImageLine(l));
            if ((account.SignatureLine || account.IsPayOut) && receipt.Return is null)
            {
                lines.Add(new ReceiptImageLine(""));
                lines.Add(new ReceiptImageLine(L("Customer signature")));
                lines.Add(new ReceiptImageLine(""));
                lines.Add(new ReceiptImageLine(new string('_', width)));
            }
        }

        if (receipt.Return is { } refund)
        {
            foreach (var l in Wrap(L("Reason:") + " " + refund.Reason, width)) lines.Add(new ReceiptImageLine(l));
            lines.Add(new ReceiptImageLine(""));
            lines.Add(new ReceiptImageLine(L("Customer signature")));
            lines.Add(new ReceiptImageLine(""));
            lines.Add(new ReceiptImageLine(new string('_', width)));
        }

        // MISS-11c-2 (owner's choice: large and centred under the totals): the electronic receipt's QR code, its title and caption
        // (MISS-11d-2: Saudi Arabia prints nothing under it - its title is on top)
        if (receipt.Fiscal is { } fiscal && !string.IsNullOrWhiteSpace(fiscal.QrPayload))
        {
            Rule();
            lines.Add(new ReceiptImageLine("", Center: true, QrPayload: fiscal.QrPayload));
            if (!string.IsNullOrWhiteSpace(fiscal.Title))
                foreach (var l in Wrap(fiscal.Title, width)) lines.Add(new ReceiptImageLine(l, Bold: true, Center: true));
            if (!string.IsNullOrWhiteSpace(fiscal.Caption))
                foreach (var l in Wrap(fiscal.Caption, width)) lines.Add(new ReceiptImageLine(l, Center: true));
        }

        foreach (var footer in receipt.FooterLines ?? [])
            foreach (var l in Wrap(footer, width)) lines.Add(new ReceiptImageLine(l, Center: true));

        return lines;
    }

    /// <summary>ESC p: pulse the cash-drawer connector (pin 0 or 1) for <paramref name="onMs"/>, then rest <paramref name="offMs"/>.</summary>
    public static byte[] DrawerPulse(int pin, int onMs, int offMs)
        => [Esc, 0x70, (byte)(pin == 1 ? 1 : 0), (byte)Math.Clamp(onMs / 2, 1, 255), (byte)Math.Clamp(offMs / 2, 1, 255)];

    public static string Money(decimal value) => value.ToString("0.00", CultureInfo.InvariantCulture);

    /// <summary>MISS-11d-2: the receipt's labels in Arabic (a Saudi invoice prints each with its English beside it).</summary>
    private static readonly Dictionary<string, string> Arabic = new(StringComparer.Ordinal)
    {
        ["*** COPY ***"] = "نسخة", ["*** RETURN ***"] = "إرجاع", ["Return"] = "رقم الإرجاع", ["Of invoice"] = "للفاتورة",
        ["Invoice"] = "رقم الفاتورة", ["Cashier"] = "الكاشير", ["(damaged)"] = "(تالف)", ["discount"] = "خصم", ["Subtotal"] = "المجموع",
        ["Discount"] = "الخصم", ["Total excl. VAT"] = "الإجمالي بدون الضريبة", ["VAT"] = "ضريبة القيمة المضافة", ["Total incl. VAT"] = "الإجمالي شامل الضريبة",
        ["Rounding"] = "التقريب", ["TOTAL"] = "الإجمالي", ["REFUND TOTAL"] = "إجمالي المسترد", ["Tendered"] = "المدفوع", ["Change"] = "الباقي",
        ["Reason:"] = "السبب", ["Customer signature"] = "توقيع العميل", ["Cash"] = "نقدًا", ["Card"] = "بطاقة", ["Other"] = "أخرى",
        ["On account"] = "على الحساب", ["To account"] = "إلى الحساب", ["*** PAYMENT ***"] = "سداد", ["Payment"] = "رقم السداد", ["AMOUNT PAID"] = "المبلغ المسدد", ["*** PAID OUT ***"] = "صرف", ["Paid out"] = "رقم الصرف", ["AMOUNT PAID OUT"] = "المبلغ المصروف",
        ["Customer"] = "العميل", ["Balance owed"] = "الرصيد المستحق", ["In your favour"] = "رصيد لصالحك", ["Balance"] = "الرصيد", ["Note:"] = "ملاحظة",
    };

    public static string Quantity(decimal value) => value.ToString("0.###", CultureInfo.InvariantCulture);

    /// <summary>True when every character is printable ASCII (what a printer's basic character set prints the same everywhere).</summary>
    public static bool IsPlainAscii(string text) => text.All(c => c is >= ' ' and <= '~');

    private static IEnumerable<byte> Text(IReadOnlyList<ReceiptImageLine> lines, int width, int dotsPerLine)
    {
        var output = new List<byte>();
        var (center, bold) = (false, false);
        foreach (var line in lines)
        {
            if (line.QrPayload is { } qr)   // MISS-11c-2: the QR code as a picture between the text lines
            {
                output.AddRange(Raster(QrRaster.Draw(qr, dotsPerLine)));
                continue;
            }

            if (line.Center != center) { output.AddRange([Esc, 0x61, line.Center ? (byte)1 : (byte)0]); center = line.Center; }   // 1 centre, 0 left
            if (line.Bold != bold) { output.AddRange([Esc, 0x45, line.Bold ? (byte)1 : (byte)0]); bold = line.Bold; }
            var text = line.Rule ? new string('-', width) : Pair(line.Left, line.Right, width);
            output.AddRange(Encoding.ASCII.GetBytes(Clean(text)));
            output.Add(0x0A);
        }

        if (bold) output.AddRange([Esc, 0x45, 0]);
        if (center) output.AddRange([Esc, 0x61, 0]);
        return output;
    }

    /// <summary>GS v 0 (print raster bit image), in bands of <see cref="RasterBandRows"/> rows.</summary>
    private static IEnumerable<byte> Raster(MonochromeImage image)
    {
        var bytesPerRow = image.Width / 8;
        var output = new List<byte>();
        for (var top = 0; top < image.Height; top += RasterBandRows)
        {
            var rows = Math.Min(RasterBandRows, image.Height - top);
            output.AddRange([Gs, 0x76, 0x30, 0x00, (byte)(bytesPerRow % 256), (byte)(bytesPerRow / 256), (byte)(rows % 256), (byte)(rows / 256)]);
            output.AddRange(image.Rows.AsSpan(top * bytesPerRow, rows * bytesPerRow).ToArray());
        }

        return output;
    }

    private static string Clean(string text) => text.Replace('\r', ' ').Replace('\n', ' ');

    private static string Pair(string left, string right, int width)
    {
        if (right.Length == 0) return Truncate(left, width);

        var room = width - right.Length - 1;
        return Truncate(left, Math.Max(room, 0)).PadRight(Math.Max(room, 0) + 1) + right;
    }

    private static string Truncate(string text, int max) => text.Length <= max ? text : text[..max];

    private static IEnumerable<string> Wrap(string text, int width)
    {
        text = Clean(text).Trim();
        if (text.Length == 0) { yield return ""; yield break; }

        while (text.Length > width)
        {
            var cut = text.LastIndexOf(' ', width - 1);
            if (cut <= 0) cut = width;
            yield return text[..cut].TrimEnd();
            text = text[cut..].TrimStart();
        }

        yield return text;
    }
}

/// <summary>
/// MISS-11c-2: a QR code as printer dots - Matjar's own encoder (Platform.Core QrCode), each module a square of whole dots so the code stays
/// sharp, about <see cref="ReceiptImageLine.QrDots"/> wide with its quiet zone, centred on the paper.
/// </summary>
public static class QrRaster
{
    public static MonochromeImage Draw(string payload, int widthDots)
    {
        var code = Platform.Core.Codes.QrCode.Encode(payload);
        var width = Math.Max(8, widthDots / 8 * 8);
        var dot = ReceiptImageLine.QrModuleDots(code.Size, width);
        var side = (code.Size + 8) * dot;
        var left = Math.Max(0, (width - side) / 2) + 4 * dot;
        var rows = new byte[width / 8 * side];
        for (var y = 0; y < code.Size; y++)
            for (var x = 0; x < code.Size; x++)
            {
                if (!code[y, x]) continue;
                for (var dy = 0; dy < dot; dy++)
                    for (var dx = 0; dx < dot; dx++)
                    {
                        var (row, column) = ((y + 4) * dot + dy, left + x * dot + dx);
                        if (column < width) rows[row * (width / 8) + column / 8] |= (byte)(0x80 >> (column % 8));
                    }
            }

        return new MonochromeImage(width, side, rows);
    }
}

/// <summary>Receipt printer speaking ESC/POS over any <see cref="IDeviceTransport"/>. Never throws for device problems.</summary>
public sealed class EscPosReceiptPrinter(IDeviceTransport transport, int charactersPerLine = 42, bool cutPaper = true, ILogger? logger = null,
    IReceiptImageRenderer? imageRenderer = null, ReceiptImageMode imageMode = ReceiptImageMode.Auto, int dotsPerLine = 576) : IReceiptPrinter
{
    private const string Device = "receipt printer";
    private readonly ILogger _logger = logger ?? NullLogger.Instance;

    public Task<DeviceStatus> GetStatusAsync(CancellationToken cancellationToken = default) => transport.ProbeAsync(cancellationToken);

    public async Task<Result> PrintAsync(ReceiptDocument receipt, CancellationToken cancellationToken = default)
    {
        // MISS-12b: a payment towards a customer's account has no lines - the money received is the receipt
        if (receipt is null || ((receipt.Lines is null || receipt.Lines.Count == 0) && receipt.Account is not ({ IsPayment: true } or { IsPayOut: true }) && receipt.Slip is null))
            return Result.Failure(HardwareErrors.InvalidData(Device, "the receipt has no lines."));

        byte[] bytes;
        try
        {
            bytes = EscPosReceiptFormatter.Format(receipt, charactersPerLine, cutPaper, imageRenderer, imageMode, dotsPerLine);
        }
        catch (Exception ex) when (imageRenderer is not null && ex is not OperationCanceledException)
        {
            // drawing the picture failed (fonts, graphics): print the text rather than nothing ('?' for what ASCII cannot show)
            _logger.LogWarning(ex, "Receipt {Reference} could not be drawn as a picture; it is printed as text.", receipt.Reference);
            bytes = EscPosReceiptFormatter.Format(receipt, charactersPerLine, cutPaper, null, ReceiptImageMode.Never, dotsPerLine);
        }

        var result = await transport.SendAsync(bytes, cancellationToken);
        if (result.IsFailure)
            _logger.LogWarning("Receipt {Reference} was not printed: {Error}", receipt.Reference, result.Error);

        return result;
    }
}

/// <summary>Cash drawer opened with the standard ESC/POS kick pulse, sent through the printer's (or its own) transport.</summary>
public sealed class EscPosCashDrawer(IDeviceTransport transport, int pin = 0, int onMilliseconds = 100, int offMilliseconds = 500, ILogger? logger = null) : ICashDrawer
{
    private readonly ILogger _logger = logger ?? NullLogger.Instance;

    public Task<DeviceStatus> GetStatusAsync(CancellationToken cancellationToken = default) => transport.ProbeAsync(cancellationToken);

    public async Task<Result> OpenAsync(CancellationToken cancellationToken = default)
    {
        var result = await transport.SendAsync(EscPosReceiptFormatter.DrawerPulse(pin, onMilliseconds, offMilliseconds), cancellationToken);
        if (result.IsFailure)
            _logger.LogWarning("The cash drawer was not opened: {Error}", result.Error);

        return result;
    }
}
