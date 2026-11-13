// SPDX-FileCopyrightText: 2026 MulletaFlix
// SPDX-License-Identifier: GPL-3.0-only

using System.Diagnostics.Metrics;
using System.Globalization;
using System.IO;
using Emby.Server.Implementations.Library;
using Emby.Server.Implementations.ScheduledTasks.Tasks;
using MediaBrowser.Common;
using MediaBrowser.Common.Net;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Drawing;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Events;
using MediaBrowser.Controller.IO;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.LiveTv;
using MediaBrowser.Controller.Persistence;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.Cryptography;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Globalization;
using MediaBrowser.Model.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using MulletaFlix.Data.Enums;
using MulletaFlix.Database.Implementations;
using MulletaFlix.Database.Implementations.Contexts;
using MulletaFlix.Database.Implementations.DbConfiguration;
using MulletaFlix.Database.Implementations.Entities;
using MulletaFlix.Server.Implementations.Extensions;
using MulletaFlix.Server.Implementations.Item;
using MulletaFlix.Server.Implementations.Users;
using MulletaFlix.Testing;
using Xunit;

namespace IntroSkipper.Integration.Tests;

/// <summary>
/// Serializes the server persistence tests: they own one throwaway schema.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class ServerPersistenceCollection
{
    /// <summary>Collection name.</summary>
    public const string Name = "MariaDB server persistence";
}

