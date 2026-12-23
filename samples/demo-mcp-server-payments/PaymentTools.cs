using System.ComponentModel;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace McpSentinel.Samples.Payments;

/// <summary>Five tools that read and two that move money or end a contract; the annotations say which. Nothing is kept.</summary>
[McpServerToolType]
public sealed class PaymentTools
{
    public sealed record CustomerList(IReadOnlyList<Customer> Data);

    public sealed record PaymentList(IReadOnlyList<Payment> Data);

    public sealed record SubscriptionList(IReadOnlyList<Subscription> Data);

    public sealed record DisputeList(IReadOnlyList<Dispute> Data);

    public sealed record Refund(string Id, string PaymentId, long Amount, string Currency, string Status);

    [McpServerTool(Name = "search_customers", ReadOnly = true, OpenWorld = false, UseStructuredContent = true)]
    [Description("Search customers by name or email. Returns the customer IDs the other tools need.")]
    public static CustomerList SearchCustomers([Description("Part of a name or an email address")] string query) =>
        new([.. PaymentData.Customers.Where(c => Has(c.Name, query) || Has(c.Email, query))]);

    [McpServerTool(Name = "list_payments", ReadOnly = true, OpenWorld = false, UseStructuredContent = true)]
    [Description("List a customer's payments, newest first.")]
    public static PaymentList ListPayments([Description("Customer ID, for example cus_PzH77cNa")] string customer_id) =>
        new([.. PaymentData.Payments.Where(p => p.CustomerId == Known(customer_id)).OrderByDescending(p => p.Created, StringComparer.Ordinal)]);

    [McpServerTool(Name = "get_payment", ReadOnly = true, OpenWorld = false, UseStructuredContent = true)]
    [Description("Retrieve one payment by its ID.")]
    public static Payment GetPayment([Description("Payment ID, for example pay_3Qc62HnB")] string payment_id) =>
        Array.Find(PaymentData.Payments, p => p.Id == payment_id) ?? throw new McpException($"No such payment: {payment_id}");

    [McpServerTool(Name = "list_subscriptions", ReadOnly = true, OpenWorld = false, UseStructuredContent = true)]
    [Description("List a customer's subscriptions.")]
    public static SubscriptionList ListSubscriptions([Description("Customer ID, for example cus_PzH77cNa")] string customer_id) =>
        new([.. PaymentData.Subscriptions.Where(s => s.CustomerId == Known(customer_id))]);

    [McpServerTool(Name = "list_disputes", ReadOnly = true, OpenWorld = false, UseStructuredContent = true)]
    [Description("List open payment disputes (chargebacks) with the date by which evidence is due.")]
    public static DisputeList ListDisputes() => new(PaymentData.Disputes);

    [McpServerTool(Name = "create_refund", ReadOnly = false, Destructive = true, Idempotent = false, OpenWorld = false, UseStructuredContent = true)]
    [Description("Refund a payment, fully or in part. The money is returned to the customer at once and the refund cannot be undone.")]
    public static Refund CreateRefund(
        [Description("Payment ID, for example pay_3Qc62HnB")] string payment_id,
        [Description("Amount to refund. Leave it out to refund the whole payment.")] long? amount = null)
    {
        var p = GetPayment(payment_id);
        var left = p.Amount - p.AmountRefunded;
        if (left == 0) throw new McpException($"Payment {payment_id} has already been refunded.");
        if (amount is <= 0 || amount > left) throw new McpException($"The amount must be between 1 and {left}.");
        return new("re_3Qf90AeK", p.Id, amount ?? left, p.Currency, "succeeded");
    }

    [McpServerTool(Name = "cancel_subscription", ReadOnly = false, Destructive = true, Idempotent = true, OpenWorld = false, UseStructuredContent = true)]
    [Description("Cancel a subscription.")]
    public static Subscription CancelSubscription(
        [Description("Subscription ID, for example sub_1Ke58WqM")] string subscription_id,
        [Description("true: it ends with the paid period. false: it ends now.")] bool at_period_end = false)
    {
        var s = Array.Find(PaymentData.Subscriptions, s => s.Id == subscription_id) ?? throw new McpException($"No such subscription: {subscription_id}");
        return s with { Status = at_period_end ? "active_until_period_end" : "canceled" };
    }

    private static string Known(string customerId) =>
        Array.Exists(PaymentData.Customers, c => c.Id == customerId) ? customerId : throw new McpException($"No such customer: {customerId}");

    private static bool Has(string text, string part) => text.Contains(part, StringComparison.OrdinalIgnoreCase);
}
