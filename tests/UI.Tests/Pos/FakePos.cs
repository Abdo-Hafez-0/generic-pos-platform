using POS.Contracts.Interfaces;
using POS.Contracts.Models;

namespace UI.Tests.Pos;

/// <summary>
/// An in-memory till behind IPOSService/IPOSReader for view-model tests. The STATE is shared (like a database); the service objects are
/// created per DI scope, so <see cref="Instances"/> shows how many scopes (user actions) were used.
/// </summary>
internal sealed class FakeTill
{
    public List<POSWarehouseResult> Warehouses { get; } = [];
    public Dictionary<string, (Guid ProductId, string Name, decimal Price)> Products { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<Guid, POSSessionResult> Sessions { get; } = [];
    public Dictionary<Guid, List<POSCartItemResult>> Carts { get; } = [];
    public Dictionary<Guid, Guid> CartSession { get; } = [];
    public HashSet<Guid> CheckedOut { get; } = [];
    public List<string> Calls { get; } = [];
    public int Instances { get; set; }
    public Exception? Throw { get; set; }
    public string? CheckoutRefusal { get; set; }
    public string? DiscountRefusal { get; set; }
    public List<(Guid? ProductId, POSDiscountKind Kind, decimal Value)> Discounts { get; } = [];
    public IReadOnlyList<POSHardwareNotice>? HardwareNotices { get; set; }
    public POSPaymentRequest? LastPayment { get; set; }
    public IReadOnlyList<POSPaymentRequest>? LastPayments { get; set; }
    public decimal ChangeDue { get; set; }
    public List<POSCustomerResult> Customers { get; } = [];
    public Dictionary<Guid, POSCustomerResult> CartCustomer { get; } = [];

    // MISS-10b: completed sales the till can return, and the refunds asked for
    public Dictionary<Guid, POSReturnableSale> ReturnableSales { get; } = [];
    public List<(Guid SaleId, IReadOnlyList<POSRefundLineRequest> Lines, string Reason, POSPaymentMethod Method, string? Detail, POSBuyer? Buyer)> Refunds { get; } = [];
    public string? RefundRefusal { get; set; }
    public IReadOnlyList<POSHardwareNotice>? RefundHardwareNotices { get; set; }
    public POSFiscalNotice? FiscalNotice { get; set; }

    // MISS-11c: when a sale must name its buyer, and the buyer the till sent
    public POSFiscalBuyerRule? BuyerRule { get; set; }
    public POSBuyer? LastBuyer { get; set; }

    // MISS-12b: customers' accounts (absent = no customer accounts module for that customer), the payments taken, the refunds' account part
    public Dictionary<Guid, POSCustomerAccount> Accounts { get; } = [];
    public List<(Guid CustomerId, decimal Amount, POSPaymentMethod Method, string? Detail, string? Note)> AccountPayments { get; } = [];
    public string? AccountPaymentRefusal { get; set; }
    public decimal RefundToAccount { get; set; }

    public POSReturnableSale AddReturnableSale(params (string Name, decimal Sold, decimal Returned, decimal LineTotal, decimal Refunded)[] lines)
    {
        var id = Guid.NewGuid();
        var sale = new POSReturnableSale(id, "S-" + id.ToString("N")[..8].ToUpperInvariant(), DateTime.UtcNow.AddHours(-2), null, lines.Sum(l => l.LineTotal),
            lines.Sum(l => l.Refunded), lines.Select(l => new POSReturnableLine(Guid.NewGuid(), l.Name.ToUpperInvariant(), l.Name, l.Sold, l.Returned, l.LineTotal, l.Refunded)).ToList(),
            IsLate: false, DaysAllowed: 14);
        ReturnableSales[id] = sale;
        return sale;
    }

    public Guid AddWarehouse(string name)
    {
        var id = Guid.NewGuid();
        Warehouses.Add(new POSWarehouseResult(id, name.ToUpperInvariant(), name));
        return id;
    }

    public Guid OpenSessionFor(string cashier, Guid warehouseId)
    {
        var id = Guid.NewGuid();
        Sessions[id] = new POSSessionResult(id, cashier, warehouseId, POSSessionStatusContract.Open, DateTime.UtcNow, null);
        return id;
    }

    public Guid StartCart(Guid sessionId)
    {
        var id = Guid.NewGuid();
        Carts[id] = [];
        CartSession[id] = sessionId;
        return id;
    }

    public POSCartResult? Cart(Guid cartId)
    {
        if (!Carts.TryGetValue(cartId, out var items)) return null;
        var total = items.Sum(i => i.LineTotal);
        return new POSCartResult(cartId, CartSession[cartId], CheckedOut.Contains(cartId) ? POSCartStatusContract.CheckedOut : POSCartStatusContract.Open,
            items.ToList(), total, total, null, DateTime.UtcNow, null,
            CustomerId: CartCustomer.GetValueOrDefault(cartId)?.CustomerId, CustomerCode: CartCustomer.GetValueOrDefault(cartId)?.Code,
            CustomerName: CartCustomer.GetValueOrDefault(cartId)?.Name);
    }
}

internal sealed class FakePosService : IPOSService, IPOSReader
{
    private readonly FakeTill _till;