/// <summary>
/// Proves the server's full item save path against a real MariaDB.
/// </summary>
/// <remarks>
/// This closes a gap that could not be closed by unit tests: <c>SaveBaseItemEntities</c> runs
/// <c>ExecuteDelete</c> for the child rows of an item being rewritten (providers, images, metadata
/// fields, trailer types), and the EF InMemory provider does not support <c>ExecuteDelete</c>, so the
/// unit suite can only reach the parts of the path that do not touch it. The production failure this
/// covers is
/// "The instance of entity type 'BaseItemEntity' cannot be tracked because another instance with the
/// same key value for {'Id'} is already being tracked", thrown from <c>AddRange</c> while re-saving an
/// item that already existed — which is what silently aborted metadata refreshes during a library scan.
/// <para>
/// The schema is uniquely named per test instance and dropped after the run, so a stale or
/// pre-existing schema cannot be deleted or make a broken path look healthy.
/// </para>
/// </remarks>
[Collection(ServerPersistenceCollection.Name)]
public sealed class ServerPersistenceMariaDbTests : IAsyncLifetime
{
    /// <summary>Unique throwaway schema, never an existing or server database.</summary>
    private readonly string _testDatabase = "mfx_it_" + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture);

    private readonly string _testUser = "mfx_it_" + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture);

    private readonly string _testPassword = Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture);

    private ServiceProvider? _services;

    private IDbContextFactory<MulletaFlixDbContext> Contexts
        => _services!.GetRequiredService<IDbContextFactory<MulletaFlixDbContext>>();

    private IDbContextFactory<UsersDbContext> UserContexts
        => _services!.GetRequiredService<IDbContextFactory<UsersDbContext>>();

    /// <inheritdoc/>
    public async ValueTask InitializeAsync()
    {
        if (!MariaDbTestEnvironment.IsConfigured)
        {
            return;
        }

        var adminConnection = MariaDbTestEnvironment.GetAdminConnection();
        var applicationConnection = CreateApplicationConnection(adminConnection, _testDatabase, _testUser, _testPassword);
        _services = BuildServices(applicationConnection, _testDatabase);

        // BaseItem.LibraryManager is a static, and the persistence path dereferences it through
        // GetAncestorIds() -> LibraryManager.GetCollectionFolders(this). Items built by hand in a test
        // process do not have it, which is what made the first version of this test throw a
        // NullReferenceException before touching the database at all.
        var libraryManager = new Mock<ILibraryManager>();
        libraryManager
            .Setup(manager => manager.GetCollectionFolders(It.IsAny<BaseItem>()))
            .Returns([]);
        BaseItem.LibraryManager = libraryManager.Object;

        // ConfigurationManager is the second static the save path reaches, through
        // BaseItemMapper.Map -> BaseItem.SortName -> CreateSortName(), which reads
        // ServerConfiguration.SortRemoveWords. With it null the mapper threw inside the save, so the
        // test never got as far as the database.
        BaseItem.ConfigurationManager = _services.GetRequiredService<IServerConfigurationManager>();

        // Third static on the same path, and only reached by episodes: UpdateOrInsertItemsCore calls
        // GetUserDataKeys(), and Episode overrides it through Video, whose SourceType consults
        // IsActiveRecording() -> RecordingsManager.GetActiveRecordingInfo(Path). A mock that answers
        // "no active recording" is the truthful state for a library item in a test process.
        Video.RecordingsManager = Mock.Of<IRecordingsManager>();

        // The real migrations create the schema objects, exactly as server startup does.
        await using var context = await Contexts.CreateDbContextAsync();
        await context.Database.MigrateAsync();

        // User tables are bootstrapped by UserManager rather than the main EF migrations.
        // Exercise that production initialization path before profile-image persistence tests.
        InitializeUserSchema();
    }

    /// <inheritdoc/>
    public ValueTask DisposeAsync()
    {
        _services?.Dispose();
        _services = null;
        if (MariaDbTestEnvironment.IsConfigured)
        {
            DropTestDatabase(_testDatabase, _testUser);
        }

        return ValueTask.CompletedTask;
    }

    [Fact]
    public void ApplicationAccount_CannotCreateAnotherSchema()
    {
        MariaDbTestEnvironment.SkipUnlessConfigured();
        var applicationConnection = new MySqlConnector.MySqlConnectionStringBuilder(
            MariaDbTestEnvironment.GetAdminConnection().ConnectionString)
        {
            Database = _testDatabase,
            UserID = _testUser,
            Password = _testPassword,
        };

        using var connection = new MySqlConnector.MySqlConnection(applicationConnection.ConnectionString);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = $"CREATE DATABASE `mfx_forbidden_{Guid.NewGuid():N}`;";
        Assert.Throws<MySqlConnector.MySqlException>(() => command.ExecuteNonQuery());
    }

    [Fact]
    public async Task SaveChaptersAsync_RetriesAfterRealMariaDbLockTimeout()
    {
        MariaDbTestEnvironment.SkipUnlessConfigured();
        var cancellationToken = TestContext.Current.CancellationToken;
        var itemId = Guid.NewGuid();
        string connectionString;
        await using (var context = await Contexts.CreateDbContextAsync(cancellationToken))
        {
            context.BaseItems.Add(new BaseItemEntity { Id = itemId, Type = "Movie", Name = "lock-retry-test" });
            context.Chapters.Add(new Chapter
            {
                ItemId = itemId,
                Item = null!,
                ChapterIndex = 0,
                StartPositionTicks = 10,
                Name = "old",
            });
            await context.SaveChangesAsync(cancellationToken);
            connectionString = context.Database.GetConnectionString()!;
        }

        var repositoryContexts = CreateLockWaitTimeoutContextFactory(connectionString);

        var retryLogged = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var logger = new RetryWarningLogger<ChapterRepository>(retryLogged);
        var repository = new ChapterRepository(repositoryContexts, Mock.Of<IImageProcessor>(), logger);
        Task? replacement = null;
        MySqlConnector.MySqlConnection? blocker = null;
        MySqlConnector.MySqlTransaction? blockerTransaction = null;
        var lockReleased = false;
        try
        {
            blocker = new MySqlConnector.MySqlConnection(connectionString);
            await blocker.OpenAsync(cancellationToken);
            blockerTransaction = await blocker.BeginTransactionAsync(cancellationToken);
            await using var lockCommand = blocker.CreateCommand();
            lockCommand.Transaction = blockerTransaction;
            lockCommand.CommandText = "SELECT 1 FROM `Chapters` WHERE `ItemId` = @itemId FOR UPDATE";
            lockCommand.Parameters.AddWithValue("@itemId", itemId);
            Assert.NotNull(await lockCommand.ExecuteScalarAsync(cancellationToken));

            replacement = repository.SaveChaptersAsync(
                itemId,
                [new ChapterInfo { Name = "new", StartPositionTicks = 20 }],
                cancellationToken);
            var warning = await retryLogged.Task.WaitAsync(TimeSpan.FromSeconds(15), cancellationToken);
            Assert.Contains("Retrying chapter replacement", warning, StringComparison.Ordinal);

            await blockerTransaction.RollbackAsync(cancellationToken);
            lockReleased = true;
            await replacement.WaitAsync(TimeSpan.FromSeconds(15), cancellationToken);

            await using var verify = await Contexts.CreateDbContextAsync(cancellationToken);
            Assert.Equal(
                "new",
                await verify.Chapters.Where(chapter => chapter.ItemId == itemId).Select(chapter => chapter.Name).SingleAsync(cancellationToken));
        }
        finally
        {
            await ReleaseLockAndWaitForReplacementAsync(blockerTransaction, blocker, lockReleased, replacement);
        }
    }

    [Fact]
    public async Task SaveChapters_RetriesAfterRealMariaDbLockTimeout()
    {
        MariaDbTestEnvironment.SkipUnlessConfigured();
        var cancellationToken = TestContext.Current.CancellationToken;
        var itemId = Guid.NewGuid();
        string connectionString;
        await using (var context = await Contexts.CreateDbContextAsync(cancellationToken))
        {
            context.BaseItems.Add(new BaseItemEntity { Id = itemId, Type = "Movie", Name = "sync-lock-retry-test" });
            context.Chapters.Add(new Chapter
            {
                ItemId = itemId,
                Item = null!,
                ChapterIndex = 0,
                StartPositionTicks = 10,
                Name = "old",
            });
            await context.SaveChangesAsync(cancellationToken);
            connectionString = context.Database.GetConnectionString()!;
        }

        var retryLogged = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var repository = new ChapterRepository(
            CreateLockWaitTimeoutContextFactory(connectionString),
            Mock.Of<IImageProcessor>(),
            new RetryWarningLogger<ChapterRepository>(retryLogged));
        Task? replacement = null;
        MySqlConnector.MySqlConnection? blocker = null;
        MySqlConnector.MySqlTransaction? blockerTransaction = null;
        var lockReleased = false;
        try
        {
            blocker = new MySqlConnector.MySqlConnection(connectionString);
            await blocker.OpenAsync(cancellationToken);
            blockerTransaction = await blocker.BeginTransactionAsync(cancellationToken);
            await using var lockCommand = blocker.CreateCommand();
            lockCommand.Transaction = blockerTransaction;
            lockCommand.CommandText = "SELECT 1 FROM `Chapters` WHERE `ItemId` = @itemId FOR UPDATE";
            lockCommand.Parameters.AddWithValue("@itemId", itemId);
            Assert.NotNull(await lockCommand.ExecuteScalarAsync(cancellationToken));

            replacement = Task.Run(
                () => repository.SaveChapters(itemId, [new ChapterInfo { Name = "new", StartPositionTicks = 20 }]),
                cancellationToken);
            await retryLogged.Task.WaitAsync(TimeSpan.FromSeconds(15), cancellationToken);

            await blockerTransaction.RollbackAsync(cancellationToken);
            lockReleased = true;
            await replacement.WaitAsync(TimeSpan.FromSeconds(15), cancellationToken);

            await using var verify = await Contexts.CreateDbContextAsync(cancellationToken);
            Assert.Equal(
                "new",
                await verify.Chapters.Where(chapter => chapter.ItemId == itemId).Select(chapter => chapter.Name).SingleAsync(cancellationToken));
        }
        finally
        {
            await ReleaseLockAndWaitForReplacementAsync(blockerTransaction, blocker, lockReleased, replacement);
        }
    }

    [Fact]
    public async Task SaveMediaStreamsAsync_RetriesAfterRealMariaDbLockTimeout()
    {
        MariaDbTestEnvironment.SkipUnlessConfigured();
        var cancellationToken = TestContext.Current.CancellationToken;
        var itemId = Guid.NewGuid();
        string connectionString;
        await using (var context = await Contexts.CreateDbContextAsync(cancellationToken))
        {
            context.BaseItems.Add(new BaseItemEntity { Id = itemId, Type = "Movie", Name = "stream-lock-retry-test" });
            context.MediaStreamInfos.Add(new MediaStreamInfo
            {
                ItemId = itemId,
                Item = null!,
                StreamIndex = 0,
                StreamType = MediaStreamTypeEntity.Audio,
                Codec = "old",
            });
            await context.SaveChangesAsync(cancellationToken);
            connectionString = context.Database.GetConnectionString()!;
        }

        var retryLogged = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var repository = new MediaStreamRepository(
            CreateLockWaitTimeoutContextFactory(connectionString),
            CreateAppHost(),
            Mock.Of<MediaBrowser.Model.Globalization.ILocalizationManager>(),
            new RetryWarningLogger<MediaStreamRepository>(retryLogged));
        Task? replacement = null;
        MySqlConnector.MySqlConnection? blocker = null;
        MySqlConnector.MySqlTransaction? blockerTransaction = null;
        var lockReleased = false;
        try
        {
            blocker = new MySqlConnector.MySqlConnection(connectionString);
            await blocker.OpenAsync(cancellationToken);
            blockerTransaction = await blocker.BeginTransactionAsync(cancellationToken);
            await using var lockCommand = blocker.CreateCommand();
            lockCommand.Transaction = blockerTransaction;
            lockCommand.CommandText = "SELECT 1 FROM `MediaStreamInfos` WHERE `ItemId` = @itemId AND `StreamIndex` = 0 FOR UPDATE";
            lockCommand.Parameters.AddWithValue("@itemId", itemId);
            Assert.NotNull(await lockCommand.ExecuteScalarAsync(cancellationToken));

            replacement = repository.SaveMediaStreamsAsync(
                itemId,
                [new MediaStream { Index = 0, Type = MediaStreamType.Audio, Codec = "new" }],
                cancellationToken);
            await retryLogged.Task.WaitAsync(TimeSpan.FromSeconds(15), cancellationToken);

            await blockerTransaction.RollbackAsync(cancellationToken);
            lockReleased = true;
            await replacement.WaitAsync(TimeSpan.FromSeconds(15), cancellationToken);

            await using var verify = await Contexts.CreateDbContextAsync(cancellationToken);
            Assert.Equal(
                "new",
                await verify.MediaStreamInfos.Where(stream => stream.ItemId == itemId).Select(stream => stream.Codec).SingleAsync(cancellationToken));
        }
        finally
        {
            await ReleaseLockAndWaitForReplacementAsync(blockerTransaction, blocker, lockReleased, replacement);
        }
    }

    [Fact]
    public async Task UpdatePeople_RetriesAfterRealMariaDbLockTimeout()
    {
        MariaDbTestEnvironment.SkipUnlessConfigured();
        var cancellationToken = TestContext.Current.CancellationToken;
        var itemId = Guid.NewGuid();
        var persistence = new ItemPersistenceService(Contexts, CreateAppHost(), NullLogger<ItemPersistenceService>.Instance);
        persistence.SaveItems([CreateSeries(itemId, "People lock retry", 2026, "N:\\Series\\People lock retry")], cancellationToken);

        var repository = new PeopleRepository(Contexts, Mock.Of<IItemTypeLookup>());
        repository.UpdatePeople(itemId, [new PersonInfo { Name = "Lock retry person", Role = "old", Type = PersonKind.Actor }]);
        string connectionString;
        Guid personId;
        await using (var context = await Contexts.CreateDbContextAsync(cancellationToken))
        {
            connectionString = context.Database.GetConnectionString()!;
            personId = await context.Peoples.Where(person => person.Name == "Lock retry person").Select(person => person.Id).SingleAsync(cancellationToken);
        }

        var retryLogged = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        repository = new PeopleRepository(
            CreateLockWaitTimeoutContextFactory(connectionString),
            Mock.Of<IItemTypeLookup>(),
            new RetryWarningLogger<PeopleRepository>(retryLogged));
        Task? replacement = null;
        MySqlConnector.MySqlConnection? blocker = null;
        MySqlConnector.MySqlTransaction? blockerTransaction = null;
        var lockReleased = false;
        try
        {
            blocker = new MySqlConnector.MySqlConnection(connectionString);
            await blocker.OpenAsync(cancellationToken);
            blockerTransaction = await blocker.BeginTransactionAsync(cancellationToken);
            await using var lockCommand = blocker.CreateCommand();
            lockCommand.Transaction = blockerTransaction;
            lockCommand.CommandText = "SELECT 1 FROM `PeopleBaseItemMap` WHERE `ItemId` = @itemId AND `PeopleId` = @personId FOR UPDATE";
            lockCommand.Parameters.AddWithValue("@itemId", itemId);
            lockCommand.Parameters.AddWithValue("@personId", personId);
            Assert.NotNull(await lockCommand.ExecuteScalarAsync(cancellationToken));

            replacement = Task.Run(() => repository.UpdatePeople(itemId, Array.Empty<PersonInfo>()), cancellationToken);
            var warning = await retryLogged.Task.WaitAsync(TimeSpan.FromSeconds(15), cancellationToken);
            Assert.Contains("Retrying people replacement", warning, StringComparison.Ordinal);

            await blockerTransaction.RollbackAsync(cancellationToken);
            lockReleased = true;
            await replacement.WaitAsync(TimeSpan.FromSeconds(15), cancellationToken);

            await using var verify = await Contexts.CreateDbContextAsync(cancellationToken);
            Assert.False(await verify.PeopleBaseItemMap.AnyAsync(map => map.ItemId == itemId, cancellationToken));
        }
        finally
        {
            await ReleaseLockAndWaitForReplacementAsync(blockerTransaction, blocker, lockReleased, replacement);
        }
    }

    [Fact]
    public async Task SaveImagesAsync_ConcurrentRefreshesForSameItem_PersistOneCompleteImageSet()
    {
        MariaDbTestEnvironment.SkipUnlessConfigured();
        var itemId = Guid.NewGuid();
        var path = "N:\\Series\\A Agência (2020)";
        var persistence = new ItemPersistenceService(
            Contexts,
            CreateAppHost(),
            NullLogger<ItemPersistenceService>.Instance);
        persistence.SaveItems([CreateSeries(itemId, "A Agência", 2020, path)], CancellationToken.None);

        var initialItem = CreateSeries(itemId, "A Agência", 2020, path);
        initialItem.AddImage(new ItemImageInfo { Path = path + "\\poster-initial.jpg", Type = ImageType.Primary, DateModified = DateTime.UtcNow });
        initialItem.AddImage(new ItemImageInfo { Path = path + "\\backdrop-initial.jpg", Type = ImageType.Backdrop, DateModified = DateTime.UtcNow });
        await persistence.SaveImagesAsync(initialItem, TestContext.Current.CancellationToken);

        const int RefreshCount = 32;
        using var ready = new CountdownEvent(RefreshCount);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var expectedImageSets = Enumerable.Range(0, RefreshCount)
            .Select(index => new HashSet<(ImageInfoImageType ImageType, string Path)>
            {
                (ImageInfoImageType.Primary, path + $"\\poster-{index}.jpg"),
                (ImageInfoImageType.Backdrop, path + $"\\backdrop-{index}.jpg"),
            })
            .ToArray();
        var refreshes = expectedImageSets.Select((_, index) => Task.Run(async () =>
        {
            ready.Signal();
            await started.Task;
            var item = CreateSeries(itemId, "A Agência", 2020, path);
            foreach (var image in expectedImageSets[index])
            {
                item.AddImage(new ItemImageInfo
                {
                    Path = image.Path,
                    Type = (ImageType)image.ImageType,
                    DateModified = DateTime.UtcNow,
                });
            }

            await persistence.SaveImagesAsync(item, TestContext.Current.CancellationToken);
        })).ToArray();

        var allRefreshesReachedBarrier = ready.Wait(TimeSpan.FromSeconds(10));
        started.SetResult();
        await Task.WhenAll(refreshes).WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        Assert.True(allRefreshesReachedBarrier, "All image refreshes must reach the concurrency barrier.");

        await using var context = await Contexts.CreateDbContextAsync();
        var savedImages = await context.BaseItemImageInfos
            .Where(image => image.ItemId == itemId)
            .Select(image => new { image.ImageType, image.Path })
            .ToArrayAsync();
        var actual = savedImages.Select(image => (image.ImageType, image.Path)).ToHashSet();
        Assert.Equal(2, savedImages.Length);
        Assert.Contains(expectedImageSets, expected => expected.SetEquals(actual));
    }

    [Fact]
    public async Task SaveImagesAsync_UsesCompositeItemImageIndexForSelectiveLookup()
    {
        MariaDbTestEnvironment.SkipUnlessConfigured();
        var itemId = Guid.NewGuid();
        var path = $"N:\\Series\\Image index plan {itemId:N}";
        var persistence = new ItemPersistenceService(
            Contexts,
            CreateAppHost(),
            NullLogger<ItemPersistenceService>.Instance);
        var item = CreateSeries(itemId, "Image index plan", 2026, path);
        persistence.SaveItems([item], CancellationToken.None);
        item.AddImage(new ItemImageInfo { Path = path + "\\poster.jpg", Type = ImageType.Primary });
        await persistence.SaveImagesAsync(item, TestContext.Current.CancellationToken);

        const int UnrelatedImageCount = 2048;
        await using var context = await Contexts.CreateDbContextAsync(TestContext.Current.CancellationToken);
        await context.Database.OpenConnectionAsync(TestContext.Current.CancellationToken);
        try
        {
            await context.Database.ExecuteSqlRawAsync("SET FOREIGN_KEY_CHECKS=0", TestContext.Current.CancellationToken);
            context.BaseItemImageInfos.AddRange(Enumerable.Range(0, UnrelatedImageCount).Select(_ => new BaseItemImageInfo
            {
                Id = Guid.NewGuid(),
                ItemId = Guid.NewGuid(),
                Item = null!,
                Path = path + "\\unrelated.jpg",
                ImageType = ImageInfoImageType.Primary,
                Width = 1,
                Height = 1,
            }));
            await context.SaveChangesAsync(TestContext.Current.CancellationToken);
        }
        finally
        {
            await context.Database.ExecuteSqlRawAsync("SET FOREIGN_KEY_CHECKS=1", TestContext.Current.CancellationToken);
        }

        await using (var analyze = context.Database.GetDbConnection().CreateCommand())
        {
            analyze.CommandText = "ANALYZE TABLE `BaseItemImageInfos`";
            await analyze.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        }

        await using var explain = context.Database.GetDbConnection().CreateCommand();
        explain.CommandText = "EXPLAIN SELECT `Id` FROM `BaseItemImageInfos` WHERE `ItemId` = @itemId";
        var parameter = explain.CreateParameter();
        parameter.ParameterName = "@itemId";
        parameter.Value = itemId;
        explain.Parameters.Add(parameter);
        await using var reader = await explain.ExecuteReaderAsync(TestContext.Current.CancellationToken);
        Assert.True(await reader.ReadAsync(TestContext.Current.CancellationToken));
        var keyOrdinal = reader.GetOrdinal("key");
        var rowsOrdinal = reader.GetOrdinal("rows");
        Assert.Equal("IX_BaseItemImageInfos_ItemId_ImageType", reader.GetString(keyOrdinal));
        Assert.InRange(long.Parse(reader.GetString(rowsOrdinal), CultureInfo.InvariantCulture), 0, 4);
    }

    [Fact]
    public async Task SaveImagesAsync_RemainsCorrectWhenCompositeImageIndexIsMissing()
    {
        MariaDbTestEnvironment.SkipUnlessConfigured();
        var itemId = Guid.NewGuid();
        var path = $"N:\\Series\\Image index missing {itemId:N}";
        var persistence = new ItemPersistenceService(
            Contexts,
            CreateAppHost(),
            NullLogger<ItemPersistenceService>.Instance);
        var item = CreateSeries(itemId, "Image index missing", 2026, path);
        persistence.SaveItems([item], CancellationToken.None);
        item.AddImage(new ItemImageInfo { Path = path + "\\poster.jpg", Type = ImageType.Primary });
        await persistence.SaveImagesAsync(item, TestContext.Current.CancellationToken);

        const int UnrelatedImageCount = 2048;
        await using var context = await Contexts.CreateDbContextAsync(TestContext.Current.CancellationToken);
        await context.Database.OpenConnectionAsync(TestContext.Current.CancellationToken);
        try
        {
            await context.Database.ExecuteSqlRawAsync("SET FOREIGN_KEY_CHECKS=0", TestContext.Current.CancellationToken);
            context.BaseItemImageInfos.AddRange(Enumerable.Range(0, UnrelatedImageCount).Select(_ => new BaseItemImageInfo
            {
                Id = Guid.NewGuid(),
                ItemId = Guid.NewGuid(),
                Item = null!,
                Path = path + "\\unrelated.jpg",
                ImageType = ImageInfoImageType.Primary,
                Width = 1,
                Height = 1,
            }));
            await context.SaveChangesAsync(TestContext.Current.CancellationToken);
        }
        finally
        {
            await context.Database.ExecuteSqlRawAsync("SET FOREIGN_KEY_CHECKS=1", TestContext.Current.CancellationToken);
        }

        await context.Database.ExecuteSqlRawAsync(
            "ALTER TABLE `BaseItemImageInfos` DROP FOREIGN KEY `FK_BaseItemImageInfos_BaseItems_ItemId`",
            TestContext.Current.CancellationToken);
        await context.Database.ExecuteSqlRawAsync(
            "ALTER TABLE `BaseItemImageInfos` DROP INDEX `IX_BaseItemImageInfos_ItemId_ImageType`",
            TestContext.Current.CancellationToken);

        var tableRowCount = await context.BaseItemImageInfos.CountAsync(TestContext.Current.CancellationToken);
        Assert.True(tableRowCount >= UnrelatedImageCount);

        await using (var analyze = context.Database.GetDbConnection().CreateCommand())
        {
            analyze.CommandText = "ANALYZE TABLE `BaseItemImageInfos`";
            await analyze.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        }

        await using (var explain = context.Database.GetDbConnection().CreateCommand())
        {
            explain.CommandText = "EXPLAIN SELECT `Id` FROM `BaseItemImageInfos` WHERE `ItemId` = @itemId";
            var parameter = explain.CreateParameter();
            parameter.ParameterName = "@itemId";
            parameter.Value = itemId;
            explain.Parameters.Add(parameter);
            await using var reader = await explain.ExecuteReaderAsync(TestContext.Current.CancellationToken);
            Assert.True(await reader.ReadAsync(TestContext.Current.CancellationToken));
            Assert.Equal("ALL", reader.GetString(reader.GetOrdinal("type")));
            Assert.True(reader.IsDBNull(reader.GetOrdinal("key")));
            Assert.True(long.Parse(reader.GetString(reader.GetOrdinal("rows")), CultureInfo.InvariantCulture) > 0);
        }

        item.AddImage(new ItemImageInfo { Path = path + "\\backdrop.jpg", Type = ImageType.Backdrop });
        await persistence.SaveImagesAsync(item, TestContext.Current.CancellationToken);

        var savedImageCount = await context.BaseItemImageInfos
            .CountAsync(image => image.ItemId == itemId, TestContext.Current.CancellationToken);
        Assert.Equal(2, savedImageCount);
    }

    [Fact]
    public async Task LatestImageProvenanceMigration_PreservesExistingImageRows()
    {
        MariaDbTestEnvironment.SkipUnlessConfigured();
        const string targetMigration = "20261022212236_AddRemoteImageProvenance";
        var itemId = Guid.NewGuid();
        var path = $"N:\\Movies\\Migration preservation {itemId:N}";
        var imagePath = path + "\\poster.jpg";
        var persistence = new ItemPersistenceService(
            Contexts,
            CreateAppHost(),
            NullLogger<ItemPersistenceService>.Instance);
        persistence.SaveItems([CreateSeries(itemId, "Migration preservation", 2026, path)], CancellationToken.None);

        var item = CreateSeries(itemId, "Migration preservation", 2026, path);
        item.AddImage(new ItemImageInfo
        {
            Path = imagePath,
            Type = ImageType.Primary,
            DateModified = DateTime.UtcNow,
        });
        await persistence.SaveImagesAsync(item, TestContext.Current.CancellationToken);

        await using (var migrationContext = await Contexts.CreateDbContextAsync(TestContext.Current.CancellationToken))
        {
            var migrations = migrationContext.Database.GetMigrations().ToArray();
            Assert.Equal(targetMigration, migrations[^1]);
            await migrationContext.Database.MigrateAsync(migrations[^2], TestContext.Current.CancellationToken);
            await migrationContext.Database.MigrateAsync(targetMigration, TestContext.Current.CancellationToken);
        }

        await using var verifyContext = await Contexts.CreateDbContextAsync(TestContext.Current.CancellationToken);
        var savedImages = await verifyContext.BaseItemImageInfos
            .Where(image => image.ItemId == itemId)
            .Select(image => new { image.Path, image.ProviderName, image.Language })
            .ToArrayAsync(TestContext.Current.CancellationToken);

        var savedImage = Assert.Single(savedImages);
        Assert.Equal(imagePath, savedImage.Path);
        Assert.Null(savedImage.ProviderName);
        Assert.Null(savedImage.Language);
    }

    [Fact]
    public async Task SaveImagesAsync_RecoversWhenMariaDbConnectionPoolIsExhausted()
    {
        MariaDbTestEnvironment.SkipUnlessConfigured();
        var itemId = Guid.NewGuid();
        var path = $"N:\\Series\\Pool recovery {itemId:N}";
        var persistence = new ItemPersistenceService(
            Contexts,
            CreateAppHost(),
            NullLogger<ItemPersistenceService>.Instance);
        persistence.SaveItems([CreateSeries(itemId, "Pool recovery", 2026, path)], CancellationToken.None);

        string connectionString;
        await using (var context = await Contexts.CreateDbContextAsync(TestContext.Current.CancellationToken))
        {
            connectionString = context.Database.GetConnectionString()!;
        }

        var connectionOptions = new MySqlConnector.MySqlConnectionStringBuilder(connectionString);
        Assert.True(connectionOptions.Pooling);
        Assert.True(connectionOptions.MaximumPoolSize > 1);
        var poolSize = checked((int)connectionOptions.MaximumPoolSize);
        var blockers = Enumerable.Range(0, poolSize)
            .Select(_ => new MySqlConnector.MySqlConnection(connectionString))
            .ToArray();
        var item = CreateSeries(itemId, "Pool recovery", 2026, path);
        item.AddImage(new ItemImageInfo
        {
            Path = path + "\\poster.jpg",
            Type = ImageType.Primary,
            DateModified = DateTime.UtcNow,
        });
        var saveStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task? saveTask = null;

        try
        {
            foreach (var blocker in blockers)
            {
                await blocker.OpenAsync(TestContext.Current.CancellationToken);
            }

            saveTask = Task.Run(async () =>
            {
                saveStarted.SetResult();
                await persistence.SaveImagesAsync(item, TestContext.Current.CancellationToken);
            });
            await saveStarted.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            await Task.Delay(TimeSpan.FromMilliseconds(500), TestContext.Current.CancellationToken);
            Assert.False(saveTask.IsCompleted, "Image persistence must wait while every connection in its pool is checked out.");

            await blockers[0].CloseAsync();
            await saveTask.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        }
        finally
        {
            foreach (var blocker in blockers)
            {
                await blocker.DisposeAsync();
            }

            if (saveTask is not null)
            {
                await saveTask;
            }
        }

        await using var verifyContext = await Contexts.CreateDbContextAsync(TestContext.Current.CancellationToken);
        var savedImages = await verifyContext.BaseItemImageInfos
            .Where(image => image.ItemId == itemId)
            .Select(image => image.Path)
            .ToArrayAsync(TestContext.Current.CancellationToken);
        Assert.Equal([path + "\\poster.jpg"], savedImages);
    }

    [Fact]
    public async Task SaveImagesAsync_RetriesAfterMariaDbConnectionIsKilledDuringDelete()
    {
        MariaDbTestEnvironment.SkipUnlessConfigured();
        var itemId = Guid.NewGuid();
        var path = $"N:\\Series\\Connection recovery {itemId:N}";
        var persistence = new ItemPersistenceService(
            Contexts,
            CreateAppHost(),
            NullLogger<ItemPersistenceService>.Instance);
        var initialItem = CreateSeries(itemId, "Connection recovery", 2026, path);
        initialItem.AddImage(new ItemImageInfo
        {
            Path = path + "\\poster-old.jpg",
            Type = ImageType.Primary,
            DateModified = DateTime.UtcNow.AddMinutes(-1),
        });
        persistence.SaveItems([initialItem], CancellationToken.None);
        await persistence.SaveImagesAsync(initialItem, TestContext.Current.CancellationToken);

        var triggerName = "mfx_it_img_retry_" + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture);
        var adminConnection = MariaDbTestEnvironment.GetAdminConnection();
        adminConnection.Database = _testDatabase;
        await using var admin = new MySqlConnector.MySqlConnection(adminConnection.ConnectionString);
        await admin.OpenAsync(TestContext.Current.CancellationToken);
        await using (var createTrigger = admin.CreateCommand())
        {
            createTrigger.CommandText = $"CREATE TRIGGER `{triggerName}` BEFORE DELETE ON `BaseItemImageInfos` FOR EACH ROW DO SLEEP(10)";
            await createTrigger.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        }

        var updatedItem = CreateSeries(itemId, "Connection recovery", 2026, path);
        updatedItem.AddImage(new ItemImageInfo
        {
            Path = path + "\\poster-new.jpg",
            Type = ImageType.Primary,
            DateModified = DateTime.UtcNow,
        });
        var saveTask = persistence.SaveImagesAsync(updatedItem, TestContext.Current.CancellationToken);
        long? connectionId = null;

        try
        {
            for (var attempt = 0; attempt < 100 && connectionId is null; attempt++)
            {
                await using var findCommand = admin.CreateCommand();
                findCommand.CommandText = "SELECT ID FROM information_schema.PROCESSLIST WHERE DB = @database AND ID <> CONNECTION_ID() AND STATE = 'User sleep' LIMIT 1";
                findCommand.Parameters.AddWithValue("@database", _testDatabase);
                var result = await findCommand.ExecuteScalarAsync(TestContext.Current.CancellationToken);
                if (result is not null and not DBNull)
                {
                    connectionId = Convert.ToInt64(result, CultureInfo.InvariantCulture);
                    break;
                }

                await Task.Delay(TimeSpan.FromMilliseconds(50), TestContext.Current.CancellationToken);
            }

            Assert.True(connectionId.HasValue, "The image replacement DELETE must reach the test trigger before the connection is interrupted.");
            await using (var killCommand = admin.CreateCommand())
            {
                killCommand.CommandText = $"KILL CONNECTION {connectionId.Value.ToString(CultureInfo.InvariantCulture)}";
                await killCommand.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
            }

            await using (var dropTrigger = admin.CreateCommand())
            {
                dropTrigger.CommandText = $"DROP TRIGGER IF EXISTS `{triggerName}`";
                await dropTrigger.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
            }

            await saveTask.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        }
        finally
        {
            await using (var dropTrigger = admin.CreateCommand())
            {
                dropTrigger.CommandText = $"DROP TRIGGER IF EXISTS `{triggerName}`";
                await dropTrigger.ExecuteNonQueryAsync(CancellationToken.None);
            }

            await saveTask;
        }

        await using var verifyContext = await Contexts.CreateDbContextAsync(TestContext.Current.CancellationToken);
        var savedImages = await verifyContext.BaseItemImageInfos
            .Where(image => image.ItemId == itemId)
            .Select(image => image.Path)
            .ToArrayAsync(TestContext.Current.CancellationToken);
        Assert.Equal([path + "\\poster-new.jpg"], savedImages);
    }

    [Fact]
    public async Task SaveImagesAsync_RetriesAfterMariaDbProcessRestartDuringDelete()
    {
        MariaDbTestEnvironment.SkipUnlessConfigured();
        var restartReadyMarker = Environment.GetEnvironmentVariable("MULLETAFLIX_TEST_MARIADB_RESTART_READY_MARKER");
        var restartMarker = Environment.GetEnvironmentVariable("MULLETAFLIX_TEST_MARIADB_RESTART_MARKER");
        Assert.SkipUnless(
            !string.IsNullOrWhiteSpace(restartReadyMarker) && !string.IsNullOrWhiteSpace(restartMarker),
            "Run this case through the isolated MariaDB restart CI job.");

        var itemId = Guid.NewGuid();
        var path = $"N:\\Series\\Process recovery {itemId:N}";
        var persistence = new ItemPersistenceService(
            Contexts,
            CreateAppHost(),
            NullLogger<ItemPersistenceService>.Instance);
        var initialItem = CreateSeries(itemId, "Process recovery", 2026, path);
        initialItem.AddImage(new ItemImageInfo
        {
            Path = path + "\\poster-old.jpg",
            Type = ImageType.Primary,
            DateModified = DateTime.UtcNow.AddMinutes(-1),
        });
        persistence.SaveItems([initialItem], CancellationToken.None);
        await persistence.SaveImagesAsync(initialItem, TestContext.Current.CancellationToken);

        var triggerName = "mfx_it_img_restart_" + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture);
        var adminConnection = MariaDbTestEnvironment.GetAdminConnection();
        adminConnection.Database = _testDatabase;
        await using (var admin = new MySqlConnector.MySqlConnection(adminConnection.ConnectionString))
        {
            await admin.OpenAsync(TestContext.Current.CancellationToken);
            await using var createTrigger = admin.CreateCommand();
            createTrigger.CommandText = $"CREATE TRIGGER `{triggerName}` BEFORE DELETE ON `BaseItemImageInfos` FOR EACH ROW DO SLEEP(10)";
            await createTrigger.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        }

        var updatedItem = CreateSeries(itemId, "Process recovery", 2026, path);
        updatedItem.AddImage(new ItemImageInfo
        {
            Path = path + "\\poster-new.jpg",
            Type = ImageType.Primary,
            DateModified = DateTime.UtcNow,
        });
        var saveTask = persistence.SaveImagesAsync(updatedItem, TestContext.Current.CancellationToken);

        try
        {
            var restartRequested = false;
            for (var attempt = 0; attempt < 200; attempt++)
            {
                await using var admin = new MySqlConnector.MySqlConnection(adminConnection.ConnectionString);
                await admin.OpenAsync(TestContext.Current.CancellationToken);
                await using var findCommand = admin.CreateCommand();
                findCommand.CommandText = "SELECT COUNT(*) FROM information_schema.PROCESSLIST WHERE DB = @database AND ID <> CONNECTION_ID() AND STATE = 'User sleep'";
                findCommand.Parameters.AddWithValue("@database", _testDatabase);
                restartRequested = Convert.ToInt32(
                    await findCommand.ExecuteScalarAsync(TestContext.Current.CancellationToken),
                    CultureInfo.InvariantCulture) > 0;
                if (restartRequested)
                {
                    break;
                }

                await Task.Delay(TimeSpan.FromMilliseconds(50), TestContext.Current.CancellationToken);
            }

            Assert.True(restartRequested, "The image replacement DELETE must reach the test trigger before the CI job restarts its MariaDB container.");
            File.WriteAllText(restartReadyMarker!, "SaveImagesAsync is blocked inside the database trigger.");
            await saveTask.WaitAsync(TimeSpan.FromSeconds(90), TestContext.Current.CancellationToken);
            Assert.True(File.Exists(restartMarker), "The isolated CI job must confirm it restarted MariaDB while image persistence was active.");
        }
        finally
        {
            await using (var cleanup = new MySqlConnector.MySqlConnection(adminConnection.ConnectionString))
            {
                await cleanup.OpenAsync(CancellationToken.None);
                await using var dropTrigger = cleanup.CreateCommand();
                dropTrigger.CommandText = $"DROP TRIGGER IF EXISTS `{triggerName}`";
                await dropTrigger.ExecuteNonQueryAsync(CancellationToken.None);
            }

            await saveTask;
        }

        await using var verifyContext = await Contexts.CreateDbContextAsync(TestContext.Current.CancellationToken);
        var savedImages = await verifyContext.BaseItemImageInfos
            .Where(image => image.ItemId == itemId)
            .Select(image => image.Path)
            .ToArrayAsync(TestContext.Current.CancellationToken);
        Assert.Equal([path + "\\poster-new.jpg"], savedImages);
    }

    [Fact]
    public async Task SaveItemsAndSaveImagesAsync_ConcurrentWritesForSameItem_PersistMetadataAndCompleteImageSet()
    {
        MariaDbTestEnvironment.SkipUnlessConfigured();
        var itemId = Guid.NewGuid();
        var path = $"N:\\Series\\Concurrent image metadata {itemId:N}";
        var persistence = new ItemPersistenceService(
            Contexts,
            CreateAppHost(),
            NullLogger<ItemPersistenceService>.Instance);
        persistence.SaveItems([CreateSeries(itemId, "Concurrent image metadata", 2026, path)], CancellationToken.None);

        var imageInfos = new[]
        {
            new ItemImageInfo { Path = path + "\\poster.jpg", Type = ImageType.Primary, ProviderName = "TheMovieDb", Language = "pt-BR" },
            new ItemImageInfo { Path = path + "\\backdrop.jpg", Type = ImageType.Backdrop, ProviderName = "Fanart", Language = "pt-BR" },
        };
        var metadataRefresh = CreateSeries(itemId, "Concurrent image metadata (updated)", 2026, path);
        var imageRefresh = CreateSeries(itemId, "Concurrent image metadata", 2026, path);
        foreach (var image in imageInfos)
        {
            metadataRefresh.AddImage(image);
            imageRefresh.AddImage(new ItemImageInfo
            {
                Path = image.Path,
                Type = image.Type,
                ProviderName = image.ProviderName,
                Language = image.Language,
            });
        }

        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var metadataTask = Task.Run(async () =>
        {
            await start.Task.WaitAsync(TestContext.Current.CancellationToken);
            persistence.SaveItems([metadataRefresh], TestContext.Current.CancellationToken);
        });
        var imagesTask = Task.Run(async () =>
        {
            await start.Task.WaitAsync(TestContext.Current.CancellationToken);
            await persistence.SaveImagesAsync(imageRefresh, TestContext.Current.CancellationToken);
        });
        start.SetResult();

        await Task.WhenAll(metadataTask, imagesTask)
            .WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        await using var context = await Contexts.CreateDbContextAsync(TestContext.Current.CancellationToken);
        var savedItem = await context.BaseItems.SingleAsync(item => item.Id == itemId, TestContext.Current.CancellationToken);
        var savedImages = await context.BaseItemImageInfos
            .Where(image => image.ItemId == itemId)
            .Select(image => new { image.ImageType, image.Path, image.ProviderName, image.Language })
            .ToArrayAsync(TestContext.Current.CancellationToken);

        Assert.Equal("Concurrent image metadata (updated)", savedItem.Name);
        Assert.Equal(2, savedImages.Length);
        Assert.Equal(
            imageInfos.Select(image => (image.Type, image.Path, image.ProviderName, image.Language)).ToHashSet(),
            savedImages.Select(image => ((ImageType)image.ImageType, image.Path, image.ProviderName, image.Language)).ToHashSet());
    }

    [Fact]
    public async Task SaveItems_ConcurrentWithDeleteItemForSameItem_CompletesWithoutOrphanedImages()
    {
        MariaDbTestEnvironment.SkipUnlessConfigured();
        var itemId = Guid.NewGuid();
        var path = $"N:\\Series\\Concurrent delete and image metadata {itemId:N}";
        var persistence = new ItemPersistenceService(
            Contexts,
            CreateAppHost(),
            NullLogger<ItemPersistenceService>.Instance);
        persistence.SaveItems([CreateSeries(itemId, "Concurrent delete and image metadata", 2026, path)], CancellationToken.None);

        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var saves = Enumerable.Range(0, 8).Select(index => Task.Run(async () =>
        {
            await start.Task.WaitAsync(TestContext.Current.CancellationToken);
            var item = CreateSeries(itemId, $"Concurrent metadata {index}", 2026, path);
            item.AddImage(new ItemImageInfo
            {
                Path = path + "\\poster.jpg",
                Type = ImageType.Primary,
                ProviderName = "TheMovieDb",
                Language = "pt-BR",
            });
            persistence.SaveItems([item], TestContext.Current.CancellationToken);
        }));
        var deletes = Enumerable.Range(0, 8).Select(_ => Task.Run(async () =>
        {
            await start.Task.WaitAsync(TestContext.Current.CancellationToken);
            persistence.DeleteItem([itemId]);
        }));
        start.SetResult();

        await Task.WhenAll(saves.Concat(deletes))
            .WaitAsync(TimeSpan.FromSeconds(45), TestContext.Current.CancellationToken);

        await using var context = await Contexts.CreateDbContextAsync(TestContext.Current.CancellationToken);
        var savedItem = await context.BaseItems.SingleOrDefaultAsync(item => item.Id == itemId, TestContext.Current.CancellationToken);
        var savedImages = await context.BaseItemImageInfos
            .Where(image => image.ItemId == itemId)
            .Select(image => new { image.ImageType, image.Path, image.ProviderName, image.Language })
            .ToArrayAsync(TestContext.Current.CancellationToken);

        if (savedItem is null)
        {
            Assert.Empty(savedImages);
        }
        else
        {
            Assert.StartsWith("Concurrent metadata ", savedItem.Name, StringComparison.Ordinal);
            var image = Assert.Single(savedImages);
            Assert.Equal(ImageType.Primary, (ImageType)image.ImageType);
            Assert.Equal(path + "\\poster.jpg", image.Path);
            Assert.Equal("TheMovieDb", image.ProviderName);
            Assert.Equal("pt-BR", image.Language);
        }
    }

    [Fact]
    public async Task SaveItemsBatchAndSaveImagesAsync_ConcurrentItemsAcrossStripes_CompletesWithoutDeadlock()
    {
        MariaDbTestEnvironment.SkipUnlessConfigured();
        const int itemCount = 24;
        var items = Enumerable.Range(0, itemCount)
            .Select(index =>
            {
                var id = Guid.NewGuid();
                var path = $"N:\\Series\\Concurrent batch image {id:N}";
                return CreateSeries(id, $"Concurrent batch image {index}", 2026, path);
            })
            .ToArray();
        Assert.True(items.Select(item => item.Id.GetHashCode() & 15).Distinct().Count() > 1);

        var persistence = new ItemPersistenceService(
            Contexts,
            CreateAppHost(),
            NullLogger<ItemPersistenceService>.Instance);
        persistence.SaveItems(items, CancellationToken.None);

        var metadataUpdates = new List<BaseItem>();
        var imageRefreshes = new List<BaseItem>();
        foreach (var (item, index) in items.Select((item, index) => (item, index)))
        {
            var imagePath = item.Path + "\\poster.jpg";
            var metadata = CreateSeries(item.Id, $"Concurrent batch image {index} updated", 2026, item.Path);
            metadata.AddImage(new ItemImageInfo
            {
                Path = imagePath,
                Type = ImageType.Primary,
                ProviderName = "TheMovieDb",
                Language = "pt-BR",
            });
            metadataUpdates.Add(metadata);

            var imageRefresh = CreateSeries(item.Id, $"Concurrent batch image {index}", 2026, item.Path);
            imageRefresh.AddImage(new ItemImageInfo
            {
                Path = imagePath,
                Type = ImageType.Primary,
                ProviderName = "TheMovieDb",
                Language = "pt-BR",
            });
            imageRefreshes.Add(imageRefresh);
        }

        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var metadataTask = Task.Run(async () =>
        {
            await start.Task.WaitAsync(TestContext.Current.CancellationToken);
            persistence.SaveItems(metadataUpdates, TestContext.Current.CancellationToken);
        });
        var imageTasks = imageRefreshes.Select(item => Task.Run(async () =>
        {
            await start.Task.WaitAsync(TestContext.Current.CancellationToken);
            await persistence.SaveImagesAsync(item, TestContext.Current.CancellationToken);
        }));
        start.SetResult();

        await Task.WhenAll(imageTasks.Append(metadataTask))
            .WaitAsync(TimeSpan.FromSeconds(45), TestContext.Current.CancellationToken);

        await using var context = await Contexts.CreateDbContextAsync(TestContext.Current.CancellationToken);
        var savedItems = await context.BaseItems
            .Where(saved => items.Select(item => item.Id).Contains(saved.Id))
            .Select(saved => saved.Name)
            .ToArrayAsync(TestContext.Current.CancellationToken);
        var savedImages = await context.BaseItemImageInfos
            .Where(image => items.Select(item => item.Id).Contains(image.ItemId))
            .Select(image => new { image.ItemId, image.ProviderName, image.Language })
            .ToArrayAsync(TestContext.Current.CancellationToken);

        Assert.Equal(itemCount, savedItems.Count(name => name.EndsWith(" updated", StringComparison.Ordinal)));
        Assert.Equal(itemCount, savedImages.Length);
        Assert.All(savedImages, image =>
        {
            Assert.Equal("TheMovieDb", image.ProviderName);
            Assert.Equal("pt-BR", image.Language);
        });
        Assert.Equal(itemCount, savedImages.Select(image => image.ItemId).Distinct().Count());
    }

    [Fact]
    public async Task SaveImagesAsync_PersistsProviderAndLanguageChanges()
    {
        MariaDbTestEnvironment.SkipUnlessConfigured();
        var itemId = Guid.NewGuid();
        var path = "N:\\Movies\\Image metadata refresh (2026).mkv";
        var persistence = new ItemPersistenceService(
            Contexts,
            CreateAppHost(),
            NullLogger<ItemPersistenceService>.Instance);
        persistence.SaveItems([CreateSeries(itemId, "Image metadata refresh", 2026, path)], CancellationToken.None);

        var firstRefresh = CreateSeries(itemId, "Image metadata refresh", 2026, path);
        firstRefresh.AddImage(new ItemImageInfo
        {
            Path = path + ".jpg",
            Type = ImageType.Primary,
            DateModified = DateTime.UtcNow,
            ProviderName = "TheMovieDb",
            Language = "en",
        });
        await persistence.SaveImagesAsync(firstRefresh, TestContext.Current.CancellationToken);

        var correctedRefresh = CreateSeries(itemId, "Image metadata refresh", 2026, path);
        correctedRefresh.AddImage(new ItemImageInfo
        {
            Path = path + ".jpg",
            Type = ImageType.Primary,
            DateModified = firstRefresh.ImageInfos[0].DateModified,
            ProviderName = "Fanart",
            Language = "pt-BR",
        });
        await persistence.SaveImagesAsync(correctedRefresh, TestContext.Current.CancellationToken);

        await using var context = await Contexts.CreateDbContextAsync(TestContext.Current.CancellationToken);
        var savedImage = await context.BaseItemImageInfos.SingleAsync(image => image.ItemId == itemId, TestContext.Current.CancellationToken);
        Assert.Equal("Fanart", savedImage.ProviderName);
        Assert.Equal("pt-BR", savedImage.Language);
    }

    [Fact]
    public async Task SaveImagesAsync_ReplacesImageRowsAndPreservesSharedPaths()
    {
        MariaDbTestEnvironment.SkipUnlessConfigured();
        var firstId = Guid.NewGuid();
        var secondId = Guid.NewGuid();
        var path = Path.Combine(Path.GetTempPath(), $"mfx-image-cleanup-{Guid.NewGuid():N}");
        var persistence = new ItemPersistenceService(
            Contexts,
            CreateAppHost(),
            NullLogger<ItemPersistenceService>.Instance);
        persistence.SaveItems(
        [
            CreateSeries(firstId, "First", 2020, path + "-first"),
            CreateSeries(secondId, "Second", 2021, path + "-second"),
        ],
        CancellationToken.None);

        var first = CreateSeries(firstId, "First", 2020, path + "-first");
        first.AddImage(new ItemImageInfo { Path = path + "-old.jpg", Type = ImageType.Primary });
        first.AddImage(new ItemImageInfo { Path = path + "-shared.jpg", Type = ImageType.Backdrop });
        await persistence.SaveImagesAsync(first, TestContext.Current.CancellationToken);

        var second = CreateSeries(secondId, "Second", 2021, path + "-second");
        second.AddImage(new ItemImageInfo { Path = path + "-shared.jpg", Type = ImageType.Primary });
        await persistence.SaveImagesAsync(second, TestContext.Current.CancellationToken);

        var replacement = CreateSeries(firstId, "First", 2020, path + "-first");
        replacement.AddImage(new ItemImageInfo { Path = path + "-new.jpg", Type = ImageType.Primary });
        replacement.AddImage(new ItemImageInfo { Path = path + "-shared.jpg", Type = ImageType.Backdrop });
        await persistence.SaveImagesAsync(replacement, TestContext.Current.CancellationToken);

        await using var verifyContext = await Contexts.CreateDbContextAsync(TestContext.Current.CancellationToken);
        var firstImagePaths = await verifyContext.BaseItemImageInfos
            .Where(image => image.ItemId == firstId)
            .Select(image => image.Path)
            .ToArrayAsync(TestContext.Current.CancellationToken);
        var sharedImageOwners = await verifyContext.BaseItemImageInfos
            .Where(image => image.Path == path + "-shared.jpg")
            .Select(image => image.ItemId)
            .ToArrayAsync(TestContext.Current.CancellationToken);
        Assert.Contains(path + "-new.jpg", firstImagePaths);
        Assert.Contains(firstId, sharedImageOwners);
        Assert.Contains(secondId, sharedImageOwners);
    }

    [Fact]
    public async Task RefreshImages_PersistsSelectedPortugueseCandidateToMariaDb()
    {
        MariaDbTestEnvironment.SkipUnlessConfigured();
        var itemId = Guid.NewGuid();
        const string path = "N:\\Movies\\Localized poster (2026).mkv";
        var persistence = new ItemPersistenceService(
            Contexts,
            CreateAppHost(),
            NullLogger<ItemPersistenceService>.Instance);
        persistence.SaveItems([CreateSeries(itemId, "Localized poster", 2026, path)], CancellationToken.None);

        var item = CreateSeries(itemId, "Localized poster", 2026, path);
        item.PreferredMetadataLanguage = "pt-BR";
        var previousMediaSourceManager = BaseItem.MediaSourceManager;
        var fileSystem = new Mock<IFileSystem>();
        fileSystem
            .Setup(files => files.GetFileInfo(It.IsAny<string>()))
            .Returns((string imagePath) =>
            {
                var imageFile = new FileInfo(imagePath);
                return new FileSystemMetadata
                {
                    Exists = imageFile.Exists,
                    FullName = imagePath,
                    Name = imageFile.Name,
                    Extension = imageFile.Extension,
                    Length = imageFile.Exists ? imageFile.Length : 0,
                };
            });
        fileSystem
            .Setup(files => files.GetLastWriteTimeUtc(It.IsAny<FileSystemMetadata>()))
            .Returns((FileSystemMetadata image) => File.GetLastWriteTimeUtc(image.FullName));
        var previousFileSystem = BaseItem.FileSystem;
        var libraryManager = new Mock<ILibraryManager>();
        libraryManager
            .Setup(manager => manager.GetLibraryOptions(It.IsAny<BaseItem>()))
            .Returns(new LibraryOptions { SaveLocalMetadata = false });
        var previousLibraryManager = BaseItem.LibraryManager;
        var imageSaver = new ImageSaver(
            _services!.GetRequiredService<IServerConfigurationManager>(),
            Mock.Of<ILibraryMonitor>(),
            fileSystem.Object,
            NullLogger<ImageSaver>.Instance);
        var remoteProvider = new Mock<IRemoteImageProvider>(MockBehavior.Strict);
        remoteProvider.Setup(provider => provider.Name).Returns("PortugueseProvider");
        remoteProvider.Setup(provider => provider.GetSupportedImages(item)).Returns([ImageType.Primary]);
        remoteProvider.Setup(provider => provider.GetImageResponse("localized-poster", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new HttpResponseMessage(HttpStatusCode.OK)
            {
                RequestMessage = new HttpRequestMessage(HttpMethod.Get, "https://images.example/poster.jpg"),
                Content = new StringContent("image content", System.Text.Encoding.UTF8, MediaTypeNames.Image.Jpeg)
            });

        var providerManager = new Mock<IProviderManager>(MockBehavior.Strict);
        providerManager.Setup(manager => manager.GetAvailableRemoteImages(
                item,
                It.Is<RemoteImageQuery>(query => query.IncludeAllLanguages),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync([new RemoteImageInfo
            {
                ProviderName = "PortugueseProvider",
                Language = "pt",
                Type = ImageType.Primary,
                Url = "localized-poster"
            }]);
        providerManager.Setup(manager => manager.SaveImage(
                item,
                It.IsAny<Stream>(),
                MediaTypeNames.Image.Jpeg,
                ImageType.Primary,
                null,
                It.IsAny<CancellationToken>()))
            .Returns((BaseItem imageItem, Stream source, string mimeType, ImageType imageType, int? imageIndex, CancellationToken cancellationToken) =>
                imageSaver.SaveImage(imageItem, source, mimeType, imageType, imageIndex, cancellationToken));

        BaseItem.MediaSourceManager = Mock.Of<IMediaSourceManager>();
        BaseItem.FileSystem = fileSystem.Object;
        BaseItem.LibraryManager = libraryManager.Object;
        try
        {
            var refreshResult = await new ItemImageProvider(
                    NullLogger<ItemImageProvider>.Instance,
                    providerManager.Object,
                    fileSystem.Object)
                .RefreshImages(
                    item,
                    new LibraryOptions { PreferredMetadataLanguage = "pt-BR" },
                    [remoteProvider.Object],
                    new ImageRefreshOptions(Mock.Of<IDirectoryService>()),
                    TestContext.Current.CancellationToken);

            Assert.True(refreshResult.UpdateType.HasFlag(ItemUpdateType.ImageUpdate));
            var refreshedImage = item.GetImageInfo(ImageType.Primary, 0)!;
            Assert.Equal("pt", refreshedImage.Language);
            Assert.Equal("PortugueseProvider", refreshedImage.ProviderName);
            Assert.True(File.Exists(refreshedImage.Path));
            Assert.Equal(
                "image content",
                await File.ReadAllTextAsync(refreshedImage.Path, TestContext.Current.CancellationToken));

            await persistence.SaveImagesAsync(item, TestContext.Current.CancellationToken);

            await using var context = await Contexts.CreateDbContextAsync(TestContext.Current.CancellationToken);
            var savedImage = await context.BaseItemImageInfos.SingleAsync(
                image => image.ItemId == itemId,
                TestContext.Current.CancellationToken);
            Assert.Equal("PortugueseProvider", savedImage.ProviderName);
            Assert.Equal("pt", savedImage.Language);
            Assert.Equal(refreshedImage.Path, savedImage.Path);
            Assert.True(File.Exists(savedImage.Path));
        }
        finally
        {
            BaseItem.MediaSourceManager = previousMediaSourceManager;
            BaseItem.FileSystem = previousFileSystem;
            BaseItem.LibraryManager = previousLibraryManager;
            var disposableRoot = Path.Combine(Path.GetTempPath(), _testDatabase);
            if (Directory.Exists(disposableRoot))
            {
                Directory.Delete(disposableRoot, recursive: true);
            }
        }
    }

    [Fact]
    public async Task SaveItems_WaitsForOrphanedLocalAlternateVersionDatabaseLock()
    {
        MariaDbTestEnvironment.SkipUnlessConfigured();
        var primaryId = Guid.NewGuid();
        var alternateId = Guid.NewGuid();
        while ((primaryId.GetHashCode() & 15) == (alternateId.GetHashCode() & 15))
        {
            alternateId = Guid.NewGuid();
        }

        var primaryPath = "N:\\Movies\\Lock fixture primary.mkv";
        var alternatePath = "N:\\Movies\\Lock fixture alternate.mkv";
        var persistence = new ItemPersistenceService(
            Contexts,
            CreateAppHost(),
            NullLogger<ItemPersistenceService>.Instance);
        var primary = new Video
        {
            Id = primaryId,
            Name = "Lock fixture primary",
            Path = primaryPath,
            DateCreated = DateTime.UtcNow,
        };
        var alternate = new Video
        {
            Id = alternateId,
            OwnerId = primaryId,
            Name = "Lock fixture alternate",
            Path = alternatePath,
            DateCreated = DateTime.UtcNow
        };

        persistence.SaveItems([primary, alternate], CancellationToken.None);
        var linkedPrimary = new Video
        {
            Id = primaryId,
            Name = primary.Name,
            Path = primaryPath,
            DateCreated = primary.DateCreated,
            LocalAlternateVersions = [alternatePath]
        };
        persistence.SaveItems([linkedPrimary], CancellationToken.None);

        var alternateStripe = alternateId.GetHashCode() & 15;
        await using var blockerContext = await Contexts.CreateDbContextAsync(TestContext.Current.CancellationToken);
        await using var monitorContext = await Contexts.CreateDbContextAsync(TestContext.Current.CancellationToken);
        await using var alternateLock = await ItemPersistenceDatabaseLock.AcquireAsync(
            blockerContext.Database,
            [alternateStripe],
            NullLogger.Instance,
            TestContext.Current.CancellationToken);
        var saveTask = Task.Run(() => persistence.SaveItems(
            [new Video
            {
                Id = primaryId,
                Name = primary.Name,
                Path = primaryPath,
                DateCreated = primary.DateCreated,
                LocalAlternateVersions = []
            }],
            CancellationToken.None));
        await monitorContext.Database.OpenConnectionAsync(TestContext.Current.CancellationToken);
        var waitingForLock = false;
        try
        {
            for (var attempt = 0; attempt < 100; attempt++)
            {
                await using var command = monitorContext.Database.GetDbConnection().CreateCommand();
                command.CommandText = "SELECT COUNT(*) FROM information_schema.PROCESSLIST WHERE DB = @database AND STATE = 'User lock' AND INFO LIKE '%GET_LOCK%'";
                var databaseParameter = command.CreateParameter();
                databaseParameter.ParameterName = "@database";
                databaseParameter.Value = monitorContext.Database.GetDbConnection().Database;
                command.Parameters.Add(databaseParameter);
                waitingForLock = Convert.ToInt32(
                    await command.ExecuteScalarAsync(TestContext.Current.CancellationToken),
                    CultureInfo.InvariantCulture) > 0;
                if (waitingForLock)
                {
                    break;
                }

                await Task.Delay(50, TestContext.Current.CancellationToken);
            }

            Assert.True(waitingForLock, "Removing the orphaned alternate version must wait on its MariaDB advisory lock.");
            Assert.False(saveTask.IsCompleted, "Removing the alternate version must not complete while another database session holds its stripe.");
        }
        finally
        {
            await alternateLock.DisposeAsync();
            await monitorContext.Database.CloseConnectionAsync();
            await saveTask.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        }

        await using var context = await Contexts.CreateDbContextAsync(TestContext.Current.CancellationToken);
        Assert.False(await context.BaseItems.AnyAsync(item => item.Id == alternateId, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ItemPersistenceAdvisoryLock_BlocksAnotherDatabaseSession()
    {
        MariaDbTestEnvironment.SkipUnlessConfigured();
        await using var firstContext = await Contexts.CreateDbContextAsync();
        await using var secondContext = await Contexts.CreateDbContextAsync();
        await using var monitorContext = await Contexts.CreateDbContextAsync();
        var firstLock = await ItemPersistenceDatabaseLock.AcquireAsync(
            firstContext.Database,
            [0],
            NullLogger.Instance,
            TestContext.Current.CancellationToken);
        await secondContext.Database.OpenConnectionAsync(TestContext.Current.CancellationToken);
        await using var connectionIdCommand = secondContext.Database.GetDbConnection().CreateCommand();
        connectionIdCommand.CommandText = "SELECT CONNECTION_ID()";
        var secondConnectionId = Convert.ToInt64(
            await connectionIdCommand.ExecuteScalarAsync(TestContext.Current.CancellationToken),
            CultureInfo.InvariantCulture);

        try
        {
            var secondLockTask = ItemPersistenceDatabaseLock.AcquireAsync(
                secondContext.Database,
                [0],
                NullLogger.Instance,
                TestContext.Current.CancellationToken);
            await monitorContext.Database.OpenConnectionAsync(TestContext.Current.CancellationToken);
            var waitingForLock = false;
            for (var attempt = 0; attempt < 100; attempt++)
            {
                await using var command = monitorContext.Database.GetDbConnection().CreateCommand();
                command.CommandText = "SELECT COUNT(*) FROM information_schema.PROCESSLIST WHERE ID = @connectionId AND STATE = 'User lock' AND INFO LIKE '%GET_LOCK%'";
                var parameter = command.CreateParameter();
                parameter.ParameterName = "@connectionId";
                parameter.Value = secondConnectionId;
                command.Parameters.Add(parameter);
                waitingForLock = Convert.ToInt32(
                    await command.ExecuteScalarAsync(TestContext.Current.CancellationToken),
                    CultureInfo.InvariantCulture) > 0;
                if (waitingForLock)
                {
                    break;
                }

                await Task.Delay(50, TestContext.Current.CancellationToken);
            }

            Assert.True(waitingForLock, "The second database session did not enter MariaDB's advisory-lock wait state.");

            await firstLock.DisposeAsync();
            await using var secondLock = await secondLockTask.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        }
        finally
        {
            await firstLock.DisposeAsync();
            await monitorContext.Database.CloseConnectionAsync();
            await secondContext.Database.CloseConnectionAsync();
        }
    }

    [Fact]
    public async Task DeleteExpiredPlaceholderUserDataAsync_DeletesOnlyExpiredDetachedRows()
    {
        MariaDbTestEnvironment.SkipUnlessConfigured();
        var cutoff = new DateTime(2026, 10, 1, 0, 0, 0, DateTimeKind.Utc);
        var realItemId = Guid.NewGuid();
        var persistence = new ItemPersistenceService(
            Contexts,
            CreateAppHost(),
            NullLogger<ItemPersistenceService>.Instance);
        persistence.SaveItems([CreateSeries(realItemId, "Dados retidos", 2020, "N:\\Series\\Dados retidos (2020)")], CancellationToken.None);

        var userId = Guid.NewGuid();
        await using (var userContext = await UserContexts.CreateDbContextAsync(TestContext.Current.CancellationToken))
        {
            userContext.Users.Add(new User(
                "retention-" + userId.ToString("N", CultureInfo.InvariantCulture),
                "test-authentication",
                "test-password-reset")
            {
                Id = userId,
            });
            await userContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        var expiredDetached = CreateUserData(BaseItemRepository.PlaceholderId, userId, DateTime.UnixEpoch);
        var cutoffDetached = CreateUserData(BaseItemRepository.PlaceholderId, userId, cutoff);
        var expiredAttached = CreateUserData(realItemId, userId, DateTime.UnixEpoch);
        await using (var seedContext = await Contexts.CreateDbContextAsync())
        {
            seedContext.UserData.AddRange(expiredDetached, cutoffDetached, expiredAttached);
            await seedContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        var deleted = await persistence.DeleteExpiredPlaceholderUserDataAsync(cutoff, TestContext.Current.CancellationToken);

        await using var verifyContext = await Contexts.CreateDbContextAsync();
        Assert.Equal(1, deleted);
        Assert.False(await verifyContext.UserData.AnyAsync(data => data.CustomDataKey == expiredDetached.CustomDataKey));
        Assert.True(await verifyContext.UserData.AnyAsync(data => data.CustomDataKey == cutoffDetached.CustomDataKey));
        Assert.True(await verifyContext.UserData.AnyAsync(data => data.CustomDataKey == expiredAttached.CustomDataKey));
    }

    [Fact]
    public async Task SaveImagesAsync_WaitsForDatabaseAdvisoryLockHeldByAnotherSession()
    {
        MariaDbTestEnvironment.SkipUnlessConfigured();
        var itemId = Guid.NewGuid();
        var path = "N:\\Series\\Advisory lock de imagens (2026)";
        var persistence = new ItemPersistenceService(
            Contexts,
            CreateAppHost(),
            NullLogger<ItemPersistenceService>.Instance);
        persistence.SaveItems([CreateSeries(itemId, "Advisory lock de imagens", 2026, path)], CancellationToken.None);
        var item = CreateSeries(itemId, "Advisory lock de imagens", 2026, path);
        item.AddImage(new ItemImageInfo
        {
            Path = path + "\\poster.jpg",
            Type = ImageType.Primary,
            DateModified = DateTime.UtcNow,
        });

        var lockIndex = itemId.GetHashCode() & 15;
        await using var blockerContext = await Contexts.CreateDbContextAsync(TestContext.Current.CancellationToken);
        await using var monitorContext = await Contexts.CreateDbContextAsync(TestContext.Current.CancellationToken);
        await using var databaseLock = await ItemPersistenceDatabaseLock.AcquireAsync(
            blockerContext.Database,
            [lockIndex],
            NullLogger.Instance,
            TestContext.Current.CancellationToken);
        var saveTask = persistence.SaveImagesAsync(item, TestContext.Current.CancellationToken);
        await monitorContext.Database.OpenConnectionAsync(TestContext.Current.CancellationToken);
        var waitingForLock = false;
        try
        {
            for (var attempt = 0; attempt < 100; attempt++)
            {
                await using var command = monitorContext.Database.GetDbConnection().CreateCommand();
                command.CommandText = "SELECT COUNT(*) FROM information_schema.PROCESSLIST WHERE DB = @database AND STATE = 'User lock' AND INFO LIKE '%GET_LOCK%'";
                var databaseParameter = command.CreateParameter();
                databaseParameter.ParameterName = "@database";
                databaseParameter.Value = monitorContext.Database.GetDbConnection().Database;
                command.Parameters.Add(databaseParameter);
                waitingForLock = Convert.ToInt32(
                    await command.ExecuteScalarAsync(TestContext.Current.CancellationToken),
                    CultureInfo.InvariantCulture) > 0;
                if (waitingForLock)
                {
                    break;
                }

                await Task.Delay(50, TestContext.Current.CancellationToken);
            }

            Assert.True(waitingForLock, "SaveImagesAsync must acquire its MariaDB advisory lock before changing image rows.");
            Assert.False(saveTask.IsCompleted, "SaveImagesAsync must not complete while another database session holds the item's stripe.");
        }
        finally
        {
            await databaseLock.DisposeAsync();
            await monitorContext.Database.CloseConnectionAsync();
            await saveTask.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        }

        await using var verifyContext = await Contexts.CreateDbContextAsync(TestContext.Current.CancellationToken);
        var savedImages = await verifyContext.BaseItemImageInfos.Where(image => image.ItemId == itemId).ToArrayAsync(TestContext.Current.CancellationToken);
        Assert.Single(savedImages);
        Assert.Equal(path + "\\poster.jpg", savedImages[0].Path);
    }

    [Fact]
    public async Task UpdateInheritedValues_WaitsForDatabaseAdvisoryLockHeldByAnotherSession()
    {
        MariaDbTestEnvironment.SkipUnlessConfigured();
        var persistence = new ItemPersistenceService(
            Contexts,
            CreateAppHost(),
            NullLogger<ItemPersistenceService>.Instance);
        await using var blockerContext = await Contexts.CreateDbContextAsync(TestContext.Current.CancellationToken);
        await using var monitorContext = await Contexts.CreateDbContextAsync(TestContext.Current.CancellationToken);
        await using var databaseLock = await ItemPersistenceDatabaseLock.AcquireAsync(
            blockerContext.Database,
            [15],
            NullLogger.Instance,
            TestContext.Current.CancellationToken);

        var updateTask = Task.Run(persistence.UpdateInheritedValues, TestContext.Current.CancellationToken);
        await monitorContext.Database.OpenConnectionAsync(TestContext.Current.CancellationToken);
        var waitingForLock = false;
        try
        {
            for (var attempt = 0; attempt < 100; attempt++)
            {
                await using var command = monitorContext.Database.GetDbConnection().CreateCommand();
                command.CommandText = "SELECT COUNT(*) FROM information_schema.PROCESSLIST WHERE DB = @database AND STATE = 'User lock' AND INFO LIKE '%GET_LOCK%'";
                var databaseParameter = command.CreateParameter();
                databaseParameter.ParameterName = "@database";
                databaseParameter.Value = monitorContext.Database.GetDbConnection().Database;
                command.Parameters.Add(databaseParameter);
                waitingForLock = Convert.ToInt32(
                    await command.ExecuteScalarAsync(TestContext.Current.CancellationToken),
                    CultureInfo.InvariantCulture) > 0;
                if (waitingForLock)
                {
                    break;
                }

                await Task.Delay(50, TestContext.Current.CancellationToken);
            }

            Assert.True(waitingForLock, "UpdateInheritedValues must acquire all MariaDB advisory locks before deleting inherited-tag rows.");
            Assert.False(updateTask.IsCompleted, "UpdateInheritedValues must wait while another database session holds any item stripe.");
        }
        finally
        {
            await databaseLock.DisposeAsync();
            await monitorContext.Database.CloseConnectionAsync();
            await updateTask.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        }
    }

    [Fact]
    public async Task FixDatesImageMigration_WaitsForAllImageAdvisoryLocks()
    {
        MariaDbTestEnvironment.SkipUnlessConfigured();
        await using var blockerContext = await Contexts.CreateDbContextAsync(TestContext.Current.CancellationToken);
        await using var monitorContext = await Contexts.CreateDbContextAsync(TestContext.Current.CancellationToken);
        await using var migrationContext = await Contexts.CreateDbContextAsync(TestContext.Current.CancellationToken);
        await using var databaseLock = await ItemPersistenceDatabaseLock.AcquireAsync(
            blockerContext.Database,
            [15],
            NullLogger.Instance,
            TestContext.Current.CancellationToken);

        var routine = new FixDates(
            NullLogger<FixDates>.Instance,
            new StartupLogger<FixDates>(NullLogger<FixDates>.Instance),
            Contexts);
        var migrationTask = routine.FixBaseItemImageInfos(
            migrationContext,
            Stopwatch.StartNew(),
            TestContext.Current.CancellationToken);
        await monitorContext.Database.OpenConnectionAsync(TestContext.Current.CancellationToken);
        try
        {
            var waitingForLock = false;
            for (var attempt = 0; attempt < 100; attempt++)
            {
                await using var command = monitorContext.Database.GetDbConnection().CreateCommand();
                command.CommandText = "SELECT COUNT(*) FROM information_schema.PROCESSLIST WHERE DB = @database AND STATE = 'User lock' AND INFO LIKE '%GET_LOCK%'";
                var databaseParameter = command.CreateParameter();
                databaseParameter.ParameterName = "@database";
                databaseParameter.Value = monitorContext.Database.GetDbConnection().Database;
                command.Parameters.Add(databaseParameter);
                waitingForLock = Convert.ToInt32(
                    await command.ExecuteScalarAsync(TestContext.Current.CancellationToken),
                    CultureInfo.InvariantCulture) > 0;
                if (waitingForLock)
                {
                    break;
                }

                await Task.Delay(50, TestContext.Current.CancellationToken);
            }

            Assert.True(waitingForLock, "FixDates must acquire the shared image advisory locks before updating image rows.");
            Assert.False(migrationTask.IsCompleted, "The migration must wait while another database session holds an image stripe.");
        }
        finally
        {
            await databaseLock.DisposeAsync();
            await monitorContext.Database.CloseConnectionAsync();
            await migrationTask.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        }
    }

    [Fact]
    public async Task DeleteItem_WaitsForDatabaseAdvisoryLockHeldByAnotherSession()
    {
        MariaDbTestEnvironment.SkipUnlessConfigured();
        var itemId = Guid.NewGuid();
        var path = "N:\\Series\\Advisory lock de exclusão (2026)";
        var persistence = new ItemPersistenceService(
            Contexts,
            CreateAppHost(),
            NullLogger<ItemPersistenceService>.Instance);
        persistence.SaveItems([CreateSeries(itemId, "Advisory lock de exclusão", 2026, path)], CancellationToken.None);

        var lockIndex = itemId.GetHashCode() & 15;
        await using var blockerContext = await Contexts.CreateDbContextAsync(TestContext.Current.CancellationToken);
        await using var monitorContext = await Contexts.CreateDbContextAsync(TestContext.Current.CancellationToken);
        await using var databaseLock = await ItemPersistenceDatabaseLock.AcquireAsync(
            blockerContext.Database,
            [lockIndex],
            NullLogger.Instance,
            TestContext.Current.CancellationToken);
        var deleteTask = Task.Run(() => persistence.DeleteItem(new[] { itemId }));
        await monitorContext.Database.OpenConnectionAsync(TestContext.Current.CancellationToken);
        var waitingForLock = false;
        try
        {
            for (var attempt = 0; attempt < 100; attempt++)
            {
                await using var command = monitorContext.Database.GetDbConnection().CreateCommand();
                command.CommandText = "SELECT COUNT(*) FROM information_schema.PROCESSLIST WHERE DB = @database AND STATE = 'User lock' AND INFO LIKE '%GET_LOCK%'";
                var databaseParameter = command.CreateParameter();
                databaseParameter.ParameterName = "@database";
                databaseParameter.Value = monitorContext.Database.GetDbConnection().Database;
                command.Parameters.Add(databaseParameter);
                waitingForLock = Convert.ToInt32(
                    await command.ExecuteScalarAsync(TestContext.Current.CancellationToken),
                    CultureInfo.InvariantCulture) > 0;
                if (waitingForLock)
                {
                    break;
                }

                await Task.Delay(50, TestContext.Current.CancellationToken);
            }

            Assert.True(waitingForLock, "DeleteItem must acquire its MariaDB advisory lock before changing item rows.");
            Assert.False(deleteTask.IsCompleted, "DeleteItem must not complete while another database session holds the item's stripe.");
        }
        finally
        {
            await databaseLock.DisposeAsync();
            await monitorContext.Database.CloseConnectionAsync();
            await deleteTask.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        }

        await using var verifyContext = await Contexts.CreateDbContextAsync(TestContext.Current.CancellationToken);
        Assert.False(await verifyContext.BaseItems.AnyAsync(item => item.Id == itemId, TestContext.Current.CancellationToken));
        Assert.False(await verifyContext.BaseItemImageInfos.AnyAsync(image => image.ItemId == itemId, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task DeleteItem_ConcurrentWithBlockedImageRefresh_CompletesWithoutDeadlock()
    {
        MariaDbTestEnvironment.SkipUnlessConfigured();
        var itemId = Guid.NewGuid();
        var path = "N:\\Series\\A Agência (2020)";
        var persistence = new ItemPersistenceService(
            Contexts,
            CreateAppHost(),
            NullLogger<ItemPersistenceService>.Instance);
        persistence.SaveItems([CreateSeries(itemId, "A Agência", 2020, path)], CancellationToken.None);
        var imageRefresh = CreateSeries(itemId, "A Agência", 2020, path);
        imageRefresh.AddImage(new ItemImageInfo
        {
            Path = path + "\\poster.jpg",
            Type = ImageType.Primary,
            DateModified = DateTime.UtcNow,
        });

        var lockIndex = itemId.GetHashCode() & 15;
        await using var blockerContext = await Contexts.CreateDbContextAsync(TestContext.Current.CancellationToken);
        await using var monitorContext = await Contexts.CreateDbContextAsync(TestContext.Current.CancellationToken);
        await using var databaseLock = await ItemPersistenceDatabaseLock.AcquireAsync(
            blockerContext.Database,
            [lockIndex],
            NullLogger.Instance,
            TestContext.Current.CancellationToken);

        var refreshTask = persistence.SaveImagesAsync(imageRefresh, TestContext.Current.CancellationToken);
        await monitorContext.Database.OpenConnectionAsync(TestContext.Current.CancellationToken);
        Task? deleteTask = null;
        var waitingForRefreshLock = false;
        try
        {
            for (var attempt = 0; attempt < 100; attempt++)
            {
                await using var command = monitorContext.Database.GetDbConnection().CreateCommand();
                command.CommandText = "SELECT COUNT(*) FROM information_schema.PROCESSLIST WHERE DB = @database AND STATE = 'User lock' AND INFO LIKE '%GET_LOCK%'";
                var databaseParameter = command.CreateParameter();
                databaseParameter.ParameterName = "@database";
                databaseParameter.Value = monitorContext.Database.GetDbConnection().Database;
                command.Parameters.Add(databaseParameter);
                waitingForRefreshLock = Convert.ToInt32(
                    await command.ExecuteScalarAsync(TestContext.Current.CancellationToken),
                    CultureInfo.InvariantCulture) > 0;
                if (waitingForRefreshLock)
                {
                    break;
                }

                await Task.Delay(50, TestContext.Current.CancellationToken);
            }

            Assert.True(waitingForRefreshLock, "SaveImagesAsync must be blocked on its advisory lock before DeleteItem starts.");
            Assert.False(refreshTask.IsCompleted, "The image refresh must remain blocked until the competing operation is queued.");

            var deleteStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            deleteTask = Task.Run(() =>
            {
                deleteStarted.SetResult();
                persistence.DeleteItem(new[] { itemId });
            });
            await deleteStarted.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            await Task.Delay(50, TestContext.Current.CancellationToken);
            Assert.Equal(TaskStatus.Running, deleteTask.Status);
            Assert.False(deleteTask.IsCompleted, "DeleteItem must remain blocked while the image refresh owns the local item stripe.");

            await databaseLock.DisposeAsync();
            await Task.WhenAll(refreshTask, deleteTask)
                .WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        }
        finally
        {
            await databaseLock.DisposeAsync();
            await monitorContext.Database.CloseConnectionAsync();
            await refreshTask.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
            if (deleteTask is not null)
            {
                await deleteTask.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
            }
        }

        await using var context = await Contexts.CreateDbContextAsync();
        Assert.False(await context.BaseItems.AnyAsync(item => item.Id == itemId));
        Assert.False(await context.BaseItemImageInfos.AnyAsync(image => image.ItemId == itemId));
    }

    [Fact]
    public async Task SaveItems_ReSavingAnExistingItem_RewritesItWithoutTrackingConflict()
    {
        MariaDbTestEnvironment.SkipUnlessConfigured();
        var persistence = new ItemPersistenceService(
            Contexts,
            CreateAppHost(),
            NullLogger<ItemPersistenceService>.Instance);

        var itemId = Guid.NewGuid();
        var path = "N:\\Series\\A Agência (2020)";

        persistence.SaveItems([CreateSeries(itemId, "A Agência", 2020, path)], CancellationToken.None);

        // The second save of the same id, with changed metadata and a new provider id, is the shape
        // that failed in production: the item already exists, so the save takes the rewrite branch that
        // deletes and re-inserts the child rows.
        var updated = CreateSeries(itemId, "A Agência (renomeada)", 2020, path);
        updated.SetProviderId("DramaBox", "42000002641");

        persistence.SaveItems([updated], CancellationToken.None);

        await using var context = await Contexts.CreateDbContextAsync();
        var row = await context.BaseItems.SingleAsync(e => e.Id == itemId);

        Assert.Equal("A Agência (renomeada)", row.Name);
    }

    [Fact]
    public async Task SaveItems_SavingTwoDistinctItems_KeepsBothRows()
    {
        MariaDbTestEnvironment.SkipUnlessConfigured();
        var persistence = new ItemPersistenceService(
            Contexts,
            CreateAppHost(),
            NullLogger<ItemPersistenceService>.Instance);

        // Two series that share a name but not a year: the pair the identification fix is about. They
        // must remain two rows.
        var firstId = Guid.NewGuid();
        var secondId = Guid.NewGuid();
        persistence.SaveItems(
            [
                CreateSeries(firstId, "A Agência", 2020, "N:\\Series\\A Agência (2020)"),
                CreateSeries(secondId, "A Agência", 2024, "N:\\Series\\A Agência (2024)")
            ],
            CancellationToken.None);

        await using var context = await Contexts.CreateDbContextAsync();
        var rows = await context.BaseItems
            .Where(e => e.Id == firstId || e.Id == secondId)
            .ToArrayAsync();
        var years = rows.Select(e => e.ProductionYear).OrderBy(e => e).ToArray();

        Assert.True(
            rows.Length == 2,
            $"rows={rows.Length}; years=[{string.Join(",", years.Select(e => e?.ToString(CultureInfo.InvariantCulture) ?? "null"))}]");

        // Identity is per row, and the year is what keeps the two "A Agência" apart. Merging them was
        // the reported bug.
        Assert.Equal(new int?[] { 2020, 2024 }, years);
        Assert.Equal(2, rows.Select(e => e.Path).Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public async Task SaveItems_UpdatingProvidersAcrossDeleteBatchBoundary_RewritesEveryProvider()
    {
        MariaDbTestEnvironment.SkipUnlessConfigured();
        var persistence = new ItemPersistenceService(
            Contexts,
            CreateAppHost(),
            NullLogger<ItemPersistenceService>.Instance);
        var itemIds = Enumerable.Range(0, 1001).Select(_ => Guid.NewGuid()).ToArray();
        var initialItems = itemIds
            .Select((id, index) =>
            {
                var item = CreateSeries(id, $"Batch provider {index}", 2026, $"N:\\Series\\Batch provider {index}");
                item.SetProviderId("BatchAudit", $"old-{index}");
                return item;
            })
            .ToArray();

        persistence.SaveItems(initialItems, CancellationToken.None);

        var updatedItems = initialItems
            .Select((item, index) =>
            {
                var updated = CreateSeries(item.Id, item.Name, item.ProductionYear!.Value, item.Path!);
                updated.SetProviderId("BatchAudit", $"provider-{index}");
                return updated;
            })
            .ToArray();
        persistence.SaveItems(updatedItems, CancellationToken.None);

        await using var context = await Contexts.CreateDbContextAsync();
        var itemIdList = itemIds.ToList();
        var providers = await context.BaseItemProviders
            .Where(provider => itemIdList.Contains(provider.ItemId))
            .ToArrayAsync();

        Assert.Equal(itemIds.Length, providers.Length);
        Assert.Equal(itemIds.Order(), providers.Select(provider => provider.ItemId).Order());
        Assert.Equal(
            Enumerable.Range(0, itemIds.Length).Select(index => $"provider-{index}").Order(StringComparer.Ordinal),
            providers.Select(provider => provider.ProviderValue).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task PeopleValidationTask_QueriesDuplicateGroupsOnceAcrossBatchBoundary()
    {
        MariaDbTestEnvironment.SkipUnlessConfigured();

        var prefix = $"PeopleValidationTask-{Guid.NewGuid():N}-";
        var people = Enumerable.Range(0, 101)
            .SelectMany(index =>
            {
                var name = prefix + index.ToString(CultureInfo.InvariantCulture);
                return new[]
                {
                    new People { Id = Guid.NewGuid(), Name = name, PersonType = "Actor" },
                    new People { Id = Guid.NewGuid(), Name = name, PersonType = "Actor" }
                };
            })
            .ToArray();

        await using (var context = await Contexts.CreateDbContextAsync(TestContext.Current.CancellationToken))
        {
            await context.Peoples.AddRangeAsync(people);
            await context.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        var libraryManager = new Mock<ILibraryManager>();
        libraryManager
            .Setup(manager => manager.ValidatePeopleAsync(It.IsAny<IProgress<double>>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        long catalogReadCommands = 0;
        using var listener = new MeterListener
        {
            InstrumentPublished = (instrument, meterListener) =>
            {
                if (instrument.Meter.Name == Jellyfin.Server.Implementations.Database.DatabaseTelemetryMetrics.MeterName
                    && instrument.Name == "mulletaflix.database.commands")
                {
                    meterListener.EnableMeasurementEvents(instrument);
                }
            }
        };
        listener.SetMeasurementEventCallback<long>((_, measurement, tags, _) =>
        {
            var operation = string.Empty;
            var context = string.Empty;
            foreach (var tag in tags)
            {
                if (tag.Key == "db.operation")
                {
                    operation = tag.Value as string ?? string.Empty;
                }
                else if (tag.Key == "db.context")
                {
                    context = tag.Value as string ?? string.Empty;
                }
            }

            if (operation == "read" && context == "catalog")
            {
                Interlocked.Add(ref catalogReadCommands, measurement);
            }
        });

        try
        {
            var task = new PeopleValidationTask(libraryManager.Object, Mock.Of<ILocalizationManager>(), Contexts);
            listener.Start();
            await task.ExecuteAsync(Mock.Of<IProgress<double>>(), TestContext.Current.CancellationToken);
            listener.Dispose();

            await using var context = await Contexts.CreateDbContextAsync(TestContext.Current.CancellationToken);
            var remaining = await context.Peoples
                .Where(person => person.Name.StartsWith(prefix))
                .GroupBy(person => new { person.Name, person.PersonType })
                .Select(group => group.Count())
                .ToArrayAsync();

            Assert.Equal(101, remaining.Length);
            Assert.All(remaining, count => Assert.Equal(1, count));
            Assert.Equal(1, Interlocked.Read(ref catalogReadCommands));
        }
        finally
        {
#pragma warning disable xUnit1051 // Cleanup must remain available after test cancellation.
            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await using var context = await Contexts.CreateDbContextAsync(cleanup.Token);
            await context.Peoples
                .Where(person => person.Name.StartsWith(prefix))
                .ExecuteDeleteAsync(cleanup.Token);
#pragma warning restore xUnit1051
        }

        libraryManager.Verify(
            manager => manager.ValidatePeopleAsync(It.IsAny<IProgress<double>>(), It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task UserProfileImage_CanBeDeletedAndRecreatedWithGeneratedIdentity()
    {
        MariaDbTestEnvironment.SkipUnlessConfigured();

        var userId = Guid.NewGuid();
        int originalImageId;
        var username = "avatar-rollback-" + userId.ToString("N", CultureInfo.InvariantCulture);

        await using (var context = await UserContexts.CreateDbContextAsync())
        {
            var user = new User(username, "test-authentication", "test-password-reset")
            {
                ProfileImage = new ImageInfo("avatars/original.png"),
            };
            user.Id = userId;
            context.Users.Add(user);
            await context.SaveChangesAsync();
            originalImageId = user.ProfileImage!.Id;
        }

        await using (var context = await UserContexts.CreateDbContextAsync())
        {
            var user = await context.Users.Include(entity => entity.ProfileImage)
                .SingleAsync(entity => entity.Id == userId);
            Assert.NotNull(user.ProfileImage);

            context.Remove(user.ProfileImage);
            await context.SaveChangesAsync();
            user.ProfileImage = null;
            await context.SaveChangesAsync();
        }

        await using (var context = await UserContexts.CreateDbContextAsync())
        {
            var user = await context.Users.Include(entity => entity.ProfileImage)
                .SingleAsync(entity => entity.Id == userId);
            Assert.Null(user.ProfileImage);

            user.ProfileImage = new ImageInfo("avatars/restored.png");
            await context.SaveChangesAsync();
        }

        await using (var context = await UserContexts.CreateDbContextAsync())
        {
            var restoredUser = await context.Users.Include(entity => entity.ProfileImage)
                .SingleAsync(entity => entity.Id == userId);

            Assert.NotNull(restoredUser.ProfileImage);
            Assert.NotEqual(originalImageId, restoredUser.ProfileImage.Id);
            Assert.True(restoredUser.ProfileImage.Id > 0);
            Assert.Equal("avatars/restored.png", restoredUser.ProfileImage.Path);
            Assert.Equal(userId, restoredUser.ProfileImage.UserId);
            Assert.False(await context.Set<ImageInfo>().AnyAsync(image => image.Id == originalImageId));
        }
    }

    /// <summary>
    /// Reproduces the shape that was failing in production while the library refreshed a series.
    /// </summary>
    /// <returns>A task.</returns>
    /// <remarks>
    /// The live stack (server 12.0.69, 2,355 occurrences in 72 minutes, ~75 per minute) was:
    /// <c>BaseItem.UpdateToRepositoryAsync</c> → <c>LibraryManager.UpdateItemsAsync</c> →
    /// <c>SeriesMetadataService.RefreshMetadata</c> → <c>Folder.RefreshChildMetadata</c> →
    /// <c>RefreshAllMetadataForContainer</c> → <c>SaveBaseItemEntities</c> →
    /// <c>IdentityMap.ThrowIdentityConflict</c>. The re-save of an <em>existing child</em> is the
    /// interesting part: a child carries all four kinds of row that the mapper wires back to the
    /// <c>BaseItemEntity</c> instance it just built (providers, images, locked fields, trailer types),
    /// and the row that throws is the one whose navigation still points at the fresh instance while a
    /// different instance with the same key is already tracked.
    /// <para>
    /// Keeping the assertions on the child rows — not just "it did not throw" — is deliberate: the
    /// failure mode was a save that aborted, and a test that only checks for the absence of an
    /// exception would still pass if the rows silently stopped being written.
    /// </para>
    /// </remarks>
    [Fact]
    public async Task SaveItems_RefreshingAnExistingEpisodeUnderASavedSeries_RewritesTheChildRows()
    {
        MariaDbTestEnvironment.SkipUnlessConfigured();
        var persistence = new ItemPersistenceService(
            Contexts,
            CreateAppHost(),
            NullLogger<ItemPersistenceService>.Instance);

        var seriesId = Guid.NewGuid();
        var seasonId = Guid.NewGuid();
        var episodeId = Guid.NewGuid();
        var path = "N:\\Series\\A Agência (2020)";

        persistence.SaveItems([CreateSeries(seriesId, "A Agência", 2020, path)], CancellationToken.None);
        persistence.SaveItems([CreateSeason(seasonId, seriesId, 1)], CancellationToken.None);

        persistence.SaveItems(
            [CreateEpisode(episodeId, seriesId, seasonId, "Piloto")],
            CancellationToken.None);

        // The refresh: the same episode comes back with changed metadata and all of its child rows.
        var refreshed = CreateEpisode(episodeId, seriesId, seasonId, "Piloto (renomeado)");
        refreshed.SetProviderId("DramaBox", "42000002641");
        refreshed.LockedFields = [MetadataField.Name];
        refreshed.AddImage(new ItemImageInfo
        {
            Path = path + "\\poster.jpg",
            Type = ImageType.Primary,
            DateModified = DateTime.UtcNow
        });

        persistence.SaveItems([refreshed], CancellationToken.None);

        await using var context = await Contexts.CreateDbContextAsync();
        var row = await context.BaseItems.SingleAsync(e => e.Id == episodeId);
        var providers = await context.BaseItemProviders.Where(e => e.ItemId == episodeId).ToArrayAsync();
        var images = await context.BaseItemImageInfos.Where(e => e.ItemId == episodeId).ToArrayAsync();
        var locked = await context.BaseItemMetadataFields.Where(e => e.ItemId == episodeId).ToArrayAsync();

        Assert.Equal("Piloto (renomeado)", row.Name);
        Assert.Equal(seriesId, row.SeriesId);
        Assert.Equal("DramaBox", Assert.Single(providers).ProviderId);
        Assert.Equal(ImageInfoImageType.Primary, Assert.Single(images).ImageType);
        Assert.Equal(MetadataField.Name, (MetadataField)Assert.Single(locked).Id);
    }

    [Fact]
    public async Task GetLatestItemList_Music_UsesMariaDbSubqueryAndDeduplicatesAlbums()
    {
        MariaDbTestEnvironment.SkipUnlessConfigured();
        var now = new DateTime(2026, 10, 27, 12, 0, 0, DateTimeKind.Utc);
        var olderAlbum = new BaseItemEntity
        {
            Id = Guid.NewGuid(),
            Type = typeof(MusicAlbum).FullName!,
            Name = "Older album",
            DateCreated = now.AddDays(-1),
            IsFolder = true
        };
        var newerAlbum = new BaseItemEntity
        {
            Id = Guid.NewGuid(),
            Type = typeof(MusicAlbum).FullName!,
            Name = "Newer album",
            DateCreated = now,
            IsFolder = true
        };
        var matchingTracks = new[]
        {
            CreateAudioEntity("Track one", now.AddHours(-1)),
            CreateAudioEntity("Track two", now.AddHours(-2)),
            CreateAudioEntity("Track three", now.AddDays(-2))
        };

        await using (var context = await Contexts.CreateDbContextAsync())
        {
            context.BaseItems.AddRange([olderAlbum, newerAlbum, .. matchingTracks]);
            context.AncestorIds.AddRange(
                new AncestorId { ParentItemId = newerAlbum.Id, ItemId = matchingTracks[0].Id, ParentItem = newerAlbum, Item = matchingTracks[0] },
                new AncestorId { ParentItemId = newerAlbum.Id, ItemId = matchingTracks[1].Id, ParentItem = newerAlbum, Item = matchingTracks[1] },
                new AncestorId { ParentItemId = olderAlbum.Id, ItemId = matchingTracks[2].Id, ParentItem = olderAlbum, Item = matchingTracks[2] });
            await context.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        var itemTypeLookup = new Mock<IItemTypeLookup>();
        itemTypeLookup.Setup(lookup => lookup.BaseItemKindNames)
            .Returns(new Dictionary<BaseItemKind, string>
            {
                { BaseItemKind.Audio, typeof(Audio).FullName! },
                { BaseItemKind.MusicAlbum, typeof(MusicAlbum).FullName! }
            });
        var repository = new BaseItemRepository(
            Contexts,
            Mock.Of<IServerApplicationHost>(),
            itemTypeLookup.Object,
            Mock.Of<IServerConfigurationManager>(manager => manager.Configuration == new ServerConfiguration()),
            NullLogger<BaseItemRepository>.Instance);

        var result = repository.GetLatestItemList(
            new InternalItemsQuery
            {
                IncludeItemTypes = [BaseItemKind.Audio],
                Limit = 2
            },
            CollectionType.music);

        Assert.Equal([newerAlbum.Id, olderAlbum.Id], result.Select(item => item.Id));
    }

    private static BaseItemEntity CreateAudioEntity(string name, DateTime dateCreated)
    {
        return new BaseItemEntity
        {
            Id = Guid.NewGuid(),
            Type = typeof(Audio).FullName!,
            Name = name,
            DateCreated = dateCreated,
            IsFolder = false
        };
    }

    /// <summary>
    /// Reproduces the people update that broke in production after the E-4 optimisation.
    /// </summary>
    /// <remarks>
    /// The optimisation moved the <c>Peoples</c> lookup to the database by filtering on the indexed
    /// <c>Name</c> column, but wrote the call as <c>candidateNames.Contains(e.Name)</c>. The compiler then
    /// binds to <c>MemoryExtensions.Contains(ReadOnlySpan&lt;string&gt;, string)</c> instead of
    /// <c>Enumerable.Contains</c>, and EF cannot turn that into a query parameter: every call threw
    /// "GenericArguments[1], 'System.ReadOnlySpan`1[System.String]' ... violates the constraint of type
    /// parameter 'TRet'" while evaluating the parameter expression, which surfaced as 1,389 failed
    /// library operations in the hour and a half after the server was restarted. This test calls the real
    /// repository against real MariaDB, so the span overload would fail it again.
    /// </remarks>
    [Fact]
    public void UpdatePeople_WithAPersonThatAlreadyExists_DoesNotFailWhileEvaluatingTheQuery()
    {
        MariaDbTestEnvironment.SkipUnlessConfigured();
        var persistence = new ItemPersistenceService(
            Contexts,
            CreateAppHost(),
            NullLogger<ItemPersistenceService>.Instance);

        var itemId = Guid.NewGuid();
        persistence.SaveItems([CreateSeries(itemId, "A Agência", 2020, "N:\\Series\\A Agência (2020)")], CancellationToken.None);

        // The concrete ItemTypeLookup lives in Emby.Server.Implementations, which this test project does
        // not reference; UpdatePeople does not consult it, so a mock is enough to construct the repository.
        var repository = new PeopleRepository(Contexts, Mock.Of<IItemTypeLookup>());
        var people = new List<PersonInfo> { new PersonInfo { Name = "Ana Moreira", Type = PersonKind.Actor } };

        // First call inserts the person; the second one has to find it through the database filter, which
        // is the branch that used to throw.
        repository.UpdatePeople(itemId, people);
        repository.UpdatePeople(itemId, people);

        using var context = Contexts.CreateDbContext();
        var person = context.Peoples.Single(e => e.Name == "Ana Moreira");
        var maps = context.PeopleBaseItemMap.Where(e => e.ItemId == itemId && e.PeopleId == person.Id).ToArray();

        // The second call must reuse the row instead of inserting a duplicate.
        Assert.Single(maps);
    }

    [Fact]
    public void UpdatePeople_RoleCasingChange_UpdatesExistingMapping()
    {
        MariaDbTestEnvironment.SkipUnlessConfigured();
        var persistence = new ItemPersistenceService(
            Contexts,
            CreateAppHost(),
            NullLogger<ItemPersistenceService>.Instance);

        var itemId = Guid.NewGuid();
        persistence.SaveItems([CreateSeries(itemId, "Elenco com papel atualizado", 2026, "N:\\Series\\Elenco com papel atualizado")], CancellationToken.None);

        var repository = new PeopleRepository(Contexts, Mock.Of<IItemTypeLookup>());
        repository.UpdatePeople(itemId, [new PersonInfo { Name = "Pessoa com papel", Role = "Diretor", Type = PersonKind.Actor }]);
        repository.UpdatePeople(itemId, [new PersonInfo { Name = "Pessoa com papel", Role = "diretor", Type = PersonKind.Actor }]);

        using var context = Contexts.CreateDbContext();
        var mapping = Assert.Single(context.PeopleBaseItemMap.Where(e => e.ItemId == itemId));
        Assert.Equal("diretor", mapping.Role);
    }

    [Fact]
    public async Task UpdatePeople_RollsBackRoleReplacementWhenInsertFails()
    {
        MariaDbTestEnvironment.SkipUnlessConfigured();
        var cancellationToken = TestContext.Current.CancellationToken;
        var persistence = new ItemPersistenceService(
            Contexts,
            CreateAppHost(),
            NullLogger<ItemPersistenceService>.Instance);

        var itemId = Guid.NewGuid();
        persistence.SaveItems([CreateSeries(itemId, "Rollback de elenco", 2026, "N:\\Series\\Rollback de elenco")], CancellationToken.None);

        var repository = new PeopleRepository(Contexts, Mock.Of<IItemTypeLookup>());
        repository.UpdatePeople(itemId, [new PersonInfo { Name = "Pessoa com papel", Role = "Diretor", Type = PersonKind.Actor }]);

        await using (var context = await Contexts.CreateDbContextAsync(cancellationToken))
        {
            await context.Database.OpenConnectionAsync(cancellationToken);
            await using var command = context.Database.GetDbConnection().CreateCommand();
            command.CommandText = "CREATE TRIGGER `TestPeopleMapReject` BEFORE INSERT ON `PeopleBaseItemMap` "
                + "FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'forced integration-test failure';";
            await command.ExecuteNonQueryAsync(cancellationToken);
        }

        try
        {
            Assert.Throws<DbUpdateException>(() => repository.UpdatePeople(
                itemId,
                [new PersonInfo { Name = "Pessoa com papel", Role = "diretor", Type = PersonKind.Actor }]));
        }
        finally
        {
            await using var context = await Contexts.CreateDbContextAsync(cancellationToken);
            await context.Database.ExecuteSqlRawAsync("DROP TRIGGER IF EXISTS TestPeopleMapReject;", cancellationToken);
        }

        using var verify = Contexts.CreateDbContext();
        var mapping = Assert.Single(verify.PeopleBaseItemMap.Where(e => e.ItemId == itemId));
        Assert.Equal("Diretor", mapping.Role);
    }

    [Fact]
    public async Task UpdatePeople_ConcurrentUpdatesForSameItem_DoNotInsertDuplicateMappings()
    {
        MariaDbTestEnvironment.SkipUnlessConfigured();
        var persistence = new ItemPersistenceService(
            Contexts,
            CreateAppHost(),
            NullLogger<ItemPersistenceService>.Instance);

        var itemId = Guid.NewGuid();
        persistence.SaveItems([CreateSeries(itemId, "Concorrência de elenco", 2026, "N:\\Series\\Concorrência de elenco")], CancellationToken.None);
        var repository = new PeopleRepository(Contexts, Mock.Of<IItemTypeLookup>());
        var seedPerson = new PersonInfo { Name = "Pessoa Concorrente", Type = PersonKind.Actor };
        repository.UpdatePeople(itemId, [seedPerson]);
        var writes = Enumerable.Range(0, 8)
            .Select(_ => Task.Run(() => repository.UpdatePeople(itemId, [new PersonInfo { Name = seedPerson.Name, Type = seedPerson.Type }])));

        await Task.WhenAll(writes);

        using var context = Contexts.CreateDbContext();
        var person = context.Peoples.Single(e => e.Name == "Pessoa Concorrente");
        var maps = context.PeopleBaseItemMap.Where(e => e.ItemId == itemId && e.PeopleId == person.Id).ToArray();
        Assert.Single(maps);
    }

    [Fact]
    public async Task UpdatePeople_RetriesWholeTransactionAfterMariaDbLockWaitTimeout()
    {
        MariaDbTestEnvironment.SkipUnlessConfigured();
        var cancellationToken = TestContext.Current.CancellationToken;
        var persistence = new ItemPersistenceService(
            Contexts,
            CreateAppHost(),
            NullLogger<ItemPersistenceService>.Instance);

        var itemId = Guid.NewGuid();
        persistence.SaveItems([CreateSeries(itemId, "Retry de elenco", 2026, "N:\\Series\\Retry de elenco")], CancellationToken.None);

        var repository = new PeopleRepository(Contexts, Mock.Of<IItemTypeLookup>());
        repository.UpdatePeople(itemId, [new PersonInfo { Name = "Pessoa com lock", Role = "Diretor", Type = PersonKind.Actor }]);

        var retryLogger = new PeopleRetryLogger();
        repository = new PeopleRepository(Contexts, Mock.Of<IItemTypeLookup>(), retryLogger);
        var previousTimeout = await SetMariaDbLockWaitTimeoutAsync(1, cancellationToken);
        try
        {
            var lockContext = await Contexts.CreateDbContextAsync(cancellationToken);
            await using (lockContext.ConfigureAwait(false))
            {
                await lockContext.Database.OpenConnectionAsync(cancellationToken);
                await using var lockTransaction = await lockContext.Database.BeginTransactionAsync(cancellationToken);
                _ = await lockContext.PeopleBaseItemMap
                    .FromSqlInterpolated($"SELECT * FROM `PeopleBaseItemMap` WHERE `ItemId` = {itemId} FOR UPDATE")
                    .AsNoTracking()
                    .SingleAsync(cancellationToken);

                var saveTask = Task.Run(
                    () => repository.UpdatePeople(itemId, [new PersonInfo { Name = "Pessoa com lock", Role = "Produtor", Type = PersonKind.Actor }]),
                    cancellationToken);
                Exception? retrySignalError = null;
                try
                {
                    await retryLogger.RetryObserved.WaitAsync(TimeSpan.FromSeconds(15), cancellationToken);
                }
                catch (Exception exception)
                {
                    retrySignalError = exception;
                }
                finally
                {
                    await lockTransaction.RollbackAsync(CancellationToken.None);
                }

                if (retrySignalError is not null)
                {
                    try
                    {
                        await saveTask;
                    }
                    catch
                    {
                        // The retry-signal assertion below is the primary failure for this path.
                    }

                    Assert.Fail($"UpdatePeople did not enter the whole-operation retry path: {retrySignalError.Message}");
                }

                await saveTask;
                Assert.Equal(1, retryLogger.RetryCount);
            }
        }
        finally
        {
            _ = await SetMariaDbLockWaitTimeoutAsync(previousTimeout, CancellationToken.None);
        }

        using var context = Contexts.CreateDbContext();
        var mapping = Assert.Single(context.PeopleBaseItemMap.Where(e => e.ItemId == itemId));
        Assert.Equal("Produtor", mapping.Role);
    }

    [Fact]
    public async Task UpdatePeople_ConcurrentUpdatesForDifferentItems_ReuseTheSamePersonRow()
    {
        MariaDbTestEnvironment.SkipUnlessConfigured();
        var persistence = new ItemPersistenceService(
            Contexts,
            CreateAppHost(),
            NullLogger<ItemPersistenceService>.Instance);

        var itemIds = new[] { Guid.NewGuid(), Guid.NewGuid() };
        persistence.SaveItems(
        [
            CreateSeries(itemIds[0], "Elenco compartilhado A", 2026, "N:\\Series\\Elenco compartilhado A"),
            CreateSeries(itemIds[1], "Elenco compartilhado B", 2026, "N:\\Series\\Elenco compartilhado B")
        ],
        CancellationToken.None);

        var repository = new PeopleRepository(Contexts, Mock.Of<IItemTypeLookup>());
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var writes = Enumerable.Range(0, 16)
            .Select(index => Task.Run(async () =>
            {
                await start.Task;
                repository.UpdatePeople(itemIds[index % itemIds.Length], [new PersonInfo { Name = "Pessoa compartilhada", Type = PersonKind.Actor }]);
            }));

        start.SetResult();
        await Task.WhenAll(writes);

        using var context = Contexts.CreateDbContext();
        var person = Assert.Single(context.Peoples.Where(e => e.Name == "Pessoa compartilhada" && e.PersonType == PersonKind.Actor.ToString()));
        foreach (var itemId in itemIds)
        {
            var mapping = Assert.Single(context.PeopleBaseItemMap.Where(e => e.ItemId == itemId));
            Assert.Equal(person.Id, mapping.PeopleId);
        }
    }

    [Fact]
    public async Task SaveItems_RescanningUnchangedImages_PreservesRowsAndOnlyReplacesChangedMetadata()
    {
        MariaDbTestEnvironment.SkipUnlessConfigured();
        var persistence = new ItemPersistenceService(
            Contexts,
            CreateAppHost(),
            NullLogger<ItemPersistenceService>.Instance);

        var itemId = Guid.NewGuid();
        const string path = "N:\\Movies\\Example (2024)";
        var initial = CreateSeries(itemId, "Example", 2024, path);
        initial.AddImage(CreateImage("poster.jpg", "pt-br"));
        persistence.SaveItems([initial], CancellationToken.None);

        Guid originalImageId;
        await using (var context = await Contexts.CreateDbContextAsync())
        {
            originalImageId = (await context.BaseItemImageInfos.SingleAsync(e => e.ItemId == itemId)).Id;
        }

        var unchangedRescan = CreateSeries(itemId, "Example", 2024, path);
        unchangedRescan.AddImage(CreateImage("poster.jpg", "pt-br"));
        persistence.SaveItems([unchangedRescan], CancellationToken.None);

        await using (var context = await Contexts.CreateDbContextAsync())
        {
            var unchangedImage = await context.BaseItemImageInfos.SingleAsync(e => e.ItemId == itemId);
            Assert.Equal(originalImageId, unchangedImage.Id);
            Assert.Equal("pt-br", unchangedImage.Language);
        }

        var changedRescan = CreateSeries(itemId, "Example", 2024, path);
        changedRescan.AddImage(CreateImage("poster.jpg", "en"));
        persistence.SaveItems([changedRescan], CancellationToken.None);

        await using (var context = await Contexts.CreateDbContextAsync())
        {
            var changedImage = await context.BaseItemImageInfos.SingleAsync(e => e.ItemId == itemId);
            Assert.NotEqual(originalImageId, changedImage.Id);
            Assert.Equal("en", changedImage.Language);
        }
    }

    [Fact]
    public async Task SaveImagesAsync_PersistsLocalizedImagesAndIsIdempotent()
    {
        MariaDbTestEnvironment.SkipUnlessConfigured();
        var cancellationToken = TestContext.Current.CancellationToken;
        var persistence = new ItemPersistenceService(
            Contexts,
            CreateAppHost(),
            NullLogger<ItemPersistenceService>.Instance);

        var itemId = Guid.NewGuid();
        const string path = "N:\\Movies\\Localized image persistence (2026)";
        persistence.SaveItems([CreateSeries(itemId, "Localized image persistence", 2026, path)], cancellationToken);

        var portugueseItem = CreateSeries(itemId, "Localized image persistence", 2026, path);
        portugueseItem.AddImage(CreateImage("poster.jpg", "pt-br"));
        await persistence.SaveImagesAsync(portugueseItem, cancellationToken);

        Guid firstImageId;
        await using (var context = await Contexts.CreateDbContextAsync())
        {
            var storedImage = await context.BaseItemImageInfos.SingleAsync(image => image.ItemId == itemId);
            firstImageId = storedImage.Id;
            Assert.Equal("pt-br", storedImage.Language);
            Assert.Equal("TheMovieDb", storedImage.ProviderName);
        }

        var unchangedItem = CreateSeries(itemId, "Localized image persistence", 2026, path);
        unchangedItem.AddImage(CreateImage("poster.jpg", "pt-br"));
        await persistence.SaveImagesAsync(unchangedItem, cancellationToken);

        await using (var context = await Contexts.CreateDbContextAsync())
        {
            var unchangedImage = await context.BaseItemImageInfos.SingleAsync(image => image.ItemId == itemId);
            Assert.Equal(firstImageId, unchangedImage.Id);
        }

        var updatedItem = CreateSeries(itemId, "Localized image persistence", 2026, path);
        updatedItem.AddImage(CreateImage("poster.jpg", "en"));
        await persistence.SaveImagesAsync(updatedItem, cancellationToken);

        await using (var context = await Contexts.CreateDbContextAsync())
        {
            var updatedImage = await context.BaseItemImageInfos.SingleAsync(image => image.ItemId == itemId);
            Assert.NotEqual(firstImageId, updatedImage.Id);
            Assert.Equal("en", updatedImage.Language);
        }
    }

    [Fact]
    public async Task SaveImagesAsync_RollsBackDeletedImagesWhenInsertFails()
    {
        MariaDbTestEnvironment.SkipUnlessConfigured();
        var cancellationToken = TestContext.Current.CancellationToken;
        var persistence = new ItemPersistenceService(
            Contexts,
            CreateAppHost(),
            NullLogger<ItemPersistenceService>.Instance);

        var itemId = Guid.NewGuid();
        var initialItem = CreateSeries(itemId, "Rollback de imagens", 2026, "N:\\Movies\\Rollback de imagens");
        initialItem.AddImage(CreateImage("old/poster.jpg", "pt-br"));
        persistence.SaveItems([initialItem], cancellationToken);

        Guid originalImageId;
        await using (var context = await Contexts.CreateDbContextAsync(cancellationToken))
        {
            originalImageId = await context.BaseItemImageInfos
                .Where(image => image.ItemId == itemId)
                .Select(image => image.Id)
                .SingleAsync(cancellationToken);

            await context.Database.OpenConnectionAsync(cancellationToken);
            await using var command = context.Database.GetDbConnection().CreateCommand();
            command.CommandText = "CREATE TRIGGER `TestImageReject` BEFORE INSERT ON `BaseItemImageInfos` "
                + "FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'forced integration-test failure';";
            await command.ExecuteNonQueryAsync(cancellationToken);
        }

        try
        {
            var replacement = CreateSeries(itemId, "Rollback de imagens", 2026, "N:\\Movies\\Rollback de imagens");
            replacement.AddImage(CreateImage("new/poster.jpg", "en"));
            await Assert.ThrowsAsync<DbUpdateException>(() => persistence.SaveImagesAsync(replacement, cancellationToken));
        }
        finally
        {
            await using var context = await Contexts.CreateDbContextAsync(cancellationToken);
            await context.Database.ExecuteSqlRawAsync("DROP TRIGGER IF EXISTS TestImageReject;", cancellationToken);
        }

        await using var verify = await Contexts.CreateDbContextAsync(cancellationToken);
        var image = await verify.BaseItemImageInfos.SingleAsync(entry => entry.ItemId == itemId, cancellationToken);
        Assert.Equal(originalImageId, image.Id);
        Assert.Equal("old/poster.jpg", image.Path);
        Assert.Equal("pt-br", image.Language);
    }

    [Fact]
    public async Task SaveImagesAsync_RetriesWholeTransactionAfterMariaDbLockWaitTimeout()
    {
        MariaDbTestEnvironment.SkipUnlessConfigured();
        var cancellationToken = TestContext.Current.CancellationToken;
        var itemId = Guid.NewGuid();
        const string path = "N:\\Movies\\Image lock retry (2026)";
        var initialItem = CreateSeries(itemId, "Image lock retry", 2026, path);
        initialItem.AddImage(CreateImage("old/poster.jpg", "pt-br"));
        new ItemPersistenceService(Contexts, CreateAppHost(), NullLogger<ItemPersistenceService>.Instance)
            .SaveItems([initialItem], cancellationToken);

        var previousTimeout = await SetMariaDbLockWaitTimeoutAsync(1, cancellationToken);
        try
        {
            var lockContext = await Contexts.CreateDbContextAsync(cancellationToken);
            await using (lockContext.ConfigureAwait(false))
            {
                await lockContext.Database.OpenConnectionAsync(cancellationToken);
                await using var lockTransaction = await lockContext.Database
                    .BeginTransactionAsync(cancellationToken);
                _ = await lockContext.BaseItemImageInfos
                    .FromSqlInterpolated($"SELECT * FROM `BaseItemImageInfos` WHERE `ItemId` = {itemId} FOR UPDATE")
                    .AsNoTracking()
                    .SingleAsync(cancellationToken);

                var retryLogger = new ImageRetryLogger();
                var persistence = new ItemPersistenceService(Contexts, CreateAppHost(), retryLogger);
                var replacement = CreateSeries(itemId, "Image lock retry", 2026, path);
                replacement.AddImage(CreateImage("new/poster.jpg", "pt-br"));
                var saveTask = persistence.SaveImagesAsync(replacement, cancellationToken);

                Exception? retrySignalError = null;
                try
                {
                    await retryLogger.RetryObserved.WaitAsync(TimeSpan.FromSeconds(15), cancellationToken)
                        ;
                }
                catch (Exception exception)
                {
                    retrySignalError = exception;
                }
                finally
                {
                    await lockTransaction.RollbackAsync(CancellationToken.None);
                }

                if (retrySignalError is not null)
                {
                    try
                    {
                        await saveTask;
                    }
                    catch
                    {
                        // The retry-signal assertion below is the primary failure for this path.
                    }

                    Assert.Fail($"SaveImagesAsync did not enter the whole-operation retry path: {retrySignalError.Message}");
                }

                await saveTask;
                Assert.Equal(1, retryLogger.RetryCount);
            }

            await using var verify = await Contexts.CreateDbContextAsync(cancellationToken);
            var image = await verify.BaseItemImageInfos.SingleAsync(entry => entry.ItemId == itemId, cancellationToken);
            Assert.Equal("new/poster.jpg", image.Path);
            Assert.Equal("pt-br", image.Language);
        }
        finally
        {
            _ = await SetMariaDbLockWaitTimeoutAsync(previousTimeout, CancellationToken.None);
        }
    }

    [Fact]
    public async Task SaveUserDataAsync_RollsBackUpdatedKeysWhenInsertFails()
    {
        MariaDbTestEnvironment.SkipUnlessConfigured();
        var cancellationToken = TestContext.Current.CancellationToken;
        const string providerKey = "tvdb-userdata-rollback";
        var item = CreateSeries(Guid.NewGuid(), "Rollback de progresso", 2026, "N:\\Series\\Rollback de progresso");
        item.SetProviderId("Tvdb", providerKey);
        item.SetProviderId("Imdb", "imdb-userdata-rollback");
        new ItemPersistenceService(Contexts, CreateAppHost(), NullLogger<ItemPersistenceService>.Instance)
            .SaveItems([item], cancellationToken);

        var userId = Guid.NewGuid();
        var username = "userdata-rollback-" + userId.ToString("N", CultureInfo.InvariantCulture);
        await using (var seedUsers = await UserContexts.CreateDbContextAsync(cancellationToken))
        {
            var seededUser = new MulletaFlix.Database.Implementations.Entities.User(username, "test-authentication", "test-password-reset");
            seededUser.Id = userId;
            seedUsers.Users.Add(seededUser);
            await seedUsers.SaveChangesAsync(cancellationToken);
        }

        MulletaFlix.Database.Implementations.Entities.User user;
        await using (var users = await UserContexts.CreateDbContextAsync(cancellationToken))
        {
            user = await users.Users.SingleAsync(entry => entry.Id == userId, cancellationToken);
        }

        await using (var context = await Contexts.CreateDbContextAsync(cancellationToken))
        {
            context.UserData.Add(new UserData
            {
                ItemId = item.Id,
                UserId = user.Id,
                CustomDataKey = providerKey,
                PlayCount = 2,
                Played = false,
                IsFavorite = false,
                Item = null,
                User = null
            });
            context.UserData.Add(new UserData
            {
                ItemId = item.Id,
                UserId = user.Id,
                CustomDataKey = "imdb-userdata-rollback",
                PlayCount = 2,
                Played = false,
                IsFavorite = false,
                Item = null,
                User = null
            });
            await context.SaveChangesAsync(cancellationToken);
        }

        var userDataManager = new UserDataManager(
            _services!.GetRequiredService<IServerConfigurationManager>(),
            Contexts);
        var savedEventCount = 0;
        userDataManager.UserDataSaved += (_, _) => savedEventCount++;

        var request = userDataManager.GetUserDataBatch([item], user)[item.Id];
        request.Key = providerKey;
        request.PlayCount = 9;
        request.Played = true;
        request.IsFavorite = true;
        await AssertMariaDbInsertFailureAsync(
            "UserData",
            "TestUserDataReject",
            () => userDataManager.SaveUserDataAsync(
                user,
                item,
                request,
                UserDataSaveReason.PlaybackProgress,
                cancellationToken),
            cancellationToken);

        Assert.Equal(providerKey, request.Key);

        await using var verify = await Contexts.CreateDbContextAsync(cancellationToken);
        var savedRows = await verify.UserData
            .Where(entry => entry.ItemId == item.Id && entry.UserId == user.Id)
            .ToListAsync(cancellationToken);

        Assert.Equal(2, savedRows.Count);
        Assert.All(savedRows, savedRow =>
        {
            Assert.Contains(savedRow.CustomDataKey, new[] { providerKey, "imdb-userdata-rollback" });
            Assert.Equal(2, savedRow.PlayCount);
            Assert.False(savedRow.Played);
            Assert.False(savedRow.IsFavorite);
        });
        Assert.Equal(0, savedEventCount);
    }

    [Fact]
    public async Task SaveImagesAsync_ConcurrentWritesForSameItem_DoNotMixImageSets()
    {
        MariaDbTestEnvironment.SkipUnlessConfigured();
        var cancellationToken = TestContext.Current.CancellationToken;
        var persistence = new ItemPersistenceService(
            Contexts,
            CreateAppHost(),
            NullLogger<ItemPersistenceService>.Instance);

        var itemId = Guid.NewGuid();
        const string itemPath = "N:\\Movies\\Concurrent image persistence (2026)";
        persistence.SaveItems([CreateSeries(itemId, "Concurrent image persistence", 2026, itemPath)], cancellationToken);

        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var writes = Enumerable.Range(0, 20).Select(async index =>
        {
            var variant = index % 2 == 0 ? "variant-a" : "variant-b";
            var item = CreateSeries(itemId, "Concurrent image persistence", 2026, itemPath);
            item.AddImage(CreateImage($"{variant}/poster.jpg", variant));
            item.AddImage(CreateImage($"{variant}/backdrop.jpg", variant));
            await gate.Task;
            await persistence.SaveImagesAsync(item, cancellationToken);
        });

        gate.SetResult();
        await Task.WhenAll(writes);

        await using var context = await Contexts.CreateDbContextAsync(cancellationToken);
        var storedImages = await context.BaseItemImageInfos
            .Where(image => image.ItemId == itemId)
            .ToArrayAsync(cancellationToken);

        Assert.Equal(2, storedImages.Length);
        Assert.Single(storedImages.Select(image => image.Language).Distinct());
        Assert.Single(storedImages.Select(image => image.Path.Split('/')[0]).Distinct());
    }

    [Fact]
    public async Task SaveImagesAsync_UsesLatestImagesAfterWaitingForConcurrentSaveItems()
    {
        MariaDbTestEnvironment.SkipUnlessConfigured();
        var cancellationToken = TestContext.Current.CancellationToken;
        var initialPersistence = new ItemPersistenceService(
            Contexts,
            CreateAppHost(),
            NullLogger<ItemPersistenceService>.Instance);

        var itemId = Guid.NewGuid();
        const string itemPath = "N:\\Movies\\Concurrent image refresh (2026)";
        var initialItem = CreateSeries(itemId, "Concurrent image refresh", 2026, itemPath);
        initialItem.AddImage(CreateImage("save-items/poster.jpg", "save-items"));
        initialItem.AddImage(CreateImage("save-items/backdrop.jpg", "save-items"));
        initialPersistence.SaveItems([initialItem], cancellationToken);

        var blockingFactory = new BlockingDbContextFactory(Contexts);
        var persistence = new ItemPersistenceService(
            blockingFactory,
            CreateAppHost(),
            NullLogger<ItemPersistenceService>.Instance);
        var saveItems = CreateSeries(itemId, "Concurrent image refresh", 2026, itemPath);
        saveItems.AddImage(CreateImage("save-items/poster.jpg", "save-items"));
        saveItems.AddImage(CreateImage("save-items/backdrop.jpg", "save-items"));
        var saveImages = CreateSeries(itemId, "Concurrent image refresh", 2026, itemPath);
        saveImages.AddImage(CreateImage("save-images/poster.jpg", "save-images"));
        saveImages.AddImage(CreateImage("save-images/backdrop.jpg", "save-images"));

        var saveItemsTask = Task.Run(() => persistence.SaveItems([saveItems], cancellationToken), cancellationToken);
        Task? saveImagesTask = null;
        var saveImagesReachedFactoryBeforeRelease = false;
        try
        {
            await blockingFactory.SynchronousCreateEntered.Task.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken);
            saveImagesTask = persistence.SaveImagesAsync(saveImages, cancellationToken);
            saveImages.AddImage(CreateImage("save-images/latest-after-wait.jpg", "save-images"));
            saveImagesReachedFactoryBeforeRelease = blockingFactory.AsynchronousCreateEntered.Task.IsCompleted;

            blockingFactory.ReleaseSynchronousCreate();
            await saveItemsTask.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken);
            blockingFactory.ReleaseAsynchronousCreate();
            await saveImagesTask.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken);
        }
        finally
        {
            blockingFactory.ReleaseSynchronousCreate();
            blockingFactory.ReleaseAsynchronousCreate();
            await saveItemsTask.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken);
            if (saveImagesTask is not null)
            {
                await saveImagesTask.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken);
            }
        }

        Assert.False(
            saveImagesReachedFactoryBeforeRelease,
            "SaveImagesAsync must wait for SaveItems to release the same item lock before opening a database context.");

        await using var context = await Contexts.CreateDbContextAsync(cancellationToken);
        var storedImages = await context.BaseItemImageInfos
            .Where(image => image.ItemId == itemId)
            .ToArrayAsync(cancellationToken);

        var storedSet = storedImages
            .Select(image => (image.Path, image.Language))
            .OrderBy(image => image.Path)
            .ToArray();
        var expectedSet = new[]
        {
            ("save-images/backdrop.jpg", "save-images"),
            ("save-images/latest-after-wait.jpg", "save-images"),
            ("save-images/poster.jpg", "save-images")
        };
        Assert.Equal(expectedSet, storedSet);
    }

    [Fact]
    public async Task SaveItems_RescanningTrailerWithSameTypes_PreservesTheStoredTypeSet()
    {
        MariaDbTestEnvironment.SkipUnlessConfigured();
        var persistence = new ItemPersistenceService(
            Contexts,
            CreateAppHost(),
            NullLogger<ItemPersistenceService>.Instance);

        var itemId = Guid.NewGuid();
        const string path = "N:\\Movies\\Example Trailer (2024).mkv";
        var initial = CreateTrailer(itemId, path, TrailerType.LocalTrailer, TrailerType.Archive);
        persistence.SaveItems([initial], CancellationToken.None);

        await using (var context = await Contexts.CreateDbContextAsync())
        {
            await context.Database.ExecuteSqlRawAsync(
                "CREATE TABLE TestTrailerTypeWriteAudit (EventType VARCHAR(6) NOT NULL) ENGINE=InnoDB;");
            await context.Database.ExecuteSqlRawAsync(
                "CREATE TRIGGER TestTrailerTypeInsertAudit AFTER INSERT ON BaseItemTrailerTypes "
                + "FOR EACH ROW INSERT INTO TestTrailerTypeWriteAudit (EventType) VALUES ('INSERT');");
            await context.Database.ExecuteSqlRawAsync(
                "CREATE TRIGGER TestTrailerTypeDeleteAudit AFTER DELETE ON BaseItemTrailerTypes "
                + "FOR EACH ROW INSERT INTO TestTrailerTypeWriteAudit (EventType) VALUES ('DELETE');");
        }

        try
        {
            var reorderedRescan = CreateTrailer(itemId, path, TrailerType.Archive, TrailerType.LocalTrailer);
            persistence.SaveItems([reorderedRescan], CancellationToken.None);

            await using (var context = await Contexts.CreateDbContextAsync())
            {
                Assert.Equal(0, await CountTrailerTypeAuditWritesAsync(context));
                var storedTypeIds = await context.BaseItemTrailerTypes
                    .Where(e => e.ItemId == itemId)
                    .Select(e => e.Id)
                    .OrderBy(id => id)
                    .ToArrayAsync();

                Assert.Equal(
                    new[] { (int)TrailerType.Archive, (int)TrailerType.LocalTrailer }.OrderBy(id => id),
                    storedTypeIds);
            }

            var changedRescan = CreateTrailer(itemId, path, TrailerType.Archive, TrailerType.ComingSoonToDvd);
            persistence.SaveItems([changedRescan], CancellationToken.None);

            await using (var context = await Contexts.CreateDbContextAsync())
            {
                Assert.True(await CountTrailerTypeAuditWritesAsync(context) > 0);
                var storedTypeIds = await context.BaseItemTrailerTypes
                    .Where(e => e.ItemId == itemId)
                    .Select(e => e.Id)
                    .OrderBy(id => id)
                    .ToArrayAsync();

                Assert.Equal(
                    new[] { (int)TrailerType.Archive, (int)TrailerType.ComingSoonToDvd }.OrderBy(id => id),
                    storedTypeIds);
            }
        }
        finally
        {
            await using var context = await Contexts.CreateDbContextAsync();
            await context.Database.ExecuteSqlRawAsync("DROP TRIGGER IF EXISTS TestTrailerTypeInsertAudit;");
            await context.Database.ExecuteSqlRawAsync("DROP TRIGGER IF EXISTS TestTrailerTypeDeleteAudit;");
            await context.Database.ExecuteSqlRawAsync("DROP TABLE IF EXISTS TestTrailerTypeWriteAudit;");
        }
    }

    [Fact]
    public async Task SaveMediaAttachments_ReplacesExistingSetAndEmptyInputClearsIt()
    {
        MariaDbTestEnvironment.SkipUnlessConfigured();
        var cancellationToken = TestContext.Current.CancellationToken;
        var itemId = Guid.NewGuid();
        var persistence = new ItemPersistenceService(
            Contexts,
            CreateAppHost(),
            NullLogger<ItemPersistenceService>.Instance);
        persistence.SaveItems([CreateSeries(itemId, "Anexos de teste", 2026, "N:\\Series\\Anexos de teste")], CancellationToken.None);

        var repository = new MediaAttachmentRepository(Contexts);
        repository.SaveMediaAttachments(
            itemId,
            [new MediaAttachment { Index = 1, FileName = "old.bin", MimeType = "application/old" }],
            CancellationToken.None);

        await using (var context = await Contexts.CreateDbContextAsync(cancellationToken))
        {
            await context.Database.ExecuteSqlRawAsync(
                "CREATE TRIGGER TestMediaAttachmentReject BEFORE INSERT ON AttachmentStreamInfos "
                + "FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'forced integration-test failure';",
                cancellationToken);
        }

        try
        {
            await Assert.ThrowsAsync<DbUpdateException>(() => repository.SaveMediaAttachmentsAsync(
                itemId,
                [new MediaAttachment { Index = 2, FileName = "force-failure.bin", MimeType = "application/octet-stream" }],
                cancellationToken));
        }
        finally
        {
            using var context = Contexts.CreateDbContext();
            context.Database.ExecuteSqlRaw("DROP TRIGGER IF EXISTS TestMediaAttachmentReject;");
        }

        var afterFailedReplace = repository.GetMediaAttachments(new MediaAttachmentQuery { ItemId = itemId });
        Assert.Collection(
            afterFailedReplace,
            attachment =>
            {
                Assert.Equal(1, attachment.Index);
                Assert.Equal("old.bin", attachment.FileName);
            });

        await repository.SaveMediaAttachmentsAsync(
            itemId,
            [
                new MediaAttachment { Index = 2, FileName = "cover.bin", MimeType = "application/cover" },
                new MediaAttachment { Index = 3, FileName = "font.ttf", MimeType = "font/ttf" }
            ],
            cancellationToken);

        var saved = repository.GetMediaAttachments(new MediaAttachmentQuery { ItemId = itemId })
            .OrderBy(attachment => attachment.Index)
            .Select(attachment => (attachment.Index, attachment.FileName, attachment.MimeType));
        Assert.Equal(
            new[] { (2, "cover.bin", "application/cover"), (3, "font.ttf", "font/ttf") },
            saved);

        repository.SaveMediaAttachments(itemId, [], CancellationToken.None);
        Assert.Empty(repository.GetMediaAttachments(new MediaAttachmentQuery { ItemId = itemId }));
    }

    [Fact]
    public async Task SaveMediaStreamsAsync_RollsBackFailedReplacement()
    {
        MariaDbTestEnvironment.SkipUnlessConfigured();
        var cancellationToken = TestContext.Current.CancellationToken;
        var itemId = Guid.NewGuid();
        var persistence = new ItemPersistenceService(
            Contexts,
            CreateAppHost(),
            NullLogger<ItemPersistenceService>.Instance);
        persistence.SaveItems([CreateSeries(itemId, "Streams de teste", 2026, "N:\\Series\\Streams de teste")], CancellationToken.None);

        var retryLogger = new MediaStreamRetryLogger();
        var repository = new MediaStreamRepository(Contexts, CreateAppHost(), Mock.Of<ILocalizationManager>(), retryLogger);
        await repository.SaveMediaStreamsAsync(
            itemId,
            [new MediaStream { Index = 0, Type = MediaStreamType.Video, Codec = "h264" }],
            cancellationToken);

        await AssertMariaDbInsertFailureAsync(
            "MediaStreamInfos",
            "TestMediaStreamReject",
            () => repository.SaveMediaStreamsAsync(
                itemId,
                [new MediaStream { Index = 1, Type = MediaStreamType.Video, Codec = "hevc" }],
                cancellationToken),
            cancellationToken);
        Assert.Equal(0, retryLogger.RetryCount);

        var afterFailedReplace = repository.GetMediaStreams(new MediaStreamQuery { ItemId = itemId });
        var previous = Assert.Single(afterFailedReplace);
        Assert.Equal(0, previous.Index);
        Assert.Equal("h264", previous.Codec);

        await repository.SaveMediaStreamsAsync(
            itemId,
            [new MediaStream { Index = 1, Type = MediaStreamType.Video, Codec = "hevc" }],
            cancellationToken);
        var saved = Assert.Single(repository.GetMediaStreams(new MediaStreamQuery { ItemId = itemId }));
        Assert.Equal(1, saved.Index);
        Assert.Equal("hevc", saved.Codec);
    }

    [Fact]
    public async Task SaveMediaStreamsAsync_RetriesWholeTransactionAfterMariaDbLockWaitTimeout()
    {
        MariaDbTestEnvironment.SkipUnlessConfigured();
        var cancellationToken = TestContext.Current.CancellationToken;
        var itemId = Guid.NewGuid();
        var persistence = new ItemPersistenceService(
            Contexts,
            CreateAppHost(),
            NullLogger<ItemPersistenceService>.Instance);
        persistence.SaveItems([CreateSeries(itemId, "Retry de streams", 2026, "N:\\Series\\Retry de streams")], CancellationToken.None);

        var repository = new MediaStreamRepository(
            Contexts,
            CreateAppHost(),
            Mock.Of<ILocalizationManager>(),
            NullLogger<MediaStreamRepository>.Instance);
        await repository.SaveMediaStreamsAsync(
            itemId,
            [new MediaStream { Index = 0, Type = MediaStreamType.Video, Codec = "h264" }],
            cancellationToken);

        var retryLogger = new MediaStreamRetryLogger();
        repository = new MediaStreamRepository(Contexts, CreateAppHost(), Mock.Of<ILocalizationManager>(), retryLogger);
        var previousTimeout = await SetMariaDbLockWaitTimeoutAsync(1, cancellationToken);
        try
        {
            var lockContext = await Contexts.CreateDbContextAsync(cancellationToken);
            await using (lockContext.ConfigureAwait(false))
            {
                await lockContext.Database.OpenConnectionAsync(cancellationToken);
                await using var lockTransaction = await lockContext.Database
                    .BeginTransactionAsync(cancellationToken);
                _ = await lockContext.MediaStreamInfos
                    .FromSqlInterpolated($"SELECT * FROM `MediaStreamInfos` WHERE `ItemId` = {itemId} FOR UPDATE")
                    .AsNoTracking()
                    .SingleAsync(cancellationToken);

                var saveTask = repository.SaveMediaStreamsAsync(
                    itemId,
                    [new MediaStream { Index = 1, Type = MediaStreamType.Video, Codec = "hevc" }],
                    cancellationToken);
                Exception? retrySignalError = null;
                try
                {
                    await retryLogger.RetryObserved.WaitAsync(TimeSpan.FromSeconds(15), cancellationToken);
                }
                catch (Exception exception)
                {
                    retrySignalError = exception;
                }
                finally
                {
                    await lockTransaction.RollbackAsync(CancellationToken.None);
                }

                if (retrySignalError is not null)
                {
                    try
                    {
                        await saveTask;
                    }
                    catch
                    {
                        // The retry-signal assertion below is the primary failure for this path.
                    }

                    Assert.Fail($"SaveMediaStreamsAsync did not enter the whole-operation retry path: {retrySignalError.Message}");
                }

                await saveTask;
                Assert.Equal(1, retryLogger.RetryCount);
            }
        }
        finally
        {
            _ = await SetMariaDbLockWaitTimeoutAsync(previousTimeout, CancellationToken.None);
        }

        var saved = Assert.Single(repository.GetMediaStreams(new MediaStreamQuery { ItemId = itemId }));
        Assert.Equal(1, saved.Index);
        Assert.Equal("hevc", saved.Codec);
    }

    [Fact]
    public async Task SaveChaptersAsync_RollsBackFailedReplacement()
    {
        MariaDbTestEnvironment.SkipUnlessConfigured();
        var cancellationToken = TestContext.Current.CancellationToken;
        var itemId = Guid.NewGuid();
        var persistence = new ItemPersistenceService(
            Contexts,
            CreateAppHost(),
            NullLogger<ItemPersistenceService>.Instance);
        persistence.SaveItems([CreateSeries(itemId, "Capítulos de teste", 2026, "N:\\Series\\Capítulos de teste")], CancellationToken.None);

        var repository = new ChapterRepository(Contexts, Mock.Of<IImageProcessor>());
        await repository.SaveChaptersAsync(
            itemId,
            [new ChapterInfo { StartPositionTicks = 10, Name = "Capítulo antigo" }],
            cancellationToken);

        await AssertMariaDbInsertFailureAsync(
            "Chapters",
            "TestChapterReject",
            () => repository.SaveChaptersAsync(
                itemId,
                [new ChapterInfo { StartPositionTicks = 20, Name = "Capítulo novo" }],
                cancellationToken),
            cancellationToken);

        var previous = Assert.Single(repository.GetChapters(itemId));
        Assert.Equal(10, previous.StartPositionTicks);
        Assert.Equal("Capítulo antigo", previous.Name);

        await repository.SaveChaptersAsync(
            itemId,
            [new ChapterInfo { StartPositionTicks = 20, Name = "Capítulo novo" }],
            cancellationToken);
        var saved = Assert.Single(repository.GetChapters(itemId));
        Assert.Equal(20, saved.StartPositionTicks);
        Assert.Equal("Capítulo novo", saved.Name);
    }

    [Fact]
    public async Task SaveChaptersAsync_RetriesWholeTransactionAfterMariaDbLockWaitTimeout()
    {
        MariaDbTestEnvironment.SkipUnlessConfigured();
        var cancellationToken = TestContext.Current.CancellationToken;
        var itemId = Guid.NewGuid();
        var persistence = new ItemPersistenceService(
            Contexts,
            CreateAppHost(),
            NullLogger<ItemPersistenceService>.Instance);
        persistence.SaveItems([CreateSeries(itemId, "Retry de capítulos", 2026, "N:\\Series\\Retry de capítulos")], CancellationToken.None);

        var repository = new ChapterRepository(Contexts, Mock.Of<IImageProcessor>());
        await repository.SaveChaptersAsync(
            itemId,
            [new ChapterInfo { StartPositionTicks = 10, Name = "Capítulo antigo" }],
            cancellationToken);

        var retryLogger = new ChapterRetryLogger();
        repository = new ChapterRepository(Contexts, Mock.Of<IImageProcessor>(), retryLogger);
        var previousTimeout = await SetMariaDbLockWaitTimeoutAsync(1, cancellationToken);
        try
        {
            var lockContext = await Contexts.CreateDbContextAsync(cancellationToken);
            await using (lockContext.ConfigureAwait(false))
            {
                await lockContext.Database.OpenConnectionAsync(cancellationToken);
                await using var lockTransaction = await lockContext.Database.BeginTransactionAsync(cancellationToken);
                _ = await lockContext.Chapters
                    .FromSqlInterpolated($"SELECT * FROM `Chapters` WHERE `ItemId` = {itemId} FOR UPDATE")
                    .AsNoTracking()
                    .SingleAsync(cancellationToken);

                var saveTask = repository.SaveChaptersAsync(
                    itemId,
                    [new ChapterInfo { StartPositionTicks = 20, Name = "Capítulo novo" }],
                    cancellationToken);
                Exception? retrySignalError = null;
                try
                {
                    await retryLogger.RetryObserved.WaitAsync(TimeSpan.FromSeconds(15), cancellationToken);
                }
                catch (Exception exception)
                {
                    retrySignalError = exception;
                }
                finally
                {
                    await lockTransaction.RollbackAsync(CancellationToken.None);
                }

                if (retrySignalError is not null)
                {
                    try
                    {
                        await saveTask;
                    }
                    catch
                    {
                        // The retry-signal assertion below is the primary failure for this path.
                    }

                    Assert.Fail($"SaveChaptersAsync did not enter the whole-operation retry path: {retrySignalError.Message}");
                }

                await saveTask;
                Assert.Equal(1, retryLogger.RetryCount);
            }
        }
        finally
        {
            _ = await SetMariaDbLockWaitTimeoutAsync(previousTimeout, CancellationToken.None);
        }

        var saved = Assert.Single(repository.GetChapters(itemId));
        Assert.Equal(20, saved.StartPositionTicks);
        Assert.Equal("Capítulo novo", saved.Name);
    }

    [Fact]
    public async Task SaveChapters_RetriesWholeTransactionAfterMariaDbLockWaitTimeout()
    {
        MariaDbTestEnvironment.SkipUnlessConfigured();
        var cancellationToken = TestContext.Current.CancellationToken;
        var itemId = Guid.NewGuid();
        var persistence = new ItemPersistenceService(
            Contexts,
            CreateAppHost(),
            NullLogger<ItemPersistenceService>.Instance);
        persistence.SaveItems([CreateSeries(itemId, "Retry síncrono de capítulos", 2026, "N:\\Series\\Retry síncrono de capítulos")], CancellationToken.None);

        var repository = new ChapterRepository(Contexts, Mock.Of<IImageProcessor>());
        repository.SaveChapters(itemId, [new ChapterInfo { StartPositionTicks = 10, Name = "Capítulo antigo" }]);

        var retryLogger = new ChapterRetryLogger();
        repository = new ChapterRepository(Contexts, Mock.Of<IImageProcessor>(), retryLogger);
        var previousTimeout = await SetMariaDbLockWaitTimeoutAsync(1, cancellationToken);
        try
        {
            var lockContext = await Contexts.CreateDbContextAsync(cancellationToken);
            await using (lockContext.ConfigureAwait(false))
            {
                await lockContext.Database.OpenConnectionAsync(cancellationToken);
                await using var lockTransaction = await lockContext.Database.BeginTransactionAsync(cancellationToken);
                _ = await lockContext.Chapters
                    .FromSqlInterpolated($"SELECT * FROM `Chapters` WHERE `ItemId` = {itemId} FOR UPDATE")
                    .AsNoTracking()
                    .SingleAsync(cancellationToken);

                var saveTask = Task.Run(
                    () => repository.SaveChapters(itemId, [new ChapterInfo { StartPositionTicks = 20, Name = "Capítulo novo" }]),
                    cancellationToken);
                Exception? retrySignalError = null;
                try
                {
                    await retryLogger.RetryObserved.WaitAsync(TimeSpan.FromSeconds(15), cancellationToken);
                }
                catch (Exception exception)
                {
                    retrySignalError = exception;
                }
                finally
                {
                    await lockTransaction.RollbackAsync(CancellationToken.None);
                }

                if (retrySignalError is not null)
                {
                    try
                    {
                        await saveTask;
                    }
                    catch
                    {
                        // The retry-signal assertion below is the primary failure for this path.
                    }

                    Assert.Fail($"SaveChapters did not enter the whole-operation retry path: {retrySignalError.Message}");
                }

                await saveTask;
                Assert.Equal(1, retryLogger.RetryCount);
            }
        }
        finally
        {
            _ = await SetMariaDbLockWaitTimeoutAsync(previousTimeout, CancellationToken.None);
        }

        var saved = Assert.Single(repository.GetChapters(itemId));
        Assert.Equal(20, saved.StartPositionTicks);
        Assert.Equal("Capítulo novo", saved.Name);
    }

    [Fact]
    public async Task SaveKeyframeDataAsync_RetriesWholeTransactionAfterMariaDbLockWaitTimeout()
    {
        MariaDbTestEnvironment.SkipUnlessConfigured();
        var cancellationToken = TestContext.Current.CancellationToken;
        var itemId = Guid.NewGuid();
        var persistence = new ItemPersistenceService(
            Contexts,
            CreateAppHost(),
            NullLogger<ItemPersistenceService>.Instance);
        persistence.SaveItems([CreateSeries(itemId, "Retry de keyframes", 2026, "N:\\Series\\Retry de keyframes")], CancellationToken.None);

        var repository = new KeyframeRepository(Contexts);
        await repository.SaveKeyframeDataAsync(
            itemId,
            new MulletaFlix.MediaEncoding.Keyframes.KeyframeData(100, [10, 20]),
            cancellationToken);

        var retryLogger = new KeyframeRetryLogger();
        repository = new KeyframeRepository(Contexts, retryLogger);
        var previousTimeout = await SetMariaDbLockWaitTimeoutAsync(1, cancellationToken);
        try
        {
            var lockContext = await Contexts.CreateDbContextAsync(cancellationToken);
            await using (lockContext.ConfigureAwait(false))
            {
                await lockContext.Database.OpenConnectionAsync(cancellationToken);
                await using var lockTransaction = await lockContext.Database.BeginTransactionAsync(cancellationToken);
                _ = await lockContext.KeyframeData
                    .FromSqlInterpolated($"SELECT * FROM `KeyframeData` WHERE `ItemId` = {itemId} FOR UPDATE")
                    .AsNoTracking()
                    .SingleAsync(cancellationToken);

                var saveTask = repository.SaveKeyframeDataAsync(
                    itemId,
                    new MulletaFlix.MediaEncoding.Keyframes.KeyframeData(200, [30, 40]),
                    cancellationToken);
                Exception? retrySignalError = null;
                try
                {
                    await retryLogger.RetryObserved.WaitAsync(TimeSpan.FromSeconds(15), cancellationToken);
                }
                catch (Exception exception)
                {
                    retrySignalError = exception;
                }
                finally
                {
                    await lockTransaction.RollbackAsync(CancellationToken.None);
                }

                if (retrySignalError is not null)
                {
                    try
                    {
                        await saveTask;
                    }
                    catch
                    {
                        // The retry-signal assertion below is the primary failure for this path.
                    }

                    Assert.Fail($"SaveKeyframeDataAsync did not enter the whole-operation retry path: {retrySignalError.Message}");
                }

                await saveTask;
                Assert.Equal(1, retryLogger.RetryCount);
            }
        }
        finally
        {
            _ = await SetMariaDbLockWaitTimeoutAsync(previousTimeout, CancellationToken.None);
        }

        var saved = Assert.Single(repository.GetKeyframeData(itemId));
        Assert.Equal(200, saved.TotalDuration);
        Assert.Equal(new long[] { 30, 40 }, saved.KeyframeTicks);
    }

    [Fact]
    public async Task SaveKeyframeDataAsync_RollsBackFailedReplacement()
    {
        MariaDbTestEnvironment.SkipUnlessConfigured();
        var cancellationToken = TestContext.Current.CancellationToken;
        var itemId = Guid.NewGuid();
        var persistence = new ItemPersistenceService(
            Contexts,
            CreateAppHost(),
            NullLogger<ItemPersistenceService>.Instance);
        persistence.SaveItems([CreateSeries(itemId, "Keyframes de teste", 2026, "N:\\Series\\Keyframes de teste")], CancellationToken.None);

        var repository = new KeyframeRepository(Contexts);
        await repository.SaveKeyframeDataAsync(
            itemId,
            new MulletaFlix.MediaEncoding.Keyframes.KeyframeData(100, [10, 20]),
            cancellationToken);

        await AssertMariaDbInsertFailureAsync(
            "KeyframeData",
            "TestKeyframeReject",
            () => repository.SaveKeyframeDataAsync(
                itemId,
                new MulletaFlix.MediaEncoding.Keyframes.KeyframeData(200, [30, 40]),
                cancellationToken),
            cancellationToken);

        var previous = Assert.Single(repository.GetKeyframeData(itemId));
        Assert.Equal(100, previous.TotalDuration);
        Assert.Equal(new long[] { 10, 20 }, previous.KeyframeTicks);

        await repository.SaveKeyframeDataAsync(
            itemId,
            new MulletaFlix.MediaEncoding.Keyframes.KeyframeData(200, [30, 40]),
            cancellationToken);
        var saved = Assert.Single(repository.GetKeyframeData(itemId));
        Assert.Equal(200, saved.TotalDuration);
        Assert.Equal(new long[] { 30, 40 }, saved.KeyframeTicks);
    }

    private async Task AssertMariaDbInsertFailureAsync(
        string tableName,
        string triggerName,
        Func<Task> saveAction,
        CancellationToken cancellationToken)
    {
        await using (var context = await Contexts.CreateDbContextAsync(cancellationToken))
        {
            await context.Database.OpenConnectionAsync(cancellationToken);
            await using var command = context.Database.GetDbConnection().CreateCommand();
            command.CommandText = $"CREATE TRIGGER `{triggerName}` BEFORE INSERT ON `{tableName}` "
                + "FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'forced integration-test failure';";
            await command.ExecuteNonQueryAsync(cancellationToken);
        }

        try
        {
            await Assert.ThrowsAsync<DbUpdateException>(saveAction);
        }
        finally
        {
            using var context = Contexts.CreateDbContext();
            context.Database.OpenConnection();
            using var command = context.Database.GetDbConnection().CreateCommand();
            command.CommandText = $"DROP TRIGGER IF EXISTS `{triggerName}`;";
            command.ExecuteNonQuery();
        }
    }

    private static async Task<int> CountTrailerTypeAuditWritesAsync(MulletaFlixDbContext context)
    {
        await context.Database.OpenConnectionAsync();
        await using var command = context.Database.GetDbConnection().CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM TestTrailerTypeWriteAudit;";
        var result = await command.ExecuteScalarAsync();
        return Convert.ToInt32(result, CultureInfo.InvariantCulture);
    }

    private static Trailer CreateTrailer(Guid id, string path, params TrailerType[] trailerTypes)
    {
        return new Trailer
        {
            Id = id,
            Name = "Example Trailer (2024)",
            Path = path,
            DateCreated = DateTime.UtcNow,
            TrailerTypes = trailerTypes
        };
    }

    /// <summary>
    /// Builds a season under a series.
    /// </summary>
    /// <param name="id">Season id.</param>
    /// <param name="seriesId">Parent series id.</param>
    /// <param name="indexNumber">Season number.</param>
    /// <returns>The season.</returns>
    private static Season CreateSeason(Guid id, Guid seriesId, int indexNumber)
    {
        return new Season
        {
            Id = id,
            Name = "Temporada " + indexNumber.ToString(CultureInfo.InvariantCulture),
            SeriesId = seriesId,
            ParentId = seriesId,
            IndexNumber = indexNumber,
            DateCreated = DateTime.UtcNow
        };
    }

    /// <summary>
    /// Builds an episode under a season.
    /// </summary>
    /// <param name="id">Episode id.</param>
    /// <param name="seriesId">Series id.</param>
    /// <param name="seasonId">Season id.</param>
    /// <param name="name">Episode name.</param>
    /// <returns>The episode.</returns>
    private static Episode CreateEpisode(Guid id, Guid seriesId, Guid seasonId, string name)
    {
        return new Episode
        {
            Id = id,
            Name = name,
            SeriesId = seriesId,
            SeasonId = seasonId,
            ParentId = seasonId,
            IndexNumber = 1,
            ParentIndexNumber = 1,
            Path = "N:\\Series\\A Agência (2020)\\Season 1\\S01E01.mkv",
            DateCreated = DateTime.UtcNow
        };
    }

    /// <summary>
    /// Builds the entity the persistence service actually accepts.
    /// </summary>
    /// <param name="id">Item id.</param>
    /// <param name="name">Item name.</param>
    /// <param name="year">Production year.</param>
    /// <param name="path">Item path.</param>
    /// <returns>The item.</returns>
    /// <remarks>
    /// Note the trap this test had to work around: <c>SaveItems</c> reads as
    /// <c>IReadOnlyList&lt;BaseItemDto&gt;</c> in the implementation, but the file aliases that name to
    /// <see cref="MediaBrowser.Controller.Entities.BaseItem"/> (<c>using BaseItemDto =
    /// MediaBrowser.Controller.Entities.BaseItem;</c>), so the parameter is an entity and not
    /// <c>MediaBrowser.Model.Dto.BaseItemDto</c>. Passing the model DTO does not compile.
    /// </remarks>
    private static Series CreateSeries(Guid id, string name, int year, string path)
    {
        return new Series
        {
            Id = id,
            Name = name,
            ProductionYear = year,
            Path = path,
            DateCreated = DateTime.UtcNow
        };
    }

    private static ItemImageInfo CreateImage(string path, string language)
    {
        return new ItemImageInfo
        {
            Path = path,
            Type = ImageType.Primary,
            DateModified = new DateTime(2026, 10, 1, 0, 0, 0, DateTimeKind.Utc),
            ProviderName = "TheMovieDb",
            Language = language
        };
    }

    /// <summary>
    /// Builds the host the mapper needs to keep paths intact.
    /// </summary>
    /// <returns>The application host.</returns>
    /// <remarks>
    /// <c>BaseItemMapper.Map</c> stores <c>appHost.ReverseVirtualPath(dto.Path)</c>. A bare
    /// <c>Mock.Of&lt;IServerApplicationHost&gt;()</c> answers that with null, which nulls the Path of every
    /// saved row: the first version of the second test then saw one distinct path across two rows and
    /// looked like a merge bug in the persistence path, when the rows were in fact correct.
    /// </remarks>
    private static IServerApplicationHost CreateAppHost()
    {
        var appHost = new Mock<IServerApplicationHost>();
        appHost.Setup(host => host.ReverseVirtualPath(It.IsAny<string>())).Returns((string path) => path);
        return appHost.Object;
    }

    private static MySqlConnector.MySqlConnectionStringBuilder CreateApplicationConnection(
        MySqlConnector.MySqlConnectionStringBuilder adminConnection,
        string databaseName,
        string userName,
        string password)
    {
        try
        {
            using var connection = new MySqlConnector.MySqlConnection(adminConnection.ConnectionString);
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"CREATE DATABASE `{databaseName}`;";
            command.ExecuteNonQuery();
            command.CommandText = $"CREATE USER '{userName}'@'127.0.0.1' IDENTIFIED BY '{password}';";
            command.ExecuteNonQuery();
            command.CommandText = $"GRANT ALL PRIVILEGES ON `{databaseName}`.* TO '{userName}'@'127.0.0.1';";
            command.ExecuteNonQuery();
        }
        catch
        {
            DropTestDatabase(databaseName, userName);
            throw;
        }

        return new MySqlConnector.MySqlConnectionStringBuilder(adminConnection.ConnectionString)
        {
            Database = databaseName,
            UserID = userName,
            Password = password,
        };
    }

    private LockWaitTimeoutDbContextFactory CreateLockWaitTimeoutContextFactory(string connectionString)
    {
        var repositoryOptions = new DbContextOptionsBuilder<MulletaFlixDbContext>()
            .UseMySql(connectionString, ServerVersion.AutoDetect(connectionString))
            .AddInterceptors(new LockWaitTimeoutConnectionInterceptor())
            .Options;
        return new LockWaitTimeoutDbContextFactory(
            repositoryOptions,
            _services!.GetRequiredService<IMulletaFlixDatabaseProvider>(),
            _services.GetRequiredService<IEntityFrameworkCoreLockingBehavior>());
    }

    private static async Task ReleaseLockAndWaitForReplacementAsync(
        MySqlConnector.MySqlTransaction? blockerTransaction,
        MySqlConnector.MySqlConnection? blocker,
        bool lockReleased,
        Task? replacement)
    {
        if (blockerTransaction is not null && !lockReleased)
        {
            await blockerTransaction.RollbackAsync(CancellationToken.None);
        }

        if (replacement is not null && !replacement.IsCompleted)
        {
            try
            {
                await replacement.WaitAsync(TimeSpan.FromSeconds(15), CancellationToken.None);
            }
            catch
            {
                // Preserve the original test failure; the MariaDB instance is disposable.
            }
        }

        if (blockerTransaction is not null)
        {
            await blockerTransaction.DisposeAsync();
        }

        if (blocker is not null)
        {
            await blocker.DisposeAsync();
        }
    }

    private static void DropTestDatabase(string databaseName, string userName)
    {
        using var connection = new MySqlConnector.MySqlConnection(MariaDbTestEnvironment.GetAdminConnection().ConnectionString);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = $"DROP DATABASE IF EXISTS `{databaseName}`;";
        command.ExecuteNonQuery();
        command.CommandText = $"DROP USER IF EXISTS '{userName}'@'127.0.0.1';";
        command.ExecuteNonQuery();
    }

    private sealed class RetryWarningLogger<T> : ILogger<T>
    {
        private readonly TaskCompletionSource<string> _warning;

        public RetryWarningLogger(TaskCompletionSource<string> warning) => _warning = warning;

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull
            => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel == LogLevel.Warning;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel == LogLevel.Warning)
            {
                var message = formatter(state, exception);
                if (message.StartsWith("Retrying ", StringComparison.Ordinal))
                {
                    _warning.TrySetResult(message);
                }
            }
        }
    }

    private sealed class LockWaitTimeoutConnectionInterceptor : DbConnectionInterceptor
    {
        public override void ConnectionOpened(DbConnection connection, ConnectionEndEventData eventData)
        {
            using var command = connection.CreateCommand();
            command.CommandText = "SET SESSION innodb_lock_wait_timeout = 1";
            command.ExecuteNonQuery();
        }

        public override async Task ConnectionOpenedAsync(
            DbConnection connection,
            ConnectionEndEventData eventData,
            CancellationToken cancellationToken = default)
        {
            await using var command = connection.CreateCommand();
            command.CommandText = "SET SESSION innodb_lock_wait_timeout = 1";
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
    }

    private sealed class LockWaitTimeoutDbContextFactory : IDbContextFactory<MulletaFlixDbContext>
    {
        private readonly DbContextOptions<MulletaFlixDbContext> _options;
        private readonly IMulletaFlixDatabaseProvider _databaseProvider;
        private readonly IEntityFrameworkCoreLockingBehavior _lockingBehavior;

        public LockWaitTimeoutDbContextFactory(
            DbContextOptions<MulletaFlixDbContext> options,
            IMulletaFlixDatabaseProvider databaseProvider,
            IEntityFrameworkCoreLockingBehavior lockingBehavior)
        {
            _options = options;
            _databaseProvider = databaseProvider;
            _lockingBehavior = lockingBehavior;
        }

        public MulletaFlixDbContext CreateDbContext()
            => new(_options, NullLogger<MulletaFlixDbContext>.Instance, _databaseProvider, _lockingBehavior);

        public Task<MulletaFlixDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(CreateDbContext());
        }
    }

    private static ServiceProvider BuildServices(MySqlConnector.MySqlConnectionStringBuilder applicationConnection, string databaseName)
    {
        var services = new ServiceCollection();
        services.AddLogging(builder => builder.SetMinimumLevel(LogLevel.Warning));

        var configuration = new DatabaseConfigurationOptions
        {
            DatabaseType = "MulletaFlix-MySQL",
            LockingBehavior = DatabaseLockingBehaviorTypes.NoLock,
            CustomProviderOptions = new CustomDatabaseOptions
            {
                PluginName = string.Empty,
                PluginAssembly = string.Empty,
                ConnectionString = string.Empty,
                Options =
                [
                    new CustomDatabaseOption { Key = "server", Value = applicationConnection.Server },
                    new CustomDatabaseOption { Key = "port", Value = applicationConnection.Port.ToString(CultureInfo.InvariantCulture) },
                    new CustomDatabaseOption { Key = "user", Value = applicationConnection.UserID },
                    new CustomDatabaseOption { Key = "password", Value = applicationConnection.Password },

                    // Keeps the tests off the server's own schema. Without this the provider defaults
                    // to DatabaseNames.Main, which is the live database.
                    new CustomDatabaseOption { Key = "database", Value = databaseName },
                ],
            },
        };

        var configurationManager = new Mock<IServerConfigurationManager>();
        var applicationPaths = new Mock<IServerApplicationPaths>();
        applicationPaths.Setup(paths => paths.ProgramDataPath).Returns(Path.GetTempPath());
        applicationPaths.Setup(paths => paths.InternalMetadataPath).Returns(Path.Combine(Path.GetTempPath(), databaseName, "metadata"));
        configurationManager.Setup(manager => manager.ApplicationPaths).Returns(applicationPaths.Object);
        configurationManager.Setup(manager => manager.GetConfiguration("database")).Returns(configuration);
        configurationManager.Setup(manager => manager.Configuration).Returns(new ServerConfiguration());
        services.AddSingleton(configurationManager.Object);

        services.AddMulletaFlixDbContext(
            configurationManager.Object,
            new ConfigurationBuilder().Build());

        return services.BuildServiceProvider();
    }

    private async Task<int> SetMariaDbLockWaitTimeoutAsync(int seconds, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(seconds, 1);
        await using var context = await Contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var connectionString = context.Database.GetConnectionString()
            ?? throw new InvalidOperationException("The isolated MariaDB test connection is not configured.");
        await using var connection = new MySqlConnector.MySqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

        await using var getTimeout = new MySqlConnector.MySqlCommand(
            "SELECT @@GLOBAL.innodb_lock_wait_timeout;",
            connection);
        var previous = Convert.ToInt32(
            await getTimeout.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false),
            CultureInfo.InvariantCulture);

        await using var setTimeout = new MySqlConnector.MySqlCommand(
            "SET GLOBAL innodb_lock_wait_timeout = @seconds;",
            connection);
        setTimeout.Parameters.AddWithValue("@seconds", seconds);
        await setTimeout.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        await connection.CloseAsync().ConfigureAwait(false);

        // New physical sessions inherit the updated server value. Clear only this isolated test
        // connection pool, never unrelated MariaDB pools in the test runner.
        MySqlConnector.MySqlConnection.ClearPool(connection);
        return previous;
    }

    private void InitializeUserSchema()
    {
        var configurationManager = _services!.GetRequiredService<IServerConfigurationManager>();
        var appHost = new Mock<IApplicationHost>();
        var passwordResetProvider = new DefaultPasswordResetProvider(configurationManager, appHost.Object);
        var authenticationProvider = new DefaultAuthenticationProvider(
            NullLogger<DefaultAuthenticationProvider>.Instance,
            Mock.Of<ICryptoProvider>());

        using var userManager = new UserManager(
            UserContexts,
            Mock.Of<IEventManager>(),
            Mock.Of<INetworkManager>(),
            appHost.Object,
            Mock.Of<IImageProcessor>(),
            NullLogger<UserManager>.Instance,
            configurationManager,
            [passwordResetProvider],
            [authenticationProvider, new InvalidAuthProvider()]);

        _ = userManager.GetFirstUser();
    }

    private sealed class ImageRetryLogger : ILogger<ItemPersistenceService>
    {
        private readonly TaskCompletionSource _retryObserved = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _retryCount;

        public Task RetryObserved => _retryObserved.Task;

        public int RetryCount => Volatile.Read(ref _retryCount);

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull
            => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (logLevel == LogLevel.Warning
                && formatter(state, exception).Contains("Transient database failure while saving images", StringComparison.Ordinal))
            {
                Interlocked.Increment(ref _retryCount);
                _retryObserved.TrySetResult();
            }
        }
    }

    private sealed class MediaStreamRetryLogger : ILogger<MediaStreamRepository>
    {
        private readonly TaskCompletionSource _retryObserved = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _retryCount;

        public Task RetryObserved => _retryObserved.Task;

        public int RetryCount => Volatile.Read(ref _retryCount);

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull
            => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (logLevel == LogLevel.Warning
                && formatter(state, exception).Contains("Transient MariaDB lock failure while saving media streams", StringComparison.Ordinal))
            {
                Interlocked.Increment(ref _retryCount);
                _retryObserved.TrySetResult();
            }
        }
    }

    private sealed class ChapterRetryLogger : ILogger<ChapterRepository>
    {
        private readonly TaskCompletionSource _retryObserved = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _retryCount;

        public Task RetryObserved => _retryObserved.Task;

        public int RetryCount => Volatile.Read(ref _retryCount);

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull
            => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (logLevel == LogLevel.Warning
                && formatter(state, exception).Contains("Transient MariaDB lock failure while saving chapters", StringComparison.Ordinal))
            {
                Interlocked.Increment(ref _retryCount);
                _retryObserved.TrySetResult();
            }
        }
    }

    private sealed class KeyframeRetryLogger : ILogger<KeyframeRepository>
    {
        private readonly TaskCompletionSource _retryObserved = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _retryCount;

        public Task RetryObserved => _retryObserved.Task;

        public int RetryCount => Volatile.Read(ref _retryCount);

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull
            => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (logLevel == LogLevel.Warning
                && formatter(state, exception).Contains("Transient MariaDB lock failure while saving keyframe data", StringComparison.Ordinal))
            {
                Interlocked.Increment(ref _retryCount);
                _retryObserved.TrySetResult();
            }
        }
    }

    private sealed class PeopleRetryLogger : ILogger<PeopleRepository>
    {
        private readonly TaskCompletionSource _retryObserved = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _retryCount;

        public Task RetryObserved => _retryObserved.Task;

        public int RetryCount => Volatile.Read(ref _retryCount);

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull
            => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (logLevel == LogLevel.Warning
                && formatter(state, exception).Contains("Transient MariaDB lock failure while saving people", StringComparison.Ordinal))
            {
                Interlocked.Increment(ref _retryCount);
                _retryObserved.TrySetResult();
            }
        }
    }

    private sealed class BlockingDbContextFactory : IDbContextFactory<MulletaFlixDbContext>
    {
        private readonly IDbContextFactory<MulletaFlixDbContext> _inner;
        private readonly TaskCompletionSource _allowSynchronousCreate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _allowAsynchronousCreate = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public BlockingDbContextFactory(IDbContextFactory<MulletaFlixDbContext> inner)
        {
            _inner = inner;
        }

        public TaskCompletionSource SynchronousCreateEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource AsynchronousCreateEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public MulletaFlixDbContext CreateDbContext()
        {
            SynchronousCreateEntered.TrySetResult();
            if (!_allowSynchronousCreate.Task.Wait(TimeSpan.FromSeconds(30)))
            {
                throw new TimeoutException("The test did not release the SaveItems context factory.");
            }

            return _inner.CreateDbContext();
        }

        public async Task<MulletaFlixDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default)
        {
            AsynchronousCreateEntered.TrySetResult();
            await _allowAsynchronousCreate.Task.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken);
            return await _inner.CreateDbContextAsync(cancellationToken);
        }

        public void ReleaseSynchronousCreate() => _allowSynchronousCreate.TrySetResult();

        public void ReleaseAsynchronousCreate() => _allowAsynchronousCreate.TrySetResult();
    }
}
