# Piloto isolado do Tunarr

**Estado em 2026-11-30: preparado, ainda não iniciado.** O Docker CLI/Compose não está instalado neste ambiente e o serviço de produção não foi alterado.

## Objetivo e desenho

Validar um canal linear criado a partir da biblioteca Jellyfin e consumido pelo MulletaFlix através dos recursos Live TV que já existem. O piloto usa Tunarr como serviço separado e opcional, com M3U para canais e XMLTV para a grade. A configuração prende a porta `8185` ao loopback do host, fixa a imagem na versão `2026.11.2` e mantém os dados em volume Docker nomeado.

O compose fica sob o perfil `pilot`; comandos normais do compose sem esse perfil não iniciam o Tunarr. Nenhuma porta pública, regra de firewall, integração por SSDP/HDHomeRun ou alteração de código do servidor/cliente faz parte deste piloto.

## Pré-requisitos

- Docker Engine e Docker Compose v2 instalados no host que executará o serviço.
- Conectividade entre o container Tunarr e o servidor Jellyfin/MulletaFlix.
- Uma conta dedicada no servidor de mídia, com acesso somente às bibliotecas de teste necessárias.
- Acesso administrativo ao Live TV no MulletaFlix para cadastrar o M3U e o XMLTV.

Não grave tokens, senhas ou URLs com credenciais em arquivos do repositório. Configure a fonte Jellyfin pela interface do Tunarr. Escolha um endereço de servidor que seja alcançável **de dentro do container**; `localhost` dentro do container aponta para o próprio Tunarr.

## Inicialização

Na raiz do checkout:

```powershell
docker compose -f MulletaFlix-master/deployment/tunarr-pilot/compose.yaml --profile pilot config
docker compose -f MulletaFlix-master/deployment/tunarr-pilot/compose.yaml --profile pilot pull
docker compose -f MulletaFlix-master/deployment/tunarr-pilot/compose.yaml --profile pilot up -d
```

Abra `http://127.0.0.1:8185` no host e configure uma fonte Jellyfin com a conta dedicada. Crie apenas um canal e uma grade curta de teste. Não habilite transcodificação por hardware no primeiro ensaio; registre o uso de CPU e memória durante a reprodução.

## Integração e validação manual

No painel administrativo do MulletaFlix, adicione um sintonizador M3U em `http://127.0.0.1:8185/api/channels.m3u` e uma fonte XMLTV em `http://127.0.0.1:8185/api/xmltv.xml`. Se o servidor MulletaFlix estiver em outra máquina, substitua `127.0.0.1` por um endereço alcançável por ele e restrinja o acesso à rede de teste; o compose padrão permanece apenas no loopback.

Valide: canais e grade aparecem no Live TV; o programa atual inicia e reproduz; a navegação entre canais funciona; e o mesmo canal/guia pode ser aberto no cliente Android. Anote latência de inicialização, estabilidade durante uma sessão curta, uso de CPU/memória e eventuais falhas de EPG. O Android já apresenta canais e guia de 24 horas, então este piloto não exige mudança do app.

## Encerramento e reversão

Remova primeiro o sintonizador e o guia do painel Live TV. Depois, pare o serviço:

```powershell
docker compose -f MulletaFlix-master/deployment/tunarr-pilot/compose.yaml --profile pilot down
```

O volume nomeado é preservado para permitir retomada do piloto. A remoção definitiva dos dados do Tunarr é uma ação separada: `docker volume rm mulletaflix-tunarr-pilot-config`.

## Pendências

- Executar em host isolado com Docker/Compose disponível.
- Confirmar a URL Jellyfin alcançável dentro do container e a conectividade do servidor MulletaFlix até o Tunarr.
- Registrar resultados de reprodução, EPG, recursos e encerramento antes de propor qualquer exposição de rede ou adoção permanente.