    public FakePosService(FakeTill till)
    {
        _till = till;
        till.Instances++;
    }

    private void Enter(string call)
    {
        _till.Calls.Add(call);
        if (_till.Throw is { } failure) throw failure;
    }

    public Task<POSOpenSessionResult> OpenSessionAsync(string cashierReference, Guid warehouseId, CancellationToken cancellationToken = default)
    {
        Enter($"open:{cashierReference}:{warehouseId}");
        return Task.FromResult(POSOpenSessionResult.Success(_till.OpenSessionFor(cashierReference, warehouseId)));
    }

    public Task<POSOperationResult> CloseSessionAsync(Guid sessionId, CancellationToken cancellationToken = default)
    {
        Enter("close");
        var openCart = _till.CartSession.Where(c => c.Value == sessionId && !_till.CheckedOut.Contains(c.Key)).Select(c => c.Key).FirstOrDefault();
        if (openCart != Guid.Empty && _till.Carts[openCart].Count > 0)
            return Task.FromResult(POSOperationResult.Failure("POS.CloseSession.OpenCartHasItems", "The open cart still has items."));

        var session = _till.Sessions[sessionId];
        _till.Sessions[sessionId] = session with { Status = POSSessionStatusContract.Closed };
        return Task.FromResult(POSOperationResult.Success());
    }

    public Task<POSStartCartResult> StartCartAsync(Guid sessionId, CancellationToken cancellationToken = default)
    {
        Enter("start-cart");
        return Task.FromResult(POSStartCartResult.Success(_till.StartCart(sessionId)));
    }

    public Task<POSAddItemResult> AddProductAsync(Guid cartId, string productCode, decimal quantity = 1, CancellationToken cancellationToken = default)
    {
        Enter($"add:{productCode}:{quantity}");
        if (!_till.Products.TryGetValue(productCode, out var product))
            return Task.FromResult(POSAddItemResult.Failure("POS.AddItem.ProductNotFound", $"No product with code '{productCode}'."));

        var item = new POSCartItemResult(Guid.NewGuid(), product.ProductId, productCode, product.Name, quantity, product.Price, product.Price * quantity);
        _till.Carts[cartId].Add(item);
        return Task.FromResult(POSAddItemResult.Success(item.ItemId));
    }

    public Task<POSOperationResult> RemoveProductAsync(Guid cartId, Guid productId, CancellationToken cancellationToken = default)
    {
        Enter("remove");
        _till.Carts[cartId].RemoveAll(i => i.ProductId == productId);
        return Task.FromResult(POSOperationResult.Success());
    }

