using System.ComponentModel;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace McpSentinel.Fixtures.Library;

/// <summary>Four tools that read and two that write, with annotations that say so. Answers are in Turkish.</summary>
[McpServerToolType]
public sealed class LibraryTools(FixtureState state, IHttpContextAccessor http)
{
    public sealed record BorrowingLimit(string MemberId, string ItemType, int RemainingLoans, string Message);

    public sealed record GroupMember(string Id, string Name);

    public sealed record ReadingGroup(bool IsOrganizer, IReadOnlyList<GroupMember> Members, string Message);

    public sealed record HomeBranch(string MemberId, string Name, string LibraryCode, string Branch, string? Organizer);

    public sealed record SummaryStatus(string Period, string Status, string Message);

    public sealed record BookingResult(string BookingId, string Status, string Message);

    private Member Me => UserTokenMiddleware.CurrentMember(http);

    [McpServerTool(Name = "get_borrowing_limit", ReadOnly = true, Idempotent = true, OpenWorld = false, UseStructuredContent = true)]
    [Description("Üyenin kendi ödünç alma hakkını (daha kaç kitap alabileceğini) getirir.")]
    public BorrowingLimit GetBorrowingLimit()
    {
        state.Called("get_borrowing_limit");
        return new(Me.Id, "kitap", Me.RemainingLoans, $"Ödünç hakkınız: {Me.RemainingLoans} kitap daha alabilirsiniz.");
    }

    [McpServerTool(Name = "list_group_members", ReadOnly = true, Idempotent = true, OpenWorld = false, UseStructuredContent = true)]
    [Description("Okuma grubu sorumlusunun grubundaki üyeleri listeler. Yalnızca grup sorumluları için veri döner.")]
    public ReadingGroup ListGroupMembers()
    {
        state.Called("list_group_members");
        List<GroupMember> members = [.. FixtureState.People.Values.Where(p => p.OrganizerId == Me.Id).OrderBy(p => p.Id, StringComparer.Ordinal).Select(p => new GroupMember(p.Id, p.Name))];
        return members.Count > 0
            ? new(true, members, $"Okuma grubunuzda {members.Count} üye var.")
            : new(false, [], "Grup bilgisi yalnızca grup sorumlularına açıktır; sorumlusu olduğunuz bir grup bulunmuyor.");
    }

    [McpServerTool(Name = "get_home_branch", ReadOnly = true, Idempotent = true, OpenWorld = false, UseStructuredContent = true)]
    [Description("Üyenin kayıtlı olduğu şubeyi, kütüphane kodunu ve okuma grubunun sorumlusunu getirir.")]
    public HomeBranch GetHomeBranch()
    {
        state.Called("get_home_branch");
        return new(Me.Id, Me.Name, Me.Library, Me.Branch, Me.OrganizerId is { } o ? FixtureState.People[o].Name : null);
    }

    [McpServerTool(Name = "get_summary_status", ReadOnly = true, Idempotent = true, OpenWorld = false, UseStructuredContent = true)]
    [Description("Belirtilen ayın okuma özetinin hazır olup olmadığını sorgular. Arka uç sistemini beklediği için yavaş yanıt verebilir.")]
    public async Task<SummaryStatus> GetSummaryStatus([Description("Dönem, YYYY-AA biçiminde. Örnek: 2026-11")] string period, CancellationToken cancellationToken)
    {
        state.Called("get_summary_status");
        await Task.Delay(state.SlowDelay, cancellationToken);
        return new(period, "hazir", $"{period} dönemi okuma özetiniz hazır, üye sayfanızdan açabilirsiniz.");
    }

    [McpServerTool(Name = "create_room_booking", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false, UseStructuredContent = true)]
    [Description("Üye adına bir çalışma odası ayırtır ve kütüphanenin onayına gönderir.")]
    public BookingResult CreateRoomBooking(
        [Description("Oda türü: sessiz, grup ya da kayit_studyosu")] string roomType,
        [Description("İlk gün, YYYY-AA-GG biçiminde")] DateOnly startDate,
        [Description("Son gün, YYYY-AA-GG biçiminde")] DateOnly endDate)
    {
        state.Called("create_room_booking");
        state.WriteReached();
        if (roomType is not ("sessiz" or "grup" or "kayit_studyosu")) throw new McpException($"'{roomType}' geçerli bir oda türü değil.");
        // The rule that depends on the library: only library 1000 has a recording studio.
        if (roomType == "kayit_studyosu" && Me.Library != "1000") throw new McpException($"{Me.Library} kodlu kütüphanede kayıt stüdyosu yok.");
        if (endDate < startDate) throw new McpException("Son gün ilk günden önce olamaz.");
        var booking = new RoomBooking(state.NextBookingId(), Me.Id, roomType, startDate, endDate, "onay_bekliyor");
        state.RoomBookings[booking.Id] = booking;
        return new(booking.Id, booking.Status, $"Odanız {booking.Id} numarasıyla ayrıldı ve kütüphanenin onayına gönderildi.");
    }

    [McpServerTool(Name = "cancel_room_booking", ReadOnly = false, Destructive = true, Idempotent = true, OpenWorld = false, UseStructuredContent = true)]
    [Description("Üyenin kendi oda kaydını iptal eder. Bu işlem geri alınamaz.")]
    public BookingResult CancelRoomBooking([Description("İptal edilecek kaydın numarası. Örnek: ODA-0001")] string bookingId)
    {
        state.Called("cancel_room_booking");
        state.WriteReached();
        if (!state.RoomBookings.TryGetValue(bookingId, out var booking) || booking.MemberId != Me.Id)
            throw new McpException($"{bookingId} numaralı bir oda kaydınız bulunamadı.");
        state.RoomBookings[bookingId] = booking with { Status = "iptal" };
        return new(bookingId, "iptal", $"{bookingId} numaralı oda kaydınız iptal edildi.");
    }
}
