using System;
using System.Collections.Generic;
using System.Diagnostics.Metrics;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Server.Implementations.Nebula;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.Nebula;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using MongoDB.Bson;
using Moq;
using MulletaFlix.Database.Implementations.Contexts;
using MulletaFlix.Database.Implementations.Entities;
using Xunit;

namespace MulletaFlix.Server.Implementations.Tests.Nebula;

public class NebulaSupabaseSyncTests
{
    private readonly ITestOutputHelper _output;

    public NebulaSupabaseSyncTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [Fact]
    public void AutomaticMongoBackupDefaultsToHourlyForConfigurationAndStatus()
    {
        var configuration = new NebulaFtpConfiguration();
        var status = new NebulaSupabaseStatusDto();

        Assert.Equal(1, configuration.SupabaseAutoBackupIntervalHours);
        Assert.Equal(1, status.AutoBackupIntervalHours);
        Assert.Equal(1, NebulaFtpConfiguration.DefaultSupabaseAutoBackupIntervalHours);
    }

    [Fact]
    public async Task DirectoryRefreshBackupUpsertsCurrentMarkersAndDeletesCompletedOnes()
    {
        using var mongo = new NebulaMongoContext(
            "mongodb://127.0.0.1:27017",
            "ftp",
            NullLogger<NebulaMongoContext>.Instance);
        var handler = new DirectoryRefreshResponseHandler(
            "[{\"directory_path\":\"/Series/New/Season 1\"},{\"directory_path\":\"/Series/Done/Season 1\"}]");
        using var service = new NebulaSupabaseSyncService(
            mongo,
            NullLogger<NebulaSupabaseSyncService>.Instance,
            usersDbProvider: null!,
            httpMessageHandler: handler);

        var count = await service.SyncNebulaDirectoryRefreshesAsync(
            "https://supabase.invalid",
            "sb_secret_test",
            ["Series\\New\\Season 1"],
            TestContext.Current.CancellationToken);

        Assert.Equal(1, count);
        var upsert = Assert.Single(handler.Requests, request => request.Method == HttpMethod.Post);
        Assert.Contains("on_conflict=directory_path", upsert.Uri, StringComparison.Ordinal);
        Assert.Contains("\"directory_path\":\"/Series/New/Season 1\"", upsert.Body, StringComparison.Ordinal);
        var staleDelete = Assert.Single(handler.Requests, request => request.Method == HttpMethod.Delete);
        Assert.Contains("directory_path=eq.%2FSeries%2FDone%2FSeason%201", staleDelete.Uri, StringComparison.Ordinal);
    }

    [Fact]
    public async Task DirectoryRefreshBackupRejectsInvalidPathBeforeHttpRequest()
    {
        using var mongo = new NebulaMongoContext(
            "mongodb://127.0.0.1:27017",
            "ftp",
            NullLogger<NebulaMongoContext>.Instance);
        var handler = new DirectoryRefreshResponseHandler("[]");
        using var service = new NebulaSupabaseSyncService(
            mongo,
            NullLogger<NebulaSupabaseSyncService>.Instance,
            usersDbProvider: null!,
            httpMessageHandler: handler);

        await Assert.ThrowsAsync<ArgumentException>(() => service.SyncNebulaDirectoryRefreshesAsync(
            "https://supabase.invalid",
            "sb_secret_test",
            ["../../outside"],
            TestContext.Current.CancellationToken));
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public void AutomaticUserBackupHasAnIndependentDailyStatus()
    {
        var configuration = new NebulaFtpConfiguration();
        var status = new NebulaSupabaseStatusDto();

        Assert.Equal(24, NebulaFtpConfiguration.DefaultSupabaseUsersBackupIntervalHours);
        Assert.Equal(24, status.AutoUsersBackupIntervalHours);
        Assert.Null(configuration.SupabaseLastUsersBackupTime);
        Assert.Equal("Aguardando primeiro backup automático", configuration.SupabaseLastUsersBackupStatus);
        Assert.Equal(0, configuration.SupabaseLastUsersBackupCount);
    }

    [Fact]
    public void DeltaSync_GeneratesCorrectMinObjectIdForTimestamp()
    {
        var targetTime = new DateTime(2026, 9, 17, 3, 30, 0, DateTimeKind.Utc);
        var minOid = ObjectId.GenerateNewId(targetTime);

        Assert.Equal(targetTime.ToUniversalTime(), minOid.CreationTime);
    }

    [Fact]
    public void DeltaSync_NewerObjectIdIsGreaterThanWatermark()
    {
        var baseTime = new DateTime(2026, 9, 17, 3, 30, 0, DateTimeKind.Utc);
        var baseOid = ObjectId.GenerateNewId(baseTime);

        var laterTime = baseTime.AddMinutes(5);
        var laterOid = ObjectId.GenerateNewId(laterTime);

        Assert.True(laterOid >= baseOid);
    }

    [Fact]
    public void DeltaRestore_FilterQueryUsesIso8601TimestampWithTolerance()
    {
        var localLatest = new DateTime(2026, 9, 17, 4, 0, 0, DateTimeKind.Utc);
        var toleranceMargin = localLatest.AddMinutes(-5);
        var isoTimestamp = toleranceMargin.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);

        Assert.Equal("2026-09-17T03:55:00Z", isoTimestamp);
    }

    [Fact]
    public void SupabaseSyncService_DefaultStateHasNullTimestamps()
    {
        using var service = new NebulaSupabaseSyncService(null!, NullLogger<NebulaSupabaseSyncService>.Instance);
        Assert.Null(service.LastSuccessfulBackupTime);
        Assert.Null(service.LastSuccessfulRestoreTime);
    }

    [Fact]
    public async Task FetchSupabaseRowsPagedAsync_ContinuesAfterServerCapsPageBelowRequestedLimit()
    {
        var handler = new SequenceResponseHandler(
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[{\"id\":\"one\"},{\"id\":\"two\"}]") },
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[{\"id\":\"three\"}]") },
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[]") });
        using var service = new NebulaSupabaseSyncService(null!, NullLogger<NebulaSupabaseSyncService>.Instance, null, handler);

        var rows = await service.FetchSupabaseRowsPagedAsync(
            "https://supabase.invalid",
            "sb_secret_fixture",
            "mulletaflix_users",
            "id",
            "id.asc",
            "id",
            "fixture query",
            TestContext.Current.CancellationToken);

        Assert.Equal(["one", "two", "three"], rows.Select(row => row.GetProperty("id").GetString()));
        Assert.Equal(3, handler.RequestUris.Count);
        Assert.Contains("limit=100", handler.RequestUris[0], StringComparison.Ordinal);
        Assert.Contains("id=gt.%22two%22", handler.RequestUris[1], StringComparison.Ordinal);
        Assert.Contains("id=gt.%22three%22", handler.RequestUris[2], StringComparison.Ordinal);
        Assert.All(handler.RequestUris, uri =>
        {
            Assert.Contains("order=id.asc", uri, StringComparison.Ordinal);
            Assert.Contains("select=id", uri, StringComparison.Ordinal);
        });
    }

    [Fact]
    public async Task FetchSupabaseRowsPagedAsync_FailsInsteadOfReturningPartialDataWhenLaterPageFails()
    {
        var handler = new SequenceResponseHandler(
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[{\"id\":\"first\"}]") },
            new HttpResponseMessage(HttpStatusCode.InternalServerError) { Content = new StringContent("temporary failure") });
        using var service = new NebulaSupabaseSyncService(null!, NullLogger<NebulaSupabaseSyncService>.Instance, null, handler);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => service.FetchSupabaseRowsPagedAsync(
            "https://supabase.invalid",
            "sb_secret_fixture",
            "mulletaflix_users",
            "id",
            "id.asc",
            "id",
            "fixture query",
            TestContext.Current.CancellationToken));

        Assert.Contains("HTTP 500", exception.Message, StringComparison.Ordinal);
        Assert.Equal(2, handler.RequestUris.Count);
        Assert.Contains("id=gt.%22first%22", handler.RequestUris[1], StringComparison.Ordinal);
    }