    public Task<POSOperationResult> ChangeQuantityAsync(Guid cartId, Guid productId, decimal quantity, CancellationToken cancellationToken = default)
        => throw new NotSupportedException();

    public Task<POSOperationResult> ClearCartAsync(Guid cartId, CancellationToken cancellationToken = default)
        => throw new NotSupportedException();

    public Task<POSOperationResult> SetLineDiscountAsync(Guid cartId, Guid productId, POSDiscountKind kind, decimal value, CancellationToken cancellationToken = default)
    {
        Enter($"line-discount:{kind}:{value}");
        if (_till.DiscountRefusal is { } refusal) return Task.FromResult(POSOperationResult.Failure("POS.Discount.Refused", refusal));
        _till.Discounts.Add((productId, kind, value));
        return Task.FromResult(POSOperationResult.Success());
    }

    public Task<POSOperationResult> SetCartDiscountAsync(Guid cartId, POSDiscountKind kind, decimal value, CancellationToken cancellationToken = default)
    {
        Enter($"cart-discount:{kind}:{value}");
        if (_till.DiscountRefusal is { } refusal) return Task.FromResult(POSOperationResult.Failure("POS.Discount.Refused", refusal));
        _till.Discounts.Add((null, kind, value));
        return Task.FromResult(POSOperationResult.Success());
    }

    public Task<POSCheckoutResult> CheckoutAsync(Guid cartId, string? transactionReference = null, POSPaymentRequest? payment = null, CancellationToken cancellationToken = default,
        POSBuyer? buyer = null)
    {
        Enter("checkout");
        _till.LastPayment = payment;
        _till.LastBuyer = buyer;
        if (_till.CheckoutRefusal is { } refusal)
            return Task.FromResult(POSCheckoutResult.Failure("POS.Checkout.Refused", refusal));

        _till.CheckedOut.Add(cartId);
        return Task.FromResult(POSCheckoutResult.Success(Guid.NewGuid(), hardwareNotices: _till.HardwareNotices));
    }

    public Task<POSCustomerSearchResult> FindCustomersAsync(string text, CancellationToken cancellationToken = default)
    {
        Enter("find customers");
        return Task.FromResult(POSCustomerSearchResult.Success(_till.Customers
            .Where(c => c.Code.Contains(text, StringComparison.OrdinalIgnoreCase) || c.Name.Contains(text, StringComparison.OrdinalIgnoreCase)).ToList()));
    }

    public Task<POSOperationResult> SetCustomerAsync(Guid cartId, Guid? customerId, CancellationToken cancellationToken = default)
    {
        Enter("set customer");
        if (customerId is { } id) _till.CartCustomer[cartId] = _till.Customers.Single(c => c.CustomerId == id);
        else _till.CartCustomer.Remove(cartId);
        return Task.FromResult(POSOperationResult.Success());
    }

    public Task<POSCheckoutResult> CheckoutWithPaymentsAsync(Guid cartId, IReadOnlyList<POSPaymentRequest> payments, string? transactionReference = null, CancellationToken cancellationToken = default,
        POSBuyer? buyer = null)
    {
        Enter("checkout");
        _till.LastPayments = payments;
        _till.LastBuyer = buyer;
        if (_till.CheckoutRefusal is { } refusal)
            return Task.FromResult(POSCheckoutResult.Failure("POS.Checkout.Refused", refusal));

        _till.CheckedOut.Add(cartId);
        var result = POSCheckoutResult.Success(Guid.NewGuid(), changeDue: _till.ChangeDue, hardwareNotices: _till.HardwareNotices);
        // MISS-12b: the part on the customer's account moves their balance
        if (payments.FirstOrDefault(p => p.Method == POSPaymentMethod.Account) is { Amount: { } onAccount } && _till.CartCustomer.GetValueOrDefault(cartId) is { } customer
            && _till.Accounts.TryGetValue(customer.CustomerId, out var account))
        {
            var balance = account.Balance + onAccount;
            _till.Accounts[customer.CustomerId] = account with { Balance = balance, InFavour = Math.Max(0m, -balance), Available = Math.Max(0m, account.CreditLimit - balance) };
            result = result with { OnAccount = onAccount, AccountBalanceAfter = balance };
        }

        return Task.FromResult(result);
    }

