#pragma warning disable CA1707 // Identifiers should not contain underscores
#pragma warning disable CA1001 // Types that own disposable fields should be disposable
#pragma warning disable CA1307 // StringComparison
#pragma warning disable CA1308 // ToLowerInvariant

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.Nebula;
using Microsoft.Extensions.Logging;
using MongoDB.Bson;
using MongoDB.Driver;
using MulletaFlix.Database.Implementations.Contexts;
using MulletaFlix.Database.Implementations.Entities;
using MulletaFlix.Database.Implementations.Enums;
using Microsoft.EntityFrameworkCore;

namespace Jellyfin.Server.Implementations.Nebula;

/// <summary>
/// Serviço nativo em C# para backup e restauração de usuários entre MongoDB e Supabase Cloud.
/// </summary>
public sealed class NebulaSupabaseSyncService : IDisposable
{
    private static readonly TimeSpan MaxSupabaseRetryAfter = TimeSpan.FromSeconds(60);
    private sealed record RemoteBackupState(DateTime CreatedAtUtc, DateTime? SyncStartedAtUtc, int TotalFiles);

    public const string MeterName = "MulletaFlix.Nebula.SupabaseSync";
    internal const int SupabaseRestorePageSize = 100;
    internal static readonly TimeSpan AutomaticBackupUploadIdleCheckInterval = TimeSpan.FromSeconds(30);

    private static readonly Meter SyncMeter = new(MeterName);
    private static readonly Counter<long> OperationCounter = SyncMeter.CreateCounter<long>("mulletaflix.supabase.operations");
    private static readonly Histogram<double> OperationDuration = SyncMeter.CreateHistogram<double>("mulletaflix.supabase.operation.duration", "s");
    private static readonly UpDownCounter<long> ActiveOperations = SyncMeter.CreateUpDownCounter<long>("mulletaflix.supabase.active_operations");
    public const string ServiceRoleKeyRequiredMessage = "O backup e a restauração exigem a Secret key do Supabase (sb_secret_... ou chave JWT com role service_role). Não use a chave publishable/anon e não conceda permissões de escrita à role anon.";

    private readonly ILogger<NebulaSupabaseSyncService> _logger;
    private readonly NebulaMongoContext _mongoContext;
    private readonly IDbContextFactory<UsersDbContext>? _usersDbProvider;
    private readonly string _botTokensCollection;
    private readonly HttpClient _httpClient;
    private readonly TimeSpan _continuousSyncShutdownTimeout;
    private readonly SemaphoreSlim _backupGate = new(1, 1);
    private readonly object _continuousSyncLifecycleLock = new();
    private CancellationTokenSource? _continuousSyncCts;
    private Task? _continuousSyncTask;
    private Task? _continuousUsersBackupTask;
    private DateTime? _lastSuccessfulBackupTime;
    private DateTime? _lastSuccessfulRestoreTime;
    private bool _disposed;
    private bool _resourcesDisposed;

    /// <summary>
    /// Obtém a data e hora UTC do último backup bem-sucedido realizado nesta sessão.
    /// </summary>
    public DateTime? LastSuccessfulBackupTime => _lastSuccessfulBackupTime;

    /// <summary>
    /// Obtém a data e hora UTC da última restauração bem-sucedida realizada nesta sessão.
    /// </summary>
    public DateTime? LastSuccessfulRestoreTime => _lastSuccessfulRestoreTime;

    internal static TimeSpan GetAutomaticBackupDelay(int consecutiveFailures, int intervalMinutes)
    {
        var maximumDelay = TimeSpan.FromMinutes(Math.Max(5, intervalMinutes));
        if (consecutiveFailures <= 0)
        {
            return maximumDelay;
        }

        var delay = TimeSpan.FromMinutes(1);
        for (var failure = 1; failure < consecutiveFailures && delay < maximumDelay; failure++)
        {
            var doubledTicks = delay.Ticks <= maximumDelay.Ticks / 2 ? delay.Ticks * 2 : maximumDelay.Ticks;
            delay = TimeSpan.FromTicks(Math.Min(doubledTicks, maximumDelay.Ticks));
        }

        return delay;
    }

    private void LogAutomaticBackupRetry(int consecutiveFailures, int intervalMinutes, Action<string>? progressAction, Exception? exception = null)
    {
        var delay = GetAutomaticBackupDelay(consecutiveFailures, intervalMinutes);
        var message = $"[SUPABASE-AUTO-SYNC] Backup automático falhou; nova tentativa em {delay.TotalMinutes:0} min (falhas consecutivas: {consecutiveFailures}).";
        if (exception is null)
        {
            _logger.LogWarning("{Message}", message);
        }
        else
        {
            _logger.LogWarning(exception, "{Message}", message);
        }

        progressAction?.Invoke(message);
    }

    internal async Task RunAutomaticBackupLoopAsync(
        Func<CancellationToken, Task<NebulaSupabaseBackupResultDto>> backupOperation,
        Func<TimeSpan, CancellationToken, Task> delayAsync,
        int intervalMinutes,
        Action<string>? progressAction,
        CancellationToken cancellationToken)
    {
        _logger.LogInformation("[SUPABASE-AUTO-SYNC] Loop de sincronização contínua iniciado (Intervalo: {Min} min).", intervalMinutes);
        var consecutiveFailures = 0;
        var firstAttempt = true;

        while (!cancellationToken.IsCancellationRequested)
        {
            var retrying = consecutiveFailures > 0;
            var delay = firstAttempt ? TimeSpan.Zero : GetAutomaticBackupDelay(consecutiveFailures, intervalMinutes);
            firstAttempt = false;

            try
            {
                if (delay > TimeSpan.Zero)
                {
                    await delayAsync(delay, cancellationToken).ConfigureAwait(false);
                    if (retrying)
                    {
                        _logger.LogInformation("[SUPABASE-AUTO-SYNC] Executando nova tentativa automática após {DelayMinutes} min.", delay.TotalMinutes);
                    }
                    else
                    {
                        _logger.LogInformation("[SUPABASE-AUTO-SYNC] Executando sincronização periódica programada...");
                    }
                }

                var result = await backupOperation(cancellationToken).ConfigureAwait(false);
                if (result.Success)
                {
                    consecutiveFailures = 0;
                }
                else
                {
                    consecutiveFailures++;
                    LogAutomaticBackupRetry(consecutiveFailures, intervalMinutes, progressAction);
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                consecutiveFailures++;
                LogAutomaticBackupRetry(consecutiveFailures, intervalMinutes, progressAction, ex);
            }
        }
    }

    /// <summary>
    /// Verifica se a chave pode ser usada pelo backend para acessar tabelas protegidas por RLS.
    /// Chaves publishable/anon nunca devem receber permissões de escrita.
    /// </summary>
    public static bool IsServiceRoleKey(string? key)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            return false;
        }

