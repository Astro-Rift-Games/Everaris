#if UNITY_EDITOR && UNITY_INCLUDE_TESTS
using System.Threading.Tasks;
using Grimhold.Backend;
using NUnit.Framework;
using UnityEditor;

/// <summary>
/// TASK-384 (GD Doc 23 §8.3, decision D1): the buy-back history is emptied when the backend accepts the
/// expedition reservation, and at no other reservation moment. The backend response carries no buy-back, so
/// the application-owned ledger is cleared locally. Every case goes through the real loopback HTTP boundary.
/// </summary>
public sealed class BuybackLedgerLifetimeReservationTests
{
    private const string ReservationPath = "/character/me/inventory/reservation";
    private readonly ProfileId _profile = new("47474747474747474747474747474747");
    private LocalProfileStore _store;
    private BuybackLedger _ledger;
    private int _changed;

    [SetUp]
    public void SetUp()
    {
        var catalog = AssetDatabase.LoadAssetAtPath<LootDefinitionCatalog>(
            "Assets/Scriptable Objects/Loot/Catalogs/LootDefinitionCatalog.asset");
        var repository = new InMemoryLocalProfileRepository();
        Assert.That(repository.Initialize(_profile, catalog), Is.True);
        _store = new LocalProfileStore(repository, _profile, catalog);

        _ledger = new BuybackLedger();
        _ledger.Replace(new BuybackData { entries = new[]
        {
            new BuybackEntryData { entryId = "sale-1", lootId = "RES_WITHERED_BONE", amount = 2, unitPrice = 9 },
            new BuybackEntryData { entryId = "sale-2", lootId = "placeholder_helmet", amount = 1, unitPrice = 5 }
        } });
        _changed = 0;
        _ledger.Changed += () => _changed++;
    }

    private static PendingLoadoutReservation Reservation() =>
        new PendingLoadoutReservation("reservation-a", System.Array.Empty<StashItem>(), default);

    [Test]
    public async Task ReservationSave_Accepted_EmptiesTheLocalLedgerOnce()
    {
        using var server = new LoopbackBackendServer(
            LoopbackBackendServer.Reply.Ok("{\"pendingReservation\":{\"reservationId\":\"reservation-a\",\"items\":[]},\"revision\":9}"));
        using var fixture = new RemoteServiceFixture(server.BaseUrl, _store, _ledger);

        var (success, error) = await fixture.Service.SavePendingReservationAsync(Reservation());

        Assert.That(success, Is.True, error.error);
        Assert.That(server.Requests, Has.Count.EqualTo(1));
        Assert.That(server.Requests[0].Path, Is.EqualTo(ReservationPath));
        Assert.That(_store.RemoteRevision, Is.EqualTo(9));
        Assert.That(_ledger.Entries, Is.Empty, "The backend emptied the history; the response carries none, so Unity must too.");
        Assert.That(_changed, Is.EqualTo(1), "Presentation is notified exactly once.");
    }

    [Test]
    public async Task ReservationSave_AcceptedAfterATransientRetry_EmptiesTheLedgerOnlyOnceTheSaveSucceeded()
    {
        using var server = new LoopbackBackendServer(
            LoopbackBackendServer.Reply.TransportFailure(),
            LoopbackBackendServer.Reply.Ok("{\"pendingReservation\":{\"reservationId\":\"reservation-a\",\"items\":[]},\"revision\":4}"));
        using var fixture = new RemoteServiceFixture(server.BaseUrl, _store, _ledger);

        var (success, error) = await fixture.Service.SavePendingReservationAsync(Reservation());

        Assert.That(success, Is.True, error.error);
        Assert.That(server.Requests, Has.Count.EqualTo(2));
        Assert.That(_ledger.Entries, Is.Empty);
        Assert.That(_changed, Is.EqualTo(1), "One clear for the whole retried operation, not one per attempt.");
    }

