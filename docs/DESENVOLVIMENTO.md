# Desenvolvimento

Como compilar, gerar uma versão, testar sem uma assinatura de verdade e como o código está organizado.
As decisões do projeto e o que cada etapa ensinou estão em [PLANO.md](PLANO.md).

## Compilar

Requer o .NET SDK 10 e Windows.

```bash
dotnet test tests/IptvPlayer.Core.Tests                     # testes
dotnet publish src/IptvPlayer.App -c Release -r win-x64 --self-contained false -o dist
```

`dist\` sai com uns 110 MB, quase tudo do motor do VLC (só a versão de 64 bits). Essa versão precisa do
.NET 10 Desktop Runtime instalado; a do instalador e a do zip já levam o .NET dentro.

## Gerar uma versão

```powershell
powershell -ExecutionPolicy Bypass -File tools\empacotar.ps1
```

Gera em `artefatos\` o instalador (`SinalIPTVPlayer-<versão>-instalador-win-x64.exe`), o zip e o
`SHA256SUMS.txt`. Precisa do [Inno Setup 6](https://jrsoftware.org/isinfo.php) (`winget install JRSoftware.InnoSetup`).
A versão sai do `Directory.Build.props`.

Para publicar no GitHub:

1. Suba a `<Version>` no `Directory.Build.props`.
2. Escreva a seção da versão no `CHANGELOG.md`.
3. Envie a tag (`git tag v0.5.0 && git push origin v0.5.0`).

O fluxo `.github/workflows/release.yml` roda os testes, gera os arquivos e cria a Release com as notas do
CHANGELOG.

## Testar sem uma assinatura de verdade

`tests/FakeXtream` é um painel Xtream de mentira (usuário `teste`, senha `teste123`). Ele manda os
canais no ritmo de um canal ao vivo, repetindo o vídeo sem fim, e tem:

- **Categoria 1:** H.264 + AAC, **H.265 + AC3**, MPEG-2 + MP2, um canal fora do ar (404), um que nunca
  responde, um que só existe em HLS (404 no `.ts`, como alguns provedores reais), um que recusa (403),
  um com dois áudios (português e inglês), um que cai uma vez e volta, um que congela depois de 8 s e um
  que cai e não volta.
- **Categoria 2:** 5000 canais com logos (alguns quebrados, lentos ou num endereço que não responde).
- **Categoria 3:** vazia (o app esconde).
- **Guia (`xmltv.php`):** cerca de 320 mil programas. Na categoria 2, um canal a cada 7 não tem epg id e
  termina em " HD" (casa com o guia só pelo nome), um a cada 13 só tem guia pelo `get_short_epg` e
  `get_simple_data_table`, e um a cada 97 não tem guia nenhum. O canal 102 tem programas sem hora de fim
  e o 103 escreve os horários em +0100.
- **Filmes:** 2.440 em 6 categorias, com capas e fundos. Um a cada 40 também está em "Lançamentos" (pelo
  `category_ids`). Os `.mkv` têm 4 minutos, dois áudios (português e inglês) e legenda em português; os
  `.mp4` têm 3 minutos. O filme 20013 está fora do ar (404), o 20007 vem sem detalhes e uma capa a cada
  97 está quebrada.
- **Séries:** 300 em 3 categorias, de 1 a 4 temporadas, com episódios de 2min30. A 30002 manda os episódios
  como uma lista por temporada, a 30004 como uma lista só, e a 30003 não tem episódios.
- **GitHub de mentira** (`/_github/releases/latest`): responde como o GitHub que a versão 9.9.9 saiu, para
  testar o aviso de versão nova sem perguntar ao GitHub de verdade. Sem User-Agent ele recusa, como o GitHub.

```bash
# 1. gerar os vídeos, o filme, o episódio, os logos e as capas de teste com o ffmpeg
tests/FakeXtream/gerar-midia.sh /caminho/midia [caminho do ffmpeg]

# 2. subir o servidor
dotnet run --project tests/FakeXtream -- /caminho/midia --porta 8099
#    --so-hls: a conta aceita só m3u8      --guia-dias 1: guia menor (padrão 3)
#    --guia-gzip: guia compactado          --sem-guia: xmltv.php responde 404

# antes de repetir um teste de queda: zera os contadores dos canais "cai uma vez"
curl http://127.0.0.1:8099/_reset
```

### Autoteste

O próprio app tem um modo que entra, abre uma categoria, toca canais e salva capturas **só da janela
dele** (incluindo a camada sobre o vídeo) e um relatório. O volume fica quase no zero, e a janela abre
sem roubar o foco do teclado (a tela cheia, se pedida, ocupa o monitor por alguns segundos).
Use sempre `--dados` com uma pasta de teste, para não mexer no login, na lista e nos favoritos de verdade.

```bash
dist/IptvPlayer.exe --dados PASTA_DADOS --autoteste PASTA_RESULTADO \
  --servidor 127.0.0.1:8099 --usuario teste --senha teste123 --categoria 0 --canais 0,1,2,3,4
