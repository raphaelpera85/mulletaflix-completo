## Mapeamento completo das partes não homologadas, runtime isolado (`18096`/`33188`) e suítes Playwright/a11y — 2026-11-04 00:30 BRT

Mapeadas todas as partes ainda não homologadas do sistema (`server` 2/7 áreas formais = 28,6%, `android` 10/21 áreas = 47,6% + 47 itens abertos em `TODO-APP.md`, `web` em monitoramento `W1..W4`, e os 79 itens abertos do roadmap: 7 `in_progress` e 72 `pending`) e executadas as homologações locais pendentes de runtime isolado e Playwright/a11y sem tocar a produção (`127.0.0.1:8096`), o MariaDB operacional (`127.0.0.1:3306`) ou o MongoDB operacional (`127.0.0.1:27017`):

1. **Desbloqueio de instância isolada do servidor lado a lado com produção (`MariaDbProcessManager` e `SecureConnectionProcessManager`)**:
   - `Jellyfin.Server/Helpers/MariaDbProcessManager.cs`: adicionado `ResolveStartupMutexNames(bool requireEmbeddedProcess, int port)` para usar `"Global\\MulletaFlix.EmbeddedMariaDb.Port.{port}"` e `"Local\\MulletaFlix.EmbeddedMariaDb.Port.{port}"` quando `port != 3306`, preservando `"Global\\MulletaFlix.EmbeddedMariaDb"` para a porta padrão `3306` de produção. Resolve o bloqueio registrado anteriormente em `server-metrics-runtime-smoke-mariadb-lock-2026-11-03-2335`.
   - `Jellyfin.Server/Helpers/SecureConnectionProcessManager.cs`: adicionado `ShouldSkipForIsolatedTestEnvironment(string? e2eTestMode, string? disableExternalBootstrap)` para suprimir inicialização de Nginx/DuckDNS quando `MFLX_E2E_TEST_MODE=true` ou `MFLX_DISABLE_EXTERNAL_BOOTSTRAP=true`.
   - `tests/Jellyfin.Server.Tests/Observability/MetricsLabelRedactionTests.cs`: adicionados testes unitários cobrindo `ResolveStartupMutexNames` e `ShouldSkipForIsolatedTestEnvironment`; `MetricsLabelRedactionTests` passou **14/14** em Release.
2. **Smoke live do servidor isolado (`127.0.0.1:18096` + MariaDB embarcado `127.0.0.1:33188`) e prova live de redaction de `/metrics`**:
   - `MulletaFlix.dll` (`12.1.46`) iniciado em diretório temporário com cadeia de ancestrais confiável para `BackupRestoreDirectory.OpenRoot`, MariaDB embarcado na porta `33188` (`mulletaflix_smoke`) e HTTP na porta `18096` após `CoreInitialisation` e `PostInitialization`.
   - `GET http://127.0.0.1:18096/System/Info/Public` respondeu HTTP 200 (`Version=12.1.46`, `ServerName=Mulletaflix`).
   - `GET http://127.0.0.1:18096/health` respondeu HTTP 200 (`Healthy`).
   - `GET http://127.0.0.1:18096/metrics` respondeu HTTP 200 (**326 linhas / 28.317 bytes**) com **0 ocorrências** de `mysqlconnector`, `pool_name`, `User ID`, `Server=` ou `33188`.
   - Instância isolada e `mariadbd.exe` da porta `33188` encerrados e diretório temporário removido (`Port 18096 listening: False`, `Port 33188 listening: False`).
3. **Homologação Playwright E2E, acessibilidade WCAG 2.2 AA (`axe-core`) e bundle budget em `MulletaFlix-web-master`**:
   - Corrigido `MulletaFlix-web-master/vite.config.ts`: `htmlPlugin.resolveId` retorna `{ id: source, external: true }` durante `options?.scan` (evitando erro do esbuild dependency scanner em `*.template.html`), `optimizeDeps.entries` inclui fixtures Playwright e `resolve.dedupe` unifica `react`, `react-dom`, `@emotion/react` e `@emotion/styled`.
   - `npx playwright test -c playwright.a11y.config.ts` passou **3/3** (`28-backup-coverage.spec.ts` em `390px`/`1280px` e `29-accessibility.spec.ts` WCAG 2.2 AA com `axe-core` nos estados `success`, `loading`, `error` e `empty` em `390px`/`1280px`).
   - `npx playwright test -c playwright.scrollbuttons.config.ts` passou **2/2** (`24-scrollbuttons.spec.ts` navegação por teclado, `:focus-visible`, LTR/RTL e estado `disabled`).
   - `npx playwright test -c playwright.requests.config.ts` passou **8/8** (`25-myrequests.spec.ts` em `390px`/`1280px`, `26-request-autocomplete.spec.ts` teclado/debounce/stale response, `27-nebula-navigation.spec.ts` em `390px`/`1280px`, `28-backup-coverage.spec.ts` em `390px`/`1280px`).
   - `npm run verify:build` passou (**1.929 artefatos válidos**, payload inicial **294,3 KB gzip** dentro do limite de **420 KB gzip**); `tsc --noEmit` **0 erros**; Vitest **76 arquivos / 421 testes aprovados**.

## Homologação local integrada: MongoDB descartável, MariaDB descartável, LocalMetadata, NebulaPython e Web — 2026-11-03 23:45 BRT

Executada a homologação local integrada das frentes anteriormente pendentes no host Windows sem tocar o servidor de produção (`127.0.0.1:8096`), o MariaDB operacional (`127.0.0.1:3306`) ou o MongoDB operacional (`127.0.0.1:27017`):