    public Task<POSAccountPaymentResult> ReceiveAccountPaymentAsync(Guid customerId, decimal amount, POSPaymentMethod method, string? methodDetail = null,
        string? note = null, CancellationToken cancellationToken = default)
    {
        Enter("account-payment");
        if (_till.AccountPaymentRefusal is { } refusal) return Task.FromResult(POSAccountPaymentResult.Failure("POS.AccountPayment.CashDrawerNotOpen", refusal));
        _till.AccountPayments.Add((customerId, amount, method, methodDetail, note));
        var account = _till.Accounts[customerId];
        var balance = account.Balance - amount;
        _till.Accounts[customerId] = account with { Balance = balance, InFavour = Math.Max(0m, -balance), Available = Math.Max(0m, account.CreditLimit - balance),
            Overdue = 0m, DueSince = balance > 0m ? account.DueSince : null };
        return Task.FromResult(POSAccountPaymentResult.Success(Guid.NewGuid(), amount, balance));
    }

    public Task<POSOperationResult> PrintAccountStatementAsync(Guid customerId, CancellationToken cancellationToken = default)
    {
        Enter($"statement:{customerId}");
        return Task.FromResult(POSOperationResult.Success());
    }

    public Task<POSCustomerAccount?> GetCustomerAccountAsync(Guid customerId, CancellationToken cancellationToken = default)
        => Task.FromResult(_till.Accounts.TryGetValue(customerId, out var account) ? account : null);

    public Task<POSRefundResult> RefundSaleAsync(Guid saleId, IReadOnlyList<POSRefundLineRequest> lines, string reason, POSPaymentMethod method,
        string? methodDetail = null, CancellationToken cancellationToken = default, POSBuyer? buyer = null)
    {
        Enter("refund");
        if (_till.RefundRefusal is { } refusal) return Task.FromResult(POSRefundResult.Failure("POS.Refund.NotEnoughCash", refusal));
        _till.Refunds.Add((saleId, lines, reason, method, methodDetail, buyer));
        var sale = _till.ReturnableSales[saleId];
        var total = lines.Sum(l => sale.Lines.Single(s => s.SaleItemId == l.SaleItemId).RefundFor(l.Quantity));
        var result = POSRefundResult.Success(Guid.NewGuid(), total, _till.RefundHardwareNotices);
        var toAccount = method == POSPaymentMethod.Account ? total : Math.Min(total, _till.RefundToAccount);
        return Task.FromResult(toAccount > 0m ? result with { ToAccount = toAccount, AccountBalanceAfter = 100m - toAccount } : result);
    }

    public Task<POSFiscalNotice?> GetFiscalNoticeAsync(CancellationToken cancellationToken = default) => Task.FromResult(_till.FiscalNotice);

    public Task<POSFiscalBuyerRule?> GetFiscalBuyerRuleAsync(CancellationToken cancellationToken = default) => Task.FromResult(_till.BuyerRule);

    public Task<POSReturnableSale?> GetReturnableSaleAsync(Guid saleId, CancellationToken cancellationToken = default)
    {
        Enter("returnable");
        return Task.FromResult(_till.ReturnableSales.GetValueOrDefault(saleId));
    }

