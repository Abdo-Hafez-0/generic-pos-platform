using System.IO;
using System.Text;
using System.Windows.Input;
using Catalog.Application.Import;
using Catalog.UI.Resources;
using Catalog.UI.ViewModels;
using Integration.Tests;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Platform.Application.Import;
using Platform.Presentation.Actions;
using Platform.Presentation.Mvvm;
using UI.Tests.Pos;
using static Integration.Tests.FailureTestKit;

namespace UI.Tests.Catalog;

/// <summary>MISS-16c (owner's choices 2026-12-22) on the production-like offline desktop: a real file, its columns, the preview, the import and what is left.</summary>
[Collection(nameof(RealDesktop))]
public sealed class ProductImportOnRealDesktopTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("matjar-import-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private string Csv(string text, string name = "price list.csv")
    {
        var path = Path.Combine(_folder, name);
        File.WriteAllText(path, text, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        return path;
    }

    private static async Task Until(ViewModelBase vm)
    {
        for (var i = 0; i < 2000 && vm.IsBusy; i++) await Task.Delay(10);
        Assert.False(vm.IsBusy);
    }

    private static async Task Run(ViewModelBase vm, ICommand command)
    {
        Assert.True(command.CanExecute(null), "the command was not executable");
        command.Execute(null);
        await Until(vm);
    }

    private static async Task<ProductsViewModel> OpenImportAsync(OfflineDesktop desktop)
    {
        var vm = new ProductsViewModel(new UiActionRunner(desktop.Services.GetRequiredService<IServiceScopeFactory>(), NullLogger<UiActionRunner>.Instance));
        await vm.OnNavigatedToAsync();
        Assert.True(vm.CanImport);
        await Run(vm, vm.OpenImportCommand);
        Assert.True(vm.IsImportOpen);
        Assert.True(vm.Import.NoFile);
        return vm;
    }

    private static ColumnMatch Column(ProductImportViewModel vm, ProductImportColumn column) => vm.Columns.Single(c => c.Column == column);

    [Fact]
    public async Task A_file_is_matched_checked_imported_and_its_wrong_rows_saved()
    {
        await using var desktop = await OfflineDesktop.StartAsync();
        var shop = await CreateShopAsync(desktop.Services, "COLA-1", "Cola", salePrice: 2.5m, stock: 10m);
        var products = await OpenImportAsync(desktop);
        var vm = products.Import;

        // "Shelf name" is not a known heading: the person chooses it
        await vm.OpenFileAsync(Csv("Code,Shelf name,Price,Stock\nCOLA-1,Cola new,3,99\nTEA-1,Tea,5,12\nBAD-1,Bad,abc,\n"));
        Assert.Null(vm.ErrorMessage);
        Assert.True(vm.IsReviewing);
        Assert.Equal("price list.csv", vm.FileName);
        Assert.Null(Column(vm, ProductImportColumn.Name).Chosen.Index);
        Assert.True(vm.HasWrongRows);

        var name = Column(vm, ProductImportColumn.Name);
        name.Chosen = name.Options.Single(o => o.Text == "Shelf name");
        await Until(vm);
        Assert.Equal(string.Format(CatalogText.ImportSummary, 1, 0, 1, 1), vm.Summary);

        vm.UpdateExisting = true;
        await Until(vm);
        Assert.Equal(string.Format(CatalogText.ImportSummary, 1, 1, 0, 1), vm.Summary);
        Assert.Equal(CatalogText.ImportStockLeftAlone, vm.Rows[0].Notes);

        // one warehouse in this shop: chosen already
        Assert.True(vm.HasOpeningStock);
        Assert.Equal(shop.WarehouseId, vm.Warehouse!.WarehouseId);
        vm.Warehouse = null;
        Assert.False(vm.ImportCommand.CanExecute(null));
        vm.Warehouse = vm.Warehouses[0];

        vm.ShowWrongRows = true;
        Assert.Equal([4], vm.Rows.Select(r => r.Row.Number));

        await Run(vm, vm.ImportCommand);
        Assert.Null(vm.ErrorMessage);
        Assert.True(vm.IsDone);
        Assert.Equal(string.Format(CatalogText.ImportDone, 1, 1, 0, 1), vm.Summary);
        Assert.False(vm.ImportCommand.CanExecute(null));   // not twice
        Assert.Equal(CatalogText.ImportWrong, Assert.Single(vm.Rows).ActionText);

        var wrong = Path.Combine(_folder, vm.WrongRowsFileName);
        Assert.EndsWith("price list - " + CatalogText.ImportWrongRowsFile + ".xlsx", wrong);
        await vm.SaveWrongRowsAsync(wrong);
        Assert.Equal(["BAD-1", "Bad", "abc"], TableFileReader.Read(File.ReadAllBytes(wrong)).Value.Rows[1].Cells.Take(3));

        await Run(vm, vm.CloseCommand);
        await Until(products);
        Assert.False(products.IsImportOpen);
        var tea = Assert.Single(products.Products, p => p.Product.Sku == "TEA-1");
        Assert.Equal(12m, await OnHandAsync(desktop.Host, tea.Product.Id));
        Assert.Equal(3m, products.Products.Single(p => p.Product.Sku == "COLA-1").Product.SalePrice);
        Assert.Equal(10m, await OnHandAsync(desktop.Host, shop.ProductId));
    }

    [Fact]
    public async Task What_cannot_be_read_is_told_plainly_and_the_file_before_it_stays()
    {
        await using var desktop = await OfflineDesktop.StartAsync();
        var vm = (await OpenImportAsync(desktop)).Import;

        await vm.OpenFileAsync(Csv(string.Empty, "empty.csv"));
        Assert.Equal(CatalogText.ImportError_Empty, vm.ErrorMessage);
        Assert.True(vm.NoFile);

        var good = Csv("My shop\nName,Price\nTea,5\n");
        using (new FileStream(good, FileMode.Open, FileAccess.ReadWrite, FileShare.Read))   // open in another program, as Excel keeps it
            await vm.OpenFileAsync(good);
        Assert.Null(vm.ErrorMessage);
        Assert.Equal(1, vm.HeadingRow!.Index);

        await vm.OpenFileAsync(Path.Combine(_folder, "missing.xlsx"));
        Assert.NotNull(vm.ErrorMessage);
        Assert.Equal("price list.csv", vm.FileName);

        var sku = Column(vm, ProductImportColumn.Sku);
        sku.Chosen = sku.Options.Single(o => o.Text == "Name");
        await Until(vm);
        Assert.Equal(CatalogText.ImportError_ColumnTwice, vm.ErrorMessage);
        Assert.Empty(vm.Rows);
        sku.Chosen = sku.Options[0];
        await Until(vm);
        Assert.Null(vm.ErrorMessage);
        Assert.True(vm.ImportCommand.CanExecute(null));

        // other headings: the columns are guessed again
        vm.HeadingRow = vm.HeadingRows[0];
        await Until(vm);
        Assert.Equal(CatalogText.ImportError_NameColumnMissing, vm.ErrorMessage);
    }

    [Fact]
    public async Task The_template_saved_is_understood_when_filled_in()
    {
        await using var desktop = await OfflineDesktop.StartAsync();
        var vm = (await OpenImportAsync(desktop)).Import;
        var path = Path.Combine(_folder, ProductImportViewModel.TemplateFileName);
        await vm.SaveTemplateAsync(path);
        Assert.Equal(string.Format(CatalogText.ImportFileSaved, Path.GetFileName(path)), vm.StatusMessage);

        await vm.OpenFileAsync(path);
        Assert.Equal(CatalogText.ImportError_NoRows, vm.ErrorMessage);
        Assert.All(vm.Columns, c => Assert.Equal((int)c.Column, c.Chosen.Index));
    }

    /// <summary>Found on the real app: after the language was changed in the header the thread still had the old one, and the columns and mistakes stayed in English.</summary>
    [Fact]
    public async Task The_columns_the_template_and_the_mistakes_follow_the_screen_language_not_the_thread()
    {
        await using var desktop = await OfflineDesktop.StartAsync();
        try
        {
            Platform.Presentation.Localization.UiCulture.Apply("ar");
            System.Globalization.CultureInfo.CurrentUICulture = System.Globalization.CultureInfo.GetCultureInfo("en");

            var vm = (await OpenImportAsync(desktop)).Import;
            await vm.OpenFileAsync(Csv("Name,Price\nTea,\n"));
            Assert.Equal("سعر البيع", Column(vm, ProductImportColumn.Price).Title);
            Assert.Equal("سعر البيع غير موجود.", Assert.Single(vm.Rows).Notes);

            var headings = TableFileReader.Read(ProductImportTemplate.Create()).Value.Rows[0].Cells;
            Assert.Equal("سعر البيع", headings[1]);
        }
        finally
        {
            Platform.Presentation.Localization.UiCulture.Apply("en");
        }
    }

    /// <summary>Every refusal the reader and the import can give has its own sentence on this screen, in both languages (TranslationTests compares them).</summary>
    [Theory]
    [InlineData("Empty"), InlineData("TooLarge"), InlineData("TooManyRows"), InlineData("OldOrProtected"), InlineData("NotReadable"), InlineData("FileNotOpened")]
    [InlineData("ColumnTwice"), InlineData("NameColumnMissing"), InlineData("NoRows"), InlineData("NothingToImport"), InlineData("ColumnNotAllowed")]
    [InlineData("WarehouseMissing"), InlineData("RowFailed"), InlineData("StepFailed")]
    public void Refusals_are_in_the_persons_language(string code)
        => Assert.False(string.IsNullOrWhiteSpace(CatalogText.ResourceManager.GetString("ImportError_" + code, System.Globalization.CultureInfo.GetCultureInfo("ar"))));
}
