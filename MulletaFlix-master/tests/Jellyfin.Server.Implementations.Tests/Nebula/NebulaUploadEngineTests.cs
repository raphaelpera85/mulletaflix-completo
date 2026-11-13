using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Server.Implementations.Nebula;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Logging.Abstractions;
using MongoDB.Bson;
using Moq;
using MulletaFlix.Server.Implementations.Nebula;
using Xunit;

namespace MulletaFlix.Server.Implementations.Tests.Nebula;

public class NebulaUploadEngineTests
{
    [Fact]
    public void NebulaFileSystemEntry_TimestampsRemainStableAcrossReads()
    {
        var modifiedAt = DateTimeOffset.FromUnixTimeSeconds(1_760_000_000);
        var createdAt = modifiedAt.AddDays(-3);
        var file = new NebulaFileEntry(null!, "file-id", "episode.mkv", 123L, "/Series/Test/episode.mkv", modifiedAt, createdAt);
        var directory = new NebulaDirectoryEntry(null!, "directory-id", "Test", "/Series/Test", null, modifiedAt, createdAt);

        Assert.Equal(modifiedAt, file.LastWriteTime);
        Assert.Equal(modifiedAt, file.LastWriteTime);
        Assert.Equal(createdAt, file.CreatedTime);
        Assert.Equal(modifiedAt, directory.LastWriteTime);
        Assert.Equal(modifiedAt, directory.LastWriteTime);
        Assert.Equal(createdAt, directory.CreatedTime);
    }

    [Fact]
    public void NebulaFileSystem_ResolvesStableTimestampsFromMongoDocument()
    {
        var objectId = ObjectId.GenerateNewId(DateTime.UtcNow.AddYears(-2));
        var sourceModifiedAt = DateTimeOffset.FromUnixTimeSeconds(1_700_000_000);
        var documentModifiedAt = sourceModifiedAt.AddDays(10);
        var document = new BsonDocument
        {
            ["_id"] = objectId,
            ["created_at"] = sourceModifiedAt.ToUnixTimeSeconds(),
            ["mtime"] = sourceModifiedAt.ToUnixTimeSeconds(),
            ["modified_at"] = documentModifiedAt.ToUnixTimeSeconds()
        };

        var (createdAt, lastWriteAt) = NebulaFileSystem.ResolveEntryTimes(document);

        Assert.Equal(sourceModifiedAt, createdAt);
        Assert.Equal(sourceModifiedAt, lastWriteAt);
    }

