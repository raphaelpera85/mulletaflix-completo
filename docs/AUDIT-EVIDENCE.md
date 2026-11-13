# Matriz de evidências da auditoria

## Atualizador Windows fail-closed — 2026-10-29 08:14 BRT

- O helper agora recusa substituir arquivos se o PID antigo continuar vivo após o limite de espera. Depois do reinício, serviço `Running`/processo vivo não contam como saúde: consulta `/ready` até 180 s, usando porta, prefixo e HTTPS de `config/network.xml`; exige que o listener pertença ao PID atualizado ou à árvore do serviço. Para HTTPS local, valida o thumbprint e validade do certificado configurado, sem depender de SAN para `127.0.0.1`. Falha causa rollback e preserva o pacote. Erros preparando/iniciando o helper mantêm a API em `ReadyToApply`.
- Dez cenários regressivos passaram em Windows PowerShell 5.1 e PowerShell 7: processo antigo ativo, service/processo sem readiness, conflito com listener alheio, listener próprio pronto, HTTP/HTTPS com portas/prefixo e falha ao parar o processo novo (preserva snapshot sem sobrescrever binários em uso). Scripts anteriores de cópia parcial e falha de startup passaram; suíte completa `Jellyfin.Api.Tests`: 794 aprovados, 3 ignorados, 0 falhas/797 em Release/.NET 10; a solução filtrada passou 5.324 aprovados, 85 ignorados, 0 falhas/5.409 em 15 assemblies.
- `ApplyUpdateFailClosed.Tests.ps1` entrou nos workflows CI e pré-publicação com execução em Windows PowerShell 5.1 e PowerShell 7. `git diff --check` ainda será executado após atualização dos documentos de sessão. Evidência local não comprova instalação NSIS, CI hospedada, Linux nativo ou produção; homologação formal segue 2/7. MariaDB é o único banco relacional operacional.
- Resultado local do helper/controller não comprova instalador NSIS, CI hospedada, Linux nativo, runtime instalado ou produção. Sem release e sem crédito à homologação formal (2/7). MariaDB permanece o único banco relacional operacional.
- Revisão read-only de restore encontrou duas tarefas: morte de processo dentro da transação pré-commit MariaDB e contrato de consistência temporal entre stores; a exigência de snapshot point-in-time continua não definida.

## Release 12.1.33 — identidade visual das notificações — 2026-10-21

- Merge local com `origin/main` ficou sem conflitos (`unmerged=0`); as 30 resoluções preservaram a linha remota como pai e reincorporaram as mudanças auditadas críticas.
- Build Release .NET: **0 erros**. Regressão serial filtrada `FullyQualifiedName!~Integration`, com TRX exclusivo: **6.028 aprovados, 101 ignorados, 0 falhas/6.129 casos**.
- Web serial: **430/430** em 80 arquivos; `tsc --noEmit` passou; 1.928 artefatos válidos; payload inicial **295,8 KB gzip / 420 KB**.
- Harness isolado: **15/15**; portal: **379/379**; JSON válido.
- Os ignorados não são aceite: incluem gates Linux/Unix/Mongo/Supabase e requisitos de ambiente; Android instrumentado, CI hospedada, runtime instalado, catálogo autenticado e playback continuam abertos.
- Revisão delegada não foi aprovação: o provedor retornou `HTTP 401: User not found.`; nenhuma credencial ou produção foi alterada.

# Atualização de imagens respeita cancelamento HTTP — 2026-11-03 14:38 BRT

- RED: `ImageControllerIndexTests` não compilava porque `ILibraryManager.UpdateImagesAsync` não aceitava token.
- GREEN: `UpdateImagesAsync` e `RunMetadataSavers` aceitam `CancellationToken` opcional; `LibraryManager` encaminha o token a `ConvertImageToLocal` e `IItemPersistenceService.SaveImagesAsync`, e verifica cancelamento antes de cada imagem.
- Propagação adicional: `ImageController`, `BaseItem.RefreshMetadata`, `Folder` e `UpdateItemsAsync` usam tokens já disponíveis. Callers sem token preservam compatibilidade pelo default.
- Evidência: `ImageControllerIndexTests` **3/3**; `LibraryManagerImageConversionTests` **2/2**; `Jellyfin.Api.Tests` sem Integration **830 aprovados, 3 ignorados, 0 falhas/833**; regressão serial sem Integration **5.545 aprovados, 98 ignorados, 0 falhas/5.643 casos observados**; `dotnet build MulletaFlix.sln --configuration Release --no-restore -m:1` **0 erros, 600 avisos**; `git diff --check` passou. O agregado histórico do portal **5.642/5.740** foi preservado, sem misturar denominadores.
- Comparação Jellyfin upstream somente leitura. A mudança local é deliberada para permitir cancelamento do request durante conversão, processamento e persistência.
- Runtime instalado `12.1.45` não contém a correção. Nenhuma instalação, restart, refresh, alteração de banco/configuração, commit, push ou release foi executada.
- `PENDING: instalar a correção por procedimento autorizado e repetir probe read-only do runtime - awaiting your authorization`

## Cancelamento em `ConvertImageToLocal` — 2026-11-03 14:20 BRT

- RED anterior terminou com falha de compilação porque o teste exigia um `CancellationToken` que a interface ainda não aceitava.
- GREEN adicionou `CancellationToken cancellationToken = default` a `ILibraryManager.ConvertImageToLocal`; `LibraryManager` encaminha o token a `ProviderManager.SaveImage` e `UpdateToRepositoryAsync`.
- `ImageController` e `GuideManager` encaminham seus tokens disponíveis. Callers sem token preservam compatibilidade via default; nenhum token foi inventado.
- TDD focal `LibraryManagerImageConversionTests`: **2/2**. Build Release da solução: **0 erros, 600 avisos existentes**.
- `TWINS: searched ConvertImageToLocal(` - found **5** callers adicionais; `ImageController` e `GuideManager` receberam propagação explícita, `LibraryManager.UpdateImagesAsync` e `RecordingsMetadataManager` permanecem sem token na assinatura atual.
- Runtime instalado `12.1.45` não contém a correção. Nenhuma instalação, restart, release, commit, push ou mutação de produção foi executada.

## Probe read-only de produção e comparação upstream — 2026-11-03 14:04 BRT

- Runtime instalado confirmado em `12.1.45`, PID `24732`; MariaDB empacotado `11.4.4`, PID `8792`, ouvindo em `127.0.0.1:3306`. `/health`, `/System/Info/Public` e `/metrics` responderam HTTP 200.
- `/metrics` publicou `pool_name` em **158** linhas, com **158** ocorrências de `User ID`, **158** de `Server=` e **188** de `127.0.0.1`. Nenhum valor foi preservado; a contagem anterior de 130 linhas foi corrigida.
- MariaDB read-only: `max_connections=300`, buffer pool `256 MiB`, 0 transações ativas e três conexões de aplicação em `Sleep` no instante da consulta.
- `SHOW ENGINE INNODB STATUS` confirmou deadlock entre `INSERT` em lote de `BaseItemImageInfos` e `DELETE ... WHERE ItemId = ...`, ambos no índice `IX_BaseItemImageInfos_ItemId_ImageType`; MariaDB reverteu a transação de inserção.
- A working tree atual possui stripes locais, lock MariaDB e retry em `ItemPersistenceService.SaveImagesAsync`/`DeleteItem`; o runtime instalado não contém essas correções nem `MetricsLabelRedactor`.
- Comparação read-only com Jellyfin upstream: o upstream atual mantém a substituição `DELETE` + `INSERT` sem a serialização/retry local; o fluxo upstream de imagens só poda stale após novos downloads. A mitigação local é deliberada e continua compatível com a semântica upstream de refresh parcial.
- Nenhuma instalação, restart, refresh, alteração de configuração/banco, commit, push, release ou mutação de mídia foi executada.

## Log de produção: deadlocks, contenção de arquivos e starvation — 2026-11-03 13:59 BRT

O log anexado contém 5.981 linhas e 732 entradas estruturadas entre `07:10:15.464` e `11:28:56.252` (279 ERR, 312 WRN, 141 INF). Foram contadas 182 ocorrências de deadlock MariaDB, 124 comandos SQL falhos, 96 retries de `SaveImagesAsync` e 29 retries de persistência de itens. O SQL repetido é `DELETE FROM BaseItemImageInfos`; o recorte termina durante um novo retry e não permite afirmar se a operação posterior concluiu.

Há 21 avisos de heartbeat do Kestrel, com atraso máximo de 1m14,232s, indicando starvation/contensão relevante. Também há 59 falhas de gravação de imagens por arquivo em uso, 2 falhas de blurhash, 1 falha de dimensões e 16 erros de metadata saver por arquivos temporários MariaDB `#sql-temptable-*` ausentes. O recorte registra um timeout de conexão ao MariaDB e 3 falhas de refresh de itens `.strm`.

Foram observadas 23 requisições de autenticação com `request.AppVersion` vazio e 13 avisos de rate limit subsequentes; isso deve ser tratado como cliente/probe inválido em loop até correlação adicional. Não apareceram `pool_name`, connection string, senha, `UnauthorizedAccessException`, startup ou shutdown no recorte. O runtime não foi alterado.

O retry de imagens no log não inclui `processId`/`assemblyVersion`, campos presentes no código atual em `Jellyfin.Server.Implementations/Item/ItemPersistenceService.cs:439-443`; isso sugere divergência de binário, mas a versão deve ser confirmada por probe independente.

## Cancelamento em ItemLookup e regressão sistêmica — 2026-11-03 13:45 BRT

- RED reproduziu que buscas remotas e `ApplySearchCriteria` passavam `CancellationToken.None`, impedindo cancelamento do request chegar ao provider/refresh.
- GREEN usa `HttpContext.RequestAborted` em todos os métodos assíncronos de `ItemLookupController`, incluindo oito buscas remotas, `RefreshFullItem`, fallback `SaveImage` e `UpdateToRepositoryAsync`.
- TDD focal passou **3/3**. `TWINS: searched CancellationToken.None em ItemLookupController.cs e RemoteImageController.cs` - found **0** ocorrências.
- `Jellyfin.Api.Tests` sem Integration passou **828 aprovados, 3 ignorados, 0 falhas/831**; build Release passou **0 erros**; regressão serial sem Integration passou **5.642 aprovados, 98 ignorados, 0 falhas, 5.740 casos**.
- Runtime instalado `12.1.45` não contém a correção. Nenhuma instalação, restart, release ou mutação de produção foi executada.

## Runtime instalado expõe label sensível em `/metrics` — 2026-11-03 13:34 BRT

- Probe read-only identificou `MulletaFlix.exe` em `C:\\Program Files\\MulletaFlix\\Server\\MulletaFlix.exe`, versão `12.1.45`, PID `24732`.
- `/health` respondeu HTTP 200 `Healthy`; `/System/Info/Public` respondeu HTTP 200; `/metrics` respondeu HTTP 200.
- A resposta de `/metrics` contém `pool_name` em **130 linhas** da instrumentação do MySqlConnector. Os valores foram redigidos e não foram preservados.
- A working tree contém `MetricsLabelRedactor`; `MetricsLabelRedactionTests` passou **8/8** em Release. Isso valida o código local, não o binário instalado.
- Runtime instalado continua sem crédito pelas correções locais. Não houve restart, update, refresh, alteração de configuração, banco, commit, push, release ou mutação deliberada de produção.
- `PENDING: instalar a correção por procedimento autorizado e repetir probe read-only de /metrics - awaiting your authorization`

## Cancelamento HTTP em imagens remotas e regressão sistêmica — 2026-11-03 13:20 BRT

- RED confirmou que `RemoteImageController.DownloadRemoteImage` enviava `CancellationToken.None` ao lookup de `RemoteImageInfo`; o request abortado não chegava ao provider.
- GREEN usa `HttpContext.RequestAborted` em `GetRemoteImages` e `DownloadRemoteImage`, incluindo `GetAvailableRemoteImages`, `SaveImage` e `UpdateToRepositoryAsync`.
- TDD focal de propagação passou **2/2**; `RemoteImageControllerTests` passou; `Jellyfin.Api.Tests` sem Integration passou **826 aprovados, 3 ignorados, 0 falhas/829**.
- Build Release serial passou **0 erros**; regressão serial sem Integration passou **5.640 aprovados, 98 ignorados, 0 falhas, 5.738 casos**; portal passou **361/361**.
- `TWINS: searched CancellationToken.None em RemoteImageController.cs` - found **0** outros sites; os dois métodos auditados agora usam o token de cancelamento do request.
- Runtime instalado 12.1.45, provider/CDN remoto real, CI/Linux, instalação persistente, banco operacional e produção não foram validados ou alterados.

## Fallback de imagem após falha não-HTTP e regressão sistêmica — 2026-11-03 12:57 BRT

- RED reproduziu que `ItemImageProvider` interrompia o fluxo singular quando `IRemoteImageProvider.GetImageResponse` lançava `IOException`; o próximo candidato não era tentado.
- GREEN mantém `OperationCanceledException` propagada e trata outras exceções como falha do candidato, com warning redigido, contador e continuação para o próximo candidato nos fluxos singular e múltiplo.
- TDD focal `RefreshImages_SingularNonHttpFailureContinuesWithNextCandidate`: **1/1**. `Jellyfin.Providers.Tests` sem Integration: **923/923**.
- Regressão serial da solução sem Integration: **5.638 aprovados, 98 ignorados, 0 falhas, 5.736 casos**. Build Release serial: **0 erros**.
- `TWINS: searched catch (HttpRequestException ex)` - found **2** fluxos relevantes no `ItemImageProvider.cs`; ambos receberam tratamento simétrico para cancelamento e falhas não-HTTP.
- Runtime instalado 12.1.45, banco operacional e produção não foram alterados; correções da working tree continuam sem crédito no runtime instalado.

## Proveniência no download manual de RemoteImageInfo e isolamento de testes — 2026-11-03 12:43 BRT

- RED reproduziu que `RemoteImageController.DownloadRemoteImage` chamava `SaveImage` e persistia o item, mas descartava `RemoteImageInfo.ProviderName` e `Language`; o `ItemImageInfo` salvo permanecia sem proveniência.
- GREEN consulta `GetAvailableRemoteImages` pelo tipo e URL selecionados antes do download, copia `ProviderName`/`Language` para a imagem salva e persiste a atualização existente.
- TDD focal `RemoteImageControllerTests.DownloadRemoteImage_PersistsSelectedRemoteImageProvenance`: RED falhou com `ProviderName=null`; GREEN passou **1/1**.
- A primeira suíte API combinada revelou corrida em `BaseItem.LibraryManager` (`ImageControllerIndexTests`); `ImageControllerIndexTests`, `ImageControllerBookFallbackTests`, `ItemLookupControllerImageFallbackTests` e `RemoteImageControllerTests` foram serializados em `LibraryManagerTests`. Filtro combinado passou **5/5**; API sem Integration passou **824 aprovados, 3 ignorados, 0 falhas/827**.
- Build Release serial passou **0 erros, 576 avisos** existentes/analizadores; nenhuma instalação, release, commit, push ou produção foi alterada.
- `TWINS: searched SaveImage(item, imageUrl, type, null, ...)` - found **0** other sites; callers de fallback usam variáveis/assinaturas distintas e foram auditados separadamente.
- Pendente: runtime instalado 12.1.45 não contém a correção; ainda falta leitura real em repositório para este endpoint e validação com provider/CDN remoto real.

## Persistência do fallback de capa, proveniência dinâmica e idioma global — 2026-11-03 12:22 BRT

- RED confirmou que `ImageController.TryRecoverMissingBookPrimaryImageAsync` retornava após `SaveImage` sem chamar `UpdateToRepositoryAsync`; o teste passou a verificar persistência com `ItemUpdateType.ImageUpdate`.
- GREEN adiciona `UpdateToRepositoryAsync` depois de aplicar `ProviderName` e `Language` à imagem salva. `ImageControllerBookFallbackTests`: **2/2**.
- RED confirmou que os quatro caminhos locais de `IDynamicImageProvider` marcavam imagens extraídas/cacheadas com `ProviderName`, apesar de `ItemImageInfo.ProviderName` documentar origem remota. GREEN remove essa marcação nos caminhos HTTP, stream e arquivo; teste dinâmico: **4/4**.
- O teste de preferência global inicialmente falhou por fixture sem `BaseItem.MediaSourceManager` configurado como protocolo de arquivo; após corrigir somente a fixture, passou **1/1** sem alteração adicional no ordenamento singular.
- Auditoria de imagens locais em `MetadataService` não produziu correção: `MetadataResult.RemoteImages` contém somente `(Url, ImageType)`, sem `ProviderName` ou `Language` para persistir.
- Verificação: `Jellyfin.Providers.Tests` sem Integration **921/921**; `Jellyfin.Api.Tests` sem Integration **823 aprovados, 3 ignorados, 0 falhas/826**; regressão serial sem Integration **5.537 aprovados, 98 ignorados, 0 falhas, 5.635 casos**; build Release **0 erros, 595 avisos**; `git diff --check` aprovado.
- TWINS: searched `ProviderName = provider.Name` em `MulletaFlix-master` - found **2** outros sites relevantes: `ProviderManager.cs` para `IRemoteImageProvider` e `ListingsManager.cs` para listings; nenhum outro site dinâmico de imagem.
- Runtime instalado 12.1.45, banco operacional e produção não foram alterados; correções da working tree continuam sem crédito no runtime instalado.

## Seleção exclusiva do provider identificado e regressão sistêmica — 2026-11-03 11:28 BRT

- RED reproduziu que `MetadataService.RefreshWithProviders` ignorava `MetadataRefreshOptions.SearchResult.SearchProviderName` e executava providers não selecionados durante a identificação.
- GREEN filtra `providerList` por `SearchProviderName` com comparação ordinal sem distinção de maiúsculas/minúsculas; sem provider identificado, preserva o comportamento anterior de executar a lista disponível.
- TDD focal: `RefreshWithProviders_IdentifySearchProvider_OnlyRunsSelectedProvider` passou **1/1** após falha RED anterior. `MetadataServiceTests`: **49/49**. `Jellyfin.Providers.Tests` sem Integration: **921/921**.
- Regressão serial da solução sem Integration após a correção: **5.537 aprovados, 98 ignorados, 0 falhas, 5.635 casos**. Build Release: **0 erros, 593 avisos existentes**.
- Comparação read-only com Jellyfin upstream: `ProviderManager` já restringe providers em buscas por `SearchProviderName`; `MetadataService` upstream prioriza o provider identificado, mas não limita a execução. A restrição local é intencional para impedir que um provider diferente sobrescreva o resultado escolhido.
- TWINS: searched `providers.ToList()` em `MediaBrowser.Providers/Manager` - found **1** other site, `ItemImageProvider.cs:161`, pertencente a fluxo distinto de imagens e sem `SearchProviderName`; nenhuma outra ocorrência de `SearchProviderName` sem filtro no caminho de metadata foi encontrada.
- Revalidação do caso anteriormente observado como falha `SaveRemoteResultImages_SingularFailureRecoveredByNextProvider_DoesNotRemainFailed`: **1/1** aprovado isoladamente; a falha não reproduziu após a execução serializada atual.
- Runtime instalado 12.1.45, banco operacional e produção não foram alterados; correções da working tree ainda não recebem crédito no runtime instalado.

## Proteção contra referências compartilhadas, fallback inglês e regressão sistêmica — 2026-11-03 10:47 BRT

- Revisão adversarial encontrou três gaps concretos no refresh: prune podia remover stale sem replacement em falha parcial; fallback inglês usava somente o índice zero do tipo; e a exclusão física não verificava referências em outros tipos/entidades nem tratava `IOException`.
- TDD RED/GREEN: `RefreshImages_DoesNotDeleteReplacedImageReferencedByAnotherImageType` reproduziu exclusão indevida de caminho compartilhado; `RefreshImages_DeleteFailureStillDetachesReplacedImage` reproduziu propagação de `IOException`; `RefreshImages_EnglishFallbackReplacesNonEnglishStaleBackdropWhenFirstBackdropIsEnglish` reproduziu a escolha do backdrop inglês errado; `RefreshImages_DynamicStreamImage_PreservesProviderName` cobriu a terceira forma de resposta dinâmica.
- GREEN: `PruneImages` agora só remove arquivo físico quando a referência global está disponível e o caminho não aparece em outro tipo do item nem em outra entidade; se a consulta falhar/estiver indisponível, a operação fica detach-only. Falhas `IOException` geram warning e não impedem `RemoveImages`.
- GREEN adicional: fallback inglês avalia imagens stale do tipo inteiro, e o prune parcial prioriza stale não-inglês para preservar o fallback inglês ainda válido. Proveniência de `ProviderName` agora é propagada também no branch de stream dinâmico.
- Testes focais novos: referências compartilhadas **1/1**; `IOException` **1/1**; fallback inglês multi-backdrop **1/1**; stream dinâmico **1/1**. Classe `ItemImageProviderTests`: **85/85**; `Jellyfin.Providers.Tests` sem Integration: **920 aprovados, 0 ignorados, 0 falhas, 920 casos**.
- Build Release da solução: **0 erros; 593 avisos existentes**. Regressão serial sem Integration: **5.536 aprovados, 98 ignorados, 0 falhas, 5.634 casos**.
- A consulta global de referências é conservadora e bloqueia exclusão física quando o índice não está disponível; isso evita perda de dados, mas a validação contra runtime instalado/produção continua sem crédito porque as correções ainda não foram instaladas.
- Nenhum runtime instalado, banco operacional ou produção foi alterado.

## Seleção localizada, limpeza, prune parcial e preferência global — 2026-11-03 10:00 BRT

- RED reproduziu dois gaps no refresh de imagens: candidato `pt` localizado podia perder para backdrop sem idioma quando o idioma era recalculado dentro de `RefreshFromProvider`; e backdrop remoto local substituído perdia somente a referência, deixando arquivo órfão.
- GREEN: `preferredLanguage` agora é propagado explicitamente até `RefreshFromProvider`, que prioriza `EnumerableExtensions.MatchesLanguage(...)`; `PruneImages` remove arquivo local somente para imagem com `ProviderName` remoto durante refresh, preservando arquivo manual sem proveniência e mantendo `RemoveImages` não destrutivo.
- GREEN adicional: quando apenas parte dos candidatos localizados baixa com sucesso, o prune remove somente a mesma quantidade de backdrops obsoletos; candidatos obsoletos sem replacement permanecem.
- GREEN adicional: item sem imagens agora resolve `preferredLanguage` via `BaseItem.GetPreferredMetadataLanguage` quando a preferência não vem do item nem das opções da biblioteca; teste seleciona `pt` sobre `en` usando configuração global.
- Testes focais anteriores: classe `ItemImageProviderTests` **81/81**; `Jellyfin.Providers.Tests` **916 aprovados, 13 ignorados, 0 falhas/929**.
- Nenhum runtime instalado, banco operacional ou produção foi alterado.

## Cobertura adicional de backdrops e serialização dos testes ImageSaver — 2026-11-03 07:59 BRT

- Adicionado teste para dois backdrops remotos obsoletos + um backdrop manual sob limite `1`; o refresh substitui ambos antes do prune e preserva o manual.
- Teste `RefreshImages_ReplacesMultipleStaleRemoteBackdropsBeforePruning`: **1/1**. Classe `ItemImageProviderTests`: **75/75**.
- Revisão adversarial do `ImageSaver` encontrou dois riscos baixos nos testes: mutação concorrente de `BaseItem.FileSystem`/`MediaSourceManager` e asserts incompletos de destinos. A classe `ImageSaverTests` agora usa a coleção não paralela `LibraryManagerTests`; o escopo de asserts adicionais permanece melhoria futura, sem falha funcional observada.
- `ImageSaverTests` após serialização: **5/5**.
- Nenhum runtime, banco operacional ou produção foi alterado.

## Substituição de backdrop remoto obsoleto com limite baixo — 2026-11-03 07:53 BRT

- Comparação read-only com Jellyfin upstream confirmou o mesmo algoritmo geral, mas a combinação local de backdrop remoto obsoleto + backdrop manual + limite `1` expôs uma falha de capacidade temporária.
- RED: `RefreshImages_ReplacesStaleRemoteBackdropAndPreservesManualBackdrop(backdropLimit: 1)` não chamou o download localizado; o remoto obsoleto seria podado e somente o backdrop manual permaneceria.
- Causa: `backdropLimit` ficava em `limite + staleRemoteBackdrops`, igual à contagem atual, impedindo a criação temporária do replacement antes do prune.
- GREEN: `ItemImageProvider` agora reserva uma posição temporária por backdrop remoto obsoleto (`item.GetImages(Backdrop).Count() + staleRemoteBackdrops.Length`) antes de podar os arquivos antigos. O backdrop manual é preservado e o candidato `pt` é salvo.
- TDD focal: RED **1 falha/2 casos**; GREEN **2/2**. Classe `ItemImageProviderTests`: **74/74**.
- Regressão Providers sem Integration: primeira execução observou uma falha isolada de `MediaInfoResolverOptimizationTests` por estado estático `BaseItem.MediaSourceManager`; teste isolado passou 1/1 e a repetição completa passou **909/909**.
- Build Release da solução: **0 erros, 20 avisos existentes**.
- TWINS: searched `oldBackdropImages = staleRemoteBackdrops` - found **0** other sites; a fórmula anterior de capacidade permanece apenas no caminho distinto de `ReplaceAllImages`.
- Runtime instalado, banco operacional e produção não foram alterados.

## Regressão serial do servidor sem Integration — 2026-11-03 07:41 BRT

- Comando: `dotnet test MulletaFlix.sln --no-restore --no-build --configuration Release --filter 'FullyQualifiedName!~Integration' --logger 'console;verbosity=minimal' -m:1`.
- Resultado observado: **5.523 aprovados, 98 ignorados, 0 falhas, 5.621 casos**.
- Projetos relevantes: Providers **908/908**, Server.Implementations **1.752 aprovados + 95 ignorados**, API **822 aprovados + 3 ignorados**, Controller **73/73**, Server **91/91**.
- Os 98 ignorados são dependentes de plataforma/infraestrutura ou opt-in. Não foram convertidos em aprovação e não fecham homologação formal.
- Build Release anterior à regressão: **0 erros, 20 avisos existentes**.

## Probe read-only do runtime instalado — 2026-11-03 07:30 BRT

- Processo observado: `C:\Program Files\MulletaFlix\Server\MulletaFlix.exe`, PID `24732`, iniciado em **03/11/2026 03:51:49**.
- `GET http://127.0.0.1:8096/health`: HTTP **200**, corpo `Healthy`.
- `GET http://127.0.0.1:8096/System/Info/Public`: HTTP **200**, `Version=12.1.45`, `ProductName=MulletaFlix`.
- O binário instalado também reporta `FileVersion=12.1.45` e `ProductVersion=12.1.45`.
- Probe foi somente leitura. A instalação não contém automaticamente as correções locais atuais; não recebe crédito por elas.

## Retry de ImageSaver em múltiplos caminhos e streams non-seekable — 2026-11-03 07:25 BRT

- RED: com `ImageSavingConvention.Compatible`, `EnableExtraThumbsDuplication=true` e backdrop adicional, `paths` tinha dois destinos (`extrafanart` e `extrathumbs`) enquanto `retryPaths` tinha um destino interno. O primeiro destino foi tornado inválido por uma entrada de arquivo ocupando o diretório `extrafanart`; o save falhou sem tentar o destino interno.
- GREEN: `ImageSaver` agora escolhe `retryPaths[i]` quando o índice existe, sem exigir que os arrays tenham o mesmo comprimento. Isso cobre o primeiro caminho compatível mesmo quando existem cópias adicionais.
- Teste focal `SaveImage_MultipleCompatibleBackdropPaths_FallsBackToMetadataPath`: RED reproduziu `IOException` em `ImageSaver.cs:266`; GREEN passou junto com `ImageSaverTests` **4/4**.
- Segundo RED: `SaveImage_NonSeekableSource_IsRewoundBeforeSave` persistiu arquivo vazio porque o `MemoryStream` usado para bufferização permanecia no fim após `CopyToAsync`. GREEN reposiciona o buffer em `Position = 0`; `ImageSaverTests` passou **5/5**.
- Jellyfin upstream mantém a condição `paths.Length == retryPaths.Length`; a divergência local é intencional, mínima e coberta por regressão para o cenário de duplicação local.
- TWINS: searched `source = memoryStream` - found **0** other sites; `CopyToAsync(memoryStream)` existe em outros fluxos, mas nenhum reatribui o buffer como fonte de retry em `MulletaFlix-master`.
- Nenhum runtime, banco operacional ou produção foi alterado.

## Fallback de idioma preferido para overview e tagline — 2026-11-03 06:54 BRT

- Comparação read-only com Jellyfin upstream encontrou o controle de `overviewIsFallback`/`taglineIsFallback` durante a fusão de providers: conteúdo em idioma fallback deve ser substituído quando um provider posterior entrega o idioma preferido.
- RED: dois providers retornaram primeiro inglês e depois `pt-BR`; o servidor manteve `English overview` e `English tagline`.
- GREEN: `MetadataService.ExecuteRemoteProviders` agora acompanha fallback por campo, compara idioma exato/regional e limpa o valor fallback antes de mesclar o resultado preferido.
- Teste focal `RefreshWithProviders_PrefersPreferredLanguageOverEarlierFallback`: **1/1**. Classe `MetadataServiceTests`: **48/48**.
- A correção cobre metadata textual; seleção de idioma de imagens e múltiplos backdrops continuam auditorias separadas. Nenhum runtime, banco operacional ou produção foi alterado.

## Reexecução MariaDB concorrente não é promovida — 2026-11-03 06:54 BRT

- Duas execuções do script de persistência MariaDB foram iniciadas em paralelo. Uma terminou com falha: 21 aprovados, 13 falhas, 1 ignorado, 35 casos; a falha ocorreu durante a resolução de `Contexts` em `ServerPersistenceMariaDbTests.InitializeAsync`, antes de representar uma regressão funcional isolada.
- A outra execução, limpa, concluiu 34 aprovados, 1 ignorado, 0 falhas/35. O caso ignorado continua sendo `SaveImagesAsync_RetriesAfterMariaDbProcessRestartDuringDelete`, opt-in.
- O resultado verde permanece a evidência válida para o slice; o resultado concorrente fica preservado como falha de execução, sem ser ocultado nem contado como aprovação. O MariaDB operacional na porta 3306 não foi tocado; após cleanup só o processo operacional permaneceu.
- Build Release paralelo concluiu com 0 erros e 20 avisos existentes. Homologação formal permanece 2/7 (28,6%).

## Idioma regional explícito não é reescrito — 2026-11-03 06:47 BRT

- A comparação com Jellyfin upstream encontrou uma normalização local em `BaseItem.GetPreferredMetadataLanguage` que convertia `pt-PT` para `pt-BR` quando o país era `BR`. Isso alterava uma preferência regional explícita antes de os providers específicos aplicarem suas próprias regras.
- TDD RED: `BaseItemTests.GetPreferredMetadataLanguage_PreservesExplicitRegionalLanguage` falhou porque o resultado era `pt-BR` em vez de `pt-PT`.
- GREEN: removida a normalização global; `GetPreferredMetadataLanguage` volta a retornar o idioma resolvido sem reescrita. A normalização limitada ao formato exigido pelo TMDb permanece em `TmdbUtils`, no ponto de integração da API.
- Verificação: teste focal 1/1; `BaseItemTests` 13/13; `Jellyfin.Providers.Tests` sem `Integration` 905/905; build Release da solução 0 erros. `git diff --check` passou; avisos existentes permaneceram. Busca de twins não encontrou `NormalizePreferredMetadataLanguage` nem outro helper equivalente no servidor.
- Runtime instalado 12.1.45, banco operacional e produção não foram alterados. Homologação formal permanece 2/7 (28,6%).

## IDs TMDb inválidos não interrompem providers de imagens — 2026-11-03 06:29 BRT

- A comparação dos fluxos de imagens encontrou `Convert.ToInt32` sem guarda em `TmdbSeriesImageProvider`, `TmdbSeasonImageProvider`, `TmdbEpisodeImageProvider` e `TmdbBoxSetImageProvider`. IDs `ProviderId` corrompidos podiam lançar `FormatException` durante a busca de capas/stills.
- TDD RED: quatro testes com `not-a-number` falharam; séries primeiro alcançaram `BaseItem.GetPreferredMetadataLanguage`, e temporada, episódio e box set lançaram `FormatException` diretamente em `Convert.ToInt32`.
- GREEN: os quatro providers agora usam `int.TryParse(..., NumberStyles.Integer, CultureInfo.InvariantCulture, ...)` e retornam conjunto vazio para IDs ausentes, inválidos ou não positivos, antes de consultar idioma/API.
- Verificação: filtro `TmdbImageProviderInvalidIdTests` passou 4/4; filtro combinado de IDs, fluxo de imagem de filme, `TmdbUtilsTests` e `ProviderManagerImageProviderTests` passou 36/36; regressão `Jellyfin.Providers.Tests` sem `Integration` passou 905/905. A primeira execução teve uma falha transitória em `AudioResolverTests.GetExternalStreams_MixedFilenames_PicksAudio`; o teste isolado passou 4/4 e a repetição completa passou 905/905. `git diff --check` passou. Build Release da solução terminou serialmente com 0 erros e 20 avisos existentes.
- Busca de twins nos providers de imagem TMDb não encontrou `Convert.ToInt32` remanescente. Outros providers de metadata não-imagem ainda possuem conversões diretas e permanecem fora deste slice. Nenhuma API TMDb, runtime instalado, produção ou banco operacional foi acessado.

## Persistência MariaDB de imagens em scratch descartável — 2026-11-03 05:41 BRT

- MariaDB 11.4.4 real foi iniciado em `127.0.0.1:51588`, com datadir temporário e `max-connections=500`; a instância operacional na porta 3306 não foi acessada nem alterada.
- Filtro focal de imagens (`SaveImagesAsync` e `RefreshImages_PersistsSelectedPortugueseCandidateToMariaDb`): 11 aprovados, 1 ignorado, 0 falhas. O skip é o cenário opt-in de reinício do processo MariaDB durante delete.
- A classe `ServerPersistenceMariaDbTests` inicialmente encontrou FK em `GetNextUpSeriesKeys_WithEqualLastPlayedDates_AppliesStableTieBreakBeforeLimit`: o fixture criava `UserData` sem inserir o `User` correspondente. O fixture foi corrigido; o teste passou 1/1 e a classe completa passou 34 aprovados, 1 ignorado, 0 falhas/35.
- Build Release da solução passou com 0 erros e 603 avisos existentes. Pós-cleanup confirmou `51588=no-listener` e `scratch-dirs=0`. Nenhum código de produção, instalação ou produção foi alterado. Homologação formal permanece 2/7.

## Imagens dinâmicas preservam provider — 2026-11-03 05:17 BRT

- `ItemImageProvider.RefreshFromProvider` perdia `ProviderName` nos dois caminhos de `IDynamicImageProvider`: URL HTTP direta e arquivo local salvo via `IProviderManager`.
- TDD: `RefreshImages_DynamicHttpImage_PreservesProviderName` e `RefreshImages_DynamicFileImage_PreservesProviderName` falharam com `Actual: null`. Correção grava `provider.Name` nos dois caminhos.
- Testes focais: 2/2. Filtro `ItemImageProviderTests`: 73/73. `Jellyfin.Providers.Tests`: 901 aprovados, 13 ignorados, 0 falhas/914 na segunda execução. Build Release: 0 erros e 1 aviso XML preexistente. A primeira execução ampla expôs uma falha intermitente em `LyricResolverTests`; o teste isolado e a reexecução ampla passaram. Nenhuma alteração no runtime instalado ou produção.

## Retry de gravação reinicia stream após falha parcial — 2026-11-03 04:56 BRT

- `ImageSaver.SaveImageToLocation` repetia o retry com o stream na posição após a escrita parcial; a segunda gravação produzia arquivo truncado. Streams não seekable também não eram bufferizados quando havia `retryPaths`.
- TDD: `ImageSaverTests.SaveImage_RetryAfterPartialRead_WritesCompleteBytes` falhou com esperado `[1,2,3,4,5,6]` e atual `[3,4,5,6]`. Correção reposiciona streams seekable em zero antes do retry e bufferiza streams não seekable quando retry paths existem.
- `ImageSaverTests`: 3/3. `Jellyfin.Providers.Tests`: 899 aprovados, 13 ignorados, 0 falhas/912. Build Release: 0 erros e 1 aviso XML preexistente. Nenhuma alteração no runtime instalado ou produção.

## Conversão de imagem preserva proveniência — 2026-11-03 04:46 BRT

- `LibraryManager.ConvertImageToLocal` chamava `ProviderManager.SaveImage`; `BaseItem.SetImagePath` limpava `ProviderName` e `Language`, então a conversão remota→local perdia a origem da imagem.
- TDD: `LibraryManagerImageConversionTests.ConvertImageToLocal_PreservesImageProvenance` falhou com `ProviderName=null`; a correção captura a proveniência antes do save e restaura no `ItemImageInfo` convertido. Teste focal 1/1.
- Regressão `Jellyfin.Server.Implementations.Tests`: 1.752 aprovados, 95 ignorados, 0 falhas/1.847. Build Release: 0 erros, 4 avisos XML preexistentes. Nenhuma alteração no runtime instalado ou produção.

## `SetItemImageByIndex` preserva índice de imagem — 2026-11-03 04:33 BRT

- A rota `POST Items/{itemId}/Images/{imageType}/{imageIndex}` recebia `imageIndex`, mas chamava `IProviderManager.SaveImage` com `null`; o endpoint por índice podia salvar no slot incorreto.
- TDD: `ImageControllerIndexTests.SetItemImageByIndex_PassesRouteIndexToProviderManager` falhou primeiro com mock estrito observando `null`; correção mínima encaminha `imageIndex`. Teste focal passou 1/1; filtro `FullyQualifiedName~ImageController` passou 53/53.
- Busca de twins encontrou apenas o endpoint sem índice `SetItemImage`, que usa `null` de forma intencional; nenhum segundo bypass no endpoint por índice. Build Release passou com 0 erros e 4 avisos XML preexistentes. Nenhuma alteração no runtime instalado ou produção.

## Cache de imagem separa progresso e contagem de não assistidos — 2026-11-03 04:18 BRT

- Comparação com Jellyfin upstream encontrou colisão em `src/Jellyfin.Drawing/ImageProcessor.cs`: `PercentPlayed` e `UnwatchedCount` eram serializados como `,p=...`; versão local também não invalidava caches anteriores.
- TDD: `ImageProcessorCacheKeyTests.GetCacheFilePath_ProgressAndUnwatchedCountDoNotCollide` falhou com paths iguais para valor 50. Correção usa `,pp=`, `,uc=` e incrementa versão de cache para `4`. Filtro focal passou 1/1; filtro combinado de API/imagens passou 3/3.
- Build Release passou com 0 erros e 3 avisos XML preexistentes. Nenhum cache de produção foi limpo; runtime instalado 12.1.45 não contém a working tree corrigida. Homologação formal permanece 2/7.

## DateLastRefreshed só avança após tentativa real de busca — 2026-11-03 04:05 BRT

- Comparação com Jellyfin upstream mostrou que `RefreshMetadata` precisa distinguir execução sem busca (`MetadataRefreshMode.None` e `ImageRefreshMode.None`) de busca real. O código local atualizava `DateLastRefreshed` sem operação.
- TDD: `RefreshMetadata_NoRefresh_DoesNotAdvanceDateLastRefreshed` falhou com avanço de 2 para 3 de novembro de 2026; a guarda passou a exigir `MetadataRefreshMode > ValidationOnly` ou `ImageRefreshMode > ValidationOnly`. Filtro focal 2/2; `Jellyfin.Providers.Tests` passou 898 aprovados, 13 ignorados, 0 falhas/911.
- Build Release passou com 0 erros e 1 aviso XML preexistente (`CS1574`). Busca de twins não encontrou segundo uso do padrão incorreto. Homologação formal continua 2/7; sem release ou mutação de produção.

## ValidationOnly não avança DateLastRefreshed — 2026-11-03 03:31 BRT

- Achado reproduzido em `MediaBrowser.Providers/Manager/MetadataService.cs`: `RefreshMetadata` atualizava `DateLastRefreshed` mesmo com `MetadataRefreshMode.ValidationOnly`, podendo atrasar refreshes/downloads futuros.
- TDD: `RefreshMetadata_ValidationOnly_DoesNotAdvanceDateLastRefreshed` falhou antes com avanço do timestamp e passou após a guarda de modo. `MetadataServiceTests`: 46/46; `Jellyfin.Providers.Tests`: 897 aprovados, 13 ignorados, 0 falhas/910.
- `dotnet build MulletaFlix.sln -c Release --no-restore -p:RunAnalyzersDuringBuild=false`: 0 erros e 1 aviso XML preexistente. Nenhum provider remoto, instalação, CI hospedada, Linux/POSIX ou produção foi validado. Homologação formal permanece 2/7, sem release.

## Nebula: auditoria de aliases físicos da identidade da fila — 2026-10-26 19:31 BRT

- Revisão estática de C#, Python e testes: `NormalizeQueueIdentity` usa `Path.GetFullPath`; `queue_identity` usa `abspath`/`normcase`. Symlink/junction não é resolvido, portanto caminhos distintos para o mesmo arquivo podem criar identidades de fila distintas.
- Os testes atuais cobrem caixa/identidade lexical e backfill; não cobrem alias físico. Não foi executado MongoDB nem consultado/alterado banco operacional.
- Risco: adotar identidade física pode colidir no índice único sparse e interromper inicialização. Antes de migração: contrato comum C#/Python, teste com link temporário e inventário somente leitura. Formal 2/7 (28,6%); auditoria técnica 5.465/5.493; sem crédito ou release.

## Seleção de capa localizada até persistência MariaDB — 2026-10-25 10:56 BRT

- Adicionado teste opt-in que passa candidato de imagem `pt` por `ItemImageProvider.RefreshImages` e verifica provedor/idioma persistidos na tabela MariaDB. A integração referencia `MediaBrowser.Providers`; o filtro CI Linux/MariaDB seleciona o cenário.
- Build Release do projeto de integração compilou; a execução do teste foi ignorada sem connection string MariaDB descartável. Seleção localizada passou 2/2; contrato CI MariaDB 2/2; contrato do portal 197/197; `dotnet format style --verify-no-changes` passou.
- Limite: resposta HTTP e `SaveImage` são simulados; a prova cobre seleção e proveniência persistida, não os bytes/arquivo da imagem nem a disponibilidade de arte TMDb.
- Nenhuma API externa, banco operacional, Linux hospedado, runtime instalado ou produção foram acessados. Homologação formal segue 2/7 (28,6%), sem crédito e sem release/publicação remota.

## Regressão ampla Release do servidor e Nebula — 2026-10-25 10:50 BRT

- A repetição completa sem rebuild `dotnet test MulletaFlix.sln --configuration Release --no-build --no-restore --filter "FullyQualifiedName!~LiveIntegrationTests" --verbosity quiet -m:1` encerrou com exit 0: 5.298 aprovados, 256 ignorados, 0 falhas/5.554 resultados em 17 assemblies. Provedores live foram excluídos; ignores opt-in/plataforma não contam como aprovação.
- NebulaPython completo passou 701/701 usando `uv`, Python 3.10 e arquivos `requirements.lock` e `requirements-test.txt`.
- Não houve consulta a DB operacional/API externa nem acesso a runtime instalado/produção. Isso é evidência local de source/teste, não valida CI hospedada, Linux nativo ou instalação.
- Homologação formal mantém 2/7 (28,6%), sem crédito; sem release.

## Auditoria focada Nebula, imagens localizadas e restore — 2026-10-25 10:36 BRT

- Regressões Windows/.NET 10 Release: `TmdbUtilsTests|ProviderManagerImageProviderTests` passou 32/32; `NebulaDownloaderStartupTests|NebulaHostedServiceConfigurationTests` passou 48/48.
- A auditoria não encontrou prova ponta a ponta de TMDb localizado até persistência; os testes atuais cobrem idioma/cache/filtro e persistência separadamente. Isso é lacuna de cobertura, não prova de defeito determinístico.
- A primeira execução NebulaPython pela raiz falhou na coleta por diretório de imports incorreto; a tentativa pelo Python global foi bloqueada pelo guard de runtime isolado. Repetidos `test_upload_checkpoint.py`, `test_main_upload_worker.py` e `test_strm_downloader.py` com `uv` em venv Python 3.10 isolada e `requirements.lock` + `requirements-test.txt`: 53/53. Não foram instaladas dependências globais.
- Continuam pendentes: E2E da imagem localizada até metadados persistidos; subprocesso e transferência pelo artefato Nebula instalado; replay de restore do IntroSkipper em Linux/MariaDB descartável. A auditoria dos agentes confirmou que as suítes atuais não cobrem esses fluxos integrados.
- Sem acesso a APIs externas, banco operacional, runtime instalado ou produção. Homologação formal 2/7 (28,6%), sem crédito; sem release.

## Recovery de lock MariaDB com resposta perdida — 2026-10-24 19:11 BRT

- Em `ItemPersistenceDatabaseLock.Acquire`, a exceção durante `GET_LOCK` podia ocorrer após o servidor adquirir o lock atual; o cleanup síncrono liberava somente `acquired` locks confirmados, deixando o lock ambíguo retido na conexão. Corrigido: síncrono e assíncrono liberam `min(acquired + 1, requested)`.
- Teste primeiro falhou por helper ausente (RED); após corrigir, `ItemPersistenceDatabaseLockTests` Release passou 12/12. Solução Release passou 5.142, ignorou 242, falhou 0/5.384 em 17 assemblies; excluído `DramaFindsLiveIntegrationTests` (API externa ao vivo).
- A documentação oficial MariaDB define `RELEASE_LOCK` como retorno `NULL` quando o lock nomeado não existe, sem liberar outro lock; isso sustenta tentar soltar o stripe ambíguo, mas não substitui teste contra MariaDB real: [MariaDB RELEASE_LOCK](https://mariadb.com/docs/server/reference/sql-functions/secondary-functions/miscellaneous-functions/release_lock).
- `git diff --check HEAD` passou na candidata; portal local 155/155, JSON válido e diff check passou após corrigir uma expectativa do teste de contrato. MariaDB descartável indisponível; sem runtime, produção, integração à branch ou release. Homologação formal 2/7 (28,6%), sem crédito.

## Regressão candidata .NET + NebulaPython — 2026-10-24 19:00 BRT

- Busca estática dos writers de `BaseItemImageInfos` nas fontes de servidor encontrou `SaveImagesCoreAsync`, regravação em `SaveBaseItemEntities`/`UpdateOrInsertItemsCore`, exclusão em `DeleteItemsUnderLocks` e rotina `FixBaseItemImageInfos`. Os três caminhos de persistência de item usam `ItemPersistenceDatabaseLock`; FixDates adquire os 16 stripes. Escopo limitado às referências diretas encontradas no código-fonte, sem teste concorrente MariaDB nesta sessão.
- Na worktree candidata `codex/server-image-deadlock-next`, baseada em `origin/main` v12.1.35 SHA `d51f4f38`, `dotnet test MulletaFlix-master/MulletaFlix.sln --configuration Release --filter "FullyQualifiedName!~DramaFindsLiveIntegrationTests" --verbosity quiet -m:1` terminou exit 0: 5.139 aprovados, 242 ignorados, 0 falhas/5.381 em 17 assemblies. Apenas `DramaFindsLiveIntegrationTests` foi excluído por API externa ao vivo.
- NebulaPython com `uv run --isolated --python 3.10 --with-requirements requirements.lock --with-requirements requirements-test.txt python -m pytest tests -q`: 660/660 aprovados. A chamada preliminar pelo launcher direto `pytest` falhou na coleta por `sys.path`; a repetição via `python -m pytest` no diretório `Tools/NebulaPython` passou.
- Portal local 154/154; JSON válido; `git diff --check` limpo (avisos CRLF/LF). MariaDB não foi executado; `MULLETAFLIX_TEST_MARIADB_CONNECTION_STRING` ausente e ferramentas Docker/MariaDB não encontradas. Não houve conexão ao listener operacional.
- Patch permanece não integrado; CI remoto, runtime, Linux nativo e produção sem validação. Homologação formal 2/7 (28,6%), sem crédito; nenhuma release/publicação.

## Regressão Nebula Python Windows — 2026-10-24 12:05 BRT

- `py -3.10 -m venv` em caminho temporário, dependências de runtime instaladas por `pip install --require-hashes -r requirements.lock` e ferramentas de teste por `requirements-test.txt`.
- `python -m pytest tests -q -p no:cacheprovider`: **694 passed in 11.23s**, Windows, Python 3.10.
- Não valida Linux/macOS, Telegram/MongoDB/Supabase reais, runtime instalado, produção nem cobertura medida. O ambiente temporário foi criado em `%TEMP%`; tentativa de remoção foi bloqueada pela ferramenta, sem contorno.
- Portal registra a evidência localmente; homologação formal permanece 2/7 (28,6%), sem crédito.

## Releitura do log MariaDB 1213 de imagens — 2026-10-24 12:00 BRT

- O anexo repete os `DELETE BaseItemImageInfos` concorrentes para um `ItemId`, retries e aviso posterior de heartbeat Kestrel. O HTTP 200 inicial não confirma persistência das imagens.
- A implementação candidata atual mantém semaphore por stripe no processo e advisory `GET_LOCK` MariaDB em `SaveImagesAsync`. A evidência anterior de DLL/runtime não associa este anexo a PID/assembly; runtime anterior ou writer externo não estão confirmados.
- Portal: `node --test portal-site/tests/homologacao.test.mjs` passou 109/109; JSON válido; `git diff --check` sem erro de whitespace (avisos de normalização CRLF/LF).
- Nenhuma alteração de runtime, instalação, banco ativo ou release nesta sessão. Homologação formal permanece 2/7 (28,6%).

## Regressão build-inclusive e lifecycle de restore — 2026-10-24 11:56 BRT

- `dotnet test MulletaFlix.sln --configuration Release --no-restore --logger 'console;verbosity=minimal' -m:1` terminou exit 0: 17 projetos, 5.272 aprovados, 265 ignorados, 0 falhas/5.537 no Windows/.NET 10 Release. Ignorados incluem integração MariaDB/MongoDB opt-in, Linux/macOS e providers live.
- `ItemPersistenceServiceTests` recompilado Release: 31/31. `IntroSkipper.Integration.Tests`: 14 aprovados/31 ignorados; nenhuma conexão foi feita com o banco ativo.
- Revisão de dois auditores: restore ainda não valida ACL efetiva/owner; lease pode criar diretório/arquivo antes da validação do backup; `FileSystemRestoreTransaction` usa pathname em apply, rollback e cleanup; replay reutiliza esse fluxo. Primitivas Linux têm janelas entre verificação e mutação.
- Formal 2/7, sem crédito. Sem Linux nativo, ACL real, restore adversarial integrado, runtime/produção, release ou publicação remota. A árvore está 8 commits atrás do remoto e com 144 paths modificados/não rastreados; não usar como release integral.
- Mapa atualizado; sem alteração de código runtime nesta sessão. Ver auditoria detalhada em `MulletaFlix-master/docs/backup-coverage-audit.md` e sessão Obsidian `2026-10-24-MulletaFlix-full-server-regression-and-restore-audit-1156`.

## Regressão build-inclusive e restore focal — 2026-10-23 19:17 BRT

- `dotnet test MulletaFlix.sln --configuration Release --no-restore --logger 'console;verbosity=quiet' -m:1` recompilou o snapshot e terminou sem falhas nos 17 projetos: 5.247 aprovados, 256 ignorados, 0 falhas/5.503 resultados em Windows/.NET 10.
- Execução focal `FullSystemBackup` no mesmo snapshot recompilado: 86 aprovados, 6 ignorados (Linux-only), 0 falhas/92. O projeto amplo Implementations reportou 1.588 aprovados, 72 ignorados, 0 falhas/1.660.
- Ignorados incluem Linux-only, integrações opt-in e provedores live. O run não verifica ACL efetiva, Linux nativo, runtime instalado, produção ou aceite formal.
- Portal local atualizado para registrar o evento; homologação formal permanece 2/7 (28,6%), sem crédito. GitHub `main` ainda serve o JSON de 20/10 (SHA `b08db3c7f4804aa0280952e4898908f7e80f40dd`); escrita já foi negada pela integração com HTTP 403 em tentativa anterior. Sem release ou publicação nesta etapa.
- Mapa técnico conferido, estrutura inalterada. Nenhum fonte de runtime alterado. Ver sessão do vault `[[Sessões/2026-10-23-MulletaFlix-server-regression-refresh-1917]]`.

## Regressão completa .NET e Nebula Python — 2026-10-23 19:05 BRT

- `dotnet test MulletaFlix.sln --configuration Release --no-build --no-restore --logger 'console;verbosity=minimal' -m:1` terminou com exit code 0 em Windows/.NET 10. Os 17 projetos reportaram 5.247 testes aprovados, 256 ignorados e 0 falhas (5.503 resultados).
- `py -3.14 -m pytest -q` em `MulletaFlix-master/Tools/NebulaPython` passou 688/688.
- Contrato local do portal passou 72/72; JSON válido, `node --check portal-site/homologacao.js` e `git diff --check` passaram.
- Portal remoto: leitura no GitHub confirmou `main`/JSON ainda em 20/10 (SHA `b08db3c7f4804aa0280952e4898908f7e80f40dd`). Nova tentativa `github_update_file` via Contents API retornou HTTP 403 `Resource not accessible by integration`; atualização local não foi publicada, nenhum commit/deployment ocorreu. Requer restauração da permissão de escrita da integração.
- Os ignorados incluem testes Linux-only e testes opt-in que dependem de MongoDB/MariaDB ou serviços externos. Não houve execução Linux, contra bancos reais, runtime instalado ou produção nesta rodada; nenhum crédito de homologação formal é atribuído.
- Homologação formal permanece 2/7 (28,6%); o restore ainda depende de decisão de trust/ACL, integração handle-relative completa e verificação adversarial multiplataforma. Sem alteração de runtime ou release. O checkout já continha alterações não relacionadas, preservadas.

## Retry do refresh de diretório Nebula — 2026-10-23

- Causa confirmada: `NebulaDirectoryRefreshQueue` removia a pasta pendente antes de chamar o refresh rclone; exceção era apenas registrada e a pasta não era reagendada.
- Correção: falhas reagendadas com backoff exponencial iniciado em 5 s e limitado a 5 min. Fila segue sequencial, outros diretórios continuam processados; evento novo coalesce e substitui retry pendente. Shutdown cancela espera e operação ativa.
- Busca de chamadas: `NebulaFtpManager` instancia a fila; conclusão de upload enfileira diretórios. A mudança é na fila compartilhada, sem alteração de API/DI ou pacote.
- Teste: `dotnet test tests/Jellyfin.Server.Implementations.Tests/Jellyfin.Server.Implementations.Tests.csproj --configuration Release --no-restore --filter FullyQualifiedName~NebulaDirectoryRefreshQueueTests` — 6 aprovados, 0 ignorados/falhas (Windows/.NET 10).
- Não validado: rclone real, disco N, runtime instalado, Linux/CI remota, produção e refresh periódico de 15 minutos. Homologação formal permanece 2/7 (28,6%), sem novo crédito. Nenhuma release criada; checkout continua sujo e 8 commits atrás de `origin/main`.

## 2026-10-23 — regressão ampla repetida .NET e NebulaPython

`dotnet test MulletaFlix.sln --configuration Release --no-restore --no-build --filter 'FullyQualifiedName!~Integration' --logger 'console;verbosity=minimal' --verbosity quiet -m:1` terminou exit 0 no Windows/.NET 10: 5.221 aprovados, 72 ignorados, 0 falhas/5.293 resultados em 15 projetos. `py -3.14 -m pytest -q` passou 688/688 em NebulaPython. Testes ignorados não contam como aprovados; o filtro .NET exclui nomes `Integration`. Isto não valida Linux/CI remota, serviços externos, runtime instalado, produção ou homologação formal. Formal continua 2/7 (28,6%), sem crédito novo. Nenhuma release criada.

## 2026-10-23 — varredura ampla local .NET/Python

`dotnet test MulletaFlix.sln --configuration Release --no-restore --no-build --verbosity quiet -m:1` percorreu os 17 projetos .NET no Windows/.NET 10; cada resumo reportou zero falhas, 5.236 aprovados e 252 ignorados. O host fechou antes de expor o exit code agregado; o registro é baseado nos resultados individuais, não em um código de saída global. Nebula Python passou 688/688 com `py -3.14 -m pytest -q`; pytest já estava instalado nesse runtime, nenhum pacote foi instalado. Nenhum serviço externo/produção acessado. Homologação formal permanece 2/7; TOCTOU P0 sem mudança. Detalhes em `MulletaFlix-master/docs/backup-coverage-audit.md`.

## 2026-10-23 — restore handle-relative: auditoria de integração

Dois exames read-only mapearam o limite seguro de integração: extração, rollback, commit/limpeza, journal/lease e replay devem migrar juntos; o archive de entrada requer contrato de confiança separado. Gaps adicionais no protótipo: corrida Linux `mkdirat`→`openat`, corrida `statx`→`unlinkat`, falta de ABI Linux/musl testada, APIs NT sem matriz de filesystems e ACL não validada. `FullSystemBackup` foi reexecutado em Windows/.NET 10: 79 aprovados, 2 Linux-only ignorados, 0 falhas. Não houve mudança de runtime; helper continua isolado, homologação formal 2/7 sem crédito, sem release ou produção. Fonte primária `statx(2)`: https://man7.org/linux/man-pages/man2/statx.2.html. Detalhes e próximos gates em `MulletaFlix-master/docs/backup-coverage-audit.md`.

## 2026-10-23 — rejeição de symlink como origem de rename Linux

`BackupRestoreDirectory.Rename` agora rejeita symlink fonte no backend Linux antes de chamar `renameat`/`renameat2`; teste de regressão Linux-only confirma link e destino apontado permanecem intactos. Validação local Windows Release: helper 17 aprovados/3 ignorados; FullSystemBackup 79 aprovados/3 ignorados, 0 falhas; format verify e diff check passaram. Linux não executou, logo a nova branch ainda aguarda CI Linux. Risco: tipo inspecionado via `statx` separado da syscall de rename, dependente da fronteira ACL confiável. Helper segue sem caller de runtime; homologação formal 2/7, sem crédito ou release. Detalhes em `MulletaFlix-master/docs/backup-coverage-audit.md`.

## Sync M3U preserva manifesto após falhas temporárias de link — 2026-10-23 12:36 (-03)

- Em modo `download`, candidatos filtrados pela validação de disponibilidade ou uma playlist sem mídia diante de manifesto não vazio podiam levar à exclusão de arquivos anteriores e a um manifesto parcial/vazio. Novo helper `MidiaStorageOnlineManifestCleanup` adia a limpeza e preserva o manifesto anterior quando a validação é incompleta ou a playlist chega vazia; uma validação completa preserva a exclusão normal de entradas realmente ausentes.
- `MidiaStorageOnlineManifestCleanupTests`: 4/4; `Jellyfin.Providers.Tests` Release: 862 aprovados, 13 ignorados, 0 falhas; regressão completa `dotnet test MulletaFlix.sln --configuration Release --no-build --no-restore --filter "FullyQualifiedName!~Integration" --verbosity quiet` terminou exit code 0. A saída de resumo agregado da execução foi truncada; os totais exatos globais não foram atualizados. A primeira regressão ampla teve 1 falha em `NebulaMongoAdmissionLeaseTests.DisposeAsync_StopsHeartbeatAndReleasesOnlyOnce`; repetição focal passou 1/1.
- Portal `node --test tests/homologacao.test.mjs`: 264/264. Evento publicado em `Mulletaflix-Portal:main`, commit `c324995`; endpoint público respondeu HTTP 200, confirmou o evento e manteve 2/7 (28,6%). Nenhum sync M3U externo, filesystem real, produção, instalação ou Linux foi validado. Sem crédito de homologação formal; nenhuma release criada.
- Achados separados em auditoria read-only: possível estado Nebula `staging` preso após falha pós-claim e TOCTOU no restore por pathname. Não alterados nesta mudança; registrar como pendências.
- Mapa técnico conferido: helper interno no fluxo existente; nenhuma API, DI, dependência ou topologia nova. Checkout server segue sujo e 8 commits atrás de `origin/main`.

## Restore e crash replay em MariaDB descartável — 2026-10-23 10:51 (-03)

- `dotnet test tests/IntroSkipper.Integration.Tests/IntroSkipper.Integration.Tests.csproj --configuration Release --no-restore --filter 'FullyQualifiedName~BackupRestoreMariaDbTests'` passou 4/4 em Windows/.NET 10 contra MariaDB 11.4.4 descartável, loopback porta 33099. Inclui round-trip/rollback dos contextos relacionais, recuperação após confirmação de commit perdida, encerramento real do processo entre commit relacional e commit de arquivos com replay, e rejeição das duas connection strings inseguras.
- Regressão local complementar `dotnet test tests/Jellyfin.Server.Implementations.Tests/Jellyfin.Server.Implementations.Tests.csproj --configuration Release --no-restore --filter 'FullyQualifiedName~FullSystemBackup' --verbosity quiet`: 62/62 aprovados, 0 ignorados/falhas.
- A primeira execução isolada detectou dois defeitos do próprio teste: recovery reutilizava o callback que simulava falha após cada commit, e o processo filho não expunha stderr. O teste agora cria serviço sem injeção de falha na recuperação (como após restart) e inclui stdout/stderr no erro de processo filho. Reexecução limpa 4/4. Build concluiu com 44 avisos de analisadores preexistentes nos arquivos de teste; zero erros.
- MariaDB foi inicializado num datadir temporário independente e escutou apenas `127.0.0.1:33099`; nenhuma conexão foi feita ao serviço operacional `127.0.0.1:3306` nem ao MongoDB. O processo da porta 33099 foi encerrado. Dois diretórios temporários desta sessão (~285 MiB combinados) permanecem em `%TEMP%`: a remoção recursiva foi negada pela política da ferramenta; sem tentativa de contornar a restrição.
- H02 recebe evidência técnica completa 4/4 e passa de andamento para concluído; homologação técnica agregada 2/7 (28,6%). Isso não é aceite formal de produção: H03 permanece em andamento por TOCTOU e domínios/consistência restantes; H04 CI remota bloqueada; instalação/runtimes e E2E real pendentes; H07 signoff não dado. Nenhuma release, instalação ou produção foi alterada.
- Portal de homologação publicado no `main` de `Mulletaflix-Portal`, commit `8bc4a7c8912e6edb2fc19e7ebcd7cab2ba7402b4`; contratos 262/262, JSON válido e `git diff --check` aprovados. Vercel Production deployment para o SHA ficou READY; endpoint público HTTP 200 confirmou H02 completed, 2/7 (28,6%), signoff pending e o evento novo.
- Mapa técnico conferido em 23/10/2026: nenhuma mudança de módulo, API, classe de runtime, dependência ou fluxo de produção; houve apenas ajuste do harness de testes de integração.

## Regressão ampla do servidor e NebulaPython — 2026-10-23 10:27 (-03)

- `dotnet test MulletaFlix.sln --configuration Release --no-restore --filter "FullyQualifiedName!~Integration" --verbosity quiet` terminou exit code 0 em Windows/.NET 10: 5.248 aprovados, 69 ignorados, 0 falhas/5.317 resultados. A soma foi conferida pelos resumos de cada assembly emitidos pelo processo. O filtro exclui casos cujo nome qualificado contém `Integration`; não equivale à matriz de CI nem executa integrações externas/MariaDB/Mongo.
- Projetos com resumos observados: Providers 849/849; API 763 aprovados/3 ignorados; Server 74/74; Server.Implementations 1.559 aprovados/66 ignorados. Os demais projetos e a saída completa constam da execução; não se afirma validação Linux ou remota.
- NebulaPython em `nebula/.venv` passou 685/685 em 13,90 s. Não houve serviço real MongoDB/Supabase/Telegram, instalação, runtime de produção ou operação em mídia real.
- Auditoria read-only paralela confirmou o gap P0: restore/replay/journal e fluxos irmãos ainda combinam validação de caminho com mutação posterior por pathname; testes não fazem troca concorrente determinística de ancestral. Reutilizar `AvatarFileStore` não cobre transações aninhadas do restore.
- Formal do servidor permanece 1/7 (14,3%). Sem mudança de runtime, integração de release, instalação ou produção. Checkout `64a33dcf`, 103 paths modificados/não rastreados e 8 commits atrás de `origin/main`; preservar mudanças existentes.

## Filtro e preferência de idioma das artes — pt-BR/pt — 2026-10-22

- `ProviderManager` agora usa correspondência por código ISO 639-1 base ao filtrar e ordenar imagens; para preferência `pt-BR`, uma imagem reportada como `pt` não é descartada nem perde para inglês. Correspondência regional exata mantém prioridade maior; inglês permanece fallback.
- `dotnet test tests/Jellyfin.Model.Tests/Jellyfin.Model.Tests.csproj -c Release --no-restore --filter 'FullyQualifiedName~EnumerableExtensionsTests'`: 7 aprovados, 0 ignorados/falhas.
- `dotnet test tests/Jellyfin.Providers.Tests/Jellyfin.Providers.Tests.csproj -c Release --no-restore --no-build --filter 'FullyQualifiedName~ProviderManagerTests'`: 73 aprovados, 0 ignorados/falhas.
- `dotnet format whitespace --verify-no-changes` passou nos quatro arquivos alterados; `git diff --check` passou. `IncludeAllLanguages` e chamadas de produção não executam TMDb real. Sem validação visual de *Invasão Zumbi 2*, release ou produção; Fanart pode ser plugin externo.

## TMDb — todas as línguas na seleção de imagens — 2026-10-22

- Os cinco providers receberam uma regressão em `IncludeAllLanguages`: query do TMDb limitava o conjunto de artes a idioma preferido, sem idioma e inglês. Quatro providers agora usam endpoints separados de imagens sem filtros; o provider de episódio mantém o mapeamento de ordem por detalhe, com filtros vazios. TMDbLib 3.0.0 trata `null` como default do cliente; strings vazias omitem parâmetros.
- Cache de arte sem idioma filtra por ID e entidade por uma hora; metadata localizado mantém as dimensões de idioma/região já adicionadas.
- Release focal `FullyQualifiedName~Tmdb|FullyQualifiedName~GetAvailableRemoteImages_IncludeAllLanguages` passou 39/39. O teste novo confirma que ProviderManager não remove idiomas quando `IncludeAllLanguages=true`; não faz chamada de rede.
- `dotnet format whitespace` executado; modo de verificação sem alterações pendente. `git diff --check` focal pendente.
- Nenhuma chamada TMDb autenticada, refresh de Invasão Zumbi 2, alteração de arquivos de mídia, runtime/instalação/produção ou release foi testada/executada. Item persistido exige refresh após futura instalação. Formal 1/7 (14,3%); sem crédito de homologação local.
- Portal: publicar estado desta correção após consolidar os gates; evidência da publicação anterior não comprova esta correção.

## Revalidação da preferência de idioma das artes TMDb — 2026-10-22 10:25 (-03)

- `dotnet test tests/Jellyfin.Providers.Tests/Jellyfin.Providers.Tests.csproj -c Release --no-restore --filter FullyQualifiedName~Tmdb --logger 'console;verbosity=minimal'` recompilou e passou **38/38**, sem ignorados ou falhas. O filtro focal `TmdbUtilsTests` passou **20/20**.
- Busca nos call sites confirmou que os cinco image providers (filme, série, temporada, episódio e coleção) usam a política de idioma do servidor. Quatro consultam endpoints de imagem sem filtros; o provider de episódio preserva mapeamento de ordem com filtros vazios. `git diff --check` focado deverá ser repetido após o ajuste.
- A chamada inicial de `git diff --check` nesta sessão incluiu um caminho inválido e falhou; a verificação foi repetida com caminhos existentes e passou. A falha de comando não altera o resultado dos testes.
- Nenhuma chamada autenticada TMDb, atualização de *Invasão Zumbi 2*, teste visual de runtime, instalação ou produção foi feita. Fanart segue sem implementação localizada no checkout. Imagens existentes exigem refresh após uma release futura; a homologação formal segue 1/7 (14,3%), sem crédito por teste local.
- Portal de homologação publicado em `Mulletaflix-Portal:main`, commit `1d08f2d625951c0254dc66329f659669ac41bb87`; Vercel Production `READY` para esse SHA (`dpl_92vbNrBjTKyT29xUNASpdrNTFKsv`). O endpoint canônico `/homologacao-status.json` respondeu HTTP 200 e continha o evento; formal segue 1/7.

## Restore integral — revalidação TOCTOU — 2026-10-22 09:42 (-03)

- O filtro `dotnet test tests/Jellyfin.Server.Implementations.Tests/Jellyfin.Server.Implementations.Tests.csproj -c Release --no-restore --filter FullyQualifiedName~FullSystemBackup` recompilou dependências/server e passou **50/50**, sem falhas ou ignorados.
- Investigação de código confirmou que a restauração rejeita reparse points estáticos e caminhos lexicais fora da raiz, mas ainda grava/move por caminho (`Directory.CreateDirectory`, `FileStream`, `File.Move`, `File.Delete`) após validações separadas. A janela TOCTOU continua aberta; 50/50 é regressão funcional, não prova de segurança concorrente.
- O teste `RestoreBackupAsync_RejectsReparsePointInsideRestoreRoot` não cobre substituição entre verificação e uso. Próximo critério: teste determinístico que troca diretório por link precisamente antes da operação de staging e demonstra zero escrita fora da raiz.
- Investigação das primitivas: Linux `openat2`/operações relativas por dirfd é candidata; no Windows, `NtCreateFile` com `RootDirectory` é API interna e sujeita a mudanças conforme Microsoft, portanto nenhuma implementação foi aprovada nesta sessão. Referências: https://man7.org/linux/man-pages/man2/openat2.2.html ; https://learn.microsoft.com/en-us/windows/win32/devnotes/calling-internal-apis ; https://learn.microsoft.com/en-us/windows/win32/api/winternl/nf-winternl-ntcreatefile
- Dois scouts read-only foram encerrados após completar suas análises. Sem código runtime alterado nesta sessão; TOCTOU, processo kill/restart, MariaDB descartável, validação FK, consistência temporal e aceite formal permanecem pendentes. Homologação 1/7 (14,3%); sem produção, instalação, integração, release ou acesso à MariaDB operacional.
- Portal homologação publicado no Git `Mulletaflix-Portal:main`, commit `c28d9416e8ae545f5e413e632dcdbdbc253f80ea`; contrato 229/229, deployment Vercel Production `READY`, endpoint público HTTP 200 confirmou o evento e manteve homologação formal em 1/7 (14,3%).

## Journal e replay crash recovery do restore integral — 2026-10-22

- `BackupRestoreRecoveryJournal` persiste fora dos roots substituídos o ID da operação, o caminho do backup, tamanho, data e SHA-256. No startup, antes de inicializar o host principal, o servidor valida e reaplica o mesmo backup; journal/arquivo inválido ou arquivo alterado bloqueia o início e preserva a evidência. Sidecars determinísticos permitem retomar uma troca de arquivos interrompida, inclusive para destinos originalmente ausentes. Um restore novo não passa por cima de recovery pendente; a linha de comando não duplica o mesmo arquivo recuperado.
- Testes focais `BackupServiceTests`: 41 aprovados, 0 ignorados/falhas, incluindo conflito `.bak` + `.absent` com preservação do alvo/sidecars/journal. Projeto amplo `Jellyfin.Server.Implementations.Tests`: 1.541 aprovados, 66 ignorados, 0 falhas (1.607 total). `dotnet format whitespace --verify-no-changes` nos quatro C# alterados e `git diff --check` aprovados.
- A matriz representa estados de disco/journal montados pelos testes; processo não foi morto e reiniciado. Sem MariaDB descartável nesta rodada, CI remota, runtime instalado, produção, instalação ou release. O início bloqueado cobre o host principal, mas não o listener de setup criado antes desse ponto. Formal permanece 1/7 (14,3%), sem crédito de homologação por testes unitários.
- Portal atualizado em `Mulletaflix-Portal:main`, commit `6dfb68f`; contrato 228/228 e endpoint público `/homologacao-status.json` HTTP 200 confirmou o evento e formal 1/7 (14,3%). Ver `MulletaFlix-master/docs/backup-coverage-audit.md` e decisão `2026-10-22-backup-restore-crash-recovery-replay.md`. Worktree principal preexistente sujo e 8 commits atrás; alterações não integradas.

## Suíte ampla .NET e revalidação Nebula — 2026-10-22 03:35 (-03)

- Primeira execução `dotnet test MulletaFlix.sln -c Release --no-restore` terminou exit 1 com uma falha em `LibraryBackgroundOperationGateTests.AddMediaPath_WhenRefreshFails_RestartsMonitorAndReleasesAdmission`. Reprodução isolada passou 1/1. A leitura do teste confirmou corrida: o callback `ILibraryMonitor.Start()` sinaliza antes de `finally` liberar o lease; a asserção podia competir com a liberação.
- Corrigido somente o teste: espera limitada/cancelável até `LibraryBackgroundOperationGate.TryAcquire()` voltar a aceitar operação. Regressão `Jellyfin.Api.Tests` Release passou 763 aprovados, 3 ignorados, 0 falhas; suíte .NET completa em Release, `--no-restore --no-build`, terminou exit 0. `dotnet format whitespace --verify-no-changes` no arquivo alterado passou. Projetos com resumos capturados: Providers 818/818; Server.Implementations 1.537 aprovados, 66 ignorados, 0 falhas; API 763 aprovados, 3 ignorados, 0 falhas; Model 684/684; Naming 681/681; Network 124/124; LiveTv 75/75; Server 74/74; Common 31/31; Extensions 144/144; MediaEncoding.Hls 18/18; Keyframes 3/3. Há projetos adicionais no run, portanto não somar apenas esta lista como total da solução.
- Nebula Python 3.14: suíte completa 684/684. Serviço Mongo local está Running/Automatic e porta TCP 127.0.0.1:27017 aceita conexão agora. O log anterior de connection refused não foi reproduzido no nível TCP; autenticação, ping/consulta, cursor e escrita Supabase não foram testados, então a causa histórica permanece não determinada.
- Worktree principal continua suja, 48 paths alterados após o ajuste, HEAD `64a33dcf` e 8 commits atrás de `origin/main` (release pública v12.1.35); mudanças prévias preservadas, sem sincronização. Nenhuma instalação, banco operacional, Telegram/Supabase, CI remota, produção, pacote ou release do servidor.
- Formal permanece 1/7 (14,3%), sem crédito por testes locais; gates de backup crash-safe, plataforma/CI, runtime instalado, E2E de mídia e aceite seguem abertos. Mapa técnico conferido; somente um teste existente mudou, sem novo módulo/API/dependência/fluxo.
- Portal publicado em `Mulletaflix-Portal:main`, commit `8029fd5`; contrato `tests/homologacao.test.mjs` 227/227, `node --check homologacao.js`, parse JSON e `git diff --check` passaram. Endpoint público `/homologacao-status.json` HTTP 200 confirmou `generatedAt=2026-10-22T03:35:52-03:00`, novo evento e formal 1/7 (14,3%).

## Revalidação de retry Nebula e crash-consistency do restore — 2026-10-22 03:11 (-03)

- O usuário confirmou manter retentativas automáticas quando Telegram pode ter aceitado uma parte mas a resposta ou o checkpoint Mongo se perdeu. O código local já registra a intenção/checkpoint, reconcilia por UUID/parte/SHA-256 antes de reenviar e adia a fila quando a busca é inconclusiva; não foi necessário alterar comportamento nesta revalidação.
- Em venv temporária Python 3.10, criada com o lock de dependências e dependências de teste isolados, os seis grupos focados de checkpoint/envio/worker/scanner/fila passaram 63/63. A tentativa anterior no Python global foi recusada pelo guard antes da coleta; nenhuma dependência global foi instalada.
- `dotnet test ... --filter FullyQualifiedName~RestoreBackupAsync_` em Release passou 12/12. Essa cobertura não simula encerramento abrupto: a revisão da fonte confirma rollback filesystem apenas em memória, commit relacional antes de `fileRestore.Commit()` e ausência de journal/recuperação no startup. O risco de divergência após crash permanece aberto.
- Sem Telegram/Mongo/MariaDB operacional, runtime instalado, CI remota, produção, instalação ou release. Homologação formal permanece 1/7 (14,3%); testes focados não concedem crédito parcial.
- Portal atualizado em `Mulletaflix-Portal:main`, commit `5f17301`; contrato `tests/homologacao.test.mjs` 226/226, `node --check`, JSON e `git diff --check` passaram. Endpoint público HTTP 200 confirmou ambos eventos e 1/7 (14,3%).

## FullSystemBackup — cobertura dos modelos EF de mídia — 2026-10-22

- Fato confirmado no checkout: `BackupService` injeta e serializa/restaura somente propriedades de `MulletaFlixDbContext`. Quatro modelos separados (`MoviesDbContext`, `SeriesDbContext`, `ChannelsDbContext`, `BooksDbContext`) são provisionados/populados pela migração de domínio, sem captura/restauração própria.
- `rg -l` não encontrou escritor API/serviço desses modelos fora das definições, DI, migração e `DomainDataMigrator`; portanto não há evidência suficiente para afirmar perda atual. É lacuna de cobertura antes de ativar esses modelos como fonte operacional.
- Sem mudança de código ou testes nesta reauditoria. A regressão prévia `BackupServiceTests` 32/32 não cobre esse contrato multi-contexto. Homologação formal 2/7; sem release.

## Supabase backup/restore — mensagens de erro operacionais — 2026-10-22

- `NebulaErrorMessageFormatter` limita a 512 caracteres e normaliza as mensagens expostas por quatro caminhos de erro em `NebulaSupabaseSyncService`; logs estruturados preservam exceções integrais. Sem alteração de retry/conectividade.
- Testes focados: 65/65; assembly Implementations: 1.532 aprovados, 66 ignorados, 0 falhas. `git diff --check` aprovado e busca da atribuição direta `result.Message = $"Erro: {ex.Message}";` sem ocorrências remanescentes.
- Limite: Mongo/Supabase não consultados; status local do serviço e TCP não confirmam causa da falha histórica. Homologação formal 2/7; sem release.

## Restore ZIP — regressão focada atual — 2026-10-22

- `dotnet test MulletaFlix-master/tests/Jellyfin.Server.Implementations.Tests/Jellyfin.Server.Implementations.Tests.csproj -c Release --no-restore --filter FullyQualifiedName~FullSystemBackup.BackupServiceTests`: 32 aprovados, 0 ignorados/falhas. A contagem antiga de 41 testes no TODO não corresponde ao filtro/projeto executado neste checkout.
- Essa suíte cobre os cenários unitários de backup/restore atualmente presentes, mas não prova segurança TOCTOU, recuperação após crash, contextos externos ou integração MariaDB descartável. Esses gates continuam abertos; sem alteração de produção/release.
- O opt-in `MULLETAFLIX_TEST_MARIADB_CONNECTION_STRING` está ausente. A porta `127.0.0.1:3306` está em LISTEN por `mysqld`; o processo/banco não foi usado porque não há evidência de que seja descartável.

## Nebula — retry do backup automático Supabase — 2026-10-21 23:44 (-03)

- `NebulaSupabaseSyncService.RunAutomaticBackupLoopAsync` agora inspeciona o resultado do backup; falha retornada, exceção e timeout acionam retry automático exponencial (1, 2, 4, 8, 16, 32 min), limitado ao intervalo normal. Sucesso zera a sequência; cancelamento do serviço encerra o ciclo. A primeira tentativa continua imediata.
- Testes determinísticos `NebulaSupabaseSyncTests`: 62/62; suíte completa `Jellyfin.Server.Implementations.Tests` Release: 1.527 aprovados, 66 ignorados, 0 falhas (1.593); build Release de `Jellyfin.Server.csproj`: 0 avisos/0 erros; `git diff --check` aprovado.
- Rechecagem read-only: serviço Mongo local Running/Automatic e TCP 127.0.0.1:27017 acessível. Isso não valida autenticação, consulta do cursor nem escrita/backup Supabase; não houve conexão a Supabase, acesso a dados, mudança em produção, CI remota ou instalação.
- Homologação formal permanece 2/7 (28,6%); testes locais não contam como aceite operacional. Sem release do servidor. Portal atualizado em Git `main`, commit `b811688`; contrato 222/222, JSON e `node --check` aprovados. Deployment confirmado: endpoint público HTTP 200 e evento visível.
- Estrutura conferida: alteração no ciclo interno da classe existente, sem endpoint, módulo, dependência ou registro DI novo; o Mapa técnico foi atualizado. Sessão: `[[Sessões/2026-10-21-MulletaFlix-supabase-auto-backup-retry]]`; decisão: `[[Decisões/2026-10-21-supabase-automatic-backup-retry]]`.

## Release 12.1.31 — rejeição de backup relacional incompleto — 2026-10-21

- `BackupService` agora valida a lista `DatabaseTables` e todas as entradas JSON relacionais esperadas antes de copiar Config/Data/Root ou abrir o banco. Tabela não declarada, entrada ausente ou nome não suportado causa `InvalidDataException`.
- Regressão `FullSystemBackup`: 36/36. Suíte `Jellyfin.Server.Implementations.Tests` Release: 1.512 aprovados, 65 ignorados, zero falhas. Os casos ignorados incluem integrações Mongo/MariaDB opt-in e plataformas.
- O backup integral permanece incompleto: contextos EF independentes, Mongo/Supabase, criptografia, consistência de snapshot, restore completo e produção não foram cobertos por esta mudança. Ver `MulletaFlix-master/docs/backup-coverage-audit.md`.
- Focal `FullSystemBackup`: 36/36; suíte `Jellyfin.Server.Implementations.Tests` Release: 1.512 aprovados, 65 ignorados, zero falhas. `git diff --check` aprovado. ZIP Windows 388.592.231 bytes, SHA-256 `585BEA0EDD2A4136EEAEEB6A2921A46F8519A8B7246ED7D910815E6B41BCB700`; instalador Windows 423.407.911 bytes, SHA-256 `1F34573B194585DC1985D8ED6E06F330F1F893356D7A30502FED0E244B17DD86`; Linux tar.gz 137.184.365 bytes, SHA-256 `B51CA184B835A0408AF0BD48905946AEF3782C768F162D3094ED3D4F9804D871`. ZIP (3.356 entradas, DLL/web/tray presentes e sem caches de teste) e tar (servidor, instalador e web) conferidos. Linux cross-published em Windows. GitHub confirma release não-draft/tag v12.1.31 no commit `f30396789884391a5b7520f26ea849ef06a73b66` e três assets com os hashes locais; portal commit `748536720f3938b5eb9cf057845988b903b7e1e3`, contrato 201/201, Vercel Production READY e endpoint HTTP 200 confirmado. O script teve uma tentativa redundante de upload do ZIP (HTTP 422 `already_exists`) após os três assets terem sido anexados; a API confirma o conjunto correto. Build relatou 11 vulnerabilidades dev (1 moderada/10 altas); `npm audit --omit=dev` não executado nesta sessão. Backup integral segue parcial; instalação, Linux nativo, CI remota, restore ponta a ponta e produção não homologados.

## Release 12.1.30 — Vite patch e stage Nebula sem cache de testes — 2026-10-21

- Versão da fonte incrementada de 12.1.29 para 12.1.30, respeitando o formato de versionamento. `main` partiu de `415f3091df771b8dbecfa5ab95c78468ad68a185`; desde a v12.1.29, não havia correção adicional de runtime do servidor. Esta release inclui Vite 7.3.7 para assets web empacotados e evita que `.coverage`/`.ruff_cache` do workspace contaminem o ZIP de atualização.
- Validação local: `npm audit --omit=dev` sem vulnerabilidades; audit geral 11 alertas dev (1 moderado/10 altos); TypeScript passou; Vitest 418/418 em 75 arquivos; `build:production` e `verify:build` passaram (1.926 artefatos, bundle inicial 294,3 KiB gzip/420 KiB orçamento). Suite .NET Release terminou exit 0 com os skips documentados em `docs/frontend-dependency-security-audit.md`.
- Packaging: `copy-nebula-python-runtime` Pester 1/1 e contrato do builder Node 2/2. Stage validado; tray compilado com 0 avisos/0 erros; ZIP reinspecionado com `MulletaFlix.dll`, web, tray, `requirements.in` e sem `.coverage`/`.ruff_cache`; Linux tar inclui servidor, web e `install.sh`. Todos os artefatos foram cross-published em Windows; Linux nativo, instalação/upgrade, CI remota, produção e playback não foram testados.
- Artefatos e SHA-256 constam em `MulletaFlix-master/docs/releases/12.1.30.md`. API pública confirmou release/tag v12.1.30 não-draft com três assets e digests; commit fonte `e5fa14356cf51908c84f62acfcd3515cd6d6f2c5`. Portal Git `main` atualizado no commit `80018da79df5315930ad7c3bdd7b1160652eddce`; contrato 200/200; Vercel Production READY em `dpl_CTwUhUHVqe9jPsJDUDoMAN3vqnyq`; endpoint JSON público HTTP 200 contém o evento.
- A auditoria ampla/homologação formal do servidor continua aberta. Mapa técnico conferido; houve mudança no fluxo de packaging (helper de runtime Nebula e filtro de scratch no ZIP), sem alteração em APIs/runtime C#.

## Revalidação do fluxo de release do servidor — 2026-10-21

- O usuário solicitou executar o fluxo de release com todas as correções do servidor. `main` estava limpa em `8f429f580762d8011845710a3207030c54b8ebbb`; o `VersionPrefix` da fonte é `12.1.26`. A tag publicada `v12.1.26` aponta para `7e463a26cb0e4d4f3204c86aff6a0e755619322f`, e a diferença entre a tag e `main` no momento da conferência se limitava a documentação de release (`docs/AUDIT-EVIDENCE.md`, `docs/releases/12.1.26.md`), sem mudança de código do servidor.
- A API pública do GitHub confirmou release não-draft/não-prerelease e os três assets: instalador Windows x64 (423.470.953 bytes; SHA-256 `d3cac5acc362b7e834c3d23917061ad136eec212c26f492e28fcce87102e737a`), ZIP de atualização Windows x64 (388.893.687 bytes; SHA-256 `1fbbfe31fbf85945339b138fa7a1b64ef26a8d5dc4359497af4965957c70199a`) e tar.gz Linux x64 (137.177.201 bytes; SHA-256 `26bad83b20c719fe27114bb1670dc218108bd0e47ed9a633e4315330d173e465`); os valores coincidem com `docs/releases/12.1.26.md`.
- Não foi criada `v12.1.27`: não há correção de código posterior à release para empacotar, e incrementar a versão sem alteração de servidor criaria uma release redundante. Isso confirma o estado da publicação, mas não encerra os itens ainda abertos da auditoria geral.
- A homologação desse resultado foi registrada no portal em `Mulletaflix-Portal:main`, commit `0f80a12efedf1e03eb0a5feb086ecef67ca1d730`. `node --test tests/homologacao.test.mjs`: 194/194; `node --check homologacao.js`, parse do JSON e `git diff --check` passaram. `git ls-remote` confirmou `main` nesse SHA e o endpoint público `/homologacao-status.json` respondeu HTTP 200 contendo o evento. Isso confirma publicação Git e leitura do snapshot público, não instalação/produção nem o estado de deploy do Vercel.
- A validação de código da v12.1.26 permanece a registrada em `docs/releases/12.1.26.md`: testes focais de imagens 97/97, regressão ampla sem Integration com `Jellyfin.Server.Implementations.Tests` 1.508 aprovados/64 ignorados/0 falhas, pacotes conferidos estruturalmente; Linux cross-publish em Windows. Não houve nova execução .NET, construção de pacotes, instalação, host Linux nativo ou alteração em produção nesta revalidação.
- O mapa técnico foi conferido contra a documentação e a fonte atuais; nenhum módulo, API, classe, dependência ou fluxo mudou nesta sessão.

## Identidade visual — ícone das notificações de nova mídia — 2026-10-20 22:04 (-03)

- Busca no código fonte do servidor, frontend web e packaging por `notificationicon`, `jellyfin-icon`, `jellyfin_logo`, ícones de app e favicons identificou um uso incorreto: `MulletaFlix-web-master/src/components/notifications/notifications.ts` usava `src/components/notifications/notificationicon.png`, que contém a marca Jellyfin, como ícone/badge padrão.
- O fallback agora usa `src/assets/branding/icon.png` (marca MulletaFlix) para `icon`, `badge` e notificações de ação/instalação; a capa individual da mídia continua sendo usada como ícone principal de notificação quando disponível. A busca não encontrou outras referências de código ao arquivo antigo. Favicon, manifest, tela de login, botão de servidor, screensaver e tray foram conferidos e já apontam para branding MulletaFlix.
- `npm run build:check`: passou. Uma execução concorrente de `npm test -- --run` teve 416/418: dois testes não relacionados de layout expiraram no limite legado de 10 ms; o arquivo passou 107/107 isoladamente, e a suíte completa repetida com `--maxWorkers=2` passou 418/418 (75 arquivos). jsdom emitiu mensagens não fatais sobre `getComputedStyle`/pseudo-elementos. `git diff --check`: passou com aviso de conversão LF→CRLF do Git. Nenhuma validação visual de notificação real, instalação, runtime de produção ou release foi executada; a confirmação no cliente após atualizar os assets permanece pendente.
- Alteração limitada a import de branding já existente no frontend; nenhum módulo, API, classe de servidor, dependência ou fluxo de servidor mudou. Mapa técnico conferido e permaneceu igual. Não criada release.

## Nebula — regressão focal de lifecycle, cache e backup — 2026-10-20 09:56 (-03)

- Comando Release focal em `Jellyfin.Server.Implementations.Tests`, cobrindo `NebulaPeriodicLoopTests`, `NebulaMountRuntimeHealthTests`, `NebulaCleanupLifecycleTests`, `NebulaPlaybackCacheTests`, `NebulaSupabaseSyncTests`, `NebulaSupabaseRestoreMongoTests` e `NebulaSupabaseFileRestoreTests`: 137 aprovados, 2 ignorados, 0 falhas/139. Os dois ignorados são casos Mongo-backed da classe RestoreMongo; não foram executados contra banco.
- `node --test tests\Jellyfin.Api.Tests\NebulaConfigPage.test.mjs`: 4/4, incluindo persistência do estado do checkbox no autosave/save e estado ausente.
- Evidência é local e não prova Mongo/Supabase reais, runtime instalado, montagem N:, Telegram, transferência, integração HTTP, CI, produção ou release. Nenhum código runtime/DB/arquivo de mídia foi alterado. As 96 alterações já presentes no checkout foram preservadas.
- Mapa técnico conferido contra `NebulaPeriodicLoop`, `NebulaFtpManager`, `NebulaSupabaseSyncService` e classes de teste; estrutura permaneceu igual nesta rodada.
- Homologação/testes enviados ao `Mulletaflix-Portal:main`, commit `de4ea8e8bfa791f14ebe0afeefabe3b0d32cc0e9`; suíte do portal 183/183, `node --check`, JSON e `git diff --check` passaram. A Vercel ainda lista Production READY em `2f292cc4cd1ddb184cb9e303b268fb31d8a387aa`, sem deployment para o HEAD `de4ea8e8bfa791f14ebe0afeefabe3b0d32cc0e9`; o endpoint público HTTP 200 segue em `generatedAt=2026-10-20T09:49:21-03:00` e não contém a nova regressão. CLI local da Vercel não está instalado e consulta de configuração via API retornou 403; nenhum deploy manual ocorreu.

## Portal — Git atualizado; último status ainda não implantado — 2026-10-20 09:52 (-03)

- A checagem inicial encontrou a produção Vercel no SHA anterior `ee3343c9f94d82a706a8664901a216e6c8095558` e o domínio público no snapshot 09:31. O push `2f292cc4cd1ddb184cb9e303b268fb31d8a387aa` gerou deployment Production `READY` `dpl_BVW6TPbGPqqDVgb4tprqSHTSDvz9`; o endpoint público respondeu HTTP 200 com `generatedAt=2026-10-20T09:49:21-03:00` e continha a primeira versão do evento.
- O ajuste posterior foi enviado a `origin/main` no commit `26408af4546c0669d78b7d76eb0fd493fb61a2fe`. Na reconsulta, a Vercel ainda não listava deployment para esse SHA; a URL pública seguia no snapshot `09:49:21` e mostrava o evento como `blocked`, enquanto Git atual contém a revisão `completed`. Portanto a evidência foi atualizada no Git, mas o estado live ainda não está sincronizado.
- Suíte do portal: 181/181; `node --check homologacao.js`, parse JSON e `git diff --check` passaram antes do segundo push. A API de deployments confirmou o primeiro deploy automático, mas não o mais recente; configurações do projeto retornam 403. Nenhum deploy manual foi executado. Próximo gate: aguardar/investigar por que o segundo commit não produziu deployment e revalidar endpoint público.
- Não houve mudança no código runtime do servidor, instalação, banco, mídia, produção ou release. Mapa técnico conferido e permaneceu estruturalmente igual.

## Revalidação de API e armazenamento GetAvatar — 2026-10-20 09:42 (-03)

- `dotnet test tests\Jellyfin.Api.Tests\Jellyfin.Api.Tests.csproj -c Release --filter FullyQualifiedName~AvatarFileStoreTests`: 4 aprovados, 3 ignorados e 0 falhas. Os três ignorados exigem Linux (permissões de diretório, FIFO e troca concorrente durante persistência).
- Suíte `Jellyfin.Api.Tests` Release, após build focal: 763 aprovados, 3 ignorados e 0 falhas/766. Build focal passou, com warnings XML/analyzers existentes; não foram corrigidos nesta sessão.
- Resultado valida somente a execução Windows local. Não fecha o gate Linux/TOCTOU: a substituição concorrente entre a última verificação de identidade e `unlinkat` permanece possível sob mesmo UID/permissão de escrita. Sem MariaDB HTTP, runtime, instalação, produção ou release.
- `AvatarFileStore` e os testes foram conferidos contra o mapa técnico; estrutura permanece igual. Portal passou 180/180, JSON validado e JS passou `node --check`; commit `7a8733a6fb7f939592506d4c4b91fdfd7c7a21ac` está em `Mulletaflix-Portal:main` e GitHub API confirma o evento. O domínio Vercel ainda serve snapshot anterior (`generatedAt=2026-10-20T09:31:29-03:00`); não há deployment para o SHA. Nenhum deploy manual foi feito.

## Providers — revalidação das regressões de capas — 2026-10-20 01:30 (-03)

- Build Release implícito na execução focal passou; `MetadataServiceTests|ItemImageProviderTests`: 95 aprovados, 0 ignorados/falhas.
- Suíte `Jellyfin.Providers.Tests` sem `DramaFindsLiveIntegrationTests`: 805 aprovados, 0 ignorados/falhas, em 3m27s. A classe de integração que chama API externa foi excluída; não declarar suíte integral nem API externa homologada.
- Nenhum runtime, instalação, arquivo de mídia, `ImageInfos`/`ImageTags` ou produção foi alterado/consultado. Gravação física, resposta do endpoint e renderização com item real seguem pendentes. Sem alteração de código de runtime e sem release.
- Portal: evento publicado em `Mulletaflix-Portal:main`, commit `c0d148ec4ed5996b4b007a28fac3f63463f6ba97`; testes 164/164, `node --check`, JSON e `git diff --check` passaram. Endpoint público HTTP 200 confirmou o evento; Vercel não foi consultada.
- Evidência completa e próximo gate: `MulletaFlix-master/docs/image-metadata-flow-audit.md`; registro `[[Sessões/2026-10-20-MulletaFlix-image-provider-suite-revalidation]]`.

## GetAvatar — revalidação de handles e evidência multiplataforma pendente — 2026-10-20 01:20 (-03)

- Fonte atual: `AvatarFileStore` ancora operações ao handle do diretório. Windows usa `NtCreateFile`/`SetFileInformationByHandle`. Linux requer `STATX_MODE`, diretório raiz pertencente ao UID efetivo sem escrita de grupo/outros; leitura valida inode via `O_PATH|O_NOFOLLOW` e abre dados por `/proc/self/fd`. A exclusão revalida identidade após persistência, mas ainda chama `unlinkat` pelo nome.
- Focal Release, Windows `win-x64`: 38 aprovados, 3 ignorados e 0 falhas/41. Os três ignorados são testes Linux-only. Build API Release com `-r win-x64 --no-restore` passou. Build com `--no-restore --no-incremental` sem RID falhou em duas referências geradas `MediaBrowser.Model.MimeTypes`; não foi usado como validação final.
- Agregação observada dos 17 TRX da solução (filtro `FullyQualifiedName!~Integration`): 5.070 `Passed`, 68 `NotExecuted`, zero `Failed`, 5.138 total. A soma foi feita pelos resultados individuais; o código de saída do processo original não foi recuperado. API: 763/766; Server Implementations: 1.508/1.572; Providers: 793/793. Os dois projetos Integration não selecionaram casos pelo filtro.
- Gate Linux continua aberto: Linux não está disponível nesta máquina (WSL informa não instalado; Docker/Podman ausentes). Procfs, ABI/libc e arquivos especiais não foram executados. A troca concorrente entre última verificação `statx` e `unlinkat` permanece possível para processos com mesmo UID efetivo e permissão na pasta. macOS é recusado. Não declarar TOCTOU encerrado nem criar release.
- Portal publicado em `Mulletaflix-Portal:main`, commit `26aaf3a754c0713545bccee5169e3b3ef92d29bf`; contrato Node 163/163, `node --check homologacao.js`, JSON e `git diff --check` passaram. Endpoint público JSON respondeu HTTP 200 com evento e totais 5.070/5.138/68/0. Status do deployment Vercel não foi consultado. Nenhum runtime instalado, produção, mídia ou release foi alterado.
- `TWINS:` busca `_avatarFileStore.TryDelete(` encontrou 2 chamadas totais em `AvatarService.cs`: exclusão catalogada após callback de persistência e cleanup de upload incompleto; não foi encontrado outro delete de avatar catalogado por pathname.

## GetAvatar — rollback não regrava arquivo de perfil externo — 2026-10-19 21:42 (-03)

- `SetUserAvatarAsync` capturava `user.ProfileImage.Path` sem containment e `RestoreFiles` podia sobrescrever um arquivo externo alterado enquanto o save estava suspenso. Teste RED observado: esperava `[91, 92, 93]`, recebeu `[1, 2, 3]`.
- Snapshot agora inclui caminho anterior e destino somente se `FileSystemHelper.IsPathWithinRoot` os reconhecer sob a pasta de configuração do usuário. Classe `AvatarControllerUserAvatarAuthorizationTests`: 28/28; suíte API Release: 753/753, sem ignorados/falhas.
- Escopo validado com provider/managers simulados e arquivos temporários. MariaDB integrada, runtime, produção e release não foram exercitados. O TOCTOU em operações por caminho segue pendente.
- Corrigido `MulletaFlix-master/MulletaFlix.Plugin.GetAvatar/Services/AvatarService.cs`; o teste de regressão já existente em `MulletaFlix-master/tests/Jellyfin.Api.Tests/Controllers/AvatarControllerUserAvatarAuthorizationTests.cs` foi usado sem alteração nesta continuação. Mapa conferido e atualizado. Portal passou 154/154, commit `398e3a17522f4b0b1c983b3d77bd7537db7185e5` confirmado em `main`; JSON público HTTP 200 contém o evento e `generatedAt` 21:42:02-03.

## Path cleanup de imagens de perfil — hardening GetAvatar e API nativa — 2026-10-19 21:04 (-03)

- Revisão adversarial detectou exclusão indevida com casing diferente no Windows e bypass por junction/symlink. `FileSystemHelper.PathsEqual` aplica semântica case do host; `IsPathWithinRoot` valida containment por caminho relativo e recusa reparse-point em componentes existentes. `ImageController` e `AvatarService` usam validação compartilhada.
- Testes novos cobrem symlink escapando root, sibling-prefix, semântica de casing e perfil único preservado se persistência do mapping falhar; GetAvatar também cobre caminho com casing diferente em Windows.
- Focal Release: 45/45; `Jellyfin.Api.Tests`: 749/749, zero falhas/skips. `Jellyfin.Server.Integration.Tests`: 3 aprovados, 142 ignorados, 0 falhas (145); conexão MariaDB descartável não configurada. Sem MariaDB relacional, runtime instalado, produção ou release.
- Limite da segunda revisão: TOCTOU permanece entre checagem de reparse point e `File.Delete`/`IFileSystem.DeleteFile` se processo com permissão conseguir trocar a pasta por symlink/junction. Testes cobrem link estável; ACL da pasta e exclusão ancorada em handle ainda não foram validadas.

## GetAvatar remove imagem nativa substituída — 2026-10-19 20:52 (-03)

- `AvatarService.SetUserAvatarAsync` limpa a imagem anterior somente após salvar a nova imagem, atualizar `ProfileImage` e persistir o mapeamento; limpeza limitada ao diretório de configuração do usuário.
- RED/GREEN: `AvatarControllerUserAvatarAuthorizationTests.SetUserAvatarAsync_RemovesPreviousUniqueProfileImageAfterSuccessfulReplacement`; classe focal 24/24; suíte `Jellyfin.Api.Tests` Release 745/745, 0 skips/falhas.
- `ImageControllerProfileUploadTests` compilou/foi descoberto, mas ignorado: falta `MULLETAFLIX_TEST_MARIADB_CONNECTION_STRING`. Não houve MariaDB real, runtime instalado ou produção. Release do servidor não criada; gates globais continuam pendentes.

## Substituição nativa de foto preserva o perfil em caso de falha — 2026-10-19 20:38 (-03)

- Regressão RED comprovada: em `PostUserImage`, o código antigo chamava `ClearProfileImageAsync` antes de `_providerManager.SaveImage`; quando o provider falhava, o vínculo antigo já havia sido removido. O fluxo agora grava em caminho exclusivo primeiro, troca o vínculo somente depois do save e reconcilia falhas de persistência, restaurando a relação anterior quando ausente. Paths obsoletos são apagados apenas se estiverem sob a pasta de configuração do usuário; estado desconhecido mantém arquivo para evitar quebrar referência persistida.
- Três testes novos verificam ordem save/clear, falha de escrita mantendo referência original e falha de `UpdateUserAsync` restaurando caminho e `LastModified`. Todos passaram. `Jellyfin.Api.Tests` Release completa passou 744/744; zero skips/falhas. Avisos de analyzers preexistentes na compilação permaneceram.
- Limites: mocks em controller; sem HTTP concorrente integrado, provider relacional/MariaDB, instalação, runtime, produção ou mídia real. Nenhuma release de servidor foi criada. Fluxo de `ImageController.PostUserImage` mudou; mapa técnico atualizado.
- Portal publicado em `Mulletaflix-Portal:main`, commit `ee8dece24bc5aa3ea47c18f5e164d4c2c8adad3e` confirmado por `git ls-remote`; o contrato do portal passou 151/151, sintaxe JS/JSON e `git diff --check`. O deployment hospedado não foi consultado.

## Lock compartilhado de perfil entre GetAvatar e API nativa — 2026-10-19 20:22 (-03)

- Achado confirmado por busca de escritores: `AvatarService` (GetAvatar) e `ImageController` (API nativa) alteram a mesma imagem de usuário. O semáforo privado ao plugin não ordenava o upload/exclusão nativos. `IUserManager` agora expõe lease assíncrono por usuário, implementado por `UserManager` com `AsyncKeyedLocker<Guid>` distinto do lock de persistência do usuário. GetAvatar (seleção/remoção/reparo obsoleto) e `ImageController` (upload/exclusão) compartilham o gate; os endpoints nativos reobtêm e reautorizam o usuário após adquiri-lo.
- Regressões Release: API focal 40/40; `UserManagerAuthenticationLockTests` 9/9; `Jellyfin.Api.Tests` completa 742/742; `Jellyfin.Server.Implementations.Tests` completa 1.508 aprovados, 64 ignorados, 0 falhas (1.572 resultados). Build Release do plugin GetAvatar: 0 avisos/0 erros.
- Portal `Mulletaflix-Portal:main` atualizado e validado: contrato Node 150/150, `node --check homologacao.js`, JSON e `git diff --check` aprovados. Commit `ed69103a7c8e13e445e706602acfdf6e5828d775` confirmado como ponta remota via `git ls-remote`; deployment hospedado não consultado.
- Limites: controllers testados com mocks e lock validado em `UserManager` com provider EF InMemory; não houve teste HTTP integrado concorrente nem execução MariaDB, instalação, runtime, produção ou mídia real. Nenhuma release de servidor foi criada. Mapa atualizado porque houve nova assinatura pública em `IUserManager` e coordenação entre módulo GetAvatar e API.

## GetAvatar — serialização de alterações de perfil — 2026-10-19 20:12 (-03)

- Regressão `RemoveUserAvatarAsync_WaitsForConcurrentProfileAssignment` falhou antes da correção: a remoção terminou enquanto a seleção estava suspensa na gravação da imagem. Depois da correção, `AvatarControllerUserAvatarAuthorizationTests` Release passou 23/23, incluindo a limpeza de mapeamento obsoleto contra seleção concorrente; `Jellyfin.Api.Tests` Release passou 741/741, sem ignorados/falhas. Build Release do plugin: 0 avisos/0 erros.
- `UserAvatarUpdateLock` agora coordena seleção, remoção e limpeza de perfil por validação de mapeamento obsoleto; esta última compara o mapeamento atual antes de alterar o perfil. O bloqueio limita-se a operações internas do GetAvatar.
- Twin check: busca por `ProfileImage = null/new ImageInfo`, `ClearProfileImageAsync`, `SetUserAvatarAsync` e `RemoveUserAvatarAsync` em GetAvatar/API/Implementations encontrou duas rotas nativas restantes em `Jellyfin.Api/Controllers/ImageController.cs` (upload e exclusão de foto). Essas rotas não usam o semáforo do plugin; coordenação cross-API é pendência explícita, não considerada resolvida.
- O teste concorrente usa `IUserManager`/`IProviderManager` simulados e arquivos temporários. EF/MariaDB, runtime instalado, clientes, produção e GitHub Release não foram testados/alterados. Mapa técnico atualizado: sem novo módulo, API ou dependência; sequência interna de mutação documentada.

## Projetos de integração sem MariaDB — 2026-10-19 20:01 (-03)

- Sem `MULLETAFLIX_TEST_MARIADB_CONNECTION_STRING`, foram executados os projetos completos em Release: `IntroSkipper.Integration.Tests` passou 14, ignorou 25, falhou 0 (39); `Jellyfin.Server.Integration.Tests` passou 3, ignorou 141, falhou 0 (144). Exit 0 em ambos.
- Os fixtures `MariaDbTestEnvironment` operaram fail-closed; sem conexão configurada, casos dependentes foram ignorados. Isso não comprova MariaDB nem HTTP end-to-end. O serviço de banco padrão não foi consultado. WSL não instalado; serviço/CLI MariaDB ausentes. A compilação da suíte IntroSkipper emitiu avisos xUnit1051 e SA1402.
- Actions API consultada: run mais recente visível `39212993752` (`Release v12.1.24`) falhou no job de validação com `runner_id=0`, nenhum step; build e publish foram ignorados. A causa não foi inferida e não houve teste CI.
- Homologação atualizada no portal `main`, commit `6f110702d78e3ab1a2e55901b703e2ceefea49d4` confirmado por `git ls-remote`. Suíte portal 148/148; sintaxe JS, JSON e diff check aprovados. Deployment hospedado não consultado.
- Mapa técnico conferido; sem alteração estrutural. Instalação/runtime, MariaDB Linux/case-sensitive, CI funcional e smoke com mídia real continuam pendentes.

## Contratos locais dos workflows e empacotamento — 2026-10-19 19:57 (-03)

- `node --test tools/release/tests/*.test.mjs`: 19/19 passaram. Inclui contratos que verificam os jobs CI de MariaDB Linux, MongoDB e scripts de integridade do empacotamento, além de transporte seguro do token DuckDNS.
- Isto confirma os contratos versionados e a seleção/configuração esperada no workflow; não executa os jobs do GitHub Actions, banco Linux, nem scripts PowerShell/Shell fora dos testes Node que os cobrem. Sem WSL instalado e sem serviço/CLI MariaDB local, integrações reais MariaDB continuam pendentes. Run remoto e smoke de instalação/playback continuam sem evidência nesta rodada.
- Mapa técnico conferido para os módulos de workflow/empacotamento e fluxos CI; sem alteração estrutural. A leitura atual do Actions API encontrou o último run `39212993752` (`Release v12.1.24`) como falha; job de validação com `runner_id=0` e nenhum step, dois jobs de build/publicação ignorados. Sem inferir causa e sem teste remoto executado. Homologação publicada em `Mulletaflix-Portal:main`, commit `b3edd7e474f1d6183bae0edc11acaf843b833819`, conferido por `git ls-remote`. Contrato portal 147/147, `node --check`, JSON e diff check aprovados. Deployment hospedado não foi consultado.

## Integrações Mongo isoladas e teste do frontend Nebula — 2026-10-19 19:52 (-03)

- `dotnet test tests/Jellyfin.Server.Implementations.Tests/Jellyfin.Server.Implementations.Tests.csproj --configuration Release --no-restore --filter 'Category=RequiresMongo' --logger 'console;verbosity=quiet'`: 24/24 aprovados, zero ignorados/falhas; execução levou 19 s. MongoDB 8.3.7 temporário com `dbPath` exclusivo e bind somente `127.0.0.1:27099`. O serviço MongoDB de uso normal na porta padrão não foi tocado. A execução expôs avisos de analisadores xUnit/StyleCop no build, sem falhas.
- O processo foi desligado via comando de shutdown; porta 27099 fechada e os 30 itens do diretório scratch foram removidos após verificar raiz exata e ausência de reparse points.
- `node --test tests/Jellyfin.Api.Tests/NebulaConfigPage.test.mjs`: 4/4 passaram; cobre persistência da opção habilitada/desabilitada, checkbox ausente e salvamento explícito. Isso não é teste visual em navegador.
- Evento e evidência publicados em `Mulletaflix-Portal:main`, commit `fba6b0a25e089be8734ca6885ae958b3c60b8f90`, ponta remota confirmada por `git ls-remote`. Suite portal 146/146; `node --check homologacao.js`, parse JSON e `git diff --check` aprovados. Deployment hospedado não foi consultado.
- Ainda não valida MongoDB 7.0 do CI, MariaDB Linux, CI remota, instalação/runtime nem playback/download real. Registro de sessão: `[[Sessões/2026-10-19-MulletaFlix-server-broad-local-regression-audit]]`.

## Revalidação ampla das suítes locais do servidor — 2026-10-19 19:38 (-03)

- `dotnet test MulletaFlix.sln -c Release --no-restore --filter 'FullyQualifiedName!~Integration' --logger 'trx;LogFileName=server-audit-20261019-current.trx' --verbosity quiet`: exit 0. Os 17 TRX somam 5.110 resultados: 5.045 aprovados, 65 ignorados e zero falhas. `Jellyfin.Server.Implementations.Tests`: 1.507 aprovados/64 ignorados; `Jellyfin.Server.Tests`: 73/1. Os dois projetos `IntroSkipper.Integration.Tests` e `Jellyfin.Server.Integration.Tests` tiveram zero testes selecionados pelo filtro; portanto esta rodada não valida integração MariaDB nem pipeline HTTP de ponta a ponta.
- Nos TRX atuais, `NebulaPeriodicLoopTests` passou 2/2 e `NebulaMountRuntimeHealthTests` 7/7. `py -3.10 -m pytest tests -q`, em `MulletaFlix-master/Tools/NebulaPython`, passou 646/646 em 100,99 s.
- Esta é revalidação local parcial: 65 ignorados não contam como aprovação. A execução separada de 19:52 aprovou os 24 testes `RequiresMongo` contra MongoDB 8.3.7 descartável, não contra o alvo CI 7.0. MariaDB Linux, CI remota, instalação/runtime, download/playback real e produção seguem não exercitados. Nenhum código de produção, Release ou ambiente produtivo foi alterado. A candidata v12.1.24 continua sem Release pública conforme a evidência previamente registrada; esta rodada não consultou GitHub.
- O mapa técnico foi conferido para os fluxos `NebulaPeriodicLoop`, refresh de mídia concluída e saúde de montagem; sem mudança estrutural nesta sessão. Registro: `[[Sessões/2026-10-19-MulletaFlix-server-broad-local-regression-audit]]`.
- Homologação publicada em `Mulletaflix-Portal:main`, commit `0d56618f4c9db98b4dd92e4cb9cc5c0bbe9be407`, confirmado por `git ls-remote`. Testes do portal: 145/145; `node --check homologacao.js`, parse JSON e `git diff --check` passaram. O JSON do repositório recebeu o resultado local e limitações acima; deployment hospedado não foi consultado.

## Ordenação da linha do tempo de homologação — 2026-10-19 19:23 (-03)

- `Mulletaflix-Portal/homologacao.js` ordena uma cópia dos eventos por `updatedAt` decrescente e preserva o limite visual existente de 50. Testes validam ordem recente, imutabilidade do array de origem e exibição no topo do evento publicado mais novo.
- `node --test tests/homologacao.test.mjs`: 144/144; `node --check homologacao.js`, parse do `homologacao-status.json` e `git diff --check` passaram. Dez testes históricos agora usam fixture isolada para não exigir que eventos fora dos 50 mais recentes apareçam na UI; suas verificações de conteúdo/evidência continuam presentes.
- Portal atualizado em `Mulletaflix-Portal:main`: código/evento no commit `ea66f6d6acf56346b26f3de2ea482232877e6444`; confirmação de publicação no commit `f3b3ed4038241916f82862dbbfbab2a91fa6f88f`, ponta remota confirmada por `git ls-remote`. Após atualização final, 144/144 testes passaram e JSON/JS/diff checks passaram. Deployment hospedado/domínio público não foram consultados. Nenhum código/runtime do servidor, release ou produção foi alterado nesta atividade.
- Busca de twin do padrão incorreto `events.slice(0, 50)` nos dois checkouts do projeto: nenhuma outra ocorrência; o espelho `portal-site/homologacao.js` já ordenava uma cópia.
- O estado amplo do servidor continua pendente: GitHub Actions não alocou runners, MariaDB Linux e Mongo 7.0 CI não foram validados, e não há smoke real do runtime. Mapa técnico conferido, sem mudança estrutural.

## GitHub Actions sem alocação de runner — 2026-10-19 19:12 (-03)

- API pública do GitHub consultada em modo somente leitura: Release `v12.1.24`, run `39212993752`, job de validação falhou com `runner_id=0`, zero steps; build Linux e publicação foram skipped. CI de `main`, run `39037932557`, retornou 11 jobs como failure com `runner_id=0`, sem executar steps.
- Evidência indica bloqueio de alocação/serviço de runner; causa operacional específica não determinada. Esses workflows não validam nem reprovam os testes do código. A release pública mais recente continua `v12.1.21`.
- Portal `Mulletaflix-Portal:main` commit `fcccb8d49bbc21281b416c26022b9cb29e8bb108`; contrato 142/142; sintaxe JS, JSON e `git diff --check` passaram. SHA confirmado por `git ls-remote`; deployment hospedado não consultado.
- Próximo gate é restabelecer os runners e repetir CI/release. Nenhuma produção/runtime foi alterada. Mapa técnico conferido e estruturalmente inalterado.

## Nebula Python: suíte completa com branch coverage — 2026-10-19 19:08 (-03)

- Reexecução `py -3.10 -m pytest tests --cov=. --cov-branch --cov-report=term-missing -q`: 646 aprovados em 98,15 s, zero falhas/ignorados. Cobertura combinada incluindo testes: 88% (14.440 statements, 1.285 ausentes; 2.744 branches, 497 parciais); não é cobertura isolada do código de produção. Módulos: `strm_downloader.py` 77%, `feed_ftp.py` 76%, `main.py` 73%, `ftp/pathio.py` 80%, `supabase_sync.py` 89%.
- Portal `Mulletaflix-Portal:main` atualizado no commit `eef527687324b43b8e83dd6716614720a463172d`; contrato Node 141/141, `node --check homologacao.js`, JSON e `git diff --check` passaram. O push foi verificado por `git ls-remote`; deployment hospedado não foi verificado nesta sessão.
- Nenhuma alteração de runtime, instalação, produção, Mongo remoto, Telegram, download/playback real ou release. Homologação operacional permanece pendente. A interface de agentes disponível nesta sessão não expõe listagem; encerramento exige IDs de criação, portanto quantidade/status dos 299 mencionados não foram verificados nem agentes foram encerrados. Mapa técnico conferido e permanece estruturalmente inalterado.

## Suíte .NET ampla e gate Mongo — 2026-10-19 19:00 (-03)

- A solução .NET Release, sem projetos Integration (`FullyQualifiedName!~Integration`), terminou exit 0: soma dos resumos por assembly 5.069 aprovados, 41 ignorados, 0 falhas (5.110 resultados). `Jellyfin.Server.Implementations.Tests`: 1.531 aprovados e 40 ignorados. Ignorados não contam como aprovação; `IntroSkipper.Integration.Tests` e `Server.Integration.Tests` não tiveram casos correspondentes ao filtro.
- Categoria `RequiresMongo`: 24/24 aprovados anteriormente nesta sequência, em MongoDB 8.3.7 descartável, bind loopback `127.0.0.1:27099`; serviço 27017 intocado. Processo temporário encerrado e porta fechada; diretório scratch permanece porque a política do executor bloqueou remoção recursiva. Versão não equivalente ao MongoDB 7.0 do CI.
- Gate MariaDB Linux não executado: WSL não está instalado e não há Docker/Podman, cliente/daemon ou serviço MariaDB local. GitHub Actions run `39212993752` foi consultado sem mutação; job de validação da tag falhou com `runner_id=0` e nenhum step executado, jobs seguintes skipped. Contratos locais e testes de packaging não substituem runner remoto.
- Nenhum runtime instalado, download/playback real, instalação, Release ou produção foram exercitados. Homologação formal continua pendente. O mapa técnico foi conferido; sessão atual não alterou módulos, APIs, classes, dependências ou fluxos. Portal `Mulletaflix-Portal:main` publicou o evento `server-dotnet-broad-suite-mongo-gate-2026-10-19-1900` no commit `010b947a1292717e4e751655aae47c5b7378ca0e`; contrato Node 140/140 e `git diff --check` passaram. No momento da verificação, o domínio público ainda servia deployment Vercel anterior `b77574e...` e dados antigos; publicação Git comprovada, atualização hospedada não comprovada.

## Deduplicação STRM por ID da URL — 2026-10-19 17:38 (-03)

- `test_completed_destination_resolves_strm_url_id_and_closes_client` exercita IDs Mongo BSON `ObjectId`, fallback para `_id` string, valor que não pode ser convertido em ObjectId e ID sem correspondência. Verifica o retorno de concluído nos dois formatos conhecidos, não correspondência para o ausente e fechamento do cliente Mongo simulado.
- Focal `py -3.10 -m pytest tests/test_feed_ftp_strm.py -q --cov=tools.feed_ftp --cov-report=term-missing`: 65 aprovados, `tools/feed_ftp.py` 75%. Suíte completa `py -3.10 -m pytest tests --cov=. --cov-report=term-missing -q`: 616 aprovados em 133,52 s, 0 falhas/ignorados; 14.256 statements, 1.359 misses, 90% global; `tools/feed_ftp.py` 76% e `tools/mongo_admission.py` 100%.
- Portal contrato 134/134; commit `11dbcb0919e51a431c155eae27b4db9762e1e29c` em `main`; Vercel Production `READY`; JSON público HTTP 200 confirma 616 testes e feed_ftp 76%.
- São mocks Mongo e fixtures locais; nenhuma conexão real, execução instalada, throughput ou produção. Mapa técnico conferido, sem alteração estrutural; mudança apenas em teste/documentação/status. Nenhuma release do servidor.

## Lease de admissão Mongo Nebula: cobertura completa — 2026-10-19 17:33 (-03)

- Dois casos adicionais cobrem `DuplicateKeyError` durante inicialização concorrente do gate e aquisição/liberação pelo async context manager, inclusive `close()` idempotente. Focal `py -3.10 -m pytest tests/test_mongo_admission.py -q --cov=tools.mongo_admission --cov-report=term-missing`: 6 aprovados; `tools/mongo_admission.py` 100% (73/73 statements).
- Reexecução integral após os casos: `py -3.10 -m pytest tests --cov=. --cov-report=term-missing -q`: 612 aprovados em 135,67 s, zero falhas/ignorados; 14.223 statements, 1.376 misses, 90% total. `tools/feed_ftp.py` 74%, `tools/strm_downloader.py` 80%, `main.py` 75%, `ftp/pathio.py` 82%.
- Portal contrato 134/134; commit `29e01e302e1cfa2197d8298d1b5ed1c8758c4ffe` em `main`; deployment Vercel Production `READY`; JSON público HTTP 200 contém 612/612 e 100% no módulo de admissão.
- Mongo real, CI remoto, throughput, runtime instalado e produção continuam pendentes. Mapa técnico conferido, sem mudança arquitetural; mudança apenas nos testes e registros. Nenhuma release de servidor.

## Lease de admissão Mongo Nebula: heartbeat perdido/falhando — 2026-10-19 17:28 (-03)

- Acrescentados dois testes determinísticos para `MongoAdmissionLease`: update do heartbeat sem correspondência e exceção Mongo. Ambos confirmam estado `lost`, rejeição de `ensure_active()` e chamada de liberação via `close()`; nenhum código runtime alterado.
- `py -3.10 -m pytest tests/test_mongo_admission.py -q --cov=tools.mongo_admission --cov-report=term-missing`: 4 aprovados; `tools/mongo_admission.py` 93% (68/73 statements). Suíte completa `py -3.10 -m pytest tests --cov=. --cov-report=term-missing -q`: 610 aprovados em 145,10 s; 0 falhas/ignorados; total 14.194 statements, 1.378 misses, 90%.
- Portal atualizado no evento `server-nebula-first-strm-end-to-end-test-2026-10-19-1701`; contrato Node 134/134; commit `f41f57d5a267bce889eec60da32392add9f62593`; Vercel Production `READY` no SHA; JSON público HTTP 200 confirmou a nova evidência.
- Mongo segue simulado. Sem CI remoto, Mongo de homologação, runtime, throughput ou produção. Mapa técnico conferido e inalterado; alteração restrita a teste/documentação/status. Nenhuma release de servidor.

## Nebula STRM feeder: metadata de diretórios e deduplicação legada — 2026-10-19 17:22 (-03)

- Testes novos cobrem deduplicação por nome de destino legado nos estados completed/queued/staging/uploading; criação idempotente da cadeia de diretórios; caminho fora da raiz e caminho igual à raiz; colisão concorrente de chave; e fechamento do cliente após falha Mongo. Nenhum código runtime foi alterado.
- `py -3.10 -m pytest tests/test_feed_ftp_strm.py -q`: 61 aprovados. Suíte completa com cobertura: `py -3.10 -m pytest tests --cov=. --cov-report=term-missing -q`: 608 aprovados em 123,22 s, sem skips/falhas; 14.158 statements, 1.390 não cobertos, 90%. `tools/feed_ftp.py` 74%, `tools/strm_downloader.py` 80%, `main.py` 75%, `ftp/pathio.py` 82%.
- Contrato portal: primeiro teste falhou devido a expectativa textual antiga; ajustada para a evidência atual. Execução final `node --test tests/homologacao.test.mjs`: 134/134; portal publicado em `main`, commit `e4424f0de3fe0d1deb4445086c6e39c98d7ae9a2`; Vercel Production `READY` no mesmo SHA; JSON público HTTP 200 retornou o evento e a evidência atualizados.
- Sem Mongo/HTTP reais, runtime instalado, teste de throughput ou produção. Nenhuma release de servidor, pois mudança apenas de testes. Mapa técnico conferido; módulos/APIs/dependências/fluxo runtime inalterados.

## Nebula: percurso do worker pronto ao primeiro STRM enfileirado — 2026-10-19 17:01 (-03)

- Adicionado teste integrado `test_run_downloader_scans_downloads_and_registers_first_strm_after_readiness` em `MulletaFlix-master/Tools/NebulaPython/tests/test_strm_downloader.py`. Mantém reais `run_downloader`, descoberta de categorias/títulos, varredura do sistema de arquivos e `process_strm_item`; substitui apenas Mongo, HTTP remoto, seleção de stage e relógio.
- O teste comprova ordem worker-ready → índice Mongo pronto → mongo-ready → varredura → validação de duplicidade → download → registro da fila. Também confirma arquivo final em stage, remoção do `.strm` somente após registro bem-sucedido e resumo de uma mídia enfileirada sem falhas.
- `py -3.10 -m pytest tests/test_strm_downloader.py -q`: 18/18 aprovados. O arquivo já continha mudanças locais anteriores; foram preservadas. Não foram usados Mongo, rede de mídia, discos do usuário, instalação ou produção.
- Suíte completa do Nebula Python: `py -3.10 -m pytest tests -q`: **599 passed in 99.10s**, sem falhas ou skips reportados.
- Comando idêntico ao CI, incluindo cobertura: `py -3.10 -m pytest tests --cov=. --cov-report=term-missing --cov-report=xml:coverage.xml -q`: **599 passed in 150.85s**, cobertura total 90% (14.091 statements; 1.418 não cobertos). `tools/strm_downloader.py` 80%, `tools/feed_ftp.py` 72%, `main.py` 75%, `ftp/pathio.py` 82%. Próxima auditoria deve priorizar ramos não cobertos do worker/feed e não interpretar cobertura global como comprovação de integração ou produção.
- Limites: teste determinístico com doubles, não homologa o processo real de download multipart, conexão Mongo, execução instalada nem performance. Próximo gate é executar no CI Python 3.10 e, em janela autorizada, uma mídia pequena de fixture com Mongo/HTTP de homologação.
- Mapa técnico conferido: sem alteração de módulos, APIs, dependências ou fluxo de runtime; a mudança é somente teste. Portal de homologação atualizado no evento `server-nebula-first-strm-end-to-end-test-2026-10-19-1701`.

## Produtor da capability de gravação Live TV — 2026-10-19 16:47 (-03)

- `MediaSourceManager.GetRecordingStreamMediaSources` foi exercitado com `ActiveRecordingInfo` sintético: o `EncoderPath` aponta para `/LiveTv/LiveRecordings/{StreamId}/stream`, preserva `Path` e `Id` de gravação e não expõe o timer ID na URL.
- Gates reexecutados em Release: teste direto do produtor 1/1; classe `MediaSourceManagerTests` 31/31; `ActiveRecordingStreamPathResolverTests` 6/6; seleção de middleware/HTTP da capability 17/17. As suítes abrangem 54 casos únicos; o caso do produtor também foi repetido isoladamente. Zero skips/falhas. `git diff --check` do teste passou.
- Esta evidência conecta produtor, resolver e rota HTTP em testes separados, mas não executa ciclo real de gravação, transcoding/playback, runtime instalado nem produção. Nada foi instalado ou alterado em produção. O mapa técnico foi conferido e não exige mudança estrutural porque a alteração é teste-only.
- Portal de homologação recebe evento `server-live-tv-capability-producer-2026-10-19-1647`, status `in_progress`. Revisão editorial/teste publicada no commit `d8e466ad3f7f522e6f266d4f01a720c007a47392`; branch remota confirmou o hash, JSON e página públicos responderam HTTP 200 com limite de evidência presente.

### Revisão editorial da evidência — 2026-10-19 16:54 (-03)

- A revisão independente apontou que o resumo `HTTP/middleware focal 17/17` não identificava a seleção e que o teste da timeline não verificava ordenação. O portal agora nomeia `LiveRecordingStreamCapabilityHttpTests`, `RequestPathLogRedactorTests` e filtros de middleware, e declara explicitamente que o comando/filtro exato e TRX não foram preservados; portanto a composição detalhada desses 17 casos não é reauditável nesta sessão.
- A contagem segue registrada como evidência do resultado observado (31 + 6 + 17 = 54 casos únicos, com o teste direto do produtor repetindo um dos 31), não como suíte reproduzível completa. O teste do portal agora exige que o evento novo venha antes do evento de fuzz anterior na timeline.
- Portal standalone: `node --test tests/homologacao.test.mjs` passou 133/133; `git diff --check` passou. O mapa técnico permanece sem alteração estrutural: apenas evidência/teste do portal foram corrigidos.

## Capability HTTP de gravações Live TV — 2026-10-19 16:31 (-03)

- Reauditado o contrato de `GET /LiveTv/LiveRecordings/{streamId}/stream`: endpoint intencionalmente anônimo usa `IRecordingsManager.GetActiveRecordingStreamPath`, não a busca por timer ID; somente gravação ativa resolve, e a resposta usa `Cache-Control: no-store`.
- `LiveRecordingStreamCapabilityHttpTests` executa o pipeline HTTP via `TestServer`, transmite os bytes de uma gravação temporária sob capability ativa, verifica cache no-store e rejeita timer IDs/capabilities malformadas ou inativas com 404. Testes de `RequestPathLogRedactor`, `ExceptionMiddleware`, `IPBasedAccessValidationMiddleware` e `ResponseTimeMiddleware` validam que a capability é redigida nos logs aplicáveis.
- Reexecução focal Release `dotnet test ... --filter ...`: 10/10 aprovados, 0 falhas/ignorados. Build reportou avisos existentes de XML/StyleCop/xUnit em fontes fora do escopo; nenhum novo warning foi atribuído à alteração (esta rodada não editou código).
- A validação prova TestServer com manager simulado e arquivo temporário, não geração/consumo de capability pelo gravador real, transcoding/playback, runtime instalado ou produção. Esses gates permanecem abertos junto com fuzzing adicional e revisão das ações elevadas restantes. Nenhuma gravação, serviço ou produção foi alterada.
- Roadmap T6.1 atualizado para distinguir pipeline HTTP isolado comprovado dos gates reais restantes. Mapa técnico conferido e sem mudança estrutural nesta sessão.

## Fuzz determinístico da capability HTTP Live TV — 2026-10-19 16:36 (-03)

- `LiveRecordingStreamCapabilityHttpTests.AnonymousRequestsWithTimerIdsAndMalformedCapabilitiesReturnNotFound` agora envia 256 tokens reproduzíveis, gerados com semente `0x5EED` e alfabeto URL-safe, além dos casos fixos de timer ID, zero GUID, texto inválido, traversal e ID extremo.
- Os 256 tokens receberam HTTP 404; o manager foi consultado para cada token sem resolver qualquer caminho local. A validação preserva também o caso especial `..`, que não chega ao manager. Reexecução Release focal passou 10/10; 0 falhas e 0 ignorados.
- Evidência limitada ao `TestServer`, manager simulado e tokens não emitidos. Não prova geração/uso do token real, playback do transcoder, instalação nem produção; esses gates continuam pendentes. Nenhum runtime ou produção foi alterado.
- Mapa técnico conferido; teste ampliou cobertura sem mudar módulos, APIs, dependências ou fluxo de runtime.

## Gate CI dos testes de empacotamento Windows — 2026-10-19 16:24 (-03)

- A auditoria identificou que `MulletaFlix-packaging-master/scripts/tests/*.Tests.ps1` continha quatro testes executáveis localmente, mas o workflow não os acionava. Adicionado no checkout local `windows-packaging-script-tests` em `.github/workflows/ci.yml`, em runner `windows-latest`, PowerShell Core (`pwsh`), timeout de 10 minutos; executa `Assert-StageIntegrity`, `RcloneBootstrap`, `StageBackup` e `StageBuildOptions`. A alteração ainda não foi enviada ao Git do servidor.
- Adicionado `tools/release/tests/ci-packaging-coverage.test.mjs` para exigir o job/runner/shell e confirmar a existência e inclusão dos quatro scripts. O job de contratos do `web-build` agora também executa esse contrato.
- Verificações locais: contratos Mongo/MariaDB/empacotamento 3/3; quatro scripts PowerShell 4/4; parse do workflow via parser YAML e `git diff --check` aprovados. O runner Windows do GitHub ainda precisa executar o job; nenhum workflow remoto foi acionado.
- A origem da atualização do Centro de Atualizações não foi alterada: branch/tag não publicada não vira atualização disponível. GitHub API confirma latest `v12.1.21` com ZIP; `v12.1.24` continua sem objeto Release (404). Run `39212993752` não executou steps; publicação binária, instalação e produção permanecem pendentes.
- Grafo de CI atualizado e registrado no mapa técnico; sem mudança nos módulos, APIs ou dependências de runtime. Portal de homologação atualizado em evento `server-windows-packaging-ci-tests-2026-10-19-1624`; estado `in_progress`, pois falta o CI remoto.

## Gate Linux/MariaDB para collation de usernames — 2026-10-19 15:58 (-03)

- `.github/workflows/ci.yml` agora declara `user-mariadb-linux-tests`: Ubuntu, serviço MariaDB 11.4, porta de teste 33099 e filtro explícito para `UserManagerNormalizedUsernameTests|BillingDatabaseTests`. O teste de tabela consulta `@@lower_case_table_names` e exige valor 0, para que o caso de casing não passe silenciosamente em ambiente case-insensitive.
- Novo contrato `tools/release/tests/ci-mariadb-linux-coverage.test.mjs` verifica serviço, filtro, SQL binário e assertion de modo Linux. `node --test tools/release/tests/ci-mariadb-linux-coverage.test.mjs tools/release/tests/ci-mongo-coverage.test.mjs`: 2/2 passaram. A validação YAML por parser `yaml` passou. `git diff --check` não apontou erro de whitespace (apenas avisos de normalização CRLF/LF preexistentes).
- Execução local focal `dotnet test ... --no-build --no-restore --filter 'FullyQualifiedName~UserManagerNormalizedUsernameTests|FullyQualifiedName~BillingDatabaseTests'`: 31 `NotExecuted`, 0 falhas, pois `MULLETAFLIX_TEST_MARIADB_CONNECTION_STRING` não está configurada. Isso não é aprovação dos testes SQL; a execução Ubuntu do CI ainda não ocorreu.
- Não foi acionado CI remoto, feita publicação de Release, instalação ou alteração de produção. O atualizador do servidor obtém versões do GitHub Releases API e exige asset ZIP; commits em branch não são candidatos exibidos. A última Release pública segue v12.1.21; v12.1.24 ainda não tem objeto Release.
- Homologação do portal publicada em `Mulletaflix-Portal:main`, commit final `6617439347ee86b303cd18ea0412eae892830fc8`; suíte do portal 127/127, JSON válido, `node --check` e `git diff --check` aprovados. GET público com cache-buster retornou HTTP 200, `generatedAt=2026-10-19T16:03:00-03:00` e estado do evento `in_progress`. Conteúdo público confirmado; deployment Vercel READY não consultado nesta etapa.
- Rebuild final do projeto de testes após corrigir CA1305 na nova assertion: `dotnet build ... --configuration Release --no-restore --verbosity quiet` concluiu com 0 erros e 396 warnings existentes no checkout. `dotnet test --no-build` do filtro focal retorna 31 `NotExecuted`, 0 falhas, por ausência de MariaDB local. Contratos MariaDB/Mongo 2/2 e parse YAML novamente aprovados.

## Auditoria dos testes ignorados da regressão .NET — 2026-10-19 14:57 (-03)

- Inspecionados os TRX `server-regression-20261019.trx`: 64 skips totais (63 em Implementations, 1 em Server.Tests). Os 63 estão classificados: 30 requerem uma instância MariaDB de integração isolada; 24 requerem opt-in Mongo (essa categoria já teve execução separada 24/24 em Mongo 8.3.7); 5 são Unix-only; 2 benchmarks; 1 depende de `/dev/shm`; 1 valida permissões Unix não aplicáveis a NTFS. O skip de Server.Tests é por `Microsoft.AspNetCore.Http.Features.dll` ausente na saída.
- Ambiente desta estação: `MULLETAFLIX_TEST_MARIADB_CONNECTION_STRING` não configurada; porta de teste 33099 sem listener; `mariadbd`, `mysqld` e Docker indisponíveis no PATH. Foi observada porta 3306, que permaneceu intocada; nenhuma tentativa de conexão foi feita.
- Consequência: esses 30 casos de integração MariaDB não estão cobertos pela regressão ampla, embora a suíte separada Server Integration contra MariaDB descartável tenha passado 144/144 em execução anterior; isso não substitui os 30 cenários de Implementations. Próximo passo é obter serviço de teste isolado compatível, nunca apontar os testes para a instância 3306.
- Mapa técnico conferido contra projetos e classes envolvidos: sem mudança estrutural. Nenhum código runtime, banco, mídia ou instalação foi alterado.
- Portal publicado em `Mulletaflix-Portal:main`, commit `b0e84aed96ddd7fc12a191b994a315eb41359f7c`; testes 126/126, JSON/JS válidos e `git diff --check` passou. Vercel Production `READY` (`dpl_Dye3szvK7F5192K3v7njKhK2BcJu`); endpoint público HTTP 200 confirmou `generatedAt=2026-10-19T14:57:37-03:00`, evento `in_progress`.

## Reconciliação do gate Mongo e estado de Release — 2026-10-19 14:53 (-03)

- A evidência anterior `Revalidação Mongo de restore Supabase — 2026-10-19 10:17` já registra `Category=RequiresMongo` 24/24 contra MongoDB 8.3.7 descartável. Portanto, “Mongo integration” genérico não deve continuar como pendência local; falta executar o CI com MongoDB 7.0 configurado no workflow e confirmar a Actions remota.
- O teste de contrato `node --test tools/release/tests/ci-mongo-coverage.test.mjs` passou 1/1: o workflow seleciona a categoria `RequiresMongo`, não uma lista parcial de classes. Isso verifica a seleção no YAML, não executa os testes C# nem a imagem Mongo 7.0.
- Leitura pública read-only da GitHub Actions API confirmou o run `39212993752` como `failure`, `runner_id=0`, zero steps; jobs Linux e publicação `skipped`. `/releases/latest` retorna `v12.1.21` com ZIP/EXE/Linux tarball; consulta da Release `v12.1.24` retorna 404. `gh auth status` indica que não há sessão autenticada nesta estação.
- Nenhuma tentativa de rerun, Release, instalação ou alteração de produção; processo `mongod` preexistente não foi tocado. A mensagem de bloqueio de billing está documentada pela conferência oficial anterior em 12:21; este GET REST confirma apenas o estado atual do run e releases.
- Mapa técnico conferido contra o job `nebula-mongo-integration-tests` em `.github/workflows/ci.yml`; sem alteração estrutural. Pendências reais: liberar Actions, validar Mongo 7.0/CI/builds, publicar nova Release com assets e homologar instalação e playback/download real.
- Portal publicado em `Mulletaflix-Portal:main`, commit `8f51d1a08582d912ac1b45738ea51789c039ec48`; `node --test tests/homologacao.test.mjs` passou 125/125. JSON válido, `node --check homologacao.js` e `git diff --check` passaram. Vercel Production `READY` (`dpl_2y9UCU416E7S792GBPWE8zHCdGZQ`); endpoint público HTTP 200 confirmou o evento em `generatedAt=2026-10-19T14:53:54-03:00`, estado `in_progress`.

## Rechecagem local do Centro de Atualizações — 2026-10-19 12:26 (-03)

- `UpdateInfoControllerTests` passou novamente em Release: 6/6, 0 falhas.
- GET read-only a `localhost:8096/System/Info/Public` e `localhost:8096/System/UpdateInfo` recusou conexão. Portanto a versão/configuração efetiva do runtime não foi observada; os testes locais validam somente a lógica do controller.
- Nenhum serviço foi iniciado, Release criada ou instalação alterada. A tag candidata continua sem publicação binária segundo a rechecagem pública anterior; Actions permanece bloqueado por billing. Portal recebeu evento `server-update-center-endpoint-runtime-recheck-2026-10-19-1226`; validação local 120/120, commit `292a50164bf2eafe5ea7dba6242380cdfe5d86a1` enviado a `Mulletaflix-Portal:main`, Vercel Production `READY` (`dpl_AyorHgCGwz2buoiRgtfQU75UEDjz`), JSON público HTTP 200 confirmou o evento. Mapa técnico conferido, sem mudança estrutural.

## Confirmação do bloqueio de cobrança no workflow de release — 2026-10-19 12:21 (-03)

- A página oficial do run [`39212993752`](https://github.com/raphaelpera85/mulletaflix-completo/actions/runs/39212993752) confirma: `The job was not started because your account is locked due to a billing issue.` A API registra `runner_id=0`, lista de steps vazia e falha do job de validação; os jobs Linux e publicação foram ignorados. Logs detalhados já respondem 404 (indisponíveis), e a integração GitHub não pôde fazer rerun (403). Isto é bloqueio de execução por cobrança da conta, não resultado negativo de teste.
- Confirmação externa pública: `v12.1.24` permanece sem GitHub Release (404); `/releases/latest` permanece `v12.1.21`. O Centro de Atualizações não oferece tag/branch sem Release e asset ZIP. Nenhuma Release ou instalação foi criada.
- Portal atualizado no commit `3cb1894ceca225c169e180ea0b1cdb77d04a912b`; testes `119/119`, JSON válido, `node --check homologacao.js` e `git diff --check` aprovados. Vercel Production `READY` (`dpl_3SWaijkgN3EHzS15qSFjCT1MVHxc`); GET público HTTP 200 confirma `generatedAt=2026-10-19T12:18:16-03:00` e o evento `in_progress` com o runner id e a anotação de cobrança.
- Próximo passo fora do código: regularizar a cobrança/autorização da conta para permitir Actions; depois executar os gates remotos completos, publicar Release com assets compatíveis, e homologar a instalação/`/System/UpdateInfo`. Não reutilizar nem contornar a tag existente.
- Mapa técnico conferido: nenhum módulo, API, classe, dependência ou fluxo do servidor mudou; somente estado de release/homologação foi revalidado. Registro: `01 Projetos/MulletaFlix/Sessões/2026-10-19-MulletaFlix-release-billing-confirmation.md`.

## GetAvatar — persistência de `ImageInfo` após rollback — 2026-10-19 12:06 (-03)

- Teste novo no provider EF Core InMemory: `UserProfileImagePersistenceTests.ReplacingDeletedProfileImage_PersistsNewImageThroughDetachedUserUpdate` passou 1/1 em Release. O cenário usa `UsersDbContext`, exclui a relação anterior, atualiza o usuário destacado com uma entidade `ImageInfo` nova (Id zero) e confirma identidade, FK e leitura em novo contexto.
- Teste relacional novo `ServerPersistenceMariaDbTests.UserProfileImage_CanBeDeletedAndRecreatedWithGeneratedIdentity` compilou. Foi ignorado com instrução de configurar `MULLETAFLIX_TEST_MARIADB_CONNECTION_STRING`; não há container Docker nem conexão descartável configurada. Portanto, provider MariaDB não foi validado.
- `AvatarControllerUserAvatarAuthorizationTests`: 20/20 Release. `dotnet format whitespace --verify-no-changes` nos arquivos novos/alterados passou. Nenhuma mudança runtime, instalação, release ou produção.
- Mapa técnico conferido: nenhum módulo, API, classe de runtime, dependência ou fluxo operacional mudou; somente cobertura de teste foi ampliada. O pipeline HTTP de `UserAvatar` e MariaDB real permanecem pendentes.
- Portal `Mulletaflix-Portal:main` atualizado no commit `33325cf5295ced07e4dfbbb8b5721999af58c4ad`; testes Node 119/119, JSON válido, `node --check homologacao.js` e `git diff --check` passaram. Vercel Production deployment `dpl_GjzuqbW3uUQbX9qtsJNKtWvGydum` está `READY`; GET público de `/homologacao-status.json` HTTP 200 confirmou `generatedAt=2026-10-19T12:07:15-03:00` e o evento atualizado. Homologação continua `in_progress`.

## GetAvatar — serialização compartilhada da configuração — 2026-10-19 11:52 (-03)

- Fechada a corrida reproduzida entre falha de `SetUserAvatarAsync` e atualização concorrente de configuração: a mutação/rollback do XML agora ocorre sob o mesmo gate privado que protege os escritores do plugin (`SaveConfiguration`, `UpdateConfiguration`, configurações admin e todos os escritores em `AvatarService`). O snapshot do XML é obtido imediatamente antes da mutação, não antes das operações assíncronas de imagem.
- A regressão `SetUserAvatarAsync_WhenImageSaveFails_PreservesConcurrentConfigurationWrite` falhou antes da correção (conteúdo XML antigo sobrescrevia a atualização mais recente) e ficou verde depois. `AvatarControllerUserAvatarAuthorizationTests`: 20/20 Release; build Release `MulletaFlix.Plugin.GetAvatar`: 0 avisos, 0 erros; `git diff --check` limpo nos arquivos tocados.
- O mapa foi atualizado porque mudou a coordenação interna de persistência da configuração; sem endpoint, dependência ou módulo novo. Teste EF real para `ImageInfo`, pipeline HTTP da rota `UserAvatar`, instalação e produção permanecem pendentes. Nenhuma release ou instalação foi feita.
- Homologação do portal: Node `119/119`, JSON válido e `git diff --check` limpo. Commit `83d7dc50fdecf46c465cf52f9cb25c1045b617d6` enviado a `Mulletaflix-Portal:main`; Vercel Production `READY` (`dpl_HSZyCHWbJnNCxTSSgi87s1Y99L3E`); GET público do domínio principal HTTP 200 confirmou este evento `in_progress`.
- Registro: `2026-10-19-MulletaFlix-getavatar-config-lock.md`.

## Auditoria cruzada e Centro de Atualizações — 2026-10-19 11:32 (-03)

- A captura que mostra atual/disponível `12.1.21` é consistente com a API pública: a tag `v12.1.24` resolve ao commit `c449fedf8af4e058a1ceeacccc3cdfdb8432aaa7`, mas `GET /releases/tags/v12.1.24` responde 404 e `/releases/latest` continua `v12.1.21`. O fluxo padrão do atualizador consome GitHub Releases e requer o asset ZIP; branch/tag isoladas não anunciam uma atualização. Manifesto alternativo (`MulletaFlix_UPDATE_MANIFEST_URL`) não foi inspecionado, e `/System/UpdateInfo` não foi chamado.
- O workflow `39212993752` não iniciou os steps: anotação pública informa bloqueio de cobrança da conta; os jobs de pacote/publicação foram ignorados. Nenhuma release ou instalação foi feita. Resolver billing e então executar workflow, publicar Release com assets compatíveis e homologar instalação continuam pendentes.
- Verificações locais desta rodada: `Jellyfin.Providers.Tests` focado em `MetadataServiceTests|ItemImageProviderRefreshTests` passou 44/44 em Release; `Jellyfin.Api.Tests` focado em `AvatarControllerUserAvatarAuthorizationTests` passou 19/19; frontend `npm run build:check` passou e Vitest passou 418/418 em 75 arquivos. Não são testes de produção nem provam renderização/armazenamento em biblioteca real.
- Auditoria GetAvatar: `SetUserAvatarAsync` usa `UserAvatarUpdateLock`, mas `BasePluginOfT.SaveConfiguration` serializa suas gravações com lock privado próprio; o rollback `RestoreFiles` escreve o XML diretamente e não compartilha esse lock. Outros caminhos de escrita do plugin também não usam o semáforo de seleção. Portanto, concorrência entre rollback e outros escritores continua sendo risco de perda de atualização; nenhum defeito concorrente foi reproduzido nesta rodada. Teste EF real da relação `ImageInfo` também segue pendente. Nenhuma alteração de código ou produção foi feita nesta auditoria.
- O mapa técnico foi conferido e permanece estruturalmente correto: sem módulo, classe, API, dependência ou fluxo novo. Registro: `2026-10-19-MulletaFlix-cross-area-server-audit.md`.
- Portal: `node --test tests/homologacao.test.mjs` passou 118/118; JSON válido, `node --check homologacao.js` e `git diff --check` passaram. `npm test` não se aplica porque o portal não contém `package.json`; foi usado o runner nativo Node que define as suítes existentes.
- Homologação foi enviada a `Mulletaflix-Portal:main` no commit `b3c174c02526ea6748f3f48829a38cf263814124`; `git ls-remote` confirmou o SHA e o endpoint público do JSON respondeu HTTP 200 com o evento `in_progress`. Isso confirma o JSON publicado, não uma inspeção separada do estado do deployment Vercel.

### Revalidação focal do endpoint de atualizações — 2026-10-19 11:37 (-03)

- `UpdateInfoControllerTests` Release passou 6/6. Isso cobre a lógica local do controller, não a configuração efetiva do servidor instalado nem `/System/UpdateInfo` em runtime.
- Evento do portal atualizado com esta evidência; a publicação da nova revisão ficará registrada na sessão correspondente após push e verificação pública.
- Revisão final do evento publicada em `Mulletaflix-Portal:main`, commit `7f192826d87d4d57420d8f73fc73a83031353284`; portal 118/118. `git ls-remote` confirmou o commit e o endpoint público respondeu HTTP 200 com `UpdateInfoControllerTests 6/6` e estado `in_progress`.

## Centro de Atualizações e bloqueio do release — 2026-10-19 11:15 (-03)

- Reconsulta oficial confirmou que a tag `v12.1.24` ainda não tem GitHub Release (API por tag HTTP 404); `/releases/latest` permanece em `v12.1.21`, com ZIP de atualização, pacote Linux e instalador Windows. A branch/tag por si só não é consumida pelo fluxo padrão do Centro de Atualizações.
- A página oficial do [workflow 39212993752](https://github.com/raphaelpera85/mulletaflix-completo/actions/runs/39212993752) expõe a anotação: `The job was not started because your account is locked due to a billing issue.` O job de validação encerrou sem steps em 3 s; os jobs de pacote Linux e publicação foram ignorados. Isso confirma bloqueio de cobrança, não falha dos testes de código. Não houve rerun, publicação de assets, instalação ou alteração de produção.
- `UpdateInfoController` consulta GitHub Releases por padrão e exige asset `.zip`; `MulletaFlix_UPDATE_MANIFEST_URL` pode substituir a origem. A configuração efetiva do servidor e `/System/UpdateInfo` não foram consultados, então a captura é consistente com o estado público, mas não prova qual origem estava configurada no runtime.
- O candidato `v12.1.24` permanece sem Release. Próximos gates: regularizar a conta GitHub, concluir o conjunto de mudanças candidato, executar CI/publicação com sucesso e homologar a instalação/transferência antes de divulgar uma nova versão. Não reutilizar a tag existente nem contornar o gate.
- Registro desta sessão: `2026-10-19-MulletaFlix-release-billing-block-recheck.md`. Mapa técnico conferido; nenhuma alteração estrutural.

## Fallback de candidatas nos providers de capas — 2026-10-19

- A inspeção confirmou que `ItemImageProvider.DownloadImage` (singulares) e `DownloadMultiImages` (backdrops) encerravam a busca no primeiro HTTP não-2xx inesperado ou `HttpRequestException`; o fluxo independente de `MetadataService` já tinha retry/fallback, mas não cobria esses caminhos.
- Corrigido para tentar as URLs restantes nos dois loops. Primary não carrega falha transitória se a alternativa salvar; falha parcial de Backdrop continua contabilizada por representar imagens distintas. Regressões `ItemImageProviderTests` Release: **51/51 aprovados**, incluindo Primary/Backdrop, 502, exceção de transporte e falha final sem alternativa. Foram observados avisos StyleCop preexistentes em arquivos de teste não relacionados.
- Sem prova de gravação física/endpoint/renderização em produção; servidor local indisponível e nenhum runtime produtivo alterado. O Centro de Atualizações da captura segue explicado por outra evidência: branch/tag `v12.1.24` sem GitHub Release; a última Release é `v12.1.21`, por isso versão atual e disponível permanecem iguais. Ver `MulletaFlix-master/docs/image-metadata-flow-audit.md`.
- Achados Nebula separados para triagem: roteamento de múltiplas raízes para `--dest` baseado apenas na primeira origem; contrato de readiness Mongo possivelmente pode exceder timeout de 60 s; startup materializa Mongo sem paginação; montagem N: com deadline rígido de 20 s; e não há teste de throughput sustentado. São achados de fonte/risco, não falhas medidas em produção.
- Homologação atualizada no Git do portal: commit `fbcf7ad` em `Mulletaflix-Portal:main`; testes do portal 117/117, `git diff --check` limpo, Vercel Production deployment `dpl_J8ejBQHJoj9mXwj8ENwhiAvMmMfh` `READY`; GET público de `/homologacao-status.json` HTTP 200 confirmou `server-image-candidate-fallback-2026-10-19-1100` com status `in_progress` e `generatedAt=2026-10-19T11:07:31-03:00`. Nenhuma GitHub Release do servidor foi criada.

## GetAvatar — rollback preserva contrato não nulo — 2026-10-19 10:33 (-03)

- TDD reproduziu o defeito quando `UserAvatars` anterior era `null`: falha ao persistir causava reatribuição de `null` à propriedade declarada não nula. `AvatarService` agora restaura uma coleção vazia nesse cenário.
- Teste de regressão falhou antes da correção e passou depois. `Jellyfin.Api.Tests` Release com filtro `FullyQualifiedName!~Integration`: 737/737; build Release de `MulletaFlix.Plugin.GetAvatar`: 0 warnings, 0 errors. Ainda sem teste EF real, concorrência com outros escritores do XML, instalação ou runtime.
- Suíte ampla da solução executada antes da correção: 5.036 aprovados, 64 ignorados, 0 falhas; filtro excluiu testes `Integration`. Esse resultado não substitui a suíte API executada após a mudança.
- Nenhuma alteração de produção ou Release. Registro: `2026-10-19-MulletaFlix-server-suite-and-avatar-mapping-null.md`.
- Portal homologação republicado no Git `Mulletaflix-Portal:main`: commit `f84441098296cae31cb34887c9e1b1f3925bf5b3`; Vercel Production `READY` (`dpl_91kNEAXJ26m2drBN7ZxbHfw4hZB2`); GET público de `homologacao-status.json` respondeu HTTP 200 e confirmou `generatedAt=2026-10-19T10:44:50-03:00`, ressalvas do manifesto alternativo e os dois eventos `in_progress`; portal 116/116, JSON válido e `git diff --check` limpo.

## Nova tentativa de diagnosticar/publicar release — 2026-10-19 10:23 (-03; retificada às 11:15)

- API GitHub confirma `v12.1.24` sem Release (GET por tag retorna 404). Run `39212993752` permanece `failure`: o job de validação não tem steps executados, jobs Linux/publicação foram `skipped`, e a API não disponibiliza log para o job. A causa, não conhecida quando este registro foi escrito, foi confirmada em rechecagem posterior: a conta está bloqueada por billing; ver o evento no início deste arquivo.
- Uma chamada de rerun via integração GitHub retornou **403 `Resource not accessible by integration`**. A causa não estava disponível na resposta da API nessa consulta; rechecagem posterior da página oficial do workflow confirmou bloqueio de cobrança da conta (ver seção acima).
- Nenhuma Release, asset, instalação ou alteração produtiva resultou desta tentativa. O updater permanecerá em 12.1.21 enquanto não houver GitHub Release com ZIP compatível. O bloqueio foi atualizado no portal; homologação global segue aberta.

## Revalidação Mongo de restore Supabase — 2026-10-19 10:17 (-03)

- Categoria `RequiresMongo` executada em Release: **24 aprovados, 0 ignorados, 0 falhas**. MongoDB 8.3.7 local, descartável e isolado; cobertura inclui restauração/paginação, preservação de ACLs FTP legadas e substituição de tokens do bot por slot.
- Instância de teste encerrada. Chamadas Supabase simuladas; sem serviço remoto, produção, instalação ou Release. CI usa MongoDB 7.0 e permanece gate de compatibilidade; não há snapshot consistente entre páginas.
- Este resultado supersede os registros anteriores desta auditoria que anotavam esses casos Mongo como ignorados; não altera totais das demais suítes nem conclui a homologação global.

## Paginação por cursor em restore/reconciliação Supabase — 2026-10-19

- `NebulaSupabaseSyncService.FetchSupabaseRowsPagedAsync` lê tokens, usuários FTP/MulletaFlix e reconciliações; restore de `nebula_files` usa paginação limitada por `id` primário. Cada fluxo ordena pela chave, usa `limit=100`, cursor `gt` e segue até página vazia, inclusive quando PostgREST retorna menos que o limite pedido.
- Testes verificam cursores, aspas/escape de caracteres PostgREST, página curta, cursor repetido e falha HTTP depois de um lote já persistido. Suíte focal Release: 59 aprovados, 2 ignorados, 0 falhas (61 total); ignorados são Mongo opt-in sem fixture/servidor. Nenhum teste consultou Supabase remoto ou restaurou dados reais.
- Restore de arquivos mantém lotes anteriores se uma página posterior falhar; `BulkUpsertRawDocsAsync` usa upsert por `_id`, permitindo retry idempotente, mas não há atomicidade/snapshot transacional. Alterações concorrentes ainda podem formar visão temporal mista. Nenhum release, instalação ou produção alterada nesta rodada.
- Mapa técnico atualizado para o cursor de `nebula_files`; sem módulo, endpoint ou dependência nova. Registro: [[Sessões/2026-10-19-MulletaFlix-supabase-paged-user-restore]].
- Portal atualizado/publicado no Git `main`: commit `a5d3efcba2dc01255e86d45ac6befa8bbb15f15a`; suíte do portal 113/113. Vercel Production `READY` (`dpl_3FgTUGZPdhc6GfxfJhshpJZqs1wa`) e GET público HTTP 200 confirmaram evento no topo, `generatedAt` 10:01 (-03) e estado `in_progress`. A página informa homologação, não cria GitHub Release do servidor.

## Consistência de avatar e restore legado de usuários FTP — 2026-10-19 09:08 (-03)

- GetAvatar: duas chamadas simultâneas de `SetUserAvatarAsync` podiam capturar/restaurar snapshots sobrepostos. A operação agora usa um gate assíncrono estático entre instâncias do serviço. Regressão com barreiras verifica que a segunda chamada não começa enquanto a primeira está suspensa. Teste focal Release: 18/18 após a última edição.
- Supabase→Mongo: a linha legada de `nebula_users` sem `doc_data` era aplicada com ReplaceOne e substituía o documento, removendo ACLs/campos não enviados. Agora o restore atualiza somente `login`/`password_hash`; `created_at` só é definido no insert. O teste RequiresMongo foi atualizado para preservar ACL e marcador local, mas ficou ignorado: não havia fixture env nem listener Mongo em `127.0.0.1:27099`. Resultado não conta como validação integrada.
- A suíte NebulaPython 3.10 passou 598/598; Providers Release 789/789; `AvatarControllerUserAvatarAuthorizationTests` final 18/18. Implementations Release repetida com código final: 1.499 aprovados/39 ignorados/0 falhas (excluídas cinco classes RequiresMongo). Os dois testes `NebulaSupabaseRestoreMongoTests` foram compilados e selecionados, mas ignorados por falta de fixture/listener. Resultado não conta como validação integrada.
- Nenhuma instalação, release, alteração de produção, restore ou acesso a serviço remoto foi feito. Pendentes: executar o fixture com Mongo descartável, confirmar merge em banco isolado e ampliar o gate de concorrência para outros escritores da configuração do plugin.
- Mapa técnico atualizado: mesmo `NebulaMongoContext`/`NebulaSupabaseSyncService`, com novo método de merge legado e alteração no fluxo de restore; sem nova dependência ou endpoint. Registro: [[Sessões/2026-10-19-MulletaFlix-avatar-concurrency-and-legacy-ftp-restore]].
- Portal homologado: 111/111 testes; commit `92c7852b69581d68b942c63cc3d10d42d8e46e5c` enviado a `main`; Vercel Production `READY` (`dpl_ELQYmR1az16NREzKXyyVfmMnAcW6`). GET público `https://mulletaflix-portal.vercel.app/homologacao-status.json` HTTP 200 confirmou `generatedAt` 09:05 (-03) e o evento atualizado. Nenhum release binário do servidor foi criado.

## Centro de Atualizações — branch/tag não equivale a Release — 2026-10-19 08:33 (-03)

- `UpdateInfoController.GetUpdateInfo` consulta, por padrão, a API GitHub `/repos/raphaelpera85/mulletaflix-completo/releases`; `TryParseGitHubRelease` só aceita uma tag numérica associada a asset `.zip` e seleciona a maior versão. `MulletaFlix_UPDATE_MANIFEST_URL` pode substituir a origem por manifesto personalizado; a configuração efetiva não foi inspecionada nem `/System/UpdateInfo` chamado. Portanto branch/tag sozinhas não publicam update pelo fluxo padrão.
- Estado remoto conferido por API pública: a branch `codex/server-release-12.1.24` e a tag `v12.1.24` existem; `/releases/tags/v12.1.24` responde HTTP 404. A Release pública mais recente é `v12.1.21`, publicada em 16/10/2026, com `mulletaflix-update-win-x64.zip`; isso explica a captura onde atual e disponível são 12.1.21.
- GitHub Actions run `39212993752`: job de validação terminou `failure` em 3 s sem steps; jobs Linux e publicação foram `skipped`. Na data desta primeira observação a causa não estava visível; rechecagem posterior da página oficial confirmou bloqueio de billing, registrado no início do arquivo. Testes locais `UpdateInfoControllerTests` Release: 6/6 aprovados; warnings XML preexistentes em outros arquivos durante build.
- Nenhuma release ou instalação foi criada. Próximo gate: obter execução autorizada bem-sucedida do workflow, validar os assets da Release publicada e consultar `/System/UpdateInfo` no servidor; gates Mongo, instalação e smoke test real também continuam abertos.

## Regressão ampla do servidor — 2026-10-18 13:14 (-03)

- Solução .NET Release sem Integration terminou com exit 0. Implementations: 1.498 aprovados/63 ignorados/0 falhas; Server: 73/1 ignorado; API: 730/730; Providers: 777/777; demais projetos executados sem falhas reportadas. Integrações não foram validadas.
- NebulaPython: `py -3.10 -m pytest tests -q`, no diretório `Tools/NebulaPython`: 592/592. Tentativa inicial no diretório pai falhou na coleta por imports; repetição no diretório correto passou.
- Sem alteração de runtime/produção. Testes não substituem instalação/transferência real; backend 8096 indisponível, integração Mongo/CI remota e smoke test continuam pendentes. Mapa técnico conferido, sem mudança estrutural. Registro: [[Sessões/2026-10-18-MulletaFlix-nebula-log-and-mount-revalidation-1306]].
- Portal publicado no Git, commit `9451bf5e146586c6e19b0dd2cc9828ca09805e2e`; Vercel Production `READY` (`dpl_DUU8P8dKSHWtVxgm32ZGM9Sj8ZF8`); testes 105/105; JSON público HTTP 200 confirmou status `in_progress` e os resultados.

## Reauditoria do serviço Windows MulletaFlixServer — 2026-10-18 13:18 (-03)

- Diretório instalado, `MulletaFlix.exe` product version 12.1.21 (mtime 16/10) e `nssm.exe` existem; `MulletaFlixServer` continua não instalado; Nginx ativo e API 8096 sem resposta. No System/Service Control Manager dos últimos 14 dias, única criação correlata observada é `MulletaFlixNginx` em 05/10; a ausência de evento não prova a causa da remoção/falta de registro.
- NSIS atual prevê registro/início do servidor; `Test-CleanInstaller.ps1` testa serviço Running e `/ready`, mas requer instalar serviço e não foi executado no host compartilhado. GitHub CLI não autenticada; sem leitura de CI remoto.
- Nenhuma alteração em produção. Smoke test de instalação isolada, diagnóstico do serviço e transferência real STRM pendentes; release continua aberta. Mapa técnico conferido, estrutura inalterada. Registro: [[Sessões/2026-10-18-MulletaFlix-nebula-log-and-mount-revalidation-1306]].

## Cobertura integral dos testes Mongo na CI — 2026-10-18 11:38 (-03)

- Lacuna corrigida em `.github/workflows/ci.yml`: o job `nebula-mongo-integration-tests` filtrava três classes por nome; agora seleciona toda a categoria `RequiresMongo`, cobrindo cinco classes e 24 casos atuais. O limite foi ampliado de 5 para 15 minutos para acomodar restore frio + execução; risco preventivo, sem timeout prévio comprovado. O teste estático `tools/release/tests/ci-mongo-coverage.test.mjs` protege job, filtro, tags atuais e configuração isolada do Mongo.
- Verificações: teste de contrato Node 1/1; parse de YAML e inspeção dos cinco grupos `[Trait("Category", "RequiresMongo")]` aprovados anteriormente nesta sessão. Tentativa posterior de parse com `js-yaml` no diretório raiz não executou porque o pacote não está instalado ali. `git diff --check` aprovado.
- `dotnet test ... --filter "Category=RequiresMongo"` descobriu 24 casos e todos foram ignorados por falta do Mongo descartável local `127.0.0.1:27099`; integração real não aprovada. CI remoto, homologação formal, instalação e smoke test de produção/download continuam pendentes.
- Portal atualizado: testes 104/104; commit final `de30e2939ab70acc81bcc1d928c93c746c1b75ba` no `main`; deployment Vercel produção `dpl_B2o2HJ8W9KVVrtYACkf8nLQo4oHX` `READY`; endpoint público `homologacao-status.json` HTTP 200 confirma evento `server-ci-mongo-category-filter-2026-10-18-1138` e evidência do timeout de 15 minutos.
- Mapa técnico conferido: alteração somente no workflow de CI/teste; nenhum módulo, API, classe ou dependência de runtime/fluxo de servidor mudou. Nenhum sistema de produção ou mídia foi alterado. Sem release do servidor nesta etapa.

## Preservação do sincronizador Supabase no rollback do Nebula — 2026-10-18 11:05 (-03)

- Defeito confirmado por inspeção: o startup de Envio reutiliza `_supabaseSyncService`, mas seu catch de falha o descartava incondicionalmente. Agora o catch só libera o serviço quando a tentativa atual o criou.
- Evidência: testes C# `NebulaDownloaderStartupTests` + `NebulaHostedServiceConfigurationTests` + `NebulaCleanupLifecycleTests` 57/57; suíte completa `Jellyfin.Server.Implementations.Tests` 1.496 aprovados, 63 ignorados, 0 falhas. Dois descartes semelhantes fora do catch pertencem a parada explícita e descarte normal do manager.
- Sem efeito em produção, start/restart ou transferência. A API 8096 está indisponível; o PID 6080 mantém listeners 2121/2123. Runtime candidato instalado e smoke test seguro continuam pendentes.
- Portal: commit `9e1484aada74ff807ef757719b8f4d7a598be019` no `main`; Vercel Production `READY`; GET público com cache ignorado confirmou o evento e os números finais (HTTP 200).

## Nova leitura do log Nebula e estado read-only — 2026-10-18 10:33 (-03)

- Log de 16–17/10: modo `Somente Streaming` desativa fila/workers; tentativas posteriores de `Modo Envio` falham no bind FTP 2121 (`WinError 10048`) e repetem retries do mount. Sem evento StartDownloader, worker pronto, scan STRM, item enfileirado ou transferência.
- Estado atual lido sem mutação: API 8096 recusa conexão; Python PID 6080 mantém listeners 2121/2123 desde 16/10 e o pai 19764 não está presente. Não encerrado porque pode manter playback.
- C# Release focal 54/54. Python não executado: `pytest` indisponível no Python 3.14. Nenhum restart, request de start, scan, download ou transferência de produção foi realizado. Fonte candidata e execução real não equivalem à instalação atual.
- Homologação: evento `server-nebula-download-log-followup-2026-10-18-1033` publicado no Git `Mulletaflix-Portal` commit `030b0bd`; JSON público respondeu HTTP 200 e confirmou o evento. T2.1 e release permanecem abertos.

## Rechecagem read-only do botão Downloader e runtime — 2026-10-18 10:26 (-03)

- A interface autenticada informa `Download: Parado`, mantém o botão `Iniciar Downloader STRM` habilitado e mostra `Aguardando início do downloader`. Na fonte, o handler envia `POST NebulaFtp/Actions/StartDownloader` e o controller retorna o booleano do manager; o log anexado não prova que houve chamada.
- `/System/Info/Public` respondeu HTTP 200 e reportou 12.1.21; porta 2121 e 2123 estão no PID Python 6080. O processo foi preservado. O runtime ativo é anterior à fonte candidata 12.1.24.
- Testes C# Release `NebulaDownloaderStartupTests` + `NebulaHostedServiceConfigurationTests`: 47/47 aprovados. Sem start da ação, varredura global, instalação, restart ou transferência real. O botão usa todas as raízes configuradas e alcançaria D:\midias; smoke test amplo não foi disparado.
- Conclusão limitada: não há novo defeito reproduzido na ligação UI/API da fonte; o início efetivo e uma transferência permanecem sem prova. T2.1 e release continuam pendentes. Homologação pública registra evento `server-nebula-download-ui-runtime-recheck-2026-10-18-1026`.
- Portal Git commit `1bc4c163b63e82b76b66bb09cb9f0d96256a089f`; Vercel Production `READY` (`dpl_433VYMHVNvegP941AjDYza2EZymZ`). GET público HTTP 200 confirmou evento e cobertura 329/398 (65 pendentes, 4 em andamento). Portal tests 97/97.

## Auditoria do runtime Nebula e publicação da homologação — 2026-10-18 10:20 (-03)

- Anexo histórico (16–17/10, 516 linhas): primeiro start declara `Modo Somente Streaming`, desativa feeder/fila/workers; tentativa posterior falha em bind `127.0.0.1:2121` com WinError 10048. Nenhum marcador STRM de start/readiness/scan, fila ou transferência no log.
- Estado read-only local: `/System/Info/Public` HTTP 200, servidor instalado 12.1.21; `/health` em 2123 retorna ready. O processo Python que mantém 2121/2123 iniciou antes do servidor atual e seu pai não existe. Isso é forte evidência de worker órfão, mas ele pode continuar servindo playback; não foi encerrado. Não houve chamada StartDownloader, restart, instalação nem transferência.
- Testes da fonte: `NebulaDownloaderStartupTests` Release 30/30; `py -3.10 -m pytest tests/test_strm_downloader.py -q` 17/17. Os testes não exercitam Mongo/Telegram reais nem o runtime instalado.
- Portal Git `Mulletaflix-Portal`: commit `dddc5d3f191466391d39971797e076cb143f71a8`; Vercel Production `READY` (`dpl_9m46hCJaNWitHN8rSP2zeDHRUYuj`). GET público `/homologacao-status.json` HTTP 200 contém o evento `server-nebula-download-orphan-stream-worker-audit-2026-10-18-1016`; cobertura reconciliada 329/398 completos, 65 pendentes, 4 em andamento. Suite do portal 96/96; `node --check homologacao.js` e `git diff --check` aprovados.
- O total foi reconciliado: amostra de 18/10 já concluída no roadmap não estava representada no JSON público. T0.1 segue parcial; T2.1/download produtivo e gate global de release também permanecem abertos. Nenhuma release criada nesta sessão.

## Resultado de publicação da correção de prontidão STRM — 2026-10-18 10:06 (-03)

- Portal `Mulletaflix-Portal`: commit `7482a90ea98ca76a2cb34771be0684910084ac07` enviado ao `main`; deployment Vercel de produção `dpl_4JqgM5VikACtE6tq6bZHWCyAJcME` `READY`.
- GET público `/homologacao-status.json`: HTTP 200; `generatedAt=2026-10-18T10:03:06-03:00`; evento `server-nebula-mongo-ready-before-library-discovery-2026-10-18-1003` encontrado.
- Isso publica o estado e os testes locais, não valida uma transferência real. Produção ainda está na 12.1.21 e não foi iniciada/reiniciada/alterada nesta sessão.

## Prontidão do Downloader antes de enumeração longa — 2026-10-18 10:03 (-03)

- O manager aguardava `[STRM-SCAN-STARTED]`, emitido em `iter_strm_files_prioritized` após `get_categorized_scan_batches` e `get_title_scan_roots` listarem as raízes monitoradas. O worker tem timeout de startup de 60 segundos e é interrompido se não receber o marcador. Em bibliotecas grandes/remotas, a descoberta pode exceder esse limite; risco demonstrado pelo fluxo, mas sem medição de duração no host.
- Handshake agora aceita `[STRM-WORKER-MONGO-READY]`, que Python emite após `MediaValidator.refresh_cache(force=True)` retornar sucesso e antes da descoberta de pastas. O scan marker segue como progresso; falha de atualização do índice continua fail-closed.
- Validação observada nesta sessão: teste Release C# `NebulaDownloaderStartupTests` 30/30; Python 3.10 `tests/test_strm_downloader.py` 17/17. A execução C# emitiu warnings de analyzers/documentação em arquivos fora do escopo alterado. O teste não conecta Mongo/Telegram reais e não comprova transferência.
- Reconsulta local read-only: `/System/Info/Public` confirma servidor instalado 12.1.21; portas 2121/2123 no mesmo processo Python. Runtime instalado precede a fonte candidata. Nenhum endpoint de start, serviço, processo, configuração, Mongo, Telegram, mídia ou instalação foi alterado. Gate T2.1 permanece aberto.

## Primeira varredura de cleanup Nebula sem espera inicial — 2026-10-18 09:54 (-03)

- A fonte anterior tinha `Task.Delay(15 min)` no início de `RunContinuousCleanupLoopAsync`; por isso nenhuma primeira limpeza poderia começar antes do intervalo completo, ainda que a tarefa já estivesse ativa.
- A varredura inicial agora é executada imediatamente em background; os ciclos posteriores usam `PeriodicTimer` de 15 minutos, serializados e sem sobreposição. O refresh periódico de mídia foi mantido sobre o agendador comum.
- Evidência local: build Release da solução e testes de loop/refresh **17/17**; testes de loop/refresh/checkpoint/lifecycle **33/33**. Não houve teste no host de produção. O funcionamento/latência real e o gate de release continuam pendentes.
- Homologação parcial publicada em `Mulletaflix-Portal`, commit `b9db3bf950bc892c557daf47386cecf1b1d691c5`; Vercel Production `READY`, JSON público HTTP 200 confirmou o evento `server-nebula-cleanup-first-pass-2026-10-18-0954` como `in_progress`.

## Baseline read-only — segunda amostra local — 2026-10-18 09:42 (-03)

- Rota pública observada: `GET http://127.0.0.1:8096/System/Info/Public`. Duas baterias sequenciais, 15 requisições cada; ambas terminaram com 15/15 HTTP 200.
- Bateria A: min 2,23 ms; mediana 4,39 ms; p95 nearest-rank/máximo 785,36 ms. Bateria B: min 3,09 ms; mediana 10,64 ms; p95 nearest-rank/máximo 366,86 ms. Como N=15, p95 nearest-rank é o valor máximo; não interpretar como estimativa estável de cauda.
- Snapshot do processo no mesmo host: working set 2.452,9 MiB, private bytes 2.578,5 MiB e uptime aproximado 13,1 h. Uma chamada isolada adicional excedeu timeout de 5 s; uma chamada seguinte recebeu HTTP 200 em 946 ms. Causa não determinada; não se atribui ao endpoint sem tracing/perfil.
- Amostra é somente leitura, sem concorrência e de endpoint único; não mede endpoints autenticados, carga, disco, início/tarefas Nebula ou volume de mídia. T0.1 permanece parcial. Processo e serviço não foram reiniciados nem alterados.
- Homologação de T0.1 publicada no Git do portal em `Mulletaflix-Portal`, commit `3ccc6c5e3c7b04da101116c652d60a3fb10ef478`; Vercel Production `READY` para esse commit. GET público do JSON HTTP 200 confirmou `generatedAt=2026-10-18T09:42:43-03:00` e o evento `server-production-baseline-resample-2026-10-18-0942` como `in_progress`.

## Revalidação do log Nebula de 16–17/10 — 2026-10-18 09:46 (-03)

- O anexo recebido tem 54.444 bytes/516 linhas e corresponde ao log histórico já analisado. Inclui uma primeira execução Somente Streaming e, depois, falha de bind `127.0.0.1:2121` com WinError 10048 na tentativa Envio; o helper informa repetidamente que a montagem N: já está ativa e o chamador reinicia tentativas após rclone retornar código 0.
- O log não identifica o processo dono da porta, não traz readiness/scan STRM, item enfileirado ou transferência. Limpeza aparece configurada a cada 15 min com dry-run desativado, mas não há resultado de varredura/remoção; backups concluem no trecho e a sincronização automática é adiada enquanto há uploads Telegram. Não inferir que a limpeza rodou nem que Downloader iniciou.
- Trata-se do mesmo log histórico, não de telemetria atual. Homologação T2.1 continua `in_progress`; o portal foi atualizado no Git em `Mulletaflix-Portal` commit `07c0ec6bb10889fdda3f8c4b2f1f16501259166e`, Vercel Production `READY`, e GET público HTTP 200 confirmou a evidência ampliada.

## Validação ampla da solução .NET e limite da evidência de download — 2026-10-18 09:33 (-03)

- `dotnet test MulletaFlix.sln -c Release --no-build --no-restore --filter "FullyQualifiedName!~Integration" --logger "console;verbosity=quiet"` terminou com `DOTNET_EXIT=0`; não houve falhas nos projetos executados pelo filtro CI. As suítes incluem 1.494 aprovados e 63 ignorados em `Jellyfin.Server.Implementations.Tests`; os testes focalizados Nebula startup/mount passaram 37/37.
- Uma execução ampla sem filtro teve uma falha em `NartoDramaLiveIntegrationTests.Search_FindsTheSeriesFromAnAccentedTerm`. O teste repetido isoladamente passou 1/1 e a consulta pública observada respondeu HTTP 200 com entrada correspondente. A causa da intermitência não foi demonstrada; atribuí-la a taxa, concorrência ou serviço externo seria hipótese.
- O log anexado de 16/10 explica a ausência de fila de upload naquela execução: o mount iniciou `Modo Somente Streaming`; o worker declarou feeder/fila/workers desativados e enumerou as pastas de stage. A fonte confirma `MountDriveNAsync` chama `StartEnvioAsync(streamOnly: true)`, enquanto **Iniciar Envio** chama `streamOnly: false`. O recorte também não contém marcador de start/readiness/scan do Downloader STRM. No código atual, `NebulaHostedService` tenta `StartDownloaderAsync` separadamente, mesmo se o Envio falhar; contudo, o runtime instalado 12.1.21 diverge da fonte atual. Logo, o log não confirma se o downloader atual foi tentado, e não prova falha do motor atual.
- A aprovação automatizada não comprova download real. A instalação observada continua em `12.1.21`, divergente da fonte; não houve instalação, restart, alteração de configuração, processo ou transferência produtiva. T2.1 e a decisão de release permanecem em aberto, conforme o gate global.
- O mapa técnico foi conferido: nenhuma topologia, módulo, API, classe, dependência ou fluxo mudou nesta sessão. Portal publicado no Git `Mulletaflix-Portal`, commits `8d58ff8`, `59ad75a` e `ae17df5`; endpoint público Vercel `/homologacao-status.json` respondeu HTTP 200 e confirmou o evento `server-nebula-stream-only-runtime-log-2026-10-18-0935` como `in_progress`.

## Comparação do runtime Nebula instalado com a fonte — 2026-10-18 09:12 (-03)

- GET `http://127.0.0.1:8096/System/Info/Public` respondeu HTTP 200 e versão `12.1.21`; `MulletaFlix.exe` instalado também informa ProductVersion/FileVersion `12.1.21`.
- SHA-256 do worker instalado `C:\Program Files\MulletaFlix\Server\Tools\NebulaPython\tools\strm_downloader.py`: `3D41354345B79EAB19CB7A1FE0C01A02D0579130F18301D156CAF1C3221664C5`, última escrita 08/10/2026, sem marcadores `[STRM-WORKER-READY]`/`[STRM-SCAN-STARTED]`. Fonte: `2A671AFCA11BF06B48AAAEAA0DA49032F0A7FAD96F4963F6FEFEBD08B0B9CDBA`.
- Portas FTP 2121 e HTTP 2123 estão vinculadas ao mesmo processo `python.exe` (PID 6080); identidade/cmdline não retornada por CIM e não se presume que seja órfão. O servidor atende na porta 8096 como PID separado. Nenhum processo/serviço foi alterado; nenhuma conexão aos serviços Nebula, Mongo ou Telegram foi aberta.
- Conclusão limitada: produção está comprovadamente em runtime antigo em relação à fonte local; não é possível afirmar que a correção já esteja em produção nem que a divergência explique isoladamente o bind 2121. Instalação/restart e smoke test continuam pendentes. Mapa técnico conferido, sem alteração de topologia. Portal publicado no Git `Mulletaflix-Portal`, commit `4caad5d419f49a1c8697f2125c45eb8921465444`; Vercel Production `READY`; GET público HTTP 200 confirmou o evento `server-nebula-live-runtime-stale-2026-10-18-0912` em `in_progress`.

## Prontidão real do downloader STRM — 2026-10-18 09:07 (-03)

- Encontrada divergência entre processo iniciado e downloader operacional: `strm_downloader.py` emite `[STRM-WORKER-READY]` antes de `MediaValidator.refresh_cache(force=True)`, mas `NebulaFtpManager` aceitava esse marcador como sucesso. Caso a validação do índice falhasse, o processo podia sair sem iniciar scan enquanto o start era informado como concluído.
- Corrigido o contrato de prontidão: apenas `[STRM-SCAN-STARTED]` confirma o start; os marcadores de processo/Mongo continuam alimentando o progresso, sem declarar sucesso. O teste cobre explicitamente READY/MONGO-READY negativos e SCAN-STARTED positivo.
- `dotnet test tests/Jellyfin.Server.Implementations.Tests/Jellyfin.Server.Implementations.Tests.csproj -c Release --no-restore --filter "FullyQualifiedName~NebulaDownloaderStartupTests"` passou 30/30. Reexecução expandida depois da mudança (HostedService, mount health, downloader startup e mount ownership) passou 59/59. `py -3.10 -m pytest tests/test_mount_drive_n.py tests/test_strm_downloader.py -q` passou 20/20. Uma chamada preliminar com caminho relativo do diretório raiz falhou apenas na resolução do import; a execução correta a partir de `Tools/NebulaPython` passou.
- `pytest` com Python 3.14 indisponível; usa-se Python 3.10. `git diff --check` não apontou erros de whitespace (somente avisos de conversão CRLF/LF preexistentes).
- Não houve chamada ao downloader, teste Mongo/Telegram, transferência real, instalação, restart ou release. O host tem serviço Mongo ativo em porta não isolada; preservado sem conexão/alteração. Log anexado é histórico (16–17/10) e não comprova estado atual da produção.
- Mapa técnico conferido: componentes/contratos sem mudanças topológicas; apenas semântica de prontidão do fluxo existente. Reteste publicado no Git `Mulletaflix-Portal`, commit `bd7ece2e97c089eaeca0492eee5c096f7a1f3d28`; Vercel Production `READY` e endpoint público HTTP 200 confirmou `server-nebula-strm-scan-readiness-validation-2026-10-18-0910` em `in_progress`.

## Gate local de release e log Nebula anexado — 2026-10-18 08:41 (-03)

- `.github/workflows/release.yml` agora faz checkout recursivo do tag e exige: `dotnet test` Release (exclui Integration), NebulaPython pytest e frontend typecheck/testes antes de empacotar Linux e publicar Windows. O YAML e a dependência `validate-release-source → build-linux → build-and-release` foram parseados/inspecionados localmente; GitHub Actions não foi executado.
- Revalidação local: .NET 5.081 aprovados, 64 ignorados, 0 falhas (5.145 total, `FullyQualifiedName!~Integration`); Python 3.10 592/592; frontend `npm run build:check` aprovado e `npm test -- --run` 418/418 em 75 arquivos. `git diff --check` passou.
- Log histórico 16–17/10 apresenta runtime explícito `Somente Streaming` com feeder/fila/workers desativados e depois WinError 10048 ao vincular FTP `127.0.0.1:2121`; não inclui readiness/scan STRM nem resultado de transferência. A fonte local inclui teste 1/1 que verifica start independente do Downloader após falha de Envio; não prova comportamento do binário instalado ou download real.
- Nenhum serviço, processo, mount, configuração, banco, mídia, pacote ou release de produção foi alterado/criado. CI remoto, build de pacote, instalação e transferência real permanecem pendentes.

## Reexecução isolada da suíte Implementations — 2026-10-17 21:39 (-03)

- A execução isolada do projeto `Jellyfin.Server.Implementations.Tests` em Release, `--no-build --no-restore -m:1`, concluiu com sucesso: 1.477 aprovados, 63 ignorados, 0 falhas, total 1.540 em 1 min 21 s. Isso confirma que a própria suíte consegue terminar isoladamente; não transforma a tentativa anterior da solução em aprovação agregada.
- Os 63 casos ignorados incluem cenários opt-in dependentes de serviços/configuração externa. Mongo/Supabase/Telegram reais, CI Linux/Windows, transferência real, instalação limpa e homologação de produção permanecem sem validação.
- O log operacional ainda prova colisão de bind FTP `127.0.0.1:2121` (WinError 10048) e tentativas concorrentes do mount N:, sem identificar o processo que ocupa a porta nem comprovar início de download/upload. Não houve mudança em produção.
- Nenhum código de produto foi alterado nesta reexecução. Gate T0.3 segue parcial; sem release.
- Portal de homologação: testes 70/70 no checkout publicável e 56/56 no espelho. Commit `e142112368c29b807028c0a72d3b0726c3a1fc06` enviado ao Git do portal; Vercel Production `READY` (`dpl_33ogx23jXUSF7hurSexQpkJtfsUM`) e endpoint público respondeu HTTP 200 com os novos resultados.

## Tentativa serial do agregado .NET — 2026-10-17 21:46 (-03)

- `dotnet test MulletaFlix.sln -c Release --no-build --no-restore --verbosity minimal -m:1` repetiu com sucesso Common 31/31, MediaEncoding 71/71, Naming 681/681, API 717/717, Implementations 1.477 aprovados/63 ignorados, Controller 63/63, XbmcMetadata 39/39, Model 684/684, Networking 124/124 e Server 73/1 ignorado. A suite Integration reportou 3 aprovados/140 ignorados; IntroSkipper Integration, 14/23 ignorados.
- O runner parou de emitir resultados ao iniciar Providers. O processo seguia respondendo, mas sem progresso observável por mais de um minuto; a execução foi cancelada manualmente para não manter um testhost aparentemente bloqueado. Não é falha de asserção nem aprovação agregada. `Jellyfin.Providers.Tests` focal já havia passado 790/790 na rodada anterior, mas não concluiu nesta nova execução global.
- Portal de homologação foi atualizado em seguida com este limite; nenhum processo ou serviço de produção foi tocado.
- Portal: 70/70 testes no checkout publicável e 56/56 no espelho; commit `8009ec457b4c750dfccee9606fec461399893faf` publicado no Git. Vercel Production `READY` (`dpl_GBtejmjoDW95ei7STeiYq8Jrck9h`); endpoint público HTTP 200 confirmou o estado atualizado.

Este documento separa itens implementáveis no workspace de validações que exigem ambiente externo. Um item só deve ser marcado como concluído no `TODO-AUDITORIA.md` quando a evidência indicada existir.

| Item | Estado atual | Evidência para concluir |
| --- | --- | --- |
| Guardas de transição em PlayerStats e troca de faixa | Corrigido e typecheckado | `playerstats` e `playbackmanager` agora retornam antes de consultar `ServerId` quando não há item/servidor ativo durante parada ou troca de reprodução; `npm run build:check` passou. O lint focado do módulo ainda expõe 61 débitos legados de tipagem/complexidade. |
| Falhas silenciosas no carregamento de reprodução | Corrigido e validado | O carregamento assíncrono de plugins de mídia agora registra rejeições, e o diálogo “próximo vídeo” limpa seu estado e libera o slot global quando a consulta de preferências falha; isso evita rejeição não observada e diálogo preso impedindo novas tentativas. `npm run build:check`, 194 testes e `npm run lint:changed` passaram; o gate ficou em 0 erros e 42 warnings. |
| Runner Playwright com credencial previsível e comandos dependentes de PATH | Corrigido e validado | O fallback de senha do usuário administrativo E2E agora é aleatório por execução (`crypto.randomBytes`), e `taskkill.exe`/`dotnet.exe` são resolvidos por caminhos Windows confiáveis antes da execução do stage. O runner também separa preparação do stage, montagem dos argumentos e o relatório de ausência de specs. Os suportes e specs Playwright foram saneados contra senhas previsíveis, regexes superlineares, callbacks vazios, ternários aninhados e complexidade excessiva; `node --check`, ESLint de `tests/playwright`, testes de credenciais (2/2), `npm run build:check` e `npm run lint:changed` passaram sem erros. |
| Descoberta de servidor atrás de reverse proxy | Corrigido e testado | `bootstrap`, `dashboard`, `ConnectionRequired` e `connectionManager` agora compõem endpoints com `getServerEndpoint`, preservando prefixos como `/mulletaflix` e eliminando `//System/Info/Public` quando a URL configurada termina em `/`. `src/utils/url.test.ts` passou 11/11, `npm run build:check` e ESLint direcionado passaram. |
| Corrida de inicialização do MariaDB embutido | Corrigido e compilado | O log anexado mostrou duas instâncias disputando o bootstrap: a segunda recebeu TCP antes de o primeiro MariaDB estar pronto, abriu outro `mysqld` sobre o mesmo `ibdata1` e terminou com `The data file './ibdata1' must be writable`/timeout. `MariaDbProcessManager` agora usa mutex nomeado, não inicia outro processo quando a porta 3306 já está ocupada, aguarda conexão SQL real, valida escrita do diretório, verifica o exit code do inicializador e limpa o processo filho/mutex quando o startup falha. `dotnet build Jellyfin.Server/Jellyfin.Server.csproj --no-restore` passou. |
| MariaDB em loopback IPv4 e probe SQL instalado | Corrigido e testado | O log de 2026-09-12 mostrou o servidor pronto em `127.0.0.1`, enquanto o bootstrap e a configuração persistida usavam `localhost`, causando timeout SQL apesar de `mysqld` estar pronto. O manager, fallback de configuração, provider, factory de design-time e fábrica de integração agora usam/normalizam `127.0.0.1`; o bootstrap local também explicita `SslMode=None`, e falhas do probe SQL são registradas com a exceção completa. O caminho de reuso de um MariaDB externo não acessa mais um PID nulo. A busca por `Server=localhost;Port=3306` não encontrou usos operacionais fora de fixtures de teste. `EncodedQueryStringTest` passou 8/8, `Jellyfin.Server.Tests` 16/16 e a integração passou 111/114, com 3 ignorados e 0 falhas. |
| Upload de letras sem `Content-Length` | Corrigido e compilado | `LyricsController.UploadLyrics` não rejeita mais prematuramente requisições chunked por tratar `Content-Length` ausente como corpo vazio; o tamanho efetivo é validado após a cópia, mantendo o limite de 1 MB e a rejeição de corpo vazio. `dotnet build Jellyfin.Api/Jellyfin.Api.csproj --no-restore` passou com 0 erros. |
| Stage desatualizado e cópia incompleta no builder | Corrigido e validado | O servidor foi republicado em Release; `Copy-DirectoryContents` deixou de embutir aspas nos argumentos do `robocopy`, e `icon.ico`/`LICENSE` passaram a ser preservados durante republicações. O stage contém servidor, runtime, web, tray, MariaDB e extras; `validate-stage.ps1` passou. O instalador final foi gerado com 396.139.474 bytes e SHA-256 `4E58B7C3301C3181C7AC946D24EB9126127912C72C4B749A8364E48F973ABB89`. |
| Instrução de execução do stage inválida | Corrigido e validado | O builder não referencia mais o inexistente `stage-start.ps1`; a saída agora informa `stage\MulletaFlix.exe --datadir stage-data`. O parser PowerShell e a validação de integridade do stage passaram. |
| Exaustão de conexões em testes paralelos | Corrigido e testado | `Minimum Pool Size=10` multiplicava dez conexões por banco temporário e atingia `Too many connections` no MariaDB durante a suíte paralela. O pool agora inicia sob demanda (`Minimum Pool Size=0`); a suíte completa de integração passou 111/114, com 3 testes ignorados e 0 falhas. |
| Guarda do OSD durante parada | Corrigido e typecheckado | O clique de alternância de tempo restante agora ignora o evento quando `PlayState` ou `NowPlayingItem` já foi removido; `npm run lint:changed` passou sem erros e `npm run build:check` passou. |
| Tipagem do Web Component `emby-progressring` | Corrigido e validado | O protótipo legado do anel de progresso deixou de usar casts `any`; callbacks, observador de mutações e método `setProgress` agora têm interfaces explícitas, preservando o registro e a renderização dos quatro segmentos. `npm run build:check`, ESLint focalizado, `npm run lint:changed` e a suíte frontend (196/196) passaram. |
| Estado stale dos controles de playlist | Corrigido e testado | O OSD agora oculta e desabilita os botões anterior/próximo quando a playlist tem zero ou um item, evitando controles residuais após troca de mídia; TypeScript e 192 testes frontend passaram. |
| Smoke test com elevação UAC e caminhos relativos | Corrigido e validado sintaticamente | `Test-CleanInstaller.ps1` agora encaminha ao processo elevado os caminhos absolutos já resolvidos do instalador, diretório de instalação e diretório de dados; parser PowerShell passou sem erros. |
| Medição global atual do ESLint | Diagnóstico atualizado | Execução completa de `npm run lint -- --format json` encontrou 1.522 erros e 104 warnings em 934 arquivos; o gate incremental dos arquivos alterados permanece em 0 erros, agora verificando 229 arquivos. A árvore `tests/playwright` foi revalidada isoladamente com 0 erros e 0 warnings. A árvore Selenium/Cucumber caiu para 72 achados legados, todos concentrados em `require`/nomes de steps DSL. |
| `FfToolKeyframeExtractor` | Não é defeito local | O método público que lança `NotImplementedException` não possui consumidores nem testes no workspace e permanece idêntico à implementação oficial upstream; o caminho efetivamente registrado usa `FfProbeKeyframeExtractor`. |
| Diagnóstico de falha no bind do Kestrel | Corrigido e testado | `Jellyfin.Server/Program.cs` agora inclui a exceção original no `LogError` antes de relançá-la, preservando diagnóstico de porta/endereço; `Jellyfin.Server.Tests` passou 16/16. |
| Parser de keyframes com saída inválida | Corrigido e testado | `FfProbeKeyframeExtractor.ParseStream` agora ignora registros sem separadores esperados em vez de lançar durante a extração; o teste focado passou 3/3. |
| Exceção não observada no timer de transcodificação | Corrigido e testado | `OnTranscodeKillTimerStopped` agora valida o estado recebido e captura/loga falhas de reinício ou encerramento do job; `Jellyfin.MediaEncoding.Tests` passou 60/60. |
| Contenção contra symlink/junction nos validadores de caminho Nebula | Corrigido e testado (parcial T6.3) | `NebulaDownloaderEngine`, `NebulaMongoContext` e `NebulaMetadataExportService` agora compartilham `NebulaPathSafety`, que canonicaliza com `Path.GetRelativePath` e rejeita escapes, prefix collisions e componentes existentes `ReparsePoint`, inclusive symlink pendente e raiz configurada como link. Testes Nebula Release: 664 aprovados, 23 ignorados, 0 falhas; os 23 casos exigem Mongo opt-in, portanto não foram executados. Inspeção e uso ainda têm risco TOCTOU; T6.3 continua aberto. |
| Exceção não observada ao disparar tarefa agendada | Corrigido e testado | `ScheduledTaskWorker.OnTriggerTriggered` agora valida o sender, isola falhas ao enfileirar e reiniciar o trigger e registra o contexto; `Jellyfin.Server.Implementations.Tests` passou 764/764, com 38 ignorados. |
| Falha de descarte durante shutdown de sessões | Corrigido e testado | `SessionManager.OnApplicationStopping` agora captura falhas ao descartar cada WebSocket e continua fechando as demais sessões; `Jellyfin.Server.Implementations.Tests` passou 764/764, com 38 ignorados. |
| Instalação do instalador em ambiente limpo | Pendente externo | O host atual não possui Windows Sandbox/Hyper-V disponível e não está elevado, portanto não permite concluir a elevação UAC de forma observável. `Test-CleanInstaller.ps1` verifica instalação silenciosa, serviço, `/health`, tray, ACL do serviço e desinstalação; agora aceita `-AutoElevate` para relançar o próprio smoke test via UAC preservando os parâmetros. |
| Suíte de integração com MariaDB | Corrigido e testado | Após corrigir o endereço de loopback e a pré-alocação do pool, `dotnet test tests/Jellyfin.Server.Integration.Tests/Jellyfin.Server.Integration.Tests.csproj --no-build --no-restore --verbosity minimal` passou 111 testes, ignorou 3 e não registrou falhas. A fábrica usa banco temporário por execução e o remove ao finalizar. |
| Segurança do smoke test | Corrigido | `Test-CleanInstaller.ps1` agora recusa sobrescrever diretórios ou serviço existentes por padrão; `-AllowExistingPaths` é necessário para uma execução deliberadamente destrutiva/upgrade. |
| Bloqueio síncrono no DtoService | Mitigado | `GetBaseItemDto` evita `.GetAwaiter().GetResult()` para itens comuns sem Trickplay/Live TV; o bloqueio permanece somente nos enriquecimentos que ainda são assíncronos e documentados para migração futura. |
| `/health` retornando 500 | Corrigido no código | A causa era `AddDbContextCheck` tentando resolver `MulletaFlixDbContext` diretamente, enquanto a aplicação registra `IDbContextFactory`. O novo `MulletaFlixDatabaseHealthCheck` cria o contexto pela factory e testa `CanConnectAsync`; a validação runtime local confirmou o erro original antes da correção. |
| Regressão do health check do banco | Testado | `MulletaFlixDatabaseHealthCheckTests` cobre banco acessível e falha da factory; execução focada passou 2/2 testes. |
| Instalador após correção do `/health` | Recompilado e validado | Backend republicado, frontend reconstruído e NSIS recompilado. Tamanho: 396.135.955 bytes; SHA-256 `AEA34BC3836B06A642CF7DF97F5D25D7E3492849EE6E6A81DB0462FF3E6150E1`; `validate-stage.ps1` passou. |
| Instalador após correção das preferências de exibição | Recompilado e validado | Frontend reconstruído com o estado de erro/retry e correção do `userId` opcional; NSIS recompilado. Tamanho: 396.136.197 bytes; SHA-256 `24BBC2245D1CB9D2EAA6F1D2F44850C0669BD93B242453F7C8C35D0B2A554E89`; `validate-stage.ps1` passou. |
| Instalador após correção do Networking | Recompilado e validado | A falha de configuração não fica mais escondida por loading infinito; frontend e NSIS foram recompilados. Tamanho: 396.135.765 bytes; SHA-256 `04DA8B165BF6CFFBD4B07CE965530BECB52F664780488994F849D5C1AFC9A715`; `validate-stage.ps1` passou. |
| Upload de letras com limite real | Corrigido e compilado | O endpoint agora usa `[RequestSizeLimit(1 MB)]`, protegendo também requisições chunked sem `Content-Length`; `Jellyfin.Api` compilou com 0 erros e 0 avisos. |
| Instalador final com limite de upload | Recompilado e validado | Backend e frontend republicados, NSIS recompilado. Tamanho: 396.135.774 bytes; SHA-256 `01A9C84D2221AC7FC88A52E9A61869112E21B0024E40FE2CE5A2E5EF2BAE6C64`; `validate-stage.ps1` passou. |
| Estados de erro antes ocultos por loading | Corrigido e testado | Display, Live TV, Transcoding, Plugins, Repositórios, Backups, Trickplay, gravações e Nebula agora renderizam o erro/retry antes do fallback de loading. Typecheck passou e a suíte frontend passou 21 arquivos/192 testes. |
| Instalador final com matriz de loading ampliada | Recompilado e validado | Frontend/backend republicados, NSIS recompilado. Tamanho: 396.136.325 bytes; SHA-256 `FE9ED15D701B2AA028A5D7A98295FC5A10BF5BCFD3FE1044084B742C89E9E97E`; `validate-stage.ps1` passou. |
| Matriz adicional de erros em dashboards | Corrigido e testado | Usuários, licenças, Branding, tarefas, Settings, Resume, Streaming, Libraries, Metadata, Midia Storage Online e NFO não retornam mais loading infinito quando a API falha; typecheck e 21 arquivos/192 testes frontend passaram. |
| Instalador final com matriz de erro completa da rodada | Recompilado e validado | Frontend/backend republicados, NSIS recompilado. Tamanho: 396.136.052 bytes; SHA-256 `7B75D9735F2EF7850F15C82AAD884A0EEB12439BAB706C6088663CD1C334B34E`; `validate-stage.ps1` passou. |
| Fila de trabalhos e perfil estável | Corrigido e testado | Ambos agora exibem erro e Retry quando a consulta inicial falha, sem ficar presos no spinner; typecheck e 21 arquivos/192 testes frontend passaram. |
| Instalador final da auditoria atual | Recompilado e validado | Frontend/backend republicados, NSIS recompilado. Tamanho: 396.136.660 bytes; SHA-256 `7333D105FC2B1DCD50CE1F6FD6AAA0252E8D42F2568F885572FD8FFAA6EA1CBA`; `validate-stage.ps1` passou. |
| Matriz residual de loading/erro | Corrigida e testada | Busca, sugestões, recomendações, próximos episódios, gêneros e TV ao vivo agora exibem erro anunciável e Retry quando as consultas falham, evitando spinner indefinido. TypeScript passou e a suíte frontend aprovou 21 arquivos/192 testes. |
| Instalador final após matriz residual | Recompilado e validado | Frontend/backend republicados, NSIS recompilado e stage validado. Tamanho: 396.137.200 bytes; SHA-256 `D981E3CE4618B24C38637964E4FABAD8F3987B4207E0B1FCD098A67D419D9290`. |
| Lint dos novos callbacks de Retry | Corrigido e validado | O lint direcionado passou sem erros após substituir callbacks inline por `useCallback` e eliminar sombras de variáveis nos hooks de preferências; typecheck e 192 testes continuam aprovados. |
| Instalador final após lint residual | Recompilado e validado | Frontend/backend republicados, NSIS recompilado e stage validado. Tamanho: 396.137.537 bytes; SHA-256 `80CE71ADB4581B6B4FEA490A151562C57CF56ED584B0EC3C1661AC62A66BE4C2`. |
| Smoke test administrativo | Bloqueado pelo ambiente | `Test-CleanInstaller.ps1` com `-AutoElevate`, diretórios isolados e porta 18096 retornou código 1 na elevação UAC antes da instalação; verificações posteriores confirmaram ausência de serviço e de resíduos temporários. |
| Conversor de enums Flags | Corrigido e testado | `JsonFlagEnumConverter<T>` agora desserializa arrays de flags, combina valores, valida nomes desconhecidos e lança `JsonException` para payload inválido. Teste focado: 5 aprovados. |
| Instalador final com correção do conversor JSON | Recompilado e validado | Backend/frontend republicados, NSIS recompilado e stage validado. Tamanho: 396.137.973 bytes; SHA-256 `BA85ED83675D6D8A9C14781B49AFEC7747FC2229910E985BC33B27FE62A8AF61`. |
| Varredura residual de loading | Comprovada | A busca por retornos de `Loading` restantes encontrou apenas estados já precedidos por erro/retry ou fluxos de conexão intencionalmente controlados; não restou spinner de consulta sem caminho de falha identificável. |
| Runtime da instalação existente | Diagnóstico confirmado | O binário atualmente instalado em `C:\Program Files\MulletaFlix\Server` iniciou com `--datadir C:\ProgramData\MulletaFlix\Server` e completou o startup em ~9 s, mas `/health` retornou 500 pelo registro antigo `DbContextHealthCheck<MulletaFlixDbContext>`. O instalador novo contém a substituição por `MulletaFlixDatabaseHealthCheck`; upgrade ainda é necessário para validar a correção em runtime. |
| Instalador após mitigação do DtoService | Recompilado e validado | Backend republicado, frontend reconstruído e NSIS recompilado. Tamanho: 396.135.458 bytes; SHA-256 `CE4C131D5E3D82E4522E9E2787AE884B5A10CA97D5B0134DA8E3A4269654BAEC`; `validate-stage.ps1` passou. |
| Regenerar instalador com `serviceworker.js` | Comprovado | O NSIS recompilou o artefato após a correção que faz `/D=` explícito prevalecer sobre o caminho salvo no Registro; o backend foi republicado com as migrações corrigidas, o frontend foi reconstruído, o tratamento de loading foi ampliado na guia de TV, provedores de TV, gravação, editor de imagens, upload/download de imagens, drag-and-drop de playlists, configurações de playback, seleção múltipla, coleções de filmes, detalhes de itens, SyncPlay, listagens, menu de seleção de player, prefetch HLS do HTML5, renderização robusta de PDF/quadrinhos/livros, recomendações, editor de metadados, editores de timers, editores de letras, legendas, uploaders e identificação de itens, o tratamento de falhas na preparação da reprodução foi reforçado, hides legados não podem mais interromper operações concorrentes, o directory browser usa `withLoading`, os editores de acesso/controle parental/perfil exibem erro anunciável e retry, exclusões de dispositivos exibem toast de falha, controladores de Live TV exibem alerta em falhas de carregamento, os players YouTube/PDF/quadrinhos/livros encerram loading em rejeições, o fluxo de seleção do SyncPlay centraliza operações concorrentes, a tela Branding reverte o switch quando a atualização falha, a criação de usuário oferece retry para bibliotecas e canais, a tela de licenças oferece retry da lista de usuários e de licenças individuais, a tela de tarefas oferece retry em falha de carregamento, a tela de bibliotecas oferece retry conjunto de bibliotecas e tarefas, o restore de backup verifica o servidor imediatamente, possui timeout e encerra com erro visível, a tela Networking oferece retry da configuração, o Centro de atualizações, o log de ações, a fila de trabalhos, streaming/resume/trickplay, atividade, relatórios de reprodução, chaves de API, repositórios de plugins, configurações gerais, Live TV e Transcoding oferecem retry, o player YouTube recebeu tipagem corrigida, a ACL usa SIDs universais para Network Service/LocalSystem, o tray foi incluído e `nssm.exe` passou a ser baixado/validado no stage. O instalador atual tem 396.132.961 bytes e SHA-256 `2AACC1E3616ECA7AE8C5511A02227FF22CB6A80C448C0ECA06978EA50A688CFF`. O teste real em VM/host limpo continua pendente. |
| Compatibilidade binária do Nebula no instalador | Corrigido e validado | A instalação reportou `MissingMethodException` para `NebulaFtpConfiguration.get_MaxActiveConnections()`, causada por publicar `MulletaFlix.Server.Implementations.dll` novo com `MediaBrowser.Model.dll` antigo. O servidor foi republicado do zero; reflexão sobre o `MediaBrowser.Model.dll` do stage confirmou `MaxActiveConnections` presente e `validate-stage.ps1` passou. |
| Artefato final desta rodada | Comprovado | O executável NSIS foi recompilado após as correções de Live TV, Transcoding, Display, Metadata e NFO. Tamanho: 396.133.391 bytes. SHA-256: `AEE81DCC9859187B0CF5480E6064F4E20045E6F52EFEF7EB98E8176B66473A0E`. |
| Instalador com ACL reforçada | Comprovado | O NSIS agora cria `data`, `config` e `cache`, habilita herança e concede Modify aos SIDs `S-1-5-20` (NetworkService), `S-1-5-18` (LocalSystem) e `S-1-5-19` (LocalService) antes do primeiro start. Artefato: 396.133.186 bytes, SHA-256 `A34A610A8C744B4C98F55E65E2CBF73A4763C1F3FD02B29F80A17520FC0DE5D8`. |
| Instalador final da rodada | Comprovado | O NSIS foi recompilado após o retry em Branding e mídias não identificadas. Tamanho: 396.133.301 bytes. SHA-256: `FA5B0548BA967EDE387485EB07803E1F75144FE0DC9121B92E1C5B4185B3B635`. |
| Instalador mais recente da rodada | Comprovado | O NSIS foi recompilado após o retry nos alertas de status, saúde, bots e logs do painel Nebula. Tamanho: 396.133.286 bytes. SHA-256: `BFDAFF5C1ECB93935A3494F882F271270218E76A274893509437571101D05953`. |
| Instalador mais recente da rodada | Comprovado | O NSIS foi recompilado após o retry da tela de Dispositivos, que agora refaz a carga de dispositivos e usuários. Tamanho: 396.133.480 bytes. SHA-256: `165A3596A8938D9276BF3DB7E0B584278C8575ECB30D97F9BA50872B64455F28`. |
| Instalador mais recente da rodada | Comprovado | O NSIS foi recompilado após o `ErrorBoundary` passar a normalizar erros lançados como string/objeto e anunciar a falha com `role=alert`. Tamanho: 396.134.068 bytes. SHA-256: `9D9A8E2CDFEA64BDD2716D6396F0FFBE23B1C7BF9B6499863271E1B1D0D2B7C3`. |
| Instalador mais recente da rodada | Comprovado | O NSIS foi recompilado após retry nas telas de Plugins e Usuários, além da normalização robusta do `ErrorBoundary`. Tamanho: 396.133.868 bytes. SHA-256: `125EB8AE95427FB29DCBF598F9CC67DB96EB1AFE0DA06B1330E2B13C3C6B98B8`. |
| Retry coordenado no detalhe de Plugin | Comprovado | As queries de configuração, catálogo de pacotes e plugins instalados agora expõem refetch conjunto; o detalhe exibe retry quando qualquer fonte falha. Typecheck, ESLint dos arquivos alterados e 192 testes frontend passaram. |
| Instalador mais recente da rodada | Comprovado | O NSIS foi recompilado incluindo o retry coordenado do detalhe de Plugin. Tamanho: 396.133.951 bytes. SHA-256: `7F03E3825AA16BDD2E6664443AD8EA920A8383331A0649BE7505B892A4F3DE28`. |
| Loading de pareamento de players | Comprovado no código/testes | O menu de seleção agora encerra o spinner em sucesso, erro ou timeout de 30 segundos; ESLint direcionado, typecheck e 192 testes frontend passaram. |
| Instalador mais recente da rodada | Comprovado | O NSIS foi recompilado incluindo o timeout de pareamento de players. Tamanho: 396.133.574 bytes. SHA-256: `948A876C4D411024EF045E05FBF3A0B15BB7AFB2710AEA99993FDB3A8A6504E8`. |
| Instrumentação de performance | Implementado; execução externa pendente | `scripts/Measure-MulletaFlixEndpoints.ps1` mede `/health`, `/Items/Latest` e detalhe por amostras, calcula min/média/máx e falhas, e salva JSON sem serializar o token. A execução com catálogo real ainda depende de servidor instalado/populado. |
| Recuperação do ErrorBoundary | Comprovado no código/testes | A tela de erro normaliza exceções desconhecidas, anuncia a falha e oferece Retry via reload; ESLint direcionado, typecheck e 192 testes frontend passaram. |
| Instalador mais recente da rodada | Comprovado | O NSIS foi recompilado incluindo o Retry do `ErrorBoundary`. Tamanho: 396.134.268 bytes. SHA-256: `502E07FF30C5C33F9735D3AAE36BD6D1381F736F446B50F33C626933D7334D82`. |
| Detecção/upgrade do serviço NSSM | Corrigido e recompilado | O NSIS não chama mais o comando inexistente `nssm statuscode`, que abria a janela Usage e falsificava a detecção do serviço. Instalação, upgrade e desinstalação usam `sc.exe query MulletaFlixServer`; código 1060 segue para o fluxo sem serviço. Artefato: 396.133.764 bytes, SHA-256 `D3FB788BE92511DAAC4B6745879331E2D9313A1931680CFBFE2629E4637DB1FA`. |
| Upgrade sem desinstalador legado | Corrigido e recompilado | O upgrade não executa mais o `Uninstall.exe` da instalação anterior, evitando comandos antigos do NSSM. O serviço é parado/removido com `sc.exe`, regras de firewall/HTTP são limpas e os dados permanecem. Instalador final com backend republicado: 396.134.144 bytes, SHA-256 `8760E1A17EF8B056744C930D322C31A8D56696DAAC1448B652C9B34864CA17CE`. |
| Recuperação de conflito na porta 8096 | Corrigido no backend | Após liberar o PID conflitante, o retry agora reseta o host Kestrel parcialmente iniciado antes de chamar `StartAsync` novamente, evitando o erro secundário `Server has already started`. |
| MariaDB no modo básico | Corrigido e recompilado | O log real mostrou `InnoDB operating system error number 5/203` ao abrir `mariadb_data`, porque uma instalação sem serviço usava `ProgramData` sem ACL de escrita para o usuário interativo. O NSIS agora direciona Basic para `LocalAppData` e aplica ACL Modify ao usuário atual em caminhos customizados. O backend não mascara mais falhas de inicialização/porta do MariaDB. Artefato: 396.134.661 bytes, SHA-256 `713512CBA90F226A8BBA0EF49C523C1AA1D104E9056059F49A81D35F8E45A932`. |
| Wizard em tela preta | Corrigido e recompilado | A rota carregava, mas o `ViewManager` não encontrava `.mainAnimatedPages`; o layout `ThemedRootAppLayout` renderizava o `Outlet` sem `AppBody`. A correção restaura o contêiner legado e foi validada por TypeScript, ESLint e 192 testes do frontend. O instalador final atualizado tem 396.135.203 bytes e SHA-256 `D4A1DB29919F597100F5F3F0C7CB0621CC5F562030E77EF8912C3B1B256764C3`. |
| Dashboard sem feedback ao falhar tarefas | Corrigido | A página inicial agora exibe `Alert` acessível e botão de retry quando a consulta de tarefas falha, em vez de descartar o erro silenciosamente. |
| Falha silenciosa em telas legadas | Corrigido | `ViewManagerPage` agora registra a exceção, mostra `role=alert` e oferece Retry quando o controller/view não pode ser importado; antes o erro era descartado e a rota podia ficar vazia. |
| Midia Storage Online sem estado de tarefas | Corrigido | A tela agora diferencia falha da consulta de tarefas de uma lista vazia e oferece retry sem bloquear a edição da configuração. |
| Instalador após a segunda rodada de UX | Recompilado e validado | O artefato inclui o feedback recuperável do `ViewManager` e do Midia Storage Online. Tamanho: 396.135.533 bytes; SHA-256: `3A61D43C31714A88A41B33678C47B0A647C617B60ED20EEC7C7E99137F51E32C`. `validate-stage.ps1` passou. |
| Cache de assets após upgrade | Corrigido | O service worker passou a usar `mulletaflix-shell-v12` e remove caches `mulletaflix-shell-*` antigos durante `activate`, reduzindo regressões causadas por assets obsoletos. TypeScript, ESLint e validação de artefatos passaram. |
| Instalador com cache versionado | Recompilado e validado | Artefato final inclui a atualização do service worker, além das correções anteriores. Tamanho: 396.135.652 bytes; SHA-256: `A35DF267420C941F74BC00CD07DD667875F485E85C7BCFC7EFABCCEA540281E9`. |
| Erro “Could not stop service” no desinstalador | Corrigido e compilado | O fluxo de desinstalação agora usa o SCM (`sc.exe`) e trata códigos 1060/1062 como estados idempotentes, sem chamar NSSM para parar/remover o serviço. O NSIS compilou com sucesso; stage validado. Artefato: 396.135.654 bytes, SHA-256 `4B56332F56E9F6FC3C9B6867B65D5B08A36A5CA611CDE2C99C2FA4EA476E26E7`. |
| Dados bloqueados durante desinstalação | Corrigido | A opção de excluir dados agora é registrada e executada somente após o serviço e processos auxiliares serem encerrados, reduzindo sobras de `config`, banco e cache. Artefato: 396.135.716 bytes, SHA-256 `EA3E8736D37D52EE0BE60EA4B26C9C49617A8D217A181510F197E7199EEC70FD`. |
| Diagnóstico do smoke test | Melhorado | `Test-CleanInstaller.ps1` agora registra estado/conta/exit code/path do serviço e as últimas linhas dos logs antes de relançar a falha, acelerando a investigação de ACL, MariaDB, serviço ou endpoint. Parser PowerShell passou. |
| Segredo em fixture de teste | Corrigido | A chave TMDB literal do fixture `American Gods.nfo` foi substituída por `TEST_KEY`; a suíte XbmcMetadata passou com 38/38 testes. |
| Dependências frontend | Sem vulnerabilidades reportadas | `npm audit --omit=dev --audit-level=moderate` e `npm audit --audit-level=high` retornaram 0 vulnerabilidades; inventário: 226 dependências de produção e 1.128 totais resolvidas. |
| Dependências .NET | Corrigido localmente; runtime externo pendente | Em 28/10/2026, a faixa oficial da GHSA-473q-m89c-ghf8 confirma versões `<2.6.1` como vulneráveis; o grafo restaurado resolvia `MySqlConnector 2.4.0` via Pomelo. O projeto de banco agora referencia diretamente a versão central `2.6.1`, mínima corrigida, mantendo Pomelo 9.0.0. O ambiente e validação alvo são MariaDB; `MySqlConnector` é o nome do driver .NET usado por Pomelo, não uma mudança do banco para MySQL. `dotnet restore MulletaFlix.sln` passou; auditoria NuGet da solução não reporta vulnerabilidades; o grafo confirma 2.6.1. `MySqlDatabaseProviderTests` passou 7/7. A execução sem filtro parou sem progresso em Providers; em seguida, o gate unitário com o mesmo filtro da CI local passou em 15 assemblies: 5.279 aprovados, 85 ignorados, 0 falhas/5.364 resultados; dois assemblies de integração ficaram sem testes correspondentes ao filtro. Build Release da solução: 0 erros, 2.090 avisos de compilador/analisadores. Actions run `40788460057` bloqueou 13/13 checks antes dos runners por cobrança; CI hospedada não executou. MariaDB descartável, Linux, runtime instalado e produção seguem sem teste; validar compatibilidade MariaDB antes da homologação. |

### Premissa de banco relacional — 2026-10-29

Busca no código, CI, instaladores, manifestos e documentação confirmou MariaDB como único banco relacional operacional e de integração. Não há configuração de serviço MySQL separado. Três comentários/descrições ambíguas foram corrigidos; os nomes `MySqlConnector`, `MySqlDatabaseProvider` e `MulletaFlix-MySQL` permanecem por compatibilidade do provider/driver. Esta rodada alterou comentários/documentação, sem lógica ou dependências; nenhuma suíte .NET foi executada por essa alteração.

Nebula Python foi reexecutado: 681/681 em 7,37 s; `compileall -q main.py tools tests` passou. Testes usam mocks/fixtures locais e não exercitam serviço operacional.
| Playback Reports sem erro de estatísticas | Corrigido | A falha de `usePlaybackReportStats` agora participa do estado de erro da tabela e pode ser recuperada pelo retry conjunto de usuários, relatórios e estatísticas. ESLint, TypeScript e 192 testes frontend passaram. |
| Instalador após correção de Playback Reports | Recompilado e validado | Artefato com o frontend atualizado: 396.135.203 bytes; SHA-256 `D4A1DB29919F597100F5F3F0C7CB0621CC5F562030E77EF8912C3B1B256764C3`; `validate-stage.ps1` passou. |
| Exportação CSV dos relatórios | Corrigido e validado | A falha da exportação deixou de ser descartada silenciosamente: a tela agora registra o erro e exibe feedback ao usuário quando não há servidor ou o download falha. TypeScript, ESLint direcionado e os testes do frontend foram executados após a alteração. |
| Instalador após feedback da exportação CSV | Recompilado e validado | Frontend republicado no stage e NSIS recompilado. Tamanho: 396.135.366 bytes; SHA-256 `4FECBCD4A92877045AA56E63CAE4EA172AC61BCB161B54F965A34BF6F3597D13`; `validate-stage.ps1` passou. |
| Permissões do serviço na primeira inicialização | Corrigido no instalador | A instalação seguinte avançou além do Nebula, mas a migração falhou ao salvar `config/system.xml` com `UnauthorizedAccessException`, pois `NetworkService` não tinha escrita no diretório de dados. O NSIS agora executa `icacls` recursivo antes de iniciar o serviço e aborta com mensagem clara se a ACL não puder ser aplicada. |
| Migrações legadas em instalação nova | Corrigido no backend | `MigrateNetworkConfiguration` e `MigrateEncodingOptions` agora ignoram arquivos ausentes sem registrar erro, tratam XML incompatível como warning recuperável e `MigrateEncodingOptions` usa os campos corretos para `EncoderPreset` e `DeinterlaceMethod`. |
| Splash inicial do instalador | Corrigido e smoke-testado | O bundle antigo travava com `TypeError: Cannot read properties of undefined (reading 'location')` em `AppRouter`, porque imports estáticos podiam construí-lo antes da history do React Router. `AppRouter` agora tolera a criação antecipada e conecta a listener quando `ROUTER_HISTORY_READY` é emitido. O stage atualizado respondeu 200 em Playwright, montou 3 filhos em `#reactRoot`, removeu `.splashLogo` após 5s e não produziu `pageerror`; o único log restante foi um 404 esperado do servidor estático sem backend. |
| Chunks acima de 500 KB | Implementado | O build atual mede o maior chunk JS em aproximadamente 445 KB (`vendor-jellyfin`) e o maior CSS em aproximadamente 258 KB; nenhum JS/CSS de `assets/` ultrapassa 500 KB. As dependências React/Jellyfin/EPUB também foram particionadas sem ciclos. |
| Consolidação global de loading/erro | Parcial implementado | `loading.withLoading` agora equilibra o spinner via `finally`; wizard, catálogo, listagens e recomendações de música/TV, guia de TV, editor de metadados, editores de timers, editores de letras e legendas, uploaders de letras e legendas, favoritos, detalhes de mídia, principais controllers de Live TV, telas de usuário do dashboard, ações de timers, perfil do usuário, configurações da tela inicial, tuner picker, dispositivos e fluxos de criação/upload/download de imagens agora encerram o loading também nas rejeições e oferecem retry onde aplicável. As preferências experimentais de exibição agora aceitam o usuário atual e exibem erro/retry; Networking não esconde mais o erro atrás de loading infinito. Ainda falta completar a matriz por demais telas legadas/dashboard, com erro anunciável, retry e estados vazios distintos. |
| Lista principal de usuários | Corrigido no código/testes | `routes/users/index.tsx` agora diferencia carregamento de falha da API, anuncia o erro com `role=alert` e oferece Retry; typecheck, ESLint direcionado e 192 testes frontend passaram. |
| Smoke Playwright local | Bloqueado por configuração externa | O Vite dev server sobe normalmente após restringir `optimizeDeps.entries` a `index.html`; a suíte wizard não inicia sem `MFLX_ADMIN_USER` e `MFLX_ADMIN_PASSWORD`. O smoke equivalente permanece coberto pelo job `e2e-smoke` do CI. |
| Migração JS para TypeScript | Implementado | `src/index.jsx` foi migrado para `src/index.tsx`; não restam arquivos `.js` ou `.jsx` sob `src`, e o typecheck/build permanecem limpos. |
| Redução de `any` público | Implementado no contrato legado principal | `apiclient.d.ts` agora não contém ocorrências de `any`: parâmetros usam `LegacyRequestOptions`/contratos locais, `getJSON<T>()` é genérico e retornos usam tipos específicos, `unknown` ou `Response`; consumidores de login, recomendações, biblioteca, acesso de usuário e reset de senha foram ajustados e o typecheck permanece limpo. |
| TODOs críticos de playback | Implementado/documentado | O enfileiramento de fotos respeita `options.startIndex`, o dispatcher `stop` não envia mais o segundo argumento obsoleto, a detecção de bitrate foi simplificada com fallback explícito, o skip button é montado no OSD quando disponível, `StartIndex` de episódios/fotos viaja como metadado da tradução sem mutar a entrada, a troca de player preserva o item explícito e a seleção forçada de player local é documentada como requisito para inspeção de fontes. |
| Separação de alterações locais | Pendente de decisão de integração | Classificar arquivos por entrega, criar commits/branches independentes e preservar alterações pré-existentes identificadas pelo proprietário do workspace. |
| Recovery seguro de porta | Corrigido e testado | O recovery não encerra mais qualquer PID encontrado no `netstat`: ele compara o caminho completo do executável do processo conflitante com o executável atual, recusa caminhos desconhecidos ou externos e retorna erro controlado quando a porta permanece ocupada. `PortBindingRecoveryTests` passou 2/2. |
| Instalador após proteção do recovery de porta | Recompilado e validado | Backend republicado, NSIS recompilado e `validate-stage.ps1` aprovado. Artefato: `mulletaflix_12.0.0_windows-x64.exe`, 377.79 MB, SHA-256 `61867BA4A67B23DA2E2B8AF231931231AF34F22D29F88B6307686A1AE97641D5`. |
| Nebula em instalação nova | Corrigido no código | Nebula agora começa desabilitado por padrão; somente uma configuração existente explicitamente habilitada continua ativa. O smoke test usa `/ready`, que valida o servidor/banco sem transformar uma integração opcional não configurada em falha da instalação. A cobertura confirma ausência de tokens/API hash e o novo default desabilitado. |
| Runtime do stage após default seguro do Nebula | Comprovado | O stage iniciou com `--datadir` isolado, concluiu `Startup complete` e respondeu `200 Healthy` em `http://127.0.0.1:18096/ready`; a instância real em 8096 não foi interrompida. O diretório temporário foi removido após o teste. |
| Primeira execução sem configuração Nebula | Comprovado | Um stage foi iniciado sem `config/nebulaftp.xml` pré-existente, concluiu `Startup complete`, registrou `NebulaFTP está desabilitado na configuração` e respondeu `200 Healthy` em `http://127.0.0.1:18097/ready`. O processo foi encerrado e o diretório temporário removido; a instância real em 8096 permaneceu no PID esperado. |
| Isolamento do diretório de dados no smoke test | Corrigido | O instalador agora aceita `/DATA=<caminho>` e o `Test-CleanInstaller.ps1` passa esse argumento ao NSIS; o teste deixou de aceitar `-DataDirectory` sem que o instalador o respeitasse. Parser PowerShell passou. |
| Parada segura de processos no upgrade/desinstalação | Corrigido | Removido o `TaskKill /IM` global, que podia encerrar processos de outras instalações. O instalador agora filtra por caminho do executável/linha de comando e usa namespaces corretos no desinstalador NSIS. Scripts PowerShell passaram no parser; a compilação NSIS foi validada após corrigir a função `un.`. |
| Espera do estado real do serviço | Corrigido | Após `sc stop`, o instalador agora aguarda o SCM confirmar `Stopped` por até 30 segundos; timeout aborta o upgrade ou oferece retry na desinstalação, evitando tentar remover um serviço ainda em `STOP_PENDING`. |
| Scripts de parada/espera do instalador | Validado localmente | O script de espera retornou `1` ao detectar o serviço real em execução sem modificá-lo; o filtro de processos retornou `0` sem alvos fora dos diretórios informados. Parser PowerShell e compilação NSIS passaram. |
| Fronteiras das alterações locais | Documentado | `docs/CHANGESET-BOUNDARIES.md` separa backend, frontend, packaging, documentação, skills e arquivos fora das fronteiras; nenhum commit foi criado automaticamente. |
| Ambiente para smoke test elevado | Bloqueado por capacidade do host | O host atual é Windows 10 Pro, mas Windows Sandbox, Hyper-V, VirtualBox, VMware e Docker não estão disponíveis; somente WSL está instalado, sem fornecer um SCM Windows isolado. A instalação real continua preservada e não foi interrompida para simular uma VM. |
| Empacotador legado | Isolado/documentado | A cópia `mulletaflix-server-windows-mulletaflix-installer-branding` contém scripts históricos e não participa do build atual; o README agora direciona para `MulletaFlix-packaging-master`, evitando gerar releases com o fluxo antigo. |
| Instalador final com frontend atualizado | Recompilado e validado | Frontend republicado no stage após as últimas correções, tray compilado sem warnings/erros, NSIS recompilado e `validate-stage.ps1` aprovado. A instância real permaneceu ativa. Artefato: `mulletaflix_12.0.0_windows-x64.exe`, 396.140.350 bytes, SHA-256 `AE799C4D4C7A53A40A1FE82C509A6F45A1EBFB5B2DF5AD1BDC17FDC4392CB6DC`. |
| Correção do wizard travado em tela preta | Reproduzido, corrigido e recompilado | O teste Playwright reproduziu a ausência de `#wizardStartPage` no servidor instalado. `ConnectionRequired` agora monta o `Outlet` assim que o cliente público está disponível; TypeScript, integridade do stage e NSIS passaram. Artefato: `mulletaflix_12.0.0_windows-x64.exe`, 396.140.968 bytes, SHA-256 `55B750245E00561736A5618FD451C863DAF8CA8029D22F1313932ED62C60411F`. |
| Correção final do loading do wizard | Recompilado e validado | O cliente agora é registrado antes da segunda consulta de informações públicas, evitando bloqueio quando o servidor ainda está concluindo o boot. TypeScript e `validate-stage.ps1` passaram. Artefato: `mulletaflix_12.0.0_windows-x64.exe`, 396.140.397 bytes, SHA-256 `001DAA78DA8FF9FE0E2A95DCDD90C710B8D88AA2FD82D7257C0B4E0B88037F00`. |
| Script NSIS efetivamente compilado | Recompilado e validado | O build usa `MulletaFlix-ux-custom/nsis/mulletaflix.nsi`, cujo fluxo de upgrade já consulta/paralisa/remove pelo SCM (`sc.exe`) e não executa o `Uninstall.exe` legado. Artefato: `mulletaflix_12.0.0_windows-x64.exe`, 396.140.397 bytes, SHA-256 `15AC56952808D3A3261307133B616460DC5E13446FA0BDDA7918873E6869A4EE`; `validate-stage.ps1` passou. |
| ACL HTTP do Nebula | Corrigido e recompilado | A reserva HTTP.sys de `http://+:2123/` deixou de conceder acesso a todos (`WD`) e agora permite somente NetworkService, LocalSystem e LocalService. O smoke test valida a presença desses SIDs e rejeita ACL ampla. Artefato: `mulletaflix_12.0.0_windows-x64.exe`, 396.140.406 bytes, SHA-256 `1E4CA089A7C0451597B24A1F16BE9F7F94A8883E2A5E121E3B746790D427FA96`; `validate-stage.ps1` e o parser PowerShell passaram. |
| Bundle final do wizard | Recompilado e validado | Após a limpeza do lint focado em `ConnectionRequired`, o stage passou a usar `assets/index-BCekr36A.js`. Artefato: `mulletaflix_12.0.0_windows-x64.exe`, 396.140.384 bytes, SHA-256 `839F055F4780DC048A6F100770891D98C1DF5974B60DCBDBAACE02BFC3E1F900`; lint focado, TypeScript e `validate-stage.ps1` passaram. |
| Integridade dos pré-requisitos | Corrigido e recompilado | Antes de executar os downloads de Python e WinFsp, os scripts agora exigem assinatura Authenticode válida; para Python, o certificado também deve pertencer à Python Software Foundation. Os guards foram confirmados no stage. Artefato: `mulletaflix_12.0.0_windows-x64.exe`, 396.140.681 bytes, SHA-256 `A51FFA23FCE4CF69DBDE568B00447AE5C4B379B6C4970F394B336C3F1CB43A4E`; `validate-stage.ps1` passou. |
| MariaDB embutido exposto à rede | Corrigido e recompilado | O banco interno, que usa credenciais locais simples, agora inicia com `--bind-address=127.0.0.1`; o NSIS também remove a regra ampla `MulletaFlix MariaDB` de instalações anteriores e o smoke test rejeita sua presença. Artefato: `mulletaflix_12.0.0_windows-x64.exe`, 396.140.690 bytes, SHA-256 `860167A7AD6F85ED85C1741B1D656A69DA5B7A82F2AF1991D950F5F15CFA5E7C`; `dotnet build` e `validate-stage.ps1` passaram. |
| Upgrade básico preservava servidor antigo | Corrigido e recompilado | A pré-checagem abortava o upgrade quando encontrava `MulletaFlix.exe`, antes de alcançar o encerramento seguro por diretórios de instalação/dados. Ela foi removida: o upgrade agora encerra somente os processos pertencentes à instalação em atualização e substitui o bundle web antigo. Artefato: `mulletaflix_12.0.0_windows-x64.exe`, 396.137.487 bytes, SHA-256 `17026CD8F38311FDD033F5C7B6B5B89E2114A74E34DBA3317F2809E7170B9505`; `validate-stage.ps1` passou. |
| Nebula bloqueava caminhos personalizados | Corrigido e recompilado | O helper de encerramento deixou de assumir `Program Files`; ele recebe o diretório de instalação e finaliza somente processos cujo executável pertence ao respectivo `nebula`. A rotina também passou a ser chamada na desinstalação. Artefato: `mulletaflix_12.0.0_windows-x64.exe`, 396.137.856 bytes, SHA-256 `225B4162764F6D8E549DCF0F9A5121F378AA68E723D026452620D0AD9A94882B`; `validate-stage.ps1` passou. |
| Download mutável do rclone | Corrigido e recompilado | O bootstrap não aceita mais `rclone-current-windows-amd64.zip`. Ele baixa o release oficial fixado `v1.75.1` e exige SHA-256 `200EB602C126D82AA38B51E0F6B9AE837473FF99B51278D3F6F837574C494D6E` antes de extrair ou executar o binário. Artefato: `mulletaflix_12.0.0_windows-x64.exe`, 396.138.041 bytes, SHA-256 `E73255D5F5496A6D9C8A97FC2554F707F7EC933398A95D79CA0BD4201BDAC701`; `validate-stage.ps1` passou. |
| MongoDB exposto e MSI sem verificação | Corrigido e recompilado | O instalador passou a validar a assinatura Authenticode do MSI do MongoDB antes de executá-lo. As duas criações da regra `MulletaFlix MongoDB` foram removidas, pois o Nebula usa `mongodb://localhost:27017`; o smoke test rejeita uma regra de entrada residual. Artefato: `mulletaflix_12.0.0_windows-x64.exe`, 396.138.017 bytes, SHA-256 `0D84128610BDEE09E8F7A0F8B15985E9BE604C2C7635C8B88F09394473BC5303`; `validate-stage.ps1` e parser do smoke test passaram. |
| Warnings acionáveis do frontend | Reduzidos e validados | `FileReader` deixou de usar constantes depreciadas de `DOMException`, os `FIXME` de opções legadas foram convertidos em notas de compatibilidade, o harness Cucumber passou a ter sua convenção CommonJS/DSL documentada no escopo correto e as expectativas numéricas de layout usam tolerância de precisão alta. O gate incremental atual verifica 253 arquivos, com 0 erros e 51 warnings não bloqueantes; build TypeScript e 196 testes passaram. O lint global permanece informativo por conter dívida legada, principalmente `no-explicit-any`. |
| Dependências backend | Verificado | `dotnet list Jellyfin.Server/Jellyfin.Server.csproj package --vulnerable --include-transitive` não encontrou pacotes vulneráveis nas fontes NuGet atuais. |
| Tipagem de elementos de UI | Corrigido e validado | Estilos de legenda usam `setProperty`, o protótipo de radio tem ciclo de vida tipado e o slider de tabs usa `HTMLElement` diretamente; três casts `any` foram removidos. ESLint e typecheck passaram. Os cinco aliases `this` restantes em `emby-tabs` são callbacks do Web Component legado. |
| Tipagem do scroller React | Corrigido e validado | `emby-scroller/Scroller.tsx` usa os parâmetros do construtor legado diretamente, removendo um cast `any` sem alterar as opções de rolagem. ESLint e typecheck passaram. |
| Protótipos de elementos customizados | Corrigido e validado | `emby-checkbox.ts` e `emby-progressbar.ts` passaram a declarar os callbacks de ciclo de vida no próprio tipo do protótipo, removendo quatro casts `any`. ESLint e typecheck passaram; os cinco avisos `webkitAnimation*` permanecem por compatibilidade com TVs antigas. |
| Tipagem das integrações de reprodução | Corrigido e validado | `themeMediaPlayer.ts` e `playAccessValidation/plugin.ts` removeram dois casts `any`, validam usuário ausente antes de consultar mídia temática e preservam a restrição de reprodução quando a política não está explicitamente habilitada. ESLint e typecheck passaram. |
| Cancelamento do Book Player | Corrigido e validado | O carregamento EPUB agora interrompe imediatamente após cancelamento e rejeita com erro contextual; falhas de renderização também propagam erro explícito. ESLint, typecheck e 192 testes frontend passaram. |
| Atualização do botão de gravação | Corrigido e validado | O construtor do `RecordingButton` agora passa `serverId` e `itemId` na ordem correta ao atualizar um item; antes os argumentos eram invertidos. O cliente/API foi tipado, falhas de refresh são tratadas e ESLint/typecheck passaram. Não existe teste unitário específico desse componente no repositório. |
| Tipagem de restauração do AutoCast | Corrigido e validado | `autocast.ts` deixou de tipar alvos de reprodução como `any[]`; o tipo agora é derivado de `playbackManager.getTargets()`, incluindo o callback de seleção. ESLint e typecheck passaram. |
| Espelhamento de conteúdo | Corrigido e validado | `displayMirrorManager.ts` removeu um cast `any` desnecessário na ponte para o SDK, mantendo o comportamento de espelhamento e a compatibilidade com o cliente legado. ESLint e typecheck passaram. |
| Tipagem da fila de playback | Corrigido e validado | `controllers/playback/queue/index.ts` passou a inferir o tipo do player a partir do `playbackManager`, removendo dois `any` explícitos e uma variável morta no release. ESLint e typecheck passaram. |
| Gerenciador de screensaver | Corrigido e validado | `screensavermanager.ts` removeu seis usos de `any`, tipou o singleton e o plugin, e ignora payloads inválidos de `playbackstop` em vez de lançar exceção durante eventos externos. ESLint, typecheck e busca de `any` no arquivo passaram. |
| Tipagem e montagem de playlists | Corrigido e validado | `playlistViewer.ts` removeu 14 usos de `any`, tipou o cliente API, resposta de itens e container de drag-and-drop, e evita dereference quando o container ainda não foi montado. ESLint, typecheck e busca de `any` no arquivo passaram. |
| Notificações WebSocket do servidor | Corrigido e validado | `serverNotifications.ts` removeu 21 usos de `any`, tipou comandos de reprodução/estado e o cliente API, e passou a tratar callbacks externos como payloads desconhecidos antes do uso. ESLint, typecheck e busca de `any` no arquivo passaram. |
| Tipagem do carregamento por nome | Corrigido e validado | `itemsByName.ts` substituiu oito usos de `any` por contratos de consulta e `BaseItemDtoQueryResult`, trata `TotalRecordCount` ausente com segurança e mantém os objetos compatíveis com os builders de lista/cartões. ESLint, typecheck e busca de `any` no fluxo passaram. |
| Carregamento de conteúdo de servidor | Corrigido e validado | `ServerContentPage` deixou de depender de casts `any`, valida a existência do cliente API antes da requisição e usa o contrato tipado de `getUrl`/`get`; a compatibilidade do cast legado do SyncPlay foi explicitada. Typecheck e ESLint passaram, com apenas um aviso de aninhamento de funções. |
| Listener do AlphaPicker | Corrigido e validado | O callback usado por `removeEventListener` agora é a mesma referência registrada por `addEventListener`; antes, um novo `bind` impedia a remoção e acumulava listeners a cada reativação. ESLint direcionado e typecheck passaram. A busca por `removeEventListener(...bind(...))` não encontrou outros casos. |
| Colisão de porta durante startup | Diagnóstico confirmado | O log de 2026-09-12 registra uma tentativa secundária de bind em `0.0.0.0:8096` enquanto a instância principal já ocupava a porta. A tentativa falhou com `AddressInUseException`; o processo principal permaneceu saudável, `/health` e `/ready` responderam 200, e o upload Nebula seguinte foi concluído. |
| Loading infinito do wizard | Corrigido e validado | A causa era o uso de rotas `lazy` de data-router dentro de `useRoutes`, deixando o `Outlet` sem página renderizável. As rotas legadas agora usam `element: <ViewManagerPage />`; os testes Playwright de abertura e conclusão do wizard passaram (2/2). Instalador: 399.531.261 bytes; SHA-256 `AE2A4D1C5E218C42A45329E5D91AC67B14A6DE4D7AE3239D06AA219E5EAF905B`. |
| Plugins externos incompatíveis no primeiro arranque | Corrigido | O bootstrap automático foi desativado para os pacotes `Merge Versions` e `Theme Songs`, que geravam `MissingMethodException` contra a API atual. A instalação manual continua possível após validação de ABI; teste de catálogo garante que o bootstrap não instala plugins de terceiros automaticamente. |
| Smoke do instalador após proteção de plugins | Comprovado | O stage limpo passou os 2 testes do wizard e seu log não registrou `Merge Versions`, `Theme Songs`, `MissingMethodException` ou falha de atualização de plugins. Artefato final: 399.531.141 bytes; SHA-256 `65DA3C8BA86E273B24E543CB20C19CC830C7F10F820867E6A18ACABE59ADA0BB`. |
| Smoke test sem isolamento suficiente | Corrigido no harness | `Test-CleanInstaller.ps1` agora recusa chaves de registro MulletaFlix existentes e portas 8096/3306 ocupadas antes de executar o instalador. O instalador usado pelo builder reconhece `/TESTMODE` e `/DATA=`, evitando upgrade acidental da instalação real. O teste final em VM limpa ainda é necessário para validar o fluxo completo. |
| MariaDB em runtime instalado | Confirmado após correção | A instância local registrou `MariaDB is accepting SQL connections after 3826ms` em 2026-09-12 13:12:24 e `http://127.0.0.1:8096/ready` respondeu HTTP 200. |
| Admissão concorrente Supabase/Nebula | Parcialmente validada; integração C#/Python pendente | NebulaPython 3.10 passou 592/592. Três testes C# focados compilaram, mas foram ignorados sem Mongo isolado em `127.0.0.1:27099`; nenhum acesso ao banco de produção foi feito. A fonte coordena backup e uploads por leases/heartbeat no Mongo, mas o log de 16–17/10 não contém proprietário/expiração e não prova lease órfã. End-to-end C#/Python e transferência real continuam pendentes. |
| Reuso/promoção do runtime Nebula | Corrigido na fonte; runtime real pendente | `StartEnvioAsync` agora toma decisão sob `_envioLock` a partir do host/processo vivo, recuperando `_isEnvioRunning` quando reutiliza um worker. Testes Release de startup, hosted service e Supabase: 95/95. Log histórico mostra modo stream-only e WinError 10048 em 2121, mas não contém readiness/scan/transferência STRM. Sem alteração de produção, instalação ou release; listener e smoke test real ainda precisam de janela segura. |
| Imagens dos providers AudioDB/MusicBrainz | Corrigido e testado | Quatro `GetImageResponse` que lançavam `NotImplementedException` agora usam `IHttpClientFactory`/`NamedClient.Default`; teste focalizado passou 4/4 e a suíte `Jellyfin.Providers.Tests` passou 346/346. O instalador foi republicado com essa correção: 396.139.539 bytes, SHA-256 `532876335B3003CD43AB0CA2F1DC43E47DB4E917013A0CB4A945152697BF5504`. |
| Tela preta após concluir o wizard | Corrigido e recompilado | A delegação dinâmica do roteador raiz usava `path: '*'`, consumindo a URL antes da árvore `useRoutes` de dashboard/home; passou a usar `path: '/*'`. O bundle final referencia `index-CF-E2uQq.js`, o stage foi validado e o instalador final tem 396.140.704 bytes, SHA-256 `9DC1582F496E022201DEE8DC5E103A36A8CD1AD560DBE08D5B1BF4AC6CF32906`. |
| Reinício após mutex MariaDB abandonado | Corrigido e recompilado | `AcquireStartupMutex` agora trata `AbandonedMutexException` como posse transferida pelo sistema operacional, inclusive no fallback sem namespace global. O stage iniciou depois de um mutex abandonado sem repetir a exceção; `dotnet build` passou e o instalador contém a DLL corrigida. |
| Encerramento do watcher Nebula com cancelamento | Corrigido e testado | `NebulaStagingWatcher.StopAsync` agora trata o cancelamento normal dos workers ao aguardar `Task.WhenAll`, evitando que `DisposeAsync` propague `TaskCanceledException`. A suíte de implementação passou 765 testes, com 38 ignorados. |
| Recuperação repetitiva da unidade N: | Corrigido no watchdog | O watchdog não agenda mais tentativas concorrentes a cada 30 segundos. Após falhas, aplica backoff progressivo até 10 minutos e continua tentando; após sucesso, o intervalo é resetado. |
| Artefato final após correção do watcher | Recompilado e validado | Instalador `mulletaflix_12.0.0_windows-x64.exe` gerado com 396.141.177 bytes e SHA-256 `8ECBE5984A3AB0777CB05C139E2580955043554856442C6D2E4E3FB6A7332C3E`; `validate-stage.ps1` passou. |
| HTTP do Nebula em instalação básica | Corrigido no instalador | Instalações sem serviço agora reservam apenas `127.0.0.1:2123` e `localhost:2123` para o usuário interativo atual; instalações como serviço continuam usando a ACL wildcard restrita às três contas de serviço. |
| Artefato final após correção da ACL HTTP básica | Recompilado e validado | Instalador `mulletaflix_12.0.0_windows-x64.exe` gerado com 396.141.288 bytes e SHA-256 `C4A6F3EEE8279F56DED1D39F4EBA49631DF291BFEBFF77AEB96FE02BA059E2C8`; `validate-stage.ps1` passou. |
| Artefato final após limpeza das ACLs loopback | Recompilado e validado | Instalador `mulletaflix_12.0.0_windows-x64.exe` gerado com 396.141.327 bytes e SHA-256 `6890E7C0198FAC9BC9E6969E04C8E86FC5C38A3404C917A10D02A2C1B99A8640`; `validate-stage.ps1` e parser do smoke test passaram. |
| Limpeza do smoke test após falha do instalador | Corrigido no harness | A execução do instalador passou a ocorrer dentro do `try/finally`; se a instalação falhar depois de criar `Uninstall.exe`, o smoke test ainda executa a desinstalação recuperável. Parser PowerShell aprovado. |

## Gates já comprovados

O build de produção atual foi revalidado com maior chunk JS de aproximadamente 445 KB (`vendor-jellyfin`) e maior CSS de aproximadamente 258 KB. A separação segura de React, Jellyfin, EPUB, Router, DOMPurify, Axios, React Query e date-fns, o lazy loading de React Query Devtools, a árvore dinâmica de rotas e o particionamento de fontes CJK mantêm todos os JS/CSS abaixo de 500 KB sem ciclos.

- Frontend: `npm run build:check`, `npm run lint:changed` e `npm run test -- --run`.
- Frontend: suíte atual com 21 arquivos e 196 testes aprovados.
- Packaging: `scripts/validate-stage.ps1` aprovado no stage conhecido.
- Backend: publicação Release concluída sem erros; `Jellyfin.Server.Tests` aprovou 16 testes, a suíte de integração aprovou 111/114 (3 ignorados) e a suíte Nebula focada permanece registrada com 149 testes aprovados.
- Integridade: `git diff --check` aprovado.

### Auditoria ampla das suítes locais e reanálise do log Nebula — 2026-10-17 21:34 (-03)

- Frontend web: suíte completa com concorrência controlada (`--maxWorkers=4`) passou 418/418 testes em 75 arquivos. O teste CLS que falhava duplicava `entry1` entre lotes no mock; o fixture foi alinhado ao contrato de entradas incrementais do `PerformanceObserver`. `npm run build:check` passou. As 7 falhas de timeout da execução anterior sob 75 workers não se reproduziram.
- Python Nebula: `pytest tests -q` passou 591/591 (Python 3.10). .NET: 717/717 em `Jellyfin.Api.Tests`, 790/790 Providers, 73 aprovados/1 ignorado em Server e 3 aprovados/140 ignorados em Server Integration; testes Nebula no projeto Implementations passaram 677/677, com 24 ignorados. A execução irrestrita da solução não terminou: o testhost de Implementations foi encerrado depois de 465 aprovados/23 ignorados (488 descobertos), sem falha de asserção reportada; não contar a solução completa como aprovada. `BrandingControllerPrivacyTests` passou 2/2 após o fixture receber `DefaultHttpContext`.
- O log mais recente confirma WinError 10048 em `127.0.0.1:2121` e helper concorrente mantendo o lock de montagem N:. Isso é evidência de outro listener/helper ativo, não identifica seu proprietário nem prova início de upload/download. Nenhum processo, serviço, mount ou configuração de produção foi alterado.
- O portal mirror passou 56/56 testes e o checkout publicável 70/70. Evento publicado no Git do portal em `372b0038b95d985108a3276dd12bd22569b50d23`; Vercel reportou deployment Production `READY` (`dpl_3U4fWS1r6YjLuCtcJDiXzKRXaHse`) e o endpoint público respondeu HTTP 200 contendo o evento desta rodada.
- Homologação formal e T0.3 permanecem parciais; smoke test de transferência, Mongo/Supabase/Telegram reais, CI Windows/Linux e instalação limpa continuam pendentes. Sem release do servidor nesta etapa. Mapa técnico conferido: nenhuma mudança de fluxo, módulo, API ou dependência de runtime nesta sessão. Registro: [[Sessões/2026-10-17-MulletaFlix-auditoria-suites-e-log-nebula]].

### Gate de release com Mongo descartável — 2026-10-18 08:54 (-03)

- `.github/workflows/release.yml` agora inicia MongoDB 7 como serviço efêmero na porta isolada 27099, define `MULLETAFLIX_TEST_MONGODB_CONNECTION_STRING` e executa o validador antes de `build-linux`; `build-and-release` depende de `build-linux`, bloqueando publicação se qualquer gate falhar.
- Validação local: YAML parseado e grafo dos jobs verificado; `dotnet test MulletaFlix.sln -c Release --filter FullyQualifiedName!~Integration` terminou com exit 0, com os testes `RequiresMongo` ainda ignorados localmente (não havia serviço Mongo de teste). NebulaPython 592/592; `npm run build:check` passou; frontend 418/418 em 75 arquivos; portal independente 87/87; `git diff --check` aprovado.
- Teste C# focal `EnvioStartupException_DoesNotPreventDownloaderFromStarting` reexecutado em Release: 1/1. Ele valida a chamada do Downloader sob exceção simulada de Envio, não a criação de fila nem a transferência real.
- O workflow com Mongo ainda não foi executado no GitHub Actions. Não houve teste de transferência real, instalação/restart, alteração de produção nem publicação de release do servidor. O defeito de início em produção permanece sem comprovação de correção.
- Mapa técnico conferido: mudança somente na orquestração de CI/release, sem alteração de módulos, classes, APIs, dependências de runtime ou fluxo de produção. Registro: `2026-10-18-MulletaFlix-release-mongo-test-gate.md`.
# Revalidação Providers e atualização não detectada — 2026-10-19 04:22 (-03)

- A correção de retry HTTP de imagens passou em `MetadataServiceTests` Release: 44 aprovados. A suíte inteira `Jellyfin.Providers.Tests` terminou com 801/802; a única falha foi a integração real `DramaFindsLiveIntegrationTests.SearchAndDetail_WorkAgainstTheRealApi` (assertiva contra retorno ao vivo), fora do caminho de imagens. A suíte global não é considerada totalmente verde.
- O atualizador está implementado em `Jellyfin.Api/Controllers/UpdateInfoController.cs` e, sem manifesto alternativo configurado, consulta a API `/repos/raphaelpera85/mulletaflix-completo/releases`. GET oficial da API de Releases por tag `v12.1.24` retornou HTTP 404 `Not Found`, enquanto a branch/tag existem no Git. A captura do painel confirma atual/disponível `12.1.21`. Portanto branch/tag sem objeto Release/asset publicado não torna 12.1.24 disponível ao atualizador.
- Nenhuma Release binária foi publicada, nem atualização instalada em produção. A homologação permanece `in_progress`; o workflow de release anterior falhou sem executar steps e seu retry via integração disponível retornou 403.
- A busca de twin retry catches em `HttpRequestException` não encontrou outro loop de retry equivalente; `ItemImageProvider` tem catches independentes sem loop de retry.

# Revalidação ampla das suítes do servidor — 2026-10-18 11:26 (-03)

- Testes Release: `Jellyfin.Server.Implementations.Tests` 1.498 aprovados, 63 ignorados, 0 falhas; `Jellyfin.Api.Tests` 730/730; `Jellyfin.Providers.Tests` 790/790. NebulaPython 3.10 592/592; `Assert-StageIntegrity.Tests.ps1` aprovado; homologação portal 103/103.
- Os casos ignorados não foram tratados como aprovados. Integração Mongo/Supabase isolada não executada porque `127.0.0.1:27099` não estava disponível; nenhum banco de produção, worker, instalação ou transferência foi usado. API 8096 permaneceu indisponível na evidência operacional mais recente; listeners existentes foram preservados.
- Homologação publicada no Git do portal, commit final `94f43bd6b14041279e2eb34bbb72bcb3c442fce9`; Vercel Production `READY` para o mesmo SHA. GET público de `/homologacao-status.json` HTTP 200 confirmou `generatedAt=2026-10-18T11:29:00-03:00`, evento `server-nebula-startup-log-analysis-2026-10-18-1129` como `in_progress` e 103/103 testes do portal.
- Conclusão: suites locais passaram, mas gates de CI remoto, Mongo/Supabase isolados e primeiro download real seguem abertos; nenhuma release de servidor criada.

## Análise do anexo de startup Nebula — 2026-10-18 11:29 (-03)

- Anexo tem 516 linhas; backup inicial completou em 13,5 s (255 arquivos, 7 usuários FTP e 28 tokens; usuários do app não incluídos). Em seguida houve 248 adiamentos automáticos por upload ativo, apesar do modo somente streaming e workers desativados. O log não informa o ID/expiração/dono de lease. Mensagem de adiamento não está na fonte atual.
- Duas colisões de bind em 2121 e 14 mensagens de lock do mount já ocupado; nenhum `StartDownloader`, readiness, scan STRM ou transferência. Indica runtime antigo/diferente e não prova causa da lease. Não encerramos processos nem alteramos produção.
- Atualização de homologação publicada no Git do portal; validação após este evento: testes do portal 103/103. Release servidor segue pendente.
- A mesma auditoria concluiu que o job Mongo do CI nomeava três classes, enquanto havia cinco classes marcadas `Category=RequiresMongo`; a seleção foi generalizada e protegida por teste de contrato.

## Cobertura do job Mongo no CI do servidor — 2026-10-18 11:38 (-03)

- O job `nebula-mongo-integration-tests` em `.github/workflows/ci.yml` listava somente três classes; o repositório contém cinco classes/categorias `RequiresMongo`, deixando de fora cenários de backup de tokens e topologia.
- O filtro foi substituído por `Category=RequiresMongo`. Teste de contrato `node --test tools/release/tests/ci-mongo-coverage.test.mjs`: 1/1 aprovado. Execução .NET focal selecionou 24 casos; 24 ficaram ignorados por ausência do Mongo isolado local (`127.0.0.1:27099`), portanto isso confirma seleção, não integração executada. O CI remoto ainda não foi acionado.
- Nenhum banco de produção, serviço, instalação, processo Nebula ou mídia foi acessado/alterado. O workflow permanece local; nenhum push do servidor ou release foi feito. A publicação do portal registra este progresso sem fechar T0.3 ou o gate de release.
- Mapa técnico do servidor conferido: sem alteração de módulos, APIs, classes, dependências ou fluxo de runtime; mudança limitada à seleção de testes no CI.

## Revalidação do Downloader Nebula e suítes do servidor — 2026-10-18 12:00 (-03)

- O anexo histórico de 16–17/10 confirma runtime `Somente Streaming`, colisões de FTP em `127.0.0.1:2121` e repetição de tentativa de mount com lock ocupado. Não registra chamada `StartDownloader`, readiness/scan do worker STRM, item em fila nem transferência. O modo streaming explica fila/workers de upload desativados, não comprova falha do processo separado do Downloader.
- Fonte atual distingue lock ocupado (código 3, sem retry automático) e Downloader STRM (worker separado). Testes Release: solução .NET com filtro `FullyQualifiedName!~Integration` exit 0; Implementations 1.498/63 ignorados/0 falhas; API 730/730; Providers 777/777; Server 73/1 ignorado. NebulaPython completo 592/592. Testes focados mount/Downloader 48/48 C# e 92/92 Python. Integrações Mongo requerem serviço descartável e continuam pendentes.
- Health read-only `127.0.0.1:2123/health` retornou `ready`; API `127.0.0.1:8096` recusou conexão. O primeiro não comprova scan nem download; o segundo impediu consulta da versão instalada. Nenhum processo/serviço/configuração/banco/mídia foi alterado. Sem instalação, smoke test real ou release.
- Mapa técnico revisado e permaneceu igual. Próximo passo: restaurar acesso observável à API e, em janela segura, confirmar versão/script instalado, clicar StartDownloader, verificar readiness, scan, item e transferência com MonitorPaths isolado.

## Revalidação do log e mount Nebula — 2026-10-18 13:06 (-03)

- O anexo é idêntico ao log histórico de 17/10: 54.444 bytes, 516 linhas, SHA-256 `68137C7A9B1846B15486441DC8435AF944874B4FEDB13DAD4EABFEDDD1188079`. Portanto, não acrescenta evidência de start/readiness/scan do Downloader nem de transferência.
- Testes focados da fonte atual: C# `NebulaMountRuntimeHealthTests` + `NebulaDownloaderStartupTests` + `NebulaHostedServiceConfigurationTests` Release 54/54; Python 3.10 `test_mount_drive_n.py` 3/3. `pytest` padrão apontou que Python 3.14 não tem pytest; a execução válida foi repetida com `py -3.10`.
- Snapshot somente leitura: `MulletaFlixServer` ausente, `MulletaFlixNginx` em execução, API 8096 sem listener; Python mantém portas 2121/2123 e `/health` 2123 retorna `ready`. Nenhum processo/serviço, configuração, banco, mídia ou montagem foi alterado.
- Limite: testes não validam produção. O backend continua indisponível e sem autorização atual para start/reparo; smoke test com Downloader e transferência real pendentes. Mapa técnico conferido, sem mudança estrutural.

### Compatibilidade de readiness com runtime STRM legado — 2026-10-18 12:05 (-03)

- Script instalado `C:\Program Files\MulletaFlix\Server\Tools\NebulaPython\tools\strm_downloader.py`: data 08/10/2026, SHA-256 `3D41354345B79EAB19CB7A1FE0C01A02D0579130F18301D156CAF1C3221664C5`; fonte: `557DFF0CD6D5D1C3D1AB5806C9C86DA764690FB9378A02D17697DCBBB8942300`. O runtime antigo não emite readiness Mongo/scan atual, mas emite `Escaneando e priorizando arquivos .strm...` após `refresh_cache(force=True)`. Como o manager prefere o script instalado, há incompatibilidade plausível; o log não demonstra que o botão acionou esse worker.
- RED antes da mudança; após, `Jellyfin.Server.Implementations.Tests` Release: 1.498 aprovados, 63 ignorados, sem falhas; Python Nebula 592/592. Integrações Mongo locais pendentes.
- Nenhuma instalação/reinicialização ou transferência real. API 8096 recusou conexão; health 2123 retornou ready, sem comprovar Downloader. Sem release; homologação de runtime/smoke test permanecem abertos.

### Backend ausente no host durante rechecagem do Downloader — 2026-10-18 12:20 (-03)

- Read-only: `sc.exe query MulletaFlixServer` retornou erro 1060 (serviço não instalado); apenas `MulletaFlixNginx` aparece ativo entre os serviços/processos examinados. Não há listener 8096. O worker Python mantém 2121/2123; `/health` em 2123 responde HTTP 200, sem provar atividade do Downloader.
- O instalador NSIS `MulletaFlix-packaging-master/MulletaFlix-ux-custom/nsis/mulletaflix.nsi` registra `MulletaFlixServer` via NSSM (linha 417) e solicita seu início (linha 487). A ausência está confirmada; motivo (remoção manual, instalação incompleta ou outra causa) permanece desconhecido.
- Nenhuma instalação, start/stop, banco ou mídia foi tocada. API/UI e smoke test não puderam ser usados. A correção de compatibilidade do worker segue na fonte, não instalada. Release pendente.
# Reauditoria Nebula — worker órfão em portas de serviço — 2026-10-18 13:28 (-03)

- Leitura do log anexado: o modo `STREAM_ONLY` desliga feeder, fila e upload workers; posterior tentativa full falha em FTP bind 2121 (WinError 10048).
- Observação host: PID Python 6080 mantém listeners 2121 e 2123, iniciado 16/10 21:16:16; processo pai 19764 já não existe. `MulletaFlixServer` ausente, API 8096 sem listener. Nenhum processo foi encerrado.
- Fonte corrigida com heartbeat autenticado via `NebulaPythonCacheLeaseHost`; worker encerra após três falhas consecutivas do lease. Testes: Implementations 1.499 pass/63 skip; NebulaPython 595/595.
- Limites: processo observado usa runtime antigo, sem watchdog; transferência real, Mongo integration, instalação da candidata, CI remota e release não verificadas. Não inferir que esta fonte já esteja instalada.

## Regressão ampla pós-alterações — 2026-10-18 14:04 (-03)

- `dotnet test MulletaFlix.sln --configuration Release --no-restore --filter "FullyQualifiedName!~Integration"` concluiu com exit 0. Em `MulletaFlix.Server.Implementations.Tests`: 1.499 aprovados, 63 ignorados, 0 falhas, total 1.562. Testes de integração foram excluídos pelo filtro; casos RequiresMongo que aparecem como ignorados não validam integração. Uma repetição `--no-build` foi iniciada para capturar sumários compactos de cada projeto.
- `py -3.10 -m pytest tests -q` em `Tools/NebulaPython`: 598 aprovados, exit 0.
- Esta rodada não alterou código funcional, runtime, serviço, configuração, banco, montagem ou mídia. Não houve clique no Downloader nem transferência real. O resultado comprova regressão automatizada da fonte, não que a função de download inicia na instalação de produção.
- Não criar release com base somente nesses testes: continuam pendentes a execução dos testes Mongo isolados no CI, observabilidade de uma chamada StartDownloader/readiness/scan e smoke test seguro de download. Mapa técnico conferido; nenhuma alteração estrutural foi feita.

## Auditoria do fluxo de imagens — 2026-10-18 14:04 (-03)

- A fonte comprova que múltiplas entradas `RemoteImages` de tipo singular `Primary` não são deduplicadas em `MetadataService.SaveRemoteResultImages`; `ImageSaver` as grava no índice/destino singular 0. Uma entrada posterior pode substituir a capa anterior. Provedores OpenLibrary podem retornar múltiplas capas desse tipo.
- Falhas finais ao salvar imagem de metadata são capturadas como warning, sem incrementar `RefreshResult.Failures`; metadados textuais ainda podem ser mesclados. Isso é compatível com títulos reconhecidos sem poster, mas não confirma causa de produção sem logs/tags/caminhos dos títulos afetados.
- Sem log de produção atual, resposta do endpoint de imagem ou leitura de itens/arquivos reais. Nenhum item ou arquivo foi alterado. Testes focados para imagens duplicadas/falha não existem ainda; propor teste primeiro, depois corrigir.
- Rastreamento e pendências completos: `MulletaFlix-master/docs/image-metadata-flow-audit.md`. Mapa técnico consultado, estrutura sem mudança. Registro: `01 Projetos/MulletaFlix/Sessões/2026-10-18-MulletaFlix-image-metadata-flow-audit.md`.

## Rota alternativa do stream protegida por watchdog — 2026-10-18 13:39 (-03)

- Auditoria da seleção de script encontrou `stream_service.py` como fallback de `StartPythonStreamServiceAsync`; ao contrário de `main.py`, esse worker HTTP aguardava `serve_forever()` sem consultar o lease do supervisor.
- O fallback agora compartilha `_watch_server_owner`, cancela as tasks de serve/heartbeat na finalização e mantém o comportamento legado quando lease não foi configurado.
- `test_main_lifecycle.py` 12/12; NebulaPython 598/598; `NebulaPlaybackCacheTests` Release 59/59. Sem alteração de processo/serviço, instalação ou transferência real. Worker legado 6080 permanece ativo; release depende de smoke test controlado.

## Processo Python sem pai ainda tem sessões abertas — 2026-10-18 13:42 (-03)

- Snapshot do PID 6080: 37 conexões TCP estabelecidas, incluindo cinco sockets para Mongo local, 28 HTTPS remotos e par local. Isso indica possível atividade, mas não identifica reprodução nem Downloader.
- Reclassificar como processo sem pai conhecido com tráfego ativo possível; mantido para não interromper streams/uploads. Nunca concluir que está ocioso apenas por o processo pai não existir.
- Serviço/API continuam ausentes; log de `STREAM_ONLY` desativa workers e bind full de 2121 falha. Sem prova de download real ou release.
- 18/10/2026 13:47 (-03): o anexo repetido (54.444 bytes, 516 linhas; SHA-256 `68137C7A9B1846B15486441DC8435AF944874B4FEDB13DAD4EABFEDDD1188079`) não mostra chamada `StartDownloader`, readiness, scan, fila ou transferência. Interface usa `POST NebulaFtp/Actions/StartDownloader`; hosted service chama o manager independentemente de falha do Envio. Fonte focal: C# 47/47 e Python 3.10 12/12. Isso não comprova runtime nem clique. Nenhuma ação produtiva; release/smoke pendentes.

## GetAvatar — reconciliação após falha de limpeza do perfil — 2026-10-19

- `SetUserAvatarAsync` consulta novamente o usuário depois de exceção em `ClearProfileImageAsync` e recria a relação `ImageInfo` com ID novo somente se o banco confirmar usuário presente sem imagem; usuário ausente ou imagem ainda persistida não geram reinserção.
- Testes focados Release: 17/17. A suíte `Jellyfin.Api.Tests` passou 735/735 na repetição final. Uma execução anterior falhou em um teste não relacionado; o caso isolado passou 1/1. O teste EF real não rodou porque o opt-in de MariaDB descartável não estava configurado.
- Testes e serviço alterados; sem novos módulos, APIs, classes ou dependências. Mapa técnico conferido e permaneceu estruturalmente igual. XML concorrente e relação EF real permanecem pendentes; sem produção, release ou instalação.
# GetAvatar — rollback de seleção e limites de homologação — 2026-10-19

- `SetUserAvatarAsync` passou a capturar bytes dos arquivos de perfil/configuração e mapeamentos; se a gravação XML for parcial e lançar, o arquivo anterior é restaurado por temporário + rename. O perfil anterior usa entidade `ImageInfo` nova somente quando a exclusão anterior completou; falha em limpar perfil não emite atualização potencialmente duplicada. `AssignRandomAvatarAsync` não apaga antecipadamente o mapeamento.
- Verificação: `dotnet test tests/Jellyfin.Api.Tests/Jellyfin.Api.Tests.csproj --configuration Release --no-restore --filter FullyQualifiedName~AvatarControllerUserAvatarAuthorizationTests --verbosity quiet`: 15/15; projeto completo `Jellyfin.Api.Tests` Release: 733/733, 0 ignorados/falhas.
- Revisão independente encontrou riscos não fechados: snapshot/rename pode disputar com outra gravação XML; commit de ClearProfileImageAsync seguido de falha antes do retorno pode deixar estado ambíguo; `IUserManager` mockado não valida a relação EF `ImageInfo` em contexto real. Manter status candidato/in_progress; sem release ou instalação de produção.
## GetAvatar — rota UserAvatar validada por HTTP — 2026-10-19

- Adicionado teste de integração `AvatarControllerUserAvatarAuthorizationTests.UserAvatarRoute_ReturnsImageThroughHttpPipelineWithoutCaching`, usando `TestServer` e a rota HTTP real `/GetAvatar/UserAvatar/{userId}`. A resposta observada foi 200, `image/png`, bytes exatos do fixture e `Cache-Control: no-store`; consulta do usuário verificada uma vez.
- Classe focal GetAvatar Release: 21/21 aprovados. `git diff --check` e `dotnet format whitespace --verify-no-changes` no arquivo de teste passaram. Build reportou warnings de analisadores em outros arquivos de teste preexistentes; nenhuma falha de build ou teste.
- Mapa técnico conferido: teste não alterou módulo, rota, classe de runtime, dependência ou fluxo do servidor; mapa permanece estruturalmente igual. Persistência MariaDB real, instalação/cliente e produção continuam pendentes; nenhuma release foi criada.
- Portal: Node 119/119, JSON válido, `node --check homologacao.js` e `git diff --check` aprovados. Commit `dd57ac8860eeda67e38d2f7564a1403eaf1befa6` enviado a `Mulletaflix-Portal:main`; Vercel Production `READY` (`dpl_4gFB14b72BoY9veuFvgCX3gYWvGf`), associado ao SHA enviado. GET público de `/homologacao-status.json` respondeu HTTP 200 e confirmou `generatedAt=2026-10-19T12:12:54-03:00` e o novo resultado, ainda `in_progress`.

## Regressão ampla da solução .NET — 2026-10-19 12:33 (-03)

- `dotnet test MulletaFlix.sln --configuration Release --no-restore --filter "FullyQualifiedName!~Integration" --verbosity minimal` terminou com exit 0: 4.971 aprovados, 63 ignorados e zero falhas (5.034 descobertos sob o filtro). O filtro exclui casos cujo nome contém `Integration`; os casos `Skip`, incluindo integrações Mongo/MariaDB e requisitos de SO, não foram executados.
- Sumários por projeto: Keyframes 3; Extensions 144; Model 684; Naming 681; Controller 63; HLS 18; LiveTV 75; Networking 124; MediaEncoding 71; XbmcMetadata 39; Common 31; Providers 793; API 739; Server Implementations 1.506. A suíte do portal passou 120/120.
- Nenhum código funcional, serviço, processo, banco, dispositivo, montagem, mídia ou instalação foi alterado nesta rodada. Os testes provam regressão local da fonte apenas; CI remoto, integrações em infraestrutura descartável, runtime/API instalada, smoke test funcional e publicação de Release permanecem pendentes.
- Mapa técnico conferido e mantido: esta rodada só reexecutou testes e atualizou evidências/documentação, sem mudança de módulos, APIs, classes, dependências ou fluxo operacional.

## Revalidação complementar Nebula Python e frontend web — 2026-10-19 12:39 (-03)

- `py -3.10 -m pytest tests -q` em `MulletaFlix-master/Tools/NebulaPython`: 598/598 aprovados.
- `npm test -- --run` em `MulletaFlix-web-master`: 418/418, 75 arquivos. `npm run build:check`, `npm run build:production` e `npm run verify:build` passaram. Verificador aceitou 1.927 arquivos; bundle inicial 294,3 KB gzip, abaixo do limite de 420 KB.
- Build Vite concluiu com avisos de dependências (`use client` ignorado e mistura de imports estáticos/dinâmicos); não houve erro. Mongo descartável em `127.0.0.1:27099` não está acessível; processo `mongod` existente foi preservado, sem conectar à porta de produção.
- Junto ao gate .NET imediatamente anterior (4.971 aprovados, 63 ignorados, 0 falhas com `FullyQualifiedName!~Integration`), as camadas locais executáveis passaram. Os filtros e skips não cobrem integrações. Nenhum serviço, banco, mídia, instalação ou código funcional foi alterado.
- CI remoto, testes Mongo/MariaDB realmente executados, runtime instalado, smoke test e publicação de Release continuam pendentes. Mapa técnico conferido e estruturalmente inalterado.
- Portal de homologação publicado em `Mulletaflix-Portal:main`, commit `e089652d14ff3e06a870fd159bf92c8dbcb7c18c`; suíte Node 122/122. Vercel Production `READY` (`dpl_CkDiFwT3r8MPDj3keE76D9FyQ6js`) aponta para o mesmo SHA e o JSON público respondeu HTTP 200 com o evento desta revalidação.
- Rechecagem da captura do Centro de Atualizações: `UpdateInfoController` lê `https://api.github.com/repos/raphaelpera85/mulletaflix-completo/releases` e ignora tags sem ativo `.zip`; a API pública confirma `/releases/latest`=`v12.1.21` e consulta da tag `v12.1.24` retorna 404. Branch/tag não publicada como GitHub Release não aparece no app. Diagnóstico publicado no portal commit `1c71b63b54336ed332dbf46367f124d4e51b22d7`, Vercel Production `READY` (`dpl_FWZ7MbuVBsk9Xoh4a4kGpMp7Yy9g`); JSON público com cache-buster HTTP 200 confirma `generatedAt=2026-10-19T12:43:05-03:00` e o evento. Sem release criada.
- Gate Mongo descartável `Category=RequiresMongo`: 24/24 aprovados em Release na porta loopback 27099; instância temporária encerrada e listener fechado, sem uso do Mongo produtivo 27017. IntroSkipper/MariaDB isolado: após um RED 38/39, diagnosticado setup incompleto do teste que usava `UsersDbContext` sem inicializar o schema pelo `UserManager`; fixture agora chama `GetFirstUser()` (bootstrap real do servidor) e a suíte passa 39/39. Build focal Release sem erros (44 avisos de análise/compilação). Instância 33099 encerrada; MariaDB produtivo 3306 não tocado. Isso corrige o harness, não altera runtime.
- Homologação atualizada com os resultados, suíte do portal 122/122, commit `42d85f97b0ec5aa44fe9a12e62c90383f8b72663` em `Mulletaflix-Portal:main`; Vercel Production `READY` (`dpl_Hjoq7j2MKhyDKu9BWTcFiUfY2y5r`) aponta ao mesmo SHA. JSON público com cache-buster HTTP 200 contém os gates e mantém estado `in_progress`.

## Fixture HTTP de integração — credenciais MariaDB isoladas — 2026-10-19 13:12 (-03)

- A execução focal do servidor inicialmente falhou com `Access denied for user 'root'@'127.0.0.1' (using password: NO)`: `MulletaFlixApplicationFactory` transferia porta/schema, mas a configuração de runtime também lê `MULLETAFLIX_DB_SERVER`, `MULLETAFLIX_DB_USER` e `MULLETAFLIX_DB_PASSWORD`.
- O fixture agora salva e restaura as variáveis preexistentes e aplica host, porta, schema, usuário e senha da conexão administrativa validada de teste antes de iniciar o host Web. `dotnet build` Release focal passou com 0 avisos/0 erros. `GetDashboardConfigurationPage_GetAvatar_HasDashboardPageWrapper` passou 1/1 contra MariaDB descartável em `127.0.0.1:33099`, mesmo herdando host/usuário/senha deliberadamente inválidos; processo e porta temporários foram encerrados, dados/logs removidos. MariaDB produtivo `3306` não foi acessado.
- Correção restrita ao harness de `tests/Jellyfin.Server.Integration.Tests/JellyfinApplicationFactory.cs`; sem mudança de runtime, módulo, API ou dependência. Mapa técnico conferido e permanece estruturalmente igual.
- Isso valida um endpoint hospedado com a conexão isolada, não a suíte completa `Jellyfin.Server.Integration.Tests`, o runtime instalado, smoke de mídia, CI remoto ou publicação de Release. Esses gates continuam abertos.
- Atualização da homologação publicada em `Mulletaflix-Portal:main`, commit `c9ee47fd04bcef62828a80151c8d939dd460e484`; `git ls-remote` confirma o SHA. JSON público respondeu HTTP 200 com o evento `server-cross-stack-validation-2026-10-19-1239`, mantendo `status=in_progress` (`generatedAt=2026-10-19T13:14:05-03:00`). Isto confirma o conteúdo servido pelo domínio, não estado READY consultado na API Vercel.

## Suíte Server Integration completa com MariaDB descartável — 2026-10-19 13:42 (-03)

- `dotnet test tests/Jellyfin.Server.Integration.Tests/Jellyfin.Server.Integration.Tests.csproj --configuration Release --no-build --no-restore --blame-hang-timeout 2m --logger 'console;verbosity=normal'`: 140 aprovados, 3 ignorados explícitos por flakiness já declarada nos testes, 0 falhas (143 descobertos; 12m24s). Execução contra MariaDB 11.4.4 descartável, loopback `127.0.0.1:33099`, diretório de dados temporário; processo encerrou e portas 33099/33100 foram verificadas fechadas. MariaDB de produção 3306 e Mongo 27017 não foram acessados.
- Primeira tentativa de suíte ficou sem progresso visível e foi cancelada; uma tentativa de inicialização do MariaDB em 33100 falhou por `basedir`/ACL e não executou testes. Rodada final com base explícita passou integralmente. Não inferir que os três skips passaram.
- Diretórios scratch criados nesta sessão permanecem no TEMP local, sem credenciais. Sem alteração de código/runtime do servidor. Mapa técnico conferido e estruturalmente inalterado.
- Portal Node passou 122/122 após atualização do evento; JSON válido, `node --check homologacao.js` e `git diff --check` passaram. Publicado em `Mulletaflix-Portal:main`, commit `3d04613f6b44d5ed4baf0fcb66527433211b7fea`; Vercel Production `READY` (`dpl_3jZwKXwBe5pXHujuNNM2kHHtiQkH`), alias público HTTP 200 com timestamp `2026-10-19T13:42:01-03:00` e evidência da suíte completa. Homologação segue `in_progress`; CI remota, runtime instalado e smoke test de produção ainda faltam. Nenhuma Release criada.

## Reativação dos testes positivos de UserLibrary — 2026-10-19 14:12 (-03)

- Removido skip genérico de `GetItem_UserIdAndItemId_Valid`, `GetIntros_UserIdAndItemId_Valid` e da teoria `LocalTrailersAndSpecialFeatures_UserIdAndItemId_Valid`; `git blame` localizou os skips no commit inicial, sem motivo reproduzível adicional.
- Com MariaDB 11.4.4 descartável em `127.0.0.1:33099`, classe `UserLibraryControllerTests` passou 16/16. A suíte completa `Jellyfin.Server.Integration.Tests` foi recompilada e passou 144/144, 0 skips, 0 falhas, em 17m08s.
- Processo temporário terminou e porta 33099 fechou. MariaDB produtivo continua escutando em 3306 e não foi consultado nem alterado; Mongo de produção também não foi acessado. A pasta de dados descartável `mflx-mariadb-audit-*` permanece no TEMP porque a ferramenta bloqueou `Remove-Item -Recurse`; tentativa única de limpeza foi recusada.
- A alteração muda somente cobertura de testes; mapa técnico conferido e permanece estruturalmente igual. CI remota, runtime instalado, smoke de produção e publicação da Release seguem pendentes.
- Portal revalidado: testes passaram 123/123, JSON e JavaScript válidos, `git diff --check` limpo. Publicado em `Mulletaflix-Portal:main`, commit `15313ec7aa8f0bae066de52de4346abb2435f943`; endpoint público HTTP 200 confirmou o evento e `generatedAt=2026-10-19T14:14:12-03:00`. Status permanece `in_progress`.

## Regressão .NET ampla e aviso de pré-cache — 2026-10-19 14:49 (-03)

- `dotnet test MulletaFlix.sln --configuration Release --no-restore --no-build --filter "FullyQualifiedName!~Integration"` registrou TRX por projeto: 5.044 aprovados, 64 ignorados, 0 falhas em 5.108 testes. Os testes Integration sem correspondência ao filtro não executaram nesta rodada; não contabilizar integração nem produção.
- `Jellyfin.Server.Implementations.Tests` foi reexecutado depois da última edição: 1.506 aprovados, 63 ignorados, 0 falhas (1.569 total). Build Release do projeto com `-warnaserror:CS4014`: 0 erros; oito chamadas intencionais a `StartPrefetch` em testes agora descartam explicitamente a `Task`. O build apresentou 390 avisos de analisador/estilo/documentação XML não relacionados, fora do gate CS4014.
- Nenhum runtime, serviço, banco ou mídia de produção foi acessado ou modificado. MariaDB/Mongo e sistemas operacionais não disponíveis explicam parte dos skips; CI remota, execução Mongo isolada da rodada atual, instalação e smoke produtivo permanecem pendentes.
- Mapa técnico conferido; mudança desta sessão limitada a oito chamadas no arquivo de testes, sem alteração de módulo/API/fluxo runtime. Portal e registro de sessão atualizados com a execução final.
- Portal publicado em `Mulletaflix-Portal:main`, commit `6b8aa07d3cfb046514e41c13e9fcab1e48ab51e0`; `node --test tests/homologacao.test.mjs` passou 124/124. JSON/JS e `git diff --check` válidos; Vercel Production `READY` (`dpl_AAUv7wxbvGewYfA647phGykEubwz`) no SHA acima. Endpoint público HTTP 200 confirmou o evento atualizado em `generatedAt=2026-10-19T14:49:23-03:00`, status `in_progress`.

## Correção da comparação de usernames na collation MariaDB — 2026-10-19

- O teste real anteriormente falhava para `noño`/`nono`: a collation de tabela `utf8mb4_unicode_ci` considera os valores iguais, embora o código normalize com `ToUpperInvariant()` e o contrato aceite codepoints distintos. SQL no MariaDB 11.4.4 confirmou a comparação accent-insensitive na collation legada e distinção em `utf8mb4_bin`.
- `UserManager.EnsureUserSchemaTablesAsync` agora cria `Username` e `NormalizedUsername` com `utf8mb4_bin` e atualiza ambos os campos em schemas existentes somente quando a collation diverge. A validação usa `information_schema`; a alteração é idempotente e preserva índices e registros. Corrigida também a infraestrutura opt-in dos testes de `UserManagerNormalizedUsernameTests` e `BillingDatabaseTests`, agora executados com MariaDB descartável em vez de provider InMemory incompatível.
- `dotnet test tests/Jellyfin.Server.Implementations.Tests/Jellyfin.Server.Implementations.Tests.csproj -c Release --no-restore --filter 'FullyQualifiedName~UserManagerNormalizedUsernameTests|FullyQualifiedName~BillingDatabaseTests'` com `MULLETAFLIX_TEST_MARIADB_CONNECTION_STRING` apontada apenas a `127.0.0.1:33099`: 30 aprovados, 0 ignorados, 0 falhas. O processo e o listener foram encerrados. A pasta de dados temporária ficou em `%TEMP%` porque a política recusou sua remoção; não contém dados produtivos. Porta 3306 e runtime instalado não foram consultados.
- Após a correção, `dotnet test MulletaFlix.sln -c Release --no-restore --filter 'FullyQualifiedName!~Integration' --logger 'trx;LogFileName=server-audit-20261019.trx' --verbosity quiet` terminou com código 0. Os TRX somam 5.044 aprovados, 64 ignorados e 0 falhas em 5.108; 30 testes de MariaDB e 24 de Mongo ficaram ignorados sem fixtures na rodada ampla. Projetos de integração foram excluídos pelo filtro. O foco MariaDB segue validado separadamente 30/30. Release, instalação, CI remota e smoke de produção não foram feitos.
- Portal independente atualizado com esse resultado: commit `8c51d9ac22c426a3a077d1ea436f83a2a7212b32`, testes 127/127 e endpoint público HTTP 200. Homologação global continua `in_progress`. Revisão independente Cavecrew não executada nesta rodada: limite de threads de agentes atingido.
- `git diff --check` não reportou erros de whitespace; foram emitidos apenas avisos de normalização CRLF/LF nos arquivos já modificados. A pasta de dados MariaDB descartável segue em `%TEMP%` após a política recusar a limpeza. Nenhum runtime, serviço, banco ou mídia de produção foi acessado.
# Regressão MariaDB case-sensitive da tabela de usuários — 2026-10-19

- As migrations/EF mapeiam `User` para `Users`; o bootstrap cru substituía isto por `users`, que só funciona como equivalente em sistemas com nomes de tabela case-insensitive. A fonte agora cria, referencia e altera `Users`, nome idêntico ao modelo. Tanto a consulta de collation quanto o teste usam `BINARY TABLE_NAME = BINARY 'Users'` para não misturar uma possível tabela `users` legada. `EnsureSchemaCreated_UsesEfMappedUsersTableWithBinaryUsernameCollations` consulta `information_schema` e valida ambas as collations.
- Evidência de teste: `dotnet test MulletaFlix.sln -c Release --no-restore --filter 'FullyQualifiedName!~Integration' --logger 'trx;LogFileName=server-audit-20261019-post-case-fix.trx' --verbosity quiet` terminou com 5.044 aprovados, 65 `NotExecuted`, 0 falhas (5.109 casos em 17 TRX). O teste novo compilou, mas não executou sem `MULLETAFLIX_TEST_MARIADB_CONNECTION_STRING`; não há MariaDB Linux/WSL nesta máquina. Foco MariaDB anterior de 30/30 foi em MariaDB 11.4.4 no Windows e não prova o comportamento case-sensitive Linux.
- Próximo gate: executar os 31 testes focais de UserManager/Billing em MariaDB Linux com `lower_case_table_names=0`, verificar a tabela exata `Users` e repetir migração de schema existente com/sem collations corretas. Sem drop de tabela legada `users` sem inventário e aprovação. `git diff --check` passou (apenas avisos de normalização CRLF/LF); sem alteração em produção, sem Release.
- Portal de homologação atualizado em `Mulletaflix-Portal:main`, commit `24bd3686bc6ab2ca494c8c1cf88221783f4e931f`; testes Node 127/127, `node --check homologacao.js`, JSON parse e `git diff --check` passaram. `git ls-remote` confirmou o mesmo SHA e GET público com cache-buster retornou HTTP 200, `generatedAt=2026-10-19T15:53:43-03:00`, evento `in_progress`, audit 5.044/5.109, 65 não executados, 0 falhas e evidência do build focal 0 avisos/erros. Confirma conteúdo JSON público, não estado READY consultado diretamente na Vercel.

## Revalidação ampla e publicação do status — 2026-10-19 16:15 (-03)

- `dotnet test MulletaFlix-master/MulletaFlix.sln --configuration Release --no-restore --filter "FullyQualifiedName!~Integration" --verbosity quiet --logger "trx;LogFileName=audit-20261019.trx"`: 17 arquivos TRX, 5.044 Passed, 65 NotExecuted, 0 falhas (5.109). O filtro excluiu integrações; os 65 não executados não são aprovação. `git diff --check` sem erros, somente avisos de normalização CRLF/LF.
- NebulaPython, ambiente virtual temporário Python 3.14.7: 598/598 aprovados; cobertura total 90%. Frontend web: Vitest 418/418 em 75 arquivos; `npm run build:check` passou; `npm run build:production` passou (avisos Vite de dependências/importação dinâmica); `npm run verify:build` aprovou 1.927 arquivos e payload inicial 294,3 KB gzip/420 KB.
- Contratos locais de workflow MariaDB Linux e Mongo passaram 2/2. Isso não executa MariaDB Linux nem Mongo real. MariaDB case-sensitive, CI remota, integração Mongo, instalação/smoke e homologação formal continuam pendentes.
- Portal recebeu a atualização em `Mulletaflix-Portal:main`, commit `3743f2182082f9773fc66dd88cfaef130bdc89fe`; runner Node 127/127, JSON parse, `node --check`, `git diff --check`, SHA remoto confirmados; endpoint público HTTP 200 devolveu os números 5.044/5.109.
- Rechecagem REST: `/releases/latest` segue `v12.1.21`; tag `v12.1.24` existe mas a API de Release continua ausente. Actions run `39212993752` terminou failure sem runner/steps úteis, bloqueada pelo problema de billing reportado pelo GitHub. Nenhuma release, push do servidor ou alteração de produção nesta rodada.
- Mapa técnico do Vault conferido; a rodada foi de revalidação e publicação documental, sem nova alteração de módulos/APIs/classes/dependências/fluxo runtime. Registro: `[[Sessões/2026-10-19-MulletaFlix-audit-rerun-1615]]`.

## Fallback Mongo de mídia concluída — cobertura adicionada — 2026-10-19 17:46 (-03)

- Em `test_feed_ftp_strm.py`, foram adicionados casos para `is_completed_destination` sem índice em cache: correspondência por nome/stem, identidade de filme/episódio, ausência de correspondência, exceção Mongo e fechamento do cliente. A primeira execução apontou somente expectativa incorreta no teste: o contrato normaliza o campo `parent` para minúsculas; corrigida a asserção, sem mudança no código de produção.
- Python 3.10 focal: 73/73; suíte NebulaPython completa: 624/624 em 127,25 s, cobertura total 91% (14.281 statements; 1.330 ausentes), `tools/feed_ftp.py` 78%. A cobertura total inclui módulos de testes; não representa percentual de produção isolado. `MongoClient` foi simulado; nenhum Mongo real, Telegram, serviço instalado ou mídia real foi exercitado.
- Somente cobertura de teste alterada nesta rodada; nenhuma alteração runtime, pacote, release ou produção. Mapa técnico conferido em `01 Projetos/MulletaFlix/Mapa técnico e estrutura do projeto.md` e sem mudança estrutural. Registro da sessão Vault: `[[Sessões/2026-10-19-MulletaFlix-completed-destination-fallback-tests]]`.
- Homologação publicada no portal `Mulletaflix-Portal:main`, commit `eee4c9366f2c492173e6a3cca7afaed8704fa4de`; testes do portal 135/135; Vercel Production `READY` (`dpl_6W7rU4kBqCyjfywB9zE7zUMck2cN`). Endpoint público HTTP 200 confirmou o evento e `generatedAt=2026-10-19T17:46:00-03:00`.

## Fallback de identidade com índice em cache — cobertura ampliada — 2026-10-19 17:55 (-03)

- Acrescentados nove casos em `test_feed_ftp_strm.py`: URI Mongo vazia, índice por nome/stem, episódio reconhecido pelo nome STRM de origem, identidade de filme pelo nome do arquivo, fallback de `Path.resolve`, erro ao analisar URL, exceção inesperada de Mongo e raiz em `mongo_parent_for`.
- Python 3.10 focal: 82/82; suíte NebulaPython: 633/633 em 131,51 s. `tools/feed_ftp.py`: 79% (253/1.192 statements ausentes); total do conjunto 91% (14.334 statements, 1.318 ausentes). Apenas testes foram alterados nesta rodada; não classificar 91% como cobertura isolada da produção.
- Os testes usam doubles; Mongo real, Telegram, runtime instalado e mídia real não foram exercitados. Nenhuma mudança runtime, pacote, release ou produção. Mapa técnico consultado e estruturalmente inalterado. Ver nota Vault `[[Sessões/2026-10-19-MulletaFlix-completed-destination-fallback-edge-tests]]`.
- Portal publicado em `Mulletaflix-Portal:main`, commit `0285f845fbeedb45add9cfe40a69fd8d03282a4e`; testes Node 136/136 e checks JSON/JS/diff passaram. Vercel Production `READY` (`dpl_AaEftYnJ5PgtPANE9ngBWiA1fJNs`); endpoint público HTTP 200 confirmou o evento `server-nebula-completed-destination-fallback-edge-tests-2026-10-19-1755` e `generatedAt=2026-10-19T17:55:00-03:00`.
- Relatório de linhas não lista statements ausentes em `mongo_parent_for` (linhas 1069–1074) nem `is_completed_destination` (1077–1178); ambas tiveram 100% de line coverage. Branch coverage não foi medida.

## Fallback de `MONGO_DATABASE` nos CLIs Nebula — 2026-10-19 18:19 (-03)

- Em `supabase_sync.py` e `strm_downloader.py`, `argparse` definia `--db-name` como `ftp`. Isso fazia `args.db_name or MONGO_DATABASE` sempre escolher `ftp` quando o usuário omitisse a flag, apesar do fallback de ambiente existente. Os dois parsers agora usam `default=None`; `MONGO_DATABASE` passa a valer quando definida, `--db-name` explícito mantém precedência e `ftp` é o fallback final.
- Testes de regressão para backup/restore Supabase e downloader STRM: 58/58 aprovados em Python 3.10.11. Suíte completa NebulaPython com `--cov-branch`: 646/646 em 137,47 s. Cobertura agregada: 88% (14.440 statements, 1.285 ausentes; 2.744 branches, 497 parciais); inclui testes e não é cobertura exclusiva de produção. `tools/strm_downloader.py`: 77%; `tools/supabase_sync.py`: 89%.
- `MongoClient`, consultas/transferências Supabase e serviços externos foram simulados. Nenhum banco, Supabase remoto, Telegram, runtime instalado ou produção foi acessado. Sem CI remota, pacote ou Release. `rg -n -U -P 'parser\.add_argument\(\s*[\x22\x27]--db-name[\x22\x27].{0,160}?default\s*=\s*[\x22\x27]ftp[\x22\x27]' MulletaFlix-master/Tools/NebulaPython` não encontrou outros defaults de parser com o mesmo defeito. O único caminho `args.db_name or os.getenv(...)` restante é o fallback já corrigido.
- Mudança somente nos contratos de CLI e testes dos módulos existentes; sem novo endpoint, classe, dependência ou componente. Mapa técnico do Vault conferido e atualizado com o contrato. Foco: corrigir seleção do banco em backup/restore e downloader; não comprova configuração do serviço instalado.
- Homologação do portal publicada em `Mulletaflix-Portal:main`, commit `886b09fb3964d99123a7512003548e6aab12c018`; testes 138/138, JavaScript/JSON válidos e `git diff --check` limpo. Vercel Production `READY` (`dpl_Bt2es3uxPZKvF9MWtssg8wKCzGQP`) no mesmo SHA. JSON público HTTP 200 confirmou o evento `server-nebula-mongo-database-cli-fallback-2026-10-19-1817` e `generatedAt=2026-10-19T18:19:42-03:00`. Ver [[Sessões/2026-10-19-MulletaFlix-supabase-cli-mongo-database-fallback]].

## Nebula — cobertura de branches de destino concluído — 2026-10-19 18:00 (-03)

- Adicionados três casos em `MulletaFlix-master/Tools/NebulaPython/tests/test_feed_ftp_strm.py`: identidade do episódio encontrada pelo nome do destino, miss no índice sem fallback para Mongo e carga de identidades Mongo sob demanda quando não são fornecidas.
- `py -3.10 -m pytest tests/test_feed_ftp_strm.py -q --cov=tools.feed_ftp --cov-branch --cov-report=term-missing`: **85/85**. No módulo inteiro `tools/feed_ftp.py`, relatório combinado marcou 75%: 1.192 statements (253 ausentes), 492 branches (102 parciais). Este percentual não é exclusivo das funções-alvo nem da produção total.
- Uma primeira tentativa falhou por fixture sem `.find`; fixture corrigida, repetição passou. `MongoClient` foi simulado; sem Mongo real, Telegram, runtime instalado, mídia real ou produção. Suíte completa não foi reexecutada nesta rodada. Somente testes mudaram; sem pacote ou Release.
- Mapa técnico conferido; nenhuma mudança de módulos, interfaces, dependências ou fluxo runtime. Ficha e sessão Vault atualizadas. Homologação publicada no portal e validada publicamente: `Mulletaflix-Portal:main`, commit e deployment registrados na nota de sessão.
- Reexecução completa logo após o focal: `py -3.10 -m pytest tests --cov=. --cov-branch --cov-report=term-missing -q`: **636/636** em 133,42 s. Relatório agregado: 88% (14.357 statements, 1.318 ausentes; 2.744 branches, 497 parciais); inclui código de teste. `tools/feed_ftp.py`: 76% combinado (1.192 statements, 249 ausentes; 492 branches, 101 parciais). Sem evidência de CI remota, Mongo real, Telegram ou transferência em runtime. Portal atualizado com esse resultado; deployment e commit registrados na nota da sessão.
# Regressão combinada Nebula — 2026-10-19 18:32 (-03)

- Reexecutada a suíte NebulaPython no checkout atual: 646/646 aprovados em 119,00 s com branch coverage. Agregado: 88% incluindo testes (14.440 statements, 1.285 ausentes; 2.744 branches, 497 parciais); `tools/strm_downloader.py` 77%, `tools/supabase_sync.py` 89% conforme relatório do runner.
- Executado o filtro `FullyQualifiedName~Nebula` de `Jellyfin.Server.Implementations.Tests` em Release: build terminou, 705 aprovados, 24 ignorados, 0 falhas (729 total). Os 24 casos dependem de MongoDB e foram ignorados sem instância de teste.
- Verificação read-only encontrou `127.0.0.1:27099` fechado e nenhum `mongod`, `mongosh` ou Docker no PATH. Mongo real, runtime instalado, CI remota, mídia, instalação e produção não foram validados.
- Mapa técnico do Vault conferido nas seções de arquitetura do monorepo, Nebula Downloader, linguagens/integrações e entradas de CI. Nenhum módulo, API, classe runtime, dependência ou fluxo foi alterado nesta sessão. Portal publicado em `Mulletaflix-Portal:main`; detalhes e SHA/deployment na nota Vault `[[Sessões/2026-10-19-MulletaFlix-nebula-cross-language-regression-audit]]`. Sem Release de servidor.

## Integrações Mongo Nebula executadas em instância descartável — 2026-10-19 18:40 (-03)

- `dotnet test tests/Jellyfin.Server.Implementations.Tests/Jellyfin.Server.Implementations.Tests.csproj --configuration Release --no-restore --filter Category=RequiresMongo --logger 'console;verbosity=normal'`: **24/24 aprovados**, 0 falhas, em 22,04 s. Inclui concorrência/leases da fila, prioridade persistida, recuperação de playback, restore/backup de tokens com HTTP Supabase simulado e inspeção de topologia.
- A suíte conectou exclusivamente a `mongodb://127.0.0.1:27099`, conforme o guard `NebulaMongoTestConnection`; o banco era uma instância temporária separada, standalone MongoDB 8.3.7, com diretório de dados aleatório. Serviço Mongo existente em 27017 não foi acessado nem parado. Supabase e Telegram foram simulados; não houve runtime instalado, CI remota, mídia ou produção.
- Processo temporário (PID 24264) foi encerrado após validação do executável e ownership da porta; listener 27099 não permaneceu. A política do executor bloqueou remoção recursiva do diretório scratch criado em `%TEMP%`; ele permanece sem processo usando-o. Não alegar cleanup integral dos artefatos temporários.
- O gate local dos 24 casos Mongo passou, mas não comprova equivalência ao MongoDB 7.0 definido pelo CI. CI remota, MariaDB Linux/case-sensitive, runtime instalado, instalação, download/playback real e release continuam pendentes. Nenhum código de produção foi alterado; mapa técnico conferido e estruturalmente inalterado.
- Homologação publicada em `Mulletaflix-Portal:main`, commit `b77574e923bad30ef3e8ca2fcec2b52a9cca53c9`; suíte do portal 139/139, JS/JSON e `git diff --check` passaram. Vercel Production `READY` (`dpl_3VouVUFzFFedGZwemPAfQccrGg6p`) no mesmo SHA; JSON de status e página HTTP 200 confirmam o evento `server-nebula-mongo-integration-tests-2026-10-19-1840`, `generatedAt=2026-10-19T18:40:10-03:00` e 24/24. Registro Vault: `[[Sessões/2026-10-19-MulletaFlix-nebula-mongo-integration-tests-1840]]`.
## Limpeza segura de imagem de perfil — investigação de handle — 2026-10-19 21:11 (-03)

- O helper atual faz containment e verifica reparse points por caminho; os consumidores ainda removem por `File.Delete`/`IFileSystem.DeleteFile`. Isso deixa TOCTOU se um ator com permissão no diretório trocar componentes entre checagem e exclusão.
- Documentação oficial confirma primitivas candidatas: Windows `CreateFileW` com `FILE_FLAG_OPEN_REPARSE_POINT` e exclusão pelo handle via `SetFileInformationByHandle`; Linux `openat`/`O_NOFOLLOW` e `unlinkat` relativos a descritor de diretório. Fontes: Microsoft Learn, [CreateFileW](https://learn.microsoft.com/en-us/windows/win32/api/fileapi/nf-fileapi-createfilew), [SetFileInformationByHandle](https://learn.microsoft.com/en-us/windows/win32/api/fileapi/nf-fileapi-setfileinformationbyhandle); Linux man-pages, [openat(2)](https://man7.org/linux/man-pages/man2/openat.2.html), [unlinkat(2)](https://man7.org/linux/man-pages/man2/unlinkat.2.html).
- Decisão de auditoria: não tratar nova checagem lexical como correção suficiente. O próximo gate exige helper ancorado em handle/descritor, proteção do diretório pai contra substituição por identidade não confiável e teste concorrente Windows/Linux. A política macOS segue sem pesquisa/verificação.
- Nenhuma mudança de runtime, teste ou produção nesta investigação. `Jellyfin.Api.Tests` e foco não foram reexecutados porque não houve alteração de código. Portal de homologação atualizado em `Mulletaflix-Portal:main`, commit `0e9a67a`; teste Node 152/152, `node --check`, parse JSON e `git diff --check` passaram. `git push` confirmou avanço de `fb2a7c9` para `0e9a67a`. Não consultei deployment hospedado. Homologação permanece `in_progress`; nenhuma Release criada.

## Exclusão de imagens de perfil fora da pasta gerenciada — 2026-10-19 21:29 (-03)

- `ImageController.DeleteUserImage` valida o caminho sob a pasta de configuração do usuário; caminho externo retorna HTTP 500 sem remover arquivo ou referência. `AvatarService.RemoveUserAvatarAsync` preserva arquivo externo ao limpar a associação. `CleanOrphanedProfileImages` valida raiz e itens, ignorando reparse points/escapes.
- RED/GREEN observada para os três fluxos, incluindo pasta de usuário symlinkada. Testes focados Release: 30/30; suíte completa `Jellyfin.Api.Tests` Release: 752/752, zero falhas/ignorados.
- Busca encontrou duas rotas irmãs de exclusão além da ação nativa inicial (remoção GetAvatar e limpeza de órfãos); ambas agora guardam containment. `SetUserAvatarAsync` e `PostUserImage` já validavam os arquivos substituídos.
- TOCTOU permanece entre checagem por caminho e delete. Handle/descritor, ACL, teste concorrente, MariaDB integrada, runtime instalado e produção continuam pendentes. Sem release.
- Mapa técnico conferido e permaneceu sem mudança estrutural. Portal `Mulletaflix-Portal:main` publicado no commit `12b80d2adaeb537c8fb2f7a38d59a867f6b52fe9`; teste do portal 153/153, JS/JSON e `git diff --check` passaram; `git ls-remote` confirmou o mesmo SHA e `homologacao-status.json` público HTTP 200 contém o evento. Deployment hospedado não foi consultado.

## Revalidação Release das suítes principais — 2026-10-19 22:46 (-03)

- `dotnet test tests/Jellyfin.Api.Tests/Jellyfin.Api.Tests.csproj --configuration Release --no-restore --verbosity minimal`: 753/753 aprovados, 0 ignorados, 0 falhas.
- `dotnet test tests/Jellyfin.Server.Implementations.Tests/Jellyfin.Server.Implementations.Tests.csproj --configuration Release --no-restore --verbosity minimal`: 1.508 aprovados, 64 ignorados, 0 falhas em 1.572. Os cenários ignorados incluem grupos opt-in que exigem Mongo/MariaDB e casos dependentes de outro OS/ambiente; não contam como cobertura aprovada.
- `dotnet test tests/Jellyfin.Providers.Tests/Jellyfin.Providers.Tests.csproj --configuration Release --no-restore --verbosity minimal`: 806/806 aprovados, 0 ignorados, 0 falhas.
- `Python 3.10 -m pytest -q` em `Tools/NebulaPython`: 646/646 aprovados. O `python` default era 3.14 e não tinha pytest; foi usado o Python 3.10 existente, sem instalar dependências.
- Rodadas separadas, não são o filtro integral da solução. Sem HTTP/MariaDB integrado, Mongo opt-in, CI remota, runtime instalado, smoke de produção ou download real. Nenhuma release criada. Mudanças do checkout do servidor já estavam staged antes da rodada; nenhuma foi editada nesta sessão.
- A timeline independente do portal recebeu o evento `server-main-suite-revalidation-2026-10-19-2246` e teste de contrato; fonte/teste passaram 159/159 e foram enviados em `Mulletaflix-Portal:main`, commit `f2b1f3ff2ac24d69c7f811d68600c7e435935e9f`. O endpoint público ainda servia `generatedAt=22:35:21-03:00` na primeira leitura pós-push, portanto deployment Vercel e atualização live ficaram pendentes de confirmação.

## Gate integral local da solução — 2026-10-19 22:56 (-03)

- `dotnet test MulletaFlix.sln -c Release --no-restore --filter 'FullyQualifiedName!~Integration' --logger 'trx;LogFileName=server-audit-20261019-2247.trx' --verbosity quiet`: exit code 0. Agregação dos 17 TRX: **5.060 aprovados, 65 ignorados, 0 falhas (5.125)**. `Jellyfin.Server.Implementations.Tests`: 1.508 aprovados/64 ignorados; `Jellyfin.Server.Tests`: 73 aprovados/1 ignorado. API: 753 aprovados. No gate da solução filtrado, Providers: 793; a execução focada separada acima passou 806/806. Dois projetos Integration não tiveram testes selecionados pelo filtro.
- NebulaPython em Python 3.10: **646/646**. A suíte completa Nebula foi rodada separadamente do gate .NET.
- Compilação/testes emitiram avisos de documentação XML, StyleCop e analyzers; o comando integral concluiu com sucesso. Ignorados, filtros e avisos não equivalem a aprovação funcional dessas áreas.
- Sem banco real integrado, runner remoto, runtime instalado, instalação limpa, smoke de produção ou download/playback real. Nenhuma release criada. Árvore de trabalho do servidor foi preservada, sem mudanças de código nesta sessão; mapa técnico conferido e estruturalmente inalterado.
- Evento de homologação atualizado no portal em `main` após esta rodada; resultado público/deployment Vercel precisa ser confirmado separadamente. Detalhes em `[[Sessões/2026-10-19-MulletaFlix-regression-suite-revalidation]]`.

## Revalidação integral após alterações atuais — 2026-10-19 23:15 (-03)

- Reexecutado `dotnet test MulletaFlix.sln -c Release --no-restore --filter 'FullyQualifiedName!~Integration' --logger 'console;verbosity=minimal'`: exit code 0; os 17 TRX recentes somam **5.060 aprovados, 65 ignorados, 0 falhas em 5.125**. `Server.Implementations.Tests` 1.508/64 ignorados; `Server.Tests` 73/1 ignorado; `Jellyfin.Api.Tests` 753/753; `Providers.Tests` 793/793 no gate filtrado. Dois projetos Integration selecionaram zero casos.
- Testes focados de containment/autorização/exclusão de imagens de perfil passaram **51/51** Release; fazem parte do resultado 753/753 da API, não são contagem adicional.
- NebulaPython em Python 3.10: `py -3.10 -m pytest -q` passou **646/646 em 45,77 s**. O Python padrão 3.14 não tinha pytest; nenhuma dependência foi instalada.
- O portal foi atualizado em worktree isolada e enviado a `Mulletaflix-Portal:main`, commit `8dfb7e1`; `tests/homologacao.test.mjs` passou 159/159, `node --check homologacao.js`, parse JSON e `git diff --check` passaram. Após a checagem inicial ainda sem deployment, a Vercel concluiu Production `READY` (`dpl_8btbGyqAyBmq71nxHUkwcdTxGsTg`) para o SHA completo `8dfb7e1e25ad7ffad6aec09abbc5726f2ceed9c2`; JSON público HTTP 200 confirmou `generatedAt=2026-10-19T23:15:00-03:00` e 5.060/5.125. Portal hospedado atualizado.
- Não houve mudança de código/arquitetura nem release nesta sessão. Mapa técnico consultado e permaneceu inalterado. Ignorados e projetos Integration sem seleção não equivalem a cobertura integrada. TOCTOU em exclusão de avatar, ACL efetiva, Mongo/MariaDB/HTTP integrado, CI remota, runtime instalado, instalação/smoke e mídia em produção seguem pendentes.

## Revalidação do containment do catálogo de avatares — 2026-10-19 23:47 (-03)

- `AvatarInfo.FileName` podia escapar de `_avatarDirectory`: leitura por `GetAvatarPath` e exclusão por `DeleteAvatar` usavam `Path.Combine` sem containment. A validação existente `FileSystemHelper.IsPathWithinRoot` agora limita ambos ao diretório do catálogo. Também movi a remoção de associações `UserAvatars` para depois da validação e da exclusão do arquivo, para falhas de containment não alterarem estado em memória.
- RED/GREEN: `GetAvatarPath_WhenConfiguredFileNameEscapesAvatarDirectory_ReturnsNull` e `DeleteAvatar_WhenConfiguredFileNameEscapesAvatarDirectory_PreservesOutsideFileAndCatalogEntry` reproduziram primeiro o acesso externo e a remoção indevida da associação; depois passaram 2/2. `Jellyfin.Api.Tests` completa passou 755/755.
- Gate Release: `dotnet test MulletaFlix.sln -c Release --no-restore --filter 'FullyQualifiedName!~Integration' --logger 'trx;LogFileName=avatar-catalog-containment-final.trx' --verbosity quiet`, exit 0; agregação verificada dos 17 TRX: **5.062 aprovados, 65 ignorados, 0 falhas, 5.127 totais**. API 755/755; Providers 793/793; Server.Tests 73/1 ignorado; Server.Implementations 1.508/64 ignorados. Dois projetos Integration não selecionaram casos pelo filtro. NebulaPython `py -3.10 -m pytest tests -q`: **646/646**.
- Twin check: busca global por `Path.Combine(_avatarDirectory, avatar.FileName)` encontrou duas ocorrências, ambas protegidas — `DeleteAvatar` e `GetAvatarPath`; nenhuma ocorrência adicional sem guarda. A reexecução integral também incluiu outros resultados de teste; warnings XML/StyleCop/analyzers apareceram sem falhas.
- Limites: teste focal usa filesystem temporário e serviço/configuração simulados; TOCTOU, ACL real, testes MariaDB/HTTP integrados, Mongo opt-in, CI remota, runtime/instalação, produção e transferência real continuam pendentes. A suíte Python é local. Nenhuma release foi criada. Alterações staged preexistentes preservadas; mapa técnico conferido e estruturalmente inalterado. Portal `Mulletaflix-Portal:main` atualizado no commit `007a6c297b271d281b2657bd5724b4020abf900f`; contrato 160/160, JSON/JS/diff checks passaram. Vercel Production `READY` (`dpl_7pMCXdZdg9battVcYJcefw6vs4gz`) aponta para esse SHA; endpoint público `homologacao-status.json` retornou HTTP 200 com evento e 5.062/5.127. Sessão: `[[Sessões/2026-10-19-MulletaFlix-avatar-catalog-containment]]`.

## Regressão de symlink no arquivo final do catálogo — 2026-10-19 23:58 (-03)

- A implementação existente de `FileSystemHelper.IsPathWithinRoot` já recusava componentes reparse em todo o caminho; o teste anterior cobria symlink no diretório pai, não o arquivo final. Acrescentei dois testes de serviço para alvo symlink externo em `GetAvatarPath` e `DeleteAvatar`. Ambos executaram sem skip e passaram; exclusão preservou link, alvo externo, catálogo e associação.
- Revalidação integral Release, com filtro `FullyQualifiedName!~Integration`: 17 TRX, **5.064 aprovados, 65 ignorados, 0 falhas (5.129)**; API 757/757, Providers 793/793, Server.Tests 73/1 ignorado e Server.Implementations 1.508/64 ignorados. Dois projetos Integration selecionaram zero testes. Os resultados Python 646/646 do turno anterior permanecem aplicáveis: código Python não mudou nesta sessão.
- Portal `Mulletaflix-Portal:main` atualizado em commit `007a6c297b271d281b2657bd5724b4020abf900f`; testes 160/160 e validações JS/JSON/diff passaram. Vercel Production `READY` em deployment `dpl_7pMCXdZdg9battVcYJcefw6vs4gz`; endpoint público HTTP 200 confirmou 5.064/5.129 e evento. Esta rodada portal subsequente será registrada após seu push/deploy.
- Nenhum código runtime mudou nesta rodada; nenhum release criado. Mapa técnico consultado, sem mudança estrutural. TOCTOU concorrente, ACL, integrações HTTP/MariaDB/Mongo, CI remota, runtime e produção continuam pendentes. Testes focal e suíte usam filesystem e serviço/configuração simulados; não equivalem a homologação de produção.
- Portal `Mulletaflix-Portal:main` recebeu o status atualizado no commit `5be0df83aa855a5d428ed07224634f8a41700feb`; contrato portal 160/160, `node --check homologacao.js`, JSON e `git diff --check` passaram. Vercel Production ficou `READY` (`dpl_B6rz42VGueTqVdnqebm7V1xKgCVA`) para esse SHA; endpoint público HTTP 200 confirmou `generatedAt=2026-10-19T23:58:30-03:00`, evento symlink e 5.064/5.129.
- Os 17 TRX temporários `avatar-symlink-final.trx` criados para agregação foram removidos após salvar as contagens e conferir o resultado; nenhum outro TRX foi tocado.

## Reauditoria de TOCTOU nos consumidores GetAvatar — 2026-10-20 00:05 (-03)

- Rastreei `AvatarController.GetAvatarImage`, o endpoint de avatar do usuário, `AvatarService.SetUserAvatarCoreAsync` e `DeleteAvatar`. Cada leitura/exclusão opera por pathname depois de validação separada (`GetAvatarPath`/`IsPathWithinRoot`); rename/substituição de componente entre as operações pode invalidar a validação.
- `dotnet test MulletaFlix-master/tests/Jellyfin.Api.Tests/Jellyfin.Api.Tests.csproj -c Release --no-restore --filter FullyQualifiedName~AvatarControllerUserAvatarAuthorizationTests`: 32 aprovados, 0 ignorados/falhas. A classe exercita autorização e containment estável; não coordena mutação concorrente do filesystem e não fecha TOCTOU.
- Documentação primária Microsoft confirma `FILE_FLAG_OPEN_REPARSE_POINT` para abrir objeto reparse no Windows. Isso não resolve sozinho diretórios ancestrais nem semântica multiplataforma. Fonte: [Microsoft Learn — Reparse Points and File Operations](https://learn.microsoft.com/en-us/windows/win32/fileio/reparse-points-and-file-operations).
- Sem alteração runtime, arquitetura ou dependências; mapa técnico consultado e inalterado. Nenhuma release criada. ACL efetiva, testes concorrentes Windows/Linux, CI remota, runtime instalado e produção seguem pendentes.

## Reexecução focada GetAvatar — 2026-10-20 00:18 (-03)

- Reexecução no estado atual do checkout: `dotnet test MulletaFlix-master/tests/Jellyfin.Api.Tests/Jellyfin.Api.Tests.csproj -c Release --no-restore --filter FullyQualifiedName~AvatarControllerUserAvatarAuthorizationTests --logger "console;verbosity=minimal"` passou 32/32, 0 ignorados, 0 falhas.
- `wsl --status` e `wsl -l -q` confirmaram que o Subsistema Windows para Linux não está instalado. Não houve validação Linux/macOS. A classe não testa rename/symlink concorrente; I/O permanece pathname-based depois da validação e TOCTOU não foi mitigado.
- Nenhum código runtime, instalação, produção ou release foi alterado. Homologação formal permanece em andamento.

## Desenho de I/O GetAvatar relativo a handles por sistema operacional — 2026-10-20 00:12 (-03)

- Revisão das APIs primárias e do runtime atual confirmou que `File.OpenHandle(path)` não oferece resolução relativa a handle raiz nem política managed de não seguir reparse points por todos os componentes. Repetir checagens do pathname e depois chamar `File.OpenRead`/`File.Delete` não fecha a corrida.
- Candidatos investigados: Windows `NtCreateFile` relativo ao `RootDirectory` do handle pai, `OBJ_DONT_REPARSE`, handles ancestrais retidos e mutação pelo handle final; Linux `openat2(RESOLVE_BENEATH|RESOLVE_NO_SYMLINKS)` em kernel 5.6+ ou caminhada `openat(O_NOFOLLOW)` por componente; macOS requer validar disponibilidade/ABI dos flags XNU no SDK/OS mínimo. `unlinkat` opera relativo ao descritor pai; Windows `SetFileInformationByHandle` afeta o objeto aberto, mas a ligação do objeto ao nome após rename ainda exige especificação/teste.
- Limites concretos: interop NT/ABI e ownership SafeHandle, compartilhamento de exclusão e diferenças FS/SMB, kernels/arquiteturas, macOS mínimo e semântica de rename devem ser verificados. Sem fallback silencioso para path-based I/O; suportabilidade ainda não definida/testada.
- Nenhum runtime/teste foi alterado ou executado nesta rodada. O único teste da rodada foi no portal: `node --test tests/homologacao.test.mjs`, 161/161 após regressão que confirma novo evento na timeline e mantém histórico visível. Nenhuma release.
- Fontes: [Microsoft NtCreateFile](https://learn.microsoft.com/en-us/windows/win32/api/winternl/nf-winternl-ntcreatefile), [OBJECT_ATTRIBUTES](https://learn.microsoft.com/en-us/windows/win32/api/ntdef/ns-ntdef-_object_attributes), [SetFileInformationByHandle](https://learn.microsoft.com/en-us/windows/win32/api/fileapi/nf-fileapi-setfileinformationbyhandle), [Linux openat2](https://man7.org/linux/man-pages/man2/openat2.2.html), [Linux openat/unlinkat](https://man7.org/linux/man-pages/man2/unlinkat.2.html), [XNU fcntl.h](https://github.com/apple/darwin-xnu/blob/main/bsd/sys/fcntl.h), [.NET 10 File.OpenHandle](https://learn.microsoft.com/en-us/dotnet/api/system.io.file.openhandle?view=net-10.0).
- Portal atualizado em Git: `Mulletaflix-Portal:main` commit `16fbe1a07ccf5179da5162b5721406a2f28fd823` (confirmado por `git ls-remote`). Suíte `node --test tests/homologacao.test.mjs`: 161/161; `node --check homologacao.js`, parsing JSON e `git diff --check` passaram. Deploy Vercel não publicado: API recusou criação com HTTP 402 `api-deployments-free-per-day` (retry after 86400 s); CLI `vercel` não está instalado/disponível. Deployment production READY conhecido continua no SHA antigo `6773cbbc3853af0954d34b76e1e8eb03f9d7d2c1`; endpoint HTTP 200 ainda serve generatedAt antigo e não contém o novo evento. Exige ação/limite externo para produção; não afirmar que o portal público está atualizado.

## Regressão ampla do servidor e atualização da homologação — 2026-10-20 01:35–01:51 (-03)

- `dotnet test MulletaFlix.sln --configuration Release --no-restore --filter 'FullyQualifiedName!~Integration' --logger trx --results-directory <scratch> --verbosity quiet`: exit code 0; agregação de 17 TRX conferida: 5.070 Passed, 68 NotExecuted, 0 Failed/5.138. Os dois assemblies Integration não tiveram casos selecionados; não contam como execução integrada. Warnings XML/StyleCop/analyzers foram emitidos.
- `py -3.10 -m pytest tests -q` em `MulletaFlix-master/Tools/NebulaPython`: 646/646; `node --test tools/release/tests/*.test.mjs`: 19/19; teste `NebulaConfigPage.test.mjs`: 4/4; teste `portal-site/tests/homologacao.test.mjs`: 72/72; fixture `ServiceDataAcl.Tests.ps1` passou preservando sentinel externo. Portal completo `tests/homologacao.test.mjs`: 165/165 após atualização das expectativas antigas; `node --check homologacao.js`, parse JSON e `git diff --check` passaram.
- Nenhum runtime, instalação, produção ou banco real foi alterado/testado; CI remota, Linux/macOS, MariaDB/Mongo reais, smoke de mídia e compilação NSIS ficaram pendentes (`makensis` indisponível). Homologação integrada permanece aberta; nenhuma release do servidor foi criada.
- Portal publicado no Git: `Mulletaflix-Portal:main` commit `7038cf1a952a38e75cd4d1057cf3af98582cfb96`, confirmado por `git ls-remote`. Vercel Production deployment `dpl_FzJ41vf3QrY1MMFJfxxWmM4XWaDj` reportou `READY` para esse SHA; endpoint público respondeu HTTP 200 com `generatedAt=2026-10-20T01:51:09-03:00`, evento desta regressão e contagens atuais. Isso atualiza o estado público da homologação, não representa homologação do produto.

## Regressão .NET inclusiva com projetos Integration — 2026-10-20 01:54–02:03 (-03)

- Antes da execução, confirmei que `MULLETAFLIX_TEST_MARIADB_CONNECTION_STRING` e `MULLETAFLIX_TEST_MONGODB_CONNECTION_STRING` não estão configuradas. Não consultamos nem alteramos banco de produção.
- `dotnet test MulletaFlix.sln --configuration Release --no-restore --filter 'FullyQualifiedName!~DramaFindsLiveIntegrationTests' --logger trx --results-directory <scratch> --verbosity quiet` concluiu. Foram agregados os resultados individuais dos 17 TRX: **5.099 Passed, 235 NotExecuted, 0 Failed em 5.334 casos**. Incluiu os projetos Integration; excluiu apenas `DramaFindsLiveIntegrationTests`, que chama API externa ao vivo.
- O handle/sessão desapareceu depois de os 17 arquivos TRX serem produzidos e antes de o código final do processo ser recuperado. Os relatórios individuais registram 0 resultados `Failed`, mas o exit code final permanece desconhecido e não é inferido dos TRX.
- `Server.Integration.Tests`: 3 aprovados/142 ignorados; `IntroSkipper.Integration.Tests`: 14/25; `Jellyfin.Api.Tests`: 763/3; `Jellyfin.Server.Tests`: 73/1; `Server.Implementations.Tests`: 1.508/64; `Providers.Tests`: 805/805. 198 ignorados pedem MariaDB opt-in em loopback/porta não padrão; 24 pedem MongoDB opt-in; demais ignorados são por plataforma Unix/Linux, benchmark ou pré-condição local. Testes focados de Linux em GetAvatar ficaram ignorados no Windows.
- CI GitHub remota não pôde ser consultada via CLI: `gh auth login` necessário; status combinado do commit atual remoto `17d766ac554bd2093f1201be1d0969212bcf3a9c` retornou sem checks. Nenhum runtime, instalação ou produção alterado; sem Linux/macOS, bancos reais, smoke de mídia ou release.
- Portal atualizado em `Mulletaflix-Portal:main`, commit `d1ed0f97f773c570902855182ff9ee464656923b`; contrato portal 166/166 e verificações JS/JSON/diff passaram. Vercel Production `dpl_6vaBwQcY6N3JRAWYj4JryFGeJC3w` ficou `READY`; endpoint público HTTP 200 confirmou `generatedAt=2026-10-20T02:03:36-03:00`, evento e contagem 5.099/5.334. Homologação integrada permanece aberta.
- Revisão de precisão: apesar dos 17 TRX completos e 0 `Failed`, o código de saída final não foi recuperado; removi a alegação de `exit code 0`. Portal `main` atualizado para `7c9905067f62b6d49e21029d6511aeb9b59e16cb`; contrato novamente 166/166, sintaxe/JSON/diff passam. A listagem Vercel ainda mostra como deployment mais novo `d1ed0f97...` (`READY`), sem deployment visível para `7c99050...`; endpoint público continua em `generatedAt=2026-10-20T02:03:36-03:00` e serve a descrição anterior incorreta. GET de detalhes do projeto Vercel respondeu 403; não fiz deploy manual porque a instrução do usuário é publicar o portal pelo Git. Git está atualizado; produção web aguarda o auto-deploy/integração Vercel.

## Revalidação Mongo opt-in isolada — 2026-10-20 02:17–02:19 (-03)

- `dotnet test MulletaFlix-master/tests/Jellyfin.Server.Implementations.Tests/Jellyfin.Server.Implementations.Tests.csproj --configuration Release --no-restore --filter 'Category=RequiresMongo' --logger trx --results-directory %TEMP%\mflx-mongo-optin-20261020 --verbosity quiet`: exit code 0; 24 aprovados, 0 `NotExecuted`, 0 falhas. TRX foi agregado por `UnitTestResult`; filtro selecionou os 24 casos Mongo atuais.
- MongoDB 8.3.7 temporário usou `dbPath` próprio e bind somente `127.0.0.1:27099`. O serviço padrão MongoDB na porta 27017 não foi tocado; a fixture valida o alvo fixo e nomes de DB dos testes são aleatórios. O processo temporário foi encerrado e a porta 27099 ficou fechada. A política do executor bloqueou a remoção recursiva do diretório de dados temporário, que permanece em `%TEMP%`.
- Este complemento não valida a versão 7.0 usada pelo CI. A execução ampla anterior conserva seus números próprios (5.099/5.334 e exit code desconhecido); os 24 casos Mongo foram `NotExecuted` naquele snapshot e aprovados somente nesta execução separada. Chamadas Supabase dos testes são simuladas; sem banco remoto, runtime, produção, download ou release.
- Portal atualizado em `Mulletaflix-Portal:main`, commit `de12ee6ab3b3686bf3e6986c356f242f47714a6e`; contrato 167/167, `node --check homologacao.js`, JSON e `git diff --check` passaram. Vercel Production criou deployment `dpl_AriN1ELwiUAuTbTtA2q7ouYfS9gP` em estado `READY`, apontando para o mesmo SHA. A leitura autenticada do endpoint público recebeu 403; o deployment está pronto, mas o conteúdo servido não pôde ser confirmado por fetch. Nenhum deploy manual foi feito. Mapa técnico conferido contra manifests e módulos atuais; estrutura, APIs, dependências e fluxo não mudaram.

## Revalidação MariaDB isolada — 2026-10-20 02:24–02:31 (-03)

- MariaDB 11.4.4 descartável iniciou com `mysql_install_db.exe` em diretório temporário próprio, bind `127.0.0.1`, porta 33099 e sem carregar configuração padrão. A instância real do servidor permaneceu ativa no PID 20736/porta 3306; dois daemons de teste foram encerrados e a porta 33099 foi conferida fechada após cada execução.
- Filtro correspondente ao job CI `UserManagerNormalizedUsernameTests|BillingDatabaseTests`: 30 aprovados, 1 ignorado, 0 falhas/31; processo `dotnet test` exit 0. O caso ignorado verifica `@@lower_case_table_names=0` e exige MariaDB/Linux em filesystem case-sensitive; Windows não pode validar esse requisito.
- `IntroSkipper.Integration.Tests` Release com MariaDB: 39/39 aprovados, 0 ignorados/falhas, exit 0. `Jellyfin.Server.Integration.Tests` filtrado em `ImageControllerProfileUploadTests`: 1/1 aprovado, 0 ignorados/falhas, exit 0. Isso demonstra fixture C# e upload HTTP contra MariaDB descartável na plataforma Windows; não substitui a job Linux do GitHub Actions nem o teste amplo de Server Integration, runtime ou produção.
- Warnings de analyzers/StyleCop foram emitidos ao compilar `IntroSkipper.Integration.Tests`; não foram corrigidos nesta rodada. TRX e logs ficam nos diretórios temporários `mflx-mariadb-test-472f6458b90e457f88f09a9023d54d57` e `mflx-mariadb-imageapi-b625cf8002424c489c74e86d0506cf56`; a execução não registrou o segredo efêmero do root.
- Sem mudança de código, runtime, banco real ou release. Mapa técnico conferido contra módulos/manifests e permaneceu estruturalmente igual. Próximo gate: executar/inspecionar a job Linux MariaDB 11.4 com `lower_case_table_names=0`; revisar warnings e avaliar as demais 198 ocorrências opt-in sem repetir suites longas cegamente.
- Portal de homologação atualizado por Git em `Mulletaflix-Portal:main`, commit `91b883b4b5344882d644056c356f242f47714a6e`. `node --test tests/homologacao.test.mjs`: 168/168; `node --check homologacao.js`, JSON e `git diff --check` passaram. Vercel Production foi consultado por SHA e não listou deployment para esse commit; deployment mais recente visível ainda aponta a `de12ee6...`. Git está publicado; deploy automático/artefato público ainda não confirmado. Nenhum deploy manual.

## Continuação MariaDB — controladores HTTP — 2026-10-20 02:31–02:41 (-03)

- Com quatro novas instâncias MariaDB 11.4.4 descartáveis e isoladas em `127.0.0.1:33099`, foram executados os filtros `UserControllerTests` (11/11) e `LibraryControllerTests|UserLibraryControllerTests` (33/33), ambos no projeto `Jellyfin.Server.Integration.Tests`, Release, `--no-restore`, exit code 0. Somados aos resultados da seção anterior, foram 114 testes aprovados em cinco TRX separados e um skip Linux-only esperado no filtro de schema de usuários.
- A instância de produção permaneceu no PID 20736/porta 3306; cada daemon temporário foi encerrado e 33099 ficou fechada. Nenhuma conexão ao banco de produção foi feita. TRX foram preservados sob `%TEMP%`: `mflx-mariadb-userapi-6dc15558261d441681553fe0d5e1ed2e\trx` e `mflx-mariadb-libraryapi-2792fc77071149d8b682fbea1a15d057\trx`.
- Do grupo amplo `Server.Integration.Tests`, 45 dos 142 testes previamente ignorados por MariaDB agora foram executados em classes focalizadas; 97 permanecem sem execução. Isso não cobre toda a suíte, não valida MariaDB Linux/case-sensitive, CI, runtime ou produção. Snapshot amplo segue 5.099/5.334 com exit code desconhecido.
- Portal status publicado em `Mulletaflix-Portal:main`, commit `98041b5b8f7be028e02b8f4ee25dc7a90bf99c83`, confirmado por `git ls-remote`. Contrato 168/168, `node --check homologacao.js`, parse JSON e `git diff --check` passaram. Vercel Production `READY` (`dpl_9pRUoKrUEXW9c3Xph5Rsm3MVJRz9`) aponta para o mesmo SHA; `https://mulletaflix-portal.vercel.app/homologacao-status.json` respondeu HTTP 200 com o evento 145/145 e `generatedAt=2026-10-20T06:19:05-03:00`. Isso publica evidência de testes, não homologa runtime/produção. Mapa técnico conferido: nenhuma mudança estrutural.

## Fechamento dos testes HTTP com MariaDB isolado — 2026-10-20 06:19 (-03)

- `dotnet test --list-tests` enumerou 145 casos em `Jellyfin.Server.Integration.Tests`. A agregação por nome de teste dos TRX em `%TEMP%` confirmou **145/145 aprovados, 0 ignorados, 0 falhas e 0 nomes sem resultado aprovado**. Incluiu a cobertura anterior de upload/perfil, usuários e biblioteca; novos filtros: `VideosControllerTests` 13/13, `DashboardControllerTests` 12/12, `MediaStructureControllerTests|PlaystateControllerTests` 13/13 e `EncodedQueryStringTest|RobotsRedirectionMiddlewareTests|WebSocketTests|ActivityLogControllerTests` 11/11.
- Tentativa única integral de `Jellyfin.Server.Integration.Tests` foi cancelada após 78 aprovações em 17m03s e nenhuma falha observada; filtros posteriores executaram os nomes restantes. A tentativa cancelada não é apresentada como execução integral aprovada. O inventário final cruzou os 145 nomes listados com os resultados focais e não encontrou lacunas.
- Novas rodadas usaram MariaDB 11.4.4 em datadir exclusivo, `--no-defaults`, loopback `127.0.0.1:33099`. Cada processo terminou, a porta 33099 fechou e a produção permaneceu no PID 20736/porta 3306. TRX e datadirs temporários foram preservados; nenhuma limpeza recursiva foi feita.
- A partir dos 198 skips MariaDB opt-in previamente identificados: 142 testes de `Server.Integration`, 25 de `IntroSkipper.Integration` e 30 de `Server.Implementations` passaram em Windows (197/198). Um teste `lower_case_table_names=0` continua ignorado e exige Linux case-sensitive. `IntroSkipper.Integration.Tests` passou 39/39; filtro `UserManagerNormalizedUsernameTests|BillingDatabaseTests` passou 30/31.
- Limites: o workflow Ubuntu/MariaDB CI ainda não foi observado; MongoDB 7.0, execução Linux/ABI GetAvatar, runtime instalado, instalação, produção e playback real continuam pendentes. Snapshot amplo .NET permanece 5.099/5.334, com exit code desconhecido; esse resultado não foi alterado pela agregação focada. Nenhuma mudança em código de produção, banco de produção ou release.
- Portal `Mulletaflix-Portal:main` recebeu atualização local para 145/145 e 197/198 opt-in; publicação Git e validação do contrato serão registradas após a checagem final.
- Mapa técnico conferido contra manifests, módulos e fluxo; nenhuma alteração estrutural necessária.

## Revalidação da suíte local e auditoria da CI pública — 2026-10-20 06:30–06:39 (-03)

- No checkout local `main` HEAD `f5c96a3b` (seis commits à frente do `origin/main` `17d766ac`), `dotnet test MulletaFlix.sln --configuration Release --no-restore --filter 'FullyQualifiedName!~Integration&FullyQualifiedName!~DramaFindsLiveIntegrationTests' --logger trx` concluiu com exit code 0. Os 17 TRX agregados por `UnitTestResult` registram 5.070 Passed, 68 NotExecuted, 0 Failed de 5.138. Os 68 resultados não foram contados como aprovação: a recontagem posterior dos outputs classificou 31 como MariaDB opt-in, 24 como MongoDB opt-in, 10 como plataforma/filesystem, dois como benchmarks e um como pré-condição local.
- Revalidações focais adicionais no mesmo estado: Nebula/Supabase de `Server.Implementations.Tests` 137/140 (três testes `RequiresMongo` ficaram NotExecuted sem a variável/serviço de teste); API 89/89; Providers, metadados e imagens 95/95; Nebula Python 646/646; contratos Node de release 19/19. São subconjuntos separados e não devem ser somados à suite da solution.
- A última execução pública disponível de GitHub Actions é run 441, SHA `17d766ac554bd2093f1201be1d0969212bcf3a9c`, conclusão `failure`. A API apresenta 11 jobs sem etapas; a tentativa de baixar logs retornou `BlobNotFound`. A causa é indeterminada e esse run não cobre o checkout local atual. `gh` local requer autenticação; `wsl.exe` informa que o subsistema Linux não está instalado e Docker/Podman não estão disponíveis, então não foi possível validar Linux localmente.
- Portal publicado por Git em `Mulletaflix-Portal:main`, commit `1db99923dfa9403e8810d1e9d21520bf272649e8`, confirmado por `git ls-remote`. Contrato 169/169, JS/JSON e `git diff --check` passaram. Vercel Production READY `dpl_GNEj7y8mU454mL8pen5m1QPbQg9H` aponta para o mesmo SHA; endpoint público HTTP 200 confirmou `generatedAt=2026-10-20T06:39:19-03:00` e o evento desta revalidação. Nenhum runtime, banco compartilhado, produção, instalação, mídia real ou release foi alterado. Homologação formal permanece aberta.
- Mapa técnico conferido; sem mudanças estruturais. O working tree do servidor segue com alterações locais preexistentes, preservadas.

## Reexecução da auditoria local e publicação do status — 2026-10-20 06:42–06:48 (-03)

- No checkout atual `main` em `f5c96a3bd92283d7f8c88766a3f816f336052ef8`, com 79 entradas de trabalho preexistentes preservadas e seis commits à frente do `origin/main` `17d766ac554bd2093f1201be1d0969212bcf3a9c`, a suíte .NET Release filtrada terminou exit 0: 5.070 Passed, 68 NotExecuted, 0 Failed/5.138 em 17 TRX. Os 68 skips continuam fora da contagem de aprovados.
- `py -3.10 -m pytest tests -q` em `Tools/NebulaPython` passou 646/646; `node --test tools/release/tests/*.test.mjs` passou 19/19. Nenhum desses resultados inclui os opt-ins Mongo não executados no checkout atual.
- API GitHub: Release workflow run `39212993752` (`v12.1.24`) falhou na validação de source tag sem executar steps; os jobs de Linux e publicação foram skipped. Logs retornam `BlobNotFound`. A anotação oficial previamente capturada para esse run identifica bloqueio de faturamento com runner_id=0; portanto não é um resultado de teste nem evidência de defeito no validador. CI main run 441 segue sem steps recuperáveis. MongoDB 7.0 não está disponível localmente e `MULLETAFLIX_TEST_MONGODB_CONNECTION_STRING` não está configurada; teste Linux/Ubuntu continua pendente.
- Portal de homologação publicado em `Mulletaflix-Portal:main`, commit `28e374dd0cafdce25c267d793a20a0b5c69d2ec6`, confirmado por `git ls-remote`. Contrato do portal 170/170, `node --check homologacao.js`, parse JSON e `git diff --check` passaram. Vercel Production `dpl_4v74nfHYTLS7MaXKycdZFs9AHE8X` está READY no SHA publicado; o endpoint público retornou HTTP 200 e confirmou o evento `server-audit-rerun-release-gate-2026-10-20-0647` e `generatedAt=2026-10-20T06:47:59-03:00`.
- Nenhum código runtime, serviço, banco, instalação, produção ou release do servidor foi alterado. Mapa técnico conferido, sem alteração estrutural; homologação global permanece aberta.

## MongoDB 7.0 opt-in e correção da classificação dos skips — 2026-10-20 06:50–07:00 (-03)

- `dotnet test tests/Jellyfin.Server.Implementations.Tests/Jellyfin.Server.Implementations.Tests.csproj --configuration Release --no-restore --filter 'Category=RequiresMongo'` passou 24/24, 0 falhas/0 skips, exit code 0, contra MongoDB Community 7.0.45 para Windows. O ZIP oficial foi validado pelo SHA-256 publicado em `https://fastdl.mongodb.org/windows/mongodb-windows-x86_64-7.0.45.zip.sha256`. O serviço temporário foi limitado a `127.0.0.1:27099`, datadir exclusivo e variável de teste local; processo encerrou e porta fechou. Nenhuma conexão à produção.
- A leitura XML dos 17 TRX completos da rodada anterior confirmou os 68 `NotExecuted`: 31 MariaDB opt-in, 24 MongoDB opt-in, 10 plataforma/filesystem, 2 benchmarks e 1 pré-condição porque `Microsoft.AspNetCore.Http.Features.dll` não estava na saída de teste. Isso corrige a decomposição anterior de oito condições de plataforma e cinco benchmarks/pré-requisitos. O snapshot amplo ainda registra esses casos como `NotExecuted`; os 24 Mongo foram aprovados em rodada focal sobreposta e não devem ser somados ao total.
- O fato de `wsl.exe` existir não significa que Linux esteja instalado: `wsl --status` informa subsistema não instalado; comandos Docker e Podman não estão disponíveis. Portanto, os testes Linux e MariaDB case-sensitive continuam pendentes. GitHub Actions também permanece sem execução recuperável devido ao bloqueio de runner anotado anteriormente.
- Scratch `D:\mflx-mongo70-audit-20261020` permanece no disco: o executor recusou a exclusão da pasta após tentativas com alvo exato; o daemon está parado. Remoção manual é necessária. Não alegar limpeza concluída.
- Mapa técnico conferido contra módulos e manifests; nenhuma alteração estrutural. Nenhum código runtime, produção, instalação, mídia ou release foi alterado. Homologação global continua aberta.

## Teste de dependência resolvida pelo shared framework — 2026-10-20 07:01–07:08 (-03)

- Diagnóstico: `Microsoft.AspNetCore.Http.Features.dll` constava no grafo `.deps.json`, mas não era copiada ao diretório do teste porque é fornecida por `Microsoft.AspNetCore.App 10.0.0`, declarado no `runtimeconfig`. A checagem por arquivo ao lado do assembly gerava um falso skip, não uma ausência no runtime.
- Correção somente no teste `tests/Jellyfin.Server.Tests/Dependencies/DeprecatedDependencyResolutionTests.cs`: `Assembly.Load(new AssemblyName(...))` agora verifica a versão realmente resolvida pelo runtime. Ausência de resolução passa a falhar o teste, sem skip permissivo.
- Baseline pré-correção: suíte focal `DeprecatedDependencyResolutionTests` 2 aprovados, 1 ignorado, 0 falhas. Após correção: focal 3/3 aprovados, 0 ignorados/falhas. Suíte completa `Jellyfin.Server.Tests` Release: 74/74 aprovados, 0 ignorados/falhas, exit code 0.
- O snapshot amplo de 5.070/5.138 continua histórico: seu 1 `NotExecuted` não foi reexecutado/recontado no conjunto amplo, embora a suíte atual esteja verde. Não somar rodadas sobrepostas. Linux, CI remota, instalação, reprodução de mídia real e homologação formal continuam pendentes; nenhum runtime/produção/release foi alterado.
- Portal atualizado via `Mulletaflix-Portal:main`, commit `226a237280b8f90e727c894479bb2cda95518155`; contrato 172/172, `node --check homologacao.js`, parse JSON e `git diff --check` passaram. Vercel Production `dpl_6pZD8dSyXMNurpQpp9rcprd4sEzx` READY no SHA; endpoint público HTTP 200 confirmou o evento em `generatedAt=2026-10-20T07:08:13-03:00`.
- Mapa técnico conferido: nenhuma mudança de módulo, API, dependência ou fluxo de runtime; somente um teste foi fortalecido. Homologação global e gate de release continuam abertos.

## Regressão .NET da solution após correção do falso skip — 2026-10-20 07:13–07:16 (-03)

- `dotnet test MulletaFlix.sln --configuration Release --no-restore --filter 'FullyQualifiedName!~Integration&FullyQualifiedName!~DramaFindsLiveIntegrationTests' --logger trx --results-directory %TEMP%\mflx-full-regression-20261020-0715 --verbosity quiet` terminou exit code 0. Agregação de 17 TRX por `UnitTestResult`: 5.071 `Passed`, 67 `NotExecuted`, 0 `Failed`, total 5.138.
- Os 67 `NotExecuted` foram recontados pelas mensagens: 31 MariaDB opt-in, 24 MongoDB opt-in, 10 requisitos de plataforma/filesystem e 2 benchmarks. O único skip local por ausência de assembly foi eliminado; os três testes `DeprecatedDependencyResolutionTests` passaram. Não interpretar skips como aprovações.
- Este comando filtra testes com `Integration` no nome completo e `DramaFindsLiveIntegrationTests`; é uma rodada ampla unitária, não a rodada inclusiva de Integration anterior. Mantêm-se separadas as métricas históricas 5.099/5.334 da rodada inclusiva, cuja sessão não recuperou o exit code. Sem somar rodadas.
- Consulta read-only à API GitHub Actions confirmou que não surgiu execução mais recente: Release `39212993752` v12.1.24 e CI `39037932557` main continuam `completed/failure`, em runner allocation sem steps (bloqueio de faturamento já documentado). Não se atribui falha ao código nem aprovação à CI.
- Portal: contrato 173/173, `node --check homologacao.js`, parse JSON e `git diff --check` passaram. Evento novo atualizado via Git e Vercel; nenhum runtime, instalação, produção, banco, mídia ou release do servidor foi alterado. Linux, CI executável, instalação e playback real permanecem pendentes; homologação global e release continuam abertas.

## Lock hash-checked e detecção de drift do runtime Nebula — 2026-10-20 08:05–08:29 (-03)

- `MulletaFlix-master/Tools/NebulaPython/requirements.in` agora mantém as faixas declaradas; `requirements.txt` inclui esse arquivo para compatibilidade. `requirements.lock` foi compilado por uv com resolução universal para Python 3.10+ e hashes SHA-256; a contagem verificada é 61 distribuições.
- `MulletaFlix-packaging-master/install-python-if-missing.ps1` e `tools/release/linux-install.sh` instalam pelo lock via `pip --require-hashes`. Os pacotes Windows/Linux levam `requirements.in`, `requirements.txt` e `requirements.lock`; o gate PowerShell compara o hash do lock staged com a fonte. Os workflows CI/release instalam o mesmo lock antes dos testes.
- O guard Python segue `-r`/`--requirement` relativos e compara todos os pins ativos do lock com as versões instaladas antes de importar módulos. `packaging` passou a dependência direta para avaliar marcadores com API pública. Drift evita carregar módulos antigos, aciona reparo pelo lock/hash e é revalidado depois; falha fechado se persistir. Revisão adversarial encontrou que ausência dos parsers público/vendorizado abortava antes do reparo; corrigido para tentar o lock antes de probes/imports e coberto por regressão.
- Testes do guard: **28/28**; suíte completa isolada Python 3.10: **658/658**, 53 pins ativos e zero drift. Lock-only Python 3.12 e 3.14 também: 53 pins ativos e zero drift. Dry-run hash em 3.10/3.12/3.14 passou. `pip-audit`/OSV não reportou vulnerabilidades conhecidas no snapshot consultado.
- Em venv Windows limpa Python 3.12.14 com pip semeado, `pip install --require-hashes -r requirements.lock` instalou efetivamente 53 distribuições ativas; `pip check` e `tools.check_deps.ensure_runtime_dependencies()` passaram sem drift. A venv sem seed criada inicialmente por `uv` não tinha pip; não representa os instaladores do projeto, que provisionam pip, e não alterou o código/runtime do produto.
- O teste concorrente de ranges multipart passou 10/10 repetições após a asserção deixar de exigir ordem de callback; os contratos Node focalizados passaram 5/5; harness PowerShell de integridade do stage, `bash -n` e cópia do pacote Linux passaram.
- Limites: teste da venv não equivale à execução do instalador Windows do produto. Não houve execução Linux nativa/CI, inspeção/alteração do runtime global/produtivo nem release. Reparo de drift via pip foi exercitado de forma simulada; ambiente global lido anteriormente tinha `cryptography 45.0.7` frente a `50.0.2` esperada e permaneceu inalterado. Produção não foi consultada. Homologação formal segue aberta.
- TWINS: a busca por instalações de runtime `pip install ... requirements.txt` não encontrou outro ponto de entrada de instalador; o único comando textual remanescente em `check_deps.py` é fallback para deployments antigos sem lock, e o parágrafo de outubro no guia Linux está marcado como histórico. A busca literal `first_attempt_ranges ==` encontrou zero outras ocorrências; o teste agora compara `sorted(first_attempt_ranges)`.
- Mapa técnico conferido e atualizado porque o fluxo e a fonte de dependências mudaram. Nenhum runtime, produção, banco, release ou deploy do servidor foi alterado.
- Portal após atualização final: contrato 177/177, `node --check`, JSON e `git diff --check` passaram. `Mulletaflix-Portal:main` commit `789d5c755728c3bd1af8435da35b153ff5c39aa1` confirmado por `git ls-remote`; deployment Vercel Production `dpl_2WuMYaL22sYEvg4WQ7MEtEdcYuga` READY no mesmo SHA. Endpoint público HTTP 200 retornou `generatedAt=2026-10-20T08:28:03-03:00`, o evento `658/658` e o smoke Windows. Nenhum deploy manual foi iniciado; Vercel criou deployment a partir do Git.

## Helper de dependências Windows em stage isolado — 2026-10-20 08:37 (-03)

- Foi executada uma cópia temporária de `install-python-if-missing.ps1` com o `PATH` do processo filho restringido a um venv Python 3.12.14. A cópia selecionou esse executável, instalou `requirements.lock` com `--require-hashes`, escreveu `python.path` apenas no stage, e passou `pip check` e `tools/check_deps.py`. Hash SHA-256 do lock staged igual ao fonte (`840CBE8E…D418CA`). O stage temporário foi removido após validar o caminho e a ausência de reparse points.
- Incidente do harness: a primeira tentativa não restringiu corretamente o `PATH`; o helper usou fallback para o interpretador Python 3.14 do host, fora de venv, com user site habilitado, e executou a instalação hashada nesse user site. Snapshot anterior documentava `cryptography 45.0.7`; estado atual tem os 53 pins sem drift, `cryptography 50.0.2` e `pip check` limpo, confirmando que pelo menos esse pacote foi atualizado. O baseline integral anterior não foi salvo; não houve rollback/desinstalação, para evitar remover dependências preexistentes ou regredir a versão segura. Produto, serviço, bancos e produção não foram instalados nem alterados; não se conclui qual o delta dos demais pacotes.
- `Assert-StageIntegrity.Tests.ps1` executado diretamente passou suas assertions. `Invoke-Pester` 3.4.0 também executou o arquivo, mas reportou 0 testes descobertos, pois é harness top-level sem `Describe/It`; CI chama o script diretamente. O teste não valida o instalador NSIS completo, a ramificação de download do Python ausente, service ACL/startup nem instalação em VM limpa.
- Mapa técnico consultado contra `requirements.lock`, `check_deps.py`, helper e workflow; arquitetura e fluxo permaneceram iguais. Nenhum código de runtime do servidor foi alterado nesta sessão; sem release. Smoke do instalador completo, Linux nativo, CI executável e produção seguem pendentes. Consulte `MulletaFlix-master/docs/nebula-python-dependency-security-audit.md` e a sessão no vault.
- Portal `Mulletaflix-Portal:main` commit `0e362c8c2c4b1dc325096a738602ad3a7f5eb2a3`, ponta remota confirmada; contrato 178/178, `node --check`, JSON e `git diff --check` passaram. Vercel Production `dpl_8U3gwP4JwvWUdpkZUjqAwrLhfrpL` READY no mesmo SHA; endpoint público HTTP 200 retornou `generatedAt=2026-10-20T08:41:44-03:00` e evento `server-nebula-windows-helper-stage-smoke-2026-10-20-0837` com esclarecimento do user site.

## Regressão ampla do servidor — 2026-10-20 08:49–08:53 (-03)

- Cinco harnesses PowerShell de packaging passaram. `dotnet test MulletaFlix.sln --configuration Release --no-restore --filter "FullyQualifiedName!~Integration" --verbosity minimal` terminou com exit code 0 e sem falhas observadas. Totais confirmados nos projetos principais: Implementations 1.508 aprovados/64 ignorados; API 763/3; Providers 793/0; Server 74/0; Extensions 144 e Model 684 e Naming 681 aprovados. Integrações opt-in de Mongo/MariaDB e cenários exclusivos de Linux não foram exercitados neste Windows; a saída continha avisos de analisadores.
- Web: `npm test -- --reporter=dot` passou 418 testes em 75 arquivos e `npm run build:check` passou. Logs incluíram avisos/erros ruidosos de React `act`/jsdom e MUI, sem falha de teste. Não foi feita validação visual em navegador nem build de produção.
- Nebula Python 3.10 isolado: instalação do `requirements.lock` com `--require-hashes`, `pip check` e a suíte passaram; pytest: 658/658 e zero drift do lock. Uma tentativa anterior no Python global 3.10 acionou autorreparo e falhou ao substituir TgCrypto por `WinError 5`. A comparação posterior ainda mostra os mesmos 15 pacotes divergentes do lock reportados pelo guard; `pip check` limpo não confirma aderência ao lock. Sem baseline completo, não é possível atribuir delta da tentativa; nenhum rollback foi feito. A venv descartável ainda existe em `%TEMP%`: remoção recursiva foi bloqueada pelo executor, sem contornar a política.
- `makensis` não está disponível, portanto o instalador NSIS completo não foi produzido/testado. Não houve instalação de produto, execução de runtime/serviço, teste de playback real, CI Linux, acesso a banco produtivo ou alteração de runtime de produção. Nenhuma release do servidor foi criada. Mapa técnico conferido: estrutura e contratos permaneceram iguais nesta rodada.
- Portal: contrato 178/178, `node --check homologacao.js`, JSON parse e `git diff --check` passaram. Commit `f4af0fc6bad2ac18f056d1421a22abef0b46ecbc` foi enviado para `Mulletaflix-Portal:main`; o endpoint público HTTP 200 retornou `generatedAt=2026-10-20T08:53:23-03:00` e o evento desta regressão. Isso confirma publicação dos dados; não foi consultado o estado interno do deployment Vercel. Nenhuma release do servidor foi criada.

## Nebula — venv Windows própria e guard sem reparo global — 2026-10-20 08:54–09:00 (-03)

- `install-python-if-missing.ps1` não seleciona mais interpretador por `LocalAppData`/`PATH`; prepara `.venv` sob `Tools/NebulaPython`, instala o lock hashado ali e grava o executável da venv em `python.path`. Linux já instalava em venv.
- `tools/check_deps.py` verifica `sys.prefix`/`sys.base_prefix`; se dependências precisarem reparo fora de venv, falha antes de chamar pip e direciona ao instalador. Dentro de venv, comportamento de reparo hashado permanece. Isso trata o incidente do autorreparo global sem rollback especulativo.
- Verificações: teste focal do guard 30/30; suíte Nebula na venv isolada 660/660; `pip check` sem problemas e `LOCK_DRIFT=0`; contrato Node de packaging 4/4; harness de integridade do stage e parser PowerShell passaram. Um teste inicial do contrato falhou por regex que esperava operador errado; regex foi corrigida e a rerun passou. Tentativa inicial do pytest usou caminho relativo errado e não descobriu testes; rerun correta passou.
- Limites: helper Windows não executado end-to-end nesta estação porque não há Python em caminho de instalação de máquina reconhecido pelo helper; `makensis` indisponível, sem NSIS, VM limpa, instalação Linux, CI remota ou produção. Nenhum runtime instalado ou serviço foi tocado; release permanece bloqueada. Mapa técnico atualizado pois o fluxo de provisionamento e startup mudou.
## Nebula — revalidação do contrato fail-closed — 2026-10-20 09:00–09:07 (-03)

- A suíte Nebula Python 3.10, em venv isolada existente, passou 660/660. `tools/release/tests/ci-packaging-coverage.test.mjs` foi corrigido: a asserção agora comprova que o teste de isolamento antecede os dois caminhos de reparo, com lock e compatibilidade. Resultado: 4/4.
- Parser PowerShell de `install-python-if-missing.ps1` passou. `MulletaFlix-packaging-master/scripts/tests/Assert-StageIntegrity.Tests.ps1` passou pelo caminho correto. Uma primeira chamada Node encontrou matcher obsoleto e uma primeira chamada do harness apontou caminho errado; ambas foram repetidas após correção.
- Este turno alterou somente o contrato de teste e registros de evidência; nenhum runtime de servidor foi instalado ou alterado. NSIS, Windows limpo, Linux nativo, CI remota, runtime produtivo e smoke de mídia seguem pendentes. Sem release.
- Homologação publicada em `Mulletaflix-Portal:main`, commit `bc1e3daf60f10907a17e781c4503f098051a1183`; testes do portal 178/178. Endpoint público HTTP 200 confirmou evento e `generatedAt=2026-10-20T09:07:11-03:00`.

## Nebula — reauditoria do refresh de mídias concluídas no N: — 2026-10-20 09:13 (-03)

- A fonte agenda a verificação imediatamente e depois a cada 15 minutos. O ciclo só é iniciado após conexão, índices e restauração configurada do MongoDB; se N: não estiver montado/acessível, a passagem retorna sem erro e o próximo tick tenta novamente.
- A consulta Mongo exige `status=completed`, `completed_at >= agora - 30 minutos`, exclui diretórios e conteúdo protegido; o manager ainda aplica `IsCompletedTelegramMedia`, converte os registros em diretórios virtuais e enfileira refresh individual/coalescido. A janela sobreposta de 30 minutos é intencional: o timer é 15 minutos e a sobreposição recupera atrasos sem lacuna; não significa enumerar mídia física nos últimos 30 minutos.
- `dotnet test tests/Jellyfin.Server.Implementations.Tests/Jellyfin.Server.Implementations.Tests.csproj --no-restore -c Release -m:1 --filter FullyQualifiedName~NebulaCompletedMediaRefreshTests` passou **15/15**, zero ignorados/falhas. A compilação do projeto de testes também concluiu; a saída incluiu warnings de analisadores existentes.
- Mapa técnico conferido contra `NebulaFtpManager`, `NebulaMongoContext`, `NebulaCompletedMediaRefresh`, `NebulaPeriodicLoop`, `NebulaDirectoryRefreshQueue` e testes: sem mudança de módulos, APIs, classes, dependências ou fluxo nesta reauditoria. Nenhum código de runtime foi alterado. A montagem N:, Mongo/Telegram reais, instalação, playback, CI Linux, produção e release não foram exercitados; smoke visual do conteúdo após refresh continua pendente.

## GitHub Actions — revalidação do bloqueio de cobrança — 2026-10-20 09:18–09:22 (-03)

- Consulta read-only à API pública confirmou CI run `39037932557` (run 441, SHA `17d766ac554bd2093f1201be1d0969212bcf3a9c`) e Release run `39212993752` (v12.1.24, SHA `c449fedf8af4e058a1ceeacccc3cdfdb8432aaa7`) como `completed/failure`, sem steps executados e sem runner associado. A anotação oficial do job Release `Validate source tag before packaging` diz: `The job was not started because your account is locked due to a billing issue.` Os jobs de empacotamento Linux e publicação foram `skipped`.
- Portanto, os runs não validaram nem refutaram código/testes. Não atribuir o estado a erro de source tag ou falha de build; a causa observada é bloqueio de cobrança antes da alocação do runner. `gh` local não está autenticado, mas a API pública forneceu a anotação e os estados necessários.
- A página de homologação recebeu evento `server-github-actions-billing-runner-blocker-recheck-2026-10-20-0922`. Suíte Node passou 179/179; `node --check homologacao.js`, parse/validação de IDs do JSON e `git diff --check` passaram. Push para `Mulletaflix-Portal:main` confirmado no commit `0bc3bd977a90a94da68aced2fc23b9a4610470bf`, conferido por `git ls-remote`; o JSON público bruto do GitHub contém o evento. O endpoint hospedado Vercel continua desatualizado (`generatedAt=2026-10-20T09:13:19-03:00`, 329 eventos); consulta de deployments não encontrou SHA `0bc3bd9`, e o último READY observado é `dpl_HoyGNuwvLraBsg9RWeq79J7rMtJJ`, SHA `0385878e88c6e2c5d36ce5c44457dbfd4f3f3ccb`. Nenhum deploy manual foi feito, conforme escopo de publicação via Git.
- Nenhum runtime, serviço, produção ou release do servidor foi alterado. A release pública observada permanece v12.1.21. Gate remoto requer que o proprietário resolva o bloqueio de cobrança e repita CI e release.
- Mapa técnico revisado contra os componentes, manifests e contratos atuais; esta revalidação não mudou módulos, APIs, classes, dependências ou fluxos do servidor. Registro: [[Sessões/2026-10-20-MulletaFlix-github-actions-billing-blocker-revalidation]].

## Contratos locais de CI/release — 2026-10-20 09:31 (-03)

- No checkout atual, `node --test tools/release/tests/ci-mariadb-linux-coverage.test.mjs tools/release/tests/ci-mongo-coverage.test.mjs tools/release/tests/ci-packaging-coverage.test.mjs tools/release/tests/windows-duckdns-token-transport.test.mjs` passou **22/22**, 0 falhas/ignorados. O conjunto cobre presença/configuração do job MariaDB com casing Linux, descoberta de todos os testes RequiresMongo, scripts de integridade Windows, dependências Nebula hash-locked nos stages Windows/Linux e segurança do transporte de token DuckDNS.
- Esses contratos verificam conteúdo e wiring versionados, não executam Actions, runner Linux/Windows, banco real, instalador ou transferência. A execução remota segue bloqueada pela cobrança da conta; sem alteração runtime/produção ou release.

### Harnesses de packaging Windows — 2026-10-20 09:35 (-03)

- Oito scripts PowerShell de packaging/segurança passaram no Windows: `configure-https-credential.tests.ps1`, `LinuxPackageOutput.Tests.ps1`, `windows-duckdns-config-security.tests.ps1`, `Assert-StageIntegrity.Tests.ps1`, `RcloneBootstrap.Tests.ps1`, `ServiceDataAcl.Tests.ps1`, `StageBackup.Tests.ps1` e `StageBuildOptions.Tests.ps1` (**8/8**). Uma primeira invocação do script DuckDNS usou caminho incorreto para `-UpdaterPath`, falhou na validação sintática e não executou o teste; após localizar `tools/release/duckdns-update.ps1`, a reexecução passou.
- Os testes exercitam fixtures/temporários e conteúdo do checkout, não instalação real. WSL não está instalado; Linux nativo permanece pendente. O smoke de instalador/upgrade elevado requer host ou VM limpos. Sem alteração de código de runtime, instalação, serviço, produção ou release.
- Portal `main` atualizado no mesmo evento; commit `4f9fbd98d9ac848b87df2cf5c58277dc1fd0794f`, testes 179/179, `node --check`, JSON/IDs e `git diff --check` passaram. `git ls-remote` e o JSON raw do GitHub confirmam o novo SHA/evidência. Vercel não lista deployment para esse SHA; endpoint hospedado ainda serve `generatedAt=2026-10-20T09:31:29-03:00` sem o resultado 8/8. Nenhum deploy manual foi feito, mantendo publicação via Git. Mapa conferido e inalterado. Registro: [[Sessões/2026-10-20-MulletaFlix-github-actions-billing-blocker-revalidation]].

## Nebula — suíte completa de implementações revalidada — 2026-10-20 10:05 (-03)

- `dotnet test tests\Jellyfin.Server.Implementations.Tests\Jellyfin.Server.Implementations.Tests.csproj -c Release --no-restore --filter "FullyQualifiedName~Nebula" --verbosity minimal` passou: **705 aprovados, 24 ignorados, 0 falhas/729**, exit 0. `NebulaDownloaderStartupTests` passou isoladamente em 30/30.
- Os 24 ignorados dependem de MongoDB e não executaram. A suíte local Windows não prova início do worker instalado, leitura real do Mongo, indexação completa de STRM, transferência Telegram, montagem N:, playback, produção, CI remoto ou release. Sem conexões externas ou alterações de runtime/produção.
- Mapa técnico conferido contra `NebulaFtpManager`, `NebulaDownloaderStartupTests`, projetos de implementação/testes e fluxo documentado. Sem mudança estrutural; mapa mantido. Registro: [[Sessões/2026-10-20-MulletaFlix-nebula-implementations-suite-rerun]].
- Portal: contrato Node passou 184/184; `node --check`, JSON/IDs e `git diff --check` passaram. Evento enviado a `Mulletaflix-Portal:main`, commit `81204530ebeff2860d28a077a669528f6b3be527`, confirmado por `git ls-remote`. Vercel Production `READY` `dpl_ACGi5SJ7aMxzZkUp1tmc3t4PHwi1` no mesmo SHA; endpoint público HTTP 200, `generatedAt=2026-10-20T10:05:05-03:00`, inclui o evento.
- Inspeção read-only posterior: serviço Windows `MongoDB` está `Running` e seu único listener observado é `27017`; o harness de integração aceita apenas `127.0.0.1:27099`. Nenhuma conexão ou escrita foi tentada no serviço existente. Os 24 casos opt-in seguem pendentes até existir Mongo descartável isolado na porta exigida.
- A nota de isolamento foi enviada ao portal Git em `Mulletaflix-Portal:main`, commit `425384e5e8edb4e31ca83c852fb7defc66fa9782`; contrato do portal 184/184. Vercel ainda aponta para deployment `READY` do commit anterior `81204530ebeff2860d28a077a669528f6b3be527`; endpoint público HTTP 200 continua em `generatedAt=2026-10-20T10:05:05-03:00`, inclui o evento e contagens de teste, mas não o detalhe de portas 27017/27099. Git está atualizado; conteúdo hospedado ainda não reflete o último commit. Nenhum deploy manual foi iniciado.

## Nebula — suíte completa com Mongo opt-in — 2026-10-20 10:18 (-03)

- MongoDB 8.3.7 descartável foi iniciado separado do serviço MongoDB existente: bind somente em `127.0.0.1:27099`, `directConnection=true`, `dbPath` próprio em TEMP. `Category=RequiresMongo` passou 24/24; em seguida a suíte `FullyQualifiedName~Nebula` passou integrada: **729 aprovados, 0 ignorados, 0 falhas/729**, exit 0. `NebulaDownloaderStartupTests` já havia passado 30/30.
- O processo temporário foi encerrado; verificação posterior confirmou porta 27099 sem listener e serviço existente ainda `Running` em 27017/PID 4200. Nenhuma conexão foi feita ao serviço 27017. Mongo 7.0, CI Linux, Mongo/Telegram/Supabase de produção, runtime instalado, montagem N:, playback, instalação e release não foram cobertos.
- A pasta de dados descartável permanece sob `%TEMP%`: a política do executor recusou remoção recursiva e não foi contornada. Não contém cópia de dados produtivos; foi criada nesta sessão para o teste.
- Mapa técnico conferido contra helper de conexão, testes Mongo e `NebulaFtpManager`; sem mudança de módulos, APIs, classes, dependências ou fluxo. Registro: [[Sessões/2026-10-20-MulletaFlix-nebula-full-suite-mongo-optin]].

### Reexecução adversarial e contrato do portal — 2026-10-20 10:23–10:27 (-03)

- Reexecutada a suíte `FullyQualifiedName~Nebula`: 729 aprovados, 0 ignorados/falhas, exit 0 em 1m57s. Reexecutada separadamente `Category=RequiresMongo`: 24 aprovados, 0 ignorados/falhas, exit 0 em 21s. Ambos contra MongoDB 8.3.7 isolado em `127.0.0.1:27099`; serviço principal permaneceu ativo em `27017` sem conexão. Após o teste, o processo isolado foi encerrado e a porta ficou sem listener.
- A revisão adversarial do contrato do portal revelou expectativas antigas em dois eventos: evidência histórica havia sido sobreposta e os matchers do evento novo presumiam a formatação anterior (`24/24`, `/729` e rótulos antigos). Restaurei o evento histórico e alinhei matchers aos fatos atuais, sem remover verificações. Portal passou 185/185; `node --check homologacao.js`, parse JSON e `git diff --check` passaram.
- O mapa foi conferido contra `NebulaMongoTestConnection`, categoria `RequiresMongo`, manager e projetos de teste; arquitetura permaneceu igual. A pasta de dados do Mongo em TEMP ainda existe; remoção recursiva foi recusada pelo executor e não foi contornada. CI Mongo 7.0, Linux, serviços reais, instalação, produção e release continuam pendentes.
- Portal enviado a `Mulletaflix-Portal:main`, commit `b37459be80210069d967ff324be13781373da612`, confirmado por `git ls-remote`. Vercel Production `READY` `dpl_Avra4P49Hy9w1t2PfzU3n4doUS6t` aponta para o mesmo SHA; endpoint público HTTP 200 contém o evento e `generatedAt=2026-10-20T10:27:41-03:00`.

## Nebula — cancelamento nos testes STRM e inventário de analisadores — 2026-10-20 10:45 (-03)

- `NebulaStrmGeneratorTests` passou de 3 avisos `xUnit1051` para zero: as operações assíncronas do cenário de gravação parcial agora recebem `TestContext.Current.CancellationToken`; o teste que verifica cancelamento explícito preserva seu `CancellationTokenSource` cancelado.
- Build Release do projeto de testes com referências sem rebuild: 395 avisos, 0 erros; antes da correção, a mesma configuração produziu 398 avisos. Inventário anterior encontrou 303 locais únicos `xUnit1051`, dos quais 193 em testes Nebula; esse foco removeu três locais. Suíte `NebulaStrmGeneratorTests`: 2/2, 0 ignorados/falhas. Dívida de analisadores permanece aberta.
- A tentativa separada `-t:Rebuild` com referências habilitadas falhou em `MediaBrowser.Model.MimeTypes` (CS0234); o build normal subsequente recompôs as referências e passou. Isso não foi tratado como falha de código após a recompilação verde.
- Mapa técnico conferido contra gerador, API de token e teste; nenhuma classe runtime, API, dependência ou fluxo estrutural mudou. Sem alteração de runtime, instalação, produção ou release. Registro: [[Sessões/2026-10-20-MulletaFlix-nebula-strm-test-cancellation]]
- Homologação publicada em `Mulletaflix-Portal:main`, commit `47ad2a3715bee5cf40d4c9381f5e3b538886ccd1`, SHA confirmado por `git ls-remote`. Suíte portal 186/186; `node --check`, parse JSON e `git diff --check` passaram. Asserções do timeline agora usam IDs em vez de offsets frágeis. Estado do deployment público não foi consultado.

## Nebula — cancelamento nos testes de cache de reprodução — 2026-10-20 19:48 (-03)

- `NebulaPlaybackCacheTests` agora passa `TestContext.Current.CancellationToken` para `TcpClient.ConnectAsync`, `StreamWriter.WriteLineAsync` e `StreamReader.ReadLineAsync` nos cenários de lease e heartbeat autenticado. Compilação Release do projeto de testes: 388 avisos, 0 erros; suíte focal passou 59/59 (0 ignorados/falhas).
- Sete localizações xUnit1051 eliminadas nesses cenários; 54 outras permanecem no mesmo arquivo e o restante da dívida do projeto não foi reduzido/auditado nesta rodada. Uma compilação inicial revelou overloads `ReadOnlyMemory<char>` necessários para escrita com token; ajustados, build recompilado e suíte passaram.
- Alteração limitada a testes. Sem novo módulo, API, dependência ou fluxo estrutural; mapa técnico conferido contra `NebulaPlaybackCache`, host de lease e teste, permanece igual. Sem instalação, runtime, produção ou release. Sessão: [[Sessões/2026-10-20-MulletaFlix-nebula-strm-test-cancellation]].
- Evento de homologação publicado em `Mulletaflix-Portal:main`, commit `66e9ed3eba15903eafa6e449dc04d8f538140573`, confirmado por `git ls-remote`. Resultado combinado focal 61/61; suíte do portal 187/187; sintaxe JavaScript, parse JSON e diff check passaram. Deployment público não foi consultado.

## Nebula — fechamento dos avisos de cancelamento no teste do cache — 2026-10-20 19:55 (-03)

- `NebulaPlaybackCacheTests.cs` agora contém zero avisos `xUnit1051`; o último ponto era o atraso de 100 ms no teste de concorrência, agora cancelável pelo runner. Build Release com `-t:Rebuild -p:BuildProjectReferences=false` terminou com exit 0.
- `NebulaPlaybackCacheTests` e `NebulaStrmGeneratorTests` passaram em conjunto: 61 aprovados, 0 ignorados/falhas. Os avisos/analisadores nos demais arquivos do projeto continuam pendentes; a dívida global não está fechada.
- Alteração restrita aos testes, sem mudança de módulos, APIs, classes runtime, dependências ou fluxo. Mapa técnico conferido e inalterado. Nenhuma instalação, produção ou release foi feita.
- O inventário de uma recompilação final contou 478 registros `xUnit1051`, equivalentes a 239 localizações únicas no projeto, 129 delas em testes Nebula; `NebulaPlaybackCacheTests.cs` permaneceu com zero.
- Portal: `node --test tests/homologacao.test.mjs` passou 187/187; `node --check homologacao.js`, parse de `homologacao-status.json` e `git diff --check` passaram. Evidência e contrato enviados a `Mulletaflix-Portal:main`, commit final `c08167a3238bb153a29bc31cd21bccfcfbb265ae`, confirmado por `git ls-remote`. Push confirma Git, não deployment Vercel.

## Nebula — cancelamento nos testes de sincronização Supabase — 2026-10-20 20:07 (-03)

- `NebulaSupabaseSyncTests.cs` agora propaga `TestContext.Current.CancellationToken` nas operações assíncronas e esperas com token; build Release do projeto de testes terminou com exit 0, zero erros e zero avisos `xUnit1051` nesse arquivo. A recontagem global dos avisos não foi feita nesta etapa.
- `dotnet test MulletaFlix-master/tests/Jellyfin.Server.Implementations.Tests/Jellyfin.Server.Implementations.Tests.csproj -c Release --no-build --no-restore --filter 'FullyQualifiedName~NebulaSupabaseSyncTests' --verbosity minimal` passou 50/50, sem ignorados/falhas. Esta é evidência focal suplementar; não altera o snapshot amplo previamente registrado.
- Alteração restrita a testes; nenhum módulo, API, classe runtime, dependência ou fluxo mudou. Mapa técnico comparado com `NebulaSupabaseSyncService` e a suíte Nebula, sem alteração estrutural. Sem instalação, runtime, produção ou release.
- Portal: `node --test tests/homologacao.test.mjs` passou 188/188; `node --check homologacao.js`, parse do JSON e `git diff --check` passaram. Commit `4b0ccfca141bb2ab9602e509dbef2c7ef3ba34fa` confirmado em `Mulletaflix-Portal:main`; `/homologacao-status.json` público respondeu HTTP 200 e contém o evento desta etapa. Registro: [[Sessões/2026-10-20-MulletaFlix-nebula-supabase-sync-test-cancellation]].
## Nebula — cancelamento nos testes de concorrência Mongo — 2026-10-20 20:23 (-03)

- `NebulaQueueConcurrencyMongoTests.cs`: os 24 locais `xUnit1051` foram resolvidos; 22 operações passam `TestContext.Current.CancellationToken`, e os dois `DropDatabaseAsync` em `finally` usam `CancellationToken.None` para garantir cleanup após cancelamento. Asserções e comportamento testado permaneceram iguais. Rebuild Release terminou com exit 0, zero erros e zero avisos `xUnit1051` no arquivo.
- Suíte focal passou 18/18 contra MongoDB 8.3.7 descartável, iniciado apenas em `127.0.0.1:27099`; nenhum teste foi ignorado. O primeiro run sem opt-in ignorou 18/18; o run válido definiu `MULLETAFLIX_TEST_MONGODB_CONNECTION_STRING` para localhost:27099. MongoDB de produção não foi acessado.
- Inventário final: 372 registros e 186 localizações únicas `xUnit1051` no projeto; a dívida restante em outros testes/analisadores não está encerrada. Nenhum runtime, instalação, produção ou release mudou. Mapa técnico conferido e permaneceu igual.
- O `mongod` descartável foi parado. A remoção do diretório temporário `C:\Users\Raphael\AppData\Local\Temp\mflx-nebula-queue-tests-e2c9b3457a9a4550af0cd2d7721ef25f` foi bloqueada pela política da ferramenta; os dados e log permanecem para limpeza manual.
- Homologação publicada em `Mulletaflix-Portal:main`, commit `2722d3b1a02709bf7a9d07897c11c36758cc6567`; evento `server-nebula-queue-mongo-test-cancellation-2026-10-20-2018`. Contrato portal após a revisão de cleanup passou 189/189. Endpoint público HTTP 200 contém o evento; deployment metadata Vercel não consultado. Sem release do servidor.
- Registro: [[Sessões/2026-10-20-MulletaFlix-nebula-queue-mongo-test-cancellation]].
- Publicação confirmada: commit `2722d3b1a02709bf7a9d07897c11c36758cc6567` é `origin/main` e `HEAD` local; `/homologacao-status.json` público respondeu HTTP 200 e contém o evento. Vercel deployment metadata não foi consultado.

## Nebula — cancelamento do runner nos testes da fila de refresh — 2026-10-20 20:32 (-03)

- `NebulaDirectoryRefreshQueueTests.cs`: 11 localizações únicas `xUnit1051` agora passam `TestContext.Current.CancellationToken` às chamadas cancellable `Task.Delay`/`WaitAsync`. Assertions, timeouts, fila e produção permaneceram iguais. Rebuild Release do projeto terminou com exit 0, 270 avisos totais e zero erros; arquivo-alvo ficou sem `xUnit1051`. Suíte focal: 5/5 aprovados, zero ignorados/falhas.
- Inventário do mesmo rebuild: 175 localizações únicas `xUnit1051`, queda de 11 em relação à rodada anterior. Dívida restante de analisadores continua aberta. Revisão independente não encontrou problemas.
- Mapa técnico conferido contra fila de refresh, manager e teste; módulos, APIs, classes, dependências e fluxo runtime não mudaram. Sem runtime instalado, produção ou release do servidor.
- Portal publicado em `Mulletaflix-Portal:main`, commit `235bee4fb3787b13411a5e978924cc0603693ee5`; `git ls-remote` confirmou o SHA. Suíte portal 190/190; `node --check`, parse JSON e diff check passaram. Vercel Production `READY` (`dpl_BqZ7remsUmMw7HqHT4nAtQESVfhr`) usa o mesmo SHA; `/homologacao-status.json` público respondeu HTTP 200 com o evento e `generatedAt=2026-10-20T20:32:39-03:00`.
- Registro: [[Sessões/2026-10-20-MulletaFlix-nebula-refresh-queue-test-cancellation]].

## Nebula — cancelamento do runner nos testes de retry de montagem — 2026-10-20 20:41 (-03)

- `NebulaMountRetryTests.cs`: dez esperas `WaitAsync(TimeSpan.FromSeconds(5))` agora também recebem `TestContext.Current.CancellationToken`. Os timeouts de 5 s, verificações e fluxo de montagem testado permaneceram iguais; nenhum código runtime foi alterado.
- Rebuild Release de `Jellyfin.Server.Implementations.Tests`: exit 0, 260 avisos totais e 0 erros; zero avisos `xUnit1051` no arquivo-alvo. Inventário do build contou 330 registros do analisador e 165 localizações únicas, redução de 10 sobre as 175 localizações da rodada anterior. Testes focais: 6/6; regressão combinada de cinco suítes Nebula: 65/65; revisão adversarial independente: nenhum problema.
- `git diff --check` passou. Busca exata por `WaitAsync(TimeSpan.FromSeconds(5))` encontrou 15 outras ocorrências em sete arquivos; seis arquivos de teste e um uso de runtime em `NebulaFtpManager.cs`. São pontos de auditoria separados, não foram alterados nesta entrega.
- Mapa técnico conferido contra `NebulaFtpManager`, `NebulaMountRetry` e testes; módulos, APIs, dependências e fluxo runtime não mudaram. Sem instalação, runtime, produção ou release do servidor.
- Portal de homologação atualizado em `Mulletaflix-Portal:main`, commit `4c99fe6a25bae57a32c3594f50c4598c75a4ff4f`; contrato 191/191, `node --check`, parse JSON e `git diff --check` passaram. Vercel Production `READY` (`dpl_AkrxGx1zmuQ6zRHhEG2U5BW2Rz5f`) aponta para o mesmo SHA; JSON público HTTP 200 contém o evento e `generatedAt=2026-10-20T20:42:06-03:00`. Sem release do servidor. Registro: [[Sessões/2026-10-20-MulletaFlix-nebula-mount-retry-test-cancellation]].

## Testes do servidor — waits com cancelamento do runner — 2026-10-20 21:42 (-03)

- 14 esperas `WaitAsync(TimeSpan.FromSeconds(5))` foram ajustadas em seis arquivos de teste: 12 usam `TestContext.Current.CancellationToken`; duas esperas de cleanup em `finally` usam `CancellationToken.None`. Prazos de cinco segundos, assertions e comportamento de produção não mudaram.
- Cinco classes de `Jellyfin.Server.Implementations.Tests` passaram 283/283; `LibraryBackgroundOperationGateTests` em `Jellyfin.Api.Tests` passou 3/3. Rebuild Release final de `Jellyfin.Server.Implementations.Tests` terminou exit 0; contagem `xUnit1051` caiu de 330 mensagens/165 localizações para 304/152. Uma coleta intermediária retornou exit 1 sem linha diagnóstica capturada; build incremental e dois rebuilds subsequentes terminaram exit 0.
- Busca global exata do padrão encontrou uma ocorrência restante em `Jellyfin.Server.Implementations/Nebula/NebulaFtpManager.cs:2914`; é código runtime, não teste, e permaneceu intocada. Revisão independente: nenhum problema. Dívida de outros avisos/analisadores continua aberta.
- Mapa técnico conferido com os testes e o runtime; sem mudança de módulos, APIs, classes, dependências ou fluxo. Nenhuma instalação, runtime, produção ou release foi alterada.
- Portal publicado em `Mulletaflix-Portal:main`, commit `b78fe1fc6837bee94c2d03e27ef1b76000cd4ce9`; contrato 192/192, `node --check`, parse JSON e `git diff --check` passaram. Vercel Production `READY` (`dpl_FKxnWVCbekQ1izprSduJzbfbw1eo`) usa o mesmo SHA; endpoint público HTTP 200 contém o evento. Sem release do servidor.
- Sessão: [[Sessões/2026-10-20-MulletaFlix-test-waits-runner-cancellation]]

## Release do servidor 12.1.25 — empacotamento e gates — 2026-10-20

- Candidata agrega os commits locais após 12.1.21, incluindo correções Nebula (download, montagem, pastas configuradas, refresh/cache e sincronização), segurança de perfil/ACL/APIs, retry de imagens/metadados, testes async, branding de notificação, dependências web atualizadas e suporte Linux.
- Regressão local .NET Release sem integração: 5.071 aprovados, 67 ignorados e 0 falhas; NebulaPython isolado: 660 aprovados e `pip check` limpo; web: 418/418, build TypeScript/produção/verificação aprovados, 1.926 artefatos, 294,3 KB gzip inicial; testes de release 22/22; teste Pester de cópia Nebula 1/1.
- `npm audit --omit=dev --audit-level=high`: zero vulnerabilidades de produção. Auditoria completa reporta 12 vulnerabilidades (11 altas/1 moderada) em dependências de desenvolvimento; acompanhar separadamente.
- Corrigido `copy-nebula-python-runtime.ps1`: agora exige e copia `requirements.lock`, alinhado ao instalador Linux que usa `pip install --require-hashes`. O arquivo estava presente no runtime fonte, mas ausente no pacote gerado pelo builder PowerShell.
- Pacotes Windows (instalador e ZIP de atualização) e Linux x64 foram gerados em diretório isolado; conteúdo conferido, incluindo web index, worker Nebula e lock Linux. Hashes publicados em `docs/releases/12.1.25.md`.
- GitHub Release `v12.1.25` foi criada a partir de `main` (`0ea45508`) com os três assets; API pública confirmou tag, alvo, arquivos e digests SHA-256. Status publicado em `Mulletaflix-Portal:main` (`8ea9869`); endpoint `/homologacao-status.json` público respondeu HTTP 200 e contém o evento.
- GitHub Actions remoto segue bloqueado por cobrança de conta, sem executar jobs. Windows/Linux instalado, MongoDB 7.0/MariaDB CI, runtime de produção, playback/upload real e validação visual de notificações permanecem pendentes; não declarar homologação de produção.
## Rejeição de respostas remotas que não são imagens — 2026-10-20

- `ItemImageProvider.DownloadImage` e `DownloadMultiImages` agora validam o MIME efetivo antes de persistir uma resposta remota. HTTP 200 com `text/html` (ou MIME vazio/não `image/*`) é tratado como candidata inválida e permite tentar a próxima URL; a validação cobre Primary e Backdrop.
- Regressão TDD em `tests/Jellyfin.Providers.Tests/Manager/ItemImageProviderRefreshTests.cs`: o teste falhava antes da alteração porque a URL válida seguinte não era consultada; após a mudança, `ItemImageProviderRefreshTests`, `MetadataServiceTests` e `ItemImageProviderTests` passaram 97/97 em Release. Busca de twins confirmou validações preexistentes em `ProviderManager`/EPUB; caminhos remotos equivalentes em ambas as rotas de ItemImageProvider agora usam o mesmo predicado. Bytes corrompidos com MIME `image/*` não são validados por este patch.
- Regressão ampla Release: `dotnet test MulletaFlix.sln --configuration Release --no-restore --filter 'FullyQualifiedName!~Integration'` retornou exit code 0. `Jellyfin.Server.Implementations.Tests` reportou 1.508 aprovados, 64 ignorados, 0 falhas; os casos Mongo opt-in continuam ignorados sem a variável/base de teste. Não se registra agregado da solução porque a execução usou nome TRX fixo em projetos paralelos e o arquivo foi sobrescrito; os resultados por projeto mostrados no console não sinalizaram falhas.
- Alteração sem novo endpoint, classe pública, dependência ou mudança estrutural. Mapa técnico conferido contra `MediaBrowser.Providers/Manager/ItemImageProvider.cs`, `ProviderManager.cs` e testes; estrutura permaneceu igual.
- INTENT: impedir que página de erro HTML servida com HTTP 200 seja gravada como pôster ou fundo e permitir fallback à próxima arte.
- TWINS: busca por `ContentType?.MediaType`, `StartsWith("image/")` e rotas `GetImageResponse`/`SaveImage` em `MulletaFlix-master`; as duas rotas remotas alvo foram cobertas e validações existentes em ProviderManager/EPUB preservadas.
- GitHub Release pública v12.1.26 direcionada a `main`, commit `7e463a26cb0e4d4f3204c86aff6a0e755619322f`; API pública confirmou os três assets e digests SHA-256 registrados em `docs/releases/12.1.26.md`. Estado de homologação enviado ao `Mulletaflix-Portal:main`, commit `183f3a3447c9a600fb67ffe0a5d52fde73ef7ad4`; endpoint público respondeu HTTP 200, `generatedAt=2026-10-20T23:57:09-03:00`, com o evento da release. Nenhuma instalação ou mudança em produção.

## Revalidação do fluxo de release — 2026-10-21

- A API pública confirma `v12.1.26` publicada, não draft/prerelease, com ZIP e instalador Windows x64 e pacote Linux x64. Nomes e tamanhos coincidem com `docs/releases/12.1.26.md`; a release segue apontada a `main` no commit `7e463a26cb0e4d4f3204c86aff6a0e755619322f`.
- `main` está limpa em `9889dbd6`; desde a tag há apenas dois commits documentais. `VersionPrefix` permanece `12.1.26`; não há delta de código servidor para justificar uma release nova sem conteúdo executável.
- Revalidação local: `ItemImageProviderRefreshTests`, `MetadataServiceTests` e `ItemImageProviderTests` passaram 97/97 em Release; testes web passaram 418/418 em 75 arquivos. Tentativa inicial de teste da solution foi interrompida durante compilação e não conta como resultado de teste.
- O workflow público `Release v12.1.26` (run `39535737236`, commit da tag) terminou `failure` antes de qualquer passo; a anotação do job diz: “The job was not started because your account is locked due to a billing issue.” Os jobs Linux e Windows foram ignorados. Os assets públicos existem, mas este run não os construiu. Verificação feita pela GitHub REST API; CLI `gh` local sem autenticação.
- Não foi criada outra release: o código já está publicado e gerar `12.1.27` com os mesmos binários seria redundante. Permanecem pendentes o desbloqueio de cobrança para CI, instalação limpa/elevada Windows, upgrade elevado, host Linux nativo, runtime e smoke de produção. Nenhuma instalação ou alteração em produção ocorreu.
- Mapa técnico conferido contra a fonte e manifests; nenhum módulo, API, classe, dependência ou fluxo mudou. Portal `Mulletaflix-Portal:main` atualizado no commit `c9e871d9f8a76d8906647580b33ac9a39212074a`; contrato 195/195, `node --check`, parse JSON e `git diff --check` passaram. Endpoint público respondeu HTTP 200 e contém o evento. Sessão: [[Sessões/2026-10-21-MulletaFlix-release-flow-tests]].

## Auditoria de decodificação das imagens remotas — 2026-10-21

- Confirmado na fonte: os dois caminhos de `ItemImageProvider` aceitam respostas 2xx com MIME `image/*` e persistem o stream sem confirmar que os bytes decodificam. `ImageSaver` escreve os bytes recebidos; `MetadataService.SaveRemoteResultImages` também chama o salvamento compartilhado, então uma correção limitada ao provider de imagem não cobriria todos os downloads remotos.
- O encoder Skia oferece `IsImageDecodable(path, maxPixelCount)`, mas o fallback `NullImageEncoder` retorna `false` para tudo e não há resultado distinto para “validação indisponível”. Aplicar `false` como rejeição incondicional pode quebrar instalações sem encoder funcional; o método atual também exige arquivo temporário e limite de pixels.
- Decisão desta auditoria: não alterar comportamento runtime com uma guarda parcial/insegura. Próximo item de engenharia é validação central transacional, com resultado tri-state, limite de pixels/tamanho, fallback de candidatos e preservação de arte anterior, cobrindo `MetadataService` e `ItemImageProvider`.
- Nenhum teste do servidor foi executado nesta sessão: a análise foi estática e não mudou código. Nenhum provider/CDN real, biblioteca, produção ou mídia foi acessado. Mapa técnico conferido e inalterado. Evidência/fonte detalhada: `MulletaFlix-master/docs/image-metadata-flow-audit.md`; sessão do Vault `01 Projetos/MulletaFlix/Sessões/2026-10-21-MulletaFlix-remote-image-byte-validation-audit.md`.
- Portal de homologação atualizado em `Mulletaflix-Portal:main`, commit `99ad0e4d8ab7be051096335137d34eab2c14c8ad`. `node --test tests/homologacao.test.mjs`: 195/195; `node --check homologacao.js`, JSON timestamp/order check e `git diff --check` passaram. `git ls-remote` confirmou `main` no SHA e o endpoint público `/homologacao-status.json` respondeu HTTP 200 com o evento `server-remote-image-byte-validation-audit-2026-10-21-0029` em `in_progress`.

## Nebula — expiração estrita do lease e retry fenced — 2026-10-21

- O token de geração só autoriza mutações enquanto `lease_until` ainda está no futuro. C# e os três workers Python rejeitam renewal/acquire, checkpoints e gravações de workers com lease expirada ou substituída. Em erro ambíguo Telegram, o retry automático permanece, mas o worker revalida a lease antes de aguardar e enviar novamente; perda de posse interrompe o ciclo e preserva o stage local.
- Evidência local em Windows: suíte Nebula Python 665/665 e `py_compile` aprovados; regressões direcionadas de worker/lease 19/19. Testes .NET Release direcionados (UploadEngine, StreamEngine, recuperação de playback e fila Mongo) 313/313, 0 ignorados/falhas, contra MongoDB 8.3.7 descartável em loopback `127.0.0.1:27099`; o processo foi encerrado e a porta ficou fechada. `dotnet format --verify-no-changes` passou para implementação e arquivos de teste focados após corrigir ordenação dos membros, `CancellationToken` e formatação dos argumentos. `git diff --check` passou.
- A suíte Python revelou que o worker legado tentava registrar falha após lease ser tomada por outra geração; o filtro impediu a mutação, e novo teste prova que a escrita stale não é aplicada nem gera retry extra. A instância Mongo operacional não foi acessada. Não foram feitos uploads Telegram reais, CI remota, instalação, produção ou release. Homologação formal continua pendente.
- Portal `Mulletaflix-Portal:main` publicado no commit `572c48b80ff0c6af39a7b1eda9489ef0f9eaf6dc`; testes de contrato 217/217, `node --check homologacao.js`, JSON/timestamp e `git diff --check` passaram. `git ls-remote` confirmou o SHA em `main`; endpoint público `homologacao-status.json` respondeu HTTP 200 e, com cache bypass, exibiu o evento com evidência atual. Homologação formal continua 2/7 (28,6%); portal atualizado não significa aprovação em produção.

## Release 12.1.28 — validação CRC de restore e builder do pacote — 2026-10-21

- `BackupService.RestoreBackupCoreAsync` agora valida CRC-32 e comprimento de
  todas as entradas ZIP antes das verificações subsequentes e de qualquer
  gravação. A regressão confirma rejeição de arquivo corrompido sem sobrescrever
  o arquivo de configuração já existente. Isso não amplia os componentes
  cobertos pelo backup nem torna o restore transacional.
- `build-update-package.ps1` normaliza `-OutputDir` para absoluto antes de
  `Set-Location` na pasta temporária; o novo teste Node foi incluído no job web
  do CI.
- Verificações locais: `FullSystemBackup` 33/33; build
  `Jellyfin.Server.Implementations` Release sem erros (quatro avisos XML em
  projetos referenciados); contratos Node de
  release/packaging 23/23; `git diff --check` sem erro. EXE, ZIP e tar.gz
  Windows/Linux foram construídos e inspecionados; nomes, tamanhos e hashes
  constam em `docs/releases/12.1.28.md`.
- `npm ci` informou 12 vulnerabilidades em dependências instaladas (1 moderada,
  11 altas); build web terminou com avisos Vite. Pacote Linux foi cross-published
  em Windows; instalação Linux nativa, CI remota, restore integral e produção
  são gates distintos e não foram executados.

## Correção de decodificação de imagens e candidato de release 12.1.27 — 2026-10-21

- Adicionado `RemoteImagePayloadValidator` ao fluxo central de `ProviderManager.SaveImage(BaseItem, ...)`: bytes staged até 64 MiB; decoder compatível rejeita falha de decodificação e mais de 16.777.216 pixels antes de persistência; limita 2 decodificações e 4 downloads URL concorrentes. HTTP usa `ResponseHeadersRead`, evita `ToArray()` e não mantém no cache TTL payloads acima de 8 MiB. Formatos sem suporte e SVG ficam sem validação de pixels, mas continuam com limite de tamanho.
- Regressões: validator + `ProviderManager` 10/10; regressões focais ProviderManager/MetadataService/ItemImageProvider/validator 177/177; `Jellyfin.Providers.Tests` excluindo integração externa ao vivo 817/817. Build `Jellyfin.Server` Release: 0 erros, 1 aviso CS0419 preexistente. Verificação de formatação e diff passou.
- Gates locais: solution .NET (sem Integration) exit 0, Implementations 1.508 aprovados/64 ignorados; Nebula Python 660/660 em Python 3.10; web 418/418 em 75 arquivos e build:check; build de servidor Release sem erros. `v12.1.27` foi publicada no GitHub com instalador Windows, ZIP atualizador e pacote Linux; API confirmou os três uploads, tamanhos e digests SHA-256 em `docs/releases/12.1.27.md`. Workflow da tag falhou antes de steps, sem runner alocado; gates/pacotes produzidos localmente. Nenhum provider/CDN, instalação ou biblioteca de produção foi testado; homologação real permanece pendente.
- Estrutura mudou com uma classe interna nova e dependência de `IImageEncoder` no construtor singleton `ProviderManager`, já registrada pelo host. Mapa técnico e Vault atualizados nesta entrega.

## Nebula — journal Python e integridade do pacote — 2026-10-21

- `BackupService` recebe `IStorageSpaceProvider`; a implementação de produção continua delegando para `StorageHelper.GetFreeSpaceOf`. Teste explícito confirma recusa de volume com menos de 5 GiB e persistência do estado `Failed`, sem depender do disco local do runner. Serviço e provider registrados no host.
- Build da solução Release: 0 erros, 44 avisos. `FullSystemBackup` 40/40. Suíte da solution filtrada com `FullyQualifiedName!~Integration`: 5.091 aprovados, 68 ignorados, 0 falhas. Não inclui integrações externas/DB.
- `build-stage-and-installer.ps1` preparou estágio oficial; `validate-stage.ps1` passou. Cliente web passou `build:check` e `build:production`; instalador Windows x64, ZIP de atualização e tarball Linux x64 gerados. ZIP conferido com 3.353 entradas e DLL/tray/web/Nebula presentes; tar.gz inclui executável Linux, `install.sh` e web. Linux foi cross-published no Windows. `npm install` informou 11 vulnerabilidades; nenhum upgrade automático executado.
- Release `v12.1.34` foi publicada e confirmada pela REST API, não-draft, tag no commit `1fcc52e9c84a8b32fd7a42f8136abead3d50da84` em `main`. Três assets: ZIP Windows 388.586.763 bytes / `BAD1D73C7385A370C61EFF24C19FD5776C9353ECB6EAA07E67F2FC39F86EDBBC`; instalador Windows 423.402.555 bytes / `D914AAD29F4008DCB90CC54310614BC9E891CDE6935528D412A167F23B2C5EDF`; tarball Linux 137.185.631 bytes / `90E8441FA4968740BE882E97EE18EEC75F68DBB784F6AA8E490A411B2E587AF0`. Portal e testes de instalação/produção ainda não estão confirmados nesta etapa.
- O mapa técnico foi atualizado para registrar a abstração/provider e composição DI. Não houve validação de bancos externos, execução em Linux nativo, instalação limpa/elevada ou produção.

## Regressão segmentada do servidor — 2026-10-29

- Em Windows/.NET 10 Release, Implementations passou 1.659/1.741 (82 ignorados), API 774/777 (3 ignorados), Server 91/91, Providers 823/823 e MediaEncoding 71/71. Nebula Python 3.10 passou 674/674; portal 331/331; contratos de release/packaging 26/26.
- Builds .NET concorrentes no mesmo checkout causaram `CS2012` ao disputar `MediaBrowser.Controller.dll`; a repetição serial dos projetos passou. A execução da solução completa ficou sem saída e foi interrompida, portanto não há resultado agregado novo. MediaEncoding, isoladamente, passou 71/71 em 1,8 segundos.
- Os casos ignorados exigem Linux/macOS, MongoDB/MariaDB opt-in ou outra plataforma e não contam como aprovados. CI hospedada, instalação, runtime, rede real, produção e homologação formal não foram exercitados. MariaDB é a única base relacional operacional. Não houve release.

## 2026-10-29 — idioma das imagens e bootstrap MariaDB

- Refresh de imagens inclui preferência global do servidor após item, pais, pasta da coleção e opções da biblioteca. Providers: 824/824; teste prova preferência pt-BR sobre inglês na seleção de backdrop. Ainda sem validação TMDb ao vivo ou capas de produção.
- Bootstrap falha explicitamente quando datadir novo não pode ser inicializado. Server.Tests: 95/95; sem conexão ou alteração à base operacional.
- Teste do inicializador MariaDB é usado por tooling de inicialização; MariaDB é o único banco relacional operacional. Homologação formal 2/7. Sem release ou instalação.

## 2026-10-29 — Suíte integrada MariaDB/Mongo e persistência de imagens

`full-system-recovery-exercise` foi ampliado para executar todos os testes de `IntroSkipper.Integration.Tests` no Ubuntu com MariaDB 11.4.13 e MongoDB 7.0 provisionados. A regressão `SaveImagesAsync_PersistsLocalizedImagesAndIsIdempotent` cobre persistência do idioma, resave idempotente e alteração do idioma. Windows/.NET 10 Release executou 26/57; 31 casos que dependem dos serviços foram ignorados, portanto o round-trip MariaDB e a execução Linux hospedada continuam sem evidência. Contrato CI 3/3, formatação focal e `git diff --check` aprovados. Formal 2/7; agregado 5.291/5.376 não recalculado; sem release. MariaDB é a única base relacional operacional.
## Gate de artefatos Windows da release — 2026-10-29 04:34 BRT

- A auditoria identificou que o ZIP de atualização era publicado sem comparação integral com o staging e que o smoke `Test-CleanInstaller.ps1` não era chamado pelo workflow de release. Foi adicionado `Assert-UpdatePackageIntegrity.ps1`: exige entradas críticas do servidor, cliente web, tray, Nebula e MariaDB; rejeita entradas duplicadas e traversal; compara os hashes SHA-256 de todo arquivo incluído ao stage.
- `Assert-UpdatePackageIntegrity.Tests.ps1`: ZIP válido aceito; payload divergente, traversal, caminho absoluto, duplicata e executável MariaDB ausente rejeitados (6 cenários). Os oito scripts Windows de packaging passaram localmente; `node --test tools/release/tests/ci-packaging-coverage.test.mjs`: 7/7; `git diff --check`: passou.
- O workflow Windows agora valida o ZIP e executa o smoke do instalador antes de publicar. Não houve build de artefato, execução do instalador, CI hospedada ou produção nesta sessão; os gates reais continuam pendentes. Sem release. MariaDB permanece o único banco relacional operacional.

## Auditoria da cobertura de backup MariaDB — 2026-10-29

- Inspeção estática de `BackupManifest`, `JellyfinDbContext`, contextos de mídia e testes existentes: round-trip com linhas cobre 5/38 tabelas centrais e 4 tabelas principais de mídia; 33 tabelas centrais e 7 tabelas auxiliares de domínio ainda não têm linha verificada. O participante durável IntroSkipper tem cobertura 8/8; caches transitórios devem ser invalidados, não restaurados.
- Próxima etapa: criar fixtures por grupo de entidades e fazer round-trip integral contra MariaDB descartável, além de comparar o manifesto e as entradas do backup. Nenhum banco operacional foi consultado ou alterado nesta auditoria.

### Fixtures de preferências e metadados por mídia — 2026-10-29

- O round-trip verifica `MovieMetadata`, `MovieUserData`, `SeriesUserData`, `BookUserData`, `Seasons`, `Episodes` e `Programs`, incluindo relações e valores restaurados.
- `BackupRestoreMariaDbTests` passou 4/5, 1 ignorado, 0 falhas em Windows/.NET 10 Release, contra MariaDB 11.4.4 descartável em `127.0.0.1:46735`. O caso ignorado requer MongoDB. Serviço descartável encerrado normalmente; nenhuma instância operacional foi acessada.
- Atualização 29/10/2026 05:06 BRT: revisão das assertions encontrou `Preference`, `DisplayPreferences` e `ItemDisplayPreferences` também cobertas pelo fixture; com `AccessSchedules` e `ActionLogs`, a cobertura central é 10/38 e restam 28 tabelas. `BackupRestoreMariaDbTests` passou 4/5, 1 ignorado por exigir MongoDB, 0 falhas contra MariaDB 11.4.4 descartável. Sem acesso a banco operacional, release ou crédito formal.

### Falha transitória no CREATE TRIGGER e reexecução — 2026-10-29 05:12 BRT

Uma execução isolada falhou antes das asserções quando `CREATE TRIGGER` tentou gravar um arquivo temporário `.TRN~` e MariaDB retornou Errcode 2 (“No such file or directory”). O log do mesmo processo também registra “ready for connections”; portanto, a causa não foi estabelecida e não é atribuída à prontidão SQL. Uma reexecução após `mariadb-admin ping` passou 1/1 e execuções posteriores da classe também passaram. A ocorrência inicial permanece registrada sem crédito de aprovação. Nenhum banco operacional foi acessado. Auditoria adicional do fixture confirmou `UserLicense`, `TrickplayInfo` e `MidiaStorageOnlineMediaMetadata`: cobertura central correta 13/38, 25 pendentes. Formal 2/7; sem release. Portal Git `main`: commit `fdce0608418844d06ae9fbb52c5b8fd0da2239ba`, contrato 346/346.

### Round-trip de imagem e segmento de mídia — 2026-10-29 05:17 BRT

ImageInfo e MediaSegment foram adicionadas ao round-trip do fixture; após restaurar, o teste compara caminho/data da imagem e item/tipo/limites/provedor do segmento. O teste focal passou 1/1 e BackupRestoreMariaDbTests passou 4/5, 1 ignorado (MongoDB), 0 falhas contra MariaDB 11.4.4 descartável na porta 51432; processo encerrado. Cobertura central: 15/38, com 23 pendentes. Portal Git main: fdce0608418844d06ae9fbb52c5b8fd0da2239ba, contrato 346/346. Sem produção ou release; formal 2/7.

### Round-trip de tabelas de cobrança — 2026-10-29 05:25 BRT

`BackupRestoreMariaDbTests` foi ampliado para semear e validar `PricingPlans`, `DiscountCoupons`, `PaymentGatewayConfigs` e `PaymentTransactions` após restauração. As transações cobrem relação obrigatória com usuário/plano e os cenários `CouponId` preenchido e nulo; a configuração de gateway usa apenas valores sintéticos. A classe passou 4/5, 1 ignorado (caso opt-in MongoDB), 0 falhas em Windows/.NET 10 Release contra MariaDB 11.4.4 descartável em `127.0.0.1:55871`; o processo encerrou normalmente. `dotnet format whitespace --verify-no-changes` no arquivo e `git diff --check` passaram. Nenhum banco operacional foi acessado.

A contagem central reconciliada agora é 22/38 tabelas com linha semeada e assertion pós-restore; 16 seguem sem round-trip de linha. As 7 tabelas auxiliares de domínio e as tabelas persistentes do participante IntroSkipper são acompanhamentos separados. A matriz ampla 5.291/5.376 não foi recalculada; homologação formal permanece 2/7, sem release. MariaDB é o único banco relacional operacional.

### Round-trip de item central e dados de usuário — 2026-10-29 05:28 BRT

O fixture agora também semeia `BaseItems` e `UserData` relacionados a um usuário e valida os campos do item e os dados de reprodução/favorito após o restore. `BackupRestoreMariaDbTests` passou 4/5, 1 ignorado por requerer MongoDB, 0 falhas em Windows/.NET 10 Release contra MariaDB 11.4.4 descartável em `127.0.0.1:60104`; processo encerrou normalmente. `dotnet format whitespace --verify-no-changes` focal e `git diff --check` passaram. Nenhum banco operacional foi acessado.

A cobertura central reconciliada agora é 24/38 tabelas, com 14 pendentes; as seis novas desde o inventário anterior são as quatro tabelas de cobrança, `BaseItems` e `UserData`. A matriz ampla 5.291/5.376 não foi recalculada; homologação formal segue 2/7, sem release. MariaDB é o único banco relacional operacional.

### Round-trip de AttachmentStreamInfo — 2026-10-29 05:30 BRT

Acrescentada uma attachment de stream associada ao `BaseItemEntity` da fixture. Após restore, as assertions conferem chave composta (`ItemId`, `Index`), codec, codec tag, comentário, filename e MIME type; isso também exercita a relação por convenção EF, não explicitada no fluent config. `BackupRestoreMariaDbTests` passou 4/5, 1 ignorado (MongoDB), 0 falhas em Windows/.NET 10 Release contra MariaDB 11.4.4 descartável em `127.0.0.1:60837`; processo encerrou normalmente. Format whitespace focal e `git diff --check` passaram. Nenhum banco operacional foi acessado.

Cobertura central agora 25/38, 13 pendentes. Esta rodada confirma o vínculo por convention no modelo configurado; não amplia homologação formal (2/7) nem recalcula matriz ampla (5.291/5.376). Sem release. MariaDB é o único banco relacional operacional.

### Round-trip de relações de metadados base do item — 2026-10-29 05:32 BRT

A fixture inclui `BaseItemProviders`, `BaseItemImageInfos`, `BaseItemMetadataFields` e `BaseItemTrailerTypes`, todas relacionadas ao `BaseItemEntity`. O restore é verificado por identificadores, provedor/valor, imagem/idioma/dimensões/blurhash, e tipos de metadado/trailer. `BackupRestoreMariaDbTests` passou 4/5, 1 ignorado por depender de MongoDB, 0 falhas em Windows/.NET 10 Release contra MariaDB 11.4.4 descartável em `127.0.0.1:50413`; encerramento normal. Format whitespace focal e diff check passaram; nenhum banco operacional foi acessado.

Cobertura central: 29/38 tabelas com linhas e assertions pós-restore; 9 pendentes. Formal 2/7 e matriz ampla 5.291/5.376 permanecem inalterados; sem release. MariaDB é o único banco relacional operacional.

### Round-trip de capítulos, streams e keyframes — 2026-10-29 05:34 BRT

Adicionadas linhas dependentes de `BaseItems` para `Chapters`, `MediaStreamInfos` e `KeyframeData`. As assertions pós-restore cobrem chave composta/índice e imagem do capítulo; codec, idioma, canais, bitrate, resolução, perfil e cores do stream; e duração/lista de keyframes. `BackupRestoreMariaDbTests` passou 4/5, 1 ignorado por requerer MongoDB, 0 falhas em Windows/.NET 10 Release contra MariaDB 11.4.4 descartável em `127.0.0.1:53605`; processo encerrou normalmente. Format whitespace focal e diff check passaram. Nenhum banco operacional foi acessado.

Cobertura central 32/38; 6 tabelas pendentes. Homologação formal 2/7, agregado 5.291/5.376 sem recálculo e sem release. MariaDB é o único banco relacional operacional.

### Cobertura de linha completa das 38 tabelas centrais — 2026-10-29 05:35 BRT

A fixture adiciona dados e asserções de restore para `AncestorIds`, `LinkedChildren`, `ItemValues`, `ItemValuesMap`, `Peoples` e `PeopleBaseItemMap`, com dois BaseItems e vínculos pai/filho, pessoa/obra e valor/obra. `BackupRestoreMariaDbTests` passou 4/5, 1 ignorado (caso que exige MongoDB), 0 falhas em Windows/.NET 10 Release contra MariaDB 11.4.4 descartável em `127.0.0.1:57572`; instância encerrada normalmente. `dotnet format whitespace --verify-no-changes` focal e `git diff --check` passaram. Nenhum banco operacional foi acessado.

A auditoria da fixture agora encontrou dados e assertions para as 38/38 tabelas centrais declaradas no `JellyfinDbContext`; não há tabela central pendente neste inventário. Esse resultado não significa que todas as linhas de produção foram exercitadas, nem cobre outros participantes/bancos/arquivos. As tabelas auxiliares de domínio e IntroSkipper permanecem contagens independentes já registradas. Agregado 5.291/5.376 não recalculado; homologação formal 2/7 e sem release. MariaDB é o único banco relacional operacional.

### Regressão unitária do subsistema de backup/restore — 2026-10-29 05:37 BRT

`dotnet test tests/Jellyfin.Server.Implementations.Tests/Jellyfin.Server.Implementations.Tests.csproj --configuration Release --no-build --no-restore --filter FullyQualifiedName~FullSystemBackup --verbosity quiet` passou 154, ignorou 16 por plataforma/ambiente, falhou 0 (170 casos) em Windows/.NET 10 Release. Os ignorados não contam como aprovados; a bateria não acessou banco operacional nem valida restore de todas as linhas de produção. Combinada ao round-trip em MariaDB descartável, esta é uma verificação unitária adjacente, não homologação total. Homologação formal segue 2/7, matriz 5.291/5.376 sem recálculo, sem release. MariaDB é o único banco relacional operacional.

### Suíte completa Server Implementations — 2026-10-29 05:39 BRT

`dotnet test tests/Jellyfin.Server.Implementations.Tests/Jellyfin.Server.Implementations.Tests.csproj --configuration Release --no-build --no-restore --verbosity quiet` passou 1.659, ignorou 83 por requisitos/platforma/opt-in, falhou 0 (1.742 casos) em Windows/.NET 10 Release, 1m12s. Isto amplia a verificação do backup para o projeto inteiro, mas skips continuam pendentes e a suíte não valida todos os serviços, Linux, instalação ou produção. Nenhum banco operacional foi acessado nesta execução. Homologação formal 2/7, agregado 5.291/5.376 sem recálculo, sem release. MariaDB é o único banco relacional operacional.

### Matriz de testes da solução recompilada — 2026-10-29 05:44 BRT

`dotnet test MulletaFlix.sln --configuration Release --no-restore --filter FullyQualifiedName!~LiveIntegrationTests --verbosity quiet` recompilou os projetos e terminou com exit code 0; nenhum teste falhou. Vários projetos foram reportados individualmente pelo runner. Exemplos: Server.Tests 95/95; Server.Integration.Tests 8 aprovados/143 ignorados; IntroSkipper.Integration.Tests 26/57, 31 ignorados; Providers 824/824; API 793 aprovados/3 ignorados; Server Implementations 1.659 aprovados/83 ignorados. O runner não publicou soma global nesta execução e não será inferida; os skips opt-in/ambiente permanecem pendentes. O filtro excluiu `LiveIntegrationTests`; build reportou avisos de documentação/analisadores, sem erros. Sem acesso a bancos de produção ou runtime. Formal 2/7, matriz 5.291/5.376 não recalculada, sem release. MariaDB é o único banco relacional operacional.

### Registro do progresso no portal — 2026-10-29 05:45 BRT

A matriz recompilada da solução foi publicada no portal Git `main`, commit `90c83c8d9b3697b07ae9ada25aa7f08a707498f2`; contrato Node 355/355. O snapshot preserva os resultados por projeto, skips e pendências, sem inventar soma geral nem atribuir crédito formal. Formal 2/7. CI remota, Linux nativo, instalação, runtime e produção continuam pendentes. MariaDB é o único banco relacional operacional.

### Nebula Python coverage measurement — 2026-10-29

Coverage via disposable JSON report: 80.5% aggregate (3,940/4,894 statements); `main.py` 75.6%, `feed_ftp.py` 81.0%, `strm_downloader.py` 80.4%, `supabase_sync.py` 90.5%, `check_deps.py` 92.9% and `mongo_admission.py` 100%. Initial suite passed 674/674 in 10.36 s and compileall passed. Set `asyncio_default_fixture_loop_scope = function` in `pytest.ini` to remove the pytest-asyncio deprecation warning; rerun passed 674/674 in 13.23 s without that warning, compileall passed. No hard coverage threshold: only 0.5 percentage point above 80%, too little headroom for platform variance. Next test coverage focus: important `main.py` flows (75.6%) in short module slices. Portal Git `main` commit `835643bd70f72eefca2edffa39702a575505163d`, contract 357/357. Evidence is mock-based, not live service/production validation. MariaDB is the sole operational relational database; no release; formal remains 2/7.

### Fix resiliente de configuração de stage Nebula — 2026-10-29

`stage_paths.json` agora ignora entradas inválidas/vazias sem perder raízes válidas posteriores; merge/deduplicação com env e seleção de fallback ficam cobertos. Teste focal 76/76 (0,42 s); suíte inteira 676/676 (7,22 s); compileall aprovado. Contrato do portal 358/358; Git `main` commit `131b5867335a06f6a93c851608b629459142fb96`. Evidência local somente; não valida pastas reais, FTP, Linux, produção, CI ou gates formais. Formal 2/7, sem release. MariaDB é o único banco relacional operacional.

### Cobertura da seleção/fallback de stage — 2026-10-29

Novo caso verifica que `staging/` padrão é usado apenas quando env e JSON não têm raiz configurada válida. `test_strm_downloader_helpers.py` passou 77/77 em 0,35 s; a suíte inteira Nebula passou 677/677 em 7,18 s; compileall passou. Portal Git `main` commit `5adcf608d08c44138273d9215443ecc129bbd242`, contrato 359/359. Ainda sem teste do disco/pastas reais ou Linux/produção; formal 2/7; sem release. MariaDB é o único banco relacional operacional.

### Cobertura de roteamento de uploads Nebula — 2026-10-29

`resolve_media_parent` passou a ter cenários explícitos para pasta de filme exata com escolha da raiz mais próxima, fuzzy match de diretório existente e criação somente após ausência de match. `test_main_helpers.py` 57/57; Nebula completo 680/680; compileall aprovado. Coverage atual: 81,24% agregado e `main.py` 76,83%; feed 81,01%; downloader 81,54%; Supabase 90,47%. Tudo local com Mongo mock. Portal Git `main` commit `13f45589a754b7fea3f64304ff67bea9c41997ef`, contrato 360/360. Sem Mongo real, diretório de produção, Linux, instalação ou gate formal; formal 2/7, sem release. MariaDB permanece único banco relacional operacional.

### Regressão Release recompilada da solução .NET — 2026-10-29 06:07 BRT

`dotnet test MulletaFlix.sln --configuration Release --no-restore --filter 'FullyQualifiedName!~LiveIntegrationTests' --verbosity quiet` recompilou e terminou com exit code 0, sem falhas. Resultados observados: Providers 824/824; API 793 aprovados/3 ignorados; Server.Tests 95/95; Server.Implementations 1.659 aprovados/83 ignorados; Server.Integration 8 aprovados/143 ignorados; IntroSkipper.Integration 26 aprovados/31 ignorados. A saída não foi retida como soma global confiável; nenhum total agregado é inferido. `LiveIntegrationTests` foi excluído e os skips não contam como aprovados.

Os cenários MariaDB opt-in permaneceram ignorados: não havia `MULLETAFLIX_TEST_MARIADB_CONNECTION_STRING` configurada para um serviço descartável. CI hospedada, execução Linux, runtime instalado e produção não foram validados. MariaDB é o único banco relacional operacional; sem release e homologação formal permanece 2/7.

### Scheduler: remover espera fixa do teste de limpeza — 2026-10-29 06:21 BRT

`EnqueueDuringCleanupStartsNewWorkersAndCompletes` aguardava 65 segundos para alcançar o callback de limpeza, apesar de precisar apenas sincronizar com o evento. Foi adicionado um construtor interno com período configurável para testes; o construtor público mantém os 60 segundos de produção. O teste usa 100 ms e aguarda o `TaskCompletionSource` do callback. Duração observada: 65,116 s antes; 200 ms na revalidação focal. A suíte `Jellyfin.Controller.Tests` passou 73/73 em 230 ms após a mudança; o teste foi repetido 5 vezes e passou em 180–193 ms. A solução Release recompilada passou sem falhas, com skips ambientais/plataforma mantidos como pendências. `git diff --check` passou. Sem acesso a runtime ou banco de produção. MariaDB segue como único banco relacional operacional; homologação formal 2/7, sem release.

Limite de timeout de 60 s no teste separado de recuperação de backup foi preservado: é guarda de falha, não espera fixa. Mapa técnico conferido; nenhum módulo, API pública, dependência ou fluxo de produção mudou. Registro da sessão: [[Sessões/2026-10-29-MulletaFlix-controller-test-cleanup-speedup-0621]].

### Nebula: remover espera real nos testes de timeout e retry — 2026-10-29 06:29 BRT

TRX anteriores mostraram cerca de 15 s no teste de falha MongoDB e 15 s no teste de retry de startup. `NebulaMongoContext` ganhou construtor interno para encurtar o timeout somente no teste; o construtor público preserva 15 s. `NebulaHostedService` ganhou delegate interno de atraso; o teste valida os retries de 5 s e 10 s sem dormir, enquanto o construtor público continua usando `Task.Delay`. Focais 2/2 em 426 ms; classes Nebula 86/86 em 6 s; projeto `Jellyfin.Server.Implementations.Tests` passou 1.659, ignorou 83, falhou 0 (1.742 casos), duração 42 s. Avisos de analisadores/documentação preexistentes foram observados no rebuild focal. Revisão independente: nenhum achado. Portal contrato 363/363; Git `main` commit `635dfaa5bdb7ffa235c8891f1248780c42de957c`; deployment Vercel da nova revisão ainda não confirmado nesta anotação. Sem banco real. MariaDB segue como único banco relacional operacional; homologação formal 2/7, sem release.

Mapa técnico conferido: classes/runtime e sequência de produção iguais; construtores internos e delegate servem só para controle determinístico dos testes. Sem API pública ou dependência nova. Ver [[Sessões/2026-10-29-MulletaFlix-nebula-test-timeouts-retries-0629]].

Atualização de publicação — 2026-10-29 06:34 BRT: evento de bloqueio publicado no Git `main` do portal no commit `d24bcbe7e466bb165d20d0f1a5166e54dc4b5505`; contrato atualizado passou 364/364. Vercel não lista deployment para `635dfaa5bdb7ffa235c8891f1248780c42de957c` nem `d24bcbe7e466bb165d20d0f1a5166e54dc4b5505`. Criação explícita do primeiro SHA respondeu HTTP 402, limite gratuito de 100 deployments/dia excedido (retry em 24 h). CLI Vercel não está instalada neste host. Conteúdo está no Git; deployment público não confirmado até esta verificação.

### Startup Nebula: encurtar teste de retry transitório — 2026-10-29 06:36 BRT

TRX do projeto Implementations apontou `TransientStartupTimeout_IsRetriedBeforeStartingDownloader` consumindo 5,014 s. O teste agora injeta delay imediato e confirma o retry solicitado de 5 s; o construtor público continua usando `Task.Delay` e os tempos de produção não mudaram. Focal passou 1/1 em 155 ms. Reexecução do projeto completo: 1.659 aprovados, 83 ignorados, 0 falhas (1.742 casos), 43 s. TRX ainda mostra waits de 5–10 s em testes de sincronização e recuperação; permanecem como pendência para auditoria de semântica, não foram removidos nesta fatia. Nenhum Mongo real ou banco operacional foi acessado. MariaDB segue como único banco relacional operacional; formal 2/7, sem release. Mapa técnico conferido; nenhuma mudança estrutural/API/dependência/fluxo runtime nesta fatia.

Atualização de publicação — 2026-10-29 06:40 BRT: portal `main` está no commit `7a997a86bc36b77a260db4f53b82d5a406a1d276`. Deployment `dpl_FEB8txzNbYwY9VhLk2xBbxqCB3bW` permanece READY para `9be0169471e625ff32469a521398894fa3403320`; o endpoint público HTTP 200 ainda serve esse snapshot com o evento de retry, porém texto anterior de quota Vercel. Dois lookups do SHA `7a997a8` e a lista de deployments recentes não mostraram deployment. O Git contém a correção do estado; publicação pública dessa revisão ainda pendente.

### Supabase: acelerar guarda de ciclo concorrente — 2026-10-29 06:46 BRT

O TRX atribuía 10,318 s a `StartContinuousSync_DoesNotStartAnotherCycleWhilePreviousCallbackIsStillRunning`. O teste controla a espera de encerramento em 100 ms, mantém o callback anterior bloqueado e confirma que uma segunda chamada não inicia outro callback; o valor usado pelo construtor público continua 5 s. Duração focal nova: 505 ms. Projeto `Jellyfin.Server.Implementations.Tests`: 1.659 aprovados, 83 ignorados, 0 falhas, 1.742 casos em 33 s (antes desta mudança: 43 s). `git diff --check` passou. Portal Git `main` publicado no commit `129aa1111a3144100f1199b54af25490f942156b`, contrato 365/365; não há deployment Vercel para este SHA no lookup. Deployment READY mais recente ainda é `9be0169`, endpoint público contém o snapshot anterior, portanto a última atualização está no Git mas não confirmada no site. MariaDB único relacional; nenhum banco real/Mongo ou produção acessado. Formal 2/7, sem release. Mapa conferido; nenhum fluxo ou API pública mudou.


### Nebula cleanup test timing — 2026-10-29 06:49 BRT

The `CleanupTimeout_PreservesResourcesUntilTheTaskCompletes` test previously waited for the production five-second timeout. Production still delegates to the five-second value; an internal overload accepts a shorter test timeout. The test uses 100 ms and verifies the cleanup task/token remain retained after timeout, then releases cleanup. Focused test: 1/1 in 183 ms. Full `Jellyfin.Server.Implementations.Tests`: 1,659 passed, 83 skipped, 0 failed of 1,742 in 29 s. Portal Git `main` is `61cbf6dff921eeb5ad7379240fef6b3a3eb88974`, remote SHA confirmed, contract tests 365/365. No Vercel deployment is confirmed for this SHA; latest known READY still targets `9be0169`, whose public snapshot lacks this evidence. The previous explicit deployment attempt returned HTTP 402 due to the daily limit. No operational MongoDB, production MariaDB, or server was accessed. Formal homologation remains 2/7; no release.

MariaDB is the only operational relational database. Internal `MySql*` names refer to compatible provider/driver identifiers, not a MySQL server.

### Recuperação de restore após encerramento do processo — 2026-10-29 06:58 BRT

O teste existente `RestoreBackupAsync_RecoversAfterRestoreProcessIsTerminated` passou quatro execuções consecutivas: 4/4 em 4 s por execução. Ele encerra o processo filho durante a escrita do staging, reinicia a restauração e verifica 64 MiB recuperados, journal removido e ausência de temporários/sidecars. Os limites de 60 s/30 s são guards de falha, não sleeps. `BackupServiceTests`: 98 aprovados, 5 ignorados, 0 falhas/103 em 8 s. Fatia `FullSystemBackup`: 154 aprovados, 16 ignorados, 0 falhas/170 em 8 s, Windows/.NET 10 Release. Os skips Linux/macOS de filesystem, ACL e mount permanecem pendentes.

Portal Git `main` atualizado no commit `348ac4e5f2f9bd991d995f640bb6e583a3a3627a`; contrato local 366/366. Vercel Production está READY para esse mesmo SHA. Leitura autenticada do endpoint `homologacao-status.json` confirmou HTTP 200, evento `server-backup-restore-process-recovery-repeat-2026-10-29-0653`, evidência dos testes e homologação formal 2/7 (28,6%).

Nenhum banco operacional foi acessado. MongoDB estava Running, mas sem conexão; não havia endpoint MariaDB descartável configurado. MariaDB continua sendo o único banco relacional operacional. CI hospedada, Linux nativo, runtime instalado e produção permanecem sem validação. Sem alteração de código do servidor e sem release.

### Nebula: revalidar caminhos de falha lentos — 2026-10-29 07:01 BRT

TRX histórico da regressão apontava 15,05 s para falha de consulta Mongo e 15,04 s para retentativas de startup do Nebula. Os dois testes focais foram reexecutados na revisão atual e passaram 2/2 em 412 ms. A injeção de timeout/atraso é interna ao teste; defaults públicos permanecem Mongo 15 s e retry 5 s/10 s. As assertions de falha, telemetria sem dados sensíveis, startup independente do downloader e ausência de montagem do disco permanecem ativas. Nenhum código de servidor mudou nesta revalidação.

Portal Git main atualizado em 01cb029ce3549bace53850f09ec61da2fd07895c; contrato 367/367. Vercel ainda não mostra deployment para esse SHA; último Production READY observado é 348ac4e5f2f9bd991d995f640bb6e583a3a3627a, então esta evidência nova está no Git e publicação pública no Vercel segue pendente. MariaDB é o único banco relacional operacional; nenhum banco foi acessado. Formal 2/7, sem release.

### Catálogo de séries: revalidar duração anômala — 2026-10-29 07:04 BRT

TRX histórico registrava 12,71 s no teste GetLatestItemList_TvShows_DoesNotMergeDifferentSeriesWithTheSameName. A classe foi reexecutada no assembly Release existente (--no-build --no-restore): 3/3 em 1 s. Novo TRX focal: 0,055 s, 0,075 s e 1,037 s. A duração alta não se reproduziu e não foi encontrada espera fixa nos três testes; variação de ambiente/JIT é hipótese, não causa provada. Não alterei query, teste ou código de produção sem reprodução.

Portal Git main atualizado no commit 16566bbd023a537be9ee02becf0d1cb429dfdca6; contrato 368/368. Vercel não mostra deployment deste SHA; o último Production READY confirmado permanece no commit 348ac4e5f2f9bd991d995f640bb6e583a3a3627a. A nova evidência está no Git, não confirmada no site.

Sem banco operacional ou produção. MariaDB é o único banco relacional operacional. Homologação formal 2/7; sem release. Mapa técnico conferido, módulos/APIs/dependências/fluxos inalterados nesta fatia.
## Restore Linux — revalidação de diretório — 2026-10-29 07:07 BRT

Em Windows/.NET 10 Release, `BackupRestoreDirectoryTests`: 47 aprovados, 11 ignorados e 0 falhas/58 em 318 ms. Os casos ignorados não são aprovados; incluem validações exclusivas de Linux/macOS e de mount/filesystem. A análise da implementação confirma a janela condicional entre `statx` e `renameat`/`unlinkat`; não há reprodução Linux nem bypass por usuário não confiável demonstrado. WSL sem distro e Docker/Podman indisponíveis neste host. H03 aberto; homologação formal 2/7, sem release ou produção. MariaDB é o único banco relacional operacional.

## Contadores do roadmap no portal reconciliados — 2026-10-29 07:14 BRT

A versão publicada do roadmap em `origin/main` (`8a7796c3cae3efc644721123c6c88d4c05b6fa66`) contém 338 checkboxes marcados e 74 desmarcados. Quatro tarefas desmarcadas têm evento ativo e aparecem como em execução; o painel deve apresentar 338 concluídos, 70 pendentes, 4 em execução, total 412. O portal estava com 331/66/4, total 401, e mostrava 83%; foi corrigido para 82% de checklist concluído. O teste de contrato do portal passou 370/370 e a correção foi publicada no Git do portal `main`, commit `349502e6431fa3dbf818bbfe53dc8d672881ab28`, remoto confirmado. Isso não altera a homologação formal do servidor (2/7, 28,6%) nem representa aprovação de testes/runtime.

## Inicialização do gerenciador MariaDB — 2026-10-29 07:14 BRT

Os testes `MariaDbDataDirectoryInitializationTests` e `MariaDbStartupMutexLeaseTests` passaram 9/9; toda a bateria `Jellyfin.Server.Tests` passou 95/95 em Windows/.NET 10 Release. São testes unitários locais de filesystem/mutex e não iniciaram nem acessaram um MariaDB. A integração real continua a exigir instância descartável MariaDB. Não houve mudança de código nesta fatia. MariaDB é o único banco relacional operacional.

## Teardown de fixtures de integração — 2026-10-29 07:16 BRT

`MariaDbFixtureCleanupTests` passou 5/5 e `JellyfinApplicationFactoryCleanupTests` passou 4/4 em Windows/.NET 10 Release. Os testes simulam falha de teardown; não conectam a um banco. `MULLETAFLIX_TEST_MARIADB_CONNECTION_STRING` estava ausente, então nenhuma integração real MariaDB executou. MariaDB segue sendo o único banco relacional operacional.

## Parallelizar gates da release — 2026-10-29 07:36 BRT

`.github/workflows/release.yml` agora executa validação .NET, Nebula Python, frontend web e build Linux como jobs independentes. Publicação Windows continua dependente de todos os quatro jobs, preservando as gates. Isso encurta o caminho crítico quando as tarefas passam, mas usa mais runners em paralelo; duração real ainda não foi medida em GitHub Actions.

Contrato automatizado adicionado a `tools/release/tests/ci-packaging-coverage.test.mjs`. Quatro contratos locais passaram 14/14; parser YAML confirmou quatro jobs upstream sem dependências e publicação dependente dos quatro. Não houve execução de GitHub Actions nem release nesta sessão. O crítico Cavecrew revisou os dois arquivos e não encontrou problemas. Evidência detalhada em [[Sessões/2026-10-29-MulletaFlix-parallel-release-validation-0736]].

## Perfil de duração da suíte Server Implementations — 2026-10-29 07:39 BRT

Execução local Release com TRX: 1.659 aprovados, 82 ignorados, 0 falhas/1.741 em 29 s. O caso mais lento observado foi `RestoreBackupAsync_RecoversAfterRestoreProcessIsTerminated` (5,56 s), que exercita recuperação real após matar processo durante staging de payload 64 MiB. Próximos foram 2,57 s e 1,52 s. Não reduzi o payload nem as esperas de recuperação: o teste prova crash recovery e nenhum limite excessivo foi demonstrado. Perfil cobre somente essa suíte; duração de CI remota segue desconhecida.

## Cobertura Windows nativa para restore/ACL — 2026-10-29 07:42 BRT

A suíte geral .NET roda em Linux e cobre caminhos POSIX; vários casos Windows específicos ficam ignorados nesse runner. `.github/workflows/ci.yml` agora adiciona job Windows independente para `BackupRestoreDirectoryTests` e `BackupServiceTests`, sem MariaDB/MongoDB. Execução local equivalente em Windows/.NET 10 Release: 145 aprovados, 16 ignorados, 0 falhas/161 em 10 s. Contratos CI/release passaram 15/15 e parser YAML validou o job. CI hospedada ainda não executou esta revisão.

## Nebula test status reconciled — 2026-10-29 07:46 BRT

`MulletaFlix-master/NEBULA_BUGFIX_TODO.md` contained historical 2026-09-10 results (144/144 and three service-dependent integration failures) without a date. The note now labels them historical and distinguishes current local evidence: C# name-filtered suite `FullyQualifiedName~Nebula` 726 passed/26 skipped/0 failed of 752 in 8 s; Nebula Python 681/681 in 10.33 s. These filters are different suites. No database or external service was contacted. CI configuration contains separate jobs for Mongo, MariaDB and full-system recovery, but hosted status for this revision was not verified.

## CI hospedada: bloqueio de cobrança confirmado — 2026-10-29 07:49 BRT

GitHub Actions run `40795733017`, para o head `0328e4c1036011830ddff16d749b6ad0651bc309`, listou 13 jobs como `failure`; nenhum job expõe steps/logs executados. As annotations dos jobs `Server build & unit tests` e `Nebula Python unit tests (windows-latest)` informam que o job não iniciou porque a conta está bloqueada por cobrança. Portanto, a CI não executou testes e não validou nem reprovou o código. Os resultados locais Nebula permanecem separados; MariaDB é o único banco relacional operacional. Homologação formal não muda.

## Higiene da virtualenv Nebula — 2026-10-29 07:51 BRT

O `.gitignore` da raiz agora ignora `**/.venv/`, impedindo que a virtualenv local usada para os testes Python apareça como conteúdo para commit. `git check-ignore -v` confirmou a regra para `MulletaFlix-master/Tools/NebulaPython/.venv/pyvenv.cfg`; não altera arquivos da virtualenv nem dependências de produção.

## Testes live de provedores deixam de travar a regressão padrão — 2026-10-29

A execução completa de `Jellyfin.Providers.Tests` parou no teste `DramaBoxLiveIntegrationTests.RebuildIndex_FindsTheRealCatalogueAndMatchesRealLibraryTitles`: após 785 aprovações, o teste não retornou durante 30 s e o watchdog do testhost o anulou; ele consulta o catálogo público e crawleia várias páginas. O inventário local encontrou 13 métodos em cinco classes que chamam DramaBox, GoodShort, NetShort, DramaFinds ou NartoDrama reais. Todos agora exigem `MULLETAFLIX_RUN_LIVE_PROVIDER_TESTS=1`; o valor é exato e a ausência do opt-in faz o teste ser ignorado antes de qualquer acesso HTTP. Testes do helper cobrem opt-in ausente e valores inválidos. Regressão completa de Providers após a correção: 829 aprovados, 13 ignorados, 0 falhas/842 em 6 s. Nenhum provedor externo foi chamado. Os testes live continuam disponíveis para execução deliberada; nenhum código de produção mudou.

## Lote de regressão segmentada do servidor — 2026-10-29 07:58 BRT

- `Jellyfin.Api.Tests`: 793 aprovados, 3 ignorados, 0 falhas/796 em 9 s.
- `Jellyfin.Server.Tests`: 95/95, 0 ignorados/falhas em 2 s.
- `Jellyfin.Server.Implementations.Tests`: 1.659 aprovados, 83 ignorados, 0 falhas/1.742 em 32 s, com watchdog de 60 s; suite completa.
- `Jellyfin.Providers.Tests`: 829 aprovados, 13 live ignorados, 0 falhas/842 em 6 s.
- Nebula C# `FullyQualifiedName~Nebula`: 726 aprovados, 26 ignorados, 0 falhas/752 em 8 s; Nebula Python: 681/681 em 10,33 s, em execução separada anterior.

As contagens são por projeto; o filtro Nebula é subconjunto sobreposto de Implementations e não deve ser somado ao total. Suítes são locais em Windows/.NET 10 Release e não acessam MariaDB, MongoDB, Supabase, Telegram, FTP ou produção. Os ignorados seguem pendentes, não aprovados. CI hospedada do head atual continua sem executar por bloqueio de cobrança (Actions 40795733017). MariaDB é o único banco relacional operacional.

## Regressão completa da solução .NET — 2026-10-29 08:03 BRT

A solução foi reexecutada localmente em Windows/.NET 10 Release, sem rebuild: `dotnet test MulletaFlix.sln --configuration Release --no-build --no-restore --filter FullyQualifiedName!~Integration --logger console;verbosity=minimal`. Exit code 0; 15 assemblies somaram 5.323 aprovados, 85 ignorados e 0 falhas, de 5.408 resultados. Por projeto: API 793/796 (3 ignorados); Server 95/95; Server.Implementations 1.659 aprovados/82 ignorados/0 falhas/1.741; Providers 824/824 dentro do filtro; Naming 681/681; Common 32/32; XbmcMetadata 39/39; Controller 73/73; MediaEncoding 71/71; Networking 124/124; HLS 18/18; Keyframes 3/3; Extensions 144/144; LiveTv 75/75; Model 692/692. A suite Providers completa foi executada separadamente: 829 aprovados, 13 live ignorados, 0 falhas/842. O filtro exclui nomes que contêm `Integration`, portanto não confundir 824/824 filtrados com a suite completa. Nebula C# 726/752 e Python 681/681 também são execuções separadas; C# Nebula está contido em Server.Implementations e não deve ser somado.

O contrato do portal foi atualizado para os novos valores, mantendo os eventos históricos e os 2/7 gates formais. `node --test tests/homologacao.test.mjs`: 372/372. `git diff --check` passou. Portal Git `main` commit `31c9467b8d0da29f0950e5477fee37e588f3121c`, SHA remoto confirmado. Não foi verificado deployment Vercel nesta rodada.

Limites: nenhuma conexão ao banco operacional ou produção; nenhum MariaDB descartável configurado nesta rodada; os skips permanecem pendentes. A integração efetiva MariaDB, Linux nativo, runtime/instalador, CI hospedada e smoke de produção seguem pendentes. Actions run `40795733017` bloqueou 13 jobs antes dos runners por billing; isso não é falha de teste. MariaDB é o único banco relacional operacional. Sem release.
## Fluxo de release 12.1.46 — regressão ampliada e gate CI — 2026-11-06

- A solução .NET foi executada em Windows/.NET 10 Release com `dotnet test MulletaFlix-master/MulletaFlix.sln --no-restore --configuration Release --filter 'FullyQualifiedName!~Integration' --logger 'console;verbosity=quiet'`; exit code 0. Resumos visíveis: Server.Implementations.Tests 1.734 aprovados, 91 ignorados, 0 falhas; Providers.Tests 943 aprovados, 1 ignorado, 0 falhas. Não tratar ignorados como aprovados nem como cobertura de integração.
- Também passaram TmdbUtilsTests 37/37, NebulaDownloaderStartupTests 35/35, Nebula Python 823 aprovados/1 ignorado e portal 252/252.
- PR #1 segue aberta e mergeable no head `2abdc15ce2068746f149fa0d20282dfc70eb1c12`. Run Actions #525 terminou com falha em todos os 17 jobs sem steps; os diagnósticos não retornam checks, statuses ou anotações, e logs de job não existem. A tentativa de rerun via integração GitHub recebeu 403 `Resource not accessible by integration`. O bloqueio de cobrança foi informado nos diagnósticos públicos anteriores, mas não pude validar se continua sendo a causa única deste run; falhas de código não foram demonstradas nem descartadas.
- Sem push, merge, tag, artefato ou publicação: os checks obrigatórios ainda não foram executados e o acesso não permite rerun. `v12.1.46` continua candidata; homologação formal 2/7 (28,6%), snapshot do portal local 416 eventos/lote 6/10. Última release pública conhecida `v12.1.45`.
- Auditoria NextUp: consulta aplica filtro, agrupamento, ordenação determinística e cursor no banco; o gestor consome páginas progressivas. A contagem exata mantém um caminho de varredura completa por compatibilidade. O cursor baseado em `LastPlayedDate` pode deslocar-se durante a mesma leitura se houver atualização concorrente; sem reprodução em banco de produção ou benchmark, não foi feita alteração de runtime. A documentação EF recomenda keyset para paginação sequencial e descreve isolamento de leitura repetível como opção com custo/efeitos de bloqueio; estudar snapshot somente com teste MariaDB e medição antes de mudar o contrato.
- O mapa técnico do projeto foi conferido e permanece sem mudanças: nenhum módulo, API, classe, dependência ou fluxo de runtime foi alterado nesta sessão.

## Regressão restore Windows e revisão acessível do portal — 2026-11-06 18:28 BRT

- `FullyQualifiedName~FullSystemBackup`, Release Windows/.NET 10: 157 aprovados, 16 ignorados, 0 falhas/173. Os ignorados são predominantemente testes de ACL/syscall/symlink/mount Linux/macOS; esta execução não fecha H03 nem a corrida nativa após `statx`.
- Revisão adversarial detectou que o resumo extenso da auditoria estava marcado como `role=status`/`aria-live=polite`, anunciando todo o texto ao carregar. O markup mantém o cabeçalho e o conteúdo legível, removendo apenas a região de anúncio automático. Testes de contrato portal passaram 252/252 depois da correção.
- Atualização apenas no snapshot local da página; 416 eventos, lote 6/10, formal 2/7 (28,6%). Sem publicação pública, commit, tag ou pacote. CI #525 permanece bloqueado por cobrança; release pública v12.1.45.
- Nenhum banco, runtime instalado ou produção acessado. O mapa técnico foi conferido; sem mudança de módulo, API, dependência ou fluxo do servidor.
- Pesquisa em man-pages oficiais: `openat2` restringe resolução de caminhos; `renameat2`/`unlinkat` ainda mutam entradas pelo nome e não ficam vinculados ao inode validado. Nenhuma adoção foi proposta sem teste Linux determinístico; verificar suporte do filesystem segue pendente.

## Cobertura do idioma retornado pelos providers TMDb — 2026-11-06 18:35 BRT

- `TmdbImageProviderLanguageTests` verifica cinco providers em modo preferido e em modo todas as línguas, incluindo rótulos `pt-BR`, `pt-PT` e inglês fallback: 4/4 focal.
- Suíte completa `Jellyfin.Providers.Tests` em Windows/.NET 10 Release: 951 aprovados, 14 ignorados, 0 falhas/965. Portal 252/252; `git diff --check` passou.
- Sem mudança de runtime; cache é pré-carregado nos testes e não há chamada à API TMDb real. Logo não prova disponibilidade de capas no catálogo nem ordenação/renderização em produção.
- Portal local registra 416 eventos/lote 6/10 e homologação formal 2/7 (28,6%); sem publicação. O mapa técnico foi conferido e permanece estruturalmente igual.

## Revalidação do contrato de idioma dos providers TMDb — 2026-11-06 18:21 BRT

- A suíte completa `Jellyfin.Providers.Tests` passou em Windows/.NET 10 Release: 950 aprovados, 14 ignorados, 0 falhas/964. `TmdbImageProviderLanguageTests`: 3/3, incluindo captura offline das requisições de cinco providers e as modalidades idioma preferido/todos os idiomas.
- `node --test portal-site/tests/*.test.mjs`: 252/252; `git diff --check`: aprovado. Esses testes não consultam a API TMDb nem homologam servidor instalado/produção.
- O fluxo de release não avançou: Actions #525 confirma nos diagnósticos que os 17 jobs não começaram por bloqueio de cobrança; `dist` não existe neste checkout; a última release pública segue `v12.1.45`. Sem commit, tag, upload, merge ou publicação.
- O mapa técnico foi conferido e permanece sem mudança: apenas cobertura de teste e registro da auditoria, sem módulo/API/dependência/fluxo de produção novo.