1. **MongoDB 8.3 descartável (`127.0.0.1:27099`) + Python 3.10 locked venv (`Category=RequiresMongo`)**:
   - Corrigida asserção obsoleta de cursor UUID com `%22` em `tests/Jellyfin.Server.Implementations.Tests/Nebula/NebulaSupabaseRestoreMongoTests.cs` (linhas 177-179) para validar `id=gt.{appUserId:D}` conforme produzido por `NebulaSupabaseSyncService.FetchSupabaseRowsPagedAsync`.
   - `dotnet test tests/Jellyfin.Server.Implementations.Tests/Jellyfin.Server.Implementations.Tests.csproj --configuration Release --no-build --filter "Category=RequiresMongo"` passou **38 aprovados, 0 ignorados, 0 falhas/38** (`NebulaQueueConcurrencyMongoTests` **31/31** com cross-initializer C#/Python, `NebulaSupabaseRestoreMongoTests` **2/2**, `NebulaSupabaseBackupBotTokensMongoTests` **2/2**, `NebulaPlaybackRecoveryMongoTests` **1/1**, `MongoTopologyCapabilityTests` **2/2**).
2. **MariaDB 11.4.4 descartável (`127.0.0.1:33189`)**:
   - Corrigido `tests/IntroSkipper.Integration.Tests/BackupRestoreMariaDbTests.cs` (`CreateDisposableConnection`, linhas 61-63, 402-404, 972-973) para usar `MariaDbTestEnvironment.SkipUnlessConfigured()` e encaminhar `disposableInstanceConfirmed: true` a `MariaDbTestEnvironment.Validate(connectionString, disposableInstanceConfirmed: true)`.
   - `IntroSkipper.Integration.Tests` passou **96 aprovados, 0 ignorados, 0 falhas/96** (incluindo `BackupRestoreMariaDbTests` **4/4**, `SaveImagesAsync_RetriesAfterMariaDbProcessRestartDuringDelete` **1/1** com kill e restart do `mysqld.exe` descartável bloqueado em trigger `BEFORE DELETE`, `ServerPersistenceMariaDbTests`, `IntroSkipperMariaDbTests`, `SqliteToMariaDbMigrationTests` e `MariaDbTestConnectionTests`).
   - Suítes MariaDB de `Users` em `Jellyfin.Server.Implementations.Tests` passaram **64 aprovados, 1 ignorado, 0 falhas/65** (o único skip requer `lower_case_table_names == 0` em filesystem Linux case-sensitive).
   - `MariaDbProcessManagerLifecycleTests` em `Jellyfin.Server.Tests` passou **3 aprovados, 0 ignorados, 0 falhas/3**.
   - `Jellyfin.Server.Integration.Tests` executada por classe isolada com `mysqldump.exe` no `PATH` passou **146 aprovados, 0 ignorados, 0 falhas/146 casos únicos** em todas as 26 classes HTTP/WebSocket/OpenAPI/Backup (incluindo `ImageControllerProfileUploadTests` **1/1**, `StartupBackupRecoveryTests` **1/1**, `LibraryControllerTests` **17/17**, `UserLibraryControllerTests` **16/16**, `VideosControllerTests` **13/13**, `AudioControllerTests` **12/12**, `DashboardControllerTests` **12/12**, `UserControllerTests` **11/11**).
   - Instâncias descartáveis `27099` e `33189` foram encerradas e seus diretórios temporários removidos ao final (`Port 27099 listening: False`, `Port 33189 listening: False`).
3. **Correções adicionais em `MediaBrowser.LocalMetadata` (TDD RED/GREEN)**:
   - `MediaBrowser.LocalMetadata/Images/EpisodeLocalImageProvider.cs` (linha 45): `d.Name.Equals("metadata", StringComparison.OrdinalIgnoreCase)` em vez de `StringComparison.Ordinal`, descobrindo miniaturas de episódios em subpastas `Metadata`/`METADATA`.
   - `MediaBrowser.LocalMetadata/Images/LocalImageProvider.cs` (linhas 127 e 166): normalização `(i.Extension ?? string.Empty).ToLowerInvariant()` antes de `Array.IndexOf(BaseItem.SupportedImageExtensions, ...)`, evitando que extensões em maiúsculas (`poster.JPG`) recebam índice `-1` e ordenem antes de `poster.png`.
   - Dois novos testes unitários adicionados em `LibraryManagerImageConversionTests`, que passou **6/6**.
4. **Suítes NebulaPython, Packaging, Release e Frontend Web**:
   - `Tools/NebulaPython` (`pytest` via venv Python 3.10 locked): **726 aprovados, 2 ignorados (POSIX), 0 falhas**.
   - Packaging PowerShell (`MulletaFlix-packaging-master/scripts/tests/*.Tests.ps1`): **5/5 aprovados**.
   - Release Node (`node --test tools/release/tests/*.test.mjs`): **33/33 aprovados**.
   - Frontend `MulletaFlix-web-master`: `npm test -- --run` **76 arquivos / 421 testes aprovados**; `npm run build:check` (`tsc --noEmit`) **0 erros**.

## Auditoria comparativa Jellyfin: metadados locais, subpastas de imagens, TMDb e conversão lazy — 2026-11-03 22:12 BRT

Comparação read-only com Jellyfin upstream (`MediaBrowser.Providers`, `Emby.Server.Implementations`, `Jellyfin.Api`) identificou e corrigiu via TDD (RED/GREEN) quatro grupos de defeitos no tratamento de informações de mídia, imagens e capas:

1. **`MetadataService.RefreshWithProviders` (`MediaBrowser.Providers/Manager/MetadataService.cs`)**: `localItem.Images` agora é mesclado antes de `localItem.RemoteImages`, dando precedência a arquivos locais sobre URLs remotas do provider local; e os tipos existentes em `item.ImageInfos` são fotografados antes do loop `localItem.RemoteImages`, impedindo que o primeiro backdrop salvo bloqueie o segundo e demais backdrops locais quando `!options.IsReplacingImage(ImageType.Backdrop)`.
2. **`ItemImageProvider.MergeImages` (`MediaBrowser.Providers/Manager/ItemImageProvider.cs`)**: substituído `item.ContainingFolderPath.Contains(Path.GetDirectoryName(image.FileInfo.FullName))` pelo helper `IsImageStoredWithMedia(item, image)`, reconhecendo imagens na pasta da mídia e em subpastas (`extrafanart`, `extrathumbs`, `metadata`) e eliminando falsos positivos com caminhos relativos (`""`) ou pastas irmãs de mesmo prefixo (`C:\Media\Movie` vs `C:\Media\Movies\Sample`).
3. **Provedores TMDb (`MediaBrowser.Providers/Plugins/Tmdb/*`)**: `TmdbPersonImageProvider`, `TmdbMovieProvider`, `TmdbSeriesProvider`, `TmdbSeasonProvider`, `TmdbEpisodeProvider`, `TmdbBoxSetProvider` e `TmdbPersonProvider` agora validam IDs TMDb com `int.TryParse(..., NumberStyles.Integer, CultureInfo.InvariantCulture, out var id) && id > 0` antes de resolver idioma ou chamar `_tmdbClientManager` (evitando `FormatException` e permitindo fallback para IMDb/TVDB/busca por nome). `TmdbMovieProvider.GetSearchResults` passa `searchInfo.MetadataLanguage` (e não `GetImageLanguagesParam`) a `FindByExternalIdAsync` e faz fallback para TVDB/nome quando `FindByExternalIdAsync` retorna lista vazia (`Count == 0`), alinhado a `TmdbSeriesProvider.GetSearchResults`. Corrigida precedência do operador `??` na capacidade inicial de `List<RemoteImageInfo>` em `TmdbMovieImageProvider`, `TmdbSeriesImageProvider` e `TmdbBoxSetImageProvider`.
4. **Conversão lazy de image stubs remotos (`Emby.Server.Implementations/Library/LibraryManager.cs` e `Jellyfin.Api/Controllers/ImageController.cs`)**: `LibraryManager.ConvertImageToLocal` agora tenta todas as URLs separadas por `|` mesmo quando uma URL candidata falha com erro HTTP transitório (`5xx`/rede) ou `InvalidDataException`, e só remove o image stub quando todas as URLs falham permanentemente (`404`/`403`/`410`/payload inválido), relançando a falha transitória caso contrário. `ImageController.GetImageInternal` captura `InvalidOperationException` e `HttpRequestException` na conversão lazy, tenta `TryRecoverMissingBookPrimaryImageAsync` na primeira tentativa e retorna `204 NoContent` em vez de erro 500 não tratado.

Evidência Windows/.NET 10 Release: 13 novos casos RED falharam antes das correções e passaram em GREEN; `Jellyfin.Providers.Tests` **944 aprovados, 13 ignorados, 0 falhas/957**; `Jellyfin.Server.Implementations.Tests` **1.755 aprovados, 95 ignorados, 0 falhas/1.850**; `Jellyfin.Api.Tests` **831 aprovados, 3 ignorados, 0 falhas/834**; build Release `MulletaFlix.sln` **0 erros**; probe read-only `127.0.0.1:8096` confirmou `/health` e `/System/Info/Public` HTTP 200 na versão instalada `12.1.45`. Runtime instalado não contém as correções da working tree; homologação formal permanece 2/7 (28,6%).

## Probe pós-pacote 12.1.46 — 2026-11-03 22:25 BRT

O probe read-only confirmou que o pacote local `12.1.46` ainda não foi aplicado. O processo instalado continua no PID `24732`, versão **12.1.45**. `/health`, `/System/Info/Public` e `/Users/Public` responderam HTTP 200. `/metrics` respondeu HTTP 200 com **477.526 bytes** e ainda publicou `pool_name` em 158 ocorrências, `User ID` em 158, `Server=` em 158 e host em 160. Nenhum restart, instalação ou mutação ocorreu durante o probe.

## Pacote local de release 12.1.46 — 2026-11-03 22:17 BRT

Pacote local criado a partir da working tree para homologação controlada. Build Release serial da solução terminou com **0 erros e 4 avisos**. ZIP de atualização: `dist/mulletaflix-update-win-x64.zip`, **128.092.167 bytes**, SHA-256 `B9DA1ED28ED281A8FD89A28EC885B0BD167D61CBF49BEE148E932795D88C70B6`, 2.524 entradas; inclui `MulletaFlix.dll`, `apply-update.ps1`, `Tools/NebulaPython/stream_service.py` e web client. Instalador NSIS: `dist/mulletaflix_12.1.46_windows-x64.exe`, **415.470.877 bytes**, SHA-256 `2937C7D3958C75EA156FB381CF5B69CD93E4D677AAE06521F0902E503268734B`. Nenhum commit, push, publicação ou alteração no runtime instalado foi executado. O pacote representa o estado atual inteiro da working tree, que possui alterações amplas não commitadas.

## Revalidação read-only do runtime e inventário de SaveImage — 2026-11-03 19:42 BRT

O runtime instalado continua ativo na versão **12.1.45**. `/health`, `/System/Info/Public` e `/Users/Public` responderam HTTP 200; `/Items?Limit=1` respondeu HTTP 401 sem credencial. `/metrics` respondeu HTTP 200 com **339.050 bytes** e ainda publicou `pool_name` em 186 ocorrências, `User ID` em 186, `Server=` em 186 e host em 188; valores foram redigidos. Inventário read-only enumerou callers de `SaveImage`, `SetImageSource`, `RemoteImageInfo` e `ProviderName`, sem novo gap confirmado. A working tree continua sem crédito no runtime.

## Regressão ampla API — 2026-11-03 19:32 BRT

`Jellyfin.Api.Tests` passou **830 aprovados, 3 ignorados, 0 falhas/833 casos** em Release serial com Integration excluído. Os três ignorados são cenários Linux/ACL e preservação de arquivo diante de alteração concorrente; não contam como aprovação. O resultado cobre controllers, autorização, imagens remotas, persistência de imagem, cancelamento HTTP e rotas administrativas.

## Regressão ampla Server Implementations — 2026-11-03 18:43 BRT

`Jellyfin.Server.Implementations.Tests` passou **1.753 aprovados, 95 ignorados, 0 falhas/1.848 casos** em Release serial com Integration excluído. O resultado cobre persistência, biblioteca, usuários, restore e Nebula dentro da working tree; ignorados permanecem fora da aprovação. Comparação read-only com Jellyfin upstream foi revisada para `ProviderManager`, `ItemImageProvider` e `MetadataService`; divergências locais continuam deliberadas e cobertas por testes.

## Contorno seguro MariaDB e locks — 2026-11-03 18:02 BRT

`ItemPersistenceServiceTests` passou **39/39** em Release serial, cobrindo stripes, locks de item/parent/owner e classificação de deadlocks/conflitos transitórios. Para integração, o harness exige conexão explícita a MariaDB descartável em loopback e porta não padrão, com confirmação `I_ACKNOWLEDGE_TESTS_CREATE_AND_DROP_SCHEMAS`. A máquina não tem variáveis configuradas nem binaries standalone conhecidos. Proxy para `3306` foi recusado porque burlaria o fail-closed e poderia mutar a instância operacional. Próximo contorno seguro: iniciar instância descartável por Docker/Podman/WSL ou binário standalone, sem tocar MariaDB de produção.

## Revalidação ampla Providers — 2026-11-03 17:57 BRT

A suíte serial `Jellyfin.Providers.Tests` sem Integration passou **931/931**, com **0 falhas e 0 ignorados**. O resultado fortalece a evidência local de providers, idioma, fallback, proveniência e metadata, mas não valida o runtime instalado, TMDb real, item persistido ou capa renderizada.

## Revalidação provider/fallback e probe autenticado — 2026-11-03 17:54 BRT

A consulta Graphify no grafo existente encontrou 65.443 nós relacionados a providers, idioma, fallback e proveniência. A leitura do código confirmou que TMDb preserva o idioma real por imagem, converte `xx` em sem idioma e mantém `ProviderName`; `GetImageLanguagesParam` produz idioma preferido + `null` + inglês sem duplicação. Filtro Release focal passou **84/84**, com build concluído em **0 erros e 19 avisos existentes**. Runtime instalado respondeu `/Items` com HTTP 401 sem credencial e `/Users/Public` com HTTP 200 e lista vazia. Não houve instalação, restart, refresh ou mutação.

## Redaction local de métricas — 2026-11-03 17:44 BRT

Auditoria confirmou `Jellyfin.Server/Startup.cs` conectando `MetricsLabelRedactor.ShouldPublishInstrument` ao `Prometheus.MeterAdapter`, removendo o meter `MySqlConnector` do endpoint público. `MetricsLabelRedactionTests` passou **8/8** em Release. O runtime instalado `12.1.45` continua anterior à correção e ainda expõe `pool_name`, `User ID`, `Server=` e host em `/metrics`; nenhuma instalação ou mutação de produção ocorreu.

## Probe read-only do runtime instalado — 2026-11-03 17:33 BRT

Revalidado `MulletaFlix.exe` instalado, versão **12.1.45**, PID **24732**. `/health` e `/System/Info/Public` responderam HTTP **200**. `/metrics` respondeu HTTP **200** com **363.566 bytes** e ainda publicou `pool_name` em **158** ocorrências, `User ID` em **158**, `Server=` em **158** e `127.0.0.1` em **160**; valores foram redigidos. O binário instalado continua sem crédito pelas correções da working tree. Não houve instalação, restart, refresh, mutação, commit, push ou release. Repetir após instalação autorizada permanece pendente.

## Fallback após identificação por provider — 2026-11-03 16:12 BRT

Auditoria comparativa encontrou filtragem destrutiva em `MetadataService.ExecuteRemoteProviders`: `SearchProviderName` removia todos os providers exceto o selecionado. Em `ItemLookupController.ApplySearchCriteria`, isso podia deixar o item sem metadata quando o provider escolhido retornava vazio ou falhava. A correção preserva todos os providers e ordena o selecionado primeiro; a prioridade do resultado identificado permanece, mas providers seguintes podem preencher metadata ausente. TDD RED reproduziu `OtherProvider` não chamado. GREEN: `RefreshWithProviders_IdentifySearchProvider_PrioritizesSelectedProvider` e `RefreshWithProviders_IdentifySelectedProviderWithoutMetadata_FallsBackToOtherProvider`. Evidência: focais **2/2**, `MetadataServiceTests` **50/50**, `Jellyfin.Providers.Tests` sem Integration **928/928**, regressão serial **5.555 aprovados, 98 ignorados, 0 falhas/5.653 casos**, build Release **0 erros e 594 avisos existentes**. Comparação read-only com Jellyfin upstream confirmou ordenação do provider selecionado sem remover os demais. Runtime instalado, providers remotos reais, CI hospedada e Linux/POSIX continuam sem aceite.

## Contrato de falha em providers remotos — 2026-11-03 15:55 BRT

Auditoria identificou que `ProviderManager.GetImages` registrava exceção de `IRemoteImageProvider.GetImages` e retornava `Enumerable.Empty<RemoteImageInfo>`. Em refresh, isso podia parecer ausência limpa de candidatos e permitir avanço indevido de `DateLastRefreshed`. TDD RED: `GetAvailableRemoteImages_SelectedProviderFailureIsNotReportedAsEmpty` falhou porque a falha era convertida em vazio. GREEN: `GetImages` retorna imagens e erro separadamente; `GetAvailableRemoteImages` lança `AggregateException` somente quando todos os providers falham e preserva resultados de providers saudáveis. `ItemImageProvider.RefreshImages` converte falha total em `RefreshResult.Failures`, sem atualizar refresh; cancelamento continua relançado. Evidência: ProviderManager focal 2/2; ItemImageProvider focal 1/1; `Jellyfin.Providers.Tests` sem Integration 927/927; regressão serial atual 5.554 aprovados, 98 ignorados, 0 falhas/5.652 casos; build Release 0 erros e 594 avisos existentes; `git diff --check` passou. Execução 5.549/5.647 foi superseded por execução atual após build; execução 82/82 cobriu somente último TRX por sobrescrita de nome. Correção apenas na working tree; runtime instalado e providers reais continuam sem aceite.

## Proveniência em imagens dinâmicas — 2026-11-03 15:37 BRT

Auditoria read-only encontrou perda de `ProviderName` em imagens produzidas por `IDynamicImageProvider`. O fluxo HTTP criava `ItemImageInfo` sem provider; fluxos stream e arquivo delegavam a `SaveImage` e também deixavam a imagem sem proveniência. Isso impedia classificação posterior por provider para stale-image replacement, pruning e proteção de ownership. TDD RED alterou os testes HTTP e stream para exigir `MockDynamicProvider`; ambos falharam com `null`. GREEN gravou `provider.Name` no item HTTP e aplicou o mesmo valor à imagem salva nos caminhos stream/arquivo. O teste de caminho de arquivo também foi fortalecido. Testes focais passaram 3/3; `Jellyfin.Providers.Tests` sem Integration passou 924/924; build Release serial passou com 0 erros e 20 avisos existentes; `git diff --check` passou. Correção somente na working tree; runtime instalado 12.1.45, providers remotos reais, CI hospedada, Linux/POSIX e produção continuam sem aceite.

## Proveniência em image stubs remotos — 2026-11-03 15:18 BRT

`ItemImageProvider.SaveImageStub` copiava `RemoteImageInfo.ProviderName` e `Language`, mas não passava o `IRemoteImageProvider` atual a `SetImageSource`. Quando o provider retornava `ProviderName` vazio, a imagem remota ficava sem origem. TDD RED/GREEN: `RefreshImages_RemoteStubWithoutProviderName_UsesRemoteProviderName` falhou com `null` e passou após `SaveImageStub` receber o provider nos caminhos singular e múltiplo; `SetImageSource` aplica `provider.Name` como fallback. `Jellyfin.Providers.Tests` Release passou 924 aprovados, 13 ignorados, 0 falhas/937. O upstream Jellyfin mantém o stub sem este fallback; a correção local reforça a proveniência já aplicada no download local. Tentativa concorrente encontrou lock de DLL em `testhost`; build Release serial posterior passou com 0 erros e 565 avisos existentes. Runtime instalado 12.1.45 não contém a mudança.

## Revisão adversarial do cancelamento Live TV — 2026-11-03 15:18 BRT

A revisão encontrou três gaps no lote anterior. `RecordingsManager` capturava `OperationCanceledException` no callback assíncrono como erro genérico; `SaveSeriesNfoAsync` e `SaveVideoNfoAsync` não recebiam o token; e a troca para quatro parâmetros não mantinha o método público de três parâmetros para callers binários antigos. TDD RED reproduziu a ausência do overload e o cancelamento durante carregamento da configuração NFO. GREEN adicionou o overload compatível, propagou o token às duas rotinas NFO, verificou cancelamento antes da geração e após carregar configuração, e registrou cancelamento normal em nível debug. `RecordingsMetadataManagerTests` passou 4/4; `Jellyfin.LiveTv.Tests` passou 84/84; build Release passou com 0 erros e 565 avisos existentes; regressão serial completa sem Integration passou 5.551 aprovados, 98 ignorados, 0 falhas/5.649 casos em 15 assemblies. Runtime instalado 12.1.45 não contém a correção.

## Cancelamento nas imagens de gravações Live TV — 2026-11-03 15:18 BRT

`RecordingsMetadataManager.SaveRecordingMetadata` era o caller de produção restante que convertia capas remotas sem receber o token da gravação. TDD RED reproduziu a ausência da sobrecarga com `CancellationToken`; GREEN adicionou parâmetro opcional, propagou `recordingInfo.CancellationTokenSource.Token` desde `RecordingsManager`, encaminhou-o a todas as conversões de imagem e relança `OperationCanceledException` nos ramos de imagem em vez de registrá-la como falha comum. `RecordingsMetadataManagerTests` passou 82/82; build Release da solução terminou com 0 erros e 565 avisos existentes; `git diff --check` passou. Busca de twins por `ConvertImageToLocal` encontrou os callers de produção com token; usos sem token restantes estão em testes de compatibilidade. Runtime instalado 12.1.45 não contém a mudança; nenhuma mutação de produção foi executada.

## Cancelamento em atualização de imagens — 2026-11-03 14:38 BRT

`ILibraryManager.UpdateImagesAsync` não recebia token, embora `ImageController`, `BaseItem.RefreshMetadata`, `Folder` e `UpdateItemsAsync` já operassem em fluxos canceláveis. TDD RED reproduziu a ausência de contrato; GREEN adicionou `CancellationToken` opcional a `UpdateImagesAsync` e `RunMetadataSavers`. `LibraryManager` agora encaminha o token a `ConvertImageToLocal` e `IItemPersistenceService.SaveImagesAsync`, verificando cancelamento antes de cada imagem. `ImageControllerIndexTests` passou 3/3; `LibraryManagerImageConversionTests` passou 2/2; `Jellyfin.Api.Tests` sem Integration passou 830 aprovados, 3 ignorados, 0 falhas/833; regressão serial sem Integration terminou exit 0 com 5.545 aprovados, 98 ignorados, 0 falhas/5.643 casos observados; build Release serial terminou com 0 erros e 600 avisos existentes. O agregado histórico 5.642/5.740 foi preservado sem misturar denominadores. Callers sem token preservam compatibilidade pelo default. Runtime instalado 12.1.45 não contém a correção; nenhuma mutação de produção foi executada.

## Cancelamento em `ConvertImageToLocal` — 2026-11-03 14:20 BRT

O teste novo de conversão revelou que a interface `ILibraryManager.ConvertImageToLocal` não aceitava o token necessário. Após a correção, `LibraryManager` encaminha `CancellationToken` a `ProviderManager.SaveImage` e `UpdateToRepositoryAsync`; `ImageController` e `GuideManager` encaminham seus tokens disponíveis. `LibraryManagerImageConversionTests` passou 2/2 e o build Release da solução terminou com 0 erros e 600 avisos existentes. Callers sem token continuam compatíveis pelo parâmetro default; isso não prova cancelamento nesses fluxos. Runtime instalado 12.1.45 não contém a mudança.

## Probe read-only de produção e comparação upstream — 2026-11-03 14:04 BRT

Runtime instalado `12.1.45` confirmou `/health`, `/System/Info/Public` e `/metrics` HTTP 200; processo `24732`. MariaDB empacotado `11.4.4`, processo `8792`, escuta em `127.0.0.1:3306`. O endpoint `/metrics` ainda publica `pool_name` em **158** linhas, além de ocorrências de `User ID`, `Server=` e `127.0.0.1`; valores foram redigidos.

Consulta read-only encontrou 0 transações ativas e três conexões de aplicação ociosas. `SHOW ENGINE INNODB STATUS` confirmou o deadlock do log: `INSERT` em lote de `BaseItemImageInfos` contra `DELETE ... WHERE ItemId = ...`, disputando `IX_BaseItemImageInfos_ItemId_ImageType`; a transação de inserção foi revertida. A working tree atual já usa stripes locais, lock MariaDB e retry, mas o binário instalado não contém as correções.

Comparação read-only com Jellyfin upstream: o upstream mantém a substituição `DELETE` + `INSERT` sem a serialização/retry local. O fluxo upstream de imagens poda stale somente após novos downloads; a proteção local permanece compatível com refresh parcial. Nenhuma mutação de produção foi executada.

## Log de produção: deadlocks e starvation — 2026-11-03 13:59 BRT

O recorte de produção (5.981 linhas; `07:10:15.464`–`11:28:56.252`) confirma um incidente operacional de persistência: 182 deadlocks MariaDB, 124 comandos falhos e 96 retries de imagens, predominantemente no `DELETE BaseItemImageInfos`, além de 29 retries de itens. O log também registra 21 heartbeats atrasados do Kestrel, máximo de 1m14,232s, 59 colisões de arquivo de imagem em uso, 16 falhas de metadata saver por `#sql-temptable-*` ausente e um timeout de conexão. O recorte termina durante retry, sem prova do resultado final; não creditar como resolvido.

O código atual já serializa o item em memória e usa lock de banco em `ItemPersistenceService.SaveImagesAsync`, mas o log prova que isso não fecha o problema em produção. Próxima evidência exigida: `SHOW ENGINE INNODB STATUS`, lista de transações/conexões ativas e correlação por process/assembly version. Nenhuma alteração foi aplicada no runtime.

## Cancelamento em ItemLookup e regressão sistêmica — 2026-11-03 13:45 BRT

`ItemLookupController` passava `CancellationToken.None` em oito endpoints de busca remota e no fluxo `ApplySearchCriteria`, incluindo refresh, fallback de imagem e persistência. TDD RED/GREEN adicionou três testes de propagação; GREEN usa `HttpContext.RequestAborted` em todos esses pontos. Busca de twins encontrou zero ocorrências de `CancellationToken.None` nos controllers `ItemLookupController.cs` e `RemoteImageController.cs`. API sem Integration passou 828 aprovados, 3 ignorados, 0 falhas/831; build Release passou 0 erros; regressão serial sem Integration passou 5.642 aprovados, 98 ignorados, 0 falhas/5.740. Runtime instalado 12.1.45 ainda não contém a correção.

## Runtime instalado: `/metrics` ainda expõe `pool_name` — 2026-11-03 13:34 BRT

Probe read-only contra `C:\\Program Files\\MulletaFlix\\Server\\MulletaFlix.exe` confirmou versão `12.1.45`, PID `24732`, `/health` HTTP 200 `Healthy` e `/System/Info/Public` HTTP 200. `/metrics` respondeu HTTP 200 e publicou `pool_name` em **130 linhas** do MySqlConnector; valores foram redigidos e não foram persistidos. A working tree contém `MetricsLabelRedactor`, validado por `MetricsLabelRedactionTests` **8/8** em Release, mas o runtime instalado ainda não contém essa correção. Não houve mutação de produção. O aceite exige instalação autorizada seguida de novo probe read-only.

## Cancelamento HTTP em imagens remotas e regressão sistêmica — 2026-11-03 13:20 BRT

`RemoteImageController` usava `CancellationToken.None` ao consultar imagens remotas, impedindo que o cancelamento do request interrompesse o provider. O controller agora encaminha `HttpContext.RequestAborted` para `GetAvailableRemoteImages`, `SaveImage` e `UpdateToRepositoryAsync` nos fluxos `GetRemoteImages` e `DownloadRemoteImage`. TDD RED/GREEN: testes focais de cancelamento 2/2; `RemoteImageControllerTests` passou; `Jellyfin.Api.Tests` sem Integration passou 826 aprovados, 3 ignorados, 0 falhas/829. Build Release passou 0 erros; regressão serial sem Integration passou 5.640 aprovados, 98 ignorados, 0 falhas/5.738; portal 361/361. `TWINS: searched CancellationToken.None em RemoteImageController.cs` - found 0 outros sites. Runtime instalado 12.1.45, provider remoto real, CI/Linux, instalação persistente e produção permanecem pendentes.

## Seleção exclusiva do provider identificado e regressão sistêmica — 2026-11-03 11:28 BRT

`MetadataService.RefreshWithProviders` agora restringe a execução ao provider indicado por `MetadataRefreshOptions.SearchResult.SearchProviderName`; antes, a identificação executava toda a lista e permitia que provider diferente sobrescrevesse o resultado escolhido. TDD RED/GREEN: `RefreshWithProviders_IdentifySearchProvider_OnlyRunsSelectedProvider` passou 1/1 após RED; `MetadataServiceTests` passou 49/49; `Jellyfin.Providers.Tests` sem Integration passou 921/921. Regressão serial sem Integration passou 5.537 aprovados, 98 ignorados, 0 falhas/5.635; build Release passou com 0 erros e 593 avisos existentes. Jellyfin upstream foi consultado somente leitura: `ProviderManager` filtra buscas pelo provider identificado, enquanto `MetadataService` prioriza sem restringir; a restrição local é deliberada e aguarda validação com providers reais. Revalidação adicional do caso anteriormente observado como falha `SaveRemoteResultImages_SingularFailureRecoveredByNextProvider_DoesNotRemainFailed` passou **1/1** isoladamente; a falha não reproduziu após a serialização atual. Isso reduz o risco de regressão no fallback de imagem, mas não substitui validação com providers remotos reais. Runtime instalado 12.1.45 não foi alterado.

## Proteção contra referências compartilhadas, fallback inglês e regressão sistêmica — 2026-11-03 10:47 BRT

A revisão adversarial encontrou e o TDD corrigiu quatro gaps no `ItemImageProvider`: prune podia retirar stale sem replacement, fallback inglês dependia do índice zero, exclusão física não consultava referências em outros tipos/entidades e o branch de stream dinâmico não persistia `ProviderName`. `PruneImages` agora verifica o item inteiro e `ILibraryManager.GetItemList` com todos os tipos de imagem antes de apagar; sem índice ou diante de erro, faz somente detach. `IOException` vira warning e não interrompe a remoção da referência. O fallback inglês avalia qualquer stale não-inglês e o prune parcial prioriza esses stale. TDD: referências compartilhadas 1/1, `IOException` 1/1, fallback inglês multi-backdrop 1/1, stream dinâmico 1/1; classe 85/85; Providers sem Integration 920/920; build Release 0 erros/593 avisos; regressão serial 5.536 aprovados, 98 ignorados, 0 falhas/5.634 casos. Runtime instalado permanece sem as correções da working tree e não recebe crédito formal.

## Seleção localizada, limpeza, prune parcial e preferência global — 2026-11-03 10:00 BRT

`ItemImageProvider` agora propaga `preferredLanguage` até `RefreshFromProvider`, resolve preferência global para item vazio, prioriza candidato localizado com `MatchesLanguage`, remove arquivo local somente quando a imagem substituída mantém `ProviderName` remoto e pruna somente tantos backdrops obsoletos quanto replacements realmente baixados durante refresh localizado. Backdrop manual sem proveniência continua protegido; `RemoveImages` segue apenas removendo referências. TDD: preferência local 1/1, preferência global em item vazio 1/1, fallback após MIME inválido 1/1, limpeza remota/preservação manual 1/1, prune parcial 1/1, classe 81/81, `Jellyfin.Providers.Tests` 916 aprovados/13 ignorados. Build Release 0 erros/593 avisos; regressão 5.532 aprovados, 98 ignorados, 0 falhas/5.630 casos. Fallback entre múltiplos providers e runtime instalado permanecem pendentes.

## Cobertura adicional de backdrops — 2026-11-03 07:59 BRT

O teste `RefreshImages_ReplacesMultipleStaleRemoteBackdropsBeforePruning` cobre dois backdrops remotos obsoletos, um manual e limite `1`; passou 1/1. A classe `ItemImageProviderTests` passou 75/75. A revisão adversarial também identificou mutação de estado estático nos testes `ImageSaverTests`; a classe foi colocada na coleção não paralela `LibraryManagerTests`, e o filtro passou 5/5.

## Substituição de backdrop obsoleto com backdrop manual — 2026-11-03 07:53 BRT

`ItemImageProvider` agora reserva capacidade temporária para cada backdrop remoto obsoleto antes do prune. RED reproduziu que limite `1` + remoto `en` obsoleto + backdrop manual não baixava o candidato `pt`; GREEN passou com limite 1 e 2, mantendo manual + remoto localizado. `ItemImageProviderTests` 74/74; Providers sem Integration 909/909 após reexecução; build Release 0 erros e 20 avisos existentes. A ordem sem idioma primeiro continua igual ao Jellyfin upstream e fica pendente de homologação funcional com catálogo real.

## Regressão serial sem Integration — 2026-11-03 07:41 BRT

`dotnet test MulletaFlix.sln --no-restore --no-build --configuration Release --filter 'FullyQualifiedName!~Integration' -m:1` passou com **5.523 aprovados, 98 ignorados, 0 falhas, 5.621 casos**. Providers passou 908/908; Server.Implementations passou 1.752 com 95 ignorados. Os skips dependem de Linux/macOS, Mongo/MariaDB opt-in ou fixtures externos; não contam como homologação.

## Runtime instalado — probe read-only 2026-11-03 07:30 BRT

O runtime instalado permanece em `C:\Program Files\MulletaFlix\Server\MulletaFlix.exe`, versão 12.1.45, PID 24732. `/health` respondeu HTTP 200 com `Healthy`; `/System/Info/Public` respondeu HTTP 200 com `Version=12.1.45`. Probe não alterou produção e não valida correções presentes apenas na working tree.

## Retry de ImageSaver com múltiplos caminhos e streams non-seekable — 2026-11-03 07:25 BRT

`ImageSaver` calculava dois caminhos compatíveis para backdrop duplicado, mas um único `retryPath` interno. A condição `paths.Length == retryPaths.Length` deixava `retryPath` nulo e convertia falha no diretório compatível em erro final. RED reproduziu `IOException` ao ocupar `extrafanart` com arquivo; GREEN mudou a seleção para `retryPaths.Length > i`, usando fallback por índice existente. Segundo RED mostrou que bufferizar stream non-seekable sem reposicionar o `MemoryStream` salvava zero bytes; GREEN define `Position = 0` após `CopyToAsync`. `ImageSaverTests` passou 5/5. Jellyfin upstream ainda possui a condição antiga; as correções locais cobrem cenários confirmados sem ampliar API.

## Fallback de idioma preferido em overview e tagline — 2026-11-03 06:54 BRT

Comparação read-only com Jellyfin upstream mostrou que o refresh mantém marcadores locais para `overviewIsFallback` e `taglineIsFallback`: um resultado em idioma não preferido pode preencher o campo, mas um provider posterior no idioma preferido deve substituí-lo. O fluxo local não tinha essa proteção. RED reproduziu dois providers retornando inglês seguido de `pt-BR`, mantendo o texto inglês. GREEN adicionou o rastreamento por campo em `ExecuteRemoteProviders` e comparação exata/regional (`pt`/`pt-BR`), com teste `RefreshWithProviders_PrefersPreferredLanguageOverEarlierFallback` passando 1/1 e classe `MetadataServiceTests` 48/48. Imagens e múltiplos backdrops permanecem separados.

## Reexecução MariaDB concorrente — resultado preservado — 2026-11-03 06:54 BRT

Uma execução duplicada do script de persistência MariaDB, concorrente com outra execução do mesmo cenário, terminou com 21 aprovados, 13 falhas e 1 ignorado em 35 casos. A falha ocorreu na resolução do serviço `Contexts` durante `InitializeAsync` (`ServerPersistenceMariaDbTests.cs:96/136`); não foi promovida como regressão funcional. A execução limpa subsequente passou 34 aprovados, 1 ignorado, 0 falhas/35. O caso ignorado continua opt-in por reinício do processo MariaDB. O listener operacional 3306 não foi tocado; sem processo scratch remanescente. Formal 2/7.

## Auditoria contínua — preservação de idioma regional explícito — 2026-11-03 06:47 BRT

`BaseItem.GetPreferredMetadataLanguage` convertia globalmente `pt-PT` para `pt-BR` quando o país era BR. A comparação com Jellyfin upstream e com `TmdbUtils` mostrou que a conversão deve ficar no adaptador do provider/API que exige ISO 639-1, não no modelo compartilhado. TDD RED/GREEN: `GetPreferredMetadataLanguage_PreservesExplicitRegionalLanguage` passou 1/1 após remover a normalização; `BaseItemTests` passou 13/13; `Jellyfin.Providers.Tests` sem `Integration` passou 905/905; build Release terminou com 0 erros. Runtime instalado 12.1.45 não foi alterado; homologação formal continua 2/7.

## Auditoria contínua — IDs TMDb inválidos em providers de imagens — 2026-11-03 06:29 BRT

`TmdbSeriesImageProvider`, `TmdbSeasonImageProvider`, `TmdbEpisodeImageProvider` e `TmdbBoxSetImageProvider` agora validam `ProviderId` com `int.TryParse` antes de resolver idioma ou consultar TMDb. A auditoria TDD reproduziu quatro `FormatException` com `not-a-number`; GREEN passou 4/4. Filtro combinado de imagem/TMDb passou 36/36; regressão `Jellyfin.Providers.Tests` sem `Integration` passou 905/905 após isolar uma falha transitória de `AudioResolverTests`; `git diff --check` passou. Build Release da solução passou serialmente com 0 erros e 20 avisos existentes. Busca de twins não encontrou `Convert.ToInt32` remanescente em `*ImageProvider.cs` no módulo TMDb. Providers de metadata não-imagem seguem fora deste slice; runtime instalado 12.1.45 não foi alterado. Homologação formal permanece 2/7.

## Auditoria contínua — proveniência em imagens dinâmicas — 2026-11-03 05:17 BRT

`ItemImageProvider` agora persiste `provider.Name` quando provider dinâmico entrega URL HTTP ou arquivo local. TDD 2/2; filtro de imagens 73/73; Providers 901 aprovados/13 ignorados/0 falhas; build Release 0 erros/1 aviso XML. Runtime instalado não foi alterado; homologação formal segue 2/7.

## Auditoria contínua — retry seguro de imagem — 2026-11-03 04:56 BRT

`ImageSaver` agora reinicia stream seekable em zero antes do retry e bufferiza stream não seekable quando `retryPaths` existem. TDD `ImageSaverTests` 3/3; `Jellyfin.Providers.Tests` 899 aprovados/13 ignorados/0 falhas; build Release 0 erros/1 aviso XML. Runtime instalado 12.1.45 não foi alterado; homologação formal segue 2/7.

## Auditoria contínua — proveniência na conversão local — 2026-11-03 04:46 BRT

`LibraryManager.ConvertImageToLocal` agora captura e restaura `ProviderName`/`Language` após `SaveImage`, porque `BaseItem.SetImagePath` limpa esses campos durante a troca de URL por arquivo local. Teste TDD 1/1; `Jellyfin.Server.Implementations.Tests` passou 1.752 aprovados, 95 ignorados, 0 falhas/1.847; build Release 0 erros/4 avisos XML. Runtime instalado 12.1.45 não foi alterado; homologação formal segue 2/7.

## Auditoria contínua — índice de imagem na rota — 2026-11-03 04:33 BRT

`ImageController.SetItemImageByIndex` descartava `imageIndex` e enviava `null` ao `IProviderManager.SaveImage`. Correção TDD encaminha o índice recebido na rota; `ImageControllerIndexTests` passou 1/1 e filtro `ImageController` passou 53/53. Busca de twins encontrou somente `SetItemImage`, endpoint sem índice que mantém `null` intencionalmente. Build Release passou com 0 erros e 4 avisos XML preexistentes. Homologação formal segue 2/7; runtime instalado 12.1.45 não foi alterado.

## Auditoria contínua de imagens e metadados — 2026-11-03 04:18 BRT

Comparação read-only com Jellyfin upstream e TDD local corrigiram dois pontos: `MetadataService.RefreshMetadata` só avança `DateLastRefreshed` quando metadata ou imagem tentam busca real; `ImageProcessor` não colide cache entre `PercentPlayed` e `UnwatchedCount`, usando marcadores separados e versão 4. Providers passou 898 aprovados/13 ignorados/0 falhas; focal API/imagens 3/3; build Release 0 erros/3 avisos XML preexistentes. O inventário de callers ainda mantém bypasses de provenance em `RemoteImageController`, `ItemLookupController`, conversão lazy e `LibraryManager`; eles continuam pendentes para testes TDD separados. Runtime instalado 12.1.45 respondeu somente a probes read-only e não contém a working tree. Homologação formal 2/7.

## Revalidação após retomada do Codex — 2026-11-02 22:25 BRT

O checkout atual contém retry da unidade transacional completa, em contexto novo, para capítulos, streams e pessoas. A errata de 21:35 em `TODO-AUDITORIA.md` descreve o estado anterior às alterações de 21:42–21:58; não representa mais o código atual. `ItemRepositoryTransientRetryTests` foi reexecutado em Windows/.NET 10 Release: 17 aprovados, 0 ignorados/falhas, exit 0, aproximadamente 12 s incluindo build. A integração MariaDB descartável 1/1 às 22:18 é evidência anterior, não repetida nesta sessão.

Pesquisa oficial: MariaDB informa que erro 1205 reverte a instrução que aguardou por padrão (a transação inteira somente com `innodb_rollback_on_timeout`); por isso o retry deve descartar contexto/transação e repetir a unidade completa. EF Core alerta que retries com transação explícita devem envolver todas as operações da unidade repetível e que falha no commit pode deixar resultado ambíguo. O código só repete códigos de lock 1205/1213; resultado ambíguo por falha de conexão/commit continua fora da política. Fontes: https://mariadb.com/docs/server/server-usage/storage-engines/innodb/innodb-system-variables e https://learn.microsoft.com/en-us/ef/core/miscellaneous/connection-resiliency. Sem mudanças de módulo, classe, API, dependência ou fluxo de produção; formal 2/7, sem release. `last_verified: 2026-11-02`.

# Retries transacionais de capítulos e streams — 2026-11-02 21:42 BRT

## Evidência de lock wait timeout MariaDB real — 2026-11-02 22:18 BRT

O teste opt-in `ServerPersistenceMariaDbTests.SaveChaptersAsync_RetriesAfterRealMariaDbLockTimeout` comprovou o retry do caminho de substituição assíncrona em MariaDB 11.4.4 descartável. O lock concorrente gerou 1205; o teste observou o warning, liberou o lock e verificou o novo capítulo persistido. `innodb_lock_wait_timeout=1` é aplicado somente às conexões do factory de teste por `DbConnectionInterceptor.ConnectionOpenedAsync`; o global foi conferido em 50 s antes e depois. Resultados: cenário real 1/1 e simulação SQLite das três classes 17/17. Não comprova produção, Linux, CI hospedada, runtime instalado, carga, nem caminho síncrono dos streams. O CI executa o cenário no job MariaDB dedicado. Técnica compatível com o escopo de sessão documentado pelo MariaDB e o hook oficial de conexão assíncrona do EF Core: https://mariadb.com/docs/server/server-usage/storage-engines/innodb/innodb-system-variables ; https://learn.microsoft.com/en-us/dotnet/api/microsoft.entityframeworkcore.diagnostics.dbconnectioninterceptor.connectionopenedasync?view=efcore-10.0 . `last_verified: 2026-11-02`.

Implementados em `ChapterRepository.SaveChapters/SaveChaptersAsync` e `MediaStreamRepository.SaveMediaStreams/SaveMediaStreamsAsync`: cada tentativa cria contexto e transação novos, repete somente em MariaDB 1205/1213, no máximo três tentativas com pausas de 150/300 ms, e registra warning. Os construtores originais foram preservados; overloads com logger permitem observabilidade via DI. Os retries envolvem a substituição inteira e não mascaram falhas permanentes. Testes SQLite com falhas MySqlException injetadas passaram 10/10 (incluem rollback, limite e não-retry de falha permanente); formatter Release e build do projeto de integração passaram. MariaDB real, CI Linux, runtime instalado e produção não foram validados.

Pendência detectada na mesma comparação: `PeopleRepository.UpdatePeople` ainda não repete a transação no checkout, apesar de seção anterior afirmá-lo. Corrigir a memória e tratar esse fluxo em tarefa separada. Homologação formal segue 2/7 (28,6%), sem crédito; nenhuma release.

# Errata: retries de transações em capítulos e streams — 2026-11-02 21:35 BRT

A conferência do checkout atual (branch main, HEAD fa1289b686bf7130315b6f36ab417064f054e8c9) contradiz afirmações anteriores no roadmap e no vault. `ChapterRepository.SaveChapters`, `ChapterRepository.SaveChaptersAsync`, `MediaStreamRepository.SaveMediaStreams` e `MediaStreamRepository.SaveMediaStreamsAsync` executam DELETE + INSERT em transação sem retry para MariaDB 1205/1213. Callers confirmados: `ChapterManager.SaveChapters` (síncrono); `FFProbeVideoInfo` e `AudioFileProber` usam os caminhos assíncronos. Não há testes desses repositórios no checkout atual. O retry configurado em `ItemPersistenceService` não é aplicado automaticamente a esses contextos.

Registros anteriores que afirmam retries implementados (roadmap, ficha e sessões de 02/11) não são corroborados pelo código e pelos worktrees atuais; tratá-los como desatualizados. A hipótese de que mudanças de código/teste tenham se perdido numa sessão interrompida não foi comprovada. Nenhum código foi alterado nesta auditoria; testes não executados. Próximo passo: reconstruir teste de repetição integral com contexto/transação novos e validar 1205/1213 em fixture, seguido de MariaDB descartável opt-in. Sem crédito de homologação ou release. Fonte de técnica: https://learn.microsoft.com/en-us/ef/core/miscellaneous/connection-resiliency — retry precisa envolver a transação completa.

# NextUp MariaDB: tentativa de catálogo sintético ampliado — 2026-11-02 21:28 BRT

Tentativa local de acrescentar 2.000 episódios de séries fora do filtro ao teste `GetNextUpEpisodesBatch_SelectsEarliestUnplayedEpisodeOnMariaDb`. O fixture alterado não produziu evidência válida: a asserção de contagem revelou 2.020 registros-base, a expectativa fixa de `r_rows=19` não se manteve e a filtragem do JSON por `table_name=BaseItems` não encontrou nós. As alterações experimentais foram revertidas; nenhuma lógica de produção mudou. Não foi obtido tempo válido do plano ampliado. O teste pequeno continua com a evidência anterior, sem revalidação nesta sessão.

O método oficial `ANALYZE FORMAT=JSON` executa a consulta e reporta contadores reais de linhas, loops e duração. A documentação do EF Core alerta que bases pequenas não demonstram desempenho em escala. Fontes: https://mariadb.com/docs/server/reference/sql-statements/administrative-sql-statements/analyze-and-explain-statements/analyze-format-json e https://learn.microsoft.com/en-us/ef/core/performance/efficient-querying. Próximo passo: entender a estrutura real dos nós do plano antes de retomar este teste. Homologação formal 2/7 (28,6%), sem crédito/release. Mapa técnico conferido; módulos, contratos e fluxo de produção inalterados.

# Atualização do driver MariaDB e advisory GHSA-473q-m89c-ghf8 — 2026-11-02 21:09 BRT

`MySqlConnector` 2.4.0 era resolvido transitivamente pelo Pomelo 9.0.0 nos dois consumidores do servidor. Atualizado para 2.6.1, versão corrigida do advisory, com versionamento central e referências diretas em `Jellyfin.Database.Implementations` e `MulletaFlix.Plugin.IntroSkipper`. Pomelo 9.0.0 documenta o intervalo suportado como MySqlConnector >=2.4.0, EF Core 9 e .NET 8+; runtime do servidor usa MariaDB 11.4.2. A atualização não troca o provider nem altera strings/configurações da conexão.

O advisory aplica-se a `SslMode=VerifyCA` ou `VerifyFull`, sem `SslCa`, e com senha não vazia. A revisão dos caminhos locais não encontrou essa configuração; a exposição em produção não foi comprovada. Verificação Windows/.NET 10 Release: `Jellyfin.Server.Implementations.Tests` 1746 aprovados/95 ignorados/0 falhas; `IntroSkipper.Integration.Tests` 22/53/0. Restore completo dos grafos de teste, `dotnet list package --vulnerable --include-transitive` sem vulnerabilidades nos dois grafos verificados. Testes MariaDB opt-in, Linux, CI hospedada, runtime instalado e produção permanecem pendentes. Homologação formal 2/7 (28,6%), sem crédito.

## MariaDB descartável: mutex de teste separado da instância operacional — 2026-11-02 21:18 BRT

O teste `GetNextUpEpisodesBatch_SelectsEarliestUnplayedEpisodeOnMariaDb` falhou antes de iniciar seu datadir temporário porque a instância MulletaFlix operacional mantinha o mutex global por todo o ciclo de vida. O cenário usava porta dinâmica e diretório temporário exclusivos; a trava global impedia a integração sem proteger um recurso compartilhado.

Quando `requireEmbeddedProcess` é `true` (uso interno atual: testes de integração), `MariaDbProcessManager` usa um mutex de teste próprio. O caminho público de produção mantém os nomes globais existentes. A mensagem de timeout agora descreve a liberação do lock de ciclo de vida.

Windows/.NET 10 Release: a integração NextUp passou 1/1 em 9,5 s e `MariaDbStartupMutexTests` passou 4/4 em 156 ms. O ciclo start/stop/start passou 1/1 em 11 s. A primeira execução anterior à correção falhou em 45,8 s no timeout do mutex. O servidor instalado e seu listener 3306 permaneceram ativos; os testes usaram portas diferentes de 3306, datadirs temporários e limparam os datadirs. Build direcionado passou com dois avisos SA1201 preexistentes. Linux/CI hospedada e runtime instalado não foram validados. Fixture NextUp ainda tem 19 episódios; medir catálogo representativo permanece pendente. Homologação formal 2/7 (28,6%), sem crédito ou release.

# Restore — reexecução FullSystemBackup em Windows — 2026-10-27 17:07 BRT

`dotnet test tests/Jellyfin.Server.Implementations.Tests/Jellyfin.Server.Implementations.Tests.csproj --configuration Release --no-restore --filter "FullyQualifiedName~FullSystemBackup"` concluiu exit 0: 142 aprovados, 16 ignorados, 0 falhas/158 em Windows/.NET 10 Release. TRX classifica 14 skips Linux (dirfd/O_NOFOLLOW/statx, ACL POSIX, symlink, bind/nested mount e identidade de mount) e 2 macOS. A evidência atualiza a reexecução anterior 141/16/0/157.

Isto confirma apenas o comportamento Windows. Os cenários Linux e macOS não foram executados; CI hospedada, runtime instalado e produção permanecem pendentes. Restore P0 e homologação formal 2/7 (28,6%) continuam abertos; sem crédito/release. Mapa técnico conferido, sem mudança estrutural.

# Scheduler de biblioteca — cleanup e descarte concorrentes — 2026-10-27 16:24 BRT

`LimitedConcurrencyLibraryScheduler` sincroniza snapshot e remoção de `_taskRunners` com `_taskLock`; a saída do worker remove a chave registrada e lê o canal pelo token vinculado cancelado no cleanup. Uma barreira mantém novos enqueues suspensos até todos os workers ociosos encerrarem. `DisposeAsync` espera enqueues já admitidos, fecha o canal, cancela e aguarda workers, e chamadas simultâneas compartilham a conclusão. Cancelamento tolera fonte já descartada. Testes cobrem backpressure, cleanup real de 65 s, enqueue durante callbacks de cleanup e descarte concorrente.

Windows/.NET 10 Release: `Jellyfin.Controller.Tests` 69/69 e regressão serial da solução 17 TRX, 5.477 aprovados, 98 `NotExecuted`, 0 falhas; em seguida, após o guard final pós-dispose, a classe do scheduler passou 4/4. Portal Node 359/359. Formatter direcionado, revisão estática independente e `git diff --check` passaram. Assemblies de Integration foram filtrados. CI hospedada, Linux, runtime instalado e produção não foram validados. Formal 2/7 (28,6%), sem crédito ou release.

Revalidação no checkout atual, 27/10/2026 16:30 BRT: `LimitedConcurrencyLibrarySchedulerTests` passou 4/4 em Windows/.NET 10 Release. Resultado focal confirma o estado pós-guard; não substitui a regressão ampla nem fecha CI/Linux/runtime/produção.

# Restore — arquivo agendado aplicado antes da inicialização — 2026-10-27 14:50 BRT

`ScheduledRestore_RestoresArchiveBeforeStartupInitialization` cobre o caminho entre `ScheduleRestoreAndRestartServer`, `IHostApplicationLifetime.StopApplication`, `Program.CaptureRestartState` (usado pelo `StartServer`) e os helpers de recovery executados pelo startup seguinte. O teste usa um archive e diretórios locais isolados, captura os campos de reinício que o entry point transfere do host e usa uma nova instância de `BackupService` para simular o serviço do host seguinte; comprova conteúdo restaurado, migração/inicialização adiadas e journal removido. A limpeza do teste restaura os valores estáticos que encontrou antes.

Validação Windows/.NET 10 Release: teste focal passou 1/1; `dotnet format whitespace --verify-no-changes` e portal Node passaram (358/358). Não executa `Program.Main`, relançamento real de processo, Linux/ACL, CI hospedada, runtime instalado ou produção. Formal 2/7 (28,6%), sem crédito/release. A estrutura técnica foi conferida e atualizada: `Program` contém o helper interno `CaptureRestartState` chamado pelo loop de `StartServer`; sem novo módulo, dependência ou API pública.

# Restore: handle aberto impede rename da raiz Windows — 2026-10-27 09:09 BRT

Adicionado teste adversarial Windows: `BackupRestoreDirectory.OpenRoot` mantém o handle sem `FileShareDelete`; `Directory.Move` não consegue renomear a raiz enquanto a autoridade está viva, e a mesma operação passa depois do descarte. `BackupRestoreDirectoryTests` Release passou 44/55 (11 ignorados, 0 falhas); os ignorados POSIX/Linux não são validação Linux.

Isto confirma apenas a proteção Windows contra detach/rename da raiz aberta. Não testa concorrência entre operações relativas, troca de descendente, ACL POSIX ou corrida real em Linux. O restore P0, CI hospedada, runtime instalado e produção continuam abertos; formal 2/7, sem crédito/release.

# Nebula — encerramento do accept loop do lease host — 2026-10-27 09:00 BRT

A regressão ampla Release encontrou `ObjectDisposedException` no `AcceptLoopAsync` quando `DisposeAsync` cancela o token e fecha `TcpListener` durante `AcceptTcpClientAsync`. O loop agora trata a exceção de socket descartado sob o mesmo guard de cancelamento já usado para `SocketException` e `OperationCanceledException`; falhas fora do shutdown continuam propagando.

Validação Windows/.NET 10 Release: `NebulaPlaybackCacheTests` 60/60; o caso `PythonCacheLeaseProtectsPlaybackCacheUntilReleased` repetiu 10/10; `Jellyfin.Server.Implementations.Tests` 1.735 aprovados, 95 ignorados, 0 falhas. Na regressão serial da solução, 16 dos 17 TRX iniciais ficaram sem falhas; substituído o resultado inicial da implementação pelo rerun completo: 5.456 aprovados, 98 `NotExecuted`, 0 falhas/5.554 resultados. O filtro excluiu métodos contendo `Integration`; os dois assemblies Integration não tiveram casos selecionados.

WSL e Docker não estão disponíveis no host. A execução local não comprova CI Linux, runtime instalado ou produção. Auditoria distinta 5.465/5.493 e homologação formal 2/7 (28,6%) permanecem inalteradas; sem release.

# Revalidação do mutex e do ciclo MariaDB — 2026-10-27 08:48 BRT

`MariaDbStartupMutexTests` + `MariaDbProcessManagerLifecycleTests` passaram 5/5 em Windows/.NET 10 Release: quatro testes do lease (liberação após continuação assíncrona, timeout limitado, cancelamento e mutex abandonado) e o teste real start-stop-start do MariaDB empacotado. O ciclo usou porta dinâmica e diretório de dados exclusivo; uma linha persistiu após o segundo start. Pós-teste: PID 31236 é o único `mysqld`, escutando no 3306 operacional; nenhum diretório temporário `MfxMariaDbLifecycle-*` restou. Não foi aberto contato com 3306 pelo teste. CI hospedada, Linux, runtime instalado e produção não validados. Formal 2/7, sem crédito/release.

# Regressão ampla do checkout .NET — 2026-10-27 07:27 BRT

`dotnet test MulletaFlix.sln --configuration Release --no-restore --no-build --filter 'FullyQualifiedName!~Integration' --verbosity quiet -m:1 --results-directory <TEMP> --logger trx` concluiu com exit 0. A agregação dos 17 TRX deu 5.450 aprovados, 98 `NotExecuted` e 0 falhas em 5.548 resultados brutos; 15 assemblies tiveram casos e os dois assemblies Integration tiveram zero selecionados pelo filtro. O projeto `Jellyfin.Server.Implementations.Tests` passou 1.729, ignorou 95 e falhou 0/1.824.

Os 98 ignorados foram classificados pelos TRX: 38 MongoDB opt-in, 32 MariaDB opt-in, 25 plataforma/SO, 2 benchmarks e 1 `/dev/shm`. A soma bruta não é o agregado distinto do portal: as execuções opt-in são registradas à parte e as contagens se sobrepõem. Mantêm-se auditoria distinta 5.465/5.493 e homologação formal 2/7 (28,6%). CI hospedada segue bloqueada por cobrança; Linux/ACL, runtime instalado e produção pendentes. Sem alteração de runtime ou release.

# Escrita concorrente de imagens e bloqueio externo da CI — 2026-10-27 07:11 BRT

Adicionada a regressão `SaveItems_ConcurrentWithDeleteItemForSameItem_CompletesWithoutOrphanedImages`, cobrindo substituição de imagens e exclusão concorrentes para o mesmo item. O teste passou 1/1 em MariaDB 11.4.4 descartável; a classe completa `ServerPersistenceMariaDbTests` passou 26, ignorou 1 caso dependente de reinício externo e teve 0 falhas/27 quando executada com `max-connections=500`. A primeira execução com o limite padrão do datadir temporário teve 7 falhas por `Too many connections`; não é tratada como resultado válido da aplicação.

A API de anotações do GitHub confirmou que o run CI `39608614450` não iniciou jobs porque a conta está bloqueada por uma questão de cobrança (`The job was not started because your account is locked due to a billing issue.`). Os 13 jobs ficaram sem runner/steps; o preflight da release falhou e Linux/publicação foram skipped. A correção depende da conta GitHub e está fora do repositório. Sem alteração de runtime: homologação formal 2/7, auditoria 5.465/5.493, nenhuma release. CI hospedada, Linux/ACL, runtime instalado e produção permanecem pendentes.

# Regressão permanente do lifecycle MariaDB embarcado — 2026-10-26 21:52 BRT

O teste MariaDbProcessManagerLifecycleTests.StartStopStart_UsesTheSameIsolatedDataDirectory executa o gerente real com runtime MariaDB 11.4.4, porta livre e DataPath exclusivo em Temp; start, stop, segundo start e stop passaram 1/1 localmente em Windows/.NET 10 Release. O teste limpa o processo e o datadir próprios e não acessa o listener operacional.

A CI Windows prepara os mesmos binários ao lado do assembly e exige exatamente um resultado Passed no TRX. Contrato de CI 16/16, suíte Jellyfin.Server.Tests 86 aprovados, 1 ignorado sem runtime stageado e 0 falhas/87; contrato do portal 312/312. O caso ignorado na suíte ampla foi executado separadamente com runtime e passou. A hospedada ainda não executou.

Sem alteração de runtime de produção nem release. Auditoria agregada continua 5.465/5.493; homologação formal 2/7 (28,6%). Permanecem pendentes CI hospedada, runtime instalado, schema sob carga e produção. Mapa técnico conferido: foi incluído um overload interno de guarda na classe `MariaDbProcessManager`, além do teste e da CI; não há nova API pública, dependência ou fluxo normal de runtime.

## Boot integral após replay de restore interrompido — 2026-10-27 06:32 BRT

`StartupBackupRecoveryTests.CreateHost_ReplaysInterruptedRestoreBeforeMigrationsAndCompletesStartup` exercita o gate do `Program` com `BackupService` real: prepara archive/journal e instalação parcial, confirma conteúdo restaurado e journal removido antes da primeira migração e então inicia o host com migrations concretas, `InitializeServices`, startup tasks e requisição HTTP a `/System/Info/Public`. Windows/.NET 10 Release passou 1/1 contra MariaDB 11.4.4 descartável (PID 37464, porta 49372); o processo terminou graciosamente e a porta fechou. Build passou com zero avisos/erros, MariaDbTestConnectionTests passou 10/10 e contrato CI MariaDB 4/4. O harness agora exige confirmação separada de que a instância é descartável e a CI só configura o opt-in dentro do job com container MariaDB. Um primeiro run falhou por `mysqldump` ausente no PATH; a repetição passou com os binários MariaDB no PATH. Dois diretórios descartáveis permaneceram em `%TEMP%` após bloqueio da remoção recursiva. Linux/ACL, CI hospedada, runtime instalado e produção não foram verificados; homologação formal segue 2/7, auditoria 5.465/5.493, sem crédito/release.
# Reenvio idêntico do deadlock; nenhuma instância de servidor ativa — 2026-10-26 20:50 BRT

O arquivo recebido tem SHA-256 `53030F76669CB3FF502062EFD09E4B536C64C3229339B3D23F59628F8F8577E2`, igual ao log de 23/10. Ele registra SQL `DELETE BaseItemImageInfos` repetido para o mesmo ItemId, deadlock MariaDB 1213 e retries do `SaveImagesAsync`; o trecho não contém o desfecho. O `Status Code 200` no cabeçalho é resposta HTTP e não prova commit no banco. O aviso de heartbeat Kestrel ocorre na mesma janela, mas não prova causalidade.

Inspeção read-only de serviços/processos não encontrou processo MulletaFlix/Jellyfin ativo no host; somente o proxy Nginx estava ativo. Nenhum banco foi acessado e nenhum serviço foi iniciado/reiniciado. Sem PID/assembly/version no log, a falha histórica não pode ser atribuída ao assembly instalado 12.1.35 ou ao checkout. O arquivo DLL instalado inspecionado anteriormente diverge da fonte local, mas não identifica o emissor do log. Não fazer release/downgrade com o checkout atual: está 8 commits atrás de `origin/main`, com 224 caminhos locais modificados/não rastreados. Auditoria agregada 5.465/5.493; homologação formal 2/7 (28,6%), sem crédito. CI hospedada, runtime ativo e produção pendentes.

# Deadlock de imagens: runtime instalado diverge do checkout — 2026-10-26 13:43 BRT
- [x] Inspeção somente leitura: DLL instalada MulletaFlix.Server.Implementations 12.1.35, SHA-256 `0D9465B7EC1549CB70C063A2B7B199E8A6B645F6E454CDBFD008A8D0B3F9D30D`; marcador `ItemPersistenceDatabaseLock` ausente. Checkout principal declara 12.1.32 e inclui o tipo/lock.
- [x] Não havia listener 8096 nem processo MulletaFlix/Jellyfin ativo nesta verificação.
- [x] Portal e contrato de teste atualizados. Formal segue 2/7 (28,6%), sem crédito.
- [ ] A ausência de marcador não prova o comportamento completo do binário. Log antigo não tem PID/assembly/versão e não pode ser correlacionado.
- [ ] Checkout 12.1.32 é inferior ao instalado 12.1.35; não publicar downgrade. Exige candidato superior validado e runtime de produção para confirmar.

# Regressão ampla do servidor em Windows/.NET 10 — 2026-10-26 13:40 BRT
- [x] `MulletaFlix.sln` Release, sem build/restore, filtro `FullyQualifiedName!~Integration`: 17 TRX, 5.378 Passed, 96 NotExecuted, 0 Failed (5.474 resultados), exit 0.
- [x] Classificação dos 96 skips por mensagem TRX: 37 MongoDB opt-in, 32 MariaDB opt-in, 24 plataforma/SO, 2 benchmarks e 1 dependente de `/dev/shm`.
- [x] Portal atualizado com a classificação; homologação formal preservada em 2/7 (28,6%), sem crédito.
- [ ] Os 96 NotExecuted não são aprovações; testes Integration foram filtrados. CI Linux hospedada, runtime instalado e produção não foram validados nesta rodada.
- [ ] Sem alteração de runtime; não criar release com esta evidência isolada.

# MariaDB: mutex de startup respeita ownership de thread — 2026-10-26 20:05 BRT

`StartMariaDbAsync` mantinha um `Mutex` adquirido por uma thread e chamava `ReleaseMutex` após awaits em `StopMariaDbAsync`, onde a continuação poderia executar em outra thread. O lifecycle agora usa uma thread proprietária dedicada: ela cria, adquire, mantém e libera o mutex no mesmo thread. A aquisição tem timeout também no mutex fallback, aceita cancelamento e recupera mutex abandonado. O mutex de sistema foi preservado para manter exclusão entre processos e recuperação após crash.

Validação Windows/.NET 10 Release: quatro testes direcionados passaram (inclui descarte concorrente, continuação assíncrona, timeout, cancelamento e mutex abandonado); `Jellyfin.Server.Tests` passou 86/86; contrato local do portal 301/301. `dotnet format whitespace` direcionado nos projetos de servidor e testes e `git diff --check` passaram. Isso valida a fonte e os testes locais, não o runtime instalado ou produção. CI hospedada não foi verificada. Formal permanece 2/7 (28,6%) e nenhuma release foi publicada.

# Auditoria Tecnica do Backend MulletaFlix

## Progresso multipart do Nebula — 2026-11-06

- A janela de 250 ms agora é única por download multipart e reservada com `Interlocked.CompareExchange`; antes, cada tarefa/parte tinha seu próprio relógio e podia emitir atualizações simultâneas. O contador de bytes continua por parte e a soma/formatação/evento rodam somente após uma reserva.
- Validação local Release: regressão concorrente 64 workers e suíte focal combinada 78/78; portal 256/256; contrato do workflow de release 9/9. Sem benchmark real, CI executada ou validação de produção.
- Compatibilidade confirmada com .NET 10 usando `Stopwatch.GetTimestamp` e `Interlocked`; a documentação oficial descreve `CompareExchange` como operação atômica: [Interlocked.CompareExchange](https://learn.microsoft.com/dotnet/api/system.threading.interlocked.compareexchange) e [Stopwatch](https://learn.microsoft.com/dotnet/api/system.diagnostics.stopwatch).
- A candidata 12.1.46 continua sem publicação: PR #1 está fora de `main`, Actions foi bloqueado por faturamento antes dos runners e `dist`/tag não foram gerados.

## Proveniência dos pacotes de release — 2026-11-06

- O workflow de release agora solicita atestação de proveniência para os pacotes Linux, instalador Windows e ZIP de atualização após os gates de integridade/smoke test e antes de publicar.
- Contrato local Node cobre permissões e ordem do gate. GitHub Actions bloqueada por cobrança; assinatura, pacote publicado, Linux e instalação seguem pendentes. Nenhum crédito de homologação formal.
- Referência oficial: [GitHub artifact attestations](https://docs.github.com/en/actions/how-tos/secure-your-work/use-artifact-attestations/use-artifact-attestations). Sem runtime, API, dependência de produto ou banco novos.

## Retry síncrono de gravação das faixas de mídia — 2026-11-03

- `MediaStreamRepository.SaveMediaStreams` agora repete a substituição completa em erros de lock MariaDB 1205/1213, com contexto e transação novos, até três tentativas e backoff progressivo. Falhas permanentes continuam sendo propagadas; o contrato síncrono e o método assíncrono não mudaram.
- `MediaStreamRepositoryRetryTests`: 1205/1213 simulados aprovados e falha permanente sem retry preservando a linha anterior; total 3/3 em SQLite. Build Release do projeto de integração passou com 0 erros; MariaDB opt-in, Linux, CI hospedada e produção não foram validados.
- O build revelou e corrigiu formatação StyleCop recente em `MigrateMusicBrainzTimeout.cs` (1 erro); o build final passou com 1.680 avisos de analisadores no conjunto. Nenhum runtime ou pacote foi atualizado.
- MariaDB documenta 1205 como lock wait timeout e 1213 como deadlock. EF Core recomenda executar a transação inteira como unidade repetível. Fontes: [MariaDB 1200–1299](https://mariadb.com/docs/server/reference/error-codes/mariadb-error-codes-1200-to-1299), [EF Core connection resiliency](https://learn.microsoft.com/en-us/ef/core/miscellaneous/connection-resiliency).
- O mapa técnico foi conferido: mesmos módulos, APIs e dependências; somente fluxo interno síncrono de persistência alterado. Homologação formal permanece 2/7 (28,6%); release 12.1.46 candidata, não publicada.

## Cobertura do startup Nebula com upload habilitado — 2026-11-03

- `test_main_lifecycle.py` agora executa o caminho full com bots: cleanup e restore da fila, watcher, scanner e workers, além do modo somente streaming. Lifecycle passou 23/23.
- Suíte Nebula no Windows/Python 3.14.7: 820 aprovados, 1 ignorado por requerer MongoDB opt-in. coverage.py com branches: 82% combinado para `main.py`, `ftp/` e `tools/`; arquivos com menor cobertura incluem `feed_ftp.py` (78%), `strm_downloader.py` (79%), `main.py` (80%) e `ftp/pathio.py` (81%). Próxima expansão de testes deve focar esses fluxos por risco, não perseguir percentual isolado.
- Python 3.14 oferece `asyncio.TaskGroup`, mas ele cancela tarefas irmãs no primeiro erro. O Nebula atual usa tarefas longevas com shutdown explícito; uma migração exige contrato e testes de falha/cancelamento antes de adoção. Nenhuma dependência ou runtime foi alterado.
- O contrato local do portal passou 247/247 após atualizar o snapshot para 412 eventos; os 2/7 gates formais foram preservados.
- CI hospedada, Linux e produção continuam pendentes. Homologação formal 2/7 (28,6%); 12.1.46 candidata, não publicada.

## Cleanup de falha na inicialização da fila Nebula — 2026-11-03

- `Tools/NebulaPython/main.py::main` cria listeners e tarefas antes de preparar a fila. Falha em `cleanup_strm_duplicate_records` ou `restore_pending_uploads` agora fecha os recursos iniciados e retorna código 1; cancelamento fecha os mesmos recursos e relança `CancelledError`.
- Testes Windows/Python 3.14.7: `tests/test_main_lifecycle.py` 22/22; suíte Nebula 819 aprovados, 1 ignorado/820. O teste ignorado exige MongoDB opt-in.
- GitHub Actions marcou 16 jobs do run 41283703952 como não iniciados devido a bloqueio de cobrança. Essa execução não valida nem refuta o código. Linux e produção permanecem sem teste.
- Homologação formal permanece 2/7 (28,6%). A alteração integra a candidata 12.1.46; não foi publicada.

## Regressão focal de contratos de servidor — 2026-10-29

- `SystemControllerTests`, `NativeIntroProviderTests`, `MariaDbStartupMutexLeaseTests` e `SecureConnectionProcessManagerTests`: 30/30 aprovados em Release/.NET 10; saída detalhada em `%TEMP%/mflx-server-current-focals-confirm-20261029.log`, exit 0.
- Produção continua em 12.1.45 por GET read-only. WSL disponível apenas como WSL1 sem distro Linux e Docker Engine ausente; este host não permite validar os gates Linux nativo/containers.
- Homologação formal permanece 2/7; teste focal não muda contagem da regressão ampla nem cria release.

## Reexecução Mongo opt-in e estado de produção — 2026-10-29

- `Category=RequiresMongo` repetido contra MongoDB 8.3.7 isolado: 26/26 aprovados, 0 ignorados/falhas; TRX em `%TEMP%/mflx-mongodb-20261029-audit/results/mongodb-optin-20261029.trx`.
- Processo temporário encerrado; porta 27099 fechada e serviço MongoDB existente ainda ativo. Produção consultada somente por GET HTTP 200 e permanece em 12.1.45; nenhum acesso ao banco operacional.
- Contrato do portal passou 397/397 e Git `main` confere no commit `08036752f69241cf1d74394f7c1f389e73f6a4c2`. Vercel Production ainda está READY no commit anterior `cb7bc604`; o commit mais novo não tem deployment listado. O endpoint público confirmou o snapshot de 13:54 BRT, antes dos 30/30 focais. A API havia retornado HTTP 402 pelo limite diário.
- Snapshot amplo permanece 5.377/5.651 (274 ignorados); homologação formal 2/7 (28,6%), sem crédito novo ou release.
- Mapa técnico conferido: nenhuma alteração de módulos, APIs, classes, dependências ou fluxo de produção.

## Opt-in MariaDB reexecutado — 2026-10-29

- Recontagem dos resultados TRX da regressão ampla: 85 ignorados; 31 MariaDB opt-in, 26 MongoDB opt-in, 25 condicionados por OS/recursos POSIX e 3 benchmarks (categorias de ambiente podem sobrepor-se).
- Contra MariaDB 11.4.4 descartável no Windows, `UserManagerNormalizedUsernameTests|BillingDatabaseTests` passou 30/31; um caso de collation precisa de `lower_case_table_names=0` em Linux. Processo encerrado; porta temporária fechada.
- Produção confirmada novamente por GET: HTTP 200, versão 12.1.45. Nenhuma consulta ao banco operacional, mudança de dados ou alteração de topologia foi feita nesta rodada. Estrutura do projeto permanece igual.

## Exclusão segura de imagens de perfil GetAvatar — 2026-10-27

Um smoke temporário invocou `MariaDbProcessManager.StartMariaDbAsync` e
`StopMariaDbAsync` usando os binários MariaDB locais, uma porta efêmera e um
`DataPath` exclusivo em Temp. O mesmo datadir passou por start a frio, stop
gracioso, segundo start e novo stop (1/1). O processo terminou e os dados
temporários foram removidos/verificados. A suíte permanente
`MariaDbStartupMutexTests` passou 4/4 em Windows/.NET 10 Release.

O teste temporário foi removido após a execução; nenhuma fonte de produção foi
alterada. A porta operacional 3306 e o banco de produção não foram acessados.
Isto não valida o runtime instalado completo, CI hospedada, upgrade de schema
sob carga ou produção. Homologação formal permanece 2/7 (28,6%), sem crédito
nem release. Mapa técnico conferido; estrutura inalterada.

## Contrato dos testes privilegiados de restore Linux — 2026-10-26 21:40 BRT

O contrato da CI agora exige os dez cenários de fronteira do restore no passo
Linux executado com `sudo`, confere que cada cenário está no filtro e que a
validação TRX rejeita casos ausentes ou com resultado diferente de `Passed`.
Contrato focal passou 2/2; conjunto de contratos CI 15/15; portal 310/310.
WSL/Docker não estão disponíveis neste host. Isto protege a configuração, mas
não é execução Linux; restore P0, CI hospedada, runtime e produção seguem sem
evidência nesta sessão. Formal 2/7, sem crédito nem release.

## Contrato CI da serialização dos testes do servidor — 2026-10-26 21:38 BRT

O job de contratos do workflow não executava `ci-test-runner-serialization.test.mjs`,
apesar do arquivo verificar que a regressão da solução usa `-m:1`. O contrato foi
adicionado à lista do job. Os seis contratos envolvidos passaram 14/14 no Node
local. Isso valida a definição do workflow, não um run hospedado. Os gates Linux
privilegiados de restore, CI hospedada, runtime instalado e produção seguem sem
evidência nesta sessão; homologação formal 2/7 (28,6%), sem crédito ou release.

## Refresh localizado para imagens remotas sem idioma — 2026-10-26 21:35 BRT

O refresh identifica como elegível para correção de idioma a imagem que mantém
`ProviderName`, mas tem `Language` nulo/vazio, e consulta a língua preferida do
item/servidor. A regra preserva arte sem provedor. Testes locais em Windows/.NET
10 Release: 4 casos direcionados e 47 testes de refresh aprovados. Imagens
legadas sem qualquer proveniência seguem sem reparo automático; TMDb real,
produção, CI hospedada e runtime instalado continuam pendentes. Homologação
formal 2/7 (28,6%); sem crédito nem release.

# Regressão serial da solução e crash do testhost — 2026-10-26 20:33 BRT

- [x] `MulletaFlix.sln` Release, sem restore/build, filtro `FullyQualifiedName!~Integration`, `-m:1`: 15 assemblies com casos, 5.401 aprovados, 97 ignorados, 0 falhas/5.498; exit 0. Dois assemblies Integration não tiveram casos selecionados.
- [x] API passou isolada 792/795 (3 ignorados). Execução anterior sem `-m:1` encerrou o testhost com CLR `0x80131506`/`-1073741819`; causa ainda desconhecida.
- [x] Classificação dos 97 ignorados no TRX: 38 requerem Mongo opt-in, 32 MariaDB opt-in, 25 plataforma/SO e 2 benchmarks. A CI configura jobs dedicados, mas o último run público não executou steps.
- [x] CI unit-test agora usa `-m:1`; contrato específico passou 1/1. Contrato do portal 304/304.
- [ ] CI hospedada não iniciou jobs; runtime instalado 12.1.35 difere do checkout 12.1.32 e produção não foi validada.
- Auditoria agregada mantida em 5.465/5.493; homologação formal 2/7 (28,6%), sem crédito. Nenhum banco operacional/runtime alterado; sem release.

# Nebula: aliases físicos ainda geram identidades distintas — 2026-10-26 19:31 BRT

Auditoria somente de fonte e testes, sem MongoDB: `NebulaMongoContext.NormalizeQueueIdentity` aplica `Path.GetFullPath` e normalização lexical; `Tools/NebulaPython/main.py::queue_identity` usa `abspath`/`normcase`. Nenhum resolve symlink/junction antes de persistir ou consultar `queue_identity`. Os testes cobrem caixa legada, backfill, colisão lexical e inicializadores concorrentes, mas não aliases físicos. Portanto dois caminhos para o mesmo arquivo podem criar registros distintos, inclusive entre os produtores C# e Python.

Não trocar a identidade existente por identidade física sem definir comportamento para caminhos inexistentes, UNC e caminhos cujo destino muda; o índice unique sparse pode rejeitar aliases que colidam e abortar o startup. Próximo gate: especificar semântica comum C#/Python, testar alias para arquivo existente em filesystem temporário e executar inventário somente leitura de colisões antes de planejar qualquer migração. Nenhum registro foi lido ou alterado em Mongo operacional. Sem mudança de código, módulo ou API; formal 2/7 (28,6%), sem crédito/release.

# Instaladores de plugins: verificação e extração pelo mesmo handle — 2026-10-26 13:08 BRT

`InstallationManager` e o bootstrap de `PluginManager` agora leem o checksum legado e entregam o mesmo `FileStream` ao `BoundedZipArchiveExtractor`. Isso remove a janela de troca do `package.zip` por pathname entre a verificação e a extração. Nenhum módulo, API ou dependência foi acrescentado.

Windows/.NET 10 Release: `InstallationManagerTests` + `BootstrapPluginCatalogTests` + `BoundedZipArchiveExtractorTests` 31/31; contrato do portal 279/279. O checksum MD5 é requisito de compatibilidade do manifesto legado e não prova autenticidade. Não houve download/instalação de pacote real, Linux/CI, runtime instalado ou produção; formal segue 2/7 (28,6%), sem crédito/release.

# Updates do servidor: validação SHA-256 e handle único — 2026-10-26 13:04 BRT

Os fluxos de atualização automática (`ServerUpdateTask`) e do Centro de Atualizações (`UpdateInfoController`) exigem digest SHA-256 válido dos metadados GitHub ou do manifesto customizado. Cada fluxo verifica e extrai pelo mesmo handle de arquivo, evitando que uma substituição do pathname `package.zip` entre as duas operações troque os bytes consumidos. O Centro de Atualizações só reaproveita estado em memória quando versão e digest correspondem ao metadata atual. O DTO carrega o digest; estado persistido inclui `VerifiedChecksum`, e estados anteriores sem digest equivalente não são restaurados como `ReadyToApply`.

Validação Windows/.NET 10 Release: `BoundedZipArchiveExtractorTests` + `ServerUpdateTaskTests` 20/20; `UpdateInfoControllerTests` 8/8; contrato do portal 278/278; `dotnet format whitespace` direcionado passou. O metadata público de `v12.1.35` foi consultado e todos os três assets expõem `sha256:`; isso não substitui comparação do pacote real. Nenhuma assinatura do publicador foi verificada: o digest é confiado via HTTPS. Não houve instalação HTTP integrada, Linux/CI do checkout, runtime instalado ou produção; homologação formal segue 2/7 (28,6%), sem crédito/release.

## Persistência de imagens: regressão MariaDB reexecutada — 2026-10-26 12:43 BRT

O anexo recebido tem o mesmo SHA-256 dos registros anteriores e repete os deadlocks 1213 em `DELETE BaseItemImageInfos` para um mesmo item. Contra MariaDB 11.4.13 descartável, `ServerPersistenceMariaDbTests` passou 19/19; `ItemPersistenceServiceTests|ItemPersistenceDatabaseLockTests` passou 49/49 em Windows/.NET 10 Release. A instância efêmera e a conta temporária foram encerradas/removidas. Isso valida a fonte local, não identifica PID/assembly nem demonstra qual versão produziu o log. Nenhuma alteração de runtime/release; formal segue 2/7, sem crédito. Linux, CI remota, runtime instalado e produção pendentes.

## Nebula: backfill idempotente de identidades ausentes — 2026-10-26 09:38 BRT

Na inicialização, C# (`NebulaMongoContext.EnsureIndexesAsync`) e Python (`setup_database_indexes`) agora identificam arquivos legados sem `queue_identity` e a calculam a partir do `local_path` não branco. A leitura/escrita é limitada a lotes de 500 e cada update exige que o campo ainda esteja ausente, permitindo retomada. Caminhos vazios ou de espaços são ignorados. A chave única sparse continua protegendo inserções; colisões de caminhos que normalizam para a mesma chave falham fechadas e nenhum registro é removido.

Validação: `NebulaQueueConcurrencyMongoTests` Release passou 29/29 em MongoDB 8.3.7 descartável; testes NebulaPython completos passaram 723, com 2 skips POSIX; contrato portal 270/270; formatador C# focado e `git diff --check` passaram. Instância temporária encerrada. A execução não mediu startup no volume real nem acessou Mongo operacional. Duplicatas legadas normalizadas podem impedir inicialização após atualização e exigem inventário/backup antes da instalação. Inicializações C#/Python concorrentes, CI Linux, runtime e produção seguem pendentes. Sem release; homologação formal permanece 2/7 (28,6%), sem crédito.

## Nebula: inicializadores C# e Python concorrentes — 2026-10-26 09:53 BRT

Adicionado teste de integração que semeia um arquivo legado sem `queue_identity` e inicia `NebulaMongoContext.EnsureIndexesAsync` e `setup_database_indexes` simultaneamente no mesmo banco aleatório. O teste valida saída do processo Python, identidade calculada e unicidade do registro. O job Mongo da CI instala Python 3.10 e as dependências runtime bloqueadas para executar essa cobertura; o caso continua opt-in local, exigindo somente Mongo descartável em `127.0.0.1:27099` e `NEBULA_TEST_PYTHON`.

Validação local Windows/.NET 10 Release: o teste cruzado passou 1/1 com MongoDB 8.3.7 descartável; o processo Mongo foi encerrado e a porta fechou. A pasta temporária de dados permaneceu no Temp porque o shell recusou a remoção recursiva. Compilação do projeto de teste passou. Não houve execução do workflow remoto, acesso ao Mongo operacional, medição de startup nem instalação/release. Homologação formal permanece 2/7 (28,6%), sem crédito.

## Lock de imagens: revalidação MariaDB isolada — 2026-10-26 08:57 BRT

Na worktree local `codex/server-image-deadlock-next` (HEAD `d51f4f38`, tag `v12.1.35`), a classe `ServerPersistenceMariaDbTests` Release/.NET 10 passou 15/15 contra MariaDB 11.4.13 descartável em loopback `127.0.0.1:33099`. A classe cobre o advisory lock entre duas sessões e `SaveImagesAsync` aguardando outra sessão; o teste `DeleteItem_ConcurrentWithImageRefreshes_CompletesWithoutDeadlock` passou 10/10 em execuções adicionais. `ItemPersistenceServiceTests` + `ItemPersistenceDatabaseLockTests` passou 43/43. Processo encerrou normalmente; processo MariaDB ausente e porta fechada após o teste. O cenário prova comportamento local, não identifica o binário/processo do log de produção. Worktree continua com mudanças staged/unstaged e alterações não relacionadas; sem commit/release/instalação. Formal 2/7, sem crédito.

## Lock de imagens: regressão unitária na base instalada, integração pendente — 2026-10-26 08:47 BRT

Na worktree local `codex/server-image-deadlock-next` (HEAD `d51f4f38`, tag `v12.1.35`), o lock ausente no tag está presente como mudança não commitada. Build Release/.NET 10 gerou DLL 12.1.35 com marcador estático; `ItemPersistenceServiceTests` + `ItemPersistenceDatabaseLockTests` passou 43/43. Isso valida processo de unidade local, não sincronização entre sessões MariaDB. O teste `DeleteItem_ConcurrentWithImageRefreshes_CompletesWithoutDeadlock` existente modela 12 refreshes e delete, mas não rodou: 33099 sem listener, MariaDB/container runtime indisponível. Worktree tem mudanças sobrepostas/staged e temas alheios; sem integração/publicação. O log segue sem PID/assembly para correlação. Homologação 2/7, sem crédito.

## Deadlock de imagens: artefato instalado e checkout local não correspondem — 2026-10-26 08:42 BRT

Leitura estática local: DLL instalada em `C:\Program Files\MulletaFlix\Server` reporta 12.1.35 e não contém o texto de metadados `ItemPersistenceDatabaseLock`; DLL Release do checkout reporta 12.1.32, hash distinto e contém o marcador. A busca de marcador é evidência binária, não prova de qual assembly estava carregado no instante do log. O trecho MariaDB não inclui data completa/PID/assembly. O teste existente `DeleteItem_ConcurrentWithImageRefreshes_CompletesWithoutDeadlock` usa 12 `SaveImagesAsync` para um ItemId e deleção concorrente, mas não foi reexecutado: listener 33099 e runtime MariaDB descartável indisponíveis nesta sessão. Como a build local é numericamente inferior, não instalar nem anunciar como release; reconciliar fonte/tag/versão e obter evidência correlacionada do processo antes de atribuir a causa. Homologação formal 2/7, sem crédito.

## Nebula: falha do índice único não pode ser ignorada — 2026-10-26 08:34 BRT

`setup_database_indexes` suprimia também a falha ao criar o índice único sparse de `queue_identity`. Se valores duplicados já existirem, MongoDB recusa o índice; continuar a inicialização deixa a deduplicação sem sua garantia. O tratamento foi removido para esse índice: a exceção chega ao `main()`, que encerra os bots e aborta antes de subir o FTP. Um teste exige propagação de `DuplicateKeyError`. `py_compile` passou em Python 3.10; a suíte completa na venv isolada oficial passou 721 testes, com 2 skips POSIX. Estado Mongo real, runtime instalado e produção não foram verificados. Não remover registros automaticamente; inventariar e resolver duplicatas com backup e procedimento controlado antes de instalar a correção. Homologação formal 2/7, sem crédito/release.

## Nebula: compatibilidade de caixa da identidade da fila no Windows — 2026-10-26 09:20 BRT

Os produtores C# e Python agora persistem a identidade lexical em maiúsculas no Windows e consultam também a grafia minúscula legada antes de inserir. Teste do scanner confirma a query Python; teste Mongo C# semeia uma identidade legada e valida que a segunda inserção não cria novo documento. `NebulaQueueConcurrencyMongoTests`: 27/27 sem skips, MongoDB 8.3.7 descartável; NebulaPython completo: 722 aprovados, 2 skips POSIX. A resolução de symlink/junction permanece fora deste ajuste; não houve inventário nem mesclagem no Mongo operacional. T2.2 continua parcial.

## Capas localizadas: regressão de seleção e MariaDB pendente — 2026-10-26 08:12 BRT

`ProviderManagerImageProviderTests|TmdbMovieImageProviderFlowTests|ItemImageProviderTests`
passou 65/65 em Windows/.NET 10 Release, sem skips/falhas e usando fixture local,
sem chamar TMDb externo. Isso revalida a seleção por idioma, fallback inglês e
fluxo de refresh já implementados; não comprova atualização da arte persistida
no servidor instalado nem renderização de *Invasão Zumbi 2*. O teste concorrente
MariaDB de lote entre stripes segue presente, mas não foi reexecutado porque este
host não tem binário MariaDB, runtime de container ou listener de teste. Formal
2/7 (28,6%), sem crédito; runtime, produção e integração MariaDB atual pendentes.

## Nebula: reconciliação da nota de lease/heartbeat — 2026-10-26 07:31 BRT

Corrigida a nota antiga de T2.1 que descrevia lease/fencing como ausentes. O código e a seção T2.2 já registram lease por tentativa, heartbeat, renovação ao persistir progresso, recuperação por expiração e fencing por dono/token, com compatibilidade para documentos legados sem lease. Em 26/10, a fonte passou a distinguir `retry_wait` de falha terminal e honrar `retry_after`/`next_retry_at` nos fluxos C# e Python, incluindo leitura de dados legados. A reconciliação local de ack Telegram também está implementada: busca UUID/parte/SHA-256, retoma sem reenvio quando encontra a parte e adia o retry se o histórico é inconclusivo. Testes locais prévios cobrem esses caminhos; não provam integração real ou exactly-once. A identidade de caminho sob aliases e a validação real de Telegram/Mongo/runtime/produção permanecem pendentes.

## Trickplay: admissão em modo NonBlocking sob saturação — 2026-10-26 07:24 BRT

`TrickplayProviderTests` Release passou 3/3 em Windows/.NET 10. O teste de saturação observa oito refreshes em background e confirma que a chamada seguinte permanece aguardando até um slot ficar livre. Isso limita o trabalho destacado, mas pode propagar backpressure à varredura; não prova atraso em biblioteca real. T6.2 e a medição representativa seguem pendentes. Sem alteração de runtime, crédito formal ou release.

## Implementations com bancos descartáveis — 2026-10-26 07:02 BRT

Na branch local baseada em `d51f4f38`, a regressão Release de
`Jellyfin.Server.Implementations.Tests` passou 1.516/1.581, com 65 ignorados e
zero falhas. O TRX classifica os skips: 31 MariaDB opt-in, 25 MongoDB opt-in,
5 Unix-only, 2 benchmarks, 1 dependente de `/dev/shm` e 1 de bits ACL Unix não
aplicáveis ao Windows.

Os opt-ins MariaDB focais passaram: `UserManagerNormalizedUsernameTests` e
`BillingDatabaseTests`, 30/31 (um skip exige `lower_case_table_names=0`);
`ServerPersistenceMariaDbTests`, 7/7; `ItemPersistenceServiceTests`, 24/24.
Os 25 casos Mongo de topologia, filas, recuperação de playback e backup/restore
passaram 25/25. MariaDB 11.4.13 e MongoDB 8.3.7 usaram portas descartáveis
33099/27099, bind loopback e datadirs isolados; processos encerrados e portas
fechadas. MongoDB operacional 27017 não foi acessado.

Esta evidência valida a branch de trabalho, que ainda contém alterações locais
pendentes; não identifica o binário instalado nem substitui CI Linux,
homologação runtime/produção ou aceite formal. O gate permanece 2/7 (28,6%),
sem crédito/release.

## Regressão ampla .NET sem integrações — 2026-10-25 21:07 BRT

Após build Release em Windows/.NET 10, `MulletaFlix.sln` foi repetida sem build com `FullyQualifiedName!~Integration`: 15 projetos, 5.291 aprovados, 80 ignorados, 0 falhas/5.371 resultados; ambos os comandos encerraram com exit 0. O filtro exclui integrações; os ignorados incluem casos opt-in/plataforma e não são aprovações. Portanto, não prova MariaDB/MongoDB, Linux/macOS, CI hospedada, runtime instalado ou produção. O portal registra a rodada como evento separado e conserva a regressão mais abrangente anterior com MariaDB descartável (5.505/5.554, 49 ignorados). Homologação formal permanece 2/7 (28,6%), sem crédito ou release. Mapa técnico conferido: nenhuma alteração em módulos, APIs, dependências ou fluxo de runtime.

## Reauditoria do lifecycle de restore por handles — 2026-10-25 18:15 BRT

Revisão atual da fonte e auditoria independente não encontraram mutação pathname-based restante dentro de `FileSystemRestoreTransaction`; staging, instalação, rollback, replay e cleanup usam operações relativas a diretórios abertos. Checks de pathname escolhem uma âncora antes de `OpenRoot`, que percorre componentes sem seguir links. `FullSystemBackup` Release Windows/.NET 10 passou 108, ignorou 11 e falhou 0/119. Isso atualiza o estado da fonte em relação às descrições históricas que precedem a migração por handles.

O restore P0 não está fechado: Linux/syscalls, ACL/filesystem efetivos, CI hospedada, runtime/produção e teste determinístico de corrida permanecem sem evidência. Sem crédito formal (2/7); sem release, instalação, commit, push ou publicação remota. Mapa técnico conferido; fluxo existente sem classe, API, dependência ou módulo novo.

## Nebula: descoberta de raízes e status real da fila — 2026-10-25 18:04 BRT

O contador emitido pelo worker era do título atual, mas o manager publicava `QueueCount` e “Fila de download preparada”, apesar do downloader processar os candidatos sequencialmente. O status agora mostra candidatos elegíveis do título e mantém a contagem de fila em zero até haver fila real. Falha ao enumerar uma raiz emite `[STRM-SCAN-ROOT-ERROR]` e o manager a apresenta como erro, não como título vazio. O texto de `MONGO-READY` também foi corrigido: `refresh_cache` prepara cache de duplicidade em memória; não prova criação de índices físicos Mongo nem scan completo.

Verificações: `NebulaDownloaderStartupTests` 31/31; `Jellyfin.Server.Implementations.Tests` 1.628 aprovados, 77 ignorados, 0 falhas/1.705; suíte completa NebulaPython 702/702; revisão adversarial Cavecrew sem achados; `dotnet format style --verify-no-changes` passou nos dois arquivos C# tocados. Ruff não estava instalado na venv e nenhuma dependência foi adicionada. O MariaDB não foi necessário para esta alteração. Validação de runtime instalado, raiz inacessível real, CI hospedada e produção continua pendente. Homologação formal continua 2/7 (28,6%), sem crédito; nenhuma release, instalação ou publicação remota. Mapa técnico conferido; fluxo de status alterado entre worker Python e `NebulaFtpManager`, sem módulo, API ou dependência nova.

## Reexecução após build e log de deadlock repetido — 2026-10-25 17:48 BRT

O anexo tem SHA-256 `53030F76669CB3FF502062EFD09E4B536C64C3229339B3D23F59628F8F8577E2`, idêntico ao incidente já registrado. Traz 12 comandos `DELETE BaseItemImageInfos`, 11 deadlocks InnoDB 1213, 12 avisos de retry e um heartbeat Kestrel de 2,35 s. HTTP 200 antecedente não demonstra commit; não há PID/assembly, resultado final dos retries ou estado InnoDB.

Após o build Release anterior, a regressão local `MulletaFlix.sln` com `--no-build --no-restore --filter 'FullyQualifiedName!~LiveIntegrationTests'` terminou com exit 0: 5.305 aprovados, 259 ignorados, 0 falhas/5.564 resultados em 17 assemblies. O ambiente de teste MariaDB descartável não está configurado; integrações opt-in permanecem ignoradas. A fonte local usa stripe intra-processo e advisory `GET_LOCK` em `SaveImagesAsync`, mas a regressão do checkout não identifica qual binário produziu o log nem comprova runtime instalado/produção. Homologação formal permanece 2/7 (28,6%), sem crédito; sem banco operacional, instalação, release ou publicação remota. Mapa técnico conferido; topologia e contratos não mudaram.

## Regressão integral Release e Newtonsoft seguro — 2026-10-25 09:00 BRT

A regressão Release de `MulletaFlix.sln` falhou inicialmente em `InsecureDeserializationAuditTests`: o guard detectava qualquer `JsonConvert.DeserializeObject` e não reconhecia as configurações seguras já passadas pelo novo snapshot do IntroSkipper. A desserialização é limitada a `BackupSnapshot` e agora configura explicitamente `TypeNameHandling.None`; o teste permite somente esse callsite e verifica que a configuração explícita permaneça, além de continuar rejeitando outros callsites não auditados e `TypeNameHandling.All/Auto`.

Validação: os dois testes focais `InsecureDeserializationAuditTests` passaram 2/2. Regressão completa em Windows/.NET 10 Release, `--no-build --no-restore`, filtro `FullyQualifiedName!~LiveIntegrationTests`: 5.298 aprovados, 256 `NotExecuted`, 0 falhas (5.554 resultados, 17 assemblies), exit code 0. TRX por assembly preservado nos diretórios `TestResults` locais. Os ignorados incluem integração MariaDB/MongoDB opt-in e casos Linux/macOS; provedores live foram excluídos. A homologação formal permanece 2/7 (28,6%), sem crédito. Sem validação de runtime instalado, produção, CI remota, instalação, release ou publicação remota. Mapa técnico conferido; sem alteração de arquitetura, módulos, APIs ou dependências.

## CI para scripts de empacotamento Linux — 2026-10-23

- `ci.yml` agora inclui job `linux-packaging-script-tests` em `ubuntu-latest`, com permissões mínimas (`contents: read`), checkout sem persistir credenciais, validação `bash -n` do instalador/atualizador e execução das três fixtures Bash já existentes.
- O contrato Node valida separadamente que cada fixture é executada na etapa correspondente, não apenas mencionada na sintaxe. Revisão adversarial levou à restrição do token e ao reforço do contrato.
- Contratos CI locais: 8/8. Em Git Bash no Windows, `bash -n` e as três fixtures passaram; isso não substitui runner Ubuntu. CI hospedada/remota ainda não foi observada. Sem mudança de runtime, API, módulo ou dependência; sem instalação, produção ou release. Homologação formal permanece 2/7 (28,6%), sem crédito por esta evidência local.
- Mapa técnico e estrutura conferidos em 2026-10-23: alteração apenas no fluxo de CI/infraestrutura de testes, sem mudança da topologia de runtime. Ver registro da sessão do vault `2026-10-23-MulletaFlix-linux-packaging-ci-coverage`.

## Sync M3U preserva mídias após falha transitória de validação — 2026-10-23

- Auditoria encontrou risco no sync manual em modo `download`: entradas filtradas como offline antes da geração dos arquivos eram tratadas como removidas da M3U, permitindo apagar mídia já baixada e salvar manifesto parcial. Uma playlist vazia com manifesto anterior também podia disparar remoção integral.
- Correção local: o plano de limpeza distingue validação incompleta/lista vazia suspeita de lista válida; preserva o manifesto anterior e não remove entradas nesse ciclo. Uma execução completa posterior volta a remover somente os itens ausentes. O caminho `force` também preserva o manifesto se a validação estiver incompleta.
- Testes adicionados cobrem preservação em filtro parcial, playlist vazia com manifesto anterior, limpeza quando a validação é completa e proteção com `force`. Suíte `Jellyfin.Providers.Tests` Release: 862 aprovados, 13 ignorados, 0 falhas. Regressão da solução Release pós-correção saiu 0 com Integration filtrado; agregado truncado, sem totais consolidados. Sync com origem real, instalação e produção não executados.
- Auditoria paralela read-only também encontrou riscos P1 em claim de upload Nebula preso em `staging` após exceção e em TOCTOU de restore. São itens separados, permanecem pendentes e não foram alterados nesta correção.
- Mapa técnico conferido em 2026-10-23: helper interno `MidiaStorageOnlineManifestCleanup` novo no módulo de sync; não houve API pública, dependência ou mudança de topologia. Ficha/mapa do vault atualizados.

## Username como componente de diretório de perfil — 2026-10-23

- Confirmado: `UserManager` permitia os nomes exatos `.` e `..`; `ImageController` e `AvatarService` derivavam pastas sob `UserConfigurationDirectoryPath` diretamente do username. Corrigido no working tree: validação central recusa os dois nomes e `FileSystemHelper.GetUserConfigurationDirectoryPath` falha fechado para nome não seguro/fora da raiz; consumidores nativos e GetAvatar migrados para o helper.
- Testes adicionados para traversal, caminhos absolutos, separadores, link estático, alias de ponto final do Windows e username normal. Release Windows/.NET 10: `FileSystemHelperPathSafetyTests` + `AvatarControllerUserAvatarAuthorizationTests` 44/44; `UserManagerTests` 16/16; `git diff --check` passou. Linux, runtime instalado e produção não executados. TOCTOU contra alteração concorrente de ancestrais permanece separado e não é considerado resolvido.
- Estrutura do mapa técnico conferida em 2026-10-23: mudança reutiliza `FileSystemHelper` e altera seus consumidores em `ImageController` e `AvatarService`; atualizar o mapa para documentar o novo helper após validação.

## Regressão de teste — catálogo padrão de classificações — 2026-10-23

- A regressão da solução identificou que `GetParentalRatings_Default_Success` esperava os 56 aliases do catálogo US, mas configurava apenas a cultura de interface; `ServerConfiguration.MetadataCountryCode` tem padrão explícito `BR`. A implementação corretamente retornava os 42 aliases brasileiros, incluindo `Livre` com score 0.
- Ajuste limitado aos testes: o caso de 56 entradas configura `MetadataCountryCode = "US"`; um teste adicional confirma país BR padrão, 42 aliases e a classificação `Livre`. Não houve alteração da lógica/runtime de produção.
- `LocalizationManagerTests` Release passou 67/67. Regressão ampla `dotnet test MulletaFlix.sln --configuration Release --no-restore --filter "FullyQualifiedName!~Integration"` passou 5.173, 69 ignorados, 0 falhas (5.242 resultados). Os ignorados não são aprovações; integrações foram excluídas pelo filtro. Sem CI remota, Linux, MariaDB, instalação ou produção.
- Homologação formal continua 1/7 (14,3%). Sem release: mudança somente em teste, TOCTOU/ACL ainda P0 e checkout continua sujo/8 commits atrás de `origin/main`.

## Addendum — auditoria adversarial da janela TOCTOU no restore — 2026-10-22

- O replay/journal foi adicionado no working tree desde o snapshot base deste roadmap; consultar `FullSystemBackup/BackupRestoreRecoveryJournal.cs`, `BackupService.RecoverInterruptedRestoreAsync` e `Program.StartApp`. O teste de regressão filtrado `FullSystemBackup` recompilou em Release e passou 50/50 nesta sessão.
- O restore ainda usa caminhos absolutos para criar diretórios, staging, backup e substituição após checar reparse points. Link estático é recusado, mas troca concorrente não foi coberta; a lacuna TOCTOU técnica permanece aberta. O endpoint HTTP exige papel Administrator e o caminho fica no diretório de backup; o instalador declara ACL restritiva, sem validação da ACL efetiva instalada nesta sessão. Não foi demonstrado vetor remoto; exposição local é condicional às permissões reais e controle dos diretórios ancestrais.
- Revalidação adversarial em 2026-10-22: teste novo cria symlink estático no `.tmp` determinístico de replay e comprova que o alvo externo fica intacto; teste focal 1/1 e `FullSystemBackup` Release 56/56. Isto não simula troca concorrente e não fecha a janela TOCTOU.
- Pesquisa das APIs candidatas recomenda estudo multiplataforma de `openat2`/dirfd no Linux e uma alternativa Windows com suporte/compatibilidade demonstrável. `NtCreateFile` consta em `winternl.h`, mas a Microsoft classifica APIs de `winternl.h` como internas e sujeitas a mudanças; não foi implementada.
- Pendentes: teste adversarial determinístico sem escrita externa; matriz Windows/Linux; kill/restart real com MariaDB e storage descartáveis; FKs pré-validadas; consistência temporal; integração; homologação formal. Nenhuma produção ou MariaDB operacional tocada; sem release.
- Revalidação em 2026-10-22: `ServiceDataAcl.Tests.ps1` passou em fixture descartável, cobrindo grants amplos herdados/explicitos, herança dos filhos e sentinel fora da raiz; isso não prova ACL de instalação. `ProtectedApiSurfacesHttpTests` passou 2/2, com HTTP 401 anônimo e 403 para usuário comum nas rotas de restore. O risco TOCTOU permanece aberto.
- Revalidação do vínculo do ZIP em 2026-10-22: recovery compara SHA-256/tamanho do stream que o `ZipArchive` consumirá, e não somente uma nova abertura do pathname. `FullSystemBackup` 58/58 Release; timestamp legado não participa da identidade. Alteração pós-hash no mesmo inode, snapshot privado, lease interprocesso, operações de destino path-based e matriz Linux continuam pendentes; gate formal não recebe crédito.
- Revalidação local em 2026-10-22: suíte `FullSystemBackup` Release repetida no checkout atual, 61/61; `BackupRestoreMariaDbTests` teve 2 aprovados e 2 ignorados sem MariaDB descartável. Revisão independente confirmou que staging, instalação, rollback e limpeza continuam path-based após verificações reparse e que não há teste de troca concorrente determinístico; não implementar mitigação BCL incompleta. TOCTOU, crash/replay MariaDB, matriz Linux e ACL efetiva permanecem P0; homologação formal 1/7, sem release/instalação/produção.
- Revalidação do contrato FK em 2026-10-22: novo teste percorre os cinco modelos EF, confirma 39 FKs no total e 38 FKs associadas a entidades exportadas, cada qual com plano de validação. Teste focal 1/1 e `FullSystemBackup` Release 62/62; build do assembly de testes teve 0 erros e 303 avisos de analisadores. Evidência in-memory não substitui MariaDB; esta sessão não validou runtime, produção, Linux ou CI remota. Homologação formal segue 1/7; sem release.

## Addendum — journal/replay de restore após crash — 2026-10-22

- Implementado localmente: journal durável fora dos roots restaurados registra identidade SHA-256 do ZIP; startup valida e reaplica o mesmo arquivo antes de inicializar o host principal. Sidecars de filesystem são determinísticos por ID de operação e destino, permitindo retomar uma troca interrompida; arquivo ausente/alterado ou journal inválido falha fechado.
- Verificação: `BackupServiceTests` 41/41; conjunto `Jellyfin.Server.Implementations.Tests` 1.541 aprovados, 66 ignorados, 0 falhas. Inclui conflito `.bak` + `.absent` com falha fechada e preservação do journal; formatação C# e `git diff --check` aprovados.
- Limite: testes simulam estados do disco, não kill/restart real; listener de setup inicia antes do ponto de recovery. MariaDB descartável, CI remota, runtime instalado, produção e aceite formal não executados. Formal 1/7 (14,3%); sem release/instalação.

### Revalidação focal do journal — 2026-10-22 09:58 (-03)

- `dotnet test MulletaFlix-master/tests/Jellyfin.Server.Implementations.Tests/Jellyfin.Server.Implementations.Tests.csproj --configuration Release --no-restore --filter FullyQualifiedName~FullSystemBackup --logger 'console;verbosity=minimal'` recompilou os projetos dependentes e passou 50/50, zero ignorados/falhas.
- A reexecução confirma os testes unitários atuais, não um encerramento/reinício real do processo. Nenhum código de runtime foi alterado; crash/restart com MariaDB descartável, risco TOCTOU, FK prévia, consistência temporal, CI remota, instalação e aceite formal continuam pendentes. Homologação formal 1/7 (14,3%); sem release ou produção.
- O mapa técnico foi conferido e continua descrevendo o fluxo atual: `BackupRestoreRecoveryJournal`, `BackupService.RecoverInterruptedRestoreAsync` e recuperação em `Program.StartApp`; sem mudança estrutural nesta sessão.

## Addendum — teste MariaDB de restore multi-contexto — 2026-10-22

- O teste integrado executado em MariaDB 11.4.4 isolada encontrou `ObjectDisposedException` ao reutilizar um contexto pooled após ele ter sido reconfigurado para compartilhar a conexão do restore.
- As fábricas dos contextos Movies, Series, Channels e Books passaram a ser não-pooladas; os demais contextos permanecem inalterados. Com isso, o restore ainda usa conexão/transação comum, mas não devolve contexto mutado a um pool.
- Validação: `BackupRestoreMariaDbTests` 3/3 e `FullSystemBackup` 46/46. A instância descartável foi encerrada; a instância operacional da porta 3306 não foi usada.
- Pendências: teste real kill/restart em storage/database descartáveis, TOCTOU, validação prévia de FK, consistência temporal do snapshot, CI remota e aceite formal. Sem instalação, release ou produção.

## Nebula — validação de recuperação após aceite Telegram e falha Mongo — 2026-10-21

- Implementação Python integrada à árvore principal: journal local atômico registra intenção antes do POST; confirmações guardam UUID, número da parte e SHA-256; retomadas conciliam o histórico MTProto em todos os bots antes de reenviar. Checkpoints Mongo legados são atualizados quando tamanho/data da fonte permitem validar a identidade. Resultados inconclusivos e falhas do journal são adiados com retry automático, preservando o stage.
- O scanner recupera leases Mongo vencidas no mesmo processo e mantém o fencing do worker antigo. O pacote Windows e o pacote Linux incluem upload_checkpoint.py; o verificador Windows compara SHA-256 fonte/stage.
- Validação executada nesta continuação: Python 3.10, py_compile e suíte NebulaPython 681/681; cópia Windows Pester 1/1; teste de integridade do stage Windows aceitou pacote correspondente e rejeitou helper ausente/desatualizado; contratos Node 4/4; teste de cópia Linux passou; git diff --check passou.
- A ausência em buscas MTProto é observada por até 31 s antes de autorizar retry; falha/inconclusão da busca nunca vira ausência. Ainda existe risco de duplicata se o Telegram aceitar a mensagem e a busca não a encontrar após essa janela. Exactly-once não é garantido; nenhum Telegram, Mongo operacional ou runtime instalado foi acessado nesta validação.
- Sem CI remota, instalação, produção, publicação do servidor ou release. Homologação formal continua 2/7 (28,6%); testes locais não recebem crédito adicional nos gates. Próximo gate: runtime instalado e smoke operacional controlado, além de CI/plataformas e aceite formal pendentes.

## Nebula — recuperar claim do scanner antes da fila — 2026-10-23

- `queued_mongo_scanner` podia deixar um registro preso em `staging`: qualquer exceção após o claim e antes da fila era apenas registrada, enquanto as iterações futuras buscavam somente `queued`. Se o arquivo continuasse no stage, `staging_scanner` também preservava esse status sem reenfileirar.
- Correção local: exceção pré-fila tenta retornar o documento a `queued` condicionalmente pelo `_id` e `status=staging`, com `next_retry_at` em 60 segundos. O claim seguinte respeita o prazo e limpa `failed_reason`/`next_retry_at`. Documento sem arquivo continua exigindo recuperação manual. Se Mongo falhar durante a própria atualização compensatória, status pode permanecer `staging`; log registra esse segundo erro.
- Testes adicionados cobrem requeue após erro transitório, respeito ao prazo, limpeza dos campos de retry e corrida em que outro worker já moveu o documento a `uploading`. Focados 16/16 e suíte completa Python 3.14.7 688/688; `py_compile` e `git diff --check` passaram (somente avisos de conversão CRLF/LF).
- Sem API, classe, dependência ou topologia nova; fluxo interno existente `queued_mongo_scanner` e seus testes foram alterados. Não houve Mongo operacional, Telegram, runtime instalado, produção ou release. Homologação formal permanece 2/7 (28,6%) sem crédito local.

## Intro Skipper — reanálise de STRM alterado e parâmetro EF — 2026-10-18

- O log de `A Era de Miyu - S01E06.strm` registra `AnalysisScheduler` falhando no passe `ChangedItems`: EF Core não conseguiu avaliar `ReadOnlySpan<AnalysisMode>` no predicado de `ResetItemsForReanalysisAsync`. Os avisos Chromaprint `returned 0 points` são mensagens separadas e não causam essa exceção.
- A consulta materializava os modos em array e usava `Contains` dentro de duas expressões EF. O código foi alterado para usar um `IReadOnlySet<AnalysisMode>` capturado como parâmetro local em ambos os predicados; os IDs dos itens já usam conjunto.
- Regressão MariaDB em `tests/IntroSkipper.Integration.Tests/IntroSkipperMariaDbTests.cs` cobre dois resets seletivos: `Credits` remove somente segmento/registro daquele modo; `Introduction` preserva o segmento manual e o automático correspondente e limpa apenas o marcador analisado desse modo. Outro item permanece inalterado. Suíte completa `IntroSkipper.Integration.Tests` Release recompilada passou 38/38, 0 ignorados, contra MariaDB descartável em loopback; revisão adversarial final sem achados.
- Sem endpoint, módulo, dependência ou componente novo; mudança no fluxo de manutenção/consulta existente do `IntroSkipperDatabase`. Não houve alteração em instalação ou banco produtivo. A versão do plugin/runtime que gerou o log ainda precisa ser comparada com a fonte e validada após uma release.
- Revalidação em 18/10/2026 15:32 (-03): solução Release recompilada e suíte repetida contra MariaDB descartável 11.4.4 em `127.0.0.1:33681`: 38/38 aprovados, 0 ignorados. O novo log recebido às 14:54 contém a mesma exceção; sem versão do plugin no log, não prova se é binário antigo nem se correção foi instalada. Nenhuma produção ou banco operacional foi acessado.

## Gate de compatibilidade do worker STRM no pacote — 2026-10-18 11:14 (-03)

- Evidência: runtime instalado tem `strm_downloader.py` datado de 08/10/2026 e sem `[STRM-WORKER-MONGO-READY]`/`[STRM-SCAN-STARTED]`; fonte atual possui o marcador exigido pelo manager. A divergência é compatível com falha/timeout ao iniciar o Downloader, mas não há no log anexado chamada manual nem stdout para confirmar causa exata.
- `Assert-StageIntegrity.ps1` agora verifica o contrato de prontidão Mongo na fonte antes de aceitar o artefato; hash da fonte e do staged continua sendo comparado. Teste PowerShell cobre pacote válido, cópia obsoleta e ausência do contrato. C# focal `NebulaDownloaderStartupTests` + `NebulaHostedServiceConfigurationTests`: 47/47; teste de integridade de stage passou; `git diff --check` limpo.
- Limite operacional: produção permanece sem alteração; processo/listeners atuais preservados. A API local indisponível impede observação via endpoint; instalação e smoke test controlados ainda necessários para confirmar a execução real. Sem release até o gate global de homologação e primeiro download controlado.
- Mapa conferido: fluxo existente `NebulaFtpManager` → worker Python e pipeline de empacotamento; nenhum componente, API, dependência ou topologia runtime nova.

## Rollback preserva sincronizador Supabase preexistente no Nebula — 2026-10-18

- Em falha do `StartEnvioAsync`, o catch descartava `_supabaseSyncService` mesmo quando a promoção do runtime reutilizava um serviço iniciado anteriormente. A propriedade agora é rastreada por tentativa; só recurso criado pela tentativa atual é limpo.
- Testes C# focados startup/HostedService/cleanup 57/57; suíte completa de Implementations 1.496 aprovados, 63 ignorados por dependências externas, 0 falhas. A suíte não cobre o runtime Python/Telegram real.
- Mapa técnico: componentes e endpoints inalterados; apenas semântica de rollback interno do manager. Produção e release não validadas.
- Homologação publicada no portal Git commit `9e1484aada74ff807ef757719b8f4d7a598be019`; deployment Vercel `READY`, endpoint público HTTP 200.

Escopo: backend `MulletaFlix-master`, com foco em performance, manutencao, bootstrap, persistencia, consultas e cobertura de testes.

## Autorização de endpoints administrativos do GetAvatar — 2026-10-17

- Corrigido controle de acesso em seis endpoints que já documentavam operação “admin only”: upload, delete, remover avatar de usuário, validar, limpar órfãos e consultar status. Antes, `LocalAccessOrRequiresElevation` permitia papel `User` em IP local; agora exigem `Administrator`.
- Regressão HTTP em `TestServer`: todos os seis endpoints retornam 401 sem autenticação e 403 para papel `User` (12/12). Suíte API Release: 697/697. Build Release do plugin: 0 avisos/0 erros.
- Ainda pendente: verificar ação bem-sucedida com admin por endpoint em ambiente controlado, incluir na release final e confirmar instalação. Não houve chamada privilegiada nem mudança de produção.
- Fontes: `MulletaFlix.Plugin.GetAvatar/Controllers/AvatarController.cs`, `tests/Jellyfin.Api.Tests/Controllers/NebulaAuthorizationHttpTests.cs`, `docs/avatar-admin-authorization.md`.

## Privacidade da configuração de branding — 2026-10-17

- `GET /Branding/Configuration` continua público para opções visuais, mas só inclui `IntroPath` para papel `Administrator`; anônimos e usuários comuns recebem `null`, impedindo divulgação do caminho físico do servidor.
- O DTO mantém a propriedade e o endpoint administrativo continua podendo ler o caminho. Testes unitários de controller cobrem retorno público sem caminho e leitura por administrador; o teste de integração público existente foi ignorado pelo runner nesta execução, então não conta como validação HTTP.
- Fonte: `Jellyfin.Api/Controllers/BrandingController.cs`; regressão: `tests/Jellyfin.Api.Tests/Controllers/BrandingControllerPrivacyTests.cs`.

## Persistência de imagens sob timeout MariaDB — 2026-10-17

- O log observado em produção mostrou `SaveImagesAsync` falhando após `Connect Timeout expired`, com `IOException` no stream de leitura. O classificador de falhas transitórias agora reconhece mensagens explícitas de timeout, `IOException` e continua percorrendo a cadeia interna quando um `MySqlException` não for transitório por si só.
- `SaveImagesAsync` já possui até três tentativas com backoff curto; esta mudança faz o erro de conexão do log alcançar esse retry, evitando perder a persistência das referências de imagem por uma falha de rede temporária.
- Testes de regressão cobrem o texto `Connect Timeout expired` e exceções de I/O. Isso não prova download de arte/capa do provider nem validação contra MariaDB de produção; após a release será necessário confirmar as imagens na interface e revisar o log.
- Fontes: `Jellyfin.Server.Implementations/Item/ItemPersistenceService.cs` e `tests/Jellyfin.Server.Implementations.Tests/Item/ItemPersistenceServiceTests.cs`.

## Padrao De Codificacao

- Toda documentacao e todo codigo devem ser mantidos em `utf-8`.
- O repositório ja reforca isso em [`.editorconfig`](D:/Users/Raphael/Documents/Projetos/mulletaflix/MulletaFlix-master/.editorconfig) com `charset = utf-8`.
- Novos arquivos de texto, markdown e codigo devem seguir o mesmo padrao.

## Handoff Entre IAs

Se esta conversa ficar sem tokens e for necessario continuar em outra IA, a proxima instancia deve receber este contexto minimo:

- O projeto principal e o backend do `MulletaFlix-master`.
- A sprint atual e `Sprint 5 - Home, detalhe e refresh sob demanda`.
- O que ja foi concluido inclui `UserManager`, `ItemPersistenceService`, `BaseItemRepository.Querying`, `MetadataService`, `ProviderManager`, `MediaInfoResolver`, `FFProbeVideoInfo` e partes de `ProbeProvider`.
- O que ja foi corrigido nesta rodada inclui o erro de `requestIdleCallback` no `imageLoader`, que estava bloqueando a renderizacao da home e da pagina de detalhe.
- O que ainda falta nesta rodada inclui medir o impacto do refresh sob demanda em background, validar no navegador o carregamento de metadados/imagens, revisar a pagina de dispositivos do dashboard sob carga e continuar os cortes de performance em reconhecimento de midia e download de metadata.
- Toda a documentacao e todo o codigo devem continuar em `utf-8`.
- Os testes de providers já foram executados com sucesso e devem ser mantidos como referencia de regressao.
- A cada tarefa concluida, a documentacao deve ser atualizada com:
  - a tarefa realizada;
  - as proximas tarefas da sprint;
  - o status atual da sprint;
  - qualquer risco ou bloqueio novo.
- Esse update de documentacao deve acontecer antes de trocar de IA, para que outra instancia possa continuar sem perder contexto.
- Se houver troca de IA de ida e volta, a documentacao deve servir como fonte unica do estado atual do trabalho.
- Sempre marcar o que foi concluido com `[x]` e o que falta com `[ ]`, para que outra IA saiba exatamente onde continuar.

## Sprint Atual

- Sprint atual: `Sprint 5 - Home, detalhe e refresh sob demanda`
- Status da sprint atual: `em andamento`
- Sprints concluídas: `Sprint 0 - Baseline e instrumentacao`, `Sprint 1 - Consultas quentes e midia`, `Sprint 2 - Persistencia e escrita`, `Sprint 3 - Startup e bootstrap` e `Sprint 4 - Manutenibilidade estrutural`
- Sprints pendentes: `Sprint 5 - Home, detalhe e refresh sob demanda`

## Status Atual

- [x] Auditoria tecnica inicial concluida.
- [x] Otimizacoes de `UserManager`, `ItemPersistenceService`, `BaseItemRepository.Querying`, `MetadataService`, `ProviderManager`, `MediaInfoResolver` e `FFProbeVideoInfo` aplicadas.
- [x] Suíte de testes de providers validada com sucesso.
- [x] Sprint 1 concluída com sucesso (incluindo fechamento de `ProbeProvider.HasChanged` e cortes de performance).
- [x] Sprint 2 concluída com sucesso (refatorações de batching, remoção de queries N+1, otimização de `DeleteItem` e `SaveImagesAsync` no `ItemPersistenceService`).
- [x] Sprint 3 concluída com sucesso (portabilidade e bootstrap do MariaDB assíncrono, remoção de polling de porta bloqueante e fast-path de schema bypass no `UserManager`).
- [x] Sprint 4 concluída com sucesso (refatoração e decomposição de `UserManager.cs` em `UserAuthenticationService.cs` e `PasswordResetService.cs`).
- [x] Auditoria de segurança completa (skill `find-bugs`) executada com sucesso.
  - Resultado: 1 vulnerabilidade corrigida (injeção de parâmetros URL no `OpenLibraryProvider.cs`).
  - Correção: aplicação de `Uri.EscapeDataString` nos parâmetros ISBN e OLID interpolados nas URLs de consulta à API externa do OpenLibrary.
  - Build verde (0 erros) e testes unitários/providers aprovados (4/4 OpenLibrary, 560/560 Implementations).
  - Testes de integração com falhas pré-existentes (401 Unauthorized no `AuthHelper`) não relacionadas à alteração.

- [x] Corrigido o fluxo de detalhe para revalidar metadados e imagens sob demanda antes de montar o DTO em `GetItem`.
- [x] Criado `OnDemandMetadataRefreshPolicy` para centralizar a decisao de refresh por completude e recencia.
- [x] Ajustado `GetLatestMedia` para tentar completar itens incompletos ou desatualizados antes de montar os cards da home.
- [x] Teste unitario da politica de refresh aprovado com 3 casos de regressao.
- [x] Revisao do fluxo de frontend da home e da pagina de detalhe feita; nao apareceu bug obvio de fetch, entao o ajuste principal ficou no backend.
- [x] Corrigido o `GetLatestTvShowItems` para deduplicar por `SeriesId`, nao por `SeriesName`, e adicionado indice composto `Type, SeriesId, DateCreated`. Revisao de 2026-11-06 confirmou que `Take(limit)` e enumerado sob demanda e interrompe a leitura cliente apos a quantidade de series pedida. A consulta SQL ainda nao tem `LIMIT`/deduplicacao; custo de sort/scan no banco e chamadas sem limite seguem sem medicao.
- [ ] Medir o `NextUp` com SQL e plano real. O `UserDataConfiguration` atual declara indices `(ItemId, UserId, LastPlayedDate)` e `(UserId, Played, ItemId)`; nao declara `(UserId, Played, LastPlayedDate)`. A consulta agrupa por serie e aplica o corte de `LastPlayedDate` depois da agregacao. Nao criar indice novo sem `ANALYZE FORMAT=JSON` em copia representativa.
- [x] Evitado leitura de arquivo para `PrimaryImageAspectRatio` quando `ItemImageInfo.Width/Height` ja estao persistidos.
- [ ] Medir o impacto real de latencia do refresh sob demanda na home e no detalhe.
- [ ] Validar no navegador se as artes, overview e metadados reaparecem nas midias recentemente adicionadas.

## Todo Prioritario Por Ganho

1. P0 - Medir a home real com banco grande:
   - inspecionar SQL, linhas examinadas e plano de sort de filmes e series; em chamadas limitadas, `GetLatestTvShowItems` para a enumeracao cliente apos obter series distintas suficientes;
   - medir chamadas sem limite separadamente, comparar custo do banco com DTO/imagem e verificar o indice composto `Type, SeriesId, DateCreated`.
   - ganho esperado: muito alto se ainda existir scan ou sort caro.
2. P1 - Fechar `NextUp`:
   - conferir DDL e medir `(ItemId, UserId, LastPlayedDate)` e `(UserId, Played, ItemId)` no `GetNextUpSeriesKeys`;
   - testar se empurrar o corte de data antes do agrupamento reduz leitura sem mudar resultado.
   - ganho esperado: alto em bibliotecas com muitas series.
3. P2 - Cortar custo de DTO/imagem:
   - revisar `DtoService` e `UpdateImagesAsync` para evitar trabalho repetido em items recentes;
   - medir se o gargalo restante esta em blurhash, dimensoes ou carga de imagem.
   - ganho esperado: medio.
4. P3 - Refino de home no cliente:
   - manter as imagens fora da viewport em lazy load;
   - evitar refetch desnecessario em navegacao entre paginas.
   - ganho esperado: baixo a medio, mas barato de manter.

## Auditoria de custo SQL da home e Next Up — 2026-11-06

Revisao de `BaseItemRepository.Querying.GetLatestTvShowItems` confirmou que a ordenacao ocorre no banco e a deduplicacao por `SeriesId` ocorre no processo. A conclusao anterior de que todos os candidatos eram transferidos antes do limite estava incorreta: a sequencia `IEnumerable` e adiada, `Take(limit)` e consumido por `ToList()` e a enumeracao cliente para ao obter series distintas suficientes. A consulta nao aplica `LIMIT` nem deduplica no SQL; o banco ainda pode precisar examinar/ordenar mais linhas, e chamadas sem limite percorrem todo o resultado. `NextUpService.GetNextUpSeriesKeys` agrega historico por serie antes de aplicar `dateCutoff`. O custo real depende do plano e segue sem medicao.

`UserDataConfiguration` declara indices `(ItemId, UserId, LastPlayedDate)` e `(UserId, Played, ItemId)`. O registro anterior que dizia `(UserId, Played, LastPlayedDate)` estava incorreto e foi corrigido. Os testes cobrem resultado/paginacao e a traducao MariaDB em fixtures pequenas. Nao foram consultados DDL ou dados de producao. O proximo teste de escala deve usar copia representativa e `ANALYZE FORMAT=JSON`, que executa a consulta e apresenta estatisticas reais (`r_rows`, loops e tempo); nao executar como leitura irrestrita na producao. Fonte: [MariaDB ANALYZE FORMAT=JSON](https://mariadb.com/docs/server/reference/sql-statements/administrative-sql-statements/analyze-and-explain-statements/analyze-format-json).

## Skills utilizadas nesta auditoria

Estas skills foram selecionadas porque cobrem revisao tecnica, arquitetura, simplificacao e execucao orientada a sprint.

- `codex-fable5`: leitura orientada a evidencias, validacao e fechamento rastreavel.
- `code-review-and-quality`: revisao de corretude, arquitetura, seguranca, legibilidade e performance.
- `code-review-excellence`: estruturar achados por severidade, impacto e recomendacao.
- `dotnet-backend`: orientar ASP.NET Core, EF Core, async, cache e background services.
- `dotnet-architect`: avaliar limites de arquitetura, coesao de modulos e risco sistico.
- `dotnet-backend-patterns`: validar padroes de API, data access, DI, cache e resiliencia.
- `code-simplifier`: reduzir complexidade sem mudar comportamento.
- `backend-development-feature-development`: organizar trabalho em sprints, entregaveis e validacao.
- `caveman`: sintetizar e manter foco em execucao pragmatica.
- `cavecrew`: delegacao curta e objetiva para investigacao pontual.

## Entregas ja validadas

As alteracoes abaixo ja foram aplicadas e validadas com `dotnet test` no backend:

- [x] `Jellyfin.Server.Implementations/Users/UserManager.cs`
  - lock por username para evitar serializacao indevida entre logins diferentes;
  - lock por user id quando o usuario ja existe.
- [x] `Jellyfin.Server.Implementations/Item/ItemPersistenceService.cs`
  - uso de `Dictionary` e `HashSet` para reduzir buscas repetidas;
  - menor custo em atualizacao de itens com muitos relacionamentos.
- [x] `Jellyfin.Server.Implementations/Item/BaseItemRepository.Querying.cs`
  - hot path de `latest TV shows` reduzido para materializar menos dados;
  - ajuste para evitar falha de compatibilidade com EF Core no filtro recente.
- [x] `MediaBrowser.Providers/Manager/MetadataService.cs`
  - menos enumeracoes repetidas em selecao de providers.
- [x] `MediaBrowser.Providers/Manager/ProviderManager.cs`
  - materializacao e particionamento simplificados no caminho quente.
- [x] `MediaBrowser.Providers/MediaInfo/MediaInfoResolver.cs`
  - parse e filtragem dos sidecars em um unico passe.
- [x] `MediaBrowser.Providers/MediaInfo/FFProbeVideoInfo.cs`
  - cache de sidecars reaproveitado e probes de DVD executados em paralelo.
- [x] `MediaBrowser.Providers/MediaInfo/ProbeProvider.cs`
  - comparacao de sidecars reduzida com helper mais barato.
- [x] Testes de regressao adicionados e aprovados para esses caminhos.

## Achados priorizados

### P0

1. `ItemPersistenceService` concentra save, delete, deduplicacao, relacoes e limpeza em um fluxo grande.
2. `UpdateOrInsertItemsCore` mantém lookup O(1) para comparar providers e campos de metadados bloqueados: conjuntos hash são construídos uma vez por comparação e consultados durante uma varredura linear. Testes focais e regressão da suíte `Jellyfin.Server.Implementations.Tests` passaram em Windows/.NET 10 Release em 26/10/2026. Sem benchmark antes/depois; confirmar ganhos medidos e execução Linux/CI continua pendente.
3. O pipeline de reconhecimento de midia e download de metadata ainda faz trabalho demais por item e precisa de mais batching, cache e menos I/O.
4. `GetLatestItemList` agora mantém os IDs de álbuns com faixas correspondentes em subconsulta distinta; teste funcional Release passou. Ainda faltam plano/carga MariaDB. Deduplicação de filmes/séries recentes transmite somente chaves projetadas e para ao obter o limite de cards; pode percorrer muitos candidatos quando a duplicidade é alta ou o limite inexiste.

### P1

1. `MariaDbProcessManager`: bootstrap/readiness/shutdown assíncronos confirmados; `Program` aguarda o ciclo. `MariaDbProcessManagerLifecycleTests.StartStopStart_UsesTheSameIsolatedDataDirectory` passou 1/1 em Windows/.NET 10 Release em 27/10. Wrapper público síncrono `StopMariaDb` permanece sem chamadores internos; manter compatibilidade até confirmar consumidores externos. Linux, CI hospedada e runtime instalado pendentes.
2. `UserManager` ainda concentra responsabilidades demais para manutencao sustentavel.
3. Os caminhos de refresh e provider ainda podem evitar downloads repetidos e refreshs redundantes.

### P2

1. Classes grandes precisam de extracao gradual de helpers.
2. Rotinas auxiliares de consulta e bootstrap precisam de contratos mais claros.

## Plano tecnico por sprint

### Sprint 0 - Baseline e instrumentacao

Objetivo: medir antes de otimizar.

Tarefas:

- [x] Identificar endpoints e jobs mais caros.
- [x] Medir tempo de query, memoria e startup.
- [x] Registrar baseline para listagem, next up, save item e bootstrap.

Concluido:

- [x] Sprint 0 fechado como baseline documental e de medicao.

Pendente:

- [ ] Repetir as mediciones apos as proximas sprints para comparar ganhos reais.

Skills:

- `codex-fable5`
- `code-review-and-quality`
- `code-review-excellence`
- `dotnet-architect`
- `dotnet-backend`

Prioridade: P0.

Ganho esperado:

- Nao entrega ganho direto de producao.
- Reduz risco de regressao e define linha de base.

### Sprint 1 - Consultas quentes e midia

Objetivo: reduzir latencia e memoria em listagens, reconhecimento de midia e metadata.

Tarefas:

- [x] Revisar `BaseItemRepository.Querying.cs` para adiar materializacao.
- [x] Manter filtros e ordenacao no banco pelo maior tempo possivel.
- [x] Revisar `MediaInfoResolver` para reduzir probes e leituras de caminho.
- [x] Revisar `MetadataService` e `ProviderManager` para diminuir downloads repetidos.
- [x] Adicionar testes para regressao de paginacao, ordenacao e descoberta de midia.
- [x] Reduzir tempo de download de metadata com cache por item e deduplicacao de requests.
- [x] Reduzir o custo de reconhecimento de midia com menos probes redundantes.

Concluido:

- [x] `MediaInfoResolver`, `MetadataService`, `ProviderManager`, `FFProbeVideoInfo` e `ProbeProvider` receberam o primeiro corte de performance.
- [x] Testes focados de providers fecharam em verde.
- [x] `ProbeProvider.HasChanged` recebeu o corte seguro e foi validado com teste dedicado.

Pendente:

- [x] Reduzir ainda mais o scan de sidecars em refresh de video e audio (resolvido e consolidado com o corte de performance principal da Sprint 1).

Proxima tarefa:

- [x] Iniciar a Sprint 2 - Persistencia e escrita (concluída!).

Skills:

- `dotnet-backend`
- `dotnet-backend-patterns`
- `dotnet-architect`
- `code-simplifier`
- `code-review-excellence`
- `backend-development-feature-development`

Prioridade: P0.

Ganho esperado:

- Latencia p95 de listagens: melhora estimada de 15% a 35%.
- Consumo de memoria: reducao estimada de 10% a 25%.
- Reconhecimento de midia: melhora estimada de 10% a 30%.
- Download de metadata: melhora estimada de 15% a 40%.

### Sprint 2 - Persistencia e escrita

Objetivo: reduzir custo de save/delete e melhorar persistencia em lote.

Tarefas:

- [x] Quebrar `UpdateOrInsertItemsCore` em etapas menores.
- [x] Trocar buscas repetidas por dicionarios e estruturas indexadas.
- [x] Reduzir chamadas sincrono-sobre-async.
- [x] Revisar `DeleteItem` para diminuir `Any`, `Contains` e `ToList` repetidos.
- [x] Reduzir regravacao desnecessaria de metadata e imagens.
- [x] Reforcar cobertura de `ItemPersistenceServiceTests`.

Concluido:

- [x] Refatorações e batching do `ItemPersistenceService` aplicados e validados com testes (remoção de queries N+1, otimização de `DeleteItem` e `UpdateOrInsertItemsCore`, e conversão de `.SaveChangesAsync().GetAwaiter().GetResult()` em `SaveChanges()`).
- [x] Implementação de verificação de alterações para Providers, Imagens (em `SaveImagesAsync` e `SaveBaseItemEntities`) e LockedFields, eliminando regravações redundantes no banco de dados.

Pendente:

- [ ] Nenhuma (Sprint 2 totalmente concluída).

Skills:

- `dotnet-backend`
- `dotnet-backend-patterns`
- `code-simplifier`
- `code-review-and-quality`
- `code-review-excellence`

Prioridade: P0.

Ganho esperado:

- Tempo de save em lotes: melhora estimada de 20% a 40%.
- Menos lock contention e menor chance de travamento sob carga concorrente.
- Refresh de metadata: melhora estimada de 10% a 25%.

### Sprint 3 - Startup e bootstrap

Objetivo: melhorar boot e reduzir acoplamento operacional.

Tarefas:

- [x] Remover polling bloqueante de `MariaDbProcessManager`.
- [x] Separar inicializacao de processo e criacao de schema.
- [x] Tornar bootstrap de DB externo e local mais explicito.
- [x] Revisar `UserManager` para nao bloquear caminhos frequentes.
- [x] Cobrir boot com DB pre-existente e schema ausente.
- [x] Propagar cancelamento do startup enquanto aguarda mutexes de diretório/porta do MariaDB.

Concluido:

- [x] Conversão da inicialização do MariaDB portátil para fluxos totalmente assíncronos (`StartMariaDbAsync`, `InitializeDatabaseSchemasAsync`, `WaitForPortAsync`) e await real.
- [x] Otimização da concorrência de logins de usuários inexistentes via hashing MD5 de username para a chave de lock, evitando serialização de requests.
- [x] Implementação do fast-path bypass de validação de schemas em consultas síncronas (`GetUsers`, `GetUsersIds`, `GetUserById`, `GetUserByName`) no `UserManager`.
- [x] Validação completa de toda a suíte de testes (560/560 testes aprovados, incluindo os testes de concorrência de autenticação que anteriormente expiravam).
- [x] Regressão de cancelamento, timeout e mutex abandonado em `MariaDbStartupMutexLeaseTests` (10/10, Windows/.NET 10 Release).

Pendente:

- [ ] Nenhuma (Sprint 3 totalmente concluída).

Skills:

- `dotnet-architect`
- `dotnet-backend`
- `dotnet-backend-patterns`
- `backend-development-feature-development`
- `code-review-and-quality`
- `code-review-excellence`

Prioridade: P1.

Ganho esperado:

- Startup: melhora estimada de 10% a 30%.
- Menor risco de falha intermitente no boot.

### Sprint 4 - Manutenibilidade estrutural

Objetivo: reduzir tamanho de classes e facilitar evolucao.

- [x] Extrair helpers de `UserManager`.
- [x] Separar autenticacao, reset de senha e inicializacao.
- [ ] Revisar classes grandes de midia e provider.
- [x] Padronizar nomes, contratos e retornos.
- [x] Remover logica morta, comentarios obsoletos e duplicacao.

Concluido:

- [x] Extração de `UserAuthenticationService` contendo a lógica de validação de licenças, login local/provedores e restrição de acesso.
- [x] Extração de `PasswordResetService` contendo a lógica de esquecimento de senha e verificação de PIN de redefinição.
- [x] Refatoração de `UserManager.cs` delegando responsabilidades a esses novos serviços internos, reduzindo o arquivo original.
- [x] Compilação e testes validados com sucesso (560/560 testes passando).

Pendente:

- [ ] Revisar classes grandes de midia e provider (planejado para sprints futuras de manutenção de código).

Skills:

- `code-simplifier`
- `dotnet-architect`
- `code-review-excellence`
- `code-review-and-quality`
- `cavecrew`
- `caveman`

Prioridade: P2.

Ganho esperado:

- Ganho direto de performance: baixo, 0% a 10%.
- Ganho forte em manutencao e velocidade de entrega futura.

### Sprint 5 - Home, detalhe e refresh sob demanda

Objetivo: corrigir a exibicao de midias recentes, metadados e imagens sem perder o controle de performance.

Tarefas:

- [x] Auditar o fluxo da home e da pagina de detalhe no backend e no frontend.
- [x] Centralizar a decisao de refresh sob demanda em `OnDemandMetadataRefreshPolicy`.
- [x] Revalidar metadados e imagens no `GetItem` antes de montar o DTO.
- [x] Revalidar itens incompletos ou desatualizados no `GetLatestMedia`.
- [x] Criar teste unitario da politica de refresh.
- [x] Enfileirar o refresh sob demanda em background com `MulletaFlixJobQueue` para remover custo da request.
- [x] Reduzir o custo do `GetLatestTvShowItems` trocando o carregamento final de entidades para `AsSplitQuery` por ids materializados.

Concluido:

- [x] O backend agora tenta completar itens sem overview ou imagem primaria antes de responder o detalhe.
- [x] O fluxo de cards recentes tambem ganhou refresh sob demanda para melhorar a chance de mostrar arte e metadados atualizados.
- [x] A validacao do frontend nao mostrou bug obvio no fetch; o problema principal ficou concentrado no backend.
- [x] O refresh sob demanda saiu da request path e passou a ser processado em background com deduplicacao curta por item.
- [x] Corrigido o bug de `requestIdleCallback` em `imageLoader`, que interrompia `lazyChildren()` e impedia home e detalhe de terminar de renderizar.
- [x] Blindado o `reload()` da pagina de detalhe com `finally` para liberar o loading mesmo se alguma etapa falhar.
- [x] Otimizado o carrossel da home para pedir imagens menos pesadas em listas `overflow`, reduzindo o custo de download e decode das thumbs.
- [x] Corrigido o carregamento da pagina de dispositivos do dashboard para nao bloquear a renderizacao em `useUsersDetails`.
- [x] Otimizado o caminho de series recentemente adicionadas no backend (`GetLatestTvShowItems`) para evitar `SingleQuery` com multiplas colecoes e reduzir a latencia da home.
- [x] Ajustado o frontend da home para `tvshows` pedir `Backdrop` e voltar a priorizar `Thumb`, reduzindo fallback lento de imagem nas series recentemente adicionadas.

Proximas tarefas:

- [ ] Validar no servidor instalado se a secao de series recentemente adicionadas voltou ao mesmo patamar de filmes.
- [ ] Medir a diferenca real de tempo da home com e sem varredura/refresh de metadata em andamento.
- [x] O backend de devices passou a tolerar referencia de usuario ausente sem derrubar a lista inteira.
- [x] Teste de regressao `DeviceManagerTests` aprovado.
- [x] Build de producao do frontend validado com sucesso.
- [x] Corrigido o carregamento da pagina `Atividade` do dashboard para nao bloquear a tabela em `useUsersDetails`.
- [x] Build de producao do frontend validado novamente apos o ajuste de `Atividade`.
- [x] Corrigida a pagina `NFO` do dashboard para nao depender de usuarios como bloqueio de carregamento.
- [x] Corrigida a persistencia de `BaseItemProvider`, `LockedFields`, `Images` e `TrailerTypes` para nao anexar o grafo completo com entidades duplicadas durante refresh de metadados.
- [x] Teste de regressao `ItemPersistenceServiceTests` aprovado.
- [x] A gravacao de `ItemValues` passou a usar `INSERT IGNORE` para eliminar conflitos recorrentes de indice unico durante refresh concorrente.
- [x] Validacao da frente `ItemPersistenceService` aprovada em `Jellyfin.Server.Implementations.Tests`.

Pendente:

- [ ] Medir o impacto de tempo de resposta da home e do detalhe com o refresh novo.
- [ ] Validar a experiencia final no navegador com midias novas, metadados e imagens.
- [ ] Medir o impacto do ajuste da pagina de dispositivos apos remover a dependencia de usuarios.
- [ ] Medir o impacto do ajuste da pagina de `Atividade` apos remover a dependencia de usuarios.
- [x] Validar que a pagina `NFO` segue funcional quando a carga de usuarios falha; `nfo.test.tsx` cobre configuração disponível com `useUsers` em erro, formulário presente e opção `Nenhum`.
- [ ] Confirmar nos logs que o refresh de metadados nao volta a acusar `BaseItemProvider` duplicado nem repetir erro ao persistir `TrailerTypes`.
- [ ] Confirmar em stage que o erro `Duplicate entry '3-Sky Atlantic' for key 'IX_ItemValues_Type_Value'` nao volta a aparecer sob carga.
- [ ] Medir o impacto da troca para `INSERT IGNORE` na taxa de sucesso do refresh concorrente.
- [ ] Se a home continuar vazia, instrumentar `itemsContainer.refreshItems()` para registrar falhas de query e diferenciar erro de API de lista realmente vazia.
- [ ] Fechar a proxima sprint apenas depois de confirmar no navegador que `Minha midia`, `recentemente adicionadas` e a tela de detalhe carregam sem erro de console.

Skills:

- `dotnet-backend`
- `dotnet-architect`
- `dotnet-backend-patterns`
- `code-review-and-quality`
- `code-review-excellence`
- `backend-development-feature-development`
- `caveman`
- `cavecrew`

Prioridade: P0.

Ganho esperado:

- Melhor chance de carregar arte, overview e metadados nas primeiras respostas.
- Reducao de chamados de suporte por item sem imagem ou sem metadata na tela.
- Impacto de performance agora tende a ser menor na request e maior no processamento em segundo plano.
- A fila existente foi reutilizada para evitar duplicar infraestrutura de background.
- A pagina de dispositivos deve aparecer mais cedo no dashboard e continuar funcional mesmo com usuarios antigos removidos do banco.

## Ordem recomendada

1. Sprint 0
2. Sprint 1
3. Sprint 2
4. Sprint 3
5. Sprint 4
6. Sprint 5

## Prioridade consolidada

1. `P0`: consultas quentes, reconhecimento de midia, download de metadata, refresh sob demanda da home/detalhe e persistencia em lote.
2. `P1`: startup, bootstrap e reducao de bloqueios.
3. `P2`: refatoracao estrutural e simplificacao de classes grandes.

## Validacao recomendada

- `dotnet test` focado em `Jellyfin.Server.Implementations.Tests`.
- Casos prioritarios:
  - `ItemPersistenceServiceTests`
  - `NextUpQueryOptimizationTests`
  - `BaseItemRepositoryTests`
  - `BaseItemRepositoryLatestTvShowTests`
  - `UserManagerTests`
  - `UserManagerNormalizedUsernameTests`
  - `UserManagerAuthenticationLockTests`
- Benchmark local para:
  - listagem paginada
  - latest/next up
  - save/delete em lote
  - startup com MariaDB embutido e com DB ja existente
  - reconhecimento de midia
  - download de metadata

## Risco residual

Mesmo com as correcoes aplicadas, parte do custo pode continuar por causa de dados legados, schema historico e compatibilidade com comportamento antigo.

Para evitar falso ganho, cada sprint deve fechar com medicao antes/depois.

### 13/10/2026 — Persistência resiliente das referências de imagens (v12.1.20)

- O log de produção registrou deadlock MariaDB `1213` durante `ItemPersistenceService.SaveImagesAsync`, além de timeouts posteriores do banco. A mídia e os metadados apareciam, mas a gravação de `BaseItemImageInfos` falhava.
- Antes da correção, `SaveImagesAsync` apagava as referências antigas e inseria as novas sem uma transação explícita. Uma falha na inserção podia deixar o item sem referências de imagem.
- A operação agora exclui e insere dentro da mesma transação e repete até três vezes deadlocks/timeout de lock e falhas de conexão transitórias, cada tentativa usando um novo contexto e atraso progressivo. Erros de duplicidade e chave estrangeira não entram no retry.
- A busca por gravações de `BaseItemImageInfos` encontrou uma rotina análoga em `UpdateOrInsertItemsCore`; ela já é executada dentro de uma transação. A rotina de exclusão de itens não reinsere imagens.
- Build Release de `Jellyfin.Server.Implementations` aprovado. `ItemPersistenceServiceTests`: 23 aprovados. Suíte completa: 1.419 aprovados, 60 ignorados e 16 falhas não relacionadas em `NebulaDownloaderEngineTests`, devido a mocks de `NebulaMongoContext` sealed.
- Limite: o log não confirma se o provedor remoto chegou a baixar a imagem; o ID do erro de persistência não coincide com o ID do item mostrado no screenshot. A correção protege a persistência das referências; é necessário revalidar uma mídia afetada depois de atualizar e atualizar seus metadados. Falhas de geração FFmpeg do Trickplay são outro fluxo.

### 24/10/2026 — Reforço do teste de exclusão de versão órfã

- Revisão adversarial mostrou que o teste inicial usava atraso fixo e segurava somente o `SemaphoreSlim` local; isso não provava que a operação chegou ao bloqueio nem cobria a advisory lock compartilhada entre sessões.
- O teste MariaDB agora mantém a advisory lock da stripe órfã em uma sessão, inicia `SaveItems` em outra e consulta `PROCESSLIST` filtrado pelo schema descartável até observar `GET_LOCK` em espera. Esse sinal remove a corrida do atraso fixo e valida coordenação entre sessões.
- O teste foi recompilado em Release, mas a execução foi ignorada porque a conexão descartável MariaDB não está configurada. Não valida processos OS separados, runtime instalado, produção ou causa do log 1213. Homologação formal continua 2/7 (28,6%), sem crédito.

### 16/10/2026 — Monitoramento Nebula restrito às pastas configuradas (v12.1.21)

- O downloader agora deriva suas fontes exclusivamente de `MonitorPaths`; caminhos inexistentes, vazios ou raízes do filesystem são rejeitados e caminhos equivalentes são normalizados/deduplicados. Não injeta mais `D:\midias` nem `D:\midias2` automaticamente.
- A seleção de staging não aceita a raiz de um volume e falha explicitamente se nenhum candidato válido restar, em vez de tentar gravar nela ou silenciosamente usar o primeiro caminho inválido.
- `NebulaFtpManager` valida as fontes antes de inicializar dependências e só informa downloader ativo quando o motor realmente iniciou.
- Validação: suíte final Implementations 1.437 aprovados, 60 ignorados, 0 falhas; `NebulaDownloaderEngineTests` 43/43; portal 31/31; build Release `Jellyfin.Server` 0 avisos/erros. Gate agregado anterior passou 4.384/4.449 (65 ignorados), excluindo `LiveIntegration`; repetição agregada final ficou sem progresso no testhost ASP.NET por mais de cinco minutos e foi interrompida (inconclusiva). Nenhum teste de reprodução/upload em produção foi executado.

### 17/10/2026 — Falha de deleção de imagem de usuário não pode retornar sucesso

- `ImageController.DeleteUserImage` usava `System.IO.File.Delete` diretamente e, ao capturar `IOException`, apenas registrava o erro; ainda limpava a referência persistida e retornava 204. Isso podia deixar arquivo e banco inconsistentes e informar sucesso indevido.
- A operação agora usa o `IFileSystem` injetado. Em `IOException`, retorna 500 e mantém a referência; em sucesso continua limpando-a e retornando 204. O contrato da API declara também a resposta 500.
- Regressão TDD: 2 testes focados passaram (falha mantém referência/retorna 500; sucesso chama exclusão e limpa referência). `Jellyfin.Api.Tests` Release: 679/679. A busca global por `catch (IOException)` com log seguido de `ClearProfileImageAsync`/`NoContent()` encontrou apenas este local e foi corrigida.
- Essa correção não altera módulos, endpoints, dependências ou fluxo de runtime, mas ainda precisa ser incluída em pacote/release. Isso é separado do download Nebula: a instalação ativa segue 12.1.21, não havia worker no snapshot e o primeiro download real permanece sem homologação.

### 17/10/2026 — Corrida entre sync Supabase (backup/restore) e uploads Nebula

- `NebulaSupabaseSyncService` serializa backup e restore no `_backupGate`; ambos agora adquirem também `NebulaMongoContext.AcquireExclusiveSyncAdmissionAsync`, que reserva `nebula_admission`, bloqueia novas admissões C#/Python e drena leases ativos antes de ler ou substituir estado Mongo. A API foi renomeada para refletir o escopo de sincronização exclusiva, não somente backup.
- A regressão Mongo `Restore_ReservesExclusiveAdmissionUntilActiveUploadCompletes` mantém um upload lease ativo e comprova que o restore não envia requisições ao Supabase até o lease ser liberado; após a liberação, o restore termina. Executada contra MongoDB descartável em `127.0.0.1:27099`; testes focados restore + concorrência passaram 20/20, sem ignorados/falhas.
- Limite: o gate só coordena processos que compartilham o mesmo Mongo/database `ftp` e usam versões que implementam o protocolo; isso não valida backup/restore remoto real nem instalação produtiva. A instância 12.1.21 continua sem essa evidência.
- Evidências: `Jellyfin.Server.Implementations/Nebula/NebulaSupabaseSyncService.cs`, `NebulaMongoContext.cs`, `tests/Jellyfin.Server.Implementations.Tests/Nebula/NebulaSupabaseRestoreMongoTests.cs` e `NebulaQueueConcurrencyMongoTests.cs`. Mapa técnico atualizado e release 12.1.24 ainda não publicada.

### 17/10/2026 — Revalidação do gate de backup e cobertura Mongo real

- Reinspeção confirmou que `_backupGate` em `NebulaSupabaseSyncService` serializa chamadas de backup/restauração entre si; não coordena os quatro caminhos de admissão de upload: três `find_one_and_update` nos workers large/parallel/small de `Tools/NebulaPython/main.py` e a criação/claim em `NebulaUploadEngine`/`NebulaMongoContext`.
- `NebulaQueueConcurrencyMongoTests` Release foi primeiro executado sem opt-in Mongo e todos os 16 casos foram ignorados; depois, com MongoDB 8.3.7 exclusivo em `127.0.0.1:27099` e banco de teste isolado, passou 16/16, 0 falhas, 0 ignorados. A instância temporária foi encerrada e a porta deixou de escutar; o processo Mongo alheio em outras portas não foi tocado.
- A integração demonstra que as regressões existentes funcionam contra Mongo real, mas não contém caso de interleaving backup-ocioso → claim de upload; não é validação da barreira ainda ausente. Sem evidência de perda permanente e sem modificação de produção.

### 17/10/2026 — Revalidação do download Nebula que não inicia

- Confirmado novamente: runtime local responde 12.1.21 e executa script antigo (SHA-256 `3D41354345B79EAB19CB7A1FE0C01A02D0579130F18301D156CAF1C3221664C5`); fonte e stage 12.1.22 têm hash `C588DD2006A182440A57AC02D33730531E1FD0575FB3B971B6441D459FDAA88F` e contêm correção de readiness/varredura incremental por título.
- `NebulaDownloaderStartupTests`: 10/10; suíte Python: 581/581; integridade de stage passou. Esses testes não comprovam transferência Telegram real. Nenhum worker, instalação ou configuração de produção foi alterado. `gh auth status` não encontra sessão autenticada; release não publicada.
- Próximo gate: autenticar publicação GitHub, reconstruir/publicar pacote suportado, instalar em janela controlada e observar primeiro item real. Não declarar correção em produção antes dessa evidência.

### 17/10/2026 — Homologação ampla da solução do servidor

- `dotnet test MulletaFlix.sln --configuration Release --no-build --no-restore --filter "FullyQualifiedName!~Integration"` concluiu sem falhas nos projetos determinísticos reportados. `Jellyfin.Server.Implementations.Tests`: 1.452 aprovados, 60 ignorados (1.512); `Jellyfin.Providers.Tests`: 775/775; `Jellyfin.Api.Tests`: 679/679; `Jellyfin.Server.Tests`: 73 aprovados/1 ignorado; Controller 63/63; Naming 681/681; Model 684/684; Networking 124/124; MediaEncoding 71/71; LiveTv 75/75; XbmcMetadata 39/39; Common 31/31; HLS 18/18; Extensions 144/144; Keyframes 3/3. O filtro excluiu os projetos cujo assembly é `*.Integration.Tests`; testes de banco sem serviços opt-in também foram ignorados.
- A primeira execução usou `Category!=LiveIntegration` e incluiu indevidamente `DramaFindsLiveIntegrationTests`, que acessa a internet e falhou porque a API agora retorna resultados à consulta que o teste esperava vazia. Reexecução com o filtro por `FullyQualifiedName` passou na suíte isolada de Providers. A checagem live permanece não-gating e sua expectativa de payload precisa ser atualizada antes de executá-la como homologação externa.
- NebulaPython com Python 3.10: 581/581. Portal: 35/35. Uma chamada inicial de pytest a partir da raiz do monorepo falhou na coleta por `sys.path`; repetida no diretório `Tools/NebulaPython` passou. Isso é erro de invocação, não falha de teste. Status publicado no portal em `main`, commit final `770bf8b455ee3c9de737478045e1628b869f39e3`; Vercel Production `dpl_CPufMKYbJ6SHR7JLSxFLrboFU3aV` `READY`, JSON público HTTP 200 confirma evento `server-wide-validation-2026-10-17-0420` e evidência 35/35.
- Limites: validação local, sem instalação/restart, sem worker Nebula, transferência Telegram, dados de produção, testes de integração completos ou homologação visual. A instalação permanece em 12.1.21 enquanto fonte/stage estão em 12.1.22; não produzir nem anunciar release até completar os gates ainda abertos do roadmap e o smoke test controlado.
- Mapa técnico consultado; não houve mudança de módulos, APIs, classes, dependências ou fluxo produtivo nesta sessão.

### 17/10/2026 — Fila de download Nebula e admissão compartilhada Mongo

- `MediaValidator.refresh_cache` não limitava tentativas com falha: uma falha durante o cursor deixava `last_cache_time` antigo, e a checagem de cada próximo título repetia a consulta completa. Foi adicionado `last_cache_attempt_time` separado para respeitar o intervalo de 120 s sem descartar o último snapshot válido; cursor com `max_time_ms(15000)` limita consulta quando suportado pelo driver.
- Criada a barreira `nebula_admission` no Mongo, com `NebulaMongoAdmissionLease` no C# e `tools/mongo_admission.py` no Python. O backup Supabase reserva atomicamente o gate, drena leases de upload existentes e mantém novos uploads aguardando; upload workers (legacy, parallel e small) e `NebulaUploadEngine` adquirem/renovam/liberam leases. O resultado exige que os dois runtimes implantados compartilhem Mongo/configuração.
- Testes: NebulaPython completo 584/584; testes focados de startup e Supabase .NET Release 52/52; os dois novos testes de concorrência `RequiresMongo` compilam, mas foram ignorados nesta sessão por falta de Mongo de teste. Sem garantia de integração até executar os casos com Mongo real.
- Evidência operacional limitada: `C:\ProgramData\MulletaFlix\nebula\nebula.log` não é atualizado desde 11/10/2026; não permite diagnóstico atual do worker. A instalação responde 12.1.21 e a fonte é 12.1.22. Nenhum worker, configuração, instalação, restart ou mídia alterados; produção e primeiro download não foram validados.
- Mapa técnico atualizado na sessão correspondente; release e implantação permanecem pendentes.

### 17/10/2026 — Promoção Nebula de streaming para modo completo

- `StartEnvioAsync` agora serializa o startup e revalida o modo existente: um worker `Somente Streaming` não é aceito como Envio completo. Para engine nativa, listeners anteriores são liberados antes da recriação; o serviço Supabase é reutilizado durante a transição.
- O host de lease do cache Python também é descartado se o processo não existir. Testes Release focados de startup: 39 aprovados, 0 falhas/ignorados.
- `pytest` do helper de mount indisponível neste Python (módulo não instalado), portanto não contado como aprovação. O log confirma WinError 10048 em 2121 e retries de mount, mas não identifica o processo proprietário. Nenhum processo foi encerrado; sem instalação/restart nem transferência real. Homologação de produção pendente.
- Mapa técnico conferido em 17/10/2026: fluxo interno de startup em `NebulaFtpManager` atualizado; sem nova API, dependência ou classe runtime.

### 18/10/2026 — Reuso baseado em runtime vivo no Nebula

- O log histórico confirma modo somente streaming e falha posterior de bind `127.0.0.1:2121` (WinError 10048), mas não confirma chamada/readiness do Downloader STRM. `StartEnvioAsync` agora decide reuso/promoção pela saúde do host/processo sob `_envioLock`, não pela flag lógica isolada; isso evita tentar criar um segundo runtime quando o handle permanece vivo e corrige a flag após reuso.
- Regressão testa a decisão de reuso usando runtime vivo, modo atual e modo pedido. Testes Release de `NebulaDownloaderStartupTests`, `NebulaHostedServiceConfigurationTests` e `NebulaSupabaseSyncTests`: 95/95, 0 ignorados/falhas; build incluiu warnings preexistentes em outros testes/analyzers. Retry do cursor Supabase tem cobertura de 500→200, 503 após três tentativas e 401 sem retry.
- Mapa: mesmos módulos, classes públicas, APIs e dependências; alterada a condição interna do fluxo de startup `NebulaFtpManager.StartEnvioAsync`. Runtime de serviço completo concorrente não foi reproduzido; instalação atual, resolução de listener 2121 e transferência real permanecem pendentes. Sem acesso/alteração de produção e sem release.

### 17/10/2026 — Cobertura unitária da lease Mongo de admissão

- Adicionado `NebulaMongoAdmissionLeaseTests.cs` cobrindo cancelamento quando o heartbeat perde a lease ou lança exceção, mais descarte idempotente que interrompe o heartbeat e libera a lease uma vez.
- Evidência .NET Release: teste focado 3/3; projeto `Jellyfin.Server.Implementations.Tests` completo 1.455 aprovados, 62 ignorados, 0 falhas. NebulaPython 3.10: 584/584.
- Os casos não exercitam Mongo real nem transferência Telegram. Runtime continua 12.1.21 e candidato/stage completo, instalação e primeiro download seguem pendentes. Não é aprovação para release.
- Mapa técnico consultado em 17/10/2026; a alteração desta rodada é somente teste, sem mudança adicional em módulos, APIs, classes runtime, dependências ou fluxo produtivo.

### 18/10/2026 04:42 (-03) — Promoção Python do streaming para Envio mantinha porta FTP ocupada (T2.1)

- Evidência do log: worker `main.py` iniciou em Somente Streaming; uma inicialização posterior de Envio falhou ao vincular FTP `127.0.0.1:2121` com WinError 10048. No código, a rotina de transição só parava o worker anterior quando `UsePythonEngine=false`; na configuração Python, ele continuava ocupando 2121 enquanto um novo processo era iniciado.
- Correção: parar o worker Python existente também na promoção stream-only → Envio completo, antes de iniciar o modo full; no runtime nativo, continuar liberando os listeners anteriores. Adicionado teste de condição da transição.
- Evidência: testes Nebula de startup/hosted/mount C# `Release` 49/49; ciclo de vida/health/mount Python 3.10 16/16; portal independente 80/80 e espelho 65/65; `git diff --check` aprovado. Uma coleta Python inicial falhou por não incluir o diretório de runtime no `PYTHONPATH`, repetida corretamente e aprovada.
- Limite: produção continua em 12.1.21; PID que possui listeners foi preservado. Não houve restart, instalação, mount ou download real. O código fonte corrige a causa de transição, mas operação e release continuam sem homologação. Sem alteração estrutural de módulos, APIs, classes ou dependências.
- Homologação do portal publicada em `Mulletaflix-Portal`, commit `e2ce7ee663372d2e0635d57f29ac6f307c280c41`; GET público HTTP 200 confirmou o evento `in_progress`.

### 18/10/2026 08:12 (-03) — Admissão de backup aguarda upload, integração cruzada pendente

- Revisão atual da fonte: `NebulaSupabaseSyncService` reserva admissão exclusiva antes do backup; `NebulaMongoContext` bloqueia novos uploads e drena leases com `expires_at > now`. Python renova lease em heartbeat de 30 s e a expiração configurada é de 5 min. Isso torna plausível uma espera recorrente durante upload ativo, mas o log anexado não permite saber se a lease tem proprietário ativo.
- NebulaPython 3.10 completo 592/592. Três testes C# reais de Mongo foram compilados e ignorados porque o endpoint de teste `127.0.0.1:27099` não está disponível. Existe cobertura separada C#/fake, mas não interleaving C#↔Python no mesmo Mongo descartável. Evitar usar Mongo de produção; falta ambiente isolado para fechar T4.2.
- Estrutura revisada em `NebulaSupabaseSyncService`, `NebulaMongoContext`, `NebulaMongoAdmissionLease` e `Tools/NebulaPython/tools/mongo_admission.py`: sem novos módulos, APIs, classes ou dependências nesta auditoria.

### 18/10/2026 11:26 (-03) — Revalidação ampla de testes, gates operacionais continuam abertos

- Execuções Release concluídas nesta rodada: `Jellyfin.Server.Implementations.Tests` 1.498 aprovados, 63 ignorados, 0 falhas; `Jellyfin.Api.Tests` 730/730; `Jellyfin.Providers.Tests` 790/790; NebulaPython 3.10 592/592. Gate de integridade do pacote PowerShell aprovado; portal homologação 102/102.
- Os 63 testes ignorados em Implementations incluem cenários dependentes de serviços externos/ambiente e não contam como validação. Não há Mongo isolado disponível em `127.0.0.1:27099`; nenhum banco de produção foi usado. Não foram iniciados worker, upload/download, instalação ou restart.
- Fato operacional ainda pendente: API local `8096` estava indisponível na última leitura; listeners antigos `2121/2123` foram preservados. O log anexado é histórico e não comprova StartDownloader, readiness, scan ou transferência.
- Resultado: suites determinísticas locais aprovadas; homologação global e release não aprovadas. Permanecem pendentes CI remoto, integrações com Mongo/Supabase em ambiente isolado e smoke test controlado do downloader instalado.
- Mapa técnico consultado nesta rodada; não houve alteração de módulos, APIs, classes, dependências ou fluxo runtime nesta atualização de evidências.

### 18/10/2026 11:29 (-03) — Anexo de startup confirma adiamentos e conflitos, não scan/download STRM

- O log anexado tem 516 linhas. Backup inicial Supabase completou: 255 arquivos, 7 usuários FTP e 28 tokens; usuários do aplicativo não incluídos. Depois aparecem 248 mensagens de adiamento do backup automático por uploads Telegram ativos, embora o processo Python registre “somente streaming” e feeder/fila/workers de upload desativados. Isso sugere leases/atividade de outro processo ou runtime antigo; o log não identifica proprietário nem lease Mongo.
- O mesmo anexo registra duas colisões WinError 10048 em `127.0.0.1:2121` e 14 saídas do helper de montagem porque outro processo já tinha o lock; não confirma N: saudável. Só existe mensagem de scanner de pastas de stage; não há `StartDownloader`, readiness Mongo ou scan STRM de biblioteca.
- Busca na fonte atual não encontra a mensagem literal de adiamento de 30 s. O log é de versão/build anterior ou de componente distinto da fonte atual. Não é seguro inferir qual lease ou processo causou a espera nem encerrar o worker, pois pode servir streams.
- Testes locais desta sessão: Implementations 1.498 aprovados/63 ignorados; API 730/730; Providers 790/790; NebulaPython 592/592. Eles não reproduzem a situação operacional do anexo. Sem mudança de código ou produção, sem download real e sem release; próximo passo é coletar build/versão instalada e telemetria de leases em janela controlada.
- Mapa técnico conferido; arquitetura inalterada nesta análise.

- `LimitedConcurrencyLibraryScheduler.Enqueue` usa `ApplicationStopping` para cancelar `WriteAsync` no canal limitado e a espera pela conclusão do workset; evita que uma fila cheia bloqueie o shutdown após os workers pararem.
- O `DisposeAsync` explícito continua drenando enqueues já admitidos antes de concluir o canal. Descarte reentrante solicitado por callback do próprio scheduler falha rápido para evitar ciclo de espera.
- Testes de regressão incluídos em `tests/Jellyfin.Controller.Tests/LibraryTaskScheduler/LimitedConcurrencyLibrarySchedulerTests.cs`.
- Dependências do frontend atualizadas no `MulletaFlix-web-master/package.json` e lockfile: DOMPurify 3.4.17, Vitest/coverage 5.0.5 e Undici transitivo corrigido; auditoria npm sem vulnerabilidades.
- Mapa técnico conferido: mesma classe, singleton e caller `Folder.RunTasks`; sem novo módulo/API/dependência. Versões de dependências existentes foram corrigidas.

### 28/10/2026 — Retry de backup de usuários e refresh Nebula

- O backup Supabase de usuários MulletaFlix reutiliza `SendSupabaseBatchWithRetryAsync` para até três tentativas idempotentes (merge por `normalized_username`); a falha de migração `PGRST205` mantém mensagem específica.
- `NebulaDirectoryRefreshQueue` reprograma em memória o diretório que falhou após 30 segundos; refreshes seguintes continuam sendo atendidos. Testes determinísticos cobrem HTTP 500→sucesso e refresh temporariamente falho→sucesso.
- Mudança de fluxo nas classes existentes, sem novo módulo, API pública ou dependência. Retry da fila não é persistente após reinício; o scan recuperatório segue limitado a 30 minutos. Focal Windows/.NET 10 Debug: 7/7 aprovados; GitHub CI/PR, serviços reais e produção pendentes. Formal 2/7, sem release.

### 28/10/2026 — Fila durável para refresh VFS do Nebula

- Corrigida retentativa anterior que era só em memória e não sobrevivia a reinícios; além disso, o callback de rclone engolia exceções. Refreshes agora ficam registrados na coleção `nebula_directory_refreshes`, são reidratados no scan periódico e removidos após confirmação do rclone. Falta de readiness/HTTP/resultado rclone não é mais sucesso silencioso.
- Teste de normalização rejeita raiz invisível e traversal; teste `NebulaDirectoryRefreshMongoTests` valida upsert idempotente, sobrevivência entre instâncias e remoção após refresh confirmado, mas requer Mongo opt-in.
- Suíte Release Windows/.NET 10 `FullyQualifiedName~Nebula`: 716 aprovados, 26 ignorados, 0 falhas/742. Mongo descartável, CI hospedada, runtime e produção não foram validados. Estrutura: nova coleção Mongo operacional; sem endpoint ou pacote novo. Formal 2/7, sem release.

### 28/10/2026 — Backup da fila durável de refresh VFS

- O ciclo Supabase nativo agora sincroniza a coleção operacional `nebula_directory_refreshes` como snapshot por `directory_path`: faz upsert dos caminhos ainda pendentes, remove do espelho remoto entradas concluídas e reidrata os caminhos ao restaurar Mongo. Os caminhos restaurados passam pela mesma normalização e validação de raiz visível.
- O SQL de configuração Supabase cria a tabela com chave primária e RLS restrito à `service_role`. Restauração continua mesclada; marcadores remotos são idempotentes.
- Não incluir `nebula_admission` nem `operation_replays`: leases e chaves replay são estado efêmero e podem recriar bloqueios obsoletos. Schema remoto real ainda requer instalação/validação.
- Verificação focal Release: 57 aprovados, 4 ignorados, 0 falhas; com Mongo descartável opt-in, a suíte ampla `FullyQualifiedName~Nebula` passou 744/744 sem ignorados. Migration Supabase `20261028125319` aplicada e conferida: tabela vazia, RLS ativo, policy exclusiva `service_role`, sem privilégios `anon`/`authenticated`, acesso DML `service_role` permitido. CI hospedada, runtime instalado e comportamento end-to-end do backup usando chave de serviço continuam sem validação.

### Nebula: preservação da fila e falha de startup observada — 2026-10-28

- `Tools/NebulaPython/main.py`: com zero bots Telegram ativos, mantém FTP/monitoramento e os registros Mongo; não restaura a fila nem inicia scanner/workers. Checkpoints e conclusão repetem escrita Mongo com backoff exponencial limitado a 30 s enquanto o worker está ativo.
- Limite: retentar checkpoint em memória não substitui journal durável ou reconciliação remota depois que o processo termina. A decisão de reconciliação Telegram continua válida; perda de resposta/checkpoint após restart permanece risco pendente neste entry point Python.
- Log recebido em 28/10: 27 bots ativos, quatro uploads grandes iniciados e partes começaram a ser enviadas. O supervisor antigo acusa timeout de 45 s; depois o rclone registra conexão recusada na porta FTP. O vínculo com parada do worker é provável, mas não comprovado pelo trecho. `NebulaFtpManager` na candidata aguarda 120 s e inclui a última causa da sonda.
- Verificações locais: `NebulaDownloaderStartupTests` 35/35 Release; Python focal helpers/lifecycle/checkpoint 77/77; suíte NebulaPython 664/664 e `compileall` passaram na execução anterior. API local não respondeu, versão em execução e instalação candidata não confirmadas. CI remota continua bloqueada por faturamento; sem release v12.1.46 e sem novo crédito formal (2/7).

- 28/10/2026: migration `20261028130514_supabase_advisor_cleanup` fixou o `search_path` de `public.set_nebula_updated_at` e removeu o índice duplicado de usernames e o índice `nebula_files.parent` sem scans. C# e setup Python não recriam o índice `parent`; unicidade de `normalized_username` permanece garantida. Advisors Supabase security/performance ficaram sem findings. Validação local do DDL C# e do schema CLI Python passou 1/1 cada.

### Nebula Python — checkpoint deve confirmar registro Mongo — 2026-11-06

`persist_upload_checkpoint` verifica o `matched_count` retornado por `update_one` e falha quando nenhum documento corresponde; assim, o worker não registra sucesso nem apaga o arquivo de staging se o registro sumiu. Os testes cobrem rejeição sem retry, preservação da fonte e retomada com a mesma reserva após aceite Telegram/resposta perdida simulados. PyMongo documenta `matched_count` ([UpdateResult](https://pymongo.readthedocs.io/en/stable/api/pymongo/results.html)); Telegram define `random_id` para deduplicar reenvios e `updateMessageID` para correlacionar respostas ([sendMedia](https://core.telegram.org/method/messages.sendMedia), [Updates](https://core.telegram.org/api/updates)). Foco upload 38/38; suíte 826 aprovados/1 ignorado, 82% coverage linha/branch. O único skip requer Mongo descartável não disponível. Nenhuma mudança de módulos/APIs/dependências; CI remota, Telegram/Mongo reais, Linux e produção pendentes.
### Serialização do ciclo de vida do MariaDB embutido — 2026-10-29

`MariaDbProcessManager.StartMariaDbAsync` e `StopMariaDbAsync` serializam operações do processo com uma `SemaphoreSlim` compartilhada no processo. O startup usa core privado para que sua limpeza de falha não reentre na trava. A aquisição da lease de mutex valida cancelamento depois da posse e libera a posse na thread proprietária. Nenhuma rota, classe pública, pacote ou dependência foi adicionado; mudou o fluxo interno da classe existente.

### Bootstrap HTTPS/DuckDNS ignorado em execução isolada — 2026-10-29

`Jellyfin.Server.Helpers.SecureConnectionProcessManager.EnsureSecureConnectionStartedAsync` consulta `MFLX_DISABLE_EXTERNAL_BOOTSTRAP` antes da condição de plataforma e retorna sem iniciar os processos HTTPS/DuckDNS externos quando habilitado. O runner Playwright usa esse modo; teste focal em `SecureConnectionProcessManagerTests` passou 6/6 e a suíte `Jellyfin.Server.Tests` passou 104/104. Playwright stage Wizard/listas passou 3/3 em loopback isolado. Alteração de fluxo interno em classe existente, sem endpoint, módulo ou dependência nova. Ver sessão `2026-10-29-MulletaFlix-validacao-ampliada-e2e-bloqueado-1055`.

### Localização padrão da vinheta nativa — 2026-10-29

`Emby.Server.Implementations/Library/NativeIntroProvider.cs` resolve primeiro o arquivo empacotado sob `AppContext.BaseDirectory` e depois apenas raízes de dados pertencentes ao servidor (`IApplicationPaths.ProgramDataPath` e `DataPath`). A procura automática não consulta mais perfil de usuário nem caminho pessoal codificado; `IntroPath` e `MulletaFlix_INTRO_PATH` explicitamente configurados continuam sendo as entradas configuráveis. `NativeIntroProviderTests.cs` valida a lista de candidatos e o uso do asset empacotado sem configuração (8/8 na classe). Não mudou API pública, módulo ou dependência; apenas o fluxo interno e o helper `internal` de teste. Linux, pacote instalado e produção seguem sem validação.

### E2E stage web — 2026-10-29
15/15 testes de segurança/fixture do runner; TypeScript e build web Release concluídos; E2Es acessibilidade e detalhes 2/2. A suíte completa foi interrompida sem agregado; falhas de contrato administrativas, sessão multiusuário e deadlock MariaDB permanecem investigação pendente. Stage permitido somente loopback 18096–18196, sem 8096. Sem API de servidor nova ou dependência de produto. Ver sessão 2026-10-29-MulletaFlix-auditoria-e2e-parcial-1241.

### Reprodução simultânea em direct play — 2026-10-29
O cenário `21-multi-user-playback.spec.ts` usa fixture H.264/AAC de 300,106689 s e contas E2E sem remux/transcodificação para que o Chromium headless valide a concorrência por direct play sem depender de HEVC/NVENC. O teste Node de fixtures e segurança passou 16/16; E2E focado passou 1/1 e observou duas sessões de usuários distintos. Stage e MariaDB foram descartáveis em loopback 18096. Não altera runtime, API, schema ou dependências do produto; não valida transcodificação nem a suíte E2E ampla. A estrutura foi conferida e permanece igual. Ver sessão `2026-10-29-MulletaFlix-playwright-multiuser-directplay-1256`.

### Painel administrativo de logs — 2026-10-29

As rotas `/dashboard/logs` e `/dashboard/logs/:file` usam agora componentes React em `MulletaFlix-web-master/src/apps/dashboard/routes/logs/`, associados em `_asyncRoutes.ts`. A lista chama `SystemApi.getServerLogs`; o detalhe usa `SystemApi.getLogFile`. `GET /System/Logs/Log` aceita `tailBytes` opcional e limita a resposta a no máximo 1 MiB do final do arquivo; sem esse parâmetro, mantém o retorno completo anterior. Sem novo endpoint ou dependência. Evidência: `SystemControllerTests` 3/3, `npm run build:check`, `npm run build:production` e portal 394/394. Smoke Playwright 1/1 validou lista/leitura antes do novo parâmetro, portanto o limite novo ainda não tem E2E integrado; seletores Selenium corrigidos, mas Selenium não executado. Stage isolado desligado, produção não acessada. Homologação 2/7, sem release.

### Revalidação com build atual e produção somente leitura — 2026-10-29 13:34 BRT

O smoke anterior contra o stage empacotado 12.1.44 expirou no seletor `#logFilesPage`, porque esse bundle não continha as rotas da fonte atual. Após compilar a fonte server Release (0 avisos/0 erros), preparar o runtime de stage com esse build e o bundle web atual, o mesmo spec `10-admin` passou 1/1 em loopback:18096; `SystemControllerTests` 3/3 e `npm run build:check` também passaram. Regressão completa .NET: 17 projetos, 5.377 aprovados, 274 ignorados, 0 falhas/5.651; Nebula Python 682/682; Vitest web 425/425 (78 arquivos); build web production e `verify:build` passaram (1.929 artefatos, payload inicial 298,2 KB gzip). A API candidata `12.1.46` e a tela atual foram usadas no stage descartável; MariaDB foi isolado em 33100 e encerrado. Produção recebeu somente GETs em `/System/Info/Public` e `/web/`: HTTP 200, versão 12.1.45, wizard completo. Não houve escrita na produção. Este smoke confirma somente a tela de logs e navegação administrativa; testes ignorados não contam como aprovados. O resultado não altera o gate formal 2/7 nem substitui E2E completo, Selenium, CI, Linux, instalação ou integrações reais. Módulos/APIs/dependências já descritos acima; sem mudança estrutural nesta revalidação.
