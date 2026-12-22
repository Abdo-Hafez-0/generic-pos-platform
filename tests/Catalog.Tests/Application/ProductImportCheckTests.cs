using System.Globalization;
using System.Text;
using Catalog.Application.Commands;
using Catalog.Application.Import;
using Catalog.Application.Repositories;
using Catalog.Application.Security;
using Catalog.Contracts.Models;
using Catalog.Domain.Enums;
using Microsoft.Extensions.DependencyInjection;
using Platform.Application.Import;
using Tests.Common.Security;
using Kind = Catalog.Application.Import.ProductImportProblemKind;

namespace Catalog.Tests.Application;

/// <summary>MISS-16a (owner's choices 2026-12-22): the columns of a product file guessed, its rows checked against the shop - and nothing saved.</summary>
public sealed class ProductImportCheckTests
{
    private static readonly Guid Drinks = Guid.NewGuid(), Piece = Guid.NewGuid(), Kilo = Guid.NewGuid(), Cola = Guid.NewGuid(), Tea = Guid.NewGuid(), Vat = Guid.NewGuid();

    private static readonly ProductImportShop Shop = new(
        [new(Cola, "COLA-1", ["6291000000013"], Piece), new(Tea, "TEA-1", ["6291000000020"], Piece)],
        [new(Drinks, "مشروبات")],
        [new(Kilo, "Kilogram", "kg"), new(Piece, "Piece", "pc")],
        [new(Vat, "STD", "Standard VAT", 0.14m), new(Guid.NewGuid(), "ZERO", "Zero rated", 0m), new(Guid.NewGuid(), "EXEMPT", "Exempt", 0m)]);

    private static TableFile File(string csv) => TableFileReader.Read(Encoding.UTF8.GetBytes(csv)).Value;

    private static ProductImportPreview Check(string csv, ExistingProducts existing = ExistingProducts.Skip, ProductImportShop? shop = null)
        => ProductImportChecker.Check(File(csv), ProductImportColumns.Guess(File(csv)), existing, shop ?? Shop);

    private static (Kind Kind, string Value) Problem(ProductImportRow row)
    {
        Assert.Equal(ProductImportAction.Wrong, row.Action);
        var problem = Assert.Single(row.Problems);
        return (problem.Kind, problem.Value);
    }

    // ---- the columns

    [Fact]
    public void Headings_are_known_in_english_and_arabic_however_they_are_written()
    {
        var english = ProductImportColumns.Guess(File("Item Code,Bar-Code,PRODUCT NAME,Selling price (EGP),Cost Price,Qty,Supplier name\n1,2,3,4,5,6,7"));
        Assert.Equal(0, english.HeaderIndex);
        Assert.Equal(
            new Dictionary<ProductImportColumn, int>
            {
                [ProductImportColumn.Sku] = 0, [ProductImportColumn.Barcode] = 1, [ProductImportColumn.Name] = 2, [ProductImportColumn.Price] = 3,
                [ProductImportColumn.Cost] = 4, [ProductImportColumn.OpeningStock] = 5,   // the supplier's name is nothing we import
            },
            english.Columns.OrderBy(c => c.Value).ToDictionary());

        var arabic = ProductImportColumns.Guess(File("إسم الصنف,الباركود,سعر البيع بالجنيه,الفئه,الوحدة,نسبة الضريبة,حد اعادة الطلب,رصيد أول المدة\n1,2,3,4,5,6,7,8"));
        Assert.Equal(
            [ProductImportColumn.Name, ProductImportColumn.Barcode, ProductImportColumn.Price, ProductImportColumn.Category, ProductImportColumn.Unit, ProductImportColumn.TaxRate, ProductImportColumn.ReorderLevel, ProductImportColumn.OpeningStock],
            arabic.Columns.OrderBy(c => c.Value).Select(c => c.Key));
    }

    [Fact]
    public void Titles_above_the_headings_are_passed_over_and_the_plainest_heading_wins()
    {
        var guess = ProductImportColumns.Guess(File("My shop's products\nPrinted,2026-12-22\nDescription,Name,Price\nx,Cola,5"));
        Assert.Equal((2, 1, 2), (guess.HeaderIndex, guess.Columns[ProductImportColumn.Name], guess.Columns[ProductImportColumn.Price]));

        var unknown = ProductImportColumns.Guess(File("List\nfoo,bar\nCola,5"));
        Assert.Equal((1, 0), (unknown.HeaderIndex, unknown.Columns.Count));   // left for the person to match
    }