    [Fact]
    public async Task DisposeAsync_CancelsAndDrainsActiveUploadBeforeDisposingSemaphore()
    {
        var engine = new NebulaUploadEngine(
            null!,
            null!,
            uploadConcurrency: 1,
            chunkSizeMb: 16,
            deleteSourceAfterUpload: false,
            NullLogger<NebulaUploadEngine>.Instance);
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".mkv");
        await File.WriteAllTextAsync(path, "upload lifecycle", TestContext.Current.CancellationToken);
        var semaphore = (SemaphoreSlim)typeof(NebulaUploadEngine)
            .GetField("_concurrencySemaphore", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(engine)!;
        var cancellation = (CancellationTokenSource)typeof(NebulaUploadEngine)
            .GetField("_cts", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(engine)!;
        await semaphore.WaitAsync(TestContext.Current.CancellationToken);
        using var releaseHeldSlot = cancellation.Token.Register(() => semaphore.Release());

        try
        {
            var upload = engine.ProcessFileUploadAsync(path, Path.GetFileName(path), cancellationToken: TestContext.Current.CancellationToken);
            Assert.True(SpinWait.SpinUntil(
                () => (int)typeof(NebulaUploadEngine)
                    .GetField("_activeOperations", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(engine)! == 1,
                TimeSpan.FromSeconds(5)));

            var disposal = engine.DisposeAsync().AsTask();
            Assert.False(await engine.ProcessFileUploadAsync(path, Path.GetFileName(path), cancellationToken: TestContext.Current.CancellationToken));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => upload);
            await disposal.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        }
        finally
        {
            if (!cancellation.IsCancellationRequested)
            {
                semaphore.Release();
            }

            File.Delete(path);
            await engine.DisposeAsync();
        }
    }

    [Fact]
    public async Task UploadEngine_EmitsActivityWithoutMediaIdentifiers()
    {
        System.Diagnostics.Activity? recordedActivity = null;
        long uploadCount = 0;
        double uploadDuration = -1;
        string? outcomeTag = null;
        KeyValuePair<string, object?>[]? metricTags = null;
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == NebulaUploadEngine.ActivitySourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
            ActivityStopped = activity => recordedActivity = activity
        };
        ActivitySource.AddActivityListener(listener);
        using var meterListener = new MeterListener
        {
            InstrumentPublished = (instrument, meterListener) =>
            {
                if (instrument.Meter.Name == NebulaUploadEngine.MeterName)
                {
                    meterListener.EnableMeasurementEvents(instrument);
                }
            }
        };
        meterListener.SetMeasurementEventCallback<long>((instrument, measurement, tags, _) =>
        {
            if (instrument.Name == "mulletaflix.nebula.uploads")
            {
                uploadCount += measurement;
                outcomeTag = GetOutcomeTag(tags);
                metricTags = tags.ToArray();
            }
        });
        meterListener.SetMeasurementEventCallback<double>((instrument, measurement, tags, _) =>
        {
            if (instrument.Name == "mulletaflix.nebula.upload.duration")
            {
                uploadDuration = measurement;
                outcomeTag = GetOutcomeTag(tags);
                metricTags = tags.ToArray();
            }
        });
        meterListener.Start();

        using var engine = new NebulaUploadEngine(
            null!,
            null!,
            uploadConcurrency: 1,
            chunkSizeMb: 16,
            deleteSourceAfterUpload: false,
            NullLogger<NebulaUploadEngine>.Instance);

        var missingPath = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"), "private-title.mkv");
        var result = await engine.ProcessFileUploadAsync(missingPath, "private-title.mkv", "private-parent", cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(result);
        Assert.NotNull(recordedActivity);
        Assert.Equal("upload", recordedActivity.GetTagItem("nebula.operation"));
        Assert.Equal("failure", recordedActivity.GetTagItem("nebula.result"));
        Assert.Equal(1, uploadCount);
        Assert.True(uploadDuration >= 0);
        Assert.Equal("failure", outcomeTag);
        Assert.Equal(new[] { new KeyValuePair<string, object?>("outcome", "failure") }, metricTags);
        Assert.DoesNotContain(recordedActivity.TagObjects, tag =>
            tag.Value?.ToString()?.Contains("private-title", StringComparison.Ordinal) == true ||
            tag.Value?.ToString()?.Contains("private-parent", StringComparison.Ordinal) == true);
    }

    private static string? GetOutcomeTag(ReadOnlySpan<KeyValuePair<string, object?>> tags)
    {
        foreach (var tag in tags)
        {
            if (tag.Key == "outcome")
            {
                return tag.Value?.ToString();
            }
        }

        return null;
    }

    [Fact]
    public async Task Downloader_EmitsActivityAndMetricsWithoutUrlOrPath()
    {
        System.Diagnostics.Activity? recordedActivity = null;
        long downloadCount = 0;
        double downloadDuration = -1;
        string? outcomeTag = null;
        using var activityListener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == NebulaDownloaderEngine.ActivitySourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
            ActivityStopped = activity => recordedActivity = activity
        };
        ActivitySource.AddActivityListener(activityListener);
        using var meterListener = new MeterListener
        {
            InstrumentPublished = (instrument, listener) =>
            {
                if (instrument.Meter.Name == NebulaDownloaderEngine.MeterName)
                {
                    listener.EnableMeasurementEvents(instrument);
                }
            }
        };
        meterListener.SetMeasurementEventCallback<long>((instrument, measurement, tags, _) =>
        {
            if (instrument.Name == "mulletaflix.nebula.downloads")
            {
                downloadCount += measurement;
                outcomeTag = GetOutcomeTag(tags);
            }
        });
        meterListener.SetMeasurementEventCallback<double>((instrument, measurement, tags, _) =>
        {
            if (instrument.Name == "mulletaflix.nebula.download.duration")
            {
                downloadDuration = measurement;
                outcomeTag = GetOutcomeTag(tags);
            }
        });
        meterListener.Start();

        using var engine = new NebulaDownloaderEngine(null!, null!, NullLogger<NebulaDownloaderEngine>.Instance);
        var downloadMethod = typeof(NebulaDownloaderEngine).GetMethod("DownloadMultipartAsync", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(downloadMethod);
        var outputPath = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"), "download-output.bin");
        var downloadTask = (Task<bool>)downloadMethod.Invoke(engine, ["file:///private-title.mkv?token=secret", outputPath, 1, CancellationToken.None])!;

        await Assert.ThrowsAnyAsync<Exception>(async () => await downloadTask);

        Assert.NotNull(recordedActivity);
        Assert.Equal("download", recordedActivity.GetTagItem("nebula.operation"));
        Assert.Equal("failure", recordedActivity.GetTagItem("nebula.result"));
        Assert.Equal(System.Diagnostics.ActivityStatusCode.Error, recordedActivity.Status);
        Assert.Equal(1, downloadCount);
        Assert.True(downloadDuration >= 0);
        Assert.Equal("failure", outcomeTag);
        Assert.DoesNotContain(recordedActivity.TagObjects, tag =>
            tag.Value?.ToString()?.Contains("private-title", StringComparison.Ordinal) == true ||
            tag.Value?.ToString()?.Contains("secret", StringComparison.Ordinal) == true ||
            tag.Value?.ToString()?.Contains(outputPath, StringComparison.Ordinal) == true);
    }

    [Fact]
    public void TelegramPool_ParsesBotApiUploadResult()
    {
        const string ResponseJson = """
            {"ok":true,"result":{"message_id":321,"chat":{"id":-1004391811380},"document":{"file_id":"telegram-file-id"}}}
            """;
        var parseMethod = typeof(NebulaTelegramPool).GetMethod(
            "ParseUploadResult",
            BindingFlags.Static | BindingFlags.NonPublic);

        Assert.NotNull(parseMethod);
        var result = Assert.IsType<NebulaTelegramUploadResult>(parseMethod.Invoke(null, [ResponseJson]));
        Assert.Equal(321, result.MessageId);
        Assert.Equal(-1004391811380L, result.ChatId);
        Assert.Equal("telegram-file-id", result.FileId);
    }

    [Theory]
    [InlineData("stream-secret", "stream-secret", true)]
    [InlineData("stream-secret", "stream-secret-2", false)]
    [InlineData("stream-secret", "", false)]
    [InlineData("", "stream-secret", false)]
    public void HttpStreamServer_ComparesTokensWithoutAcceptingEmptyValues(string expected, string provided, bool shouldAuthorize)
    {
        var compareMethod = typeof(NebulaHttpStreamServer).GetMethod(
            "AreTokensEqual",
            BindingFlags.Static | BindingFlags.NonPublic);

        Assert.NotNull(compareMethod);
        var actual = Assert.IsType<bool>(compareMethod.Invoke(null, [expected, provided]));

        Assert.Equal(shouldAuthorize, actual);
    }

    [Fact]
    public void MongoContext_PathContainment_RejectsSiblingAndTraversalPaths()
    {
        var root = Path.Combine(Path.GetTempPath(), "nebula-root");
        var nested = Path.Combine(root, "nested", "movie.mkv");
        var sibling = root + "-other\\movie.mkv";

        Assert.True(NebulaMongoContext.IsPathWithinRoot(nested, root));
        Assert.False(NebulaMongoContext.IsPathWithinRoot(Path.Combine(root, "..", "movie.mkv"), root));
        Assert.False(NebulaMongoContext.IsPathWithinRoot(sibling, root));
    }

    [Fact]
    public void Constructor_UsesSixteenMegabyteLogicalChunks()
    {
        using var engine = new NebulaUploadEngine(
            null!,
            null!,
            uploadConcurrency: 1,
            chunkSizeMb: 64,
            deleteSourceAfterUpload: false,
            NullLogger<NebulaUploadEngine>.Instance);

        var logicalChunkField = typeof(NebulaUploadEngine).GetField("_logicalChunkSizeBytes", BindingFlags.Instance | BindingFlags.NonPublic);

        Assert.NotNull(logicalChunkField);
        Assert.Equal(16 * 1024 * 1024, logicalChunkField.GetValue(engine));
    }

    [Fact]
    public void UploadEngine_BuildDirectoryRefreshPath_UsesCanonicalCategoryAndIgnoresFilesOutsideStaging()
    {
        var stagingRoot = Path.Combine(Path.GetTempPath(), "nebula-refresh-staging");
        var stagedMedia = Path.Combine(stagingRoot, "strm", "Series", "A Work", "Season 1", "episode.mkv");
        var ftpTempMedia = Path.Combine(Path.GetTempPath(), "ftp-temp", "episode.mkv");

        var refreshPath = NebulaUploadEngine.BuildDirectoryRefreshPath(stagedMedia, "episode.mkv", [stagingRoot]);
        var ignoredPath = NebulaUploadEngine.BuildDirectoryRefreshPath(ftpTempMedia, "episode.mkv", [stagingRoot]);

        Assert.Equal("/Series/A Work/Season 1", refreshPath);
        Assert.Null(ignoredPath);
    }

    [Theory]
    [InlineData(-1004391811380L, 4391811380L)]
    [InlineData(-1001234567890L, 1234567890L)]
    [InlineData(-12345L, 12345L)]
    [InlineData(4391811380L, 4391811380L)]
    public void TelegramPool_NormalizesChannelId_ForMTProto(long inputChatId, long expectedBareId)
    {
        var normalizeMethod = typeof(NebulaTelegramPool).GetMethod(
            "NormalizeChannelId",
            BindingFlags.Static | BindingFlags.NonPublic);

        Assert.NotNull(normalizeMethod);
        var actual = normalizeMethod.Invoke(null, [inputChatId]);
        Assert.Equal(expectedBareId, actual);
    }

    [Fact]
    public void TelegramPool_SanitizesBotTokens_FromExceptionMessages()
    {
        var sanitizeMethod = typeof(NebulaTelegramPool).GetMethod(
            "SanitizeMessage",
            BindingFlags.Static | BindingFlags.NonPublic);

        Assert.NotNull(sanitizeMethod);
        var tokens = new[] { "123456:ABC-DEF1234ghIkl-zyx57W2v1u123ew11", "987654:XYZ-UVW9876" };
        var rawMessage = "HttpRequestException: Error calling https://api.telegram.org/bot123456:ABC-DEF1234ghIkl-zyx57W2v1u123ew11/sendDocument failed.";

        var sanitized = (string?)sanitizeMethod.Invoke(null, [rawMessage, tokens]);

        Assert.NotNull(sanitized);
        Assert.DoesNotContain("123456:ABC-DEF1234ghIkl-zyx57W2v1u123ew11", sanitized, System.StringComparison.Ordinal);
        Assert.Contains("[REDACTED_TOKEN]", sanitized, System.StringComparison.Ordinal);
    }

    [Fact]
    public void TelegramPool_HelpersLog_SuppressesReceivingUpdates()
    {
        // Ensure static constructor was triggered
        System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(typeof(NebulaTelegramPool).TypeHandle);

        Assert.NotNull(WTelegram.Helpers.Log);
        // Invoking Log with "Receiving Updates" should not throw and should be safely handled
        WTelegram.Helpers.Log(1, "Receiving Updates                                  2026-08-31 23:01:52Z");
        WTelegram.Helpers.Log(1, string.Empty);
    }

    [Fact]
    public void TelegramPool_RewindsOutputAfterFailedDownloadAttempt()
    {
        var captureMethod = typeof(NebulaTelegramPool).GetMethod(
            "CaptureOutputPosition",
            BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
        var rewindMethod = typeof(NebulaTelegramPool).GetMethod(
            "RewindOutputToPosition",
            BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);

        Assert.NotNull(captureMethod);
        Assert.NotNull(rewindMethod);

        using var output = new MemoryStream();
        output.WriteByte(1);
        var position = captureMethod.Invoke(null, [output]);
        output.Write([2, 3, 4]);

        rewindMethod.Invoke(null, [output, position]);

        Assert.Equal(1, output.Length);
        Assert.Equal(1, output.Position);
        Assert.Equal([1], output.ToArray());
    }

    [Fact]
    public void UploadEngine_BuildPartCaption_FormatsCorrectly()
    {
        // 1757.2 MB in bytes = (long)(1757.2 * 1024 * 1024) = 1842571264
        long totalSize = (long)(1757.2 * 1024 * 1024);
        var caption = NebulaUploadEngine.BuildPartCaption(
            mediaType: "FILME",
            filename: "Gosto Infernal (2025).mkv",
            partNum: 79, // 0-indexed part 79 is Part 80
            totalParts: 110,
            fileUuid: "793b8f4e-814d-4a09-9076-8537856292f4",
            totalSize: totalSize);

        Assert.Equal("[NEBULA] TIPO: FILME | MIDIA: Gosto Infernal (2025).mkv | PARTE: 80/110 | UUID: 793b8f4e-814d-4a09-9076-8537856292f4 | TAM: 1757.2MB", caption);
    }

    [Theory]
    [InlineData("Filmes", "Gosto Infernal (2025).mkv", "FILME")]
    [InlineData("Series/Breaking Bad/Season 1", "Breaking Bad S01E01.mkv", "SERIE")]
    [InlineData(null, "Stranger.Things.4x01.mp4", "SERIE")]
    [InlineData("Adulto", "video_xxx.mp4", "PORNO")]
    [InlineData(null, "Hentai Episode 1.mkv", "PORNO")]
    [InlineData("Filmes", "Essex.mkv", "FILME")]
    [InlineData(null, "Sex Education S01E01.mkv", "SERIE")]
    [InlineData("Filmes", "The Matrix.mkv", "FILME")]
    // Títulos de filme que contêm palavras de série não podem virar série
    [InlineData(@"Series\Filmes\O Show dos Muppets (2026)", "O Show dos Muppets (2026).mkv", "FILME")]
    [InlineData(@"Series\Filmes\10x10 - O Cativeiro (2018)", "10x10 - O Cativeiro (2018).mkv", "FILME")]
    [InlineData(@"Series\Filmes\4x100 - Correndo por um Sonho (2021)", "4x100 - Correndo por um Sonho (2021).mkv", "FILME")]
    [InlineData("Temporada de Sangue (2025)", "Temporada de Sangue (2025).mkv", "FILME")]
    [InlineData("Show Bar (2000)", "Show Bar (2000).mkv", "FILME")]
    [InlineData("Casteel Series - Os Sonhos de Heaven (2019)", "Casteel Series - Os Sonhos de Heaven (2019).mkv", "FILME")]
    // Palavra de conteúdo adulto no título não desloca mídia que está numa raiz declarada
    [InlineData(@"Filmes\How to Have Sex (2023)", "How to Have Sex (2023).mkv", "FILME")]
    [InlineData(@"Filmes\Adult Swim_'s The Elephant (2025)", "Adult Swim_'s The Elephant (2025).mkv", "FILME")]
    [InlineData(@"Series\Temporada de Sangue (2025)", "Temporada de Sangue (2025).mkv", "FILME")]
    [InlineData(@"Porno\Studio", "cena.mp4", "PORNO")]
    // Séries continuam sendo séries por marcador de episódio ou pasta de temporada
    [InlineData(@"Series\Series\BoJack Horseman\Season 03", "BoJack Horseman - S03E11.mkv", "SERIE")]
    [InlineData("Fuzuê/Temporada 1", "Fuzuê - Ep 12.mkv", "SERIE")]
    [InlineData("Novelas/Chiquititas/Temporada 1", "Chiquititas S01E01.mkv", "NOVELA")]
    [InlineData("Series/Novela Avenida Brasil", "Avenida Brasil - Ep 01.mkv", "NOVELA")]
    // Animações têm categoria própria (pasta monitorada 'Animações') e vencem a raiz de séries
    [InlineData("Animações/Dragon Ball Z/Season 01", "Dragon Ball Z - S01E01.mkv", "ANIMACAO")]
    [InlineData(@"Series\Animações\Dragon Ball Z\Season 01", "Dragon Ball Z - S01E01.mkv", "ANIMACAO")]
    [InlineData("Animação/Bob Esponja/Temporada 1", "Bob Esponja - S01E01.mkv", "ANIMACAO")]
    [InlineData("Anime/Dragon Ball Z", "Dragon Ball Z - Ep 01.mkv", "ANIMACAO")]
    [InlineData("Animações/Toy Story (1995)", "Toy Story (1995).mkv", "ANIMACAO")]
    // 'Anime' como prefixo de título não declara categoria
    [InlineData("Anime Crimes Division/Season 01", "Anime Crimes Division - S01E01.mkv", "SERIE")]
    public void UploadEngine_ClassifyMediaType_ClassifiesProperly(string? parent, string filename, string expectedType)
    {
        var actual = NebulaUploadEngine.ClassifyMediaType(parent, filename);
        Assert.Equal(expectedType, actual);
    }

    /// <summary>
    /// O alimentador processa as categorias na ordem definida: Animações, Filmes,
    /// Séries, Doramas, Novelas, Porno e demais conteúdos.
    /// </summary>
    [Theory]
    [InlineData("Animações", "Dragon Ball Z - S01E01.mkv", 1)]
    [InlineData(@"D:\midias2\Animações\Dragon Ball Z\Season 01", "Dragon Ball Z - S01E01.mkv", 1)]
    [InlineData("Filmes", "Matrix (1999).mkv", 2)]
    [InlineData("Series", "Breaking Bad - S01E01.mkv", 3)]
    [InlineData("Doramas", "The Guest - S01E01.mkv", 4)]
    [InlineData("Novelas", "Avenida Brasil - Ep 01.mkv", 5)]
    [InlineData("Porno", "cena.mp4", 6)]
    public void NebulaDownloaderEngine_CategoryPriority_FollowsRequestedOrder(string parent, string filename, int expected)
    {
        var path = Path.Combine(parent, filename);

        Assert.Equal(expected, NebulaDownloaderEngine.GetCategoryPriority(path));
    }

    [Theory]
    [InlineData("Animações", "Atomic", "Season 01", "Atomic S01E01.strm", "Atomic")]
    [InlineData("Series", "Atomic", "Season 01", "Atomic S01E01.strm", "Atomic")]
    [InlineData("Series", "Let's Play (2025)", "Season 01", "Let's Play S01E01.strm", "Let's Play (2025)")]
    [InlineData("Doramas", "The Guest", "Season 01", "The Guest S01E01.strm", "The Guest")]
    public void NebulaDownloaderEngine_SortTitle_UsesWorkTitleNotSeasonOrEpisode(
        string category,
        string title,
        string season,
        string filename,
        string expected)
    {
        var path = Path.Combine("library", category, title, season, filename);

        Assert.Equal(expected, NebulaDownloaderEngine.GetMediaSortTitle(path));
    }

    [Fact]
    public void NebulaDownloaderEngine_OrderDownloadPaths_UsesRequestedCategoriesAndAlphabeticalTitles()
    {
        var animationZulu = Path.Combine("library", "Animações", "Zulu", "Season 01", "episode.mkv");
        var series = Path.Combine("library", "Series", "Breaking Bad", "Season 01", "episode.mkv");
        var animationAtomic = Path.Combine("library", "Animações", "Atomic", "Season 01", "episode.mkv");
        var drama = Path.Combine("library", "Doramas", "The Guest", "Season 01", "episode.mkv");
        var movie = Path.Combine("library", "Filmes", "Alien (1979).mkv");
        var requestedNovela = Path.Combine("library", "Novelas", "Renascer", "Season 01", "episode.mkv");
        var pornography = Path.Combine("library", "Porno", "scene.mkv");
        var animationLetsPlay = Path.Combine("library", "Animações", "Let's Play (2025)", "Season 01", "episode.mkv");

        var ordered = NebulaDownloaderEngine.OrderDownloadPaths(
            [animationZulu, series, animationAtomic, drama, movie, requestedNovela, pornography, animationLetsPlay],
            path => path == requestedNovela);

        Assert.Equal(
            [requestedNovela, animationAtomic, animationLetsPlay, animationZulu, movie, series, drama, pornography],
            ordered);
    }

    [Theory]
    [InlineData(true, "FILMES", "Solicitação de usuário")]
    [InlineData(false, "ANIMAÇÕES", "ANIMAÇÕES · ordem alfabética")]
    public void NebulaDownloaderEngine_PriorityReason_ExplainsEffectiveSort(bool isRequested, string category, string expected)
    {
        Assert.Equal(expected, NebulaDownloaderEngine.GetPriorityReason(isRequested, category));
    }

    /// <summary>
    /// As pastas de categoria do monitorado (Filmes, Animações, Series, Novelas) são
    /// reconhecidas e preservadas mesmo vazias, porque servem de destino para mídia nova.
    /// </summary>
    [Theory]
    [InlineData("Filmes", true)]
    [InlineData("Animações", true)]
    [InlineData("Animação", true)]
    [InlineData("Anime", true)]
    [InlineData("Series", true)]
    [InlineData("Novelas", true)]
    [InlineData("Porno", true)]
    [InlineData("strm", false)]
    [InlineData("nebula", false)]
    [InlineData("Dragon Ball Z", false)]
    [InlineData("", false)]
    public void UploadEngine_IsVisibleCategoryRoot_RecognizesDropFolders(string name, bool expected)
    {
        Assert.Equal(expected, NebulaUploadEngine.IsVisibleCategoryRoot(name));
    }

    /// <summary>
    /// Garante que raízes de categoria aninhadas (ex.: Series/Series, Filmes/Animações)
    /// são detectadas e suprimidas pelo sistema de arquivos virtual FTP.
    /// Raízes de categoria só são válidas no nível raiz; dentro de outro diretório
    /// qualquer nome que seja raiz de categoria é considerado artefato de dados antigos.
    /// </summary>
    [Theory]
    [InlineData("Series", true)]
    [InlineData("Filmes", true)]
    [InlineData("Novelas", true)]
    [InlineData("Animações", true)]
    [InlineData("Anime", true)]
    [InlineData("Porno", true)]
    [InlineData("BoJack Horseman", false)]
    [InlineData("Season 01", false)]
    [InlineData("Avatar (2009)", false)]
    [InlineData("Breaking Bad", false)]
    public void NebulaFileSystem_NestedCategoryRootSuppression_OnlyAffectsCategoryRootNames(string name, bool shouldBeHidden)
    {
        // Uma pasta com esse nome deve ser ocultada quando NÃO estiver no root?
        // IsVisibleCategoryRoot retorna true exatamente para os nomes que devem ser suprimidos.
        Assert.Equal(shouldBeHidden, NebulaUploadEngine.IsVisibleCategoryRoot(name));
    }

    [Fact]
    public void UploadEngine_CompletedUploadValidation_RequiresExactSizeAndParts()
    {
        var doc = new BsonDocument
        {
            { "size", 32L },
            {
                "parts", new BsonArray
                {
                    new BsonDocument
                    {
                        { "part_number", 0 },
                        { "size", 16L },
                        { "tg_file_id", "part-0" }
                    },
                    new BsonDocument
                    {
                        { "part_number", 1 },
                        { "size", 16L },
                        { "tg_file_id", "part-1" }
                    }
                }
            }
        };

        Assert.True(NebulaUploadEngine.IsCompletedUploadForFile(doc, 32L, 2));
        Assert.False(NebulaUploadEngine.IsCompletedUploadForFile(doc, 33L, 2));
        Assert.False(NebulaUploadEngine.IsCompletedUploadForFile(doc, 32L, 3));
    }

    [Theory]
    [InlineData(0, 16L, "completed", true)]
    [InlineData(1, 16L, "completed", true)]
    [InlineData(1, 15L, "completed", false)]
    [InlineData(2, 16L, "completed", false)]
    [InlineData(0, 16L, "uploading", false)]
    public void UploadEngine_PartialResume_RequiresExpectedPartShape(
        int partNumber,
        long partSize,
        string status,
        bool expected)
    {
        var actual = NebulaUploadEngine.IsReusablePart(
            partNumber,
            partSize,
            "telegram-file",
            status,
            totalSize: 32L,
            totalParts: 2,
            logicalChunkSize: 16);

        Assert.Equal(expected, actual);
    }

    [Fact]
    public async Task UploadEngine_ResumePartHash_RejectsChangedBytesWithSameLength()
    {
        var root = Path.Combine(Path.GetTempPath(), "mulletaflix-part-hash-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var path = Path.Combine(root, "source.bin");
        var prefix = new byte[] { 9, 9, 9, 9 };
        var oldPart = new byte[] { 1, 2, 3, 4 };
        var replacementPart = new byte[] { 4, 3, 2, 1 };
        var sourceBytes = prefix.Concat(replacementPart).ToArray();

        try
        {
            await File.WriteAllBytesAsync(path, sourceBytes);
            await using var source = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, true);
            var currentHash = await NebulaUploadEngine.ComputeSourcePartSha256Async(
                source,
                partNumber: 1,
                partSize: replacementPart.Length,
                logicalChunkSize: prefix.Length,
                CancellationToken.None);

            Assert.Equal(Convert.ToHexString(SHA256.HashData(replacementPart)), currentHash);
            Assert.NotEqual(Convert.ToHexString(SHA256.HashData(oldPart)), currentHash);
            Assert.False(NebulaUploadEngine.IsMatchingPartSourceHash(
                Convert.ToHexString(SHA256.HashData(oldPart)),
                currentHash));
            Assert.True(NebulaUploadEngine.IsMatchingPartSourceHash(currentHash.ToLowerInvariant(), currentHash));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Downloader_ValidateRangeResponse_RejectsServerThatIgnoresRange()
    {
        using var response = new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(new byte[10])
        };
        response.Content.Headers.ContentLength = 10;

        Assert.Throws<IOException>(() => NebulaDownloaderEngine.ValidateRangeResponse(response, 0, 9, 100, 10));
    }

    [Fact]
    public void Downloader_ValidateRangeResponse_AcceptsMatchingPartialContent()
    {
        using var response = new HttpResponseMessage(HttpStatusCode.PartialContent)
        {
            Content = new ByteArrayContent(new byte[10])
        };
        response.Content.Headers.ContentLength = 10;
        response.Content.Headers.ContentRange = new ContentRangeHeaderValue(0, 9, 100);

        NebulaDownloaderEngine.ValidateRangeResponse(response, 0, 9, 100, 10);
    }

    [Fact]
    public void TelegramPool_BotApiChunkValidation_RejectsRangeIgnoredForLaterChunk()
    {
        using var response = new HttpResponseMessage(HttpStatusCode.OK);

        Assert.False(NebulaTelegramPool.IsValidBotApiChunkResponse(response, 1024, 128, 4096));
    }

    [Fact]
    public void TelegramPool_BotApiChunkValidation_RequiresMatchingContentRange()
    {
        using var response = new HttpResponseMessage(HttpStatusCode.PartialContent);
        response.Content.Headers.ContentRange = new ContentRangeHeaderValue(0, 127, 4096);

        Assert.False(NebulaTelegramPool.IsValidBotApiChunkResponse(response, 128, 128, 128));
    }

    [Fact]
    public void TelegramPool_BotApiChunkValidation_AcceptsMatchingPartialContent()
    {
        using var response = new HttpResponseMessage(HttpStatusCode.PartialContent);
        response.Content.Headers.ContentRange = new ContentRangeHeaderValue(128, 255, 4096);

        Assert.True(NebulaTelegramPool.IsValidBotApiChunkResponse(response, 128, 128, 128));
    }

    [Fact]
    public void Downloader_RangeProbe_AcceptsPartialContentWhenHeadDidNotAdvertiseRanges()
    {
        using var response = new HttpResponseMessage(HttpStatusCode.PartialContent)
        {
            Content = new ByteArrayContent([0])
        };
        response.Content.Headers.ContentLength = 1;
        response.Content.Headers.ContentRange = new ContentRangeHeaderValue(0, 0, 100);

        Assert.True(NebulaDownloaderEngine.TryGetRangeProbeLength(response, out var totalSize));
        Assert.Equal(100, totalSize);
    }

    [Fact]
    public void Downloader_RangeProbe_RejectsFullResponse()
    {
        using var response = new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent([0])
        };

        Assert.False(NebulaDownloaderEngine.TryGetRangeProbeLength(response, out var totalSize));
        Assert.Equal(0, totalSize);
    }

    [Fact]
    public void TelegramPool_RetryAfter_IsParsedFromBotApiResponse()
    {
        const string ResponseJson = """
            {"ok":false,"error_code":429,"parameters":{"retry_after":42}}
            """;

        Assert.True(NebulaTelegramPool.TryReadRetryAfter(ResponseJson, out var retryAfter));
        Assert.Equal(42, retryAfter);
        Assert.Equal(42, NebulaTelegramPool.GetFloodWaitSeconds(ResponseJson));
    }

    [Fact]
    public void TelegramPool_FloodWaitUsesSafeFallbackAndMaximum()
    {
        Assert.Equal(5, NebulaTelegramPool.GetFloodWaitSeconds("{\"ok\":false}"));
        Assert.Equal(300, NebulaTelegramPool.GetFloodWaitSeconds(
            "{\"ok\":false,\"parameters\":{\"retry_after\":9999}}"));
    }

    [Fact]
    public void TelegramPool_ChannelAccessHashCandidates_TryPreferredThenFallbacks()
    {
        var candidates = NebulaTelegramPool.GetCandidateChannelAccessHashes(1).Take(3).ToArray();

        Assert.True(candidates.Length >= 2);
        Assert.NotEqual(candidates[0], candidates[1]);
    }

    [Fact]
    public void NebulaConfiguration_DoesNotShipBotTokensOrApiHash()
    {
        var config = new NebulaFtpConfiguration();

        Assert.False(config.Enabled);
        Assert.True(string.IsNullOrEmpty(config.ApiHash));
        Assert.True(string.IsNullOrEmpty(config.BotTokens));
    }

    [Fact]
    public void SupabaseRecord_ConvertsBsonDocumentWithParts_Properly()
    {
        var convertMethod = typeof(NebulaSupabaseSyncService).GetMethod(
            "ConvertBsonDocToSupabaseRecord",
            BindingFlags.Static | BindingFlags.NonPublic);

        Assert.NotNull(convertMethod);

        var doc = new MongoDB.Bson.BsonDocument
        {
            { "_id", MongoDB.Bson.ObjectId.GenerateNewId() },
            { "name", "Filme Teste.mkv" },
            { "size", 1024L * 1024L * 32L },
            { "status", "completed" },
            {
                "parts", new MongoDB.Bson.BsonArray
                {
                    new MongoDB.Bson.BsonDocument
                    {
                        { "part_number", 0 },
                        { "size", 16 * 1024 * 1024 },
                        { "tg_file_id", "tg-123" }
                    }
                }
            }
        };

        var record = convertMethod.Invoke(null, [doc]);
        Assert.NotNull(record);
    }

    [Fact]
    public void TelegramFileIdDecoder_DecodesRealTelegramFileId_Successfully()
    {
        // FileId real de parte armazenada no MongoDB ftp.files
        const string FileId = "BQACAgEAAyEFAAMBBcW5NAABAaLoapDQ5PR_-d25JlQMDLWKgEvcmj8AAq8KAALr0llEaob3dkC0G2geBA";

        var doc = TelegramFileIdDecoder.DecodeDocument(FileId);

        Assert.NotNull(doc);
        Assert.True(doc.id != 0);
        Assert.True(doc.access_hash != 0);
        Assert.NotNull(doc.file_reference);
        Assert.True(doc.file_reference.Length > 0);
        Assert.Equal(1, doc.dc_id);
    }

    /// <summary>
    /// Regression: arquivos sem NodeId (FileSystemWatcher) devem ser bloqueados
    /// pelo claim em memória (_activeFiles) para evitar processamento duplicado.
    /// </summary>
    [Fact]
    public void StagingWatcher_ActiveFilesField_PreventsDoubleProcessingWithoutNodeId()
    {
        var activeFilesField = typeof(NebulaStagingWatcher).GetField(
            "_activeFiles",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);

        Assert.NotNull(activeFilesField);

        // Keeps the no-NodeId claim and priority state for active queue reporting.
        var fieldType = activeFilesField.FieldType;
        Assert.Equal(typeof(System.Collections.Concurrent.ConcurrentDictionary<string, bool>), fieldType);

        // Cria instância mínima só para acessar o campo
        using var engine = new NebulaUploadEngine(
            null!,
            null!,
            uploadConcurrency: 1,
            chunkSizeMb: 16,
            deleteSourceAfterUpload: false,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<NebulaUploadEngine>.Instance);

        var watcher = new NebulaStagingWatcher(engine, Microsoft.Extensions.Logging.Abstractions.NullLogger<NebulaStagingWatcher>.Instance);

        var dict = (System.Collections.Concurrent.ConcurrentDictionary<string, bool>?)activeFilesField.GetValue(watcher);
        Assert.NotNull(dict);

        // Simula dois workers tentando reivindicar o mesmo arquivo
        const string FakePath = @"C:\staging\filme.mkv";
        var firstClaim = dict.TryAdd(FakePath, false);
        var secondClaim = dict.TryAdd(FakePath, false);

        Assert.True(firstClaim, "O primeiro worker deve conseguir reivindicar o arquivo.");
        Assert.False(secondClaim, "O segundo worker NÃO deve conseguir reivindicar o mesmo arquivo.");

        // Simula liberação pelo finally do worker
        dict.TryRemove(FakePath, out _);
        var thirdClaim = dict.TryAdd(FakePath, false);
        Assert.True(thirdClaim, "Após liberação, um novo worker deve conseguir reivindicar.");
    }

    [Fact]
    public async Task StagingWatcher_DoesNotKeepDirectoriesThatCannotBeMonitored()
    {
        var invalidDirectory = Path.Combine(Path.GetTempPath(), $"mulletaflix-staging-file-{Guid.NewGuid():N}");
        await File.WriteAllTextAsync(invalidDirectory, "not a directory", TestContext.Current.CancellationToken);

        try
        {
            using var engine = new NebulaUploadEngine(
                null!,
                null!,
                uploadConcurrency: 1,
                chunkSizeMb: 16,
                deleteSourceAfterUpload: false,
                Microsoft.Extensions.Logging.Abstractions.NullLogger<NebulaUploadEngine>.Instance);
            await using var watcher = new NebulaStagingWatcher(
                engine,
                Microsoft.Extensions.Logging.Abstractions.NullLogger<NebulaStagingWatcher>.Instance);

            watcher.Start([invalidDirectory], workerCount: 1);

            var stagingDirsField = typeof(NebulaStagingWatcher).GetField(
                "_stagingDirs",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);

            Assert.NotNull(stagingDirsField);
            var stagingDirs = Assert.IsType<List<string>>(stagingDirsField.GetValue(watcher));
            Assert.Empty(stagingDirs);
        }
        finally
        {
            File.Delete(invalidDirectory);
        }
    }

    /// <summary>
    /// Regression: o script SQL do Supabase deve incluir CREATE POLICY para service_role
    /// em todas as tabelas gerenciadas, tornando o modelo de acesso explícito.
    /// </summary>
    [Fact]
    public void SupabaseSqlScript_ContainsRlsPolicies_ForAllNebulaTablesWithServiceRole()
    {
        var manager = new NebulaFtpManager(
            null!,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<NebulaFtpManager>.Instance,
            Microsoft.Extensions.Logging.Abstractions.NullLoggerFactory.Instance);

        var sql = manager.GetSupabaseSqlScript();

        Assert.NotNull(sql);

        // Deve habilitar RLS em todas as tabelas
        Assert.Contains("ALTER TABLE nebula_files ENABLE ROW LEVEL SECURITY", sql, System.StringComparison.Ordinal);
        Assert.Contains("ALTER TABLE nebula_users ENABLE ROW LEVEL SECURITY", sql, System.StringComparison.Ordinal);
        Assert.Contains("ALTER TABLE nebula_backups ENABLE ROW LEVEL SECURITY", sql, System.StringComparison.Ordinal);
        Assert.Contains("ALTER TABLE nebula_bot_tokens ENABLE ROW LEVEL SECURITY", sql, System.StringComparison.Ordinal);
        Assert.Contains("CREATE TABLE IF NOT EXISTS nebula_directory_refreshes", sql, System.StringComparison.Ordinal);
        Assert.Contains("ALTER TABLE nebula_directory_refreshes ENABLE ROW LEVEL SECURITY", sql, System.StringComparison.Ordinal);
        Assert.Contains("REVOKE ALL ON TABLE nebula_directory_refreshes FROM anon, authenticated", sql, System.StringComparison.Ordinal);
        Assert.Contains("GRANT ALL ON TABLE nebula_directory_refreshes TO service_role", sql, System.StringComparison.Ordinal);
        Assert.Contains("normalized_username TEXT NOT NULL UNIQUE", sql, System.StringComparison.Ordinal);
        Assert.Contains("CREATE UNIQUE INDEX IF NOT EXISTS mulletaflix_users_normalized_username_key", sql, System.StringComparison.Ordinal);
        Assert.Contains("DROP INDEX IF EXISTS idx_mulletaflix_users_username", sql, System.StringComparison.Ordinal);
        Assert.Contains("DROP INDEX IF EXISTS idx_nebula_files_parent", sql, System.StringComparison.Ordinal);
        Assert.DoesNotContain("CREATE INDEX IF NOT EXISTS idx_nebula_files_parent", sql, System.StringComparison.Ordinal);
        Assert.DoesNotContain("CREATE UNIQUE INDEX IF NOT EXISTS idx_mulletaflix_users_username", sql, System.StringComparison.Ordinal);

        // Deve criar políticas para service_role (evita acesso anônimo implícito)
        Assert.Contains("CREATE POLICY nebula_files_service_role_all", sql, System.StringComparison.Ordinal);
        Assert.Contains("CREATE POLICY nebula_users_service_role_all", sql, System.StringComparison.Ordinal);
        Assert.Contains("CREATE POLICY nebula_backups_service_role_all", sql, System.StringComparison.Ordinal);
        Assert.Contains("CREATE POLICY nebula_bot_tokens_service_role_all", sql, System.StringComparison.Ordinal);
        Assert.Contains("CREATE POLICY nebula_directory_refreshes_service_role_all", sql, System.StringComparison.Ordinal);

        // O Data API exige grants explícitos para tabelas novas; RLS/policies não substituem grants.
        Assert.Contains("GRANT USAGE ON SCHEMA public TO service_role", sql, System.StringComparison.Ordinal);
        Assert.Contains("GRANT SELECT, INSERT, UPDATE, DELETE ON TABLE nebula_files TO service_role", sql, System.StringComparison.Ordinal);
        Assert.Contains("GRANT SELECT, INSERT, UPDATE, DELETE ON TABLE nebula_users TO service_role", sql, System.StringComparison.Ordinal);
        Assert.Contains("GRANT SELECT, INSERT, UPDATE, DELETE ON TABLE mulletaflix_users TO service_role", sql, System.StringComparison.Ordinal);
        Assert.Contains("GRANT SELECT, INSERT, UPDATE, DELETE ON TABLE nebula_backups TO service_role", sql, System.StringComparison.Ordinal);
        Assert.Contains("GRANT SELECT, INSERT, UPDATE, DELETE ON TABLE nebula_bot_tokens TO service_role", sql, System.StringComparison.Ordinal);
        Assert.Contains("GRANT USAGE, SELECT, UPDATE ON SEQUENCE nebula_bot_tokens_id_seq TO service_role", sql, System.StringComparison.Ordinal);
        Assert.Contains("GRANT USAGE, SELECT, UPDATE ON SEQUENCE nebula_backups_id_seq TO service_role", sql, System.StringComparison.Ordinal);

        // Deve incluir DROP POLICY IF EXISTS para idempotência
        Assert.Contains("DROP POLICY IF EXISTS nebula_files_service_role_all", sql, System.StringComparison.Ordinal);

        // O delta usa o checkpoint do backup concluído; não ordena o catálogo por updated_at.
        Assert.DoesNotContain("idx_nebula_files_updated_at", sql, System.StringComparison.Ordinal);

        // Não deve mais conter o comentário enganoso que dizia "Desabilita RLS"
        Assert.DoesNotContain("Desabilita RLS", sql, System.StringComparison.Ordinal);
    }

    /// <summary>
    /// Regression: Dispose em NebulaFtpManager não deve lançar exceções mesmo se serviços não foram iniciados.
    /// </summary>
    [Fact]
    public void NebulaFtpManager_Dispose_CleansUpWithoutThrowing()
    {
        var manager = new NebulaFtpManager(
            null!,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<NebulaFtpManager>.Instance,
            Microsoft.Extensions.Logging.Abstractions.NullLoggerFactory.Instance);

        var exception = Record.Exception(() => manager.Dispose());
        Assert.Null(exception);
    }

    [Theory]
    [InlineData("12345678901234567890", "••••7890")]
    [InlineData("short", "••••hort")]
    [InlineData("1234", "••••")]
    [InlineData("", "••••")]
    public void NebulaFtpManager_MasksBotTokensWithoutExposingSecrets(string token, string expected)
    {
        Assert.Equal(expected, NebulaFtpManager.MaskBotToken(token));
    }

    [Theory]
    [InlineData("https://example.supabase.co", true, "https://example.supabase.co")]
    [InlineData("https://example.supabase.co/rest/v1/", true, "https://example.supabase.co")]
    [InlineData("https://example.supabase.co/rest/v1", true, "https://example.supabase.co")]
    [InlineData("http://example.supabase.co", false, "")]
    [InlineData("https://user:password@example.supabase.co", false, "")]
    [InlineData("not-a-url", false, "")]
    public void SupabaseUrl_RequiresHttpsAbsoluteUrlWithoutEmbeddedCredentials(
        string url,
        bool expected,
        string expectedNormalized)
    {
        var result = NebulaFtpManager.IsSafeSupabaseUrl(url, out var normalizedUrl);

        Assert.Equal(expected, result);
        Assert.Equal(expectedNormalized, normalizedUrl);
    }

    [Theory]
    [InlineData(@"N:\Nebula\Filmes\Avatar.strm", @"N:\Nebula", true)]
    [InlineData(@"N:\Nebula", @"N:\Nebula", true)]
    [InlineData(@"N:\NebulaBackup\Avatar.strm", @"N:\Nebula", false)]
    [InlineData(@"N:\Outro\Avatar.strm", @"N:\Nebula", false)]
    public void MetadataExport_PathContainment_DoesNotAcceptPrefixCollisions(string path, string root, bool expected)
    {
        Assert.Equal(expected, NebulaMetadataExportService.IsPathWithinRoot(path, root));
    }

    [Theory]
    [InlineData(ImageType.Primary, 0, "poster.jpg")]
    [InlineData(ImageType.Primary, 1, "poster1.jpg")]
    [InlineData(ImageType.Logo, 0, "logo.png")]
    [InlineData(ImageType.Logo, 1, "logo1.png")]
    [InlineData(ImageType.Backdrop, 0, "fanart.jpg")]
    [InlineData(ImageType.Backdrop, 1, "fanart1.jpg")]
    public void MetadataExport_DoesNotOverwriteAdditionalImages(ImageType type, int index, string expected)
    {
        var item = new MediaBrowser.Controller.Entities.Movies.Movie
        {
            Path = @"N:\Nebula\Filmes\Avatar.strm"
        };

        Assert.Equal(expected, NebulaMetadataExportService.GetImageFileName(item, type, index, expected));
    }

    [Theory]
    [InlineData("poster.nfo", true)]
    [InlineData("poster.jpg", true)]
    [InlineData("poster.avif", true)]
    [InlineData("poster.gif", true)]
    [InlineData("poster.tiff", true)]
    [InlineData("movie.mkv", false)]
    [InlineData("movie.strm", false)]
    public void MetadataExport_RecognizesEveryExportedSidecarExtension(string fileName, bool expected)
    {
        Assert.Equal(expected, NebulaMetadataExportService.IsMetadataSidecarPath(fileName));
    }

    [Theory]
    [InlineData("movie.mkv", true)]
    [InlineData("movie.mp4", true)]
    [InlineData("movie.wmv", true)]
    [InlineData("poster.nfo", false)]
    [InlineData("poster.jpg", false)]
    [InlineData("movie.strm", false)]
    public void MetadataExport_OnlyMediaPayloadsCanReleasePendingMarker(string fileName, bool expected)
    {
        Assert.Equal(expected, NebulaMetadataExportService.IsMediaPayloadPath(fileName));
    }

    [Theory]
    [InlineData("movie.wmv", true)]
    [InlineData("movie.mkv", true)]
    [InlineData("movie.mp4", true)]
    [InlineData("movie.avi", true)]
    [InlineData("movie.ts", true)]
    [InlineData("subtitle.srt", false)]
    [InlineData("poster.nfo", false)]
    [InlineData("poster.jpg", false)]
    [InlineData("movie.strm", false)]
    [InlineData("movie.txt", false)]
    public void MetadataExport_OnlyMediaPayloadsAreUploadable(string fileName, bool expected)
    {
        Assert.Equal(expected, NebulaMetadataExportService.IsUploadablePath(fileName));
    }

    [Fact]
    public void NebulaDownloaderEngine_SupportsAllCompatibleMediaFormats()
    {
        Assert.Contains(".strm", NebulaDownloaderEngine.SupportedMediaExtensions);
        Assert.Contains(".mkv", NebulaDownloaderEngine.SupportedMediaExtensions);
        Assert.Contains(".mp4", NebulaDownloaderEngine.SupportedMediaExtensions);
        Assert.Contains(".avi", NebulaDownloaderEngine.SupportedMediaExtensions);
        Assert.Contains(".mov", NebulaDownloaderEngine.SupportedMediaExtensions);
        Assert.Contains(".wmv", NebulaDownloaderEngine.SupportedMediaExtensions);
        Assert.Contains(".m4v", NebulaDownloaderEngine.SupportedMediaExtensions);
        Assert.Contains(".ts", NebulaDownloaderEngine.SupportedMediaExtensions);
        Assert.Contains(".webm", NebulaDownloaderEngine.SupportedMediaExtensions);
        Assert.Contains(".flv", NebulaDownloaderEngine.SupportedMediaExtensions);
        Assert.Contains(".iso", NebulaDownloaderEngine.SupportedMediaExtensions);
        Assert.Contains(".mp3", NebulaDownloaderEngine.SupportedMediaExtensions);
        Assert.Contains(".flac", NebulaDownloaderEngine.SupportedMediaExtensions);

        Assert.Contains(".srt", NebulaDownloaderEngine.SupportedSidecarExtensions);
        Assert.Contains(".nfo", NebulaDownloaderEngine.SupportedSidecarExtensions);
        Assert.Contains(".jpg", NebulaDownloaderEngine.SupportedSidecarExtensions);
    }

    [Theory]
    [InlineData(@"strm\Filmes\Matrix\Matrix.strm", "Filmes/Matrix")]
    [InlineData(@"strm\Series\Dark\Season 1\Dark.S01E01.strm", "Series/Dark/Season 1")]
    [InlineData(@"strm\Porno\Studio\Cena.strm", "Porno")]
    public void MetadataExport_AutomaticRouteMatchesDownloader(string relativePath, string expectedDirectory)
    {
        var actual = NebulaMetadataExportService.GetAutomaticStageRelativeDirectory(
            relativePath,
            Path.GetFileName(relativePath));

        Assert.Equal(expectedDirectory, actual);
    }

    [Fact]
    public void MetadataExport_AutomaticRouteRejectsPathOutsideNebulaRoot()
    {
        Assert.Null(NebulaMetadataExportService.GetAutomaticStageRelativeDirectory(
            @"..\outside\movie.strm",
            "movie.strm"));
    }

    [Fact]
    public void MetadataExport_AutomaticRouteAllowsFileNamesStartingWithTwoDots()
    {
        Assert.Equal("Filmes", NebulaMetadataExportService.GetAutomaticStageRelativeDirectory(
            "..movie.strm",
            "..movie.strm"));
    }

    [Fact]
    public void MetadataExport_EmptyDirectoryIsAnOrphan()
    {
        var directory = Path.Combine(Path.GetTempPath(), "nebula-orphan-marker-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);

        try
        {
            Assert.True(NebulaMetadataExportService.IsOrphanPendingMarkerDirectory(directory));
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public void MetadataExport_DirectoryWithMediaIsNotAnOrphan()
    {
        var directory = Path.Combine(Path.GetTempPath(), "nebula-active-marker-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);

        try
        {
            File.WriteAllText(Path.Combine(directory, "movie.mkv"), "payload");
            Assert.False(NebulaMetadataExportService.IsOrphanPendingMarkerDirectory(directory));
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Theory]
    [InlineData(@"C:\staging\strm\Filmes\Avatar\Avatar.mkv", @"C:\staging", "Filmes/Avatar")]
    [InlineData(@"C:\staging\Filmes\Avatar\Avatar.mkv", @"C:\staging", "Filmes/Avatar")]
    [InlineData(@"C:\staging\strm\Series\Breaking Bad\S01E01.mp4", @"C:\staging", "Series/Breaking Bad")]
    public void NebulaStagingWatcher_GetRelativeDirectory_StripsLeadingStrm(string filePath, string stagingRoot, string expectedRelDir)
    {
        var getRelDirMethod = typeof(NebulaStagingWatcher).GetMethod(
            "GetRelativeDirectory",
            BindingFlags.Static | BindingFlags.NonPublic);

        Assert.NotNull(getRelDirMethod);
        var result = (string?)getRelDirMethod.Invoke(null, [filePath, new[] { stagingRoot }]);

        Assert.Equal(expectedRelDir, result);
    }

    [Theory]
    [InlineData(@"C:\staging_backup\Filmes\Avatar", @"C:\staging", false)]
    [InlineData(@"C:\staging\Filmes\Avatar", @"C:\staging", true)]
    public void NebulaStagingWatcher_PathContainment_DoesNotAcceptPrefixCollisions(string filePath, string stagingRoot, bool expected)
    {
        var getRelDirMethod = typeof(NebulaStagingWatcher).GetMethod(
            "GetRelativeDirectory",
            BindingFlags.Static | BindingFlags.NonPublic);

        Assert.NotNull(getRelDirMethod);
        var result = (string?)getRelDirMethod.Invoke(null, [Path.Combine(filePath, "video.mkv"), new[] { stagingRoot }]);

        Assert.Equal(expected, !string.IsNullOrEmpty(result));
    }

    [Fact]
    public void DownloaderCleanup_PreservesDirectoriesContainingSidecars()
    {
        var root = Path.Combine(Path.GetTempPath(), "nebula-cleanup-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, "movie.nfo"), "<movie />");

        try
        {
            using var engine = new NebulaDownloaderEngine(
                null!,
                null!,
                NullLogger<NebulaDownloaderEngine>.Instance);
            var cleanupMethod = typeof(NebulaDownloaderEngine).GetMethod(
                "CleanDirectoryRecursive",
                BindingFlags.Instance | BindingFlags.NonPublic);

            Assert.NotNull(cleanupMethod);
            cleanupMethod.Invoke(engine, [root]);

            Assert.True(Directory.Exists(root));
            Assert.True(File.Exists(Path.Combine(root, "movie.nfo")));
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }

    [Fact]
    public void Downloader_DeleteAssociatedSidecars_PreservesNfoAndSidecarsOfCompletedMedia()
    {
        var root = Path.Combine(Path.GetTempPath(), "nebula-sidecar-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var mediaFile = Path.Combine(root, "Filme (2022).strm");
        var nfoFile = Path.Combine(root, "Filme (2022).nfo");
        var srtFile = Path.Combine(root, "Filme (2022).srt");
        var posterFile = Path.Combine(root, "poster.jpg");

        File.WriteAllText(mediaFile, "http://example.com");
        File.WriteAllText(nfoFile, "<movie />");
        File.WriteAllText(srtFile, "1\n00:00:01 --> 00:00:02\nTeste");
        File.WriteAllText(posterFile, "fake image");

        try
        {
            using var engine = new NebulaDownloaderEngine(
                null!,
                null!,
                NullLogger<NebulaDownloaderEngine>.Instance);
            var deleteSidecarsMethod = typeof(NebulaDownloaderEngine).GetMethod(
                "DeleteAssociatedSidecars",
                BindingFlags.Instance | BindingFlags.NonPublic);

            Assert.NotNull(deleteSidecarsMethod);
            deleteSidecarsMethod.Invoke(engine, [mediaFile, "Filme (2022)"]);

            // Metadados e sidecars ficam no servidor como cache de exibição: o
            // carregamento do web e do aplicativo depende deles.
            Assert.True(File.Exists(nfoFile));
            Assert.True(File.Exists(srtFile));
            Assert.True(File.Exists(posterFile));
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }

    [Fact]
    public void Downloader_DeleteTargetStageDirectoryIfCompleted_PreservesProtectedCacheFiles()
    {
        var root = Path.Combine(Path.GetTempPath(), "nebula-stage-clean-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var nfoFile = Path.Combine(root, "Filme.nfo");
        var jpgFile = Path.Combine(root, "cover.jpg");
        var leftoverFile = Path.Combine(root, "trace.log");
        File.WriteAllText(nfoFile, "<movie />");
        File.WriteAllText(jpgFile, "image");
        File.WriteAllText(leftoverFile, "log");

        try
        {
            using var engine = new NebulaDownloaderEngine(
                null!,
                null!,
                NullLogger<NebulaDownloaderEngine>.Instance);
            var cleanStageMethod = typeof(NebulaDownloaderEngine).GetMethod(
                "DeleteTargetStageDirectoryIfCompleted",
                BindingFlags.Instance | BindingFlags.NonPublic);

            Assert.NotNull(cleanStageMethod);
            cleanStageMethod.Invoke(engine, [root]);

            // O stage é transitório apenas para arquivos não protegidos. NFO e
            // imagens continuam no cache local para a exibição da biblioteca.
            Assert.False(File.Exists(leftoverFile));
            Assert.True(File.Exists(nfoFile));
            Assert.True(File.Exists(jpgFile));
            Assert.True(Directory.Exists(root));
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }

    [Fact]
    public void MetadataExport_PendingMarkerIsRemovedOnlyByExplicitRelease()
    {
        var directory = Path.Combine(Path.GetTempPath(), "nebula-metadata-marker-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var marker = Path.Combine(directory, NebulaMetadataExportService.PendingMarkerFileName);
        File.WriteAllText(marker, "pending");

        try
        {
            Assert.True(File.Exists(marker));

            NebulaMetadataExportService.RemovePendingMarker(directory);

            Assert.False(File.Exists(marker));
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, true);
            }
        }
    }

    [Fact]
    public void MetadataExport_CompletedMediaRetryReleasesPendingMarker()
    {
        var directory = Path.Combine(Path.GetTempPath(), "nebula-completed-media-marker-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var mediaPath = Path.Combine(directory, "movie.mkv");
        var marker = Path.Combine(directory, NebulaMetadataExportService.PendingMarkerFileName);
        File.WriteAllText(mediaPath, "payload");
        File.WriteAllText(marker, "pending");

        try
        {
            NebulaMetadataExportService.ReleasePendingMarkerForMedia(mediaPath);

            Assert.False(File.Exists(marker));
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, true);
            }
        }
    }

    [Fact]
    public void StagingWatcher_DetectsPendingMetadataMarkerInMediaDirectory()
    {
        var directory = Path.Combine(Path.GetTempPath(), "nebula-staging-marker-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var mediaPath = Path.Combine(directory, "movie.mkv");
        var marker = Path.Combine(directory, NebulaMetadataExportService.PendingMarkerFileName);

        try
        {
            var method = typeof(NebulaStagingWatcher).GetMethod(
                "HasPendingMetadataMarker",
                BindingFlags.Static | BindingFlags.NonPublic);

            Assert.NotNull(method);
            Assert.False((bool)method.Invoke(null, [mediaPath])!);

            File.WriteAllText(marker, "pending");

            Assert.True((bool)method.Invoke(null, [mediaPath])!);
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, true);
            }
        }
    }

    [Theory]
    [InlineData("/raphael", true)]
    [InlineData("/raphael/Filmes", true)]
    [InlineData("/raphaelBackup", false)]
    public void NebulaMongoContext_RaphaelPath_DoesNotAcceptPrefixCollisions(string path, bool expected)
    {
        Assert.Equal(expected, NebulaMongoContext.IsRaphaelPath(path));
    }

    [Theory]
    [InlineData(@"D:\midias\strm\Filmes\Avatar\Avatar.strm", @"D:\midias", "Filmes" + @"\Avatar")]
    [InlineData(@"D:\midias\Filmes\Avatar\Avatar.strm", @"D:\midias", "Filmes" + @"\Avatar")]
    public void NebulaDownloaderEngine_GetRelativePathFromSource_StripsLeadingStrm(string filePath, string monitorRoot, string expectedRelPath)
    {
        var getRelPathMethod = typeof(NebulaDownloaderEngine).GetMethod(
            "GetRelativePathFromSource",
            BindingFlags.Static | BindingFlags.NonPublic);

        Assert.NotNull(getRelPathMethod);
        var result = (string?)getRelPathMethod.Invoke(null, [filePath, new System.Collections.Generic.List<string> { monitorRoot }]);

        Assert.Equal(expectedRelPath, result);
    }

    [Fact]
    public void NebulaDownloader_PathContainment_DoesNotAcceptPrefixCollisions()
    {
        Assert.False(NebulaDownloaderEngine.IsPathWithinRoot(@"D:\midias_backup\Filmes", @"D:\midias"));
        Assert.True(NebulaDownloaderEngine.IsPathWithinRoot(@"D:\midias\Filmes", @"D:\midias"));
    }

    [Theory]
    // Filmes vão para a pasta Filmes
    [InlineData("Avatar (2009)", "Avatar.mkv", "Filmes/Avatar (2009)")]
    [InlineData("Filmes/Avatar (2009)", "Avatar.mkv", "Filmes/Avatar (2009)")]
    [InlineData("strm/Filmes/Matrix (1999)", "Matrix.mp4", "Filmes/Matrix (1999)")]
    [InlineData(null, "Matrix.mp4", "Filmes")]
    [InlineData("", "Gladiator.mkv", "Filmes")]
    // Series vão para Series preservando todas as subpastas
    [InlineData("Breaking Bad/Season 01", "S01E01.mkv", "Series/Breaking Bad/Season 01")]
    [InlineData("Series/Game of Thrones/Temporada 2", "GOT 2x01.mp4", "Series/Game of Thrones/Temporada 2")]
    [InlineData("strm/Series/Dark/Season 1", "Dark.S01E01.mkv", "Series/Dark/Season 1")]
    [InlineData("Novelas/Chiquititas/Temporada 1", "Chiquititas S01E01.mkv", "Novelas/Chiquititas/Temporada 1")]
    // Animações vão para a raiz Animações, qualquer que seja a origem
    [InlineData("Animações/Dragon Ball Z/Season 01", "Dragon Ball Z - S01E01.mkv", "Animações/Dragon Ball Z/Season 01")]
    [InlineData(@"Series\Animações\Dragon Ball Z\Season 01", "Dragon Ball Z - S01E01.mkv", "Animações/Dragon Ball Z/Season 01")]
    [InlineData("strm/Animações/Dragon Ball Z/Season 1", "DBZ.S01E01.mkv", "Animações/Dragon Ball Z/Season 1")]
    [InlineData("Anime/Dragon Ball Z/Season 01", "Dragon Ball Z - S01E01.mkv", "Animações/Dragon Ball Z/Season 01")]
    [InlineData(null, "Lost.S01E01.mkv", "Series")]
    // Porno vai SEMPRE diretamente para Porno sem nenhuma subpasta
    [InlineData("Atriz XYZ/Subpasta1/Subpasta2", "video_xxx.mp4", "Porno")]
    [InlineData("Porno/Studio/Cena", "cena.mp4", "Porno")]
    [InlineData("Adulto", "video.mp4", "Porno")]
    [InlineData("strm/Porno/Hentai Studio", "ep1.mkv", "Porno")]
    [InlineData(null, "Hentai Episode 1.mkv", "Porno")]
    // Filmes guardados dentro de 'Series\Filmes' continuam indo para a raiz Filmes
    [InlineData(@"Series\Filmes\O Show dos Muppets (2026)", "O Show dos Muppets (2026).mkv", "Filmes/O Show dos Muppets (2026)")]
    [InlineData(@"Series\Filmes\10x10 - O Cativeiro (2018)", "10x10 - O Cativeiro (2018).mkv", "Filmes/10x10 - O Cativeiro (2018)")]
    [InlineData(@"Nebula\Filmes\Matrix (1999)", "Matrix.mp4", "Filmes/Matrix (1999)")]
    // Raiz de categoria duplicada nunca é preservada
    [InlineData(@"Series\Series\BoJack Horseman\Season 03", "BoJack Horseman - S03E11.mkv", "Series/BoJack Horseman/Season 03")]
    [InlineData(@"strm\Series\Dark\Season 1", "Dark.S01E01.mkv", "Series/Dark/Season 1")]
    // Doramas roteados para Doramas
    [InlineData(@"Doramas\The Guest (2025)\Season 01", "The.Guest.S01E01.mkv", "Doramas/The Guest (2025)/Season 01")]
    [InlineData(@"Series\Doramas\Encounter (2021) (LEG)\Season 01", "Encounter.S01E01.mkv", "Doramas/Encounter (2021) (LEG)/Season 01")]
    public void NebulaUploadEngine_RouteMediaRelativeDirectory_FollowsCategoryRules(string? relDir, string filename, string expected)
    {
        var result = NebulaUploadEngine.RouteMediaRelativeDirectory(relDir, filename);
        Assert.Equal(expected, result);
    }

    [Theory]
    // Filmes sob Nebula/Filmes/NomeDoFilme
    [InlineData("Avatar (2009)", "Avatar.mkv", "Nebula", "Filmes", "Avatar (2009)")]
    [InlineData("Filmes/Matrix (1999)", "Matrix.mp4", "Nebula", "Filmes", "Matrix (1999)")]
    [InlineData(null, "Gladiator (2000).mkv", "Nebula", "Filmes", "Gladiator (2000)")]
    // Series sob Nebula/Series/Show/Season ##
    [InlineData("Breaking Bad/Season 01", "S01E01.mkv", "Nebula", "Series", "Breaking Bad", "Season 01")]
    [InlineData("Series/Game of Thrones/Temporada 2", "GOT 2x01.mp4", "Nebula", "Series", "Game of Thrones", "Season 02")]
    [InlineData("Series/Dark/Season 1", "Dark.S01E01.mkv", "Nebula", "Series", "Dark", "Season 01")]
    [InlineData("Dark", "Dark.S03E05.mkv", "Nebula", "Series", "Dark", "Season 03")]
    // Porno sob Nebula/Porno
    [InlineData("Porno/Cena", "video_xxx.mp4", "Nebula", "Porno", null, null)]
    [InlineData("Adulto", "video.mp4", "Nebula", "Porno", null, null)]
    // Animações sob Nebula/Animações/NomeDaAnimacao/Season ##
    [InlineData("Animações/Dragon Ball Z/Season 01", "Dragon Ball Z - S01E01.mkv", "Nebula", "Animações", "Dragon Ball Z", "Season 01")]
    [InlineData(@"Series\Animações\Dragon Ball Z\Season 01", "Dragon Ball Z - S01E01.mkv", "Nebula", "Animações", "Dragon Ball Z", "Season 01")]
    [InlineData("Anime/Dragon Ball Z", "Dragon Ball Z - Ep 01.mkv", "Nebula", "Animações", "Dragon Ball Z", "Season 01")]
    // Novelas sob Nebula/Novelas/NomeDaNovela/Season ##
    [InlineData("Novelas/Chiquititas/Temporada 1", "Chiquititas S01E01.mkv", "Nebula", "Novelas", "Chiquititas", "Season 01")]
    // Doramas sob Nebula/Doramas/NomeDoDorama/Season ##
    [InlineData("Doramas/The Guest/Season 01", "The Guest S01E01.mkv", "Nebula", "Doramas", "The Guest", "Season 01")]
    [InlineData(@"Series\Doramas\Encounter\Season 01", "Encounter S01E01.mkv", "Nebula", "Doramas", "Encounter", "Season 01")]
    // Mesma árvore de destino para a mesma mídia, qualquer que seja a origem
    [InlineData(@"Series\Filmes\O Show dos Muppets (2026)", "O Show dos Muppets (2026).mkv", "Nebula", "Filmes", "O Show dos Muppets (2026)")]
    [InlineData(@"Series\Series\BoJack Horseman\Season 03", "BoJack Horseman - S03E11.mkv", "Nebula", "Series", "BoJack Horseman", "Season 03")]
    [InlineData(@"strm\Series\Dark\Season 1", "Dark.S01E01.mkv", "Nebula", "Series", "Dark", "Season 01")]
    public void NebulaStrmGenerator_RouteStrmRelativeDirectory_FollowsStandardHierarchy(
        string? relDir,
        string filename,
        string p1,
        string p2,
        string? p3 = null,
        string? p4 = null)
    {
        var parts = new System.Collections.Generic.List<string> { p1, p2 };
        if (p3 != null)
        {
            parts.Add(p3);
        }

        if (p4 != null)
        {
            parts.Add(p4);
        }
        var expected = Path.Combine(parts.ToArray());

        var result = NebulaStrmGenerator.RouteStrmRelativeDirectory(relDir, filename);
        Assert.Equal(expected, result);
    }

    [Fact]
    public void NebulaStrmGenerator_BuildStrmTargetUrl_PointsToIpAndPath_NeverDriveN()
    {
        var config = new MediaBrowser.Model.Configuration.NebulaFtpConfiguration
        {
            ServerHost = "192.168.1.100",
            ServerPort = 2121,
            UseMappedDrive = true,
            DriveLetter = "N:",
            Username = "user",
            Password = "password",
            EmbedFtpCredentialsInStrmUrls = true
        };

        var url = NebulaStrmGenerator.BuildStrmTargetUrl(config, "Filmes/Matrix (1999)", "Matrix.mp4");

        Assert.DoesNotContain("N:", url, StringComparison.OrdinalIgnoreCase);
        Assert.StartsWith("ftp://user:password@192.168.1.100:2121/", url, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Filmes/Matrix%20%281999%29/Matrix.mp4", url, StringComparison.Ordinal);
    }

    [Fact]
    public void NebulaStrmGenerator_BuildStrmTargetUrl_DoesNotEmbedFtpCredentialsByDefault()
    {
        var config = new MediaBrowser.Model.Configuration.NebulaFtpConfiguration
        {
            ServerHost = "192.168.1.100",
            ServerPort = 2121,
            Username = "user",
            Password = "password"
        };

        var url = NebulaStrmGenerator.BuildStrmTargetUrl(config, "Filmes", "Movie.mp4");

        Assert.Equal("ftp://192.168.1.100:2121/Filmes/Movie.mp4", url);
        Assert.DoesNotContain("password", url, StringComparison.Ordinal);
    }

    [Fact]
    public void NebulaStrmGenerator_BuildStrmTargetUrl_WithoutAuth_GeneratesCleanFtpUrl()
    {
        var config = new MediaBrowser.Model.Configuration.NebulaFtpConfiguration
        {
            ServerHost = "10.0.0.5",
            ServerPort = 2121,
            UseMappedDrive = false,
            Username = string.Empty,
            Password = string.Empty
        };

        var url = NebulaStrmGenerator.BuildStrmTargetUrl(config, "Series/Dark/Season 01", "Dark.S01E01.mkv");

        Assert.DoesNotContain("N:", url, StringComparison.OrdinalIgnoreCase);
        Assert.StartsWith("ftp://10.0.0.5:2121/", url, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Series/Dark/Season%2001/Dark.S01E01.mkv", url, StringComparison.Ordinal);
    }

    [Fact]
    public void NebulaStrmGenerator_BuildStrmTargetUrl_HttpIncludesStreamToken()
    {
        var config = new MediaBrowser.Model.Configuration.NebulaFtpConfiguration
        {
            ServerHost = "192.168.1.100",
            HttpStreamPort = 2123,
            HttpStreamToken = "token with spaces"
        };

        var url = NebulaStrmGenerator.BuildStrmTargetUrl(config, "Filmes", "Movie.mp4", useHttp: true);

        Assert.Equal("http://192.168.1.100:2123/stream?id=Filmes/Movie.mp4&token=token%20with%20spaces", url);
    }

    [Fact]
    public void NebulaFtpManager_DoesNotMountMonitoredMediaPaths_AndRemovesExistingMonitoredPaths()
    {
        var libraryManagerMock = new Mock<ILibraryManager>(MockBehavior.Strict);

        var moviesFolder = new VirtualFolderInfo
        {
            Name = "Filmes",
            Locations = new[] { @"D:\midias\Filmes", @"D:\External\Movies" }
        };
        var seriesFolder = new VirtualFolderInfo
        {
            Name = "Series",
            Locations = new[] { @"D:\midias2\Series" }
        };

        libraryManagerMock.Setup(m => m.GetVirtualFolders())
            .Returns(new List<VirtualFolderInfo> { moviesFolder, seriesFolder });
        libraryManagerMock.Setup(m => m.RemoveMediaPath("Filmes", @"D:\midias\Filmes"));
        libraryManagerMock.Setup(m => m.RemoveMediaPath("Series", @"D:\midias2\Series"));

        var manager = new NebulaFtpManager(
            null!,
            NullLogger<NebulaFtpManager>.Instance,
            NullLoggerFactory.Instance,
            libraryManager: libraryManagerMock.Object);

        var config = new NebulaFtpConfiguration
        {
            MonitorPaths = new[] { @"D:\midias", @"D:\midias2" }
        };

        manager.RemoveMonitoredMediaLibraryPaths(config);

        libraryManagerMock.Verify(m => m.RemoveMediaPath("Filmes", @"D:\midias\Filmes"), Times.Once);
        libraryManagerMock.Verify(m => m.RemoveMediaPath("Series", @"D:\midias2\Series"), Times.Once);
        libraryManagerMock.Verify(m => m.RemoveMediaPath(It.IsAny<string>(), @"D:\External\Movies"), Times.Never);
        libraryManagerMock.Verify(m => m.AddMediaPath(It.IsAny<string>(), It.IsAny<MediaPathInfo>()), Times.Never);
    }

    [Fact]
    public void CleanEmptyParentDirectories_RemovesEmptyFolders_UpToStageRoot()
    {
        var stageRoot = Path.Combine(Path.GetTempPath(), "nebula_stage_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stageRoot);
        try
        {
            var nestedDir = Path.Combine(stageRoot, "Series", "ShowName", "Season 01");
            Directory.CreateDirectory(nestedDir);
            var file = Path.Combine(nestedDir, "episode1.mkv");
            File.WriteAllText(file, "dummy content");

            using var engine = new NebulaUploadEngine(
                null!,
                null!,
                uploadConcurrency: 1,
                chunkSizeMb: 16,
                deleteSourceAfterUpload: true,
                NullLogger<NebulaUploadEngine>.Instance,
                getStagingRoots: () => new[] { stageRoot });

            // Simula a remoção do arquivo de staging
            File.Delete(file);
            engine.CleanEmptyParentDirectories(file);

            // As subpastas vazias devem ter sido removidas
            Assert.False(Directory.Exists(nestedDir));
            Assert.False(Directory.Exists(Path.Combine(stageRoot, "Series", "ShowName")));
            Assert.False(Directory.Exists(Path.Combine(stageRoot, "Series")));

            // A raiz de staging NÃO deve ser removida
            Assert.True(Directory.Exists(stageRoot));
        }
        finally
        {
            if (Directory.Exists(stageRoot))
            {
                Directory.Delete(stageRoot, true);
            }
        }
    }

    [Fact]
    public void CleanEmptyParentDirectories_PreservesFolder_WhenOtherFilesRemain()
    {
        var stageRoot = Path.Combine(Path.GetTempPath(), "nebula_stage_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stageRoot);
        try
        {
            var movieDir = Path.Combine(stageRoot, "Filmes", "Inception (2010)");
            Directory.CreateDirectory(movieDir);
            var mediaFile = Path.Combine(movieDir, "Inception.mkv");
            var sidecarFile = Path.Combine(movieDir, "Inception.nfo");
            File.WriteAllText(mediaFile, "media");
            File.WriteAllText(sidecarFile, "nfo");

            using var engine = new NebulaUploadEngine(
                null!,
                null!,
                uploadConcurrency: 1,
                chunkSizeMb: 16,
                deleteSourceAfterUpload: true,
                NullLogger<NebulaUploadEngine>.Instance,
                getStagingRoots: () => new[] { stageRoot });

            // Remove apenas o arquivo de mídia, mas o sidecar ainda permanece na pasta
            File.Delete(mediaFile);
            engine.CleanEmptyParentDirectories(mediaFile);

            // A pasta NÃO deve ser excluída pois o sidecar ainda está nela
            Assert.True(Directory.Exists(movieDir));
            Assert.True(File.Exists(sidecarFile));

            // Agora remove o sidecar também
            File.Delete(sidecarFile);
            engine.CleanEmptyParentDirectories(sidecarFile);

            // Agora a pasta do filme e a pasta Filmes devem ser removidas
            Assert.False(Directory.Exists(movieDir));
            Assert.False(Directory.Exists(Path.Combine(stageRoot, "Filmes")));

            // Raiz de staging mantida intacta
            Assert.True(Directory.Exists(stageRoot));
        }
        finally
        {
            if (Directory.Exists(stageRoot))
            {
                Directory.Delete(stageRoot, true);
            }
        }
    }
}