```

| Opção | Efeito |
|---|---|
| `--canais 0,1,2` | Posições dos canais a tocar, na categoria escolhida por `--categoria` (categorias do provedor, sem contar Favoritos e Últimos) |
| `--lembrar` | Marca "Lembrar neste computador" |
| sem `--servidor` | Abre como de costume, usando o login e a lista salvos em `--dados` |
| `--guia` | Espera o guia de programação e conta o que as linhas e o canal tocando mostram |
| `--busca "texto"` | Busca e conta os resultados |
| `--favoritar 0,3` | Favorita esses canais da categoria e abre Favoritos |
| `--recentes` | Abre Últimos assistidos no fim |
| `--faixas` | Lista as faixas de áudio e legenda do último canal e troca o áudio |
| `--tela-cheia` | Entra na tela cheia (clique duplo simulado), troca de canal lá dentro e sai |
| `--filmes` | Abre Filmes: grade e rolagem, página de um filme, tocar, pular, pausar, "Continuar de", o filme fora do ar, o sem detalhes, favoritos e "Continuar assistindo" |
| `--series` | Abre Séries: página com temporadas, um episódio até o fim, a contagem e o próximo episódio sozinho, e os formatos estranhos de episódios |
| `--configuracoes` | Abre Configurações, tira foto de cada página e confere cada escolha: memória e decodificação nas opções do VLC (e o vídeo tocando pelo processador), áudio em inglês e em português no canal de dois áudios, legendas ligadas e desligadas no filme, o ajuste do guia, uma categoria escondida (lista, link e busca), "Baixar a lista agora", apagar os últimos assistidos, o fim de um episódio sem o próximo sozinho e o aviso de versão nova. No fim deixa ligado "Abrir no último canal" |
| `--atualizacoes URL` | Onde perguntar pela versão nova. No autoteste, sem ela, a procura fica desligada; use `http://127.0.0.1:8099/_github/releases/latest` |
| `--observar 30` | Deixa o último canal tocando e anota quedas e reconexões |
| `--rolar` | Rola a lista de canais até o fim (logos e travadas) |
| `--sair` | No fim, clica em "Sair" e confere se o login salvo foi apagado |
| `--fechar-tocando` | Fecha o app com o canal ainda tocando |
| `--clique-duplo` | Simula o segundo clique de um clique duplo e conta quantas vezes o canal foi aberto |

O relatório (`resultado.txt`) traz o tempo até cada canal entrar no ar, o formato, os quadros e blocos
de áudio realmente tocados, a montagem da tela na abertura e a maior travada da tela durante o uso. Ele
também diz com que configurações o app abriu e, se "Abrir no último canal" estiver ligado (o `--configuracoes`
deixa), se o canal abriu sozinho: rode de novo sem `--servidor` e com `--canais 99` para conferir.

## Estrutura

```
src/IptvPlayer.Core    API do Xtream, guia de programação, filmes e séries, lista e perfil no disco, busca, log (sem tela; testado)
src/IptvPlayer.App     o app WPF: telas, player (VLC), logos e capas, autoteste
tests/IptvPlayer.Core.Tests
tests/FakeXtream       painel Xtream de teste + gerador de vídeos, logos e capas
instalador/sinal.iss   o instalador (Inno Setup)
tools/empacotar.ps1    gera o instalador, o zip e as somas SHA-256
tools/gerar-icone.ps1  gera o ícone do app a partir do símbolo
docs/PLANO.md          plano, etapas e o que cada uma ensinou
docs/marca             símbolo, ícone e cores do Sinal
```

## Marca

Fundo neutro e um azul só, para a imagem do canal ser o que mais aparece; as barras de cor do sinal de teste
ficam só no símbolo.

| Cor | Uso |
|---|---|
| `#0D0F13` | Fundo |
| `#13161C` | Painel das categorias |
| `#1B1F27` | Linha selecionada, campos |
| `#3567F0` | Botão principal |
| `#7FA6FF` | Destaque: barra de progresso, categoria aberta, AGORA |
| `#FF5A52` | AO VIVO |

O símbolo está em `docs/marca/sinal-simbolo.svg` e `sinal-icone.svg`; no app ele é desenhado em `App.xaml`.
O ícone do programa (`src/IptvPlayer.App/Assets/sinal.ico`, de 16 a 256 px) sai do mesmo desenho com
`powershell -ExecutionPolicy Bypass -File tools\gerar-icone.ps1`.