        var value = key.Trim();
        if (value.StartsWith("sb_secret_", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (value.StartsWith("sb_publishable_", StringComparison.OrdinalIgnoreCase) ||
            value.StartsWith("sb_anon_", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        // Chaves JWT legadas carregam o papel no payload. Só service_role pode
        // operar as tabelas de backup com as políticas atuais.
        var parts = value.Split('.');
        if (parts.Length == 3)
        {
            try
            {
                var payload = parts[1].Replace('-', '+').Replace('_', '/');
                payload += new string('=', (4 - (payload.Length % 4)) % 4);
                using var document = JsonDocument.Parse(Convert.FromBase64String(payload));
                if (document.RootElement.TryGetProperty("role", out var role) && role.ValueKind == JsonValueKind.String)
                {
                    return string.Equals(role.GetString(), "service_role", StringComparison.OrdinalIgnoreCase);
                }
            }
            catch (FormatException)
            {
                // Chave não-JWT: mantém compatibilidade e deixa o Supabase validar.
            }
            catch (JsonException)
            {
                // Chave não-JWT: mantém compatibilidade e deixa o Supabase validar.
            }
        }

        // Formatos privados antigos podem não expor o papel localmente.
        return true;
    }

    /// <summary>
    /// Inicializa uma nova instância de <see cref="NebulaSupabaseSyncService"/>.
    /// </summary>
    public NebulaSupabaseSyncService(
        NebulaMongoContext mongoContext,
        ILogger<NebulaSupabaseSyncService> logger,
        IDbContextFactory<UsersDbContext>? usersDbProvider = null,
        string botTokensCollection = "bot_tokens")
        : this(mongoContext, logger, usersDbProvider, new HttpClient { Timeout = TimeSpan.FromMinutes(5) }, botTokensCollection, TimeSpan.FromSeconds(5))
    {
    }

    internal NebulaSupabaseSyncService(
        NebulaMongoContext mongoContext,
        ILogger<NebulaSupabaseSyncService> logger,
        IDbContextFactory<UsersDbContext>? usersDbProvider,
        HttpMessageHandler httpMessageHandler,
        string botTokensCollection = "bot_tokens",
        TimeSpan? continuousSyncShutdownTimeout = null)
        : this(
            mongoContext,
            logger,
            usersDbProvider,
            new HttpClient(httpMessageHandler) { Timeout = TimeSpan.FromMinutes(5) },
            botTokensCollection,
            continuousSyncShutdownTimeout ?? TimeSpan.FromSeconds(5))
    {
    }

    private NebulaSupabaseSyncService(
        NebulaMongoContext mongoContext,
        ILogger<NebulaSupabaseSyncService> logger,
        IDbContextFactory<UsersDbContext>? usersDbProvider,
        HttpClient httpClient,
        string botTokensCollection,
        TimeSpan continuousSyncShutdownTimeout)
    {
        _mongoContext = mongoContext;
        _logger = logger;
        _usersDbProvider = usersDbProvider;
        _botTokensCollection = string.IsNullOrWhiteSpace(botTokensCollection) ? "bot_tokens" : botTokensCollection.Trim();
        _httpClient = httpClient;
        _continuousSyncShutdownTimeout = continuousSyncShutdownTimeout > TimeSpan.Zero
            ? continuousSyncShutdownTimeout
            : throw new ArgumentOutOfRangeException(nameof(continuousSyncShutdownTimeout));
        _httpClient.DefaultRequestHeaders.Add("User-Agent", "MulletaFlix-Server/12.0");
    }

    /// <summary>
    /// Inicia o ciclo de sincronização contínua em segundo plano.
    /// </summary>
    public void StartContinuousSync(
        string supabaseUrl,
        string supabaseKey,
        int intervalMinutes = 360,
        Action<string>? progressAction = null,
        Action<NebulaSupabaseBackupResultDto>? usersBackupCompleted = null)
    {
        if (string.IsNullOrWhiteSpace(supabaseUrl) || string.IsNullOrWhiteSpace(supabaseKey))
        {
            _logger.LogWarning("[SUPABASE-AUTO-SYNC] Supabase não configurado; sincronização contínua desativada.");
            return;
        }

        lock (_continuousSyncLifecycleLock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!StopContinuousSyncCore())
            {
                _logger.LogWarning("[SUPABASE-AUTO-SYNC] O ciclo anterior ainda está encerrando; a nova sincronização não será iniciada.");
                return;
            }

            _continuousSyncCts = new CancellationTokenSource();
            var ct = _continuousSyncCts.Token;

            _continuousSyncTask = Task.Run(
                () => RunAutomaticBackupLoopAsync(
                    token => PerformAutomaticBackupWhenIdleAsync(supabaseUrl, supabaseKey, progressAction, token),
                    static (delay, token) => Task.Delay(delay, token),
                    intervalMinutes,
                    progressAction,
                    ct),
                ct);

            _continuousUsersBackupTask = Task.Run(async () =>
            {
                _logger.LogInformation("[SUPABASE-USERS-AUTO] Agendador de backup de usuários iniciado (intervalo: {IntervalHours} horas).", NebulaFtpConfiguration.DefaultSupabaseUsersBackupIntervalHours);
                while (!ct.IsCancellationRequested)
                {
                    try
                    {
                        var result = await PerformUsersBackupAsync(supabaseUrl, supabaseKey, progressAction, ct).ConfigureAwait(false);
                        usersBackupCompleted?.Invoke(result);
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested)
                    {
                        break;
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "[SUPABASE-USERS-AUTO] Falha inesperada no backup automático de usuários.");
                    }

                    try
                    {
                        await Task.Delay(TimeSpan.FromHours(NebulaFtpConfiguration.DefaultSupabaseUsersBackupIntervalHours), ct).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested)
                    {
                        break;
                    }
                }
            },
            ct);
        }
    }

    internal async Task<NebulaSupabaseBackupResultDto> PerformAutomaticBackupWhenIdleAsync(
        string supabaseUrl,
        string supabaseKey,
        Action<string>? progressAction,
        CancellationToken cancellationToken)
    {
        // Admission is reserved atomically inside PerformBackupCoreAsync. The gate
        // blocks new uploads before draining existing upload leases, closing the
        // check-idle/claim race that a status poll cannot prevent.
        return await PerformBackupAsync(supabaseUrl, supabaseKey, progressAction, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Encerra a sincronização contínua em segundo plano.
    /// </summary>
    public void StopContinuousSync()
    {
        lock (_continuousSyncLifecycleLock)
        {
            StopContinuousSyncCore();
        }
    }

    private bool StopContinuousSyncCore()
    {
        var cancellationSource = _continuousSyncCts;
        if (cancellationSource == null)
        {
            return true;
        }

        cancellationSource.Cancel();
        var tasks = new[] { _continuousSyncTask, _continuousUsersBackupTask }
            .Where(task => task != null)
            .Cast<Task>()
            .ToArray();
        var completion = Task.WhenAll(tasks);

        try
        {
            if (!completion.Wait(_continuousSyncShutdownTimeout))
            {
                _logger.LogWarning("[SUPABASE-AUTO-SYNC] O ciclo não encerrou em cinco segundos; os handles permanecem ativos e um novo ciclo será recusado.");
                _ = completion.ContinueWith(
                    completed =>
                    {
                        if (completed.IsFaulted)
                        {
                            _logger.LogError(completed.Exception, "[SUPABASE-AUTO-SYNC] Um ciclo contínuo terminou com falha após o cancelamento.");
                        }

                        lock (_continuousSyncLifecycleLock)
                        {
                            if (ReferenceEquals(_continuousSyncCts, cancellationSource))
                            {
                                CleanupContinuousSync(cancellationSource);
                                if (_disposed)
                                {
                                    DisposeOwnedResources();
                                }
                            }
                        }
                    },
                    CancellationToken.None,
                    TaskContinuationOptions.ExecuteSynchronously,
                    TaskScheduler.Default);

                return false;
            }
        }
        catch (AggregateException ex)
        {
            _logger.LogError(ex.Flatten(), "[SUPABASE-AUTO-SYNC] Um ciclo contínuo terminou com falha.");
        }

        CleanupContinuousSync(cancellationSource);
        return true;
    }

    private void CleanupContinuousSync(CancellationTokenSource cancellationSource)
    {
        if (!ReferenceEquals(_continuousSyncCts, cancellationSource))
        {
            return;
        }

        cancellationSource.Dispose();
        _continuousSyncCts = null;
        _continuousSyncTask = null;
        _continuousUsersBackupTask = null;
    }

    private void DisposeOwnedResources()
    {
        if (_resourcesDisposed)
        {
            return;
        }

        _httpClient.Dispose();
        _backupGate.Dispose();
        _resourcesDisposed = true;
    }

    /// <summary>
    /// Sincroniza um nó individual do MongoDB imediatamente para o Supabase.
    /// </summary>
    public async Task<bool> SyncSingleNodeAsync(string supabaseUrl, string supabaseKey, BsonDocument doc, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(supabaseUrl) || string.IsNullOrWhiteSpace(supabaseKey) || doc == null)
        {
            return false;
        }

        try
        {
            var record = ConvertBsonDocToSupabaseRecord(doc);
            var json = JsonSerializer.Serialize(new[] { record });

            var uri = $"{supabaseUrl.TrimEnd('/')}/rest/v1/nebula_files?on_conflict=id";
            using var req = new HttpRequestMessage(HttpMethod.Post, uri)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            };
            req.Headers.Add("apikey", supabaseKey);
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", supabaseKey);
            req.Headers.Add("Prefer", "resolution=merge-duplicates,return=minimal");

            using var resp = await _httpClient.SendAsync(req, cancellationToken).ConfigureAwait(false);
            if (resp.IsSuccessStatusCode)
            {
                _logger.LogDebug("[SUPABASE-SYNC] Nó '{Name}' sincronizado em tempo real com o Supabase.", record.Name);
                return true;
            }

            var errorBody = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            _logger.LogWarning("[SUPABASE-SYNC] Falha ao sincronizar nó '{Name}': HTTP {Code} - {Body}", record.Name, resp.StatusCode, errorBody);
            return false;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[SUPABASE-SYNC] Erro ao sincronizar nó individual.");
            return false;
        }
    }

    public async Task<List<string>> GetBotTokensAsync(string supabaseUrl, string supabaseKey, string tableName, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(supabaseUrl) || string.IsNullOrWhiteSpace(supabaseKey) || string.IsNullOrWhiteSpace(tableName))
        {
            return [];
        }

        try
        {
            // Supabase uses the canonical `token` column. Requesting the optional
            // legacy `bot_token` column makes PostgREST reject the entire query.
            var tokens = await FetchSupabaseRowsPagedAsync(
                supabaseUrl,
                supabaseKey,
                tableName,
                "index,token,enabled",
                "index.asc",
                "index",
                "Falha ao carregar tokens de bot",
                cancellationToken).ConfigureAwait(false);
            return tokens
                    .Where(item => !item.TryGetProperty("enabled", out var enabled) || enabled.ValueKind != JsonValueKind.False)
                    .Select(item => item.TryGetProperty("token", out var token) ? token : item.TryGetProperty("bot_token", out var botToken) ? botToken : default)
                    .Where(value => value.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(value.GetString()))
                    .Select(value => value.GetString()!.Trim())
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or UriFormatException or InvalidOperationException)
        {
            _logger.LogWarning(ex, "[SUPABASE-TOKENS] Não foi possível carregar tokens da tabela {Table}.", tableName);
            return [];
        }
    }

    /// <summary>
    /// Obtém a quantidade total de arquivos registrados no Supabase.
    /// </summary>
    public async Task<long> GetSupabaseFileCountAsync(string supabaseUrl, string supabaseKey, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(supabaseUrl) || string.IsNullOrWhiteSpace(supabaseKey))
        {
            return -1;
        }