    [Fact]
    public async Task FetchSupabaseRowsPagedAsync_QuotesReservedCharactersInStringCursor()
    {
        var handler = new SequenceResponseHandler(
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[{\"login\":\"user.name,one\"}]") },
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[]") });
        using var service = new NebulaSupabaseSyncService(null!, NullLogger<NebulaSupabaseSyncService>.Instance, null, handler);

        var rows = await service.FetchSupabaseRowsPagedAsync(
            "https://supabase.invalid",
            "sb_secret_fixture",
            "nebula_users",
            "login",
            "login.asc",
            "login",
            "fixture query",
            TestContext.Current.CancellationToken);

        Assert.Single(rows);
        Assert.Contains("login=gt.%22user.name%2Cone%22", handler.RequestUris[1], StringComparison.Ordinal);
    }

    [Fact]
    public async Task FetchSupabaseRowsPagedAsync_UsesBareUuidForUuidCursor()
    {
        const string userId = "f7b01323-9705-42e9-8229-6072788e384b";
        var handler = new SequenceResponseHandler(
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent($"[{{\"id\":\"{userId}\"}}]") },
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[]") });
        using var service = new NebulaSupabaseSyncService(null!, NullLogger<NebulaSupabaseSyncService>.Instance, null, handler);

        await service.FetchSupabaseRowsPagedAsync(
            "https://supabase.invalid",
            "sb_secret_fixture",
            "mulletaflix_users",
            "id",
            "id.asc",
            "id",
            "fixture query",
            TestContext.Current.CancellationToken);

        Assert.Contains($"id=gt.{userId}", handler.RequestUris[1], StringComparison.Ordinal);
        Assert.DoesNotContain("%22", handler.RequestUris[1], StringComparison.Ordinal);
    }

    [Fact]
    public async Task FetchSupabaseRowsPagedAsync_ExcludesInvalidLegacyNebulaLogins()
    {
        var handler = new SequenceResponseHandler(
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[]") });
        using var service = new NebulaSupabaseSyncService(null!, NullLogger<NebulaSupabaseSyncService>.Instance, null, handler);

        await service.FetchSupabaseRowsPagedAsync(
            "https://supabase.invalid",
            "sb_secret_fixture",
            "nebula_users",
            "login",
            "login.asc",
            "login",
            "fixture query",
            TestContext.Current.CancellationToken);

        Assert.Contains("login=not.is.null", handler.RequestUris[0], StringComparison.Ordinal);
        Assert.Contains("login=neq.%22%22", handler.RequestUris[0], StringComparison.Ordinal);
    }

    [Fact]
    public async Task FetchSupabaseRowsPagedAsync_PreservesNebulaLoginFiltersWhenPaging()
    {
        var handler = new SequenceResponseHandler(
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[{\"login\":\"alpha\"}]") },
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[]") });
        using var service = new NebulaSupabaseSyncService(null!, NullLogger<NebulaSupabaseSyncService>.Instance, null, handler);

        var rows = await service.FetchSupabaseRowsPagedAsync(
            "https://supabase.invalid",
            "sb_secret_fixture",
            "nebula_users",
            "login",
            "login.asc",
            "login",
            "fixture query",
            TestContext.Current.CancellationToken);

        Assert.Single(rows);
        Assert.Contains("login=not.is.null", handler.RequestUris[0], StringComparison.Ordinal);
        Assert.Contains("login=neq.%22%22", handler.RequestUris[0], StringComparison.Ordinal);
        Assert.Contains("login=not.is.null", handler.RequestUris[1], StringComparison.Ordinal);
        Assert.Contains("login=neq.%22%22", handler.RequestUris[1], StringComparison.Ordinal);
        Assert.Contains("login=gt.%22alpha%22", handler.RequestUris[1], StringComparison.Ordinal);
    }

    [Fact]
    public void StartContinuousSync_DoesNotStartAnotherCycleWhilePreviousCallbackIsStillRunning()
    {
        using var callbackStarted = new ManualResetEventSlim();
        using var releaseCallback = new ManualResetEventSlim();
        using var secondCallbackStarted = new ManualResetEventSlim();
        using var service = new NebulaSupabaseSyncService(
            null!,
            NullLogger<NebulaSupabaseSyncService>.Instance,
            usersDbProvider: null,
            httpMessageHandler: new StaticResponseHandler(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)),
            continuousSyncShutdownTimeout: TimeSpan.FromMilliseconds(100));
        var callbackCount = 0;
        Action<NebulaSupabaseBackupResultDto> callback = _ =>
        {
            if (Interlocked.Increment(ref callbackCount) == 1)
            {
                callbackStarted.Set();
                releaseCallback.Wait();
            }
            else
            {
                secondCallbackStarted.Set();
            }
        };

        try
        {
            service.StartContinuousSync("https://supabase.invalid", "sb_secret_test", usersBackupCompleted: callback);
            Assert.True(callbackStarted.Wait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));

            service.StartContinuousSync("https://supabase.invalid", "sb_secret_test", usersBackupCompleted: callback);

            Assert.False(secondCallbackStarted.Wait(TimeSpan.FromMilliseconds(250), TestContext.Current.CancellationToken));
            Assert.Equal(1, Volatile.Read(ref callbackCount));
        }
        finally
        {
            releaseCallback.Set();
            service.StopContinuousSync();
        }
    }

    [Theory]
    [InlineData(0, 60, 60)]
    [InlineData(1, 60, 1)]
    [InlineData(2, 60, 2)]
    [InlineData(3, 60, 4)]
    [InlineData(7, 60, 60)]
    [InlineData(4, 5, 5)]
    public void GetAutomaticBackupDelay_UsesExponentialBackoffCappedAtConfiguredInterval(int consecutiveFailures, int intervalMinutes, int expectedMinutes)
    {
        var delay = NebulaSupabaseSyncService.GetAutomaticBackupDelay(consecutiveFailures, intervalMinutes);

        Assert.Equal(TimeSpan.FromMinutes(expectedMinutes), delay);
    }

    [Fact]
    public async Task AutomaticBackupLoop_RetriesFailedResultsAndTimeoutsThenResetsAfterSuccess()
    {
        using var service = new NebulaSupabaseSyncService(null!, NullLogger<NebulaSupabaseSyncService>.Instance);
        using var cancellation = new CancellationTokenSource();
        var delays = new List<TimeSpan>();
        var retryMessages = new List<string>();
        var attempts = 0;

        Task DelayAsync(TimeSpan delay, CancellationToken cancellationToken)
        {
            delays.Add(delay);
            if (delays.Count == 3)
            {
                cancellation.Cancel();
                return Task.FromCanceled(cancellationToken);
            }

            return Task.CompletedTask;
        }

        Task<NebulaSupabaseBackupResultDto> BackupAsync(CancellationToken _)
        {
            attempts++;
            return attempts switch
            {
                1 => Task.FromResult(new NebulaSupabaseBackupResultDto { Success = false }),
                2 => Task.FromException<NebulaSupabaseBackupResultDto>(new TaskCanceledException("temporary HTTP timeout")),
                3 => Task.FromResult(new NebulaSupabaseBackupResultDto { Success = true }),
                _ => throw new InvalidOperationException("Unexpected automatic backup attempt.")
            };
        }

        await service.RunAutomaticBackupLoopAsync(
            BackupAsync,
            DelayAsync,
            intervalMinutes: 60,
            retryMessages.Add,
            cancellation.Token);

        Assert.Equal(3, attempts);
        Assert.Equal(new[] { TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(2), TimeSpan.FromMinutes(60) }, delays);
        Assert.Equal(2, retryMessages.Count);
    }

    [Fact]
    public async Task UsersBackupFailsWhenRelationalSourceIsNotConfigured()
    {
        using var service = new NebulaSupabaseSyncService(null!, NullLogger<NebulaSupabaseSyncService>.Instance);

        var result = await service.PerformUsersBackupAsync("https://supabase.invalid", "sb_secret_test", cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.Contains("origem relacional", result.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task SupabaseOperations_ReportBoundedMetricsAndReleaseActiveGaugeOnFailure()
    {
        var measurements = new List<(string Name, double Value, KeyValuePair<string, object?>[] Tags)>();
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, meterListener) =>
        {
            if (instrument.Meter.Name == NebulaSupabaseSyncService.MeterName)
            {
                meterListener.EnableMeasurementEvents(instrument);
            }
        };
        listener.SetMeasurementEventCallback<long>((instrument, value, tags, _) =>
            measurements.Add((instrument.Name, value, tags.ToArray())));
        listener.SetMeasurementEventCallback<double>((instrument, value, tags, _) =>
            measurements.Add((instrument.Name, value, tags.ToArray())));
        listener.Start();

        using var service = new NebulaSupabaseSyncService(null!, NullLogger<NebulaSupabaseSyncService>.Instance);
        var result = await service.PerformBackupAsync("https://supabase.invalid", "sb_publishable_test", progressAction: null, TestContext.Current.CancellationToken);
        var userBackupResult = await service.PerformUsersBackupAsync("https://supabase.invalid", "sb_secret_test", cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.False(userBackupResult.Success);
        var operations = measurements.Where(item => item.Name == "mulletaflix.supabase.operations").ToArray();
        Assert.Equal(2, operations.Length);
        Assert.All(operations, operation =>
        {
            Assert.Equal(1, operation.Value);
            Assert.Contains(operation.Tags, tag => tag.Key == "result" && Equals(tag.Value, "failure"));
        });
        Assert.Contains(operations, operation => operation.Tags.Any(tag => tag.Key == "operation" && Equals(tag.Value, "mongodb_delta_sync")));
        Assert.Contains(operations, operation => operation.Tags.Any(tag => tag.Key == "operation" && Equals(tag.Value, "backup_app_users")));
        Assert.Equal(2, measurements.Count(item => item.Name == "mulletaflix.supabase.operation.duration" && item.Value >= 0));
        Assert.Equal([1d, -1d, 1d, -1d], measurements
            .Where(item => item.Name == "mulletaflix.supabase.active_operations")
            .Select(item => item.Value)
            .ToArray());
        Assert.All(measurements, item => Assert.DoesNotContain(item.Tags, tag =>
            tag.Key.Contains("url", StringComparison.OrdinalIgnoreCase)
            || tag.Key.Contains("key", StringComparison.OrdinalIgnoreCase)
            || tag.Key.Contains("path", StringComparison.OrdinalIgnoreCase)
            || tag.Key.Contains("user", StringComparison.OrdinalIgnoreCase)));
    }

    [Fact]
    public async Task UsersRestoreFailsWhenRelationalSourceIsNotConfigured()
    {
        using var service = new NebulaSupabaseSyncService(null!, NullLogger<NebulaSupabaseSyncService>.Instance);

        var result = await service.PerformUsersRestoreAsync("https://supabase.invalid", "sb_secret_test", cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.Contains("origem relacional", result.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task UsersBackupFailsWhenRemoteTableIsMissingInsteadOfReportingSuccess()
    {
        var options = new DbContextOptionsBuilder<UsersDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString("N"))
            .Options;
        var factory = new Mock<IDbContextFactory<UsersDbContext>>();
        factory.Setup(value => value.CreateDbContextAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new UsersDbContext(options, NullLogger<UsersDbContext>.Instance));
        var handler = new StaticResponseHandler(new HttpResponseMessage(HttpStatusCode.NotFound)
        {
            Content = new StringContent("{\"code\":\"PGRST205\",\"message\":\"table not found\"}")
        });
        using var service = new NebulaSupabaseSyncService(
            null!,
            NullLogger<NebulaSupabaseSyncService>.Instance,
            factory.Object,
            handler);

        var result = await service.PerformUsersBackupAsync("https://supabase.invalid", "sb_secret_test", cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.Contains("tabela mulletaflix_users não existe", result.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(1, handler.RequestCount);
        Assert.Equal(HttpMethod.Post, handler.LastMethod);
    }

    [Fact]
    public async Task FtpUserBackupFailsWhenSupabaseRejectsTheBatch()
    {
        var handler = new StaticResponseHandler(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
        {
            Content = new StringContent("temporary write failure")
        });
        using var service = new NebulaSupabaseSyncService(null!, NullLogger<NebulaSupabaseSyncService>.Instance, null, handler);
        var users = new[]
        {
            new BsonDocument { ["_id"] = "ftp-user", ["password_hash"] = "hash" }
        };

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.BackupNebulaUsersAsync("https://supabase.invalid", "sb_secret_test", users, TestContext.Current.CancellationToken));

        Assert.Contains("HTTP 503", exception.Message, StringComparison.Ordinal);
        Assert.Contains("temporary write failure", exception.Message, StringComparison.Ordinal);
        Assert.Equal(HttpMethod.Post, handler.LastMethod);
    }

    [Fact]
    public async Task FtpUserBackupReportsCountOnlyAfterSupabaseAcceptsTheBatch()
    {
        var handler = new StaticResponseHandler(new HttpResponseMessage(HttpStatusCode.Created));
        using var service = new NebulaSupabaseSyncService(null!, NullLogger<NebulaSupabaseSyncService>.Instance, null, handler);
        var users = new[]
        {
            new BsonDocument { ["_id"] = "ftp-user", ["password_hash"] = "hash" }
        };

        var count = await service.BackupNebulaUsersAsync("https://supabase.invalid", "sb_secret_test", users, TestContext.Current.CancellationToken);

        Assert.Equal(1, count);
        Assert.Equal(HttpMethod.Post, handler.LastMethod);
    }

    [Fact]
    public async Task GetLastRemoteFileTimestampAsync_ThrowsWhenSupabaseIsUnavailableInsteadOfTriggeringFullSync()
    {
        var handler = new SequenceResponseHandler(
            new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) { Content = new StringContent("temporary failure") },
            new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) { Content = new StringContent("temporary failure") },
            new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
            {
                Content = new StringContent("{\"code\":\"PGRST000\",\"message\":\"database connection string must remain private\"}")
            });
        using var service = new NebulaSupabaseSyncService(null!, NullLogger<NebulaSupabaseSyncService>.Instance, null, handler);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.GetLastRemoteFileTimestampAsync("https://supabase.invalid", "sb_secret_test", TestContext.Current.CancellationToken));

        Assert.Contains("HTTP 503", exception.Message, StringComparison.Ordinal);
        Assert.Contains("PGRST000", exception.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("database connection string", exception.Message, StringComparison.Ordinal);
        Assert.Equal(3, handler.Methods.Count);
        Assert.All(handler.Methods, method => Assert.Equal(HttpMethod.Get, method));
    }

    [Fact]
    public async Task GetLastRemoteFileTimestampAsync_OmitsErrorCodeWhenResponseBodyExceedsLimit()
    {
        var handler = new SequenceResponseHandler(
            new HttpResponseMessage(HttpStatusCode.InternalServerError) { Content = new StringContent("temporary failure") },
            new HttpResponseMessage(HttpStatusCode.InternalServerError) { Content = new StringContent("temporary failure") },
            new HttpResponseMessage(HttpStatusCode.InternalServerError)
            {
                Content = new StringContent($"{{\"code\":\"PGRSTX00\",\"message\":\"{new string('x', 5000)}\"}}")
            });
        using var service = new NebulaSupabaseSyncService(null!, NullLogger<NebulaSupabaseSyncService>.Instance, null, handler);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.GetLastRemoteFileTimestampAsync("https://supabase.invalid", "sb_secret_test", TestContext.Current.CancellationToken));

        Assert.Contains("HTTP 500", exception.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("PGRSTX00", exception.Message, StringComparison.Ordinal);
        Assert.Equal(3, handler.Methods.Count);
    }

    [Fact]
    public async Task GetLastRemoteFileTimestampAsync_OmitsErrorCodeWithControlCharacters()
    {
        var handler = new SequenceResponseHandler(
            new HttpResponseMessage(HttpStatusCode.InternalServerError) { Content = new StringContent("temporary failure") },
            new HttpResponseMessage(HttpStatusCode.InternalServerError) { Content = new StringContent("temporary failure") },
            new HttpResponseMessage(HttpStatusCode.InternalServerError)
            {
                Content = new StringContent("{\"code\":\"PGRST\\r\\nINJECT\",\"message\":\"private detail\"}")
            });
        using var service = new NebulaSupabaseSyncService(null!, NullLogger<NebulaSupabaseSyncService>.Instance, null, handler);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.GetLastRemoteFileTimestampAsync("https://supabase.invalid", "sb_secret_test", TestContext.Current.CancellationToken));

        Assert.Contains("HTTP 500", exception.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("INJECT", exception.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("private detail", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task GetLastRemoteFileTimestampAsync_RetriesTransientServerErrorThenReturnsTimestamp()
    {
        var expected = new DateTime(2026, 10, 18, 12, 30, 0, DateTimeKind.Utc);
        var handler = new SequenceResponseHandler(
            new HttpResponseMessage(HttpStatusCode.InternalServerError) { Content = new StringContent("temporary failure") },
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("[{\"id\":\"file-1\"}]")
            },
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent($"[{{\"created_at\":\"{expected.AddHours(1):O}\",\"total_files\":100,\"details\":\"sync_started_at_utc={expected:O}; completed\"}}]")
            });
        using var service = new NebulaSupabaseSyncService(null!, NullLogger<NebulaSupabaseSyncService>.Instance, null, handler);

        var timestamp = await service.GetLastRemoteFileTimestampAsync("https://supabase.invalid", "sb_secret_test", TestContext.Current.CancellationToken);

        Assert.Equal(expected, timestamp);
        Assert.Equal(new[] { HttpMethod.Get, HttpMethod.Get, HttpMethod.Get }, handler.Methods);
        Assert.Contains("select=id&limit=1", handler.RequestUris[1], StringComparison.Ordinal);
        Assert.DoesNotContain("order=updated_at", handler.RequestUris[1], StringComparison.Ordinal);
        Assert.Contains("status=eq.success", handler.RequestUris[2], StringComparison.Ordinal);
        Assert.Contains("backup_type=in.(mongo_delta_sync_v2,mongo_full_sync_v2)", handler.RequestUris[2], StringComparison.Ordinal);
    }

    [Fact]
    public async Task GetLastRemoteFileTimestampAsync_HonorsRetryAfterForCursorAndBackupHistory()
    {
        var expected = new DateTime(2026, 10, 18, 12, 30, 0, DateTimeKind.Utc);
        var cursorLimited = new HttpResponseMessage(HttpStatusCode.TooManyRequests) { Content = new StringContent("rate limited") };
        cursorLimited.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(1));
        var historyUnavailable = new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) { Content = new StringContent("temporary failure") };
        historyUnavailable.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(1));
        var handler = new SequenceResponseHandler(
            cursorLimited,
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("[{\"id\":\"file-1\"}]")
            },
            historyUnavailable,
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent($"[{{\"created_at\":\"{expected.AddHours(1):O}\",\"total_files\":100,\"details\":\"sync_started_at_utc={expected:O}; completed\"}}]")
            });
        using var service = new NebulaSupabaseSyncService(null!, NullLogger<NebulaSupabaseSyncService>.Instance, null, handler);

        var timestamp = await service.GetLastRemoteFileTimestampAsync("https://supabase.invalid", "sb_secret_test", TestContext.Current.CancellationToken);

        Assert.Equal(expected, timestamp);
        Assert.Equal(4, handler.RequestedAtUtc.Count);
        Assert.True(handler.RequestedAtUtc[1] - handler.RequestedAtUtc[0] >= TimeSpan.FromMilliseconds(800));
        Assert.True(handler.RequestedAtUtc[3] - handler.RequestedAtUtc[2] >= TimeSpan.FromMilliseconds(800));
    }

    [Fact]
    public void GetSupabaseRetryDelay_UsesFallbackForInvalidRetryAfterAndCapsLongDelays()
    {
        var withoutHeader = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
        var pastDate = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
        pastDate.Headers.RetryAfter = new RetryConditionHeaderValue(DateTimeOffset.UtcNow.AddMinutes(-1));
        var excessive = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
        excessive.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromMinutes(2));

        Assert.Equal(TimeSpan.FromMilliseconds(500), NebulaSupabaseSyncService.GetSupabaseRetryDelay(withoutHeader, 2));
        Assert.Equal(TimeSpan.FromMilliseconds(250), NebulaSupabaseSyncService.GetSupabaseRetryDelay(pastDate, 1));
        Assert.Equal(TimeSpan.FromSeconds(60), NebulaSupabaseSyncService.GetSupabaseRetryDelay(excessive, 1));
    }

