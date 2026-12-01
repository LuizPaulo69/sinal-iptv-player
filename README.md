# Sinal IPTV Player

[![Versão](https://img.shields.io/github/v/release/LuizPaulo69/sinal-iptv-player?label=vers%C3%A3o)](https://github.com/LuizPaulo69/sinal-iptv-player/releases/latest)
[![Licença: GPL-3.0](https://img.shields.io/badge/licen%C3%A7a-GPL--3.0-blue)](LICENSE)
![Windows 10 e 11](https://img.shields.io/badge/Windows-10%20e%2011-0078D4)

Player de IPTV para Windows, para contas **Xtream Codes**. Toca com o motor do VLC, então abre o que players
baseados em navegador costumam recusar: H.265/HEVC, áudio AC3 e E-AC3, MPEG-TS, MPEG-2 e outros. Tem canais
ao vivo com guia de programação, e filmes e séries com "continuar de onde parei". A interface é em português.

> **O Sinal é só o player.** Ele não vem com canais, listas, contas ou links, e não indica provedores.
> Use com um serviço de IPTV que você tenha direito de assistir.

![Canais ao vivo, com o programa de agora e a grade do canal](docs/telas/ao-vivo.png)

| Filmes | Página do filme | Série | Player |
|---|---|---|---|
| ![Grade de filmes](docs/telas/filmes.png) | ![Página de um filme com "Continuar de"](docs/telas/filme.png) | ![Página de uma série com episódios](docs/telas/serie.png) | ![Player de filmes com barra de tempo](docs/telas/player.png) |

| Configurações | Categorias escondidas |
|---|---|
| ![Configurações de reprodução: memória, decodificação, som e idiomas](docs/telas/configuracoes.png) | ![Escolha das categorias que aparecem](docs/telas/categorias.png) |

<sub>As imagens usam o painel de teste do projeto: canais, filmes e capas inventados.</sub>

## Baixar

Na página de [**versões**](https://github.com/LuizPaulo69/sinal-iptv-player/releases/latest), baixe um dos dois:

| Arquivo | Para quem |
|---|---|
| `SinalIPTVPlayer-<versão>-instalador-win-x64.exe` | **Recomendado.** Instala só para o seu usuário (sem pedir administrador), cria o atalho no menu Iniciar e aparece em "Aplicativos instalados" para desinstalar. |
| `SinalIPTVPlayer-<versão>-win-x64.zip` | Sem instalar: extraia a pasta e abra o `IptvPlayer.exe`. |

- **Requisitos:** Windows 10 ou 11, 64 bits. O .NET vai junto, e não é preciso instalar mais nada. Até
  aqui o Sinal foi testado no Windows 11.
- **Aviso do Windows:** o programa não tem assinatura digital, então na primeira vez o Windows pode mostrar
  "O Windows protegeu o computador". Clique em **Mais informações** e depois em **Executar assim mesmo**.
- **Conferir o arquivo:** as somas SHA-256 estão no `SHA256SUMS.txt` de cada versão
  (`Get-FileHash .\arquivo.exe` no PowerShell).

## O que ele faz

**Ao vivo**

- Lista guardada no computador: da segunda vez em diante os canais aparecem na hora, e a versão nova chega
  por trás. A tela só monta as linhas visíveis, então listas com milhares de canais não travam.
- Busca em todos os canais, sem ligar para acento ou maiúscula, e listas de favoritos e de últimos assistidos.
- Guia de programação: o programa de agora em cada canal, quanto falta, e a grade de hoje e de amanhã do
  canal aberto. O guia vem do XMLTV do provedor, com reserva pelo próprio painel.
- Se um canal falha em MPEG-TS, o app tenta HLS (m3u8) sozinho e lembra o que funcionou.
- Se a transmissão cai ou congela, reconecta sozinho. Quando um canal não abre, a tela diz o motivo que o
  servidor deu: fora do ar, recusado (limite de telas) ou sem resposta.
- Escolha de áudio e legenda; a faixa de áudio fica lembrada por canal.

**Filmes e séries**

- Catálogo do provedor guardado no computador, grade de capas e uma página para cada título: sinopse, ano,
  duração, nota, direção, elenco e trailer.
- Temporadas e episódios, com o que você já viu e o próximo da vez.
- Continuar de onde parou, a lista "Continuar assistindo" e favoritos.
- No fim de um episódio, o próximo começa sozinho (com contagem e o botão **Assistir agora**).
- Player com barra de tempo, pausar, voltar 10 s e avançar 30 s. Se a conexão cai, reabre no mesmo ponto.

**Configurações** (no menu da conta, ou Ctrl+,)

- **Reprodução:** quanto o app junta antes de tocar (de 1 a 10 s, para internet instável), decodificação
  pela placa de vídeo ou pelo processador, saída de som, idioma preferido do áudio e das legendas, abrir no
  último canal e o próximo episódio sozinho.
- **Guia:** ajuste do horário, de meia em meia hora, para provedores que mandam a programação adiantada ou
  atrasada.
- **Categorias:** esconda as categorias que você não quer ver, de canais, filmes e séries. Elas saem da
  lista e da busca. Também dá para esconder pelo clique direito na categoria.
- **Conta**, **Dados e histórico** (apagar os últimos assistidos e o progresso, limpar as imagens guardadas),
  **Atalhos** e **Sobre** (versão nova).

## Como usar

1. Abra o Sinal e preencha **servidor**, **usuário** e **senha** da sua conta Xtream. Se o provedor mandou um
   link M3U (`http://…/get.php?username=…&password=…`), cole o link no campo **Servidor**: o app preenche o resto.
2. Marque **Lembrar neste computador** para não digitar de novo.
3. Use as abas **Ao vivo**, **Filmes** e **Séries** no topo. A sua conta, as configurações, os atalhos e a versão
   do Sinal ficam no botão de pessoa, no canto de cima.

| Tecla | O que faz |
|---|---|
| Ctrl+F | Buscar |
| ↑ ↓ | Ao vivo: canal anterior / próximo · Filmes e séries: volume |
| F, F11 ou clique duplo no vídeo | Tela cheia (Esc sai) |
| M | Tirar ou voltar o som |
| + − | Volume |
| Espaço (ou K) | Filmes e séries: pausar ou continuar |
| ← → | Filmes e séries: voltar ou avançar 10 s |
| N | Séries: próximo episódio |
| Esc | Sai da tela cheia; sem tela cheia, volta do filme para a página dele, e da página para as capas |
| Ctrl+, | Configurações |

> Se a sua conta permite só **1 tela por vez** (aparece no menu da conta), feche outros players antes:
> dois assistindo juntos fazem o servidor recusar um deles.

## Privacidade

- O Sinal se conecta ao servidor do seu provedor e aos endereços de imagem que ele indicar (logos e capas).
  Não há telemetria, propaganda nem conta no Sinal. O trailer só abre no navegador quando você clica.
- Uma vez por dia, ao abrir, o Sinal pergunta ao GitHub qual é a versão mais nova (só isso: nada sobre você,
  a sua conta ou os seus canais vai junto). Dá para desligar em **Configurações → Sobre**.
- O login só fica salvo se você marcar **Lembrar neste computador**. Ele é criptografado pelo Windows (DPAPI)
  para o seu usuário. **Sair da conta** apaga o login.
- Tudo fica em `%LOCALAPPDATA%\IptvPlayer`:

  | Arquivo | O que é |
  |---|---|
  | `conta.dat` | Login salvo (criptografado). |
  | `configuracoes.json` | As configurações que valem para o app todo. |
  | `contas\<código>\lista.json`, `filmes.json`, `series.json` | As últimas listas baixadas da conta. |
  | `contas\<código>\perfil.json` | Favoritos, últimos assistidos, onde você parou, faixas de áudio, volume, categorias escondidas e o ajuste do guia. |
  | `contas\<código>\guia\` | O guia de programação compacto. |
  | `logos\`, `capas\` | Imagens já baixadas (com limite de tamanho; as mais antigas saem primeiro). |
  | `logs\` | Registro de cada dia, guardado por 7 dias. |

  O `<código>` sai do servidor e do usuário; a senha não entra nele. Desinstalar o Sinal não apaga essa
  pasta. Para apagar tudo, apague a pasta.
- **O log nunca tem usuário nem senha, mas tem o endereço do seu provedor e nomes de canais.** Se for mandar
  um log num relato de problema, apague essas partes antes.

## Problemas e sugestões

Abra uma [issue](https://github.com/LuizPaulo69/sinal-iptv-player/issues). Inclua:

- a versão do Sinal (no menu da conta, ou em **Configurações → Sobre**) e a versão do Windows;
- o que aconteceu e o que você esperava.

**Nunca poste o seu usuário, a sua senha ou o link M3U.** O log de cada dia fica em
`%LOCALAPPDATA%\IptvPlayer\logs` (**Configurações → Dados e histórico → Registro de uso**); antes de enviar,
tire dele o endereço do provedor.

## Desenvolvimento

C# com .NET 10 e WPF, vídeo pelo [LibVLCSharp](https://code.videolan.org/videolan/LibVLCSharp)
(LibVLC 3.0). O projeto tem um painel Xtream de teste (`tests/FakeXtream`), com canais em vários formatos,
um guia grande, filmes e séries, e um autoteste que dirige o próprio app.

- Compilar, testar, gerar o instalador e publicar uma versão: [docs/DESENVOLVIMENTO.md](docs/DESENVOLVIMENTO.md).
- Decisões do projeto e o que cada etapa ensinou: [docs/PLANO.md](docs/PLANO.md).
- O que mudou em cada versão: [CHANGELOG.md](CHANGELOG.md).

Pull requests são bem-vindos. Antes de enviar, rode `dotnet test tests/IptvPlayer.Core.Tests` e conte na
descrição como você testou.

## Licença

[GPL-3.0](LICENSE) © 2026 os autores do Sinal IPTV Player.

O Sinal usa o LibVLC e o LibVLCSharp (LGPL-2.1; parte dos módulos do VLC é GPL-2.0) e o CommunityToolkit.Mvvm
(MIT). Os detalhes e onde está o código-fonte de cada um estão em [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
VLC é marca do VideoLAN; este projeto não tem ligação com o VideoLAN.

## In English

Sinal IPTV Player is a free, open-source IPTV player for Windows 10/11 (64-bit) for **Xtream Codes**
accounts. It plays streams with the VLC engine (LibVLCSharp), so it handles H.265/HEVC, AC3, MPEG-TS and other
formats that browser-based players often reject. It has live TV with an EPG, plus movies and series with
resume, and settings for buffering, hardware decoding, preferred audio and subtitle languages, EPG time shift
and hidden categories. The interface is in Brazilian Portuguese.

Download the installer or the zip from [Releases](https://github.com/LuizPaulo69/sinal-iptv-player/releases/latest).
It does not include any channels or playlists: use it with an IPTV service you are entitled to watch.
Licensed under GPL-3.0.