        try
        {
            var uri = $"{supabaseUrl.TrimEnd('/')}/rest/v1/nebula_files?select=id&limit=1";
            using var req = new HttpRequestMessage(HttpMethod.Head, uri);
            req.Headers.Add("apikey", supabaseKey);
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", supabaseKey);
            req.Headers.Add("Prefer", "count=exact");

            using var resp = await _httpClient.SendAsync(req, cancellationToken).ConfigureAwait(false);
            if (resp.IsSuccessStatusCode && TryReadExactCount(resp, out var headCount))
            {
                return headCount;
            }

            // Alguns proxies e versões do PostgREST não expõem Content-Range
            // para HEAD. O GET mantém a confirmação do backup funcional sem
            // depender do suporte a HEAD no caminho intermediário.
            using var fallback = new HttpRequestMessage(HttpMethod.Get, uri);
            fallback.Headers.Add("apikey", supabaseKey);
            fallback.Headers.Authorization = new AuthenticationHeaderValue("Bearer", supabaseKey);
            fallback.Headers.Add("Prefer", "count=exact");

            using var fallbackResponse = await _httpClient.SendAsync(fallback, cancellationToken).ConfigureAwait(false);
            return fallbackResponse.IsSuccessStatusCode && TryReadExactCount(fallbackResponse, out var fallbackCount)
                ? fallbackCount
                : -1;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "[SUPABASE-COUNT] Falha ao consultar total de arquivos no Supabase.");
            return -1;
        }
    }

    private static bool TryReadExactCount(HttpResponseMessage response, out long count)
    {
        count = -1;
        if (!response.Content.Headers.TryGetValues("Content-Range", out var ranges))
        {
            return false;
        }

        var range = ranges.FirstOrDefault();
        var slashIndex = range?.LastIndexOf('/') ?? -1;
        return slashIndex >= 0
            && long.TryParse(range![(slashIndex + 1)..], NumberStyles.Integer, CultureInfo.InvariantCulture, out count)
            && count >= 0;
    }

    /// <summary>
    /// Obtém o timestamp UTC do último backup registrado com sucesso no Supabase.
    /// </summary>
    public async Task<DateTime?> GetLastRemoteBackupTimestampAsync(string supabaseUrl, string supabaseKey, CancellationToken cancellationToken = default)
        => (await GetLastRemoteBackupStateAsync(supabaseUrl, supabaseKey, cancellationToken).ConfigureAwait(false))?.CreatedAtUtc;

    private async Task<RemoteBackupState?> GetLastRemoteBackupStateAsync(string supabaseUrl, string supabaseKey, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(supabaseUrl) || string.IsNullOrWhiteSpace(supabaseKey))
        {
            throw new InvalidOperationException("A URL e a chave do Supabase são necessárias para consultar o histórico de backup.");
        }

        try
        {
            var uri = $"{supabaseUrl.TrimEnd('/')}/rest/v1/nebula_backups?select=created_at,total_files,details&status=eq.success&backup_type=in.(mongo_delta_sync_v2,mongo_full_sync_v2)&order=id.desc&limit=1";
            string? body = null;
            for (var attempt = 1; attempt <= 3; attempt++)
            {
                var errorCode = await TryReadSupabaseErrorCodeAsync(resp.Content, cancellationToken).ConfigureAwait(false);
                var codeDetail = errorCode is null ? string.Empty : $" Código: {errorCode}.";
                throw new InvalidOperationException($"Falha ao consultar o histórico do Supabase: HTTP {(int)resp.StatusCode} {resp.ReasonPhrase}.{codeDetail}");
            }

            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
            {
                throw new InvalidOperationException("O histórico remoto do Supabase retornou um formato inesperado.");
            }

            if (doc.RootElement.GetArrayLength() == 0)
            {
                return null;
            }

            if (!doc.RootElement[0].TryGetProperty("created_at", out var createdAtProp) || !createdAtProp.TryGetDateTime(out var createdAt))
            {
                throw new InvalidOperationException("O último backup do Supabase não contém um created_at válido.");
            }

            if (!doc.RootElement[0].TryGetProperty("total_files", out var totalFilesProp)
                || !totalFilesProp.TryGetInt32(out var totalFiles)
                || totalFiles < 0)
            {
                throw new InvalidOperationException("O último backup do Supabase não contém um total_files válido.");
            }

            DateTime? syncStartedAtUtc = null;
            if (doc.RootElement[0].TryGetProperty("details", out var detailsProp)
                && detailsProp.ValueKind == JsonValueKind.String
                && TryParseSyncStartedAt(detailsProp.GetString(), out var parsedSyncStartedAt))
            {
                syncStartedAtUtc = parsedSyncStartedAt;
            }

            return new RemoteBackupState(createdAt.ToUniversalTime(), syncStartedAtUtc, totalFiles);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (InvalidOperationException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[SUPABASE-TIMESTAMP] Falha ao obter o histórico do Supabase; fallback para sincronização integral foi bloqueado.");
            throw new InvalidOperationException("Não foi possível verificar com segurança o histórico remoto do Supabase.", ex);
        }
    }

    /// <summary>
    /// Obtém o cursor delta do último backup integralmente concluído.
    /// O horário do início fica em metadados do campo de detalhes após o sucesso, preservando
    /// created_at como horário real de criação do registro.
    /// </summary>
    public async Task<DateTime?> GetLastRemoteFileTimestampAsync(string supabaseUrl, string supabaseKey, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(supabaseUrl) || string.IsNullOrWhiteSpace(supabaseKey))
        {
            throw new InvalidOperationException("A URL e a chave do Supabase são necessárias para obter o cursor delta.");
        }

        try
        {
            var uri = $"{supabaseUrl.TrimEnd('/')}/rest/v1/nebula_files?select=id&limit=1";
            string? body = null;
            for (var attempt = 1; attempt <= 3; attempt++)
            {
                var retry = false;
                var retryDelay = TimeSpan.FromMilliseconds(250 * attempt);
                try
                {
                    using var req = new HttpRequestMessage(HttpMethod.Get, uri);
                    req.Headers.Add("apikey", supabaseKey);
                    req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", supabaseKey);

                    using var resp = await _httpClient.SendAsync(req, cancellationToken).ConfigureAwait(false);
                    if (!resp.IsSuccessStatusCode)
                    {
                        var retryableStatus = resp.StatusCode == HttpStatusCode.TooManyRequests || (int)resp.StatusCode >= 500;
                        if (!retryableStatus || attempt == 3)
                        {
                            var errorCode = await TryReadSupabaseErrorCodeAsync(resp.Content, cancellationToken).ConfigureAwait(false);
                            var codeDetail = errorCode is null ? string.Empty : $" Código: {errorCode}.";
                            throw new InvalidOperationException($"Falha ao consultar o cursor do Supabase: HTTP {(int)resp.StatusCode} {resp.ReasonPhrase}.{codeDetail}");
                        }

                        _logger.LogWarning("[SUPABASE-TIMESTAMP] Falha transitória ao consultar o cursor (tentativa {Attempt}/3): HTTP {StatusCode}.", attempt, (int)resp.StatusCode);
                        retryDelay = GetSupabaseRetryDelay(resp, attempt);
                        retry = true;
                    }
                    else
                    {
                        body = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                    }
                }
                catch (Exception ex) when (attempt < 3 && !cancellationToken.IsCancellationRequested && (ex is HttpRequestException or IOException or TaskCanceledException))
                {
                    _logger.LogWarning(ex, "[SUPABASE-TIMESTAMP] Erro transitório ao consultar o cursor (tentativa {Attempt}/3).", attempt);
                    retry = true;
                }

                if (!retry)
                {
                    break;
                }

                await Task.Delay(retryDelay, cancellationToken).ConfigureAwait(false);
            }

            if (body is null)
            {
                throw new InvalidOperationException("Não foi possível consultar o cursor do Supabase após 3 tentativas.");
            }

            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
            {
                throw new InvalidOperationException("O cursor remoto do Supabase retornou um formato inesperado.");
            }

            var backupState = await GetLastRemoteBackupStateAsync(supabaseUrl, supabaseKey, cancellationToken).ConfigureAwait(false);
            if (doc.RootElement.GetArrayLength() == 0)
            {
                // Catálogo vazio com backup histórico não é um catálogo inicial:
                // o checkpoint faria somente delta e não recuperaria arquivos apagados.
                if (backupState is { TotalFiles: > 0 })
                {
                    _logger.LogWarning(
                        "[SUPABASE-TIMESTAMP] Catálogo de arquivos vazio, mas existe histórico de backup (última contagem: {TotalFiles}); será feita sincronização integral de recuperação.",
                        backupState.TotalFiles);
                    return null;
                }

                return null;
            }

            if (backupState is null || backupState.TotalFiles == 0 || backupState.SyncStartedAtUtc is null)
            {
                _logger.LogWarning(
                    "[SUPABASE-TIMESTAMP] O catálogo contém arquivos, mas não há checkpoint de backup integral bem-sucedido; será feita sincronização integral.");
                return null;
            }

            return backupState.SyncStartedAtUtc;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (InvalidOperationException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[SUPABASE-TIMESTAMP] Falha ao obter o cursor de backup confirmado; a sincronização delta foi interrompida para evitar perda de registros.");
            throw new InvalidOperationException("Não foi possível obter com segurança o cursor delta do Supabase.", ex);
        }
    }

    private static async Task<string?> TryReadSupabaseErrorCodeAsync(HttpContent content, CancellationToken cancellationToken)
    {
        const int maxErrorBodyBytes = 4096;
        var buffer = new byte[maxErrorBodyBytes + 1];
        int length = 0;
        try
        {
            await using var stream = await content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            while (length < buffer.Length)
            {
                var bytesRead = await stream.ReadAsync(buffer.AsMemory(length), cancellationToken).ConfigureAwait(false);
                if (bytesRead == 0)
                {
                    break;
                }

                length += bytesRead;
            }
        }
        catch (Exception ex) when (ex is IOException or HttpRequestException)
        {
            return null;
        }

        if (length == 0 || length > maxErrorBodyBytes)
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(buffer.AsMemory(0, length));
            if (document.RootElement.ValueKind != JsonValueKind.Object
                || !document.RootElement.TryGetProperty("code", out var codeElement)
                || codeElement.ValueKind != JsonValueKind.String)
            {
                return null;
            }

            var code = codeElement.GetString();
            return code is { Length: > 0 and <= 32 } && code.All(char.IsAsciiLetterOrDigit) ? code : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// Executa um backup/sincronização do MongoDB para o Supabase (delta por padrão, ou completo).
    /// </summary>
    public Task<NebulaSupabaseBackupResultDto> PerformBackupAsync(
        string supabaseUrl,
        string supabaseKey,
        CancellationToken cancellationToken = default)
    {
        return PerformBackupAsync(supabaseUrl, supabaseKey, progressAction: null, forceFullSync: false, cancellationToken);
    }

    /// <summary>
    /// Executa um backup/sincronização do MongoDB para o Supabase (delta por padrão, ou completo) com relatório de progresso.
    /// </summary>
    public Task<NebulaSupabaseBackupResultDto> PerformBackupAsync(
        string supabaseUrl,
        string supabaseKey,
        Action<string>? progressAction,
        CancellationToken cancellationToken = default)
    {
        return PerformBackupAsync(supabaseUrl, supabaseKey, progressAction, forceFullSync: false, cancellationToken);
    }

    /// <summary>
    /// Executa um backup/sincronização do MongoDB para o Supabase em lotes otimizados, enviando apenas o delta ou todos os arquivos.
    /// </summary>
    public async Task<NebulaSupabaseBackupResultDto> PerformBackupAsync(
        string supabaseUrl,
        string supabaseKey,
        Action<string>? progressAction,
        bool forceFullSync,
        CancellationToken cancellationToken = default)
    {
        var operation = forceFullSync ? "mongodb_full_sync" : "mongodb_delta_sync";
        return await MeasureOperationAsync(
            operation,
            () => PerformBackupCoreAsync(supabaseUrl, supabaseKey, progressAction, forceFullSync, cancellationToken),
            result => cancellationToken.IsCancellationRequested ? "cancelled" : result.Success ? "success" : "failure",
            cancellationToken).ConfigureAwait(false);
    }

    private async Task<NebulaSupabaseBackupResultDto> PerformBackupCoreAsync(
        string supabaseUrl,
        string supabaseKey,
        Action<string>? progressAction,
        bool forceFullSync,
        CancellationToken cancellationToken)
    {
        var result = new NebulaSupabaseBackupResultDto();
        var startTime = DateTime.UtcNow;

        if (string.IsNullOrWhiteSpace(supabaseUrl) || string.IsNullOrWhiteSpace(supabaseKey))
        {
            result.Success = false;
            result.Message = "Supabase URL e API Key são obrigatórios.";
            return result;
        }

        if (!IsServiceRoleKey(supabaseKey))
        {
            result.Success = false;
            result.Message = ServiceRoleKeyRequiredMessage;
            progressAction?.Invoke($"[SUPABASE-ERRO] {result.Message}");
            return result;
        }

        await _backupGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        NebulaMongoAdmissionLease? admission = null;
        try
        {
            admission = await _mongoContext.AcquireExclusiveSyncAdmissionAsync(progressAction, cancellationToken).ConfigureAwait(false);
            using var linkedCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, admission.LeaseLostToken);
            cancellationToken = linkedCancellation.Token;

            // Este é o fluxo do Nebula: MongoDB (arquivos, usuários FTP e tokens).
            // Usuários do aplicativo ficam exclusivamente na tela Usuários > Backup & Restore.
            _logger.LogInformation("[SUPABASE-SYNC] Backup do MongoDB iniciado; usuários do aplicativo ignorados.");
            progressAction?.Invoke("[SUPABASE-SYNC] Backup do MongoDB iniciado; mídia e usuários FTP incluídos.");

            var remoteCutoff = forceFullSync ? null : await GetLastRemoteFileTimestampAsync(supabaseUrl, supabaseKey, cancellationToken).ConfigureAwait(false);
            var fileDocs = remoteCutoff.HasValue
                ? await _mongoContext.GetSyncDeltaAsync(remoteCutoff.Value, cancellationToken).ConfigureAwait(false)
                : await _mongoContext.GetAllFilesForSyncAsync(cancellationToken).ConfigureAwait(false);
            var fileRecords = fileDocs.Select(ConvertBsonDocToSupabaseRecord).ToList();
            var syncedFiles = fileRecords.Count;
            var totalBatches = (int)Math.Ceiling(syncedFiles / 100.0);
            var batchIndex = 0;
            if (syncedFiles == 0)
            {
                const string NoFilesMsg = "[SUPABASE-SYNC] Nenhum arquivo pendente para sincronização.";
                _logger.LogInformation("{Message}", NoFilesMsg);
                progressAction?.Invoke(NoFilesMsg);
            }

            foreach (var batch in fileRecords.Chunk(100))
            {
                batchIndex++;
                await SendSupabaseRequestWithRetryAsync(supabaseUrl, supabaseKey, "nebula_files?on_conflict=id", batch, cancellationToken).ConfigureAwait(false);
                var progressMessage = $"[SUPABASE-SYNC] Lote {batchIndex}/{totalBatches} enviado com sucesso ({Math.Min(batchIndex * 100, syncedFiles)}/{syncedFiles} arquivos).";
                _logger.LogInformation("{Message}", progressMessage);
                progressAction?.Invoke(progressMessage);
            }

            // Usuários FTP do MongoDB
            var allUsers = await _mongoContext.GetAllUsersForSyncAsync(cancellationToken).ConfigureAwait(false);
            var syncedUsers = await BackupNebulaUsersAsync(supabaseUrl, supabaseKey, allUsers, cancellationToken).ConfigureAwait(false);
            var usersProgressMsg = $"[SUPABASE-SYNC] Lote de usuários FTP enviado com sucesso ({syncedUsers} usuários).";
            _logger.LogInformation("{Message}", usersProgressMsg);
            progressAction?.Invoke(usersProgressMsg);

            // O backup é espelho dos usuários FTP atuais. Usuários do app têm outro fluxo.
            var deletedFtpUsers = await RemoveDeletedNebulaUsersAsync(supabaseUrl, supabaseKey, allUsers, cancellationToken).ConfigureAwait(false);

            // Tokens de bot do Telegram também fazem parte do backup Nebula. Respeitar
            // a coleção configurada é necessário para que backup e restore espelhem o runtime.
            var botTokenDocs = await _mongoContext.GetAllBotTokenDocsAsync(cancellationToken, _botTokensCollection).ConfigureAwait(false);
            var syncedTokens = await BackupNebulaBotTokensAsync(supabaseUrl, supabaseKey, botTokenDocs, cancellationToken).ConfigureAwait(false);
            var tokensProgressMsg = $"[SUPABASE-SYNC] Lote de tokens de bot enviado com sucesso ({syncedTokens} tokens).";
            _logger.LogInformation("{Message}", tokensProgressMsg);
            progressAction?.Invoke(tokensProgressMsg);

            var pendingDirectoryRefreshes = await _mongoContext.GetPendingDirectoryRefreshesAsync(cancellationToken).ConfigureAwait(false);
            var syncedDirectoryRefreshes = await SyncNebulaDirectoryRefreshesAsync(
                supabaseUrl,
                supabaseKey,
                pendingDirectoryRefreshes,
                cancellationToken).ConfigureAwait(false);
            progressAction?.Invoke($"[SUPABASE-SYNC] Fila de refresh VFS sincronizada ({syncedDirectoryRefreshes} diretórios pendentes).");

            var remoteFileCount = await GetSupabaseFileCountAsync(supabaseUrl, supabaseKey, cancellationToken).ConfigureAwait(false);
            if (remoteFileCount < 0 || remoteFileCount > int.MaxValue)
            {
                throw new InvalidOperationException("Não foi possível confirmar a quantidade de arquivos persistidos no Supabase; o backup não será registrado como concluído.");
            }

            // 5. Registra log na tabela nebula_backups
            var syncModeName = forceFullSync ? "mongo_full_sync_v2" : "mongo_delta_sync_v2";
            var backupLog = new
            {
                backup_type = syncModeName,
                status = "success",
                total_files = (int)remoteFileCount,
                total_users = syncedUsers,
                details = $"Backup do MongoDB concluído com {syncedFiles} arquivos, {syncedUsers} usuários FTP, {syncedTokens} tokens de bot e {syncedDirectoryRefreshes} refreshes VFS pendentes; {deletedFtpUsers} usuários removidos do backup. Usuários do aplicativo não incluídos."
            };

            await RecordBackupHistoryAsync(supabaseUrl, supabaseKey, backupLog, cancellationToken).ConfigureAwait(false);

            _lastSuccessfulBackupTime = DateTime.UtcNow;
            result.Success = true;
            result.FilesBackedUp = syncedFiles;
            result.UsersBackedUp = syncedUsers;
            result.BotTokensBackedUp = syncedTokens;
            result.DirectoryRefreshesBackedUp = syncedDirectoryRefreshes;
            result.ElapsedSeconds = (DateTime.UtcNow - startTime).TotalSeconds;
            result.Message = $"Backup do MongoDB concluído! ({syncedFiles} arquivos, {syncedUsers} usuários FTP, {syncedTokens} tokens de bot e {syncedDirectoryRefreshes} refreshes VFS pendentes em {result.ElapsedSeconds:F1}s; usuários do aplicativo não incluídos)";
            _logger.LogInformation("[SUPABASE-SYNC] {Message}", result.Message);
            progressAction?.Invoke($"[SUPABASE] {result.Message}");
            return result;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[SUPABASE-SYNC] Erro durante a sincronização com o Supabase.");
            result.Success = false;
            result.Message = $"Erro: {NebulaErrorMessageFormatter.Format(ex)}";
            progressAction?.Invoke($"[SUPABASE-ERRO] Falha na sincronização: {result.Message}");
            return result;
        }
        finally
        {
            try
            {
                if (admission is not null)
                {
                    await admission.DisposeAsync().ConfigureAwait(false);
                }
            }
            finally
            {
                _backupGate.Release();
            }
        }
    }

    internal async Task RecordBackupHistoryAsync<T>(
        string supabaseUrl,
        string supabaseKey,
        T backupLog,
        CancellationToken cancellationToken = default)
    {
        var jsonLog = JsonSerializer.Serialize(backupLog);
        var uriLog = $"{supabaseUrl.TrimEnd('/')}/rest/v1/nebula_backups";
        using var request = new HttpRequestMessage(HttpMethod.Post, uriLog)
        {
            Content = new StringContent(jsonLog, Encoding.UTF8, "application/json")
        };
        request.Headers.Add("apikey", supabaseKey);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", supabaseKey);
        request.Headers.Add("Prefer", "return=minimal");

        using var response = await _httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException(
                $"Falha ao registrar histórico do backup no Supabase (HTTP {(int)response.StatusCode}).");
        }
    }

    /// <summary>
    /// Restaura a biblioteca, usuários e tokens do Supabase para o MongoDB (delta por padrão, ou completo).
    /// </summary>
    public Task<NebulaSupabaseRestoreResultDto> PerformRestoreAsync(
        string supabaseUrl,
        string supabaseKey,
        CancellationToken cancellationToken = default)
    {
        return PerformRestoreAsync(supabaseUrl, supabaseKey, progressAction: null, forceFullRestore: false, cancellationToken);
    }

    /// <summary>
    /// Restaura o catálogo, usuários FTP, usuários do MulletaFlix e tokens do Supabase.
    /// </summary>
    public Task<NebulaSupabaseRestoreResultDto> PerformRestoreAsync(
        string supabaseUrl,
        string supabaseKey,
        Action<string>? progressAction,
        CancellationToken cancellationToken = default)
    {
        return PerformRestoreAsync(supabaseUrl, supabaseKey, progressAction, forceFullRestore: false, cancellationToken);
    }

    /// <summary>
    /// Restaura o catálogo, usuários FTP, usuários do MulletaFlix e tokens do Supabase.
    /// </summary>
    /// <param name="supabaseUrl">URL base do projeto Supabase.</param>
    /// <param name="supabaseKey">Chave de serviço usada para autenticar as chamadas REST.</param>
    /// <param name="progressAction">Callback opcional para informar o progresso da restauração.</param>
    /// <param name="forceFullRestore">Solicita restauração completa. O modo é recusado sem consultar ou alterar dados até que seu escopo destrutivo seja definido.</param>
    /// <param name="cancellationToken">Token que cancela as chamadas e operações da restauração.</param>
    public async Task<NebulaSupabaseRestoreResultDto> PerformRestoreAsync(
        string supabaseUrl,
        string supabaseKey,
        Action<string>? progressAction,
        bool forceFullRestore,
        CancellationToken cancellationToken = default)
    {
        return await MeasureOperationAsync(
            "restore_catalog",
            () => PerformRestoreCoreAsync(supabaseUrl, supabaseKey, progressAction, forceFullRestore, cancellationToken),
            result => cancellationToken.IsCancellationRequested ? "cancelled" : result.Success ? "success" : "failure",
            cancellationToken).ConfigureAwait(false);
    }

    private async Task<NebulaSupabaseRestoreResultDto> PerformRestoreCoreAsync(
        string supabaseUrl,
        string supabaseKey,
        Action<string>? progressAction,
        bool forceFullRestore,
        CancellationToken cancellationToken)
    {
        var result = new NebulaSupabaseRestoreResultDto();
        var startTime = DateTime.UtcNow;

        if (string.IsNullOrWhiteSpace(supabaseUrl) || string.IsNullOrWhiteSpace(supabaseKey))
        {
            result.Success = false;
            result.Message = "Supabase URL e API Key são obrigatórios.";
            return result;
        }

        if (!IsServiceRoleKey(supabaseKey))
        {
            result.Success = false;
            result.Message = ServiceRoleKeyRequiredMessage;
            progressAction?.Invoke($"[SUPABASE-ERRO] {result.Message}");
            return result;
        }

        if (forceFullRestore)
        {
            result.Success = false;
            result.Message = "A restauração completa não está disponível neste fluxo; nenhuma alteração foi feita.";
            progressAction?.Invoke($"[SUPABASE-ERRO] {result.Message}");
            return result;
        }

        await _backupGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        NebulaMongoAdmissionLease? admission = null;
        try
        {
            if (_mongoContext is not null)
            {
                admission = await _mongoContext.AcquireExclusiveSyncAdmissionAsync(progressAction, cancellationToken).ConfigureAwait(false);
            }

            using var linkedCancellation = admission is null
                ? null
                : CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, admission.LeaseLostToken);
            if (linkedCancellation is not null)
            {
                cancellationToken = linkedCancellation.Token;
            }

            _logger.LogInformation("[SUPABASE-RESTORE] Restauração do catálogo Nebula iniciada; mídias locais serão mescladas, não removidas.");
            progressAction?.Invoke("[SUPABASE-RESTORE] Restaurando catálogo Nebula do Supabase.");

            var restoredFiles = await RestoreFilesFromSupabaseAsync(
                supabaseUrl,
                supabaseKey,
                async (documents, token) =>
                {
                    if (_mongoContext is null)
                    {
                        throw new InvalidOperationException("MongoDB não está disponível para restaurar o catálogo Nebula.");
                    }

                    return await _mongoContext.BulkUpsertRawDocsAsync(documents, token, partialCount =>
                    {
                        result.FilesRestored = (result.FilesRestored ?? 0) + partialCount;
                        var partialMessage = $"[SUPABASE-RESTORE] Falha durante lote; {result.FilesRestored} arquivos confirmados no MongoDB antes do erro.";
                        _logger.LogWarning("{Message}", partialMessage);
                        progressAction?.Invoke(partialMessage);
                    }).ConfigureAwait(false);
                },
                progressAction,
                cancellationToken,
                restoredCount => result.FilesRestored = restoredCount).ConfigureAwait(false);
            result.FilesRestored = restoredFiles;

            // Restaura usuários
            var restoredUsers = 0;
            try
            {
                var users = await FetchSupabaseRowsPagedAsync(
                    supabaseUrl,
                    supabaseKey,
                    "nebula_users",
                    "*",
                    "login.asc",
                    "login",
                    "Supabase rejeitou a restauração de usuários FTP",
                    cancellationToken).ConfigureAwait(false);

                result.FtpUsersRestored = 0;
                result.UsersRestored = 0;
                foreach (var item in users)
                {
                    if (item.TryGetProperty("doc_data", out var userDocData) && userDocData.ValueKind == JsonValueKind.Object)
                    {
                        var userBson = BsonDocument.Parse(userDocData.GetRawText());
                        if (!userBson.Contains("_id"))
                        {
                            continue;
                        }

                        await _mongoContext.UpsertRawUserDocAsync(userBson, cancellationToken).ConfigureAwait(false);
                        restoredUsers++;
                        result.FtpUsersRestored = restoredUsers;
                        result.UsersRestored = restoredUsers;
                    }
                    else if (item.TryGetProperty("login", out var loginProp) && loginProp.ValueKind == JsonValueKind.String)
                    {
                        var login = loginProp.GetString()!;
                        if (string.IsNullOrWhiteSpace(login))
                        {
                            continue;
                        }

                        var passHash = item.TryGetProperty("password_hash", out var pProp) ? pProp.GetString() ?? string.Empty : string.Empty;
                        var createdAt = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                        await _mongoContext.UpsertLegacyFtpUserAsync(login, passHash, createdAt, cancellationToken).ConfigureAwait(false);
                        restoredUsers++;
                        result.FtpUsersRestored = restoredUsers;
                        result.UsersRestored = restoredUsers;
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "[SUPABASE-RESTORE] Falha ao restaurar tabela de usuários.");
                throw;
            }

            result.FtpUsersRestored = restoredUsers;
            var restoredAppUsers = await RestoreMulletaFlixUsersAsync(supabaseUrl, supabaseKey, cancellationToken).ConfigureAwait(false);
            result.AppUsersRestored = restoredAppUsers;
            result.UsersRestored = restoredUsers + restoredAppUsers;

            // 3. Restaura tokens de bot
            var restoredTokens = 0;
            try
            {
                var tokens = await FetchSupabaseRowsPagedAsync(
                    supabaseUrl,
                    supabaseKey,
                    "nebula_bot_tokens",
                    "*",
                    "index.asc",
                    "index",
                    "Supabase rejeitou a restauração de tokens de bot",
                    cancellationToken).ConfigureAwait(false);

                result.BotTokensRestored = 0;
                foreach (var item in tokens)
                {
                    var token = item.TryGetProperty("token", out var tProp) ? tProp.GetString() : (item.TryGetProperty("bot_token", out var btProp) ? btProp.GetString() : null);
                    if (!string.IsNullOrWhiteSpace(token))
                    {
                        var idx = item.TryGetProperty("index", out var iProp) && iProp.TryGetInt32(out var iVal) ? iVal : (restoredTokens + 1);
                        var enabled = !item.TryGetProperty("enabled", out var eProp) || eProp.ValueKind != JsonValueKind.False;
                        var tokenBson = new BsonDocument
                        {
                            { "index", idx },
                            { "token", token.Trim() },
                            { "enabled", enabled },
                            { "updated_at", DateTimeOffset.UtcNow.ToUnixTimeSeconds() }
                        };
                        await _mongoContext.UpsertRawTokenDocAsync(tokenBson, cancellationToken, _botTokensCollection).ConfigureAwait(false);
                        restoredTokens++;
                        result.BotTokensRestored = restoredTokens;
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "[SUPABASE-RESTORE] Falha ao restaurar tokens de bot.");
                throw;
            }

            result.BotTokensRestored = restoredTokens;

            var restoredDirectoryRefreshes = 0;
            var refreshRows = await FetchSupabaseRowsPagedAsync(
                supabaseUrl,
                supabaseKey,
                "nebula_directory_refreshes",
                "directory_path",
                "directory_path.asc",
                "directory_path",
                "Supabase rejeitou a restauração da fila de refresh VFS",
                cancellationToken).ConfigureAwait(false);
            result.DirectoryRefreshesRestored = 0;
            foreach (var row in refreshRows)
            {
                if (!row.TryGetProperty("directory_path", out var pathValue) || pathValue.ValueKind != JsonValueKind.String)
                {
                    throw new InvalidOperationException("A resposta nebula_directory_refreshes contém um caminho inválido.");
                }

                await _mongoContext.PersistDirectoryRefreshAsync(pathValue.GetString()!, cancellationToken).ConfigureAwait(false);
                restoredDirectoryRefreshes++;
                result.DirectoryRefreshesRestored = restoredDirectoryRefreshes;
            }

            result.DirectoryRefreshesRestored = restoredDirectoryRefreshes;

            _lastSuccessfulRestoreTime = DateTime.UtcNow;
            result.Success = true;
            result.FilesRestored = restoredFiles;
            result.UsersRestored = restoredUsers + restoredAppUsers;
            result.ElapsedSeconds = (DateTime.UtcNow - startTime).TotalSeconds;
            result.Message = $"Restauração finalizada com sucesso! {restoredFiles} arquivos Nebula, {restoredUsers} usuários FTP, {restoredAppUsers} usuários do MulletaFlix, {restoredTokens} tokens de bot e {restoredDirectoryRefreshes} refreshes VFS pendentes recuperados em {result.ElapsedSeconds:F1}s. Arquivos locais não foram removidos.";
            _logger.LogInformation("[SUPABASE-RESTORE] {Message}", result.Message);
            progressAction?.Invoke($"[SUPABASE-RESTORE] {result.Message}");
            return result;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[SUPABASE-RESTORE] Erro ao restaurar do Supabase.");
            result.Success = false;
            result.Message = $"Erro: {NebulaErrorMessageFormatter.Format(ex)}";
            progressAction?.Invoke($"[SUPABASE-RESTORE-ERRO] Falha na restauração: {result.Message}");
            return result;
        }
        finally
        {
            try
            {
                if (admission is not null)
                {
                    await admission.DisposeAsync().ConfigureAwait(false);
                }
            }
            finally
            {
                _backupGate.Release();
            }
        }
    }

    internal async Task<int> RestoreFilesFromSupabaseAsync(
        string supabaseUrl,
        string supabaseKey,
        Func<IReadOnlyCollection<BsonDocument>, CancellationToken, Task<int>> persistBatch,
        Action<string>? progressAction,
        CancellationToken cancellationToken,
        Action<int>? restoredCountChanged = null)
    {
        ArgumentNullException.ThrowIfNull(persistBatch);

        var restored = 0;
        string? cursorValue = null;
        while (true)
        {
            var cursorFilter = cursorValue is null
                ? string.Empty
                : $"&id=gt.{EscapePostgrestStringFilterValue(cursorValue)}";
            var uri = $"{supabaseUrl.TrimEnd('/')}/rest/v1/nebula_files?select=id,name,parent,size,status,parts,uploaded_at,doc_data&order=id.asc&limit={SupabaseRestorePageSize}{cursorFilter}";
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Headers.Add("apikey", supabaseKey);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", supabaseKey);

            using var response = await _httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                var errorBody = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                throw new InvalidOperationException($"Supabase rejeitou a restauração do catálogo Nebula: HTTP {(int)response.StatusCode} - {errorBody}");
            }

            var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            using var document = JsonDocument.Parse(body);
            if (document.RootElement.ValueKind != JsonValueKind.Array)
            {
                throw new InvalidOperationException("A resposta nebula_files do Supabase não é uma lista JSON.");
            }

            var batch = new List<BsonDocument>();
            string? nextCursorValue = null;
            foreach (var row in document.RootElement.EnumerateArray())
            {
                if (row.ValueKind != JsonValueKind.Object
                    || !row.TryGetProperty("id", out var idElement)
                    || idElement.ValueKind != JsonValueKind.String
                    || string.IsNullOrWhiteSpace(idElement.GetString())
                    || !row.TryGetProperty("doc_data", out var dataElement)
                    || dataElement.ValueKind != JsonValueKind.Object)
                {
                    throw new InvalidOperationException("A resposta nebula_files contém registro sem id ou doc_data válido.");
                }

                nextCursorValue = idElement.GetString();
                var bson = MongoDB.Bson.Serialization.BsonSerializer.Deserialize<BsonDocument>(dataElement.GetRawText());
                bson["_id"] = nextCursorValue!;
                foreach (var field in new[] { "name", "parent", "size", "status", "parts", "uploaded_at" })
                {
                    if (row.TryGetProperty(field, out var value))
                    {
                        var wrapper = MongoDB.Bson.Serialization.BsonSerializer.Deserialize<BsonDocument>(
                            "{\"value\":" + value.GetRawText() + "}");
                        bson[field] = wrapper["value"];
                    }
                }

                batch.Add(bson);
            }

            if (batch.Count == 0)
            {
                break;
            }

            if (string.Equals(nextCursorValue, cursorValue, StringComparison.Ordinal))
            {
                throw new InvalidOperationException("A resposta nebula_files repetiu a chave id do cursor de restauração.");
            }

            restored += await persistBatch(batch, cancellationToken).ConfigureAwait(false);
            restoredCountChanged?.Invoke(restored);
            cursorValue = nextCursorValue!;
            var restoreBatchMsg = $"[SUPABASE-RESTORE] Catálogo Nebula: {restored} registros mesclados.";
            _logger.LogInformation("{Message}", restoreBatchMsg);
            progressAction?.Invoke(restoreBatchMsg);

            // PostgREST may enforce a server-side max_rows lower than the
            // requested limit. Continue from the last primary key returned,
            // not from an offset that can shift during concurrent mutations.
        }

        return restored;
    }

    internal async Task<List<JsonElement>> FetchSupabaseRowsPagedAsync(
        string supabaseUrl,
        string supabaseKey,
        string tableName,
        string select,
        string orderBy,
        string cursorColumn,
        string operationDescription,
        CancellationToken cancellationToken)
    {
        var rows = new List<JsonElement>();
        string? cursorValue = null;
        while (true)
        {
            var tablePath = Uri.EscapeDataString(tableName);
            var cursorFilter = cursorValue is null
                ? string.Empty
                : $"&{Uri.EscapeDataString(cursorColumn)}=gt.{cursorValue}";
            var validLoginFilter = string.Equals(tableName, "nebula_users", StringComparison.Ordinal)
                ? "&login=not.is.null&login=neq.%22%22"
                : string.Empty;
            var query = $"select={Uri.EscapeDataString(select)}&order={Uri.EscapeDataString(orderBy)}&limit={SupabaseRestorePageSize}{validLoginFilter}{cursorFilter}";
            var uri = $"{supabaseUrl.TrimEnd('/')}/rest/v1/{tablePath}?{query}";
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Headers.Add("apikey", supabaseKey);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", supabaseKey);

            using var response = await _httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                var errorBody = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                throw new InvalidOperationException($"{operationDescription}: HTTP {(int)response.StatusCode} - {errorBody}");
            }

            using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
            if (document.RootElement.ValueKind != JsonValueKind.Array)
            {
                throw new InvalidOperationException($"A resposta de {tableName} do Supabase não é uma lista JSON.");
            }

            var pageCount = 0;
            foreach (var row in document.RootElement.EnumerateArray())
            {
                rows.Add(row.Clone());
                pageCount++;
            }

            if (pageCount == 0)
            {
                break;
            }

            // Use the last unique key rather than an offset: a concurrent insert/delete
            // before the current position must not shift later records between pages.
            var lastRow = rows[^1];
            if (!lastRow.TryGetProperty(cursorColumn, out var cursorProperty))
            {
                throw new InvalidOperationException($"A resposta paginada de {tableName} não contém a chave {cursorColumn}.");
            }

            var nextCursor = cursorProperty.ValueKind switch
            {
                JsonValueKind.String => Guid.TryParse(cursorProperty.GetString(), out var guid)
                    ? Uri.EscapeDataString(guid.ToString("D"))
                    : EscapePostgrestStringFilterValue(cursorProperty.GetString()!),
                JsonValueKind.Number => Uri.EscapeDataString(cursorProperty.GetRawText()),
                _ => null
            };
            if (string.IsNullOrWhiteSpace(nextCursor) || string.Equals(nextCursor, cursorValue, StringComparison.Ordinal))
            {
                throw new InvalidOperationException($"A resposta paginada de {tableName} contém uma chave {cursorColumn} inválida ou repetida.");
            }

            cursorValue = nextCursor;
        }

        return rows;
    }

    private static string EscapePostgrestStringFilterValue(string value)
    {
        var escapedValue = value
            .Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("\"", "\\\"", StringComparison.Ordinal);
        return Uri.EscapeDataString($"\"{escapedValue}\"");
    }

    private static async Task<T> MeasureOperationAsync<T>(
        string operation,
        Func<Task<T>> action,
        Func<T, string> getOutcome,
        CancellationToken cancellationToken)
    {
        var startedAt = Stopwatch.GetTimestamp();
        ActiveOperations.Add(1, new KeyValuePair<string, object?>("operation", operation));
        var outcome = "failure";
        try
        {
            var result = await action().ConfigureAwait(false);
            outcome = getOutcome(result);
            return result;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            outcome = "cancelled";
            throw;
        }
        finally
        {
            var tags = new TagList
            {
                { "operation", operation },
                { "result", outcome }
            };
            OperationCounter.Add(1, tags);
            OperationDuration.Record(Stopwatch.GetElapsedTime(startedAt).TotalSeconds, tags);
            ActiveOperations.Add(-1, new KeyValuePair<string, object?>("operation", operation));
        }
    }

    private static SupabaseFileRecord ConvertBsonDocToSupabaseRecord(BsonDocument doc)
    {
        var id = doc.GetValue("_id").ToString()!;
        var name = doc.GetValue("name", string.Empty).AsString;
        var parent = doc.Contains("parent") && !doc["parent"].IsBsonNull ? doc["parent"].ToString() : null;
        var size = doc.Contains("size") && doc["size"].IsNumeric ? doc["size"].ToInt64() : 0L;
        var status = doc.GetValue("status", "completed").AsString;
        var uploadedAt = doc.Contains("uploaded_at") && doc["uploaded_at"].IsNumeric ? (double?)doc["uploaded_at"].ToDouble() : null;

        var cleanDict = new Dictionary<string, object?>();
        foreach (var elem in doc.Elements)
        {
            if (elem.Name == "_id")
            {
                cleanDict["_id"] = elem.Value.ToString();
            }
            else if (elem.Name == "parent" && !elem.Value.IsBsonNull)
            {
                cleanDict["parent"] = elem.Value.ToString();
            }
            else
            {
                cleanDict[elem.Name] = BsonTypeToNetObject(elem.Value);
            }
        }

        object? partsObj = null;
        if (cleanDict.TryGetValue("parts", out var pObj))
        {
            partsObj = pObj;
            // Remove parts duplicado de doc_data para reduzir pela metade o tamanho do payload
            // e aliviar a memória do Postgres / PostgREST no Supabase
            cleanDict.Remove("parts");
        }

        return new SupabaseFileRecord
        {
            Id = id,
            Name = name,
            Parent = parent,
            Size = size,
            Status = status,
            Parts = partsObj,
            UploadedAt = uploadedAt,
            UpdatedAt = DateTime.UtcNow,
            DocData = cleanDict
        };
    }

    /// <summary>
    /// Fluxo separado da tela Usuários: somente usuários relacionais do MulletaFlix.
    /// </summary>
    public async Task<NebulaSupabaseBackupResultDto> PerformUsersBackupAsync(
        string supabaseUrl,
        string supabaseKey,
        Action<string>? progressAction = null,
        CancellationToken cancellationToken = default)
    {
        return await MeasureOperationAsync(
            "backup_app_users",
            () => PerformUsersBackupCoreAsync(supabaseUrl, supabaseKey, progressAction, cancellationToken),
            result => cancellationToken.IsCancellationRequested ? "cancelled" : result.Success ? "success" : "failure",
            cancellationToken).ConfigureAwait(false);
    }

    private async Task<NebulaSupabaseBackupResultDto> PerformUsersBackupCoreAsync(
        string supabaseUrl,
        string supabaseKey,
        Action<string>? progressAction,
        CancellationToken cancellationToken)
    {
        var result = new NebulaSupabaseBackupResultDto();
        var started = DateTime.UtcNow;
        if (string.IsNullOrWhiteSpace(supabaseUrl) || string.IsNullOrWhiteSpace(supabaseKey))
        {
            result.Message = "Supabase URL e API Key são obrigatórios.";
            return result;
        }

        if (!IsServiceRoleKey(supabaseKey))
        {
            result.Message = ServiceRoleKeyRequiredMessage;
            progressAction?.Invoke($"[SUPABASE-ERRO] {result.Message}");
            return result;
        }

        if (_usersDbProvider == null)
        {
            result.Message = "A origem relacional dos usuários não está configurada; backup não foi executado.";
            progressAction?.Invoke($"[SUPABASE-ERRO] {result.Message}");
            return result;
        }

        await _backupGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            progressAction?.Invoke("[SUPABASE-USERS] Backup de usuários iniciado; MongoDB e mídia ignorados.");
            _logger.LogInformation("[SUPABASE-USERS] Backup de usuários iniciado; MongoDB e mídia ignorados.");
            var count = await BackupMulletaFlixUsersAsync(supabaseUrl, supabaseKey, cancellationToken).ConfigureAwait(false);
            var usersBatchMsg = $"[SUPABASE-USERS] Lote de usuários do MulletaFlix ({count} usuários) enviado com sucesso.";
            _logger.LogInformation("{Message}", usersBatchMsg);
            progressAction?.Invoke(usersBatchMsg);
            var removed = await RemoveDeletedMulletaFlixUsersAsync(supabaseUrl, supabaseKey, cancellationToken).ConfigureAwait(false);
            result.Success = true;
            result.UsersBackedUp = count;
            result.ElapsedSeconds = (DateTime.UtcNow - started).TotalSeconds;
            result.Message = $"Backup de usuários concluído! ({count} usuários; {removed} removidos do backup; mídia não incluída)";
            progressAction?.Invoke($"[SUPABASE-USERS] {result.Message}");
            _logger.LogInformation("[SUPABASE-USERS] {Message}", result.Message);
            return result;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[SUPABASE-USERS] Erro ao fazer backup dos usuários FTP.");
            result.Message = $"Erro: {NebulaErrorMessageFormatter.Format(ex)}";
            progressAction?.Invoke($"[SUPABASE-ERRO] {result.Message}");
            return result;
        }
        finally
        {
            _backupGate.Release();
        }
    }

    /// <summary>
    /// Fluxo separado da tela Usuários: restaura somente usuários relacionais.
    /// </summary>
    public async Task<NebulaSupabaseRestoreResultDto> PerformUsersRestoreAsync(
        string supabaseUrl,
        string supabaseKey,
        Action<string>? progressAction = null,
        CancellationToken cancellationToken = default)
    {
        return await MeasureOperationAsync(
            "restore_app_users",
            () => PerformUsersRestoreCoreAsync(supabaseUrl, supabaseKey, progressAction, cancellationToken),
            result => cancellationToken.IsCancellationRequested ? "cancelled" : result.Success ? "success" : "failure",
            cancellationToken).ConfigureAwait(false);
    }

    private async Task<NebulaSupabaseRestoreResultDto> PerformUsersRestoreCoreAsync(
        string supabaseUrl,
        string supabaseKey,
        Action<string>? progressAction,
        CancellationToken cancellationToken)
    {
        var result = new NebulaSupabaseRestoreResultDto();
        var started = DateTime.UtcNow;
        if (string.IsNullOrWhiteSpace(supabaseUrl) || string.IsNullOrWhiteSpace(supabaseKey))
        {
            result.Message = "Supabase URL e API Key são obrigatórios.";
            return result;
        }

        if (!IsServiceRoleKey(supabaseKey))
        {
            result.Message = ServiceRoleKeyRequiredMessage;
            progressAction?.Invoke($"[SUPABASE-ERRO] {result.Message}");
            return result;
        }

        if (_usersDbProvider == null)
        {
            result.Message = "A origem relacional dos usuários não está configurada; restauração não foi executada.";
            progressAction?.Invoke($"[SUPABASE-ERRO] {result.Message}");
            return result;
        }

        await _backupGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            progressAction?.Invoke("[SUPABASE-USERS] Restauração de usuários iniciada; MongoDB e mídia não serão alterados.");
            var count = await RestoreMulletaFlixUsersAsync(supabaseUrl, supabaseKey, cancellationToken).ConfigureAwait(false);
            result.Success = true;
            result.UsersRestored = count;
            result.AppUsersRestored = count;
            result.ElapsedSeconds = (DateTime.UtcNow - started).TotalSeconds;
            result.Message = $"Restauração de usuários concluída! ({count} usuários; mídia não alterada)";
            progressAction?.Invoke($"[SUPABASE-USERS] {result.Message}");
            return result;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[SUPABASE-USERS] Erro ao restaurar usuários FTP.");
            result.Message = $"Erro: {NebulaErrorMessageFormatter.Format(ex)}";
            progressAction?.Invoke($"[SUPABASE-ERRO] {result.Message}");
            return result;
        }
        finally
        {
            _backupGate.Release();
        }
    }

    private async Task SendSupabaseRequestWithRetryAsync(
        string supabaseUrl,
        string supabaseKey,
        string endpoint,
        object payload,
        CancellationToken cancellationToken,
        HttpMethod? method = null)
    {
        var json = JsonSerializer.Serialize(payload);
        var uri = $"{supabaseUrl.TrimEnd('/')}/rest/v1/{endpoint}";
        var requestMethod = method ?? HttpMethod.Post;

        for (var attempt = 1; attempt <= 3; attempt++)
        {
            try
            {
                using var request = new HttpRequestMessage(requestMethod, uri)
                {
                    Content = new StringContent(json, Encoding.UTF8, "application/json")
                };
                request.Headers.Add("apikey", supabaseKey);
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", supabaseKey);
                request.Headers.Add("Prefer", requestMethod == HttpMethod.Post ? "resolution=merge-duplicates,return=minimal" : "return=minimal");

                using var response = await _httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
                if (response.IsSuccessStatusCode)
                {
                    return;
                }

                var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                var retryable = response.StatusCode == HttpStatusCode.TooManyRequests || (int)response.StatusCode >= 500;
                if (!retryable || attempt == 3)
                {
                    throw new InvalidOperationException($"Supabase rejeitou a solicitação: HTTP {(int)response.StatusCode} - {body}");
                }

                _logger.LogWarning("[SUPABASE-SYNC] Falha transitória na solicitação (tentativa {Attempt}/3): HTTP {Code} - {Body}", attempt, response.StatusCode, body);
            }
            catch (Exception ex) when (attempt < 3 && !cancellationToken.IsCancellationRequested && (ex is HttpRequestException or TaskCanceledException))
            {
                _logger.LogWarning(ex, "[SUPABASE-SYNC] Erro transitório na solicitação (tentativa {Attempt}/3).", attempt);
            }

            await Task.Delay(TimeSpan.FromMilliseconds(250 * attempt), cancellationToken).ConfigureAwait(false);
        }

        throw new InvalidOperationException("Não foi possível enviar a solicitação ao Supabase após 3 tentativas.");
    }

    /// <summary>
    /// Sincroniza os tokens de bot do Telegram armazenados no MongoDB (ftp.bot_tokens)
    /// com a tabela <c>nebula_bot_tokens</c> do Supabase. Sem isso, uma restauração nunca
    /// recupera os tokens: a tabela remota permanece vazia mesmo com tokens configurados
    /// localmente.
    /// </summary>
    /// <param name="supabaseUrl">URL do projeto Supabase.</param>
    /// <param name="supabaseKey">Chave de serviço do Supabase.</param>
    /// <param name="tokenDocs">Documentos BSON brutos da coleção de tokens de bot.</param>
    /// <param name="cancellationToken">Token de cancelamento.</param>
    /// <returns>Quantidade de tokens enviados ao Supabase.</returns>
    internal async Task<int> BackupNebulaBotTokensAsync(
        string supabaseUrl,
        string supabaseKey,
        IReadOnlyCollection<BsonDocument> tokenDocs,
        CancellationToken cancellationToken = default)
    {
        if (tokenDocs.Count == 0)
        {
            return 0;
        }

        var tokenRecords = tokenDocs
            .Select((doc, position) => ConvertBsonDocToSupabaseBotToken(doc, position + 1))
            .Where(record => !string.IsNullOrWhiteSpace(record.Token))
            .ToList();
        if (tokenRecords.Count == 0)
        {
            return 0;
        }

        await SendSupabaseRequestWithRetryAsync(supabaseUrl, supabaseKey, "nebula_bot_tokens?on_conflict=index", tokenRecords, cancellationToken).ConfigureAwait(false);
        return tokenRecords.Count;
    }

    internal async Task<int> SyncNebulaDirectoryRefreshesAsync(
        string supabaseUrl,
        string supabaseKey,
        IReadOnlyCollection<string> directories,
        CancellationToken cancellationToken)
    {
        var paths = directories
            .Select(NebulaMongoContext.NormalizeDirectoryRefreshPath)
            .Distinct(StringComparer.Ordinal)
            .ToHashSet(StringComparer.Ordinal);
        var records = paths.Select(static path => new SupabaseDirectoryRefreshRecord { DirectoryPath = path }).ToList();
        foreach (var batch in records.Chunk(100))
        {
            await SendSupabaseRequestWithRetryAsync(
                supabaseUrl,
                supabaseKey,
                "nebula_directory_refreshes?on_conflict=directory_path",
                batch,
                cancellationToken).ConfigureAwait(false);
        }

        var remoteRows = await FetchSupabaseRowsPagedAsync(
            supabaseUrl,
            supabaseKey,
            "nebula_directory_refreshes",
            "directory_path",
            "directory_path.asc",
            "directory_path",
            "Falha ao conferir a fila remota de refresh VFS",
            cancellationToken).ConfigureAwait(false);
        foreach (var row in remoteRows)
        {
            if (!row.TryGetProperty("directory_path", out var pathValue) || pathValue.ValueKind != JsonValueKind.String)
            {
                throw new InvalidOperationException("A tabela nebula_directory_refreshes contém um caminho inválido.");
            }

            var path = pathValue.GetString()!;
            if (!paths.Contains(path))
            {
                await DeleteSupabaseRowAsync(
                    supabaseUrl,
                    supabaseKey,
                    "nebula_directory_refreshes",
                    "directory_path",
                    path,
                    cancellationToken).ConfigureAwait(false);
            }
        }

        return paths.Count;
    }

    private static SupabaseBotTokenRecord ConvertBsonDocToSupabaseBotToken(BsonDocument doc, int fallbackIndex)
    {
        var index = doc.TryGetValue("index", out var indexValue) && indexValue.IsNumeric
            ? indexValue.ToInt32()
            : fallbackIndex;

        var token = doc.TryGetValue("token", out var tokenValue) && tokenValue.IsString
            ? tokenValue.AsString
            : doc.TryGetValue("bot_token", out var altTokenValue) && altTokenValue.IsString
                ? altTokenValue.AsString
                : string.Empty;

        var enabled = !doc.TryGetValue("enabled", out var enabledValue) || !enabledValue.IsBoolean || enabledValue.AsBoolean;

        return new SupabaseBotTokenRecord
        {
            Index = index,
            Token = token.Trim(),
            Enabled = enabled
        };
    }

    internal async Task<int> BackupNebulaUsersAsync(
        string supabaseUrl,
        string supabaseKey,
        IReadOnlyCollection<BsonDocument> users,
        CancellationToken cancellationToken = default)
    {
        if (users.Count == 0)
        {
            return 0;
        }

        var userRecords = users.Select(ConvertBsonDocToSupabaseUser).ToList();
        var uri = $"{supabaseUrl.TrimEnd('/')}/rest/v1/nebula_users?on_conflict=login";
        using var request = new HttpRequestMessage(HttpMethod.Post, uri)
        {
            Content = new StringContent(JsonSerializer.Serialize(userRecords), Encoding.UTF8, "application/json")
        };
        request.Headers.Add("apikey", supabaseKey);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", supabaseKey);
        request.Headers.Add("Prefer", "resolution=merge-duplicates,return=minimal");

        using var response = await _httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            throw new InvalidOperationException($"Falha ao salvar usuários FTP no Supabase: HTTP {(int)response.StatusCode} - {body}");
        }

        return userRecords.Count;
    }

    /// <summary>
    /// Verifica quantos usuários reais do MulletaFlix existem no banco relacional.
    /// </summary>
    public async Task<int> GetMulletaFlixUserCountAsync(CancellationToken cancellationToken = default)
    {
        if (_usersDbProvider == null)
        {
            return 0;
        }

        await using var db = await _usersDbProvider.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        return await db.Users.CountAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Obtém a quantidade de usuários do MulletaFlix já armazenados no Supabase.
    /// </summary>
    public async Task<int> GetMulletaFlixUserBackupCountAsync(string supabaseUrl, string supabaseKey, CancellationToken cancellationToken = default)
    {
        var users = await FetchSupabaseRowsPagedAsync(
            supabaseUrl,
            supabaseKey,
            "mulletaflix_users",
            "id",
            "id.asc",
            "id",
            "Falha ao contar usuários do MulletaFlix no Supabase",
            cancellationToken).ConfigureAwait(false);
        return users.Count;
    }

    private async Task<int> BackupMulletaFlixUsersAsync(string supabaseUrl, string supabaseKey, CancellationToken cancellationToken)
    {
        if (_usersDbProvider == null)
        {
            throw new InvalidOperationException("A origem relacional dos usuários não está configurada.");
        }

        await using var db = await _usersDbProvider.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var users = await db.Users
            .Include(user => user.Permissions)
            .Include(user => user.License)
            .AsNoTracking()
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var records = users.Select(user => new MulletaFlixUserRecord
        {
            Id = user.Id,
            Username = user.Username,
            NormalizedUsername = user.NormalizedUsername,
            Password = user.Password,
            PhoneNumber = user.PhoneNumber,
            MustUpdatePassword = user.MustUpdatePassword,
            AuthenticationProviderId = user.AuthenticationProviderId,
            PasswordResetProviderId = user.PasswordResetProviderId,
            EnableLocalPassword = user.EnableLocalPassword,
            EnableUserPreferenceAccess = user.EnableUserPreferenceAccess,
            Permissions = user.Permissions.Select(permission => new MulletaFlixPermissionRecord
            {
                Kind = (int)permission.Kind,
                Value = permission.Value
            }).ToList(),
            License = user.License == null ? null : new MulletaFlixLicenseRecord
            {
                StartDate = user.License.StartDate,
                DurationHours = user.License.DurationHours,
                ExpirationDate = user.License.ExpirationDate,
                IsUnlimited = user.License.IsUnlimited,
                AdminNotes = user.License.AdminNotes,
                GrantedByUserId = user.License.GrantedByUserId,
                CreatedAt = user.License.CreatedAt,
                UpdatedAt = user.License.UpdatedAt
            }
        })
        // Supabase has a unique index on normalized_username. Keep one local
        // record per normalized name before sending the batch.
        .Where(record => !string.IsNullOrWhiteSpace(record.NormalizedUsername))
        .GroupBy(record => record.NormalizedUsername, StringComparer.OrdinalIgnoreCase)
        .Select(group => group.First())
        .ToList();

        if (records.Count > 0)
        {
            List<JsonElement> remoteUsers;
            try
            {
                remoteUsers = await FetchSupabaseRowsPagedAsync(
                    supabaseUrl,
                    supabaseKey,
                    "mulletaflix_users",
                    "id,normalized_username",
                    "id.asc",
                    "id",
                    "Falha ao verificar identidades dos usuários remotos",
                    cancellationToken).ConfigureAwait(false);
            }
            catch (InvalidOperationException ex) when (ex.Message.Contains("PGRST205", StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    "A tabela mulletaflix_users não existe no projeto Supabase; aplique a migração antes de declarar o backup concluído.", ex);
            }
            var remoteById = remoteUsers.ToDictionary(
                row => Guid.Parse(row.GetProperty("id").GetString()!),
                row => row.GetProperty("normalized_username").GetString() ?? string.Empty);
            var remoteIdByUsername = remoteUsers.ToDictionary(
                row => row.GetProperty("normalized_username").GetString() ?? string.Empty,
                row => Guid.Parse(row.GetProperty("id").GetString()!),
                StringComparer.Ordinal);
            var renamedUsers = records
                .Where(record => remoteById.TryGetValue(record.Id, out var remoteUsername)
                    && !string.Equals(remoteUsername, record.NormalizedUsername, StringComparison.Ordinal))
                .ToArray();

            // Validate every rename before writing any, so a username swap or another
            // user's occupied name cannot leave a partially renamed remote catalog.
            if (renamedUsers.Any(record => remoteIdByUsername.TryGetValue(record.NormalizedUsername, out var ownerId) && ownerId != record.Id))
            {
                throw new InvalidOperationException("Não foi possível reconciliar uma renomeação de usuário: o novo nome já pertence a outro registro remoto.");
            }

            foreach (var record in renamedUsers)
            {
                await SendSupabaseRequestWithRetryAsync(
                    supabaseUrl,
                    supabaseKey,
                    $"mulletaflix_users?id=eq.{Uri.EscapeDataString(record.Id.ToString("D"))}",
                    record,
                    cancellationToken,
                    HttpMethod.Patch).ConfigureAwait(false);
            }
        }

        // Conflict target must match the remote unique index. The ID preflight above
        // updates renamed identities first while preserving username-based stale-row recovery.
        const string endpoint = "mulletaflix_users?on_conflict=normalized_username";
        try
        {
            await SendSupabaseRequestWithRetryAsync(supabaseUrl, supabaseKey, endpoint, records, cancellationToken).ConfigureAwait(false);
        }
        catch (InvalidOperationException ex) when (ex.Message.Contains("PGRST205", StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                "A tabela mulletaflix_users não existe no projeto Supabase; aplique a migração antes de declarar o backup concluído.", ex);
        }

        return records.Count;
    }

    private async Task<int> RemoveDeletedNebulaUsersAsync(
        string supabaseUrl,
        string supabaseKey,
        IReadOnlyCollection<BsonDocument> localUsers,
        CancellationToken cancellationToken)
    {
        if (localUsers.Count == 0)
        {
            _logger.LogWarning("[SUPABASE-SYNC] Nenhum usuário FTP local encontrado; remoção remota foi ignorada por segurança.");
            return 0;
        }

        var localLogins = localUsers
            .Select(doc => doc.GetValue("_id", string.Empty).ToString())
            .Where(static login => !string.IsNullOrWhiteSpace(login))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var remoteUsers = await FetchSupabaseRowsPagedAsync(
            supabaseUrl,
            supabaseKey,
            "nebula_users",
            "login",
            "login.asc",
            "login",
            "Falha ao listar usuários FTP remotos para reconciliação",
            cancellationToken).ConfigureAwait(false);

        var deleted = 0;
        foreach (var item in remoteUsers)
        {
            if (!item.TryGetProperty("login", out var loginProperty) || loginProperty.ValueKind != JsonValueKind.String)
            {
                continue;
            }

            var login = loginProperty.GetString();
            if (string.IsNullOrWhiteSpace(login) || localLogins.Contains(login))
            {
                continue;
            }

            await DeleteSupabaseRowAsync(supabaseUrl, supabaseKey, "nebula_users", "login", login, cancellationToken).ConfigureAwait(false);
            deleted++;
        }

        return deleted;
    }

    private async Task<int> RemoveDeletedMulletaFlixUsersAsync(
        string supabaseUrl,
        string supabaseKey,
        CancellationToken cancellationToken)
    {
        if (_usersDbProvider == null)
        {
            return 0;
        }

        await using var db = await _usersDbProvider.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var localIds = (await db.Users.Select(user => user.Id).ToListAsync(cancellationToken).ConfigureAwait(false))
            .ToHashSet();
        if (localIds.Count == 0)
        {
            _logger.LogWarning("[SUPABASE-SYNC] Nenhum usuário MulletaFlix local encontrado; remoção remota foi ignorada por segurança.");
            return 0;
        }

        var remoteUsers = await FetchSupabaseRowsPagedAsync(
            supabaseUrl,
            supabaseKey,
            "mulletaflix_users",
            "id",
            "id.asc",
            "id",
            "Falha ao listar usuários MulletaFlix remotos para reconciliação",
            cancellationToken).ConfigureAwait(false);

        var deleted = 0;
        foreach (var item in remoteUsers)
        {
            if (!item.TryGetProperty("id", out var idProperty) || idProperty.ValueKind != JsonValueKind.String || !Guid.TryParse(idProperty.GetString(), out var id) || localIds.Contains(id))
            {
                continue;
            }

            await DeleteSupabaseRowAsync(supabaseUrl, supabaseKey, "mulletaflix_users", "id", id.ToString(), cancellationToken).ConfigureAwait(false);
            deleted++;
        }

        return deleted;
    }

    private async Task DeleteSupabaseRowAsync(
        string supabaseUrl,
        string supabaseKey,
        string table,
        string column,
        string value,
        CancellationToken cancellationToken)
    {
        var uri = $"{supabaseUrl.TrimEnd('/')}/rest/v1/{table}?{column}=eq.{Uri.EscapeDataString(value)}";
        using var request = new HttpRequestMessage(HttpMethod.Delete, uri);
        request.Headers.Add("apikey", supabaseKey);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", supabaseKey);
        request.Headers.Add("Prefer", "return=minimal");
        using var response = await _httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            var responseBody = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            throw new InvalidOperationException($"Falha ao remover registro antigo da tabela {table}: HTTP {(int)response.StatusCode} {response.ReasonPhrase}. {responseBody}");
        }
    }

    private async Task<int> RestoreMulletaFlixUsersAsync(string supabaseUrl, string supabaseKey, CancellationToken cancellationToken)
    {
        if (_usersDbProvider == null)
        {
            throw new InvalidOperationException("A origem relacional dos usuários não está configurada.");
        }

        var userRows = await FetchSupabaseRowsPagedAsync(
            supabaseUrl,
            supabaseKey,
            "mulletaflix_users",
            "*",
            "id.asc",
            "id",
            "Supabase rejeitou a restauração dos usuários",
            cancellationToken).ConfigureAwait(false);
        var records = userRows
            .Select(row => JsonSerializer.Deserialize<MulletaFlixUserRecord>(row.GetRawText()))
            .Where(static record => record is not null)
            .Select(static record => record!)
            .ToList();
        await using var db = await _usersDbProvider.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var restored = 0;

        foreach (var record in records)
        {
            if (record.Id == Guid.Empty || string.IsNullOrWhiteSpace(record.Username))
            {
                continue;
            }

            var user = await db.Users
                .Include(item => item.Permissions)
                .FirstOrDefaultAsync(item => item.Id == record.Id || item.NormalizedUsername == record.NormalizedUsername, cancellationToken)
                .ConfigureAwait(false);

            if (user == null)
            {
                user = new User(record.Username, record.AuthenticationProviderId, record.PasswordResetProviderId)
                {
                    Id = record.Id
                };
                db.Users.Add(user);
            }

            user.Username = record.Username;
            user.NormalizedUsername = record.NormalizedUsername;
            user.Password = record.Password;
            user.PhoneNumber = record.PhoneNumber;
            user.MustUpdatePassword = record.MustUpdatePassword;
            user.AuthenticationProviderId = record.AuthenticationProviderId;
            user.PasswordResetProviderId = record.PasswordResetProviderId;
            user.EnableLocalPassword = record.EnableLocalPassword;
            user.EnableUserPreferenceAccess = record.EnableUserPreferenceAccess;

            db.Permissions.RemoveRange(user.Permissions);
            user.Permissions.Clear();
            foreach (var permission in record.Permissions)
            {
                user.Permissions.Add(new Permission((PermissionKind)permission.Kind, permission.Value)
                {
                    UserId = user.Id
                });
            }

            var license = await db.UserLicenses
                .FirstOrDefaultAsync(item => item.UserId == user.Id, cancellationToken)
                .ConfigureAwait(false);
            if (record.License == null)
            {
                if (license != null)
                {
                    db.UserLicenses.Remove(license);
                }
            }
            else
            {
                license ??= new UserLicense { UserId = user.Id };
                license.StartDate = record.License.StartDate;
                license.DurationHours = record.License.DurationHours;
                license.ExpirationDate = record.License.ExpirationDate;
                license.IsUnlimited = record.License.IsUnlimited;
                license.AdminNotes = record.License.AdminNotes;
                license.GrantedByUserId = record.License.GrantedByUserId;
                license.CreatedAt = record.License.CreatedAt;
                license.UpdatedAt = record.License.UpdatedAt;
                if (license.Id == 0)
                {
                    db.UserLicenses.Add(license);
                }
            }

            restored++;
        }

        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return restored;
    }

    private static SupabaseUserRecord ConvertBsonDocToSupabaseUser(BsonDocument doc)
    {
        var login = doc.GetValue("_id").ToString()!;
        var passHash = doc.GetValue("password_hash", string.Empty).AsString;

        var cleanDict = new Dictionary<string, object?>();
        foreach (var elem in doc.Elements)
        {
            cleanDict[elem.Name] = elem.Name == "_id" ? elem.Value.ToString() : BsonTypeToNetObject(elem.Value);
        }

        return new SupabaseUserRecord
        {
            Login = login,
            PasswordHash = passHash,
            Permissions = cleanDict.GetValueOrDefault("permissions"),
            DocData = cleanDict
        };
    }

    private sealed class MulletaFlixUserRecord
    {
        [JsonPropertyName("id")] public Guid Id { get; set; }
        [JsonPropertyName("username")] public string Username { get; set; } = string.Empty;
        [JsonPropertyName("normalized_username")] public string NormalizedUsername { get; set; } = string.Empty;
        [JsonPropertyName("password")] public string? Password { get; set; }
        [JsonPropertyName("phone_number")] public string? PhoneNumber { get; set; }
        [JsonPropertyName("must_update_password")] public bool MustUpdatePassword { get; set; }
        [JsonPropertyName("authentication_provider_id")] public string AuthenticationProviderId { get; set; } = string.Empty;
        [JsonPropertyName("password_reset_provider_id")] public string PasswordResetProviderId { get; set; } = string.Empty;
        [JsonPropertyName("enable_local_password")] public bool EnableLocalPassword { get; set; }
        [JsonPropertyName("enable_user_preference_access")] public bool EnableUserPreferenceAccess { get; set; }
        [JsonPropertyName("permissions")] public List<MulletaFlixPermissionRecord> Permissions { get; set; } = [];
        [JsonPropertyName("license")] public MulletaFlixLicenseRecord? License { get; set; }
    }

    private sealed class MulletaFlixPermissionRecord
    {
        [JsonPropertyName("kind")] public int Kind { get; set; }
        [JsonPropertyName("value")] public bool Value { get; set; }
    }

    private sealed class MulletaFlixLicenseRecord
    {
        [JsonPropertyName("start_date")] public DateTime StartDate { get; set; }
        [JsonPropertyName("duration_hours")] public int? DurationHours { get; set; }
        [JsonPropertyName("expiration_date")] public DateTime? ExpirationDate { get; set; }
        [JsonPropertyName("is_unlimited")] public bool IsUnlimited { get; set; }
        [JsonPropertyName("admin_notes")] public string? AdminNotes { get; set; }
        [JsonPropertyName("granted_by_user_id")] public Guid? GrantedByUserId { get; set; }
        [JsonPropertyName("created_at")] public DateTime CreatedAt { get; set; }
        [JsonPropertyName("updated_at")] public DateTime UpdatedAt { get; set; }
    }

    private static object? BsonTypeToNetObject(BsonValue val)
    {
        if (val.IsBsonNull)
        {
            return null;
        }

        if (val.IsBoolean)
        {
            return val.AsBoolean;
        }

        if (val.IsInt32)
        {
            return val.AsInt32;
        }

        if (val.IsInt64)
        {
            return val.AsInt64;
        }

        if (val.IsDouble)
        {
            return val.AsDouble;
        }

        if (val.IsString)
        {
            return val.AsString;
        }

        if (val.IsBsonArray)
        {
            var list = new List<object?>();
            foreach (var item in val.AsBsonArray)
            {
                list.Add(BsonTypeToNetObject(item));
            }

            return list;
        }

        if (val.IsBsonDocument)
        {
            var dict = new Dictionary<string, object?>();
            foreach (var elem in val.AsBsonDocument.Elements)
            {
                dict[elem.Name] = BsonTypeToNetObject(elem.Value);
            }

            return dict;
        }

        return val.ToString();
    }

    /// <inheritdoc />
    public void Dispose()
    {
        lock (_continuousSyncLifecycleLock)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            if (StopContinuousSyncCore())
            {
                DisposeOwnedResources();
            }
        }
    }

    private sealed class SupabaseFileRecord
    {
        [JsonPropertyName("id")]
        public string Id { get; set; } = string.Empty;

        [JsonPropertyName("name")]
        public string Name { get; set; } = string.Empty;

        [JsonPropertyName("parent")]
        public string? Parent { get; set; }

        [JsonPropertyName("size")]
        public long Size { get; set; }

        [JsonPropertyName("status")]
        public string Status { get; set; } = "completed";

        [JsonPropertyName("parts")]
        public object? Parts { get; set; }

        [JsonPropertyName("uploaded_at")]
        public double? UploadedAt { get; set; }

        [JsonPropertyName("updated_at")]
        public DateTime UpdatedAt { get; set; }

        [JsonPropertyName("doc_data")]
        public object? DocData { get; set; }
    }

    private sealed class SupabaseUserRecord
    {
        [JsonPropertyName("login")]
        public string Login { get; set; } = string.Empty;

        [JsonPropertyName("password_hash")]
        public string PasswordHash { get; set; } = string.Empty;

        [JsonPropertyName("permissions")]
        public object? Permissions { get; set; }

        [JsonPropertyName("doc_data")]
        public object? DocData { get; set; }
    }

    private sealed class SupabaseBotTokenRecord
    {
        [JsonPropertyName("index")]
        public int Index { get; set; }

        [JsonPropertyName("token")]
        public string Token { get; set; } = string.Empty;

        [JsonPropertyName("enabled")]
        public bool Enabled { get; set; }
    }

    private sealed class SupabaseDirectoryRefreshRecord
    {
        [JsonPropertyName("directory_path")]
        public string DirectoryPath { get; set; } = string.Empty;
    }
}
