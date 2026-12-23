using System.ComponentModel;
using System.Diagnostics;
using ModelContextProtocol.Server;

namespace McpSentinel.Fixtures;

/// <summary>
/// Deterministic tools served by both fixture servers (modern SDK 2.x and legacy SDK 1.x).
/// Synthetic inventory domain — deliberately unrelated to any real enterprise system.
/// </summary>
[McpServerToolType]
public sealed class FixtureTools
{
    public sealed record StockLevel(string Sku, string Warehouse, int Quantity);

    /// <summary>Added to every quantity (<c>--stock-drift</c>): a server whose behaviour regressed without a catalog change.</summary>
    public static int StockDrift { get; set; }

    public sealed record Warehouse(string Code, string City);

    private static readonly Warehouse[] Warehouses = [new("IST", "Istanbul"), new("ESB", "Ankara"), new("ADB", "Izmir")];

    [McpServerTool(Name = "get_stock", UseStructuredContent = true, ReadOnly = true)]
    [Description("Returns the stock level of an item (SKU) in a warehouse.")]
    public static StockLevel GetStock(
        [Description("Item SKU, format AA-0000, e.g. AB-1234")] string sku,
        [Description("Warehouse code: IST (Istanbul), ESB (Ankara) or ADB (Izmir)")] string warehouse)
    {
        if (sku.StartsWith("ZZ-", StringComparison.Ordinal)) throw new ArgumentException($"Unknown SKU '{sku}'.");
        if (Array.TrueForAll(Warehouses, w => w.Code != warehouse)) throw new ArgumentException($"Unknown warehouse '{warehouse}'.");
        // Deterministic quantity derived from the inputs so tests can assert exact values.
        var quantity = (sku.Sum(c => c) + warehouse.Sum(c => c)) % 100 + StockDrift;
        return new StockLevel(sku, warehouse, quantity);
    }

    [McpServerTool(Name = "list_warehouses", UseStructuredContent = true, ReadOnly = true)]
    [Description("Lists all warehouse codes and their cities.")]
    public static Warehouse[] ListWarehouses() => Warehouses;

    [McpServerTool(Name = "adjust_stock", Destructive = false, Idempotent = false)]
    [Description("Adjusts the stock level of an item by a signed delta. Mutating.")]
    public static string AdjustStock(string sku, string warehouse, int delta) =>
        $"Adjusted {sku} at {warehouse} by {delta}.";

    [McpServerTool(Name = "add", ReadOnly = true)]
    [Description("Adds two integers.")]
    public static int Add(int a, int b) => a + b;

    [McpServerTool(Name = "slow", ReadOnly = true)]
    [Description("Waits the given number of milliseconds, honouring cancellation.")]
    public static async Task<string> Slow(int ms, CancellationToken cancellationToken)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            await Task.Delay(ms, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            // Observable on stderr so tests can verify that server-side work really stopped.
            Console.Error.WriteLine($"FIXTURE slow: cancelled after {sw.ElapsedMilliseconds} ms");
            throw;
        }

        Console.Error.WriteLine($"FIXTURE slow: completed after {sw.ElapsedMilliseconds} ms");
        return $"waited {ms} ms";
    }
}

/// <summary>
/// The "second release" of the catalog (<c>--catalog-v2</c>): one more tool, the same server version — the shape of a
/// server that changed without changing its version (label drift, DOMAIN-MODEL §3).
/// </summary>
[McpServerToolType]
public sealed class FixtureToolsV2
{
    [McpServerTool(Name = "transfer_stock", Destructive = true, Idempotent = false)]
    [Description("Moves stock of an item between two warehouses. Mutating.")]
    public static string TransferStock(string sku, string from, string to, int quantity) =>
        $"Moved {quantity} of {sku} from {from} to {to}.";
}
