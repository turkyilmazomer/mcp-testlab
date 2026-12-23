namespace McpSentinel.Samples.Payments;

public sealed record Customer(string Id, string Name, string Email, string Created);

/// <param name="Amount">In the smallest currency unit, as payment services do: 4900 is $49.00.</param>
public sealed record Payment(string Id, string CustomerId, long Amount, long AmountRefunded, string Currency, string Status, string Description, string Created);

public sealed record Subscription(string Id, string CustomerId, string Plan, long Amount, string Currency, string Status, string CurrentPeriodEnd);

public sealed record Dispute(string Id, string PaymentId, long Amount, string Currency, string Reason, string Status, string EvidenceDueBy);

/// <summary>Fixed, made-up records, so that a test can expect exact values.</summary>
public static class PaymentData
{
    public static readonly Customer[] Customers =
    [
        new("cus_QmT41xVb", "Emma Wilson", "emma.wilson@example.com", "2025-03-11"),
        new("cus_R8dK20sL", "Emma Wilson", "e.wilson@example.org", "2026-06-02"),
        new("cus_PzH77cNa", "Daniel Kim", "daniel.kim@example.com", "2024-11-28"),
        new("cus_S1wY93gE", "Sofia Rossi", "sofia.rossi@example.net", "2026-01-19"),
    ];

    public static readonly Payment[] Payments =
    [
        new("pay_3Qa81LmX", "cus_QmT41xVb", 12900, 0, "usd", "succeeded", "Annual plan, Team", "2026-12-14"),
        new("pay_3Qd05TzR", "cus_R8dK20sL", 4900, 0, "usd", "succeeded", "Monthly plan, Pro", "2026-12-18"),
        new("pay_3Qc62HnB", "cus_PzH77cNa", 8000, 0, "usd", "succeeded", "Order 10482: noise-cancelling headphones", "2026-12-16"),
        new("pay_3Pz19VkW", "cus_PzH77cNa", 3500, 3500, "usd", "refunded", "Order 10317: phone case", "2026-11-30"),
        new("pay_3Qe44JsD", "cus_S1wY93gE", 6200, 0, "eur", "succeeded", "Order 10511: desk lamp", "2026-12-20"),
        new("pay_3Qe47PfU", "cus_S1wY93gE", 6200, 0, "eur", "succeeded", "Order 10511: desk lamp", "2026-12-20"),
    ];

    public static readonly Subscription[] Subscriptions =
    [
        new("sub_1Ka20YtG", "cus_QmT41xVb", "Team (annual)", 12900, "usd", "active", "2027-12-14"),
        new("sub_1Ke58WqM", "cus_R8dK20sL", "Pro (monthly)", 4900, "usd", "active", "2027-01-18"),
    ];

    public static readonly Dispute[] Disputes =
    [
        new("dp_1Rb73FxC", "pay_3Qc62HnB", 8000, "usd", "product_not_received", "needs_response", "2026-12-30"),
    ];
}