    [Theory]
    [InlineData("1250", 1250)]
    [InlineData("12.5", 12.5)]
    [InlineData("12,5", 12.5)]
    [InlineData("1,250", 1250)]
    [InlineData("0,250", 0.25)]
    [InlineData("1,250.75", 1250.75)]
    [InlineData("1.250,75", 1250.75)]
    [InlineData("1.250.000", 1250000)]
    [InlineData("1 250,5", 1250.5)]
    [InlineData("١٢٫٥", 12.5)]
    [InlineData("١٬٢٥٠", 1250)]
    [InlineData("-3", -3)]
    public void Numbers_are_read_as_people_write_them(string text, double expected)
    {
        Assert.True(ProductImportNumbers.TryParse(text, out var value));
        Assert.Equal((decimal)expected, value);
    }

    [Theory]
    [InlineData("")]
    [InlineData("free")]
    [InlineData("12 EGP")]
    [InlineData("1,25,000")]
    [InlineData("1,250,5")]
    [InlineData("1.2.3")]
    [InlineData("1e5")]
    [InlineData(",")]
    [InlineData("-")]
    public void Anything_else_is_not_a_number(string text) => Assert.False(ProductImportNumbers.TryParse(text, out _));

    // ---- the rows

    [Fact]
    public void A_full_row_is_understood()
    {
        var row = Assert.Single(Check("Name,Price,SKU,Barcode,Category,Unit,Cost,Tax rate,Reorder level,Opening stock\n Juice ,\"1,250.50\",ju-1,٦٢٩١٠٠٠٠٠٠٠٣٧,مشروبات,KG,4.123456,14%,2.5,12").Rows);
        Assert.Equal(ProductImportAction.Add, row.Action);
        Assert.Equal(new ProductImportValues("JU-1", "Juice", 1250.5m, "6291000000037", "مشروبات", Drinks, "Kilogram", Kilo, 4.1235m, new ImportTax(Vat, "STD"), 2.5m, 12m), row.Values);
    }

    [Fact]
    public void What_a_new_product_leaves_out_gets_the_shops_usual()
    {
        var preview = Check("Name,Price,SKU,Barcode\nA,1,,6291000000099\nB,2,,\nC,3,P-00001,\nD,4,,");
        Assert.All(preview.Rows, r => Assert.Equal(ProductImportAction.Add, r.Action));
        Assert.Equal(["6291000000099", "P-00002", "P-00001", "P-00003"], preview.Rows.Select(r => r.Values.Sku));   // the barcode, else the next free code
        Assert.All(preview.Rows, r => Assert.Equal((Piece, "Piece"), (r.Values.UnitId!.Value, r.Values.Unit)));      // what most products use
        Assert.Equal([ProductImportText.GeneralCategoryName], preview.NewCategories);
        Assert.Null(preview.NewUnit);
        Assert.All(preview.Rows, r => Assert.Null(r.Values.TaxRate));
    }

    [Fact]
    public void An_empty_shop_gets_the_categories_and_a_unit_the_good_rows_need()
    {
        var empty = new ProductImportShop([], [], [], []);
        var preview = Check("Name,Price,Category\nA,1,Snacks\nB,2, snacks \nC,3,أطعمة\nD,4,اطعمه\nE,,Toys", shop: empty);
        Assert.Equal(["Snacks", "أطعمة"], preview.NewCategories);   // however it is spelled, and not the wrong row's
        Assert.Equal(ProductImportText.PieceName, preview.NewUnit);
        Assert.Equal((4, 1), (preview.Count(ProductImportAction.Add), preview.Count(ProductImportAction.Wrong)));
    }

    [Fact]
    public void Products_already_in_the_shop_are_skipped_or_updated_as_chosen()
    {
        const string csv = "Name,Price,SKU,Barcode,Opening stock\nCola 1L,,cola-1,,50\n,9,,6291000000020,\nNew,1,NEW-1,,3";
        var skip = Check(csv);
        Assert.Equal([ProductImportAction.Skip, ProductImportAction.Skip, ProductImportAction.Add], skip.Rows.Select(r => r.Action));
        Assert.Equal([Cola, Tea, null], skip.Rows.Select(r => r.ExistingProductId));

        var update = Check(csv, ExistingProducts.Update);
        Assert.Equal([ProductImportAction.Update, ProductImportAction.Update, ProductImportAction.Add], update.Rows.Select(r => r.Action));
        var (cola, tea) = (update.Rows[0], update.Rows[1]);
        Assert.Equal(new ProductImportValues("COLA-1", "Cola 1L", null, null, null, null, null, null, null, null, null, null), cola.Values);   // only what is filled in
        Assert.True(cola.StockLeftAlone);   // an import never changes the stock of a product in the shop
        Assert.Equal(("TEA-1", 9m, (string?)null, false), (tea.Values.Sku, tea.Values.Price, tea.Values.Name, tea.StockLeftAlone));
        Assert.Empty(update.NewCategories.Except([ProductImportText.GeneralCategoryName]));
    }

