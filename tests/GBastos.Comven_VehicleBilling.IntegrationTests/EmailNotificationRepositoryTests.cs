using Comven_VehicleBilling.Application.EmailNotifications;
using Comven_VehicleBilling.Infrastructure.EmailNotifications;
using Comven_VehicleBilling.Infrastructure.Persistence;
using Comven_VehicleBilling.Infrastructure.Persistence.Repositories;
using Microsoft.EntityFrameworkCore;

namespace Comven_VehicleBilling.IntegrationTests;

[Collection("PostgreSQL integration tests")]
public sealed class EmailNotificationRepositoryTests
{
    private static readonly DateTimeOffset InitialTime =
        new(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task ClaimPendingAsync_ShouldIncrementAttemptCount()
    {
        var options = CreateOptions();
        var clock = new MutableTimeProvider(InitialTime);
        var draft = CreateDraft();

        try
        {
            await InsertAsync(options, draft, clock);

            await using var db = new VehicleBillingDbContext(options);
            var repository = new EmailNotificationRepository(db, clock);

            var claims = await repository.ClaimPendingAsync(
                10, TimeSpan.FromMinutes(1));

            var claim = Assert.Single(claims);

            Assert.Equal(draft.EventId, await GetEventIdAsync(db, claim.NotificationId));
            Assert.Equal(1, claim.AttemptCount);
            Assert.NotEqual(Guid.Empty, claim.LockId);
            Assert.Equal(draft.RecipientEmail, claim.RecipientEmail);
        }
        finally
        {
            await DeleteAsync(options, draft.EventId);
        }
    }

    [Fact]
    public async Task ClaimPendingAsync_ShouldNotClaimSameNotificationTwice()
    {
        var options = CreateOptions();
        var clock = new MutableTimeProvider(InitialTime);
        var draft = CreateDraft();

        try
        {
            await InsertAsync(options, draft, clock);

            await using var db1 = new VehicleBillingDbContext(options);
            await using var db2 = new VehicleBillingDbContext(options);

            var repository1 = new EmailNotificationRepository(db1, clock);
            var repository2 = new EmailNotificationRepository(db2, clock);

            var results = await Task.WhenAll(
                repository1.ClaimPendingAsync(10, TimeSpan.FromMinutes(1)),
                repository2.ClaimPendingAsync(10, TimeSpan.FromMinutes(1)));

            Assert.Equal(1, results.Sum(result => result.Count));
        }
        finally
        {
            await DeleteAsync(options, draft.EventId);
        }
    }

    [Fact]
    public async Task MarkSentAsync_ShouldPersistSentStatus()
    {
        var options = CreateOptions();
        var clock = new MutableTimeProvider(InitialTime);
        var draft = CreateDraft();

        try
        {
            await InsertAsync(options, draft, clock);

            await using var db = new VehicleBillingDbContext(options);
            var repository = new EmailNotificationRepository(db, clock);

            var claim = Assert.Single(
                await repository.ClaimPendingAsync(10, TimeSpan.FromMinutes(1)));

            var result = await repository.MarkSentAsync(
                claim.NotificationId, claim.LockId);

            Assert.True(result);

            var notification = await db.EmailNotifications
                .AsNoTracking()
                .SingleAsync(x => x.Id == claim.NotificationId);

            Assert.Equal(EmailNotificationStatus.Sent, notification.Status);
            Assert.NotNull(notification.SentAt);
            Assert.Null(notification.LockId);
            Assert.Null(notification.LockedUntil);
        }
        finally
        {
            await DeleteAsync(options, draft.EventId);
        }
    }

    [Fact]
    public async Task ScheduleRetryAsync_ShouldReturnNotificationToPending()
    {
        var options = CreateOptions();
        var clock = new MutableTimeProvider(InitialTime);
        var draft = CreateDraft();
        var nextAttempt = InitialTime.AddMinutes(5);

        try
        {
            await InsertAsync(options, draft, clock);

            await using var db = new VehicleBillingDbContext(options);
            var repository = new EmailNotificationRepository(db, clock);

            var claim = Assert.Single(
                await repository.ClaimPendingAsync(10, TimeSpan.FromMinutes(1)));

            var result = await repository.ScheduleRetryAsync(
                claim.NotificationId,
                claim.LockId,
                nextAttempt,
                "Falha SMTP temporária.");

            Assert.True(result);

            var notification = await db.EmailNotifications
                .AsNoTracking()
                .SingleAsync(x => x.Id == claim.NotificationId);

            Assert.Equal(EmailNotificationStatus.Pending, notification.Status);
            Assert.Equal(nextAttempt, notification.NextAttemptAt);
            Assert.Equal("Falha SMTP temporária.", notification.LastError);
            Assert.Null(notification.LockId);

            var claimsBeforeRetry = await repository.ClaimPendingAsync(
                10, TimeSpan.FromMinutes(1));

            Assert.Empty(claimsBeforeRetry);
        }
        finally
        {
            await DeleteAsync(options, draft.EventId);
        }
    }

    [Fact]
    public async Task MarkExpiredProcessingAsUnknownAsync_ShouldNotRetryExpiredLease()
    {
        var options = CreateOptions();
        var clock = new MutableTimeProvider(InitialTime);
        var draft = CreateDraft();

        try
        {
            await InsertAsync(options, draft, clock);

            await using var db = new VehicleBillingDbContext(options);
            var repository = new EmailNotificationRepository(db, clock);

            var claim = Assert.Single(
                await repository.ClaimPendingAsync(10, TimeSpan.FromMinutes(1)));

            clock.Advance(TimeSpan.FromMinutes(2));

            var affected = await repository.MarkExpiredProcessingAsUnknownAsync();

            Assert.Equal(1, affected);

            var notification = await db.EmailNotifications
                .AsNoTracking()
                .SingleAsync(x => x.Id == claim.NotificationId);

            Assert.Equal(EmailNotificationStatus.Unknown, notification.Status);
            Assert.Null(notification.LockId);
            Assert.Null(notification.LockedUntil);
            Assert.Contains("Lease expirado", notification.LastError);

            Assert.Empty(await repository.ClaimPendingAsync(
                10, TimeSpan.FromMinutes(1)));
        }
        finally
        {
            await DeleteAsync(options, draft.EventId);
        }
    }

    [Fact]
    public async Task MarkSentAsync_ShouldRejectInvalidOrExpiredLock()
    {
        var options = CreateOptions();
        var clock = new MutableTimeProvider(InitialTime);
        var draft = CreateDraft();

        try
        {
            await InsertAsync(options, draft, clock);

            await using var db = new VehicleBillingDbContext(options);
            var repository = new EmailNotificationRepository(db, clock);

            var claim = Assert.Single(
                await repository.ClaimPendingAsync(10, TimeSpan.FromMinutes(1)));

            var invalidLockResult = await repository.MarkSentAsync(
                claim.NotificationId, Guid.NewGuid());

            Assert.False(invalidLockResult);

            clock.Advance(TimeSpan.FromMinutes(2));

            var expiredLockResult = await repository.MarkSentAsync(
                claim.NotificationId, claim.LockId);

            Assert.False(expiredLockResult);

            await repository.MarkExpiredProcessingAsUnknownAsync();

            var notification = await db.EmailNotifications
                .AsNoTracking()
                .SingleAsync(x => x.Id == claim.NotificationId);

            Assert.Equal(EmailNotificationStatus.Unknown, notification.Status);
        }
        finally
        {
            await DeleteAsync(options, draft.EventId);
        }
    }

    private static DbContextOptions<VehicleBillingDbContext> CreateOptions()
    {
        var connectionString = Environment.GetEnvironmentVariable(
            "VEHICLE_BILLING_TEST_CONNECTION_STRING");

        Assert.False(string.IsNullOrWhiteSpace(connectionString));

        var connection = new Npgsql.NpgsqlConnectionStringBuilder(connectionString);
        Assert.Equal("vehicle_billing_test", connection.Database);

        return new DbContextOptionsBuilder<VehicleBillingDbContext>()
            .UseNpgsql(connectionString)
            .Options;
    }

    private static EmailNotificationDraft CreateDraft()
        => new(
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid(),
            PaymentEmailNotificationType.InvoicePaid,
            "repository.integration@test.local",
            "Teste de notificação",
            "Corpo do e-mail de integração.",
            InitialTime);

    private static async Task InsertAsync(
        DbContextOptions<VehicleBillingDbContext> options,
        EmailNotificationDraft draft,
        TimeProvider clock)
    {
        await using var db = new VehicleBillingDbContext(options);
        var repository = new EmailNotificationRepository(db, clock);

        Assert.True(await repository.TryAddAsync(draft));
    }

    private static async Task<Guid> GetEventIdAsync(
        VehicleBillingDbContext db,
        Guid notificationId)
        => await db.EmailNotifications
            .Where(x => x.Id == notificationId)
            .Select(x => x.EventId)
            .SingleAsync();

    private static async Task DeleteAsync(
        DbContextOptions<VehicleBillingDbContext> options,
        Guid eventId)
    {
        await using var db = new VehicleBillingDbContext(options);

        await db.EmailNotifications
            .Where(x => x.EventId == eventId)
            .ExecuteDeleteAsync();
    }

    private sealed class MutableTimeProvider : TimeProvider
    {
        private DateTimeOffset _utcNow;

        public MutableTimeProvider(DateTimeOffset utcNow)
        {
            _utcNow = utcNow;
        }

        public override DateTimeOffset GetUtcNow() => _utcNow;

        public void Advance(TimeSpan duration)
        {
            _utcNow = _utcNow.Add(duration);
        }
    }
}