    [Fact]
    public async Task GetLastRemoteFileTimestampAsync_DoesNotRetryUnauthorizedResponse()
    {
        var handler = new SequenceResponseHandler(
            new HttpResponseMessage(HttpStatusCode.Unauthorized) { Content = new StringContent("unauthorized") },
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("[{\"id\":\"file-1\"}]")
            });
        using var service = new NebulaSupabaseSyncService(null!, NullLogger<NebulaSupabaseSyncService>.Instance, null, handler);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.GetLastRemoteFileTimestampAsync("https://supabase.invalid", "sb_secret_test", TestContext.Current.CancellationToken));

        Assert.Contains("HTTP 401", exception.Message, StringComparison.Ordinal);
        Assert.Equal(new[] { HttpMethod.Get }, handler.Methods);
    }

    [Fact]
    public async Task GetLastRemoteFileTimestampAsync_UsesLastSuccessfulBackupCheckpointInsteadOfPartialFileTimestamp()
    {
        var checkpoint = new DateTime(2026, 10, 8, 22, 0, 0, DateTimeKind.Utc);
        var handler = new SequenceResponseHandler(
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("[{\"id\":\"file-1\"}]")
            },
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent($"[{{\"created_at\":\"{checkpoint.AddHours(1):O}\",\"total_files\":100,\"details\":\"sync_started_at_utc={checkpoint:O}; completed\"}}]")
            });
        using var service = new NebulaSupabaseSyncService(null!, NullLogger<NebulaSupabaseSyncService>.Instance, null, handler);

        var timestamp = await service.GetLastRemoteFileTimestampAsync("https://supabase.invalid", "sb_secret_test", TestContext.Current.CancellationToken);

        Assert.Equal(checkpoint, timestamp);
        Assert.Contains("select=id&limit=1", handler.RequestUris[0], StringComparison.Ordinal);
        Assert.DoesNotContain("order=updated_at", handler.RequestUris[0], StringComparison.Ordinal);
        Assert.Contains("select=created_at,total_files,details", handler.RequestUris[1], StringComparison.Ordinal);
        Assert.Contains("status=eq.success", handler.RequestUris[1], StringComparison.Ordinal);
        Assert.Contains("backup_type=in.(mongo_delta_sync_v2,mongo_full_sync_v2)", handler.RequestUris[1], StringComparison.Ordinal);
    }

    [Fact]
    public async Task GetLastRemoteFileTimestampAsync_UsesFullSyncWhenCatalogHasNoVersionedSuccessCheckpoint()
    {
        var handler = new SequenceResponseHandler(
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("[{\"id\":\"file-1\"}]")
            },
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[]") });
        using var service = new NebulaSupabaseSyncService(null!, NullLogger<NebulaSupabaseSyncService>.Instance, null, handler);

        var timestamp = await service.GetLastRemoteFileTimestampAsync("https://supabase.invalid", "sb_secret_test", TestContext.Current.CancellationToken);

        Assert.Null(timestamp);
        Assert.Equal(2, handler.Methods.Count);
    }

    [Theory]
    [InlineData("legacy record")]
    [InlineData("sync_started_at_utc=2026-10-08T22:00:00; legacy")]
    [InlineData("sync_started_at_utc=2026-10-08T22:00:00+03:00; legacy")]
    [InlineData("sync_started_at_utc=not-a-timestamp; legacy")]
    public async Task GetLastRemoteFileTimestampAsync_UsesFullSyncWhenCheckpointCursorMetadataIsInvalid(string details)
    {
        var handler = new SequenceResponseHandler(
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("[{\"id\":\"file-1\"}]")
            },
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent($"[{{\"created_at\":\"2026-10-08T22:00:00Z\",\"total_files\":100,\"details\":\"{details}\"}}]")
            });
        using var service = new NebulaSupabaseSyncService(null!, NullLogger<NebulaSupabaseSyncService>.Instance, null, handler);

        var timestamp = await service.GetLastRemoteFileTimestampAsync("https://supabase.invalid", "sb_secret_test", TestContext.Current.CancellationToken);

        Assert.Null(timestamp);
        Assert.Contains("status=eq.success", handler.RequestUris[1], StringComparison.Ordinal);
        Assert.Contains("backup_type=in.(mongo_delta_sync_v2,mongo_full_sync_v2)", handler.RequestUris[1], StringComparison.Ordinal);
    }

    [Fact]
    public async Task GetSupabaseFileCountAsync_UsesExactContentRangeCount()
    {
        var response = new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(string.Empty)
        };
        response.Content.Headers.ContentRange = new ContentRangeHeaderValue(136136);
        using var service = new NebulaSupabaseSyncService(
            null!,
            NullLogger<NebulaSupabaseSyncService>.Instance,
            null,
            new StaticResponseHandler(response));

        var count = await service.GetSupabaseFileCountAsync("https://supabase.invalid", "sb_secret_test", TestContext.Current.CancellationToken);

        Assert.Equal(136136, count);
    }

    [Fact]
    public async Task GetSupabaseFileCountAsync_ReturnsUnknownWhenExactCountHeaderIsMissing()
    {
        using var service = new NebulaSupabaseSyncService(
            null!,
            NullLogger<NebulaSupabaseSyncService>.Instance,
            null,
            new StaticResponseHandler(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(string.Empty)
            }));

        var count = await service.GetSupabaseFileCountAsync("https://supabase.invalid", "sb_secret_test", TestContext.Current.CancellationToken);

        Assert.Equal(-1, count);
    }

    [Fact]
    public async Task GetSupabaseFileCountAsync_FallsBackToGetWhenHeadDoesNotExposeExactCount()
    {
        var fallbackResponse = new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("[]")
        };
        fallbackResponse.Content.Headers.ContentRange = new ContentRangeHeaderValue(42);
        var handler = new SequenceResponseHandler(
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(string.Empty) },
            fallbackResponse);
        using var service = new NebulaSupabaseSyncService(
            null!,
            NullLogger<NebulaSupabaseSyncService>.Instance,
            null,
            handler);

        var count = await service.GetSupabaseFileCountAsync("https://supabase.invalid", "sb_secret_test", TestContext.Current.CancellationToken);

        Assert.Equal(42, count);
        Assert.Equal([HttpMethod.Head, HttpMethod.Get], handler.Methods);
        Assert.All(handler.RequestUris, uri => Assert.Contains("select=id", uri, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("sync-node")]
    [InlineData("get-bot-tokens")]
    [InlineData("get-file-count")]
    public async Task SupabaseHttpHelpers_PropagateCallerCancellation(string operation)
    {
        using var service = new NebulaSupabaseSyncService(
            null!,
            NullLogger<NebulaSupabaseSyncService>.Instance,
            null,
            new CancellationAwareHandler());
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        Func<Task> action = operation switch
        {
            "sync-node" => async () => _ = await service.SyncSingleNodeAsync(
                "https://supabase.invalid",
                "sb_secret_test",
                new BsonDocument { ["_id"] = ObjectId.GenerateNewId(), ["name"] = "media.mkv" },
                cancellation.Token),
            "get-bot-tokens" => async () => _ = await service.GetBotTokensAsync(
                "https://supabase.invalid",
                "sb_secret_test",
                "bot_tokens",
                cancellation.Token),
            "get-file-count" => async () => _ = await service.GetSupabaseFileCountAsync(
                "https://supabase.invalid",
                "sb_secret_test",
                cancellation.Token),
            _ => throw new ArgumentOutOfRangeException(nameof(operation), operation, "Unknown Supabase operation.")
        };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(action);
    }

    [Fact]
    public async Task GetLastRemoteFileTimestampAsync_UsesFullSyncWhenCatalogIsEmptyButHistoryHadFiles()
    {
        var checkpoint = new DateTime(2026, 10, 8, 20, 0, 0, DateTimeKind.Utc);
        var handler = new SequenceResponseHandler(
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[]") },
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent($"[{{\"created_at\":\"{checkpoint:O}\",\"total_files\":100}}]")
            });
        using var service = new NebulaSupabaseSyncService(null!, NullLogger<NebulaSupabaseSyncService>.Instance, null, handler);

        var watermark = await service.GetLastRemoteFileTimestampAsync("https://supabase.invalid", "sb_secret_test", TestContext.Current.CancellationToken);

        Assert.Null(watermark);
        Assert.Equal(new[] { HttpMethod.Get, HttpMethod.Get }, handler.Methods);
    }

    [Fact]
    public async Task GetLastRemoteFileTimestampAsync_UsesFullSyncWhenCatalogIsEmptyAndHistoryHadZeroFiles()
    {
        var checkpoint = new DateTime(2026, 10, 8, 20, 0, 0, DateTimeKind.Utc);
        var handler = new SequenceResponseHandler(
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[]") },
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent($"[{{\"created_at\":\"{checkpoint:O}\",\"total_files\":0}}]")
            });
        using var service = new NebulaSupabaseSyncService(null!, NullLogger<NebulaSupabaseSyncService>.Instance, null, handler);

        var watermark = await service.GetLastRemoteFileTimestampAsync("https://supabase.invalid", "sb_secret_test", TestContext.Current.CancellationToken);

        Assert.Null(watermark);
        Assert.Equal(new[] { HttpMethod.Get, HttpMethod.Get }, handler.Methods);
    }

    [Fact]
    public async Task GetLastRemoteFileTimestampAsync_AllowsFullSyncOnlyWhenBothRemoteTablesAreInitiallyEmpty()
    {
        var handler = new SequenceResponseHandler(
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[]") },
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[]") });
        using var service = new NebulaSupabaseSyncService(null!, NullLogger<NebulaSupabaseSyncService>.Instance, null, handler);

        var watermark = await service.GetLastRemoteFileTimestampAsync("https://supabase.invalid", "sb_secret_test", TestContext.Current.CancellationToken);

        Assert.Null(watermark);
        Assert.Equal(2, handler.Methods.Count);
    }

    [Fact]
    public async Task GetLastRemoteFileTimestampAsync_DoesNotFallbackToFullSyncWhenEmptyCatalogHistoryCannotBeRead()
    {
        var handler = new SequenceResponseHandler(
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[]") },
            new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
            {
                Content = new StringContent("{\"code\":\"PGRST000\",\"message\":\"database connection string must remain private\"}")
            });
        using var service = new NebulaSupabaseSyncService(null!, NullLogger<NebulaSupabaseSyncService>.Instance, null, handler);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.GetLastRemoteFileTimestampAsync("https://supabase.invalid", "sb_secret_test", TestContext.Current.CancellationToken));

        Assert.Contains("HTTP 503", exception.Message, StringComparison.Ordinal);
        Assert.Contains("PGRST000", exception.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("database connection string", exception.Message, StringComparison.Ordinal);
        Assert.Equal(2, handler.Methods.Count);
    }

    [Fact]
    public void ConvertBsonDocToSupabaseRecord_IncludesFreshUpdatedAtForDeltaWatermark()
    {
        var sourceUpdatedAt = new DateTime(2026, 10, 8, 10, 0, 0, DateTimeKind.Utc);
        var beforeSync = DateTime.UtcNow.AddSeconds(-1);
        var converter = typeof(NebulaSupabaseSyncService).GetMethod(
            "ConvertBsonDocToSupabaseRecord",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
        var document = new BsonDocument
        {
            ["_id"] = ObjectId.GenerateNewId(),
            ["name"] = "episode.mkv",
            ["status"] = "completed",
            ["modified_at"] = new DateTimeOffset(sourceUpdatedAt).ToUnixTimeSeconds(),
            ["parts"] = new BsonArray
            {
                new BsonDocument("tg_file_id", "file-id")
            }
        };
        var record = converter!.Invoke(null, [document])!;
        var updatedAt = (DateTime)record.GetType().GetProperty("UpdatedAt")!.GetValue(record)!;

        Assert.True(updatedAt > sourceUpdatedAt, "O cursor deve representar a sincronização, não a data antiga da mídia.");
        Assert.InRange(updatedAt, beforeSync, DateTime.UtcNow.AddSeconds(1));
    }

    [Fact]
    public void DeltaSync_StartsWithSafetyOverlapBeforeRemoteWatermark()
    {
        var watermark = new DateTime(2026, 10, 8, 20, 30, 0, DateTimeKind.Utc);

        Assert.Equal(watermark.AddMinutes(-15), NebulaMongoContext.GetSyncDeltaStartUtc(watermark));
    }

    [Fact]
    public async Task BackupHistoryFailsWhenSupabaseRejectsTheRecord()
    {
        var handler = new StaticResponseHandler(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
        {
            Content = new StringContent("history write unavailable")
        });
        using var service = new NebulaSupabaseSyncService(null!, NullLogger<NebulaSupabaseSyncService>.Instance, null, handler);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.RecordBackupHistoryAsync("https://supabase.invalid", "sb_secret_test", new { status = "success" }, TestContext.Current.CancellationToken));

        Assert.Contains("HTTP 503", exception.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("history write unavailable", exception.Message, StringComparison.Ordinal);
        Assert.Equal(1, handler.RequestCount);
        Assert.Equal(HttpMethod.Post, handler.LastMethod);
    }

    [Fact]
    public async Task BackupHistoryAcceptsSuccessfulSupabaseResponse()
    {
        var handler = new StaticResponseHandler(new HttpResponseMessage(HttpStatusCode.Created));
        using var service = new NebulaSupabaseSyncService(null!, NullLogger<NebulaSupabaseSyncService>.Instance, null, handler);

        await service.RecordBackupHistoryAsync("https://supabase.invalid", "sb_secret_test", new { status = "success" }, TestContext.Current.CancellationToken);

        Assert.Equal(1, handler.RequestCount);
        Assert.Equal(HttpMethod.Post, handler.LastMethod);
    }

    [Fact]
    public async Task UsersRestoreFailsWhenRemoteReadIsRejectedInsteadOfReportingSuccess()
    {
        var options = new DbContextOptionsBuilder<UsersDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString("N"))
            .Options;
        var factory = new Mock<IDbContextFactory<UsersDbContext>>();
        factory.Setup(value => value.CreateDbContextAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new UsersDbContext(options, NullLogger<UsersDbContext>.Instance));
        var handler = new StaticResponseHandler(new HttpResponseMessage(HttpStatusCode.NotFound)
        {
            Content = new StringContent("{\"code\":\"PGRST205\",\"message\":\"table not found\"}")
        });
        using var service = new NebulaSupabaseSyncService(
            null!,
            NullLogger<NebulaSupabaseSyncService>.Instance,
            factory.Object,
            handler);

        var result = await service.PerformUsersRestoreAsync("https://supabase.invalid", "sb_secret_test", cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.Contains("HTTP 404", result.Message, StringComparison.Ordinal);
        Assert.Equal(1, handler.RequestCount);
        Assert.Equal(HttpMethod.Get, handler.LastMethod);
    }

    [Fact]
    public async Task UsersRestoreWritesAndQueriesRecordsInAnIsolatedDatabase()
    {
        var options = new DbContextOptionsBuilder<UsersDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString("N"))
            .Options;
        var factory = CreateUsersContextFactory(options);
        var restoredId = Guid.NewGuid();
        var handler = new SequenceResponseHandler(
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent($"[{{\"id\":\"{restoredId}\",\"username\":\"restored-user\",\"normalized_username\":\"RESTORED-USER\",\"password\":\"hash-value\",\"authentication_provider_id\":\"default\",\"password_reset_provider_id\":\"default\",\"permissions\":[],\"license\":null}}]")
            },
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[]") });
        using var service = new NebulaSupabaseSyncService(
            null!,
            NullLogger<NebulaSupabaseSyncService>.Instance,
            factory,
            handler);

        var result = await service.PerformUsersRestoreAsync("https://supabase.invalid", "sb_secret_test", cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(result.Success, result.Message);
        Assert.Equal(1, result.UsersRestored);
        Assert.True(double.IsFinite(result.ElapsedSeconds));
        _output.WriteLine(
            "Restore com fixture HTTP/EF InMemory: restoredUsers={0}; restoredFiles={1}; elapsedSeconds={2:F3}",
            result.UsersRestored,
            result.FilesRestored,
            result.ElapsedSeconds);
        await using var verificationDb = new UsersDbContext(options, NullLogger<UsersDbContext>.Instance);
        var restoredUser = await verificationDb.Users.SingleAsync(user => user.Id == restoredId, TestContext.Current.CancellationToken);
        Assert.Equal("restored-user", restoredUser.Username);
        Assert.Equal("RESTORED-USER", restoredUser.NormalizedUsername);
        Assert.Equal("hash-value", restoredUser.Password);
        Assert.Equal(2, handler.Methods.Count);
        Assert.All(handler.Methods, method => Assert.Equal(HttpMethod.Get, method));
    }

    [Fact]
    public async Task Restore_WritesAndQueriesApplicationUserFromIsolatedSupabaseFixture()
    {
        var options = new DbContextOptionsBuilder<UsersDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString("N"))
            .Options;
        var factory = CreateUsersContextFactory(options);
        var restoredId = Guid.NewGuid();
        var handler = new SequenceResponseHandler(
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[]") },
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[]") },
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    $"[{{\"id\":\"{restoredId:D}\",\"username\":\"full-restore-user\",\"normalized_username\":\"FULL-RESTORE-USER\",\"password\":\"fixture-hash\",\"phone_number\":\"5550100\",\"must_update_password\":true,\"authentication_provider_id\":\"default\",\"password_reset_provider_id\":\"default\",\"enable_local_password\":true,\"enable_user_preference_access\":true,\"permissions\":[],\"license\":null}}]")
            },
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[]") },
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[]") },
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[]") });
        using var service = new NebulaSupabaseSyncService(
            null!,
            NullLogger<NebulaSupabaseSyncService>.Instance,
            factory,
            handler);

        var result = await service.PerformRestoreAsync(
            "https://supabase.invalid",
            "sb_secret_test",
            progressAction: null,
            forceFullRestore: false,
            TestContext.Current.CancellationToken);

        Assert.True(result.Success, result.Message);
        Assert.Equal(1, result.UsersRestored);
        Assert.Equal(0, result.FilesRestored);
        Assert.True(double.IsFinite(result.ElapsedSeconds));
        _output.WriteLine(
            "Restore com fixture HTTP/EF InMemory: restoredUsers={0}; restoredFiles={1}; elapsedSeconds={2:F3}",
            result.UsersRestored,
            result.FilesRestored,
            result.ElapsedSeconds);
        Assert.NotNull(service.LastSuccessfulRestoreTime);
        Assert.Equal([HttpMethod.Get, HttpMethod.Get, HttpMethod.Get, HttpMethod.Get, HttpMethod.Get, HttpMethod.Get], handler.Methods);

        await using var verificationDb = new UsersDbContext(options, NullLogger<UsersDbContext>.Instance);
        var restoredUser = await verificationDb.Users.SingleAsync(
            user => user.Id == restoredId,
            TestContext.Current.CancellationToken);
        Assert.Equal("full-restore-user", restoredUser.Username);
        Assert.Equal("FULL-RESTORE-USER", restoredUser.NormalizedUsername);
        Assert.Equal("fixture-hash", restoredUser.Password);
        Assert.Equal("5550100", restoredUser.PhoneNumber);
        Assert.True(restoredUser.MustUpdatePassword);
        Assert.True(restoredUser.EnableLocalPassword);
        Assert.True(restoredUser.EnableUserPreferenceAccess);
    }

    [Fact]
    public async Task MongoRestoreFailsWhenFtpUserReadIsRejected()
    {
        var handler = new SequenceResponseHandler(
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[]") },
            new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
            {
                Content = new StringContent("FTP user table unavailable")
            });
        using var service = new NebulaSupabaseSyncService(
            null!,
            NullLogger<NebulaSupabaseSyncService>.Instance,
            CreateUsersContextFactory(new DbContextOptionsBuilder<UsersDbContext>()
                .UseInMemoryDatabase(Guid.NewGuid().ToString("N"))
                .Options),
            handler);

        var result = await service.PerformRestoreAsync("https://supabase.invalid", "sb_secret_test", cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.Contains("restauração de usuários FTP", result.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("HTTP 503", result.Message, StringComparison.Ordinal);
        Assert.Equal(new[] { HttpMethod.Get, HttpMethod.Get }, handler.Methods);
    }

    [Fact]
    public async Task MongoFullRestoreFailsClosedWithoutCallingSupabase()
    {
        var handler = new StaticResponseHandler(new HttpResponseMessage(HttpStatusCode.OK));
        using var service = new NebulaSupabaseSyncService(
            null!,
            NullLogger<NebulaSupabaseSyncService>.Instance,
            usersDbProvider: null!,
            handler);

        var result = await service.PerformRestoreAsync(
            "https://supabase.invalid",
            "sb_secret_test",
            progressAction: null,
            forceFullRestore: true,
            TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.Contains("restauração completa não está disponível", result.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("nenhuma alteração foi feita", result.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, handler.RequestCount);
        Assert.Null(service.LastSuccessfulRestoreTime);
    }

    [Fact]
    public async Task MongoRestoreFailsWhenCatalogHasRowsButMongoContextIsUnavailable()
    {
        var handler = new StaticResponseHandler(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(
                "[{\"id\":\"restore-file\",\"name\":\"title.mkv\",\"parent\":null,\"size\":10,\"status\":\"completed\",\"parts\":[],\"doc_data\":{\"_id\":\"restore-file\"}}]")
        });
        using var service = new NebulaSupabaseSyncService(
            null!,
            NullLogger<NebulaSupabaseSyncService>.Instance,
            CreateUsersContextFactory(new DbContextOptionsBuilder<UsersDbContext>()
                .UseInMemoryDatabase(Guid.NewGuid().ToString("N"))
                .Options),
            handler);

        var result = await service.PerformRestoreAsync(
            "https://supabase.invalid",
            "sb_secret_test",
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.Contains("MongoDB não está disponível", result.Message, StringComparison.Ordinal);
        Assert.Null(result.FilesRestored);
        Assert.Null(result.UsersRestored);
        Assert.Null(result.FtpUsersRestored);
        Assert.Null(result.AppUsersRestored);
        Assert.Null(service.LastSuccessfulRestoreTime);
        Assert.Equal(1, handler.RequestCount);
    }

    [Fact]
    public async Task MongoRestoreFailsWhenBotTokenReadIsRejected()
    {
        var options = new DbContextOptionsBuilder<UsersDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString("N"))
            .Options;
        var handler = new SequenceResponseHandler(
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[]") },
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[]") },
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[]") },
            new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
            {
                Content = new StringContent("bot token table unavailable")
            });
        using var service = new NebulaSupabaseSyncService(
            null!,
            NullLogger<NebulaSupabaseSyncService>.Instance,
            CreateUsersContextFactory(options),
            handler);

        var result = await service.PerformRestoreAsync("https://supabase.invalid", "sb_secret_test", cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.Contains("restauração de tokens de bot", result.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("HTTP 503", result.Message, StringComparison.Ordinal);
        Assert.Equal(new[] { HttpMethod.Get, HttpMethod.Get, HttpMethod.Get, HttpMethod.Get }, handler.Methods);
    }

    [Fact]
    public async Task MongoRestoreFailsWhenFtpUserResponseIsNotAJsonArray()
    {
        var handler = new SequenceResponseHandler(
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[]") },
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{\"unexpected\":true}")
            });
        using var service = new NebulaSupabaseSyncService(
            null!,
            NullLogger<NebulaSupabaseSyncService>.Instance,
            CreateUsersContextFactory(new DbContextOptionsBuilder<UsersDbContext>()
                .UseInMemoryDatabase(Guid.NewGuid().ToString("N"))
                .Options),
            handler);

        var result = await service.PerformRestoreAsync("https://supabase.invalid", "sb_secret_test", cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.Contains("não é uma lista JSON", result.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, result.FilesRestored);
        Assert.Null(result.UsersRestored);
        Assert.Null(result.FtpUsersRestored);
        Assert.Null(result.AppUsersRestored);
        Assert.Null(service.LastSuccessfulRestoreTime);
        Assert.Equal(new[] { HttpMethod.Get, HttpMethod.Get }, handler.Methods);
    }

    [Fact]
    public async Task MongoRestoreRetainsFtpUserCountWhenApplicationUserPhaseFails()
    {
        var handler = new SequenceResponseHandler(
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[]") },
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[]") },
            new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) { Content = new StringContent("application users unavailable") });
        using var service = new NebulaSupabaseSyncService(
            null!,
            NullLogger<NebulaSupabaseSyncService>.Instance,
            CreateUsersContextFactory(new DbContextOptionsBuilder<UsersDbContext>()
                .UseInMemoryDatabase(Guid.NewGuid().ToString("N"))
                .Options),
            handler);

        var result = await service.PerformRestoreAsync("https://supabase.invalid", "sb_secret_test", cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.Equal(0, result.FilesRestored);
        Assert.Equal(0, result.FtpUsersRestored);
        Assert.Null(result.AppUsersRestored);
        Assert.Equal(0, result.UsersRestored);
    }

    [Fact]
    public async Task MongoRestoreFailsWhenBotTokenResponseIsNotAJsonArray()
    {
        var handler = new SequenceResponseHandler(
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[]") },
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[]") },
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[]") },
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"unexpected\":true}") });
        using var service = new NebulaSupabaseSyncService(
            null!,
            NullLogger<NebulaSupabaseSyncService>.Instance,
            CreateUsersContextFactory(new DbContextOptionsBuilder<UsersDbContext>()
                .UseInMemoryDatabase(Guid.NewGuid().ToString("N"))
                .Options),
            handler);

        var result = await service.PerformRestoreAsync("https://supabase.invalid", "sb_secret_test", cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.Contains("não é uma lista JSON", result.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, result.FilesRestored);
        Assert.Equal(0, result.UsersRestored);
        Assert.Equal(0, result.FtpUsersRestored);
        Assert.Equal(0, result.AppUsersRestored);
        Assert.Null(service.LastSuccessfulRestoreTime);
        Assert.Equal(new[] { HttpMethod.Get, HttpMethod.Get, HttpMethod.Get, HttpMethod.Get }, handler.Methods);
    }

    [Fact]
    public async Task MongoRestoreSucceedsWhenRemoteUserAndTokenTablesAreEmpty()
    {
        var options = new DbContextOptionsBuilder<UsersDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString("N"))
            .Options;
        var handler = new SequenceResponseHandler(
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[]") },
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[]") },
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[]") },
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[]") },
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[]") });
        using var service = new NebulaSupabaseSyncService(
            null!,
            NullLogger<NebulaSupabaseSyncService>.Instance,
            CreateUsersContextFactory(options),
            handler);

        var result = await service.PerformRestoreAsync("https://supabase.invalid", "sb_secret_test", TestContext.Current.CancellationToken);

        Assert.True(result.Success, result.Message);
        Assert.Equal(0, result.UsersRestored);
        Assert.Equal(0, result.FtpUsersRestored);
        Assert.Equal(0, result.AppUsersRestored);
        Assert.Equal(new[] { HttpMethod.Get, HttpMethod.Get, HttpMethod.Get, HttpMethod.Get, HttpMethod.Get }, handler.Methods);
    }

    [Fact]
    public async Task UsersBackupFailsWhenRemoteUserDeletionReadIsRejected()
    {
        var options = new DbContextOptionsBuilder<UsersDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString("N"))
            .Options;
        await using (var seed = new UsersDbContext(options, NullLogger<UsersDbContext>.Instance))
        {
            seed.Users.Add(new User("local-user", "default", "default"));
            await seed.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        var factory = CreateUsersContextFactory(options);
        var handler = new SequenceResponseHandler(
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[]") },
            new HttpResponseMessage(HttpStatusCode.OK),
            new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
            {
                Content = new StringContent("temporarily unavailable")
            });
        using var service = new NebulaSupabaseSyncService(
            null!,
            NullLogger<NebulaSupabaseSyncService>.Instance,
            factory,
            handler);

        var result = await service.PerformUsersBackupAsync("https://supabase.invalid", "sb_secret_test", cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.Contains("listar usuários MulletaFlix", result.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(new[] { HttpMethod.Get, HttpMethod.Post, HttpMethod.Get }, handler.Methods);
    }

    [Fact]
    public async Task UsersBackupFailsWhenRemoteUserDeletionIsRejected()
    {
        var options = new DbContextOptionsBuilder<UsersDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString("N"))
            .Options;
        await using (var seed = new UsersDbContext(options, NullLogger<UsersDbContext>.Instance))
        {
            seed.Users.Add(new User("local-user", "default", "default"));
            await seed.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        var factory = CreateUsersContextFactory(options);
        var staleRemoteId = Guid.NewGuid();
        var handler = new SequenceResponseHandler(
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[]") },
            new HttpResponseMessage(HttpStatusCode.OK),
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent($"[{{\"id\":\"{staleRemoteId}\"}}]")
            },
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[]") },
            new HttpResponseMessage(HttpStatusCode.Forbidden)
            {
                Content = new StringContent("delete forbidden")
            });
        using var service = new NebulaSupabaseSyncService(
            null!,
            NullLogger<NebulaSupabaseSyncService>.Instance,
            factory,
            handler);

        var result = await service.PerformUsersBackupAsync("https://supabase.invalid", "sb_secret_test", cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.Contains("remover registro antigo", result.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("HTTP 403", result.Message, StringComparison.Ordinal);
        Assert.Equal(new[] { HttpMethod.Get, HttpMethod.Post, HttpMethod.Get, HttpMethod.Get, HttpMethod.Delete }, handler.Methods);
    }

    [Fact]
    public async Task BackupNebulaBotTokensAsync_SendsTokensWithIndexAndEnabledFlagToSupabase()
    {
        var handler = new StaticResponseHandler(new HttpResponseMessage(HttpStatusCode.OK));
        using var service = new NebulaSupabaseSyncService(
            null!,
            NullLogger<NebulaSupabaseSyncService>.Instance,
            usersDbProvider: null!,
            handler);

        var tokenDocs = new List<BsonDocument>
        {
            new() { { "index", 1 }, { "token", "bot-token-one" }, { "enabled", true } },
            new() { { "index", 2 }, { "token", "bot-token-two" }, { "enabled", false } }
        };

        var synced = await service.BackupNebulaBotTokensAsync(
            "https://supabase.invalid",
            "sb_secret_test",
            tokenDocs,
            TestContext.Current.CancellationToken);

        Assert.Equal(2, synced);
        Assert.Equal(1, handler.RequestCount);
        Assert.Equal(HttpMethod.Post, handler.LastMethod);
        Assert.Contains("/rest/v1/nebula_bot_tokens?on_conflict=index", handler.LastUri, StringComparison.Ordinal);
        Assert.Equal("resolution=merge-duplicates,return=minimal", handler.LastHeaders["Prefer"]);
        var body = handler.LastRequestBody!;
        Assert.Contains("\"index\":1", body, StringComparison.Ordinal);
        Assert.Contains("\"token\":\"bot-token-one\"", body, StringComparison.Ordinal);
        Assert.Contains("\"enabled\":true", body, StringComparison.Ordinal);
        Assert.Contains("\"index\":2", body, StringComparison.Ordinal);
        Assert.Contains("\"token\":\"bot-token-two\"", body, StringComparison.Ordinal);
        Assert.Contains("\"enabled\":false", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task BackupNebulaBotTokensAsync_AcceptsLegacyBotTokenFieldAndFallsBackToPositionalIndex()
    {
        var handler = new StaticResponseHandler(new HttpResponseMessage(HttpStatusCode.OK));
        using var service = new NebulaSupabaseSyncService(
            null!,
            NullLogger<NebulaSupabaseSyncService>.Instance,
            usersDbProvider: null!,
            handler);

        var tokenDocs = new List<BsonDocument>
        {
            new() { { "bot_token", "legacy-token" } },
            new() { { "token", "   " } },
            new() { { "index", 5 }, { "token", "real-token" } }
        };

        var synced = await service.BackupNebulaBotTokensAsync(
            "https://supabase.invalid",
            "sb_secret_test",
            tokenDocs,
            TestContext.Current.CancellationToken);

        Assert.Equal(2, synced);
        var body = handler.LastRequestBody!;
        Assert.Contains("\"token\":\"legacy-token\"", body, StringComparison.Ordinal);
        Assert.Contains("\"index\":1", body, StringComparison.Ordinal);
        Assert.Contains("\"token\":\"real-token\"", body, StringComparison.Ordinal);
        Assert.Contains("\"index\":5", body, StringComparison.Ordinal);
        Assert.DoesNotContain("\"token\":\"   \"", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task BackupNebulaBotTokensAsync_ReturnsZeroWithoutHttpCallWhenNoTokensExist()
    {
        var handler = new StaticResponseHandler(new HttpResponseMessage(HttpStatusCode.OK));
        using var service = new NebulaSupabaseSyncService(
            null!,
            NullLogger<NebulaSupabaseSyncService>.Instance,
            usersDbProvider: null!,
            handler);

        var synced = await service.BackupNebulaBotTokensAsync(
            "https://supabase.invalid",
            "sb_secret_test",
            [],
            TestContext.Current.CancellationToken);

        Assert.Equal(0, synced);
        Assert.Equal(0, handler.RequestCount);
    }

    [Fact]
    public async Task BackupNebulaBotTokensAsync_ThrowsWhenRemoteTableRejectsTheBatch()
    {
        // Forbidden is not retried by SendSupabaseBatchWithRetryAsync (only 429/5xx are),
        // so a single StaticResponseHandler response can be reused safely here.
        var handler = new StaticResponseHandler(new HttpResponseMessage(HttpStatusCode.Forbidden)
        {
            Content = new StringContent("nebula_bot_tokens unavailable")
        });
        using var service = new NebulaSupabaseSyncService(
            null!,
            NullLogger<NebulaSupabaseSyncService>.Instance,
            usersDbProvider: null!,
            handler);

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.BackupNebulaBotTokensAsync(
            "https://supabase.invalid",
            "sb_secret_test",
            [new BsonDocument { { "index", 1 }, { "token", "will-fail" } }],
            TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task PerformUsersBackupAsync_InvokesProgressActionWithBatchMessage()
    {
        var options = new DbContextOptionsBuilder<UsersDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString("N"))
            .Options;
        var factory = new Mock<IDbContextFactory<UsersDbContext>>();
        await using (var seedDb = new UsersDbContext(options, NullLogger<UsersDbContext>.Instance))
        {
            seedDb.Users.Add(new User("batch-user", "default", "default") { NormalizedUsername = "BATCH-USER", Password = "pwd" });
            await seedDb.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        factory.Setup(value => value.CreateDbContextAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new UsersDbContext(options, NullLogger<UsersDbContext>.Instance));

        var handler = new SequenceResponseHandler(
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[]") },
            new HttpResponseMessage(HttpStatusCode.OK),
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[]") });
        using var service = new NebulaSupabaseSyncService(
            null!,
            NullLogger<NebulaSupabaseSyncService>.Instance,
            factory.Object,
            handler);

        var progressMessages = new List<string>();
        var result = await service.PerformUsersBackupAsync(
            "https://supabase.invalid",
            "sb_secret_test",
            progressAction: progressMessages.Add,
            TestContext.Current.CancellationToken);

        Assert.True(result.Success);
        Assert.Contains(progressMessages, msg => msg.Contains("Lote de usuários do MulletaFlix (1 usuários) enviado com sucesso", StringComparison.Ordinal));
    }

    [Fact]
    public async Task PerformUsersBackupAsync_RetriesTransientMulletaFlixUserBatch()
    {
        var options = new DbContextOptionsBuilder<UsersDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString("N"))
            .Options;
        var factory = new Mock<IDbContextFactory<UsersDbContext>>();
        await using (var seedDb = new UsersDbContext(options, NullLogger<UsersDbContext>.Instance))
        {
            seedDb.Users.Add(new User("retry-user", "default", "default") { NormalizedUsername = "RETRY-USER", Password = "pwd" });
            await seedDb.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        factory.Setup(value => value.CreateDbContextAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new UsersDbContext(options, NullLogger<UsersDbContext>.Instance));

        var handler = new SequenceResponseHandler(
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[]") },
            new HttpResponseMessage(HttpStatusCode.InternalServerError) { Content = new StringContent("temporary") },
            new HttpResponseMessage(HttpStatusCode.OK),
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[]") });
        using var service = new NebulaSupabaseSyncService(
            null!,
            NullLogger<NebulaSupabaseSyncService>.Instance,
            factory.Object,
            handler);

        var result = await service.PerformUsersBackupAsync(
            "https://supabase.invalid",
            "sb_secret_test",
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(result.Success);
        Assert.Equal(4, handler.Methods.Count);
        Assert.Equal(HttpMethod.Get, handler.Methods[0]);
        Assert.Equal(HttpMethod.Post, handler.Methods[1]);
        Assert.Equal(HttpMethod.Post, handler.Methods[2]);
        Assert.Equal("/rest/v1/mulletaflix_users?on_conflict=normalized_username", handler.RequestUris[2]);
        Assert.Equal(HttpMethod.Get, handler.Methods[3]);
    }

    [Fact]
    public async Task PerformUsersBackupAsync_UpdatesRenamedUserByIdBeforeNameUpsert()
    {
        var options = new DbContextOptionsBuilder<UsersDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString("N"))
            .Options;
        var userId = Guid.NewGuid();
        await using (var seedDb = new UsersDbContext(options, NullLogger<UsersDbContext>.Instance))
        {
            seedDb.Users.Add(new User("renamed-user", "default", "default")
            {
                Id = userId,
                NormalizedUsername = "RENAMED-USER",
                Password = "pwd"
            });
            await seedDb.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        var factory = CreateUsersContextFactory(options);
        var handler = new SequenceResponseHandler(
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent($"[{{\"id\":\"{userId:D}\",\"normalized_username\":\"OLD-USER\"}}]")
            },
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[]") },
            new HttpResponseMessage(HttpStatusCode.NoContent),
            new HttpResponseMessage(HttpStatusCode.OK),
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[]") });
        using var service = new NebulaSupabaseSyncService(
            null!,
            NullLogger<NebulaSupabaseSyncService>.Instance,
            factory,
            handler);

        var result = await service.PerformUsersBackupAsync("https://supabase.invalid", "sb_secret_test", cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(result.Success, result.Message);
        Assert.Equal(new[] { HttpMethod.Get, HttpMethod.Get, HttpMethod.Patch, HttpMethod.Post, HttpMethod.Get }, handler.Methods);
        Assert.Equal($"/rest/v1/mulletaflix_users?id=eq.{userId:D}", handler.RequestUris[2]);
        Assert.Contains("\"normalized_username\":\"RENAMED-USER\"", handler.Bodies[2], StringComparison.Ordinal);
        Assert.Equal("/rest/v1/mulletaflix_users?on_conflict=normalized_username", handler.RequestUris[3]);
    }

    [Fact]
    public async Task PerformUsersBackupAsync_RejectsOccupiedRenameBeforeAnyRemoteWrite()
    {
        var options = new DbContextOptionsBuilder<UsersDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString("N"))
            .Options;
        var userId = Guid.NewGuid();
        var otherUserId = Guid.NewGuid();
        await using (var seedDb = new UsersDbContext(options, NullLogger<UsersDbContext>.Instance))
        {
            seedDb.Users.Add(new User("renamed-user", "default", "default")
            {
                Id = userId,
                NormalizedUsername = "RENAMED-USER",
                Password = "pwd"
            });
            await seedDb.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        var handler = new SequenceResponseHandler(
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent($"[{{\"id\":\"{userId:D}\",\"normalized_username\":\"OLD-USER\"}},{{\"id\":\"{otherUserId:D}\",\"normalized_username\":\"RENAMED-USER\"}}]")
            },
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[]") });
        using var service = new NebulaSupabaseSyncService(
            null!,
            NullLogger<NebulaSupabaseSyncService>.Instance,
            CreateUsersContextFactory(options),
            handler);

        var result = await service.PerformUsersBackupAsync("https://supabase.invalid", "sb_secret_test", cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.Contains("novo nome já pertence", result.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(new[] { HttpMethod.Get, HttpMethod.Get }, handler.Methods);
    }

    [Fact]
    public async Task PerformUsersBackupAsync_StillUpsertsStaleRemoteIdentityByNormalizedUsername()
    {
        var options = new DbContextOptionsBuilder<UsersDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString("N"))
            .Options;
        await using (var seedDb = new UsersDbContext(options, NullLogger<UsersDbContext>.Instance))
        {
            seedDb.Users.Add(new User("same-user", "default", "default") { NormalizedUsername = "SAME-USER" });
            await seedDb.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        var staleId = Guid.NewGuid();
        var handler = new SequenceResponseHandler(
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent($"[{{\"id\":\"{staleId:D}\",\"normalized_username\":\"SAME-USER\"}}]")
            },
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[]") },
            new HttpResponseMessage(HttpStatusCode.OK),
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[]") });
        using var service = new NebulaSupabaseSyncService(
            null!,
            NullLogger<NebulaSupabaseSyncService>.Instance,
            CreateUsersContextFactory(options),
            handler);

        var result = await service.PerformUsersBackupAsync("https://supabase.invalid", "sb_secret_test", cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(result.Success, result.Message);
        Assert.Equal(new[] { HttpMethod.Get, HttpMethod.Get, HttpMethod.Post, HttpMethod.Get }, handler.Methods);
        Assert.Equal("/rest/v1/mulletaflix_users?on_conflict=normalized_username", handler.RequestUris[2]);
    }

    private static IDbContextFactory<UsersDbContext> CreateUsersContextFactory(DbContextOptions<UsersDbContext> options)
    {
        var factory = new Mock<IDbContextFactory<UsersDbContext>>();
        factory.Setup(value => value.CreateDbContextAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new UsersDbContext(options, NullLogger<UsersDbContext>.Instance));
        return factory.Object;
    }

    private sealed class StaticResponseHandler(HttpResponseMessage response) : HttpMessageHandler
    {
        public int RequestCount { get; private set; }

        public HttpMethod? LastMethod { get; private set; }

        public string? LastUri { get; private set; }

        public string? LastRequestBody { get; private set; }

        public IReadOnlyDictionary<string, string> LastHeaders { get; private set; } = new Dictionary<string, string>();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            RequestCount++;
            LastMethod = request.Method;
            LastUri = request.RequestUri?.PathAndQuery;
            LastRequestBody = request.Content?.ReadAsStringAsync(cancellationToken).GetAwaiter().GetResult();
            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var header in request.Headers)
            {
                headers[header.Key] = string.Join(",", header.Value);
            }

            if (request.Content is not null)
            {
                foreach (var header in request.Content.Headers)
                {
                    headers[header.Key] = string.Join(",", header.Value);
                }
            }

            LastHeaders = headers;
            return Task.FromResult(response);
        }
    }

    private sealed class SequenceResponseHandler(params HttpResponseMessage[] responses) : HttpMessageHandler
    {
        private int _nextResponse;

        public List<HttpMethod> Methods { get; } = new();

        public List<string> RequestUris { get; } = new();

        public List<string?> Bodies { get; } = new();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Methods.Add(request.Method);
            RequestUris.Add(request.RequestUri!.PathAndQuery);
            Bodies.Add(request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
            return responses[_nextResponse++];
        }
    }

    private sealed class CancellationAwareHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        }
    }

    private sealed class DirectoryRefreshResponseHandler(string existingRows) : HttpMessageHandler
    {
        private int _directoryRefreshPages;

        public List<CapturedDirectoryRefreshRequest> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null
                ? null
                : await request.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            Requests.Add(new CapturedDirectoryRefreshRequest(request.Method, request.RequestUri!.PathAndQuery, body));
            return request.Method == HttpMethod.Get
                ? new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(Interlocked.Increment(ref _directoryRefreshPages) == 1 ? existingRows : "[]")
                }
                : new HttpResponseMessage(HttpStatusCode.NoContent);
        }
    }

    private sealed record CapturedDirectoryRefreshRequest(HttpMethod Method, string Uri, string? Body);
}