    [Test]
    public async Task ReservationSave_Rejected_KeepsTheLocalLedger()
    {
        using var server = new LoopbackBackendServer(LoopbackBackendServer.Reply.Rejected(409, "PREPARED_WEAPON_REQUIRED"));
        using var fixture = new RemoteServiceFixture(server.BaseUrl, _store, _ledger);

        var (success, error) = await fixture.Service.SavePendingReservationAsync(Reservation());

        Assert.That(success, Is.False);
        Assert.That(error.error, Is.EqualTo("PREPARED_WEAPON_REQUIRED"));
        Assert.That(server.Requests, Has.Count.EqualTo(1));
        Assert.That(_ledger.Entries, Has.Count.EqualTo(2), "The backend kept its history, so the local mirror stays too.");
        Assert.That(_changed, Is.Zero);
    }

    [Test]
    public async Task ReservationSave_ThatNeverReachesTheBackend_KeepsTheLocalLedger()
    {
        using var server = new LoopbackBackendServer(
            LoopbackBackendServer.Reply.TransportFailure(),
            LoopbackBackendServer.Reply.TransportFailure(),
            LoopbackBackendServer.Reply.TransportFailure());
        using var fixture = new RemoteServiceFixture(server.BaseUrl, _store, _ledger);
        UnityEngine.TestTools.LogAssert.Expect(UnityEngine.LogType.Error,
            new System.Text.RegularExpressions.Regex(@"\[RemoteIdempotentRetryPolicy\] Max retries reached for error .*"));

        var (success, _) = await fixture.Service.SavePendingReservationAsync(Reservation());

        Assert.That(success, Is.False);
        Assert.That(_ledger.Entries, Has.Count.EqualTo(2));
        Assert.That(_changed, Is.Zero);
    }

    [Test]
    public async Task AdmissionMark_KeepsTheLocalLedger()
    {
        using var server = new LoopbackBackendServer(
            LoopbackBackendServer.Reply.Ok("{\"pendingReservation\":{\"reservationId\":\"reservation-a\",\"admittedAt\":\"2026-12-11T00:00:00.000Z\",\"items\":[]},\"revision\":5}"));
        using var fixture = new RemoteServiceFixture(server.BaseUrl, _store, _ledger);

        var (success, error) = await fixture.Service.MarkPendingReservationAdmittedAsync("reservation-a");

        Assert.That(success, Is.True, error.error);
        Assert.That(_ledger.Entries, Has.Count.EqualTo(2), "Only the reservation save is the clearing moment, not the later admission.");
        Assert.That(_changed, Is.Zero);
    }

    [Test]
    public async Task PreStartRefund_KeepsTheLocalLedger()
    {
        using var server = new LoopbackBackendServer(
            LoopbackBackendServer.Reply.Ok("{\"pendingReservation\":null,\"revision\":6,\"refunded\":true}"));
        using var fixture = new RemoteServiceFixture(server.BaseUrl, _store, _ledger);

        var (success, refunded, error) = await fixture.Service.RefundPendingReservationAsync("reservation-a");

        Assert.That(success, Is.True, error.error);
        Assert.That(refunded, Is.True);
        Assert.That(_ledger.Entries, Has.Count.EqualTo(2), "A refund never restores or discards the history.");
        Assert.That(_changed, Is.Zero);
    }

    [Test]
    public async Task ReservationLossClear_KeepsTheLocalLedger()
    {
        using var server = new LoopbackBackendServer(LoopbackBackendServer.Reply.Ok("{\"revision\":7}"));
        using var fixture = new RemoteServiceFixture(server.BaseUrl, _store, _ledger);

        var (success, error) = await fixture.Service.ClearPendingReservationAsync("reservation-a");

        Assert.That(success, Is.True, error.error);
        Assert.That(_ledger.Entries, Has.Count.EqualTo(2));
        Assert.That(_changed, Is.Zero);
    }
}
#endif
