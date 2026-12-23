using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace McpSentinel.Infrastructure.Persistence;

/// <summary>Column conventions of DATABASE-DESIGN §3, as reusable mapping helpers.</summary>
internal static class Mapping
{
    /// <summary>Stable identifiers: varchar(128), binary collation (no Turkish dotted/dotless-I folding surprises).</summary>
    public static PropertyBuilder<string> StableKey(this PropertyBuilder<string> p) =>
        p.HasMaxLength(128).IsUnicode(false).UseCollation("Latin1_General_100_BIN2").IsRequired();

    /// <summary>JSON documents on the SQL Server 2022 baseline: nvarchar(max) + ISJSON check (DATABASE-DESIGN §6.1).</summary>
    public static void Json<T>(this EntityTypeBuilder<T> e, string property, bool required = true) where T : class
    {
        var p = e.Property<string>(property).HasColumnType("nvarchar(max)");
        if (required) p.IsRequired();
        var table = e.Metadata.GetTableName();
        e.ToTable(t => t.HasCheckConstraint($"CK_{table}_{property}_Json", $"ISJSON([{property}]) = 1"));
    }

    /// <summary>System-versioned temporal table with the history table next to it (DATABASE-DESIGN §7).</summary>
    public static void Temporal<T>(this EntityTypeBuilder<T> e, string table, string schema) where T : class
    {
        e.ToTable(table, schema, t => t.IsTemporal(h =>
        {
            h.HasPeriodStart("ValidFromUtc");
            h.HasPeriodEnd("ValidToUtc");
            h.UseHistoryTable(table + "History", schema);
        }));
        // Period columns must be plain datetime2 (SQL Server rule), an exception to the datetime2(3) convention.
        e.Property<DateTime>("ValidFromUtc").HasColumnType("datetime2");
        e.Property<DateTime>("ValidToUtc").HasColumnType("datetime2");
    }

    public static PropertyBuilder<byte[]> Sha256(this PropertyBuilder<byte[]> p) => p.HasColumnType("binary(32)");
}