    [Fact]
    public void Each_mistake_is_named_once()
    {
        Assert.Equal((Kind.NameMissing, ""), Problem(Check("Name,Price,SKU\n,1,X").Rows[0]));
        Assert.Equal((Kind.PriceMissing, ""), Problem(Check("Name,Price\nA,\nB,1").Rows[0]));
        Assert.Equal((Kind.PriceInvalid, "free"), Problem(Check("Name,Price\nA,free").Rows[0]));
        Assert.Equal((Kind.PriceInvalid, "-1"), Problem(Check("Name,Price\nA,-1").Rows[0]));
        Assert.Equal((Kind.PriceInvalid, "1.2345"), Problem(Check("Name,Price\nA,1.2345").Rows[0]));
        Assert.Equal((Kind.CellError, "#N/A"), Problem(Check("Name,Price\nA,#N/A").Rows[0]));
        Assert.Equal((Kind.CodeCutShort, "6.291E+12"), Problem(Check("Name,Price,Barcode\nA,1,6.291E+12").Rows[0]));
        Assert.Equal((Kind.UnitUnknown, "Carton"), Problem(Check("Name,Price,Unit\nA,1,Carton").Rows[0]));
        Assert.Equal((Kind.TaxRateUnknown, "15%"), Problem(Check("Name,Price,Tax\nA,1,15%").Rows[0]));
        Assert.Equal((Kind.TaxRateAmbiguous, "0"), Problem(Check("Name,Price,Tax\nA,1,0").Rows[0]));   // zero rated or exempt?
        Assert.Equal((Kind.CostInvalid, "x"), Problem(Check("Name,Price,Cost\nA,1,x").Rows[0]));
        Assert.Equal((Kind.ReorderLevelInvalid, "-2"), Problem(Check("Name,Price,Reorder level\nA,1,-2").Rows[0]));
        Assert.Equal((Kind.OpeningStockInvalid, "many"), Problem(Check("Name,Price,Stock\nA,1,many").Rows[0]));
        Assert.Equal((Kind.TwoProducts, "6291000000020"), Problem(Check("Name,Price,SKU,Barcode\nA,1,COLA-1,6291000000020").Rows[0]));
        Assert.Equal(Kind.NameTooLong, Problem(Check($"Name,Price\n{new string('a', 201)},1").Rows[0]).Kind);
        Assert.Equal(Kind.SkuTooLong, Problem(Check($"Name,Price,SKU\nA,1,{new string('a', 51)}").Rows[0]).Kind);
        Assert.Equal(Kind.BarcodeTooLong, Problem(Check($"Name,Price,Barcode\nA,1,{new string('1', 101)}").Rows[0]).Kind);
        Assert.Equal(Kind.CategoryTooLong, Problem(Check($"Name,Price,Category\nA,1,{new string('a', 101)}").Rows[0]).Kind);
    }

    [Fact]
    public void A_repeated_product_points_at_its_first_row()
    {
        var rows = Check("Name,Price,SKU,Barcode\nA,1,X-1,111\n\nB,1,x-1,222\nC,1,,111\nD,1,111,\nE,1,E-1,333", ExistingProducts.Update).Rows;
        Assert.Equal([2, 4, 5, 6, 7], rows.Select(r => r.Number));   // the file's own rows, the empty one counted
        Assert.Equal((Kind.RepeatsRow, "2"), Problem(rows[1]));
        Assert.Equal((Kind.RepeatsRow, "2"), Problem(rows[2]));
        Assert.Equal((Kind.RepeatsRow, "5"), Problem(rows[3]));      // row 5's SKU would be its barcode
        Assert.Equal(ProductImportAction.Add, rows[4].Action);

        var same = Check("Name,Price,SKU,Barcode\nA,1,COLA-1,\nB,1,,6291000000013", ExistingProducts.Update).Rows;
        Assert.Equal((Kind.RepeatsRow, "2"), Problem(same[1]));      // the same product of the shop, named two ways
    }

    [Theory]
    [InlineData("std")]
    [InlineData("Standard vat")]
    [InlineData("14")]
    [InlineData("14%")]
    [InlineData("0.14")]
    [InlineData("١٤٪")]
    public void A_tax_rate_is_found_by_code_name_or_percentage(string text)
        => Assert.Equal(new ImportTax(Vat, "STD"), Check($"Name,Price,Tax rate\nA,1,{text}").Rows[0].Values.TaxRate);

    // ---- texts and the template