    public Task<POSFindReturnResult> FindReturnableSaleAsync(string receiptNumber, CancellationToken cancellationToken = default)
    {
        Enter($"find-return:{receiptNumber}");
        var key = receiptNumber.Trim().ToUpperInvariant();
        if (!key.StartsWith("S-", StringComparison.Ordinal)) key = "S-" + key;
        var found = _till.ReturnableSales.Values.Where(s => s.ReceiptNumber.StartsWith(key, StringComparison.Ordinal)).ToList();
        return Task.FromResult(found.Count switch
        {
            0 => POSFindReturnResult.Failure("POS.Return.ReceiptNotFound", "not found"),
            > 1 => POSFindReturnResult.Failure("POS.Return.ReceiptAmbiguous", "several"),
            _ => POSFindReturnResult.Success(found[0]),
        });
    }

    public Task<POSSessionResult?> GetSessionAsync(Guid sessionId, CancellationToken cancellationToken = default)
        => Task.FromResult(_till.Sessions.GetValueOrDefault(sessionId));

    public Task<POSCartResult?> GetCartAsync(Guid cartId, CancellationToken cancellationToken = default)
        => Task.FromResult(_till.Cart(cartId));

    public Task<POSCartResult?> GetCurrentCartAsync(Guid sessionId, CancellationToken cancellationToken = default)
    {
        var cartId = _till.CartSession.Where(c => c.Value == sessionId && !_till.CheckedOut.Contains(c.Key)).Select(c => c.Key).LastOrDefault();
        return Task.FromResult(cartId == Guid.Empty ? null : _till.Cart(cartId));
    }

    public Task<POSSessionResult?> FindOpenSessionAsync(string cashierReference, CancellationToken cancellationToken = default)
    {
        Enter("find-open");
        return Task.FromResult(_till.Sessions.Values.LastOrDefault(s => s.CashierReference == cashierReference && s.Status == POSSessionStatusContract.Open));
    }

    public Task<IReadOnlyList<POSWarehouseResult>> GetWarehousesAsync(CancellationToken cancellationToken = default)
    {
        Enter("warehouses");
        return Task.FromResult<IReadOnlyList<POSWarehouseResult>>(_till.Warehouses.ToList());
    }
}

/// <summary>
/// The scanner side of the till for view-model tests (FIX-02): <see cref="Scan"/> does what POSBarcodeInput does - add the code to the BOUND
/// cart, or refuse it - and raises <see cref="ScanProcessed"/>.
/// </summary>
internal sealed class FakeScannerInput(FakeTill till) : IPOSBarcodeInput
{
    public event EventHandler<POSScanOutcome>? ScanProcessed;

    public bool CanStart { get; set; } = true;
    public bool Started { get; private set; }
    public Guid? BoundCart { get; private set; }
    public List<Guid?> Bindings { get; } = [];
    public int Subscribers => ScanProcessed?.GetInvocationList().Length ?? 0;

    public void BindCart(Guid? cartId)
    {
        BoundCart = cartId;
        Bindings.Add(cartId);
    }

    public Task<POSOperationResult> StartAsync(CancellationToken cancellationToken = default)
    {
        Started = CanStart;
        return Task.FromResult(CanStart ? POSOperationResult.Success() : POSOperationResult.Failure("Hardware.NotConfigured", "No barcode scanner is configured."));
    }

    public Task StopAsync(CancellationToken cancellationToken = default)
    {
        Started = false;
        return Task.CompletedTask;
    }

    public void Scan(string code)
    {
        POSScanOutcome outcome;
        if (BoundCart is not { } cartId)
            outcome = new POSScanOutcome(code, false, null, "POS.Scan.NoActiveCart", "Open a cart before scanning.");
        else if (!till.Products.TryGetValue(code, out var product))
            outcome = new POSScanOutcome(code, false, null, "POS.AddItem.ProductNotFound", $"No product with code '{code}'.");
        else
        {
            var item = new POSCartItemResult(Guid.NewGuid(), product.ProductId, code, product.Name, 1m, product.Price, product.Price);
            till.Carts[cartId].Add(item);
            outcome = new POSScanOutcome(code, true, item.ItemId, null, null);
        }

        ScanProcessed?.Invoke(this, outcome);
    }
}