    [Theory]
    [InlineData("en")]
    [InlineData("ar")]
    public void The_template_is_read_back_with_every_column_known_and_every_text_exists(string language)
    {
        var before = (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture);
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(language);
            var template = TableFileReader.Read(ProductImportTemplate.Create());
            Assert.True(template.IsSuccess);
            var guess = ProductImportColumns.Guess(template.Value);
            Assert.Equal(Enum.GetValues<ProductImportColumn>(), guess.Columns.OrderBy(c => c.Value).Select(c => c.Key));

            foreach (var column in Enum.GetValues<ProductImportColumn>())
                foreach (var prefix in new[] { "Column", "Help", "Example" })
                    Assert.NotNull(ProductImportText.ResourceManager.GetString(prefix + column, CultureInfo.CurrentUICulture));
            foreach (var kind in Enum.GetValues<Kind>())
                Assert.NotEqual(kind.ToString(), new ProductImportProblem(kind, ProductImportColumn.Name, "v").Describe());
        }
        finally
        {
            (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture) = before;
        }
    }

    // ---- against the real catalogue

    [Fact]
    public async Task The_shop_is_read_nothing_is_saved_and_bad_choices_are_refused()
    {
        await using var db = await CatalogTestDatabase.CreateAsync();
        using var scope = db.CreateScope();
        var sp = scope.ServiceProvider;
        var category = (await sp.GetRequiredService<CreateCategoryCommandHandler>().HandleAsync(new CreateCategoryCommand("Drinks"))).Value.Value;
        var unit = (await sp.GetRequiredService<CreateUnitCommandHandler>().HandleAsync(new CreateUnitCommand("Piece", "pc"))).Value.Value;
        var cola = (await sp.GetRequiredService<CreateProductCommandHandler>().HandleAsync(new CreateProductCommand("COLA-1", "Cola", category, unit, 2.5m))).Value.Value;
        Assert.True((await sp.GetRequiredService<AssignBarcodeCommandHandler>().HandleAsync(new AssignBarcodeCommand(cola, "6291000000013", BarcodeFormat.EAN13))).IsSuccess);
        var check = ActivatorUtilities.CreateInstance<CheckProductImportQueryHandler>(sp);   // no Pricing here: no tax rates

        var file = File("Name,Price,Barcode,Category\nCola,3,6291000000013,Drinks\nTea,2,,Hot drinks");
        var preview = (await check.HandleAsync(new CheckProductImportQuery(file, ProductImportColumns.Guess(file), ExistingProducts.Update))).Value;
        Assert.Equal(cola, preview.Rows[0].ExistingProductId);
        Assert.Equal(["Hot drinks"], preview.NewCategories);
        Assert.Equal(2.5m, Assert.Single(await sp.GetRequiredService<IProductRepository>().GetAllAsync()).SalePrice);
        Assert.Single(await sp.GetRequiredService<ICategoryRepository>().GetAllActiveAsync());

        async Task<string> Refused(TableFile f, params (ProductImportColumn, int)[] columns)
            => (await check.HandleAsync(new CheckProductImportQuery(f, new ProductImportLayout(0, columns.ToDictionary()), ExistingProducts.Skip))).Error.Code;
        Assert.Equal("Catalog.Import.ColumnTwice", await Refused(file, (ProductImportColumn.Name, 0), (ProductImportColumn.Category, 0)));
        Assert.Equal("Catalog.Import.NameColumnMissing", await Refused(file, (ProductImportColumn.Price, 1)));
        Assert.Equal("Catalog.Import.NoRows", await Refused(File("Name,Price"), (ProductImportColumn.Name, 0)));
    }

    [Fact]
    public async Task Checking_needs_the_right_to_add_products_and_updating_the_right_to_edit_them()
    {
        var file = File("Name,Price\nTea,2");
        async Task<bool> Allowed(ExistingProducts existing, params string[] rights)
        {
            await using var db = await CatalogTestDatabase.CreateAsync(new ScriptedAuthorizationService(rights));
            using var scope = db.CreateScope();
            var check = ActivatorUtilities.CreateInstance<CheckProductImportQueryHandler>(scope.ServiceProvider);
            return (await check.HandleAsync(new CheckProductImportQuery(file, ProductImportColumns.Guess(file), existing))).IsSuccess;
        }

        Assert.False(await Allowed(ExistingProducts.Skip));
        Assert.True(await Allowed(ExistingProducts.Skip, CatalogCapabilities.CreateProduct));
        Assert.False(await Allowed(ExistingProducts.Update, CatalogCapabilities.CreateProduct));
        Assert.True(await Allowed(ExistingProducts.Update, CatalogCapabilities.CreateProduct, CatalogCapabilities.EditProduct));
    }
}
